using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace NexaRemote.Server;

internal static class SessionSchemaMigrator
{
    public static async Task MigrateLegacySchemaAsync(
        RemoteDbContext database,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        await database.Database.OpenConnectionAsync(cancellationToken);
        var connection = database.Database.GetDbConnection();
        try
        {
            var sessionColumns = await GetTableColumnsAsync(connection, "Sessions", cancellationToken);
            if (!sessionColumns.Contains("RequestedAtUnixMs"))
            {
                await MigrateLegacySessionsAsync(connection, sessionColumns, logger, cancellationToken);
            }

            await MigrateDeviceSupportColumnsAsync(connection, logger, cancellationToken);
            await MigrateTrustedControllerSchemaAsync(connection, logger, cancellationToken);
        }
        finally
        {
            await database.Database.CloseConnectionAsync();
        }
    }

    private static async Task<HashSet<string>> GetTableColumnsAsync(
        DbConnection connection,
        string table,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{table}\");";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(reader.GetString(1));
        }

        return columns;
    }

    private static async Task MigrateLegacySessionsAsync(
        DbConnection connection,
        HashSet<string> columns,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (!columns.Contains("RequestedAt") ||
            !columns.Contains("ExpiresAt") ||
            !columns.Contains("DecidedAt"))
        {
            throw new InvalidOperationException(
                "Database Sessions schema is not recognized; no data was changed.");
        }

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var sessions = await ReadLegacySessionsAsync(connection, transaction, cancellationToken);
        await ExecuteAsync(connection, transaction, """
            CREATE TABLE "Sessions_upgraded" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_Sessions_upgraded" PRIMARY KEY,
                "HostDeviceId" TEXT NOT NULL,
                "ControllerDeviceId" TEXT NOT NULL,
                "Status" TEXT NOT NULL,
                "RequestedAtUnixMs" INTEGER NOT NULL,
                "ExpiresAtUnixMs" INTEGER NOT NULL,
                "DecidedAtUnixMs" INTEGER NULL,
                "TrustedAutoApproved" INTEGER NOT NULL DEFAULT 0,
                "ControllerRequestedFullAccess" INTEGER NOT NULL DEFAULT 0,
                "AutoControl" INTEGER NOT NULL DEFAULT 0,
                "TransferOnly" INTEGER NOT NULL DEFAULT 0,
                CONSTRAINT "FK_Sessions_upgraded_Devices_ControllerDeviceId"
                    FOREIGN KEY ("ControllerDeviceId") REFERENCES "Devices" ("Id") ON DELETE RESTRICT,
                CONSTRAINT "FK_Sessions_upgraded_Devices_HostDeviceId"
                    FOREIGN KEY ("HostDeviceId") REFERENCES "Devices" ("Id") ON DELETE RESTRICT
            );
            """, cancellationToken);

        await CopySessionsAsync(connection, transaction, sessions, cancellationToken);
        await ExecuteAsync(connection, transaction, """
            DROP TABLE "Sessions";
            ALTER TABLE "Sessions_upgraded" RENAME TO "Sessions";
            CREATE INDEX "IX_Sessions_ControllerDeviceId" ON "Sessions" ("ControllerDeviceId");
            CREATE INDEX "IX_Sessions_HostDeviceId_Status_ExpiresAtUnixMs"
                ON "Sessions" ("HostDeviceId", "Status", "ExpiresAtUnixMs");
            """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation("Migrated the legacy Sessions timestamp schema.");
    }

    private static async Task MigrateTrustedControllerSchemaAsync(
        DbConnection connection,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var columns = await GetTableColumnsAsync(connection, "Sessions", cancellationToken);
        var trustedControllerColumns = await GetTableColumnsAsync(
            connection,
            "TrustedControllerGrants",
            cancellationToken);
        var addedSessionColumn = !columns.Contains("TrustedAutoApproved");
        var addedFullAccessColumn = !columns.Contains("ControllerRequestedFullAccess");
        var addedAutoControlColumn = !columns.Contains("AutoControl");
        var addedTransferOnlyColumn = !columns.Contains("TransferOnly");
        var createdGrantTable = trustedControllerColumns.Count == 0;
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!columns.Contains("TrustedAutoApproved"))
        {
            await ExecuteAsync(
                connection,
                transaction,
                "ALTER TABLE \"Sessions\" ADD COLUMN \"TrustedAutoApproved\" INTEGER NOT NULL DEFAULT 0;",
                cancellationToken);
        }
        if (!columns.Contains("ControllerRequestedFullAccess"))
        {
            await ExecuteAsync(
                connection,
                transaction,
                "ALTER TABLE \"Sessions\" ADD COLUMN \"ControllerRequestedFullAccess\" INTEGER NOT NULL DEFAULT 0;",
                cancellationToken);
        }
        if (!columns.Contains("AutoControl"))
        {
            await ExecuteAsync(
                connection,
                transaction,
                "ALTER TABLE \"Sessions\" ADD COLUMN \"AutoControl\" INTEGER NOT NULL DEFAULT 0;",
                cancellationToken);
        }
        if (!columns.Contains("TransferOnly"))
        {
            await ExecuteAsync(
                connection,
                transaction,
                "ALTER TABLE \"Sessions\" ADD COLUMN \"TransferOnly\" INTEGER NOT NULL DEFAULT 0;",
                cancellationToken);
        }

        await ExecuteAsync(connection, transaction, """
            CREATE TABLE IF NOT EXISTS "TrustedControllerGrants" (
                "Id" TEXT NOT NULL CONSTRAINT "PK_TrustedControllerGrants" PRIMARY KEY,
                "HostDeviceId" TEXT NOT NULL,
                "ControllerDeviceId" TEXT NOT NULL,
                "GrantedAtUnixMs" INTEGER NOT NULL,
                CONSTRAINT "FK_TrustedControllerGrants_Devices_HostDeviceId"
                    FOREIGN KEY ("HostDeviceId") REFERENCES "Devices" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_TrustedControllerGrants_Devices_ControllerDeviceId"
                    FOREIGN KEY ("ControllerDeviceId") REFERENCES "Devices" ("Id") ON DELETE CASCADE
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_TrustedControllerGrants_HostDeviceId_ControllerDeviceId"
                ON "TrustedControllerGrants" ("HostDeviceId", "ControllerDeviceId");
            CREATE INDEX IF NOT EXISTS "IX_TrustedControllerGrants_ControllerDeviceId"
                ON "TrustedControllerGrants" ("ControllerDeviceId");
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (addedSessionColumn || addedFullAccessColumn || addedAutoControlColumn ||
            addedTransferOnlyColumn || createdGrantTable)
        {
            logger.LogInformation("Migrated trusted-controller storage.");
        }
    }

    private static async Task MigrateDeviceSupportColumnsAsync(
        DbConnection connection,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var columns = await GetTableColumnsAsync(connection, "Devices", cancellationToken);
        var migrations = new (string Name, string Definition)[]
        {
            ("SupportId", "INTEGER NOT NULL DEFAULT 0"),
            ("SupportEnabled", "INTEGER NOT NULL DEFAULT 0"),
            ("CodeRefreshPolicy", "TEXT NOT NULL DEFAULT 'AfterEverySessionEnds'"),
            ("VerificationCodeSalt", "BLOB NULL"),
            ("VerificationCodeHash", "BLOB NULL"),
            ("CodeExpiresAtUnixMs", "INTEGER NULL"),
        };
        var missingColumns = migrations.Where(migration => !columns.Contains(migration.Name)).ToArray();

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        foreach (var migration in missingColumns)
        {
            await ExecuteAsync(
                connection,
                transaction,
                $"ALTER TABLE \"Devices\" ADD COLUMN \"{migration.Name}\" {migration.Definition};",
                cancellationToken);
        }

        var devices = await ReadSupportIdsAsync(connection, transaction, cancellationToken);
        var assignedIds = new HashSet<long>();
        await using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = "UPDATE \"Devices\" SET \"SupportId\" = @SupportId WHERE \"Id\" = @Id;";
        AddParameter(update, "@SupportId");
        AddParameter(update, "@Id");
        foreach (var device in devices)
        {
            if (device.SupportId > 0 && assignedIds.Add(device.SupportId))
            {
                continue;
            }

            var supportId = CreateSupportId(assignedIds);
            SetParameter(update, "@SupportId", supportId);
            SetParameter(update, "@Id", device.Id);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        await ExecuteAsync(
            connection,
            transaction,
            "CREATE UNIQUE INDEX IF NOT EXISTS \"IX_Devices_SupportId\" ON \"Devices\" (\"SupportId\");",
            cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (missingColumns.Length > 0 || devices.Any(device => device.SupportId <= 0))
        {
            logger.LogInformation("Migrated legacy device support settings.");
        }
    }

    private static async Task<List<(string Id, long SupportId)>> ReadSupportIdsAsync(
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT \"Id\", \"SupportId\" FROM \"Devices\";";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var devices = new List<(string, long)>();
        while (await reader.ReadAsync(cancellationToken))
        {
            devices.Add((reader.GetString(0), reader.GetInt64(1)));
        }

        return devices;
    }

    private static long CreateSupportId(HashSet<long> assignedIds)
    {
        long id;
        do
        {
            id = RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000);
        }
        while (!assignedIds.Add(id));

        return id;
    }

    private static async Task<List<LegacySession>> ReadLegacySessionsAsync(
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT "Id", "HostDeviceId", "ControllerDeviceId", "Status",
                "RequestedAt", "ExpiresAt", "DecidedAt"
            FROM "Sessions";
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var sessions = new List<LegacySession>();
        while (await reader.ReadAsync(cancellationToken))
        {
            sessions.Add(new LegacySession(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                ToUnixMilliseconds(reader.GetString(4)),
                ToUnixMilliseconds(reader.GetString(5)),
                reader.IsDBNull(6) ? null : ToUnixMilliseconds(reader.GetString(6))));
        }

        return sessions;
    }

    private static async Task CopySessionsAsync(
        DbConnection connection,
        DbTransaction transaction,
        IReadOnlyList<LegacySession> sessions,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO "Sessions_upgraded" (
                "Id", "HostDeviceId", "ControllerDeviceId", "Status",
                "RequestedAtUnixMs", "ExpiresAtUnixMs", "DecidedAtUnixMs"
            ) VALUES (
                @Id, @HostDeviceId, @ControllerDeviceId, @Status,
                @RequestedAtUnixMs, @ExpiresAtUnixMs, @DecidedAtUnixMs
            );
            """;
        AddParameter(command, "@Id");
        AddParameter(command, "@HostDeviceId");
        AddParameter(command, "@ControllerDeviceId");
        AddParameter(command, "@Status");
        AddParameter(command, "@RequestedAtUnixMs");
        AddParameter(command, "@ExpiresAtUnixMs");
        AddParameter(command, "@DecidedAtUnixMs");

        foreach (var session in sessions)
        {
            SetParameter(command, "@Id", session.Id);
            SetParameter(command, "@HostDeviceId", session.HostDeviceId);
            SetParameter(command, "@ControllerDeviceId", session.ControllerDeviceId);
            SetParameter(command, "@Status", session.Status);
            SetParameter(command, "@RequestedAtUnixMs", session.RequestedAtUnixMs);
            SetParameter(command, "@ExpiresAtUnixMs", session.ExpiresAtUnixMs);
            SetParameter(command, "@DecidedAtUnixMs", session.DecidedAtUnixMs);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task ExecuteAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void AddParameter(DbCommand command, string name)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        command.Parameters.Add(parameter);
    }

    private static void SetParameter(DbCommand command, string name, object? value)
    {
        command.Parameters[name].Value = value ?? DBNull.Value;
    }

    private static long ToUnixMilliseconds(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
            .ToUnixTimeMilliseconds();

    private sealed record LegacySession(
        string Id,
        string HostDeviceId,
        string ControllerDeviceId,
        string Status,
        long RequestedAtUnixMs,
        long ExpiresAtUnixMs,
        long? DecidedAtUnixMs);
}
