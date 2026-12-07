using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class MainForm : Form
{
    private readonly Label accountStatus;
    private readonly Button backButton;
    private CheckBox allowSupport = null!;
    private Label deviceIdValue = null!;
    private Label verificationCodeValue = null!;
    private ComboBox refreshPolicy = null!;
    private Button refreshCodeButton = null!;
    private Button copyCodeButton = null!;
    private Label hostStatus = null!;
    private TextBox partnerId = null!;
    private TextBox partnerCode = null!;
    private Button connectButton = null!;
    private Label controllerStatus = null!;
    private readonly System.Windows.Forms.Timer sessionTimer;
    private DeviceIdentity? hostIdentity;
    private DeviceIdentity? controllerIdentity;
    private RemoteApiClient? api;
    private RemoteApiClient.DeviceResponse? hostDevice;
    private long? codeExpiresAtUnixMs;
    private string verificationCode = "";
    private string refreshPolicyValue = "AfterEverySessionEnds";
    private bool supportEnabled;
    private bool suppressSettingsEvents;
    private bool polling;
    private bool closing;
    private Guid? requestedSessionId;
    private ScreenViewerForm? viewer;
    private CancellationTokenSource? activeShareCancellation;
    private Guid? activeShareSessionId;
    private DateTime nextCodeRefreshCheck;

    public MainForm()
    {
        Text = "Nexa Remote - Remote Support";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(720, 570);
        ClientSize = new Size(850, 610);
        BackColor = Color.FromArgb(245, 247, 251);
        Font = new Font("Segoe UI", 10);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Padding = new Padding(24),
            RowCount = 4,
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 208));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 188));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);

        var header = new Panel { Dock = DockStyle.Fill };
        header.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 22, FontStyle.Bold),
            ForeColor = Color.FromArgb(32, 40, 58),
            Location = new Point(0, 5),
            Text = "Remote Support",
        });
        accountStatus = new Label
        {
            AutoEllipsis = true,
            AutoSize = false,
            ForeColor = Color.FromArgb(84, 99, 130),
            Margin = new Padding(0, 4, 8, 0),
            Size = new Size(166, 28),
            Text = "Koneksi tanpa akun",
            TextAlign = ContentAlignment.MiddleRight,
        };
        backButton = new Button
        {
            Margin = Padding.Empty,
            Size = new Size(132, 34),
            Text = "Kembali",
        };
        backButton.Click += (_, _) => Close();
        var headerActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = Padding.Empty,
            Size = new Size(310, 40),
            WrapContents = false,
        };
        headerActions.Controls.Add(accountStatus);
        headerActions.Controls.Add(backButton);
        header.Controls.Add(headerActions);
        root.Controls.Add(header, 0, 0);

        root.Controls.Add(CreateThisDeviceCard(), 0, 1);
        root.Controls.Add(CreatePartnerCard(), 0, 2);
        root.Controls.Add(new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(112, 121, 139),
            Text = "Kode sementara diperlukan untuk setiap koneksi. Saat berbagi, Host menampilkan jendela aktif dengan tombol Hentikan.",
            TextAlign = ContentAlignment.MiddleLeft,
        }, 0, 3);

        LoadIdentities();
        sessionTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        sessionTimer.Tick += async (_, _) => await PollAsync();
        Load += async (_, _) => await InitializeGuestSupportAsync();
        FormClosing += async (_, e) => await CloseSafelyAsync(e);
        FormClosed += (_, _) =>
        {
            sessionTimer.Stop();
            sessionTimer.Dispose();
            StopActiveViews();
            api?.Dispose();
        };
    }

    private Panel CreateThisDeviceCard()
    {
        var card = CreateCard();
        card.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 12, FontStyle.Bold),
            Location = new Point(18, 14),
            Text = "This Device",
        });
        allowSupport = new CheckBox
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            AutoSize = true,
            Enabled = false,
            Location = new Point(18, 14),
            Text = "Allow Remote Support",
        };
        allowSupport.CheckedChanged += async (_, _) =>
        {
            if (!suppressSettingsEvents)
            {
                await SetSupportEnabledAsync(allowSupport.Checked);
            }
        };
        card.Controls.Add(allowSupport);
        card.Resize += (_, _) =>
        {
            allowSupport.Left = Math.Max(
                18,
                card.ClientSize.Width - allowSupport.PreferredSize.Width - 18);
        };

        card.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(18, 54),
            Text = "Device ID",
        });
        deviceIdValue = new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 16, FontStyle.Bold),
            ForeColor = Color.FromArgb(32, 40, 58),
            Location = new Point(18, 76),
            Text = "—",
        };
        card.Controls.Add(deviceIdValue);

        card.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(205, 54),
            Text = "Verification Code",
        });
        verificationCodeValue = new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 16, FontStyle.Bold),
            ForeColor = Color.FromArgb(32, 40, 58),
            Location = new Point(205, 76),
            Text = "—",
        };
        card.Controls.Add(verificationCodeValue);
        copyCodeButton = new Button
        {
            Enabled = false,
            Location = new Point(370, 75),
            Size = new Size(90, 32),
            Text = "Copy",
        };
        copyCodeButton.Click += (_, _) => CopyVerificationCode();
        card.Controls.Add(copyCodeButton);
        refreshCodeButton = new Button
        {
            Enabled = false,
            Location = new Point(468, 75),
            Size = new Size(110, 32),
            Text = "Refresh Now",
        };
        refreshCodeButton.Click += async (_, _) => await RefreshCodeAsync();
        card.Controls.Add(refreshCodeButton);

        card.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(18, 126),
            Text = "Verification Method: Temporary Code Only",
        });
        card.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(350, 126),
            Text = "Refresh Code:",
        });
        refreshPolicy = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Enabled = false,
            Location = new Point(450, 122),
            Size = new Size(210, 30),
        };
        refreshPolicy.Items.AddRange(new object[]
        {
            new RefreshPolicyOption("AfterEverySessionEnds", "After Every Session Ends"),
            new RefreshPolicyOption("EveryHour", "Every Hour"),
            new RefreshPolicyOption("Every12Hours", "Every 12 Hours"),
            new RefreshPolicyOption("Every24Hours", "Every 24 Hours"),
            new RefreshPolicyOption("Off", "Off"),
        });
        refreshPolicy.SelectedIndex = 0;
        refreshPolicy.SelectedIndexChanged += async (_, _) =>
        {
            if (!suppressSettingsEvents && api is not null)
            {
                await UpdateRefreshPolicyAsync();
            }
        };
        card.Controls.Add(refreshPolicy);
        hostStatus = new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(84, 99, 130),
            Location = new Point(18, 166),
            Text = "Menyiapkan Remote Support tanpa login…",
        };
        card.Controls.Add(hostStatus);
        return card;
    }

    private Panel CreatePartnerCard()
    {
        var card = CreateCard();
        card.Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 12, FontStyle.Bold),
            Location = new Point(18, 14),
            Text = "Control Partner's Device",
        });
        card.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(18, 44),
            Text = "Enter the partner's Device ID and temporary verification code.",
        });
        card.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(18, 82),
            Text = "Partner's Device ID",
        });
        card.Controls.Add(new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(250, 82),
            Text = "Verification Code",
        });
        partnerId = new TextBox
        {
            Enabled = false,
            Location = new Point(18, 106),
            MaxLength = 9,
            PlaceholderText = "Enter Device ID",
            Size = new Size(210, 32),
        };
        partnerId.TextChanged += (_, _) => UpdateConnectButton();
        card.Controls.Add(partnerId);
        partnerCode = new TextBox
        {
            CharacterCasing = CharacterCasing.Upper,
            Enabled = false,
            Location = new Point(250, 106),
            MaxLength = 8,
            PlaceholderText = "Verification Code",
            Size = new Size(210, 32),
        };
        partnerCode.TextChanged += (_, _) => UpdateConnectButton();
        card.Controls.Add(partnerCode);
        connectButton = new Button
        {
            Enabled = false,
            Location = new Point(480, 105),
            Size = new Size(120, 34),
            Text = "Connect",
        };
        connectButton.Click += async (_, _) => await ConnectAsync();
        card.Controls.Add(connectButton);
        controllerStatus = new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(84, 99, 130),
            Location = new Point(18, 155),
            Text = "Masukkan Device ID dan kode sementara.",
        };
        card.Controls.Add(controllerStatus);
        return card;
    }

    private static Panel CreateCard() => new()
    {
        BackColor = Color.White,
        BorderStyle = BorderStyle.FixedSingle,
        Dock = DockStyle.Fill,
        Margin = new Padding(0, 0, 0, 12),
    };

    private void LoadIdentities()
    {
        try
        {
            hostIdentity = DeviceIdentity.LoadOrCreate(DeviceKeyRole.Host);
            hostStatus.Text = "Host identity ready. Remote Support is off.";
        }
        catch (CryptographicException ex)
        {
            hostStatus.Text = $"Host identity unavailable: {ex.Message}";
        }
        catch (PlatformNotSupportedException ex)
        {
            hostStatus.Text = $"Windows is required for Host identity: {ex.Message}";
        }

        try
        {
            controllerIdentity = DeviceIdentity.LoadOrCreate(DeviceKeyRole.Controller);
            controllerStatus.Text = "Controller identity ready.";
        }
        catch (CryptographicException ex)
        {
            controllerStatus.Text = $"Controller identity unavailable: {ex.Message}";
        }
        catch (PlatformNotSupportedException ex)
        {
            controllerStatus.Text = $"Windows is required for Controller identity: {ex.Message}";
        }
    }

    private async Task InitializeGuestSupportAsync()
    {
        if (hostIdentity is null || controllerIdentity is null)
        {
            MessageBox.Show(this, "Identitas perangkat tidak tersedia.", "Remote Support",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        backButton.Enabled = false;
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
            accountStatus.Text = "Server menolak koneksi";
            MessageBox.Show(this, ex.Message, "Remote Support",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (HttpRequestException ex)
        {
            ResetSupportUi();
            accountStatus.Text = "Server tidak tersedia";
            MessageBox.Show(this, $"Tidak dapat terhubung ke server.\n{ex.Message}",
                "Remote Support", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (TaskCanceledException ex)
        {
            ResetSupportUi();
            accountStatus.Text = "Waktu koneksi habis";
            MessageBox.Show(this, $"Permintaan ke server melewati batas waktu.\n{ex.Message}",
                "Remote Support", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            backButton.Enabled = true;
        }
    }

    private void ResetSupportUi()
    {
        api?.Dispose();
        api = null;
        hostDevice = null;
        supportEnabled = false;
        verificationCode = "";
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
                ? "Remote Support is on. Share the temporary code only with someone you trust."
                : "Remote Support is off. Active sessions are stopped.";
            if (!supportEnabled)
            {
                activeShareCancellation?.Cancel();
            }
        }
        catch (RemoteApiException ex)
        {
            SetAllowSupportChecked(supportEnabled);
            hostStatus.Text = $"Could not update Remote Support: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            SetAllowSupportChecked(supportEnabled);
            hostStatus.Text = $"Server unavailable: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            SetAllowSupportChecked(supportEnabled);
            hostStatus.Text = $"Timed out updating Remote Support: {ex.Message}";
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
                ? "Refresh policy updated. A new verification code was created."
                : "Refresh policy updated.";
        }
        catch (RemoteApiException ex)
        {
            ApplyRefreshPolicy(previousPolicy);
            hostStatus.Text = $"Could not update refresh policy: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            ApplyRefreshPolicy(previousPolicy);
            hostStatus.Text = $"Server unavailable: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            ApplyRefreshPolicy(previousPolicy);
            hostStatus.Text = $"Timed out updating refresh policy: {ex.Message}";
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
            hostStatus.Text = "Verification code refreshed.";
        }
        catch (RemoteApiException ex)
        {
            hostStatus.Text = $"Could not refresh verification code: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            hostStatus.Text = $"Server unavailable: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            hostStatus.Text = $"Timed out refreshing verification code: {ex.Message}";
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
            verificationCode = "";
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
            hostStatus.Text = "Verification code copied.";
        }
        catch (ExternalException ex)
        {
            hostStatus.Text = $"Could not copy verification code: {ex.Message}";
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
        controllerStatus.Text = "Validating Device ID and verification code…";
        try
        {
            var session = await api.RequestSupportSessionAsync(
                supportId,
                partnerCode.Text,
                controllerIdentity);
            requestedSessionId = session.Id;
            controllerStatus.Text = "Code accepted. Connecting to the Host…";
        }
        catch (RemoteApiException ex)
        {
            controllerStatus.Text = $"Connection failed: {ex.Message}";
            UpdateConnectButton();
        }
        catch (HttpRequestException ex)
        {
            controllerStatus.Text = $"Server unavailable: {ex.Message}";
            UpdateConnectButton();
        }
        catch (TaskCanceledException ex)
        {
            controllerStatus.Text = $"Connection request timed out: {ex.Message}";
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
            hostStatus.Text = $"Could not check active support sessions: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            hostStatus.Text = $"Server unavailable: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            hostStatus.Text = $"Timed out checking support sessions: {ex.Message}";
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
        using var notice = new HostScreenShareForm(session.ControllerName, cancellation.Cancel);
        notice.Show(this);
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
            notice.SetStatus("Connected · press Stop to end the session.");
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
                hostStatus.Text = "The partner disconnected. Remote Support remains enabled.";
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            hostStatus.Text = "Screen sharing stopped.";
        }
        catch (RemoteApiException ex)
        {
            hostStatus.Text = $"Screen connection rejected: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            hostStatus.Text = $"Screen server unavailable: {ex.Message}";
        }
        catch (WebSocketException ex)
        {
            if (!cancellation.IsCancellationRequested)
            {
                hostStatus.Text = $"Screen sharing disconnected: {ex.Message}";
            }
        }
        catch (TaskCanceledException ex)
        {
            hostStatus.Text = $"Screen connection timed out: {ex.Message}";
        }
        catch (InvalidOperationException ex)
        {
            hostStatus.Text = $"Screen sharing failed: {ex.Message}";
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
                    hostStatus.Text = $"Could not end session cleanly: {ex.Message}";
                }
                catch (HttpRequestException ex)
                {
                    hostStatus.Text = $"Server unavailable while ending session: {ex.Message}";
                }
                catch (TaskCanceledException ex)
                {
                    hostStatus.Text = $"Timed out ending session: {ex.Message}";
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
                controllerStatus.Text = "Connected. The Host is sharing its screen.";
                connectButton.Enabled = false;
                viewer = new ScreenViewerForm(api, controllerIdentity, sessionId);
                viewer.FormClosed += async (_, _) =>
                {
                    viewer = null;
                    if (!closing)
                    {
                        await EndControllerSessionAsync(sessionId);
                    }
                    controllerStatus.Text = "Session ended. You can connect again.";
                    UpdateConnectButton();
                };
                viewer.Show(this);
            }
            else if (session.Status == "Ended")
            {
                requestedSessionId = null;
                controllerStatus.Text = "The Host ended the session.";
                UpdateConnectButton();
            }
            else if (session.Status == "Rejected")
            {
                requestedSessionId = null;
                controllerStatus.Text = "The Host rejected the session.";
                UpdateConnectButton();
            }
            else if (session.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                requestedSessionId = null;
                controllerStatus.Text = "The connection request expired.";
                UpdateConnectButton();
            }
        }
        catch (RemoteApiException ex)
        {
            requestedSessionId = null;
            controllerStatus.Text = $"Could not check session: {ex.Message}";
            UpdateConnectButton();
        }
        catch (HttpRequestException ex)
        {
            controllerStatus.Text = $"Server unavailable: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            controllerStatus.Text = $"Timed out checking session: {ex.Message}";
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
            controllerStatus.Text = $"Could not end session: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            controllerStatus.Text = $"Server unavailable: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            controllerStatus.Text = $"Timed out ending session: {ex.Message}";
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
             settings.CodeExpiresAtUnixMs is long expiry && expiry <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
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

    private async Task CloseSafelyAsync(FormClosingEventArgs e)
    {
        if (closing)
        {
            return;
        }
        if (api is null || hostDevice is null || hostIdentity is null || !supportEnabled)
        {
            closing = true;
            StopActiveViews();
            return;
        }

        e.Cancel = true;
        Enabled = false;
        StopActiveViews();
        try
        {
            await api.SetSupportSettingsAsync(
                hostDevice,
                hostIdentity,
                enabled: false,
                refreshPolicy: refreshPolicyValue,
                cancellationToken: CancellationToken.None);
        }
        catch (RemoteApiException ex)
        {
            MessageBox.Show(this, $"Could not disable Remote Support before closing:\n{ex.Message}",
                "Remote Support", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (HttpRequestException ex)
        {
            MessageBox.Show(this, $"Server unavailable while closing:\n{ex.Message}",
                "Remote Support", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (TaskCanceledException ex)
        {
            MessageBox.Show(this, $"Timed out disabling Remote Support:\n{ex.Message}",
                "Remote Support", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            closing = true;
            api.Dispose();
            api = null;
            Close();
        }
    }

    private void StopActiveViews()
    {
        viewer?.Close();
        activeShareCancellation?.Cancel();
        requestedSessionId = null;
    }

    private sealed record RefreshPolicyOption(string Value, string Label)
    {
        public override string ToString() => Label;
    }
}
