using System.Text.Json;

namespace NexaRemote.App;

internal enum TerminalShell
{
    PowerShell,
    CommandPrompt,
}

internal abstract record TerminalControllerMessage(Guid TerminalId);

internal sealed record TerminalStartMessage(
    Guid TerminalId,
    TerminalShell Shell,
    int Columns,
    int Rows) : TerminalControllerMessage(TerminalId);

internal sealed record TerminalInputMessage(
    Guid TerminalId,
    byte[] Data) : TerminalControllerMessage(TerminalId);

internal sealed record TerminalCloseMessage(Guid TerminalId) : TerminalControllerMessage(TerminalId);

internal abstract record TerminalHostMessage(Guid TerminalId);

internal sealed record TerminalOutputMessage(
    Guid TerminalId,
    bool IsError,
    byte[] Data) : TerminalHostMessage(TerminalId);

internal sealed record TerminalExitMessage(
    Guid TerminalId,
    int Code,
    string? Message) : TerminalHostMessage(TerminalId);

internal sealed record TerminalErrorMessage(
    Guid TerminalId,
    string Message) : TerminalHostMessage(TerminalId);

internal static class TerminalProtocol
{
    public const string PowerShellWire = "powershell";
    public const string CommandPromptWire = "cmd";
    public const string StdoutWire = "stdout";
    public const string StderrWire = "stderr";
    public const string StartType = "terminal-start";
    public const string InputType = "terminal-input";
    public const string CloseType = "terminal-close";
    public const string OutputType = "terminal-output";
    public const string ExitType = "terminal-exit";
    public const string ErrorType = "terminal-error";

    public const int MaximumInputBytes = 8 * 1024;
    public const int MaximumOutputBytes = 32 * 1024;
    public const int MaximumOutputChunkBytes = 24 * 1024;
    public const int MaximumMessageLength = 300;
    public const int MaximumColumns = 500;
    public const int MaximumRows = 200;
    public const int MinimumColumns = 20;
    public const int MinimumRows = 5;
    // Keeps the largest base64 terminal-output message under this limit.
    public const int MaximumJsonBytes = 48 * 1024;

    public static bool IsTerminalType(string? type) =>
        type is StartType or InputType or CloseType or OutputType or ExitType or ErrorType;

    // Cheap prefilter for channels that carry file-transfer traffic as well.
    public static bool ContainsTerminalMarker(ReadOnlySpan<byte> payload) =>
        payload.IndexOf("terminal-"u8) >= 0;

    public static bool TryReadEnvelope(
        ReadOnlySpan<byte> payload,
        out string? type,
        out Guid terminalId)
    {
        type = null;
        terminalId = Guid.Empty;
        if (payload.Length == 0 || payload.Length > MaximumJsonBytes)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(payload.ToArray(), new JsonDocumentOptions
            {
                MaxDepth = 8,
            });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var typeElement) ||
                typeElement.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("terminalId", out var terminalIdElement) ||
                terminalIdElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            var value = terminalIdElement.GetString();
            if (value is not { Length: 36 } ||
                !Guid.TryParseExact(value, "D", out terminalId))
            {
                return false;
            }

            type = typeElement.GetString();
            return type is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static string ShellToWire(TerminalShell shell) =>
        shell == TerminalShell.PowerShell ? PowerShellWire : CommandPromptWire;

    public static bool TryParseShell(string? value, out TerminalShell shell)
    {
        switch (value)
        {
            case PowerShellWire:
                shell = TerminalShell.PowerShell;
                return true;
            case CommandPromptWire:
                shell = TerminalShell.CommandPrompt;
                return true;
            default:
                shell = default;
                return false;
        }
    }

    public static string CreateStart(Guid terminalId, TerminalShell shell, int columns, int rows) =>
        JsonSerializer.Serialize(new
        {
            type = StartType,
            terminalId = terminalId.ToString("D"),
            shell = ShellToWire(shell),
            cols = columns,
            rows,
        });

    public static string CreateInput(Guid terminalId, ReadOnlyMemory<byte> data) =>
        JsonSerializer.Serialize(new
        {
            type = InputType,
            terminalId = terminalId.ToString("D"),
            data = Convert.ToBase64String(data.Span),
        });

    public static string CreateClose(Guid terminalId) =>
        JsonSerializer.Serialize(new
        {
            type = CloseType,
            terminalId = terminalId.ToString("D"),
        });

    public static string CreateOutput(
        Guid terminalId,
        bool isError,
        ReadOnlySpan<byte> data) =>
        JsonSerializer.Serialize(new
        {
            type = OutputType,
            terminalId = terminalId.ToString("D"),
            stream = isError ? StderrWire : StdoutWire,
            data = Convert.ToBase64String(data),
        });

    public static string CreateExit(Guid terminalId, int code, string? message = null) =>
        JsonSerializer.Serialize(new
        {
            type = ExitType,
            terminalId = terminalId.ToString("D"),
            code,
            message = string.IsNullOrWhiteSpace(message) ? null : LimitMessage(message),
        });

    public static string CreateError(Guid terminalId, string message) =>
        JsonSerializer.Serialize(new
        {
            type = ErrorType,
            terminalId = terminalId.ToString("D"),
            message = LimitMessage(message, fallback: "The terminal request failed."),
        });

    public static string LimitMessage(string? message, string fallback = "The terminal request failed.")
    {
        var trimmed = (message ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return fallback;
        }
        if (trimmed.Length <= MaximumMessageLength)
        {
            return trimmed;
        }

        var cut = MaximumMessageLength - 3;
        if (char.IsHighSurrogate(trimmed[cut - 1]))
        {
            cut--;
        }
        return $"{trimmed[..cut]}...";
    }

    public static bool TryParseControllerMessage(
        ReadOnlySpan<byte> payload,
        out TerminalControllerMessage? message)
    {
        message = null;
        if (payload.Length == 0 || payload.Length > MaximumJsonBytes)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(payload.ToArray(), new JsonDocumentOptions
            {
                MaxDepth = 8,
            });
            var root = document.RootElement;
            if (!TryReadType(root, out var type) || !TryReadTerminalId(root, out var terminalId))
            {
                return false;
            }

            switch (type)
            {
                case StartType:
                    if (!root.TryGetProperty("shell", out var shellElement) ||
                        shellElement.ValueKind != JsonValueKind.String ||
                        !TryParseShell(shellElement.GetString(), out var shell) ||
                        !TryReadBoundedInt(root, "cols", MinimumColumns, MaximumColumns, out var columns) ||
                        !TryReadBoundedInt(root, "rows", MinimumRows, MaximumRows, out var rows))
                    {
                        return false;
                    }

                    message = new TerminalStartMessage(terminalId, shell, columns, rows);
                    return true;
                case InputType:
                    if (!TryReadBase64(root, "data", MaximumInputBytes, out var input))
                    {
                        return false;
                    }

                    message = new TerminalInputMessage(terminalId, input);
                    return true;
                case CloseType:
                    message = new TerminalCloseMessage(terminalId);
                    return true;
                default:
                    return false;
            }
        }
        catch (JsonException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static bool TryParseHostMessage(
        ReadOnlySpan<byte> payload,
        out TerminalHostMessage? message)
    {
        message = null;
        if (payload.Length == 0 || payload.Length > MaximumJsonBytes)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(payload.ToArray(), new JsonDocumentOptions
            {
                MaxDepth = 8,
            });
            var root = document.RootElement;
            if (!TryReadType(root, out var type) || !TryReadTerminalId(root, out var terminalId))
            {
                return false;
            }

            switch (type)
            {
                case OutputType:
                    if (!root.TryGetProperty("stream", out var streamElement) ||
                        streamElement.ValueKind != JsonValueKind.String ||
                        streamElement.GetString() is not (StdoutWire or StderrWire) ||
                        !TryReadBase64(root, "data", MaximumOutputBytes, out var output))
                    {
                        return false;
                    }

                    message = new TerminalOutputMessage(
                        terminalId,
                        streamElement.GetString() == StderrWire,
                        output);
                    return true;
                case ExitType:
                    if (!root.TryGetProperty("code", out var codeElement) ||
                        codeElement.ValueKind != JsonValueKind.Number ||
                        !codeElement.TryGetInt32(out var code))
                    {
                        return false;
                    }

                    string? exitMessage = null;
                    if (root.TryGetProperty("message", out var messageElement) &&
                        messageElement.ValueKind != JsonValueKind.Null)
                    {
                        if (messageElement.ValueKind != JsonValueKind.String)
                        {
                            return false;
                        }

                        exitMessage = messageElement.GetString();
                        if (exitMessage is { Length: > 400 })
                        {
                            return false;
                        }
                    }

                    message = new TerminalExitMessage(terminalId, code, exitMessage);
                    return true;
                case ErrorType:
                    if (!root.TryGetProperty("message", out var errorElement) ||
                        errorElement.ValueKind != JsonValueKind.String)
                    {
                        return false;
                    }

                    var errorMessage = errorElement.GetString();
                    if (string.IsNullOrWhiteSpace(errorMessage) || errorMessage.Length > 400)
                    {
                        return false;
                    }

                    message = new TerminalErrorMessage(terminalId, errorMessage);
                    return true;
                default:
                    return false;
            }
        }
        catch (JsonException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool TryReadType(JsonElement root, out string type)
    {
        type = string.Empty;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("type", out var element) ||
            element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var value = element.GetString();
        if (value is null || !IsTerminalType(value))
        {
            return false;
        }

        type = value;
        return true;
    }

    private static bool TryReadTerminalId(JsonElement root, out Guid terminalId)
    {
        terminalId = Guid.Empty;
        if (!root.TryGetProperty("terminalId", out var element) ||
            element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var value = element.GetString();
        return value is { Length: 36 } &&
            Guid.TryParseExact(value, "D", out terminalId);
    }

    private static bool TryReadBoundedInt(
        JsonElement root,
        string name,
        int minimum,
        int maximum,
        out int value)
    {
        value = 0;
        return root.TryGetProperty(name, out var element) &&
            element.ValueKind == JsonValueKind.Number &&
            element.TryGetInt32(out value) &&
            value >= minimum &&
            value <= maximum;
    }

    private static bool TryReadBase64(
        JsonElement root,
        string name,
        int maximumRawBytes,
        out byte[] bytes)
    {
        bytes = [];
        if (!root.TryGetProperty(name, out var element) ||
            element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var text = element.GetString();
        if (text is null ||
            !IsCanonicalBase64(text) ||
            text.Length > ((maximumRawBytes + 2) / 3) * 4)
        {
            return false;
        }

        var buffer = new byte[(text.Length / 4) * 3];
        if (!Convert.TryFromBase64String(text, buffer, out var written) ||
            written < 1 ||
            written > maximumRawBytes)
        {
            return false;
        }

        bytes = buffer.AsSpan(0, written).ToArray();
        return true;
    }

    private static bool IsCanonicalBase64(string value)
    {
        if (value.Length == 0 || value.Length % 4 != 0)
        {
            return false;
        }

        var padding = 0;
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (character == '=')
            {
                if (index < value.Length - 2)
                {
                    return false;
                }
                padding++;
                continue;
            }
            if (padding > 0)
            {
                return false;
            }
            if (character is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or
                (>= '0' and <= '9') or '+' or '/'))
            {
                return false;
            }
        }

        if (padding > 2)
        {
            return false;
        }
        if (padding == 0)
        {
            return true;
        }

        // Canonical base64 requires the unused low bits of the final data
        // character to be zero so every byte sequence has one encoding.
        var last = Base64Value(value[value.Length - padding - 1]);
        return padding == 1 ? (last & 0x03) == 0 : (last & 0x0F) == 0;
    }

    private static int Base64Value(char character) =>
        character switch
        {
            >= 'A' and <= 'Z' => character - 'A',
            >= 'a' and <= 'z' => character - 'a' + 26,
            >= '0' and <= '9' => character - '0' + 52,
            '+' => 62,
            '/' => 63,
            _ => -1,
        };
}
