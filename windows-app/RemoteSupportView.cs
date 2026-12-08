using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class RemoteSupportView : UserControl
{
    private ToggleSwitch allowSupport = null!;
    private Label deviceIdValue = null!;
    private Label verificationCodeValue = null!;
    private ComboBox refreshPolicy = null!;
    private FlatButton refreshCodeButton = null!;
    private FlatButton copyCodeButton = null!;
    private Label hostStatus = null!;
    private TextBox partnerId = null!;
    private TextBox partnerCode = null!;
    private FlatButton connectButton = null!;
    private Label controllerStatus = null!;
    private readonly System.Windows.Forms.Timer sessionTimer;
    private DeviceIdentity? hostIdentity;
    private DeviceIdentity? controllerIdentity;
    private RemoteApiClient? api;
    private RemoteApiClient.DeviceResponse? hostDevice;
    private long? codeExpiresAtUnixMs;
    private string verificationCode = string.Empty;
    private string refreshPolicyValue = "AfterEverySessionEnds";
    private bool supportEnabled;
    private bool suppressSettingsEvents;
    private bool polling;
    private bool closing;
    private bool shutdownStarted;
    private Guid? requestedSessionId;
    private ScreenViewerForm? viewer;
    private CancellationTokenSource? activeShareCancellation;
    private Guid? activeShareSessionId;
    private DateTime nextCodeRefreshCheck;

    public RemoteSupportView()
    {
        BackColor = AppTheme.Canvas;
        Font = AppTheme.Font(10);
        Dock = DockStyle.Fill;

        var root = new TableLayoutPanel
        {
            AutoScroll = true,
            BackColor = AppTheme.Canvas,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Padding = new Padding(0, 0, 4, 0),
            RowCount = 4,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 222));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 202));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        Controls.Add(root);

        var header = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 0, 10) };
        var heading = AppTheme.Label(
            "Dukungan jarak jauh",
            16f,
            AppTheme.Text,
            FontStyle.Bold);
        heading.Location = new Point(0, 0);
        header.Controls.Add(heading);
        var subheading = AppTheme.MutedLabel(
            "Gunakan kode sementara, tanpa perlu login. Host selalu memegang kendali.");
        subheading.Location = new Point(1, 27);
        header.Controls.Add(subheading);
        root.Controls.Add(header, 0, 0);

        root.Controls.Add(BuildThisDeviceCard(), 0, 1);
        root.Controls.Add(BuildPartnerCard(), 0, 2);
        root.Controls.Add(new Label
        {
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(8.8f),
            ForeColor = AppTheme.Muted,
            Padding = new Padding(2, 10, 2, 0),
            Text = "Kode sementara berlaku untuk satu koneksi. Saat berbagi, Host menampilkan jendela aktif dengan tombol Hentikan.",
            TextAlign = ContentAlignment.TopLeft,
        }, 0, 3);

        LoadIdentities();
        sessionTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        sessionTimer.Tick += async (_, _) => await PollAsync();
        Load += async (_, _) => await InitializeGuestSupportAsync();
    }

    public async Task ShutdownAsync()
    {
        if (shutdownStarted)
        {
            return;
        }

        shutdownStarted = true;
        closing = true;
        sessionTimer.Stop();
        StopActiveViews();

        if (api is not null && hostDevice is not null && hostIdentity is not null && supportEnabled)
        {
            try
            {
                await api.SetSupportSettingsAsync(
                    hostDevice,
                    hostIdentity,
                    enabled: false,
                    refreshPolicy: refreshPolicyValue,
                    cancellationToken: CancellationToken.None);
            }
            catch (Exception ex) when (
                ex is RemoteApiException or HttpRequestException or TaskCanceledException)
            {
            }
        }

        api?.Dispose();
        api = null;
    }

    private RoundedPanel BuildThisDeviceCard()
    {
        var card = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 14),
            Padding = new Padding(20, 16, 20, 14),
        };

        var grid = new TableLayoutPanel
        {
            ColumnCount = 3,
            Dock = DockStyle.Fill,
            RowCount = 5,
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.Controls.Add(grid);

        var titleRow = new TableLayoutPanel
        {
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            RowCount = 1,
        };
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        titleRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        titleRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var thisDeviceTitle = AppTheme.Label("Perangkat ini", 11f, AppTheme.Text, FontStyle.Bold);
        thisDeviceTitle.Anchor = AnchorStyles.Left;
        titleRow.Controls.Add(thisDeviceTitle, 0, 0);

        var allowPanel = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty,
            WrapContents = false,
        };
        var allowLabel = AppTheme.Label("Izinkan Remote Support", 8.8f, AppTheme.Muted, FontStyle.Bold);
        allowLabel.AutoSize = false;
        allowLabel.Margin = new Padding(0, 4, 0, 0);
        allowLabel.Size = new Size(150, 20);
        allowLabel.TextAlign = ContentAlignment.MiddleRight;
        allowSupport = new ToggleSwitch
        {
            AccessibleName = "Izinkan Remote Support",
            Margin = new Padding(8, 1, 0, 0),
        };
        allowPanel.Controls.Add(allowLabel);
        allowPanel.Controls.Add(allowSupport);
        titleRow.Controls.Add(allowPanel, 1, 0);

        allowSupport.CheckedChanged += async (_, _) =>
        {
            if (!suppressSettingsEvents)
            {
                await SetSupportEnabledAsync(allowSupport.Checked);
            }
        };
        grid.Controls.Add(titleRow, 0, 0);
        grid.SetColumnSpan(titleRow, 3);

        grid.Controls.Add(AppTheme.MutedLabel("Device ID", 8.5f), 0, 1);
        grid.Controls.Add(AppTheme.MutedLabel("Kode verifikasi", 8.5f), 1, 1);

        deviceIdValue = AppTheme.Label("—", 17f, AppTheme.Text, FontStyle.Bold);
        deviceIdValue.Dock = DockStyle.Fill;
        deviceIdValue.TextAlign = ContentAlignment.MiddleLeft;
        grid.Controls.Add(deviceIdValue, 0, 2);

        verificationCodeValue = AppTheme.Label("—", 17f, AppTheme.Accent, FontStyle.Bold);
        verificationCodeValue.Dock = DockStyle.Fill;
        verificationCodeValue.TextAlign = ContentAlignment.MiddleLeft;
        grid.Controls.Add(verificationCodeValue, 1, 2);

        var codeActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(0, 4, 0, 0),
            WrapContents = false,
        };
        copyCodeButton = new FlatButton
        {
            Enabled = false,
            Glyph = "\uE8C8",
            Size = new Size(100, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Salin",
        };
        copyCodeButton.Click += (_, _) => CopyVerificationCode();
        refreshCodeButton = new FlatButton
        {
            Enabled = false,
            Glyph = "\uE72C",
            Margin = new Padding(8, 0, 0, 0),
            Size = new Size(120, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Kode baru",
        };
        refreshCodeButton.Click += async (_, _) => await RefreshCodeAsync();
        codeActions.Controls.Add(copyCodeButton);
        codeActions.Controls.Add(refreshCodeButton);
        grid.Controls.Add(codeActions, 2, 2);

        var methodPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
        };
        var method = AppTheme.MutedLabel("Metode: kode sementara", 8.5f);
        method.Margin = new Padding(0, 7, 24, 0);
        methodPanel.Controls.Add(method);
        var policyLabel = AppTheme.MutedLabel("Perbarui kode:", 8.5f);
        policyLabel.Margin = new Padding(0, 7, 8, 0);
        methodPanel.Controls.Add(policyLabel);
        refreshPolicy = AppTheme.Combo();
        refreshPolicy.Enabled = false;
        refreshPolicy.Size = new Size(190, 28);
        refreshPolicy.Items.AddRange(new object[]
        {
            new RefreshPolicyOption("AfterEverySessionEnds", "Setelah setiap sesi"),
            new RefreshPolicyOption("EveryHour", "Setiap jam"),
            new RefreshPolicyOption("Every12Hours", "Setiap 12 jam"),
            new RefreshPolicyOption("Every24Hours", "Setiap 24 jam"),
            new RefreshPolicyOption("Off", "Nonaktif"),
        });
        refreshPolicy.SelectedIndex = 0;
        refreshPolicy.SelectedIndexChanged += async (_, _) =>
        {
            if (!suppressSettingsEvents && api is not null)
            {
                await UpdateRefreshPolicyAsync();
            }
        };
        methodPanel.Controls.Add(refreshPolicy);
        grid.Controls.Add(methodPanel, 0, 3);
        grid.SetColumnSpan(methodPanel, 3);

        hostStatus = new Label
        {
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(8.8f),
            ForeColor = AppTheme.Muted,
            Text = "Menyiapkan Remote Support tanpa login…",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        grid.Controls.Add(hostStatus, 0, 4);
        grid.SetColumnSpan(hostStatus, 3);
        return card;
    }

    private RoundedPanel BuildPartnerCard()
    {
        var card = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 14),
            Padding = new Padding(20, 14, 20, 14),
        };

        var grid = new TableLayoutPanel
        {
            ColumnCount = 3,
            Dock = DockStyle.Fill,
            RowCount = 5,
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.Controls.Add(grid);

        var heading = AppTheme.Label("Kendalikan perangkat partner", 11f, AppTheme.Text, FontStyle.Bold);
        grid.Controls.Add(heading, 0, 0);
        grid.SetColumnSpan(heading, 3);

        var description = AppTheme.MutedLabel(
            "Masukkan Device ID dan kode sementara yang ditampilkan di perangkat partner.",
            8.8f);
        grid.Controls.Add(description, 0, 1);
        grid.SetColumnSpan(description, 3);

        grid.Controls.Add(AppTheme.MutedLabel("Device ID partner", 8.5f), 0, 2);
        grid.Controls.Add(AppTheme.MutedLabel("Kode verifikasi", 8.5f), 1, 2);

        partnerId = AppTheme.TextBox("Contoh: 123456789");
        partnerId.Dock = DockStyle.Fill;
        partnerId.Enabled = false;
        partnerId.Font = AppTheme.Font(10.5f, FontStyle.Bold);
        partnerId.MaxLength = 9;
        partnerId.Margin = new Padding(0, 2, 12, 2);
        partnerId.TextChanged += (_, _) => UpdateConnectButton();
        grid.Controls.Add(partnerId, 0, 3);

        partnerCode = AppTheme.TextBox("8 karakter");
        partnerCode.CharacterCasing = CharacterCasing.Upper;
        partnerCode.Dock = DockStyle.Fill;
        partnerCode.Enabled = false;
        partnerCode.Font = AppTheme.Font(10.5f, FontStyle.Bold);
        partnerCode.MaxLength = 8;
        partnerCode.Margin = new Padding(0, 2, 12, 2);
        partnerCode.TextChanged += (_, _) => UpdateConnectButton();
        grid.Controls.Add(partnerCode, 1, 3);

        connectButton = new FlatButton
        {
            Dock = DockStyle.Fill,
            Enabled = false,
            Glyph = "\uE8AF",
            Margin = new Padding(4, 2, 0, 2),
            Style = FlatButtonStyle.Primary,
            Text = "Hubungkan",
        };
        connectButton.Click += async (_, _) => await ConnectAsync();
        grid.Controls.Add(connectButton, 2, 3);

        controllerStatus = new Label
        {
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(8.8f),
            ForeColor = AppTheme.Muted,
            Text = "Masukkan Device ID dan kode sementara.",
            TextAlign = ContentAlignment.MiddleLeft,
        };
        grid.Controls.Add(controllerStatus, 0, 4);
        grid.SetColumnSpan(controllerStatus, 3);
        return card;
    }

    private void LoadIdentities()
    {
        try
        {
            hostIdentity = DeviceIdentity.LoadOrCreate(DeviceKeyRole.Host);
            hostStatus.Text = "Identitas Host siap. Remote Support masih nonaktif.";
        }
        catch (CryptographicException ex)
        {
            hostStatus.Text = $"Identitas Host tidak tersedia: {ex.Message}";
        }
        catch (PlatformNotSupportedException ex)
        {
            hostStatus.Text = $"Windows diperlukan untuk identitas Host: {ex.Message}";
        }

        try
        {
            controllerIdentity = DeviceIdentity.LoadOrCreate(DeviceKeyRole.Controller);
            controllerStatus.Text = "Identitas Controller siap.";
        }
        catch (CryptographicException ex)
        {
            controllerStatus.Text = $"Identitas Controller tidak tersedia: {ex.Message}";
        }
        catch (PlatformNotSupportedException ex)
        {
            controllerStatus.Text = $"Windows diperlukan untuk identitas Controller: {ex.Message}";
        }
    }

    private async Task InitializeGuestSupportAsync()
    {
        if (hostIdentity is null || controllerIdentity is null)
        {
            MessageBox.Show(
                FindForm(),
                "Identitas perangkat tidak tersedia.",
                "Remote Support",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return;
        }

        hostStatus.Text = "Menyiapkan koneksi Remote Support tanpa akun…";
        try
        {
            api = new RemoteApiClient(guestMode: true);
            hostDevice = await api.RegisterDeviceAsync(
                $"{Environment.MachineName} (Host)",
                DeviceKeyRole.Host,
                hostIdentity);
            await api.RegisterDeviceAsync(
                $"{Environment.MachineName} (Controller)",
                DeviceKeyRole.Controller,
                controllerIdentity);

            var settings = await api.GetSupportSettingsAsync(hostDevice);
            refreshPolicyValue = settings.RefreshPolicy;
            ApplyRefreshPolicy(refreshPolicyValue);
            if (settings.Enabled)
            {
                var disabled = await api.SetSupportSettingsAsync(
                    hostDevice,
                    hostIdentity,
                    enabled: false,
                    refreshPolicy: refreshPolicyValue);
                ApplySupportSettings(disabled);
                hostStatus.Text = "Remote Support dinonaktifkan setelah aplikasi dibuka. Aktifkan saat siap.";
            }
            else
            {
                ApplySupportSettings(settings);
                hostStatus.Text = "Remote Support nonaktif. Aktifkan saat siap.";
            }

            deviceIdValue.Text = hostDevice.SupportId.ToString("D9");
            allowSupport.Enabled = true;
            refreshPolicy.Enabled = true;
            partnerId.Enabled = true;
            partnerCode.Enabled = true;
            sessionTimer.Start();
            await RefreshActiveSessionsAsync();
        }
        catch (RemoteApiException ex)
        {
            ResetSupportUi();
            hostStatus.Text = "Server menolak koneksi";
            MessageBox.Show(
                FindForm(),
                ex.Message,
                "Remote Support",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
        catch (HttpRequestException ex)
        {
            ResetSupportUi();
            hostStatus.Text = "Server tidak tersedia";
            MessageBox.Show(
                FindForm(),
                $"Tidak dapat terhubung ke server.\n{ex.Message}",
                "Remote Support",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        catch (TaskCanceledException ex)
        {
            ResetSupportUi();
            hostStatus.Text = "Waktu koneksi habis";
            MessageBox.Show(
                FindForm(),
                $"Permintaan ke server melewati batas waktu.\n{ex.Message}",
                "Remote Support",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void ResetSupportUi()
    {
        api?.Dispose();
        api = null;
        hostDevice = null;
        supportEnabled = false;
        verificationCode = string.Empty;
        codeExpiresAtUnixMs = null;
        requestedSessionId = null;
        suppressSettingsEvents = true;
        allowSupport.Checked = false;
        allowSupport.Enabled = false;
        refreshPolicy.Enabled = false;
        refreshCodeButton.Enabled = false;
        copyCodeButton.Enabled = false;
        partnerId.Clear();
        partnerCode.Clear();
        partnerId.Enabled = false;
        partnerCode.Enabled = false;
        connectButton.Enabled = false;
        deviceIdValue.Text = "—";
        verificationCodeValue.Text = "—";
        hostStatus.Text = "Tidak dapat menyiapkan Remote Support.";
        controllerStatus.Text = "Masukkan Device ID dan kode sementara.";
        suppressSettingsEvents = false;
    }

    private async Task SetSupportEnabledAsync(bool enabled)
    {
        if (api is null || hostDevice is null || hostIdentity is null)
        {
            return;
        }

        allowSupport.Enabled = false;
        try
        {
            var updated = await api.SetSupportSettingsAsync(
                hostDevice,
                hostIdentity,
                enabled,
                refreshPolicyValue);
            supportEnabled = updated.Enabled;
            ApplySupportSettings(updated);
            hostStatus.Text = supportEnabled
                ? "Remote Support aktif. Bagikan kode hanya kepada orang yang Anda percaya."
                : "Remote Support nonaktif. Sesi aktif dihentikan.";
            if (!supportEnabled)
            {
                activeShareCancellation?.Cancel();
            }
        }
        catch (RemoteApiException ex)
        {
            SetAllowSupportChecked(supportEnabled);
            hostStatus.Text = $"Tidak dapat mengubah Remote Support: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            SetAllowSupportChecked(supportEnabled);
            hostStatus.Text = $"Server tidak tersedia: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            SetAllowSupportChecked(supportEnabled);
            hostStatus.Text = $"Waktu perubahan Remote Support habis: {ex.Message}";
        }
        finally
        {
            allowSupport.Enabled = api?.CanUseSupport == true;
        }
    }

    private async Task UpdateRefreshPolicyAsync()
    {
        if (api is null || hostDevice is null || hostIdentity is null)
        {
            return;
        }

        var previousPolicy = refreshPolicyValue;
        var selectedPolicy = (refreshPolicy.SelectedItem as RefreshPolicyOption)?.Value;
        if (selectedPolicy is null || selectedPolicy == previousPolicy)
        {
            return;
        }

        refreshCodeButton.Enabled = false;
        try
        {
            var updated = await api.SetSupportSettingsAsync(
                hostDevice,
                hostIdentity,
                supportEnabled,
                selectedPolicy);
            refreshPolicyValue = updated.RefreshPolicy;
            ApplySupportSettings(updated);
            hostStatus.Text = supportEnabled
                ? "Kebijakan pembaruan disimpan. Kode verifikasi baru dibuat."
                : "Kebijakan pembaruan disimpan.";
        }
        catch (RemoteApiException ex)
        {
            ApplyRefreshPolicy(previousPolicy);
            hostStatus.Text = $"Tidak dapat mengubah kebijakan kode: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            ApplyRefreshPolicy(previousPolicy);
            hostStatus.Text = $"Server tidak tersedia: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            ApplyRefreshPolicy(previousPolicy);
            hostStatus.Text = $"Waktu perubahan kebijakan habis: {ex.Message}";
        }
        finally
        {
            refreshCodeButton.Enabled = supportEnabled;
        }
    }

    private async Task RefreshCodeAsync()
    {
        if (api is null || hostDevice is null || hostIdentity is null || !supportEnabled)
        {
            return;
        }

        refreshCodeButton.Enabled = false;
        try
        {
            var result = await api.RefreshVerificationCodeAsync(hostDevice, hostIdentity);
            verificationCode = result.VerificationCode;
            codeExpiresAtUnixMs = result.CodeExpiresAtUnixMs;
            verificationCodeValue.Text = verificationCode;
            copyCodeButton.Enabled = true;
            hostStatus.Text = "Kode verifikasi diperbarui.";
        }
        catch (RemoteApiException ex)
        {
            hostStatus.Text = $"Tidak dapat memperbarui kode: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            hostStatus.Text = $"Server tidak tersedia: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            hostStatus.Text = $"Waktu pembaruan kode habis: {ex.Message}";
        }
        finally
        {
            refreshCodeButton.Enabled = supportEnabled;
        }
    }

    private void ApplySupportSettings(RemoteApiClient.SupportSettingsResponse settings)
    {
        supportEnabled = settings.Enabled;
        refreshPolicyValue = settings.RefreshPolicy;
        codeExpiresAtUnixMs = settings.CodeExpiresAtUnixMs;
        if (!string.IsNullOrWhiteSpace(settings.VerificationCode))
        {
            verificationCode = settings.VerificationCode;
        }
        else if (!settings.HasVerificationCode)
        {
            verificationCode = string.Empty;
        }

        SetAllowSupportChecked(supportEnabled);
        ApplyRefreshPolicy(refreshPolicyValue);
        verificationCodeValue.Text = string.IsNullOrEmpty(verificationCode) ? "—" : verificationCode;
        copyCodeButton.Enabled = supportEnabled && verificationCode.Length > 0;
        refreshCodeButton.Enabled = supportEnabled;
    }

    private void SetAllowSupportChecked(bool value)
    {
        suppressSettingsEvents = true;
        allowSupport.Checked = value;
        suppressSettingsEvents = false;
    }

    private void ApplyRefreshPolicy(string policy)
    {
        suppressSettingsEvents = true;
        for (var index = 0; index < refreshPolicy.Items.Count; index++)
        {
            if (refreshPolicy.Items[index] is RefreshPolicyOption option && option.Value == policy)
            {
                refreshPolicy.SelectedIndex = index;
                break;
            }
        }
        suppressSettingsEvents = false;
    }

    private void CopyVerificationCode()
    {
        if (string.IsNullOrEmpty(verificationCode))
        {
            return;
        }

        try
        {
            Clipboard.SetText(verificationCode);
            hostStatus.Text = "Kode verifikasi disalin.";
        }
        catch (ExternalException ex)
        {
            hostStatus.Text = $"Tidak dapat menyalin kode: {ex.Message}";
        }
    }

    private void UpdateConnectButton()
    {
        connectButton.Enabled = api?.CanUseSupport == true &&
            long.TryParse(partnerId.Text.Trim(), out var supportId) &&
            supportId is >= 100_000_000 and <= 999_999_999 &&
            partnerCode.Text.Trim().Length == 8 &&
            requestedSessionId is null &&
            viewer is null;
    }

    private async Task ConnectAsync()
    {
        if (api is null || controllerIdentity is null ||
            !long.TryParse(partnerId.Text.Trim(), out var supportId) ||
            supportId is < 100_000_000 or > 999_999_999)
        {
            return;
        }

        connectButton.Enabled = false;
        controllerStatus.Text = "Memvalidasi Device ID dan kode…";
        try
        {
            var session = await api.RequestSupportSessionAsync(
                supportId,
                partnerCode.Text,
                controllerIdentity);
            requestedSessionId = session.Id;
            controllerStatus.Text = "Kode diterima. Menghubungkan ke Host…";
        }
        catch (RemoteApiException ex)
        {
            controllerStatus.Text = $"Koneksi gagal: {ex.Message}";
            UpdateConnectButton();
        }
        catch (HttpRequestException ex)
        {
            controllerStatus.Text = $"Server tidak tersedia: {ex.Message}";
            UpdateConnectButton();
        }
        catch (TaskCanceledException ex)
        {
            controllerStatus.Text = $"Permintaan koneksi melewati batas waktu: {ex.Message}";
            UpdateConnectButton();
        }
    }

    private async Task PollAsync()
    {
        if (polling || api is null)
        {
            return;
        }

        polling = true;
        try
        {
            await RefreshActiveSessionsAsync();
            await PollControllerSessionAsync();
            await RefreshCodeIfExpiredAsync();
        }
        finally
        {
            polling = false;
        }
    }

    private async Task RefreshActiveSessionsAsync()
    {
        if (api is null || hostIdentity is null || !supportEnabled || activeShareSessionId is not null)
        {
            return;
        }

        try
        {
            var sessions = await api.GetActiveSessionsAsync(hostIdentity.Fingerprint);
            if (sessions.Count > 0)
            {
                StartHostShare(sessions[0]);
            }
        }
        catch (RemoteApiException ex)
        {
            hostStatus.Text = $"Tidak dapat memeriksa sesi aktif: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            hostStatus.Text = $"Server tidak tersedia: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            hostStatus.Text = $"Waktu pemeriksaan sesi habis: {ex.Message}";
        }
    }

    private void StartHostShare(RemoteApiClient.ActiveSessionResponse session)
    {
        if (activeShareSessionId is not null)
        {
            return;
        }

        var cancellation = new CancellationTokenSource();
        activeShareCancellation = cancellation;
        activeShareSessionId = session.Id;
        _ = RunHostShareAsync(session, cancellation);
    }

    private async Task RunHostShareAsync(
        RemoteApiClient.ActiveSessionResponse session,
        CancellationTokenSource cancellation)
    {
        var owner = FindForm();
        using var notice = new HostScreenShareForm(session.ControllerName, cancellation.Cancel);
        notice.Show(owner);
        try
        {
            if (api is null || hostIdentity is null)
            {
                return;
            }

            using var socket = await api.ConnectScreenAsync(
                session.Id,
                hostIdentity,
                DeviceKeyRole.Host,
                cancellation.Token);
            using var connection = new HostShareConnection(socket);
            notice.AttachConnection(connection);
            using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            var receiveTask = connection.ReceiveAsync(sessionCancellation.Token);
            notice.SetStatus("Terhubung · tekan Hentikan untuk mengakhiri sesi.");
            try
            {
                await ScreenFrameStreamer.StreamAsync(connection, notice, sessionCancellation.Token);
            }
            finally
            {
                sessionCancellation.Cancel();
                try
                {
                    await receiveTask;
                }
                catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
                {
                }
            }
            if (!cancellation.IsCancellationRequested)
            {
                hostStatus.Text = "Partner terputus. Remote Support tetap aktif.";
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            hostStatus.Text = "Berbagi layar dihentikan.";
        }
        catch (RemoteApiException ex)
        {
            hostStatus.Text = $"Koneksi layar ditolak: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            hostStatus.Text = $"Server layar tidak tersedia: {ex.Message}";
        }
        catch (WebSocketException ex)
        {
            if (!cancellation.IsCancellationRequested)
            {
                hostStatus.Text = $"Berbagi layar terputus: {ex.Message}";
            }
        }
        catch (TaskCanceledException ex)
        {
            hostStatus.Text = $"Koneksi layar melewati batas waktu: {ex.Message}";
        }
        catch (InvalidOperationException ex)
        {
            hostStatus.Text = $"Berbagi layar gagal: {ex.Message}";
        }
        finally
        {
            if (!notice.IsDisposed)
            {
                notice.Close();
            }

            if (!closing && api is not null && hostIdentity is not null)
            {
                try
                {
                    await api.EndSessionAsync(
                        session.Id,
                        hostIdentity.Fingerprint,
                        hostIdentity,
                        DeviceKeyRole.Host);
                    await RefreshSupportSettingsAsync();
                }
                catch (RemoteApiException ex)
                {
                    hostStatus.Text = $"Sesi tidak dapat diakhiri dengan bersih: {ex.Message}";
                }
                catch (HttpRequestException ex)
                {
                    hostStatus.Text = $"Server tidak tersedia saat mengakhiri sesi: {ex.Message}";
                }
                catch (TaskCanceledException ex)
                {
                    hostStatus.Text = $"Waktu pengakhiran sesi habis: {ex.Message}";
                }
            }

            activeShareCancellation = null;
            activeShareSessionId = null;
            cancellation.Dispose();
        }
    }

    private async Task PollControllerSessionAsync()
    {
        if (api is null || requestedSessionId is null || controllerIdentity is null)
        {
            return;
        }

        try
        {
            var session = await api.GetSessionAsync(requestedSessionId.Value);
            if (session.Status == "Approved")
            {
                var sessionId = requestedSessionId.Value;
                requestedSessionId = null;
                controllerStatus.Text = "Terhubung. Host sedang membagikan layarnya.";
                connectButton.Enabled = false;
                viewer = new ScreenViewerForm(api, controllerIdentity, sessionId);
                viewer.FormClosed += async (_, _) =>
                {
                    viewer = null;
                    if (!closing)
                    {
                        await EndControllerSessionAsync(sessionId);
                    }
                    controllerStatus.Text = "Sesi berakhir. Anda dapat terhubung lagi.";
                    UpdateConnectButton();
                };
                viewer.Show(FindForm());
            }
            else if (session.Status == "Ended")
            {
                requestedSessionId = null;
                controllerStatus.Text = "Host mengakhiri sesi.";
                UpdateConnectButton();
            }
            else if (session.Status == "Rejected")
            {
                requestedSessionId = null;
                controllerStatus.Text = "Host menolak sesi.";
                UpdateConnectButton();
            }
            else if (session.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                requestedSessionId = null;
                controllerStatus.Text = "Permintaan koneksi kedaluwarsa.";
                UpdateConnectButton();
            }
        }
        catch (RemoteApiException ex)
        {
            requestedSessionId = null;
            controllerStatus.Text = $"Tidak dapat memeriksa sesi: {ex.Message}";
            UpdateConnectButton();
        }
        catch (HttpRequestException ex)
        {
            controllerStatus.Text = $"Server tidak tersedia: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            controllerStatus.Text = $"Waktu pemeriksaan sesi habis: {ex.Message}";
        }
    }

    private async Task EndControllerSessionAsync(Guid sessionId)
    {
        if (api is null || controllerIdentity is null)
        {
            return;
        }

        try
        {
            await api.EndSessionAsync(
                sessionId,
                controllerIdentity.Fingerprint,
                controllerIdentity,
                DeviceKeyRole.Controller);
        }
        catch (RemoteApiException ex)
        {
            controllerStatus.Text = $"Sesi tidak dapat diakhiri: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            controllerStatus.Text = $"Server tidak tersedia saat mengakhiri sesi: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            controllerStatus.Text = $"Waktu pengakhiran sesi habis: {ex.Message}";
        }
    }

    private async Task RefreshSupportSettingsAsync()
    {
        if (api is null || hostDevice is null)
        {
            return;
        }

        var settings = await api.GetSupportSettingsAsync(hostDevice);
        ApplySupportSettings(settings);
        if (settings.Enabled &&
            (!settings.HasVerificationCode ||
             settings.CodeExpiresAtUnixMs is long expiry &&
             expiry <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
        {
            await RefreshCodeAsync();
        }
    }

    private async Task RefreshCodeIfExpiredAsync()
    {
        if (!supportEnabled || codeExpiresAtUnixMs is not long expiry ||
            expiry > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() ||
            DateTime.UtcNow < nextCodeRefreshCheck)
        {
            return;
        }

        nextCodeRefreshCheck = DateTime.UtcNow.AddSeconds(30);
        await RefreshCodeAsync();
    }

    private void StopActiveViews()
    {
        viewer?.Close();
        viewer = null;
        activeShareCancellation?.Cancel();
        requestedSessionId = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closing = true;
            shutdownStarted = true;
            sessionTimer.Stop();
            sessionTimer.Dispose();
            StopActiveViews();
            api?.Dispose();
            api = null;
        }

        base.Dispose(disposing);
    }

    private sealed record RefreshPolicyOption(string Value, string Label)
    {
        public override string ToString() => Label;
    }
}
