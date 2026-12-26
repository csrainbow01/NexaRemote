using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal enum RemoteSupportLoginReason
{
    EnableSupport,
    ControlDevice,
}

internal sealed class RemoteSupportView : UserControl
{
    private static readonly Color HeaderMuted = Color.FromArgb(156, 163, 175);
    private static readonly Color BodyMuted = Color.FromArgb(107, 114, 128);
    private static readonly Color DividerColor = Color.FromArgb(229, 231, 235);
    private static readonly Color DashColor = Color.FromArgb(156, 163, 175);
    private static readonly Color FieldBorder = Color.FromArgb(209, 213, 219);
    private static readonly Color MethodBack = Color.FromArgb(243, 244, 246);
    private static readonly Color HostApprovalBack = Color.FromArgb(222, 240, 255);
    private static readonly Color HostApprovalText = Color.FromArgb(58, 123, 252);
    private static readonly Color CustomCodeBack = Color.FromArgb(234, 242, 255);
    private static readonly string[] CodeModes =
        ["Temporary Code Only", "Custom Code Only", "Use Both Codes"];

    private readonly Func<AppPreferences, string?> savePreferences;
    private readonly System.Windows.Forms.Timer sessionTimer;
    private readonly ToolTip toolTip = new();
    private readonly Font hostApprovalFont = AppTheme.Font(8.4f);
    private ToggleSwitch allowSupport = null!;
    private Label allowSupportLabel = null!;
    private Label deviceIdValue = null!;
    private VerificationCodeDisplay verificationCodeDisplay = null!;
    private FlatButton revealCodeButton = null!;
    private FlatButton codeSettingsButton = null!;
    private FlatButton copyCodeButton = null!;
    private Label hostStatus = null!;
    private RoundedPanel partnerField = null!;
    private TextBox partnerId = null!;
    private FlatButton connectButton = null!;
    private Label controllerStatus = null!;
    private RoundedPanel thisDeviceCard = null!;
    private RoundedPanel partnerCard = null!;
    private RoundedPanel accountDevicesCard = null!;
    private TableLayoutPanel accountDevicesLayout = null!;
    private FlowLayoutPanel accountDeviceList = null!;
    private Label accountDevicesEmpty = null!;
    private RemoteApiClient.DeviceResponse[] accountPeerDevices = [];
    private string accountDeviceListKey = string.Empty;
    private Label methodLabel = null!;
    private Label methodLink = null!;
    private RoundedPanel methodPill = null!;
    private CodeModePicker codeModePicker = null!;
    private Label twoStepLabel = null!;
    private RoundedPanel customCodePill = null!;
    private Label customCodeGlyph = null!;
    private Label customCodeText = null!;
    private RemoteApiClient? api;
    private RemoteApiClient.DeviceResponse? hostDevice;
    private DeviceIdentity? hostIdentity;
    private DeviceIdentity? controllerIdentity;
    private long? codeExpiresAtUnixMs;
    private string verificationCode = string.Empty;
    private string refreshPolicyValue = "AfterEverySessionEnds";
    private string codeModeValue = "Temporary Code Only";
    private string customCode = string.Empty;
    private bool customMode;
    private bool useBothMode;
    private bool customOnlyMode;
    private bool signedIn;
    private bool supportEnabled;
    private bool settingsBusy;
    private bool settingsLoaded;
    private bool codeRevealed = true;
    private bool hostApprovalMode;
    private bool polling;
    private bool closing;
    private bool shutdownStarted;
    private bool normalizingPartnerId;
    private Guid? requestedSessionId;
    private ScreenViewerForm? viewer;
    private CancellationTokenSource? activeShareCancellation;
    private Guid? activeShareSessionId;
    private DateTime nextCodeRefreshCheck;
    private Task? settingsLoadTask;
    private RemoteSupportLoginReason? pendingAction;
    private string? pendingConnectCode;

    public RemoteSupportView(
        RemoteApiClient? accountApi,
        RemoteApiClient.DeviceResponse? accountDevice,
        DeviceIdentity? accountIdentity,
        Func<AppPreferences, string?> savePreferences)
    {
        this.savePreferences = savePreferences;
        BackColor = AppTheme.HomeCanvas;
        Font = AppTheme.Font(10);
        Dock = DockStyle.Fill;

        var root = new TableLayoutPanel
        {
            AutoScroll = true,
            BackColor = AppTheme.HomeCanvas,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            RowCount = 3,
        };
        accountDevicesLayout = root;
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 195));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 185));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        Controls.Add(root);

        thisDeviceCard = BuildThisDeviceCard();
        root.Controls.Add(thisDeviceCard, 0, 0);
        partnerCard = BuildPartnerCard();
        root.Controls.Add(partnerCard, 0, 1);
        accountDevicesCard = BuildAccountDevicesCard();
        root.Controls.Add(accountDevicesCard, 0, 2);

        sessionTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        sessionTimer.Tick += async (_, _) => await PollAsync();
        UpdateAccount(accountApi, accountDevice, accountIdentity);
        Load += (_, _) =>
        {
            if (signedIn)
            {
                sessionTimer.Start();
            }
        };
    }

    public event EventHandler<RemoteSupportLoginReason>? LoginRequested;

    public event EventHandler<RemoteApiClient.DeviceResponse>? AccountDeviceConnectRequested;

    public void UpdateAccountDevices(IReadOnlyList<RemoteApiClient.DeviceResponse> devices)
    {
        accountPeerDevices = devices?.ToArray() ?? [];
        RefreshAccountDevicesCard();
    }

    public void SetAccountConnectStatus(string text, bool error = false)
    {
        if (controllerStatus is not null)
        {
            SetStatus(controllerStatus, text, error);
        }
    }

    public void UpdateAccount(
        RemoteApiClient? accountApi,
        RemoteApiClient.DeviceResponse? accountDevice,
        DeviceIdentity? accountIdentity)
    {
        ApplyVerificationMethod();
        if (accountApi is not null &&
            accountDevice is not null &&
            accountIdentity is not null &&
            ReferenceEquals(api, accountApi) &&
            hostDevice?.Id == accountDevice.Id &&
            hostIdentity?.Fingerprint == accountIdentity.Fingerprint &&
            (settingsLoaded || settingsLoadTask is { IsCompleted: false }))
        {
            return;
        }

        api = accountApi;
        hostDevice = accountDevice;
        hostIdentity = accountIdentity;
        controllerIdentity = accountIdentity;
        signedIn = accountApi is not null && accountDevice is not null && accountIdentity is not null;
        settingsLoaded = false;
        settingsLoadTask = null;

        if (!signedIn)
        {
            sessionTimer?.Stop();
            settingsBusy = false;
            supportEnabled = false;
            verificationCode = string.Empty;
            codeExpiresAtUnixMs = null;
            requestedSessionId = null;
            StopActiveViews();
            SetAllowSupportChecked(false);
            deviceIdValue.Text = "--- --- ---";
            deviceIdValue.ForeColor = DashColor;
            verificationCodeDisplay.Code = string.Empty;
            verificationCodeDisplay.Revealed = false;
            copyCodeButton.Enabled = false;
            revealCodeButton.Enabled = false;
            codeSettingsButton.Enabled = false;
            UpdateRevealGlyph();
            SetStatus(hostStatus, string.Empty);
            SetStatus(controllerStatus, string.Empty);
            toolTip.SetToolTip(allowSupport, "Sign in to enable Remote Support.");
            UpdateConnectButton();
            RefreshAccountDevicesCard();
            return;
        }

        deviceIdValue.Text = FormatSupportId(accountDevice!.SupportId);
        deviceIdValue.ForeColor = supportEnabled ? AppTheme.HomeText : HeaderMuted;
        toolTip.SetToolTip(
            allowSupport,
            hostApprovalMode
                ? "Turn on to let a partner request access."
                : "Turn on to let a partner connect with a verification code.");
        UpdateConnectButton();
        RefreshAccountDevicesCard();
        settingsLoadTask = LoadSupportSettingsAsync();
        if (IsHandleCreated)
        {
            sessionTimer.Start();
        }
    }

    private void ApplyVerificationMethod()
    {
        var preferences = AppPreferences.LoadOrDefault();
        var hostApproval = string.Equals(
            preferences.VerificationMethod,
            "Host approval",
            StringComparison.OrdinalIgnoreCase);
        var twoStep = string.Equals(
            preferences.VerificationMethod,
            "Two-step verification",
            StringComparison.OrdinalIgnoreCase);
        codeModeValue = CodeModes.Contains(preferences.CodeMode, StringComparer.OrdinalIgnoreCase)
            ? preferences.CodeMode
            : CodeModes[0];
        customCode = preferences.CustomCode?.Trim() ?? string.Empty;
        customMode = string.Equals(
            codeModeValue,
            "Custom Code Only",
            StringComparison.OrdinalIgnoreCase);
        useBothMode = string.Equals(
            codeModeValue,
            "Use Both Codes",
            StringComparison.OrdinalIgnoreCase);
        customOnlyMode = customMode && customCode.Length > 0;
        hostApprovalMode = hostApproval;
        deviceIdValue.ForeColor = supportEnabled ? AppTheme.HomeText : HeaderMuted;
        codeModePicker.Enabled = supportEnabled;
        codeModePicker.Cursor = supportEnabled ? Cursors.Hand : Cursors.Default;
        methodLabel.Text = hostApproval
            ? "Verification Method: Host approval"
            : "Verification Method:";
        if (twoStepLabel is not null)
        {
            twoStepLabel.Visible = twoStep;
        }

        if (hostApproval)
        {
            methodPill.BackColor = HostApprovalBack;
            methodPill.Cursor = Cursors.Default;
            methodPill.Location = new Point(198, 53);
            methodPill.Size = new Size(142, 24);
            methodPill.Visible = true;
            methodLink.Cursor = Cursors.Default;
            methodLink.Font = hostApprovalFont;
            methodLink.ForeColor = HostApprovalText;
            methodLink.Location = new Point(7, 4);
            methodLink.Size = new Size(134, 18);
            methodLink.Text = "Host Approval Required";
            codeModePicker.Visible = false;
            verificationCodeDisplay.Visible = false;
            customCodePill.Visible = false;
            revealCodeButton.Visible = true;
            codeSettingsButton.Visible = true;
            revealCodeButton.Enabled = false;
            codeSettingsButton.Enabled = false;
            copyCodeButton.AccessibleName = "Copy Device ID";
            copyCodeButton.Enabled = supportEnabled;
            toolTip.SetToolTip(
                methodPill,
                "Verification method is locked to Host approval in Settings.");
        }
        else
        {
            methodPill.Visible = false;
            codeModePicker.Visible = true;
            codeModePicker.ModeText = codeModeValue;
            verificationCodeDisplay.Visible = !customMode;
            customCodePill.Visible = customMode;
            customCodePill.Enabled = supportEnabled;
            customCodePill.Cursor = supportEnabled && !customOnlyMode ? Cursors.Hand : Cursors.Default;
            customCodeGlyph.Visible = customOnlyMode;
            customCodeText.Text = customOnlyMode ? "Custom code set" : "Set custom code";
            customCodeText.Location = new Point(customOnlyMode ? 23 : 9, 2);
            customCodeText.Size = new Size(108, 18);
            customCodeGlyph.Cursor = customCodePill.Cursor;
            customCodeText.Cursor = customCodePill.Cursor;
            revealCodeButton.Visible = !customMode;
            codeSettingsButton.Visible = !customMode;
            copyCodeButton.AccessibleName = customMode
                ? "Copy custom code"
                : "Copy verification code";
            copyCodeButton.Enabled = supportEnabled &&
                (customMode ? customOnlyMode : verificationCode.Length > 0);
            revealCodeButton.Enabled = !customMode && copyCodeButton.Enabled;
            codeSettingsButton.Enabled = supportEnabled && !customMode && signedIn;
            toolTip.SetToolTip(
                codeModePicker,
                "Choose how partners get the verification code.");
            toolTip.SetToolTip(
                customCodePill,
                customOnlyMode
                    ? "A custom code is set for this device."
                    : "Set a custom code for this device.");
        }

        codeModePicker.Invalidate();
    }

    public async Task ResumeAfterSignInAsync()
    {
        if (!signedIn)
        {
            return;
        }

        if (settingsLoadTask is not null)
        {
            try
            {
                await settingsLoadTask;
            }
            catch (Exception ex) when (
                ex is RemoteApiException or HttpRequestException or TaskCanceledException)
            {
            }
        }

        var pending = pendingAction;
        pendingAction = null;
        var pendingCode = pendingConnectCode;
        pendingConnectCode = null;
        if (!signedIn || pending is null)
        {
            return;
        }

        if (pending == RemoteSupportLoginReason.EnableSupport)
        {
            await SetSupportEnabledAsync(true);
        }
        else if (pending == RemoteSupportLoginReason.ControlDevice)
        {
            await ConnectAsync(pendingCode);
        }
    }

    public void CancelPendingAction()
    {
        pendingAction = null;
        pendingConnectCode = null;
    }

    public async Task ConnectToFavoriteAsync(string deviceId, string verificationCode)
    {
        var digits = new string(deviceId.Where(char.IsDigit).ToArray());
        if (digits.Length != 9)
        {
            SetStatus(
                controllerStatus,
                "Enter a valid 9-digit Partner's Device ID.",
                error: true);
            UpdateConnectButton();
            return;
        }

        partnerId.Text = digits;
        var code = new string(
            (verificationCode ?? string.Empty)
            .Where(char.IsLetterOrDigit)
            .ToArray())
            .ToUpperInvariant();
        await ConnectAsync(code.Length > 0 ? code : null);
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

        supportEnabled = false;
        api = null;
        hostDevice = null;
        hostIdentity = null;
        controllerIdentity = null;
        signedIn = false;
    }

    private RoundedPanel BuildThisDeviceCard()
    {
        var card = new RoundedPanel
        {
            BackColor = AppTheme.Surface,
            BorderColor = DividerColor,
            BorderThickness = 1,
            CornerRadius = 8,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 9),
            Padding = new Padding(1),
        };

        var grid = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            RowCount = 2,
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 67));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.Controls.Add(grid);

        var header = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
        };
        var divider = new Panel
        {
            BackColor = DividerColor,
            Dock = DockStyle.Bottom,
            Height = 1,
        };
        header.Controls.Add(divider);

        var title = AppTheme.Label("This Device", 11.5f, HeaderMuted, FontStyle.Bold);
        title.Location = new Point(20, 24);
        header.Controls.Add(title);

        twoStepLabel = AppTheme.Label("Two-step Verification Enabled", 8.2f, HeaderMuted);
        twoStepLabel.Location = new Point(20, 43);
        twoStepLabel.Visible = false;
        header.Controls.Add(twoStepLabel);

        allowSupportLabel = AppTheme.Label("Allow Remote Support", 9.9f, AppTheme.HomeText);
        allowSupportLabel.AutoSize = false;
        allowSupportLabel.Height = 26;
        allowSupportLabel.TextAlign = ContentAlignment.MiddleRight;
        header.Controls.Add(allowSupportLabel);

        allowSupport = new ToggleSwitch
        {
            AccessibleName = "Allow Remote Support",
            AutoCheck = false,
            Cursor = Cursors.Hand,
            Size = new Size(44, 24),
        };
        allowSupport.Click += async (_, _) => await HandleAllowSupportClickAsync();
        header.Controls.Add(allowSupport);
        header.Resize += (_, _) =>
        {
            var right = Math.Max(0, header.ClientSize.Width - 5);
            allowSupport.Location = new Point(right - allowSupport.Width, 22);
            allowSupportLabel.Width = Math.Max(
                80,
                allowSupport.Left - 8 - 20);
            allowSupportLabel.Location = new Point(
                Math.Max(20, allowSupport.Left - 8 - allowSupportLabel.Width),
                20);
        };
        grid.Controls.Add(header, 0, 0);

        var body = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
        };
        body.Resize += (_, _) => LayoutThisDeviceBody(body);
        grid.Controls.Add(body, 0, 1);

        var deviceLabel = AppTheme.MutedLabel("Device ID", 8.7f);
        deviceLabel.ForeColor = HeaderMuted;
        deviceLabel.Location = new Point(20, 25);
        body.Controls.Add(deviceLabel);

        deviceIdValue = AppTheme.Label("--- --- ---", 15.5f, DashColor, FontStyle.Bold);
        deviceIdValue.AutoSize = false;
        deviceIdValue.Location = new Point(20, 48);
        deviceIdValue.Size = new Size(170, 32);
        deviceIdValue.TextAlign = ContentAlignment.MiddleLeft;
        body.Controls.Add(deviceIdValue);

        methodLabel = AppTheme.MutedLabel("Verification Method:", 8.7f);
        methodLabel.ForeColor = HeaderMuted;
        methodLabel.Location = new Point(198, 25);
        body.Controls.Add(methodLabel);

        methodPill = new RoundedPanel
        {
            BackColor = HostApprovalBack,
            BorderThickness = 0,
            CornerRadius = 4,
            Cursor = Cursors.Default,
            Padding = Padding.Empty,
            Size = new Size(142, 24),
            Location = new Point(198, 53),
            Visible = false,
        };
        methodLink = AppTheme.Label("Host Approval Required", 8.4f, HostApprovalText);
        methodLink.AutoSize = false;
        methodLink.BackColor = Color.Transparent;
        methodLink.Cursor = Cursors.Default;
        methodLink.Location = new Point(7, 4);
        methodLink.Size = new Size(134, 18);
        methodLink.TextAlign = ContentAlignment.MiddleLeft;
        methodPill.Controls.Add(methodLink);
        body.Controls.Add(methodPill);

        codeModePicker = new CodeModePicker
        {
            AccessibleName = "Verification code mode",
            Location = new Point(306, 16),
            Size = new Size(156, 26),
            ModeText = codeModeValue,
        };
        codeModePicker.Click += (_, _) => ShowMethodMenu();
        body.Controls.Add(codeModePicker);

        verificationCodeDisplay = new VerificationCodeDisplay
        {
            AccessibleName = "Verification code",
            BackColor = Color.Transparent,
            Location = new Point(198, 49),
            Size = new Size(180, 30),
        };
        body.Controls.Add(verificationCodeDisplay);

        customCodePill = new RoundedPanel
        {
            BackColor = CustomCodeBack,
            BorderThickness = 0,
            CornerRadius = 4,
            Padding = Padding.Empty,
            Location = new Point(198, 49),
            Size = new Size(136, 22),
            Visible = false,
        };
        customCodeGlyph = AppTheme.Label("\uE73E", 8f, HostApprovalText);
        customCodeGlyph.AutoSize = false;
        customCodeGlyph.BackColor = Color.Transparent;
        customCodeGlyph.Font = AppTheme.IconFont(8f);
        customCodeGlyph.Location = new Point(8, 3);
        customCodeGlyph.Size = new Size(12, 16);
        customCodeGlyph.TextAlign = ContentAlignment.MiddleCenter;
        customCodePill.Controls.Add(customCodeGlyph);
        customCodeText = AppTheme.Label("Custom code set", 8.2f, HostApprovalText);
        customCodeText.AutoSize = false;
        customCodeText.BackColor = Color.Transparent;
        customCodeText.Location = new Point(23, 2);
        customCodeText.Size = new Size(90, 18);
        customCodeText.TextAlign = ContentAlignment.MiddleLeft;
        customCodePill.Controls.Add(customCodeText);
        customCodePill.Click += (_, _) => OpenCustomCodeDialog();
        customCodeGlyph.Click += (_, _) => OpenCustomCodeDialog();
        customCodeText.Click += (_, _) => OpenCustomCodeDialog();
        body.Controls.Add(customCodePill);

        revealCodeButton = new FlatButton
        {
            AccessibleName = "Show or hide the verification code",
            Glyph = "\uE890",
            GlyphSize = 11.5f,
            Size = new Size(28, 28),
            Style = FlatButtonStyle.Ghost,
            Text = string.Empty,
        };
        revealCodeButton.Click += (_, _) =>
        {
            codeRevealed = !codeRevealed;
            verificationCodeDisplay.Revealed = codeRevealed;
            UpdateRevealGlyph();
            toolTip.SetToolTip(
                revealCodeButton,
                codeRevealed ? "Hide verification code" : "Show verification code");
        };
        body.Controls.Add(revealCodeButton);

        codeSettingsButton = new FlatButton
        {
            AccessibleName = "Verification code settings",
            Glyph = "\uE713",
            GlyphSize = 11.5f,
            Size = new Size(28, 28),
            Style = FlatButtonStyle.Ghost,
            Text = string.Empty,
        };
        codeSettingsButton.Click += (_, _) => ShowCodeSettingsMenu();
        body.Controls.Add(codeSettingsButton);

        copyCodeButton = new FlatButton
        {
            AccessibleName = "Copy verification code",
            CornerRadius = 4,
            DisabledBackColor = MethodBack,
            DisabledForeColor = HeaderMuted,
            Enabled = false,
            Font = AppTheme.Font(9.6f),
            Size = new Size(119, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Copy",
        };
        copyCodeButton.Click += (_, _) => CopyVerificationCode();
        body.Controls.Add(copyCodeButton);

        hostStatus = new Label
        {
            AutoEllipsis = true,
            AutoSize = false,
            BackColor = Color.Transparent,
            Font = AppTheme.Font(8.4f),
            ForeColor = BodyMuted,
            Location = new Point(20, 91),
            Size = new Size(560, 18),
            TextAlign = ContentAlignment.MiddleLeft,
            Visible = false,
        };
        body.Controls.Add(hostStatus);
        LayoutThisDeviceBody(body);
        return card;
    }

    private RoundedPanel BuildPartnerCard()
    {
        var card = new RoundedPanel
        {
            BackColor = AppTheme.Surface,
            BorderColor = DividerColor,
            BorderThickness = 1,
            CornerRadius = 8,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 9),
            Padding = new Padding(1),
        };

        var grid = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            RowCount = 2,
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.Controls.Add(grid);

        var header = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
        };
        header.Controls.Add(new Panel
        {
            BackColor = DividerColor,
            Dock = DockStyle.Bottom,
            Height = 1,
        });

        var title = AppTheme.Label("Control Partner's Device", 11.5f, AppTheme.Text, FontStyle.Bold);
        title.Location = new Point(20, 20);
        header.Controls.Add(title);

        var description = AppTheme.Label(
            "Initiate remote control with another device's [Device ID] and [Verification Code].",
            9.1f,
            BodyMuted,
            autoSize: false);
        description.AutoEllipsis = true;
        description.Location = new Point(20, 47);
        description.Size = new Size(560, 20);
        header.Controls.Add(description);
        grid.Controls.Add(header, 0, 0);

        var body = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
        };
        grid.Controls.Add(body, 0, 1);

        var partnerLabel = AppTheme.MutedLabel("Partner's Device ID", 8.7f);
        partnerLabel.ForeColor = HeaderMuted;
        partnerLabel.Location = new Point(20, 20);
        body.Controls.Add(partnerLabel);

        partnerField = new RoundedPanel
        {
            BackColor = AppTheme.Surface,
            BorderColor = FieldBorder,
            BorderThickness = 1,
            CornerRadius = 3,
            Location = new Point(20, 42),
            Padding = new Padding(10, 7, 10, 0),
            Size = new Size(178, 34),
        };
        partnerId = new TextBox
        {
            AccessibleName = "Partner's Device ID",
            BorderStyle = BorderStyle.None,
            Dock = DockStyle.Fill,
            Font = AppTheme.Font(10.2f),
            MaxLength = 9,
            PlaceholderText = "Enter Device ID",
        };
        partnerId.TextChanged += (_, _) =>
        {
            NormalizePartnerId();
            UpdateConnectButton();
        };
        partnerId.KeyPress += (_, eventArgs) =>
        {
            if (!char.IsControl(eventArgs.KeyChar) && !char.IsDigit(eventArgs.KeyChar))
            {
                eventArgs.Handled = true;
            }
        };
        partnerId.GotFocus += (_, _) =>
        {
            partnerField.BorderColor = AppTheme.Accent;
            partnerField.Invalidate();
        };
        partnerId.LostFocus += (_, _) =>
        {
            partnerField.BorderColor = FieldBorder;
            partnerField.Invalidate();
        };
        partnerField.Controls.Add(partnerId);
        body.Controls.Add(partnerField);

        connectButton = new FlatButton
        {
            AccessibleName = "Connect to partner device",
            CornerRadius = 4,
            Enabled = false,
            Font = AppTheme.Font(9.6f),
            Location = new Point(208, 42),
            Size = new Size(122, 34),
            Style = FlatButtonStyle.Primary,
            Text = "Connect",
        };
        connectButton.Click += async (_, _) => await ConnectAsync();
        body.Controls.Add(connectButton);

        controllerStatus = new Label
        {
            AutoEllipsis = true,
            AutoSize = false,
            BackColor = Color.Transparent,
            Font = AppTheme.Font(8.4f),
            ForeColor = BodyMuted,
            Location = new Point(20, 79),
            Size = new Size(560, 18),
            TextAlign = ContentAlignment.MiddleLeft,
            Visible = false,
        };
        body.Controls.Add(controllerStatus);
        return card;
    }

    private RoundedPanel BuildAccountDevicesCard()
    {
        var card = new RoundedPanel
        {
            BackColor = AppTheme.Surface,
            BorderColor = DividerColor,
            BorderThickness = 1,
            CornerRadius = 8,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 9),
            Padding = new Padding(1),
            Visible = false,
        };

        var grid = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            RowCount = 2,
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.Controls.Add(grid);

        var header = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
        };
        header.Controls.Add(new Panel
        {
            BackColor = DividerColor,
            Dock = DockStyle.Bottom,
            Height = 1,
        });

        var title = AppTheme.Label("Devices on this Account", 11.5f, AppTheme.Text, FontStyle.Bold);
        title.Location = new Point(20, 20);
        header.Controls.Add(title);

        var description = AppTheme.Label(
            "Select a PC signed in with the same email to mark it desktop-ready on the Dashboard — no code or approval needed.",
            9.1f,
            BodyMuted,
            autoSize: false);
        description.AutoEllipsis = true;
        description.Location = new Point(20, 47);
        description.Size = new Size(560, 20);
        header.Controls.Add(description);
        grid.Controls.Add(header, 0, 0);

        var body = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
        };
        grid.Controls.Add(body, 0, 1);

        accountDevicesEmpty = AppTheme.Label(
            "No other devices yet.\nSign in on another PC with the same email to select it here.",
            9f,
            BodyMuted,
            autoSize: false);
        accountDevicesEmpty.Dock = DockStyle.Fill;
        accountDevicesEmpty.Padding = new Padding(20, 0, 20, 8);
        accountDevicesEmpty.TextAlign = ContentAlignment.MiddleCenter;
        body.Controls.Add(accountDevicesEmpty);

        accountDeviceList = new FlowLayoutPanel
        {
            AutoScroll = true,
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            Margin = Padding.Empty,
            Padding = new Padding(14, 8, 14, 8),
            WrapContents = false,
            Visible = false,
        };
        accountDeviceList.Resize += (_, _) => ResizeAccountDeviceRows();
        body.Controls.Add(accountDeviceList);
        accountDeviceList.BringToFront();
        return card;
    }

    private void RefreshAccountDevicesCard()
    {
        if (accountDevicesCard is null || accountDevicesEmpty is null || accountDeviceList is null)
        {
            return;
        }

        accountDevicesCard.Visible = signedIn;
        if (accountDevicesLayout is not null && accountDevicesLayout.RowStyles.Count > 2)
        {
            accountDevicesLayout.RowStyles[2].SizeType = SizeType.Absolute;
            accountDevicesLayout.RowStyles[2].Height = signedIn ? 280f : 0f;
        }
        if (!signedIn)
        {
            accountDeviceListKey = string.Empty;
            ClearAccountDeviceRows();
            return;
        }

        var currentFingerprint = hostIdentity?.Fingerprint.Replace(":", "", StringComparison.Ordinal);
        var peers = accountPeerDevices
            .Where(device => !device.Name.EndsWith(" (Controller)", StringComparison.OrdinalIgnoreCase))
            .Where(device => currentFingerprint is null ||
                !string.Equals(
                    device.Fingerprint.Replace(":", "", StringComparison.Ordinal),
                    currentFingerprint,
                    StringComparison.OrdinalIgnoreCase))
            .OrderBy(device => HomeForm.DisplayDeviceName(device.Name), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var key = string.Join("|", peers.Select(device =>
            $"{device.Id:N}:{device.Name}:{device.SupportId}:{(IsAccountDeviceOnline(device) ? 1 : 0)}"));
        if (key == accountDeviceListKey)
        {
            return;
        }

        accountDeviceListKey = key;
        accountDeviceList.SuspendLayout();
        ClearAccountDeviceRows();
        accountDevicesEmpty.Visible = peers.Length == 0;
        accountDeviceList.Visible = peers.Length > 0;
        foreach (var device in peers)
        {
            var displayName = HomeForm.DisplayDeviceName(device.Name);
            var row = new DeviceRow(
                device,
                displayName,
                isCurrent: false,
                IsAccountDeviceOnline(device))
            {
                AccessibleName = $"Select {displayName} as desktop ready",
                Margin = new Padding(0, 0, 0, 8),
                ShowInfo = false,
                Width = AccountDeviceRowWidth(),
            };
            var deviceId = device.Id;
            row.RowClicked += (_, _) =>
            {
                if (IsDisposed || closing)
                {
                    return;
                }

                var current = accountPeerDevices.FirstOrDefault(entry => entry.Id == deviceId) ?? device;
                SetStatus(
                    controllerStatus,
                    $"Desktop ready: {HomeForm.DisplayDeviceName(current.Name)}. Open the Dashboard to choose View mode or full control.");
                AccountDeviceConnectRequested?.Invoke(this, current);
            };
            accountDeviceList.Controls.Add(row);
        }
        accountDeviceList.ResumeLayout();
    }

    private void ClearAccountDeviceRows()
    {
        var oldRows = accountDeviceList.Controls.Cast<Control>().ToArray();
        accountDeviceList.Controls.Clear();
        foreach (var control in oldRows)
        {
            control.Dispose();
        }
    }

    private int AccountDeviceRowWidth() =>
        Math.Max(160, accountDeviceList.ClientSize.Width -
            accountDeviceList.Padding.Horizontal -
            SystemInformation.VerticalScrollBarWidth);

    private void ResizeAccountDeviceRows()
    {
        if (accountDeviceList is null)
        {
            return;
        }

        var width = AccountDeviceRowWidth();
        foreach (Control control in accountDeviceList.Controls)
        {
            control.Width = width;
        }
    }

    private static bool IsAccountDeviceOnline(RemoteApiClient.DeviceResponse device) =>
        DateTimeOffset.UtcNow - device.LastSeenAt < TimeSpan.FromSeconds(60);

    private void LayoutThisDeviceBody(Panel body)
    {
        if (body.ClientSize.Width <= 0 ||
            copyCodeButton is null ||
            codeSettingsButton is null ||
            revealCodeButton is null ||
            hostStatus is null)
        {
            return;
        }

        var right = body.ClientSize.Width - 16;
        copyCodeButton.Location = new Point(right - copyCodeButton.Width, 48);
        codeSettingsButton.Location = new Point(copyCodeButton.Left - 10 - codeSettingsButton.Width, 52);
        revealCodeButton.Location = new Point(codeSettingsButton.Left - 16 - revealCodeButton.Width, 52);
        hostStatus.Width = Math.Max(80, body.ClientSize.Width - 40);
    }

    private async Task HandleAllowSupportClickAsync()
    {
        if (!signedIn)
        {
            SetAllowSupportChecked(false);
            pendingAction = RemoteSupportLoginReason.EnableSupport;
            LoginRequested?.Invoke(this, RemoteSupportLoginReason.EnableSupport);
            return;
        }

        if (settingsBusy || !settingsLoaded)
        {
            SetAllowSupportChecked(supportEnabled);
            return;
        }

        var target = !supportEnabled;
        SetAllowSupportChecked(target);
        await SetSupportEnabledAsync(target);
    }

    private async Task LoadSupportSettingsAsync()
    {
        var currentApi = api;
        var device = hostDevice;
        if (!signedIn || currentApi is null || device is null || hostIdentity is null)
        {
            return;
        }

        settingsBusy = true;
        allowSupport.Enabled = false;
        SetStatus(hostStatus, "Loading Remote Support settings…");
        try
        {
            var settings = await currentApi.GetSupportSettingsAsync(device);
            if (!ReferenceEquals(api, currentApi) || hostDevice?.Id != device.Id || !signedIn)
            {
                return;
            }

            refreshPolicyValue = settings.RefreshPolicy;
            if (settings.Enabled)
            {
                var disabled = await currentApi.SetSupportSettingsAsync(
                    device,
                    hostIdentity,
                    enabled: false,
                    refreshPolicy: refreshPolicyValue);
                if (!ReferenceEquals(api, currentApi) || !signedIn)
                {
                    return;
                }
                ApplySupportSettings(disabled);
                SetStatus(hostStatus, "Remote Support is off. Turn it on when you're ready.");
            }
            else
            {
                ApplySupportSettings(settings);
                SetStatus(hostStatus, string.Empty);
            }

            settingsLoaded = true;
            sessionTimer.Start();
            await RefreshActiveSessionsAsync();
        }
        catch (RemoteApiException ex)
        {
            ResetHostUi();
            SetStatus(hostStatus, $"Could not load Remote Support: {ex.Message}", error: true);
        }
        catch (HttpRequestException ex)
        {
            ResetHostUi();
            SetStatus(hostStatus, $"Server unavailable: {ex.Message}", error: true);
        }
        catch (TaskCanceledException ex)
        {
            ResetHostUi();
            SetStatus(hostStatus, $"Remote Support request timed out: {ex.Message}", error: true);
        }
        finally
        {
            settingsBusy = false;
            allowSupport.Enabled = signedIn;
            UpdateConnectButton();
        }
    }

    private void ResetHostUi()
    {
        supportEnabled = false;
        verificationCode = string.Empty;
        codeExpiresAtUnixMs = null;
        settingsLoaded = false;
        SetAllowSupportChecked(false);
        verificationCodeDisplay.Code = string.Empty;
        verificationCodeDisplay.Revealed = false;
        copyCodeButton.Enabled = false;
        revealCodeButton.Enabled = false;
        codeSettingsButton.Enabled = signedIn;
        UpdateRevealGlyph();
        ApplyVerificationMethod();
    }

    private async Task SetSupportEnabledAsync(bool enabled)
    {
        if (!signedIn || api is null || hostDevice is null || hostIdentity is null)
        {
            return;
        }

        settingsBusy = true;
        allowSupport.Enabled = false;
        try
        {
            var updated = await api.SetSupportSettingsAsync(
                hostDevice,
                hostIdentity,
                enabled,
                refreshPolicyValue);
            ApplySupportSettings(updated);
            SetStatus(
                hostStatus,
                supportEnabled
                    ? hostApprovalMode
                        ? "Remote Support is on. Approve incoming connection requests."
                        : "Remote Support is on. Share the verification code only with people you trust."
                    : "Remote Support is off. Active sessions were ended.");
            toolTip.SetToolTip(
                allowSupport,
                supportEnabled
                    ? string.Empty
                    : hostApprovalMode
                        ? "Turn on to let a partner request access."
                        : "Turn on to let a partner connect with a verification code.");
            if (!supportEnabled)
            {
                activeShareCancellation?.Cancel();
            }
        }
        catch (RemoteApiException ex)
        {
            SetAllowSupportChecked(supportEnabled);
            SetStatus(hostStatus, $"Could not change Remote Support: {ex.Message}", error: true);
        }
        catch (HttpRequestException ex)
        {
            SetAllowSupportChecked(supportEnabled);
            SetStatus(hostStatus, $"Server unavailable: {ex.Message}", error: true);
        }
        catch (TaskCanceledException ex)
        {
            SetAllowSupportChecked(supportEnabled);
            SetStatus(hostStatus, $"Remote Support request timed out: {ex.Message}", error: true);
        }
        finally
        {
            settingsBusy = false;
            allowSupport.Enabled = signedIn;
        }
    }

    private async Task SetRefreshPolicyAsync(string policy)
    {
        if (!signedIn || api is null || hostDevice is null || hostIdentity is null)
        {
            return;
        }

        var previousPolicy = refreshPolicyValue;
        settingsBusy = true;
        try
        {
            var updated = await api.SetSupportSettingsAsync(
                hostDevice,
                hostIdentity,
                supportEnabled,
                policy);
            ApplySupportSettings(updated);
            SetStatus(
                hostStatus,
                supportEnabled
                    ? "Verification code settings saved. A new code was generated."
                    : "Verification code settings saved.");
        }
        catch (RemoteApiException ex)
        {
            ApplyRefreshPolicy(previousPolicy);
            SetStatus(hostStatus, $"Could not save code settings: {ex.Message}", error: true);
        }
        catch (HttpRequestException ex)
        {
            ApplyRefreshPolicy(previousPolicy);
            SetStatus(hostStatus, $"Server unavailable: {ex.Message}", error: true);
        }
        catch (TaskCanceledException ex)
        {
            ApplyRefreshPolicy(previousPolicy);
            SetStatus(hostStatus, $"Code settings request timed out: {ex.Message}", error: true);
        }
        finally
        {
            settingsBusy = false;
        }
    }

    private async Task RefreshCodeAsync()
    {
        if (api is null || hostDevice is null || hostIdentity is null || !supportEnabled)
        {
            return;
        }

        try
        {
            var result = await api.RefreshVerificationCodeAsync(hostDevice, hostIdentity);
            verificationCode = result.VerificationCode;
            codeExpiresAtUnixMs = result.CodeExpiresAtUnixMs;
            verificationCodeDisplay.Code = verificationCode;
            verificationCodeDisplay.Revealed = codeRevealed;
            copyCodeButton.Enabled = true;
            revealCodeButton.Enabled = true;
            UpdateRevealGlyph();
            ApplyVerificationMethod();
            SetStatus(hostStatus, "A new verification code was generated.");
        }
        catch (RemoteApiException ex)
        {
            SetStatus(hostStatus, $"Could not refresh the code: {ex.Message}", error: true);
        }
        catch (HttpRequestException ex)
        {
            SetStatus(hostStatus, $"Server unavailable: {ex.Message}", error: true);
        }
        catch (TaskCanceledException ex)
        {
            SetStatus(hostStatus, $"Code refresh timed out: {ex.Message}", error: true);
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
        verificationCodeDisplay.Code = verificationCode;
        verificationCodeDisplay.Revealed = codeRevealed && supportEnabled;
        copyCodeButton.Enabled = supportEnabled && verificationCode.Length > 0;
        revealCodeButton.Enabled = copyCodeButton.Enabled;
        codeSettingsButton.Enabled = signedIn && supportEnabled;
        UpdateRevealGlyph();
        ApplyVerificationMethod();
    }

    private void UpdateRevealGlyph()
    {
        revealCodeButton.Glyph = codeRevealed && verificationCode.Length > 0
            ? "\uE7B3"
            : "\uE890";
        revealCodeButton.Invalidate();
    }

    private void SetAllowSupportChecked(bool value)
    {
        if (allowSupport.Checked != value)
        {
            allowSupport.Checked = value;
        }
    }

    private void ApplyRefreshPolicy(string policy)
    {
        refreshPolicyValue = policy;
    }

    private void ShowMethodMenu()
    {
        if (!supportEnabled || hostApprovalMode)
        {
            return;
        }

        var showCustomAction =
            (customMode || useBothMode) && customCode.Length > 0;
        var itemCount = CodeModes.Length + (showCustomAction ? 1 : 0);
        var menu = new ContextMenuStrip
        {
            AccessibleName = "Verification code mode",
            AutoSize = false,
            BackColor = Color.White,
            DropShadowEnabled = true,
            Font = AppTheme.Font(9.8f),
            ForeColor = Color.FromArgb(75, 85, 99),
            Padding = new Padding(5),
            ShowCheckMargin = false,
            ShowImageMargin = false,
            Size = new Size(214, 10 + (itemCount * 32)),
            Renderer = new CodeModeMenuRenderer(),
        };
        menu.HandleCreated += (_, _) => AppTheme.ApplyMenuRegion(menu);
        menu.SizeChanged += (_, _) => AppTheme.ApplyMenuRegion(menu);
        foreach (var mode in CodeModes)
        {
            var entry = new ToolStripMenuItem(mode)
            {
                AutoSize = false,
                Checked = string.Equals(mode, codeModeValue, StringComparison.OrdinalIgnoreCase),
                CheckOnClick = false,
                Height = 32,
                Width = 204,
            };
            entry.Click += (_, _) => SetCodeMode(mode);
            menu.Items.Add(entry);
        }

        if (showCustomAction)
        {
            var customAction = new ToolStripMenuItem("Change Custom Code")
            {
                AutoSize = false,
                Checked = false,
                CheckOnClick = false,
                Height = 32,
                Width = 204,
            };
            customAction.Click += (_, _) =>
            {
                if (IsHandleCreated && !IsDisposed)
                {
                    BeginInvoke(new Action(() =>
                        PromptForCustomCode(codeModeValue, changeOnly: true)));
                }
            };
            menu.Items.Add(customAction);
        }

        codeModePicker.MenuOpen = true;
        menu.Closed += (_, _) =>
        {
            codeModePicker.MenuOpen = false;
            if (IsHandleCreated)
            {
                BeginInvoke(new Action(menu.Dispose));
            }
            else
            {
                menu.Dispose();
            }
        };
        menu.Show(codeModePicker, new Point(0, codeModePicker.Height + 1));
    }

    private void SetCodeMode(string mode)
    {
        if (!supportEnabled)
        {
            return;
        }

        var requiresCustomCode =
            string.Equals(mode, "Custom Code Only", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(mode, "Use Both Codes", StringComparison.OrdinalIgnoreCase);
        if (requiresCustomCode)
        {
            var preferences = AppPreferences.LoadOrDefault();
            if (string.IsNullOrWhiteSpace(preferences.CustomCode))
            {
                if (IsHandleCreated && !IsDisposed)
                {
                    BeginInvoke(new Action(() =>
                        PromptForCustomCode(mode, changeOnly: false)));
                }

                return;
            }
        }

        SaveCodeMode(mode);
    }

    private void OpenCustomCodeDialog()
    {
        if (!supportEnabled || IsDisposed || !Visible || !customMode || customCode.Length > 0)
        {
            return;
        }

        if (IsHandleCreated)
        {
            BeginInvoke(new Action(() =>
                PromptForCustomCode(codeModeValue, changeOnly: false)));
        }
    }

    private void PromptForCustomCode(string mode, bool changeOnly)
    {
        if (IsDisposed || !Visible)
        {
            return;
        }

        var code = CustomCodeDialog.Prompt(
            FindForm(),
            changeOnly ? "Change Custom Code" : "Set Custom Code");
        if (string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        var preferences = AppPreferences.LoadOrDefault();
        preferences.CustomCode = code;
        if (!changeOnly)
        {
            preferences.CodeMode = mode;
        }

        var error = savePreferences(preferences);
        if (error is not null)
        {
            SetStatus(hostStatus, error, error: true);
            return;
        }

        ApplyVerificationMethod();
        SetStatus(
            hostStatus,
            changeOnly ? "Custom code updated." : "Custom code saved.");
    }

    private void SaveCodeMode(string mode, AppPreferences? preferences = null)
    {
        preferences ??= AppPreferences.LoadOrDefault();
        preferences.CodeMode = mode;
        var error = savePreferences(preferences);
        if (error is not null)
        {
            SetStatus(hostStatus, error, error: true);
            return;
        }

        ApplyVerificationMethod();
    }

    private void ShowCodeSettingsMenu()
    {
        if (!signedIn || !supportEnabled || hostApprovalMode)
        {
            return;
        }

        var menu = new ContextMenuStrip
        {
            Font = AppTheme.Font(9.2f),
            ShowCheckMargin = true,
            ShowImageMargin = false,
        };
        menu.Items.Add(new ToolStripMenuItem("Verification code settings")
        {
            Enabled = false,
        });
        menu.Items.Add(new ToolStripSeparator());

        var options = new (string Value, string Label)[]
        {
            ("AfterEverySessionEnds", "Refresh after every session"),
            ("EveryHour", "Refresh every hour"),
            ("Every12Hours", "Refresh every 12 hours"),
            ("Every24Hours", "Refresh every 24 hours"),
            ("Off", "Never refresh automatically"),
        };
        foreach (var (value, label) in options)
        {
            var item = new ToolStripMenuItem(label)
            {
                Checked = refreshPolicyValue == value,
                CheckOnClick = false,
            };
            item.Click += async (_, _) => await SetRefreshPolicyAsync(value);
            menu.Items.Add(item);
        }

        menu.Items.Add(new ToolStripSeparator());
        var refresh = new ToolStripMenuItem("Generate a new code")
        {
            Enabled = supportEnabled,
        };
        refresh.Click += async (_, _) => await RefreshCodeAsync();
        menu.Items.Add(refresh);
        menu.Closed += (_, _) =>
        {
            if (IsHandleCreated)
            {
                BeginInvoke(new Action(menu.Dispose));
            }
            else
            {
                menu.Dispose();
            }
        };
        menu.Show(codeSettingsButton, new Point(0, codeSettingsButton.Height));
    }

    private void CopyVerificationCode()
    {
        if (!supportEnabled)
        {
            return;
        }

        if (hostApprovalMode)
        {
            if (hostDevice is null)
            {
                return;
            }

            try
            {
                Clipboard.SetText(hostDevice.SupportId.ToString("000000000"));
                SetStatus(hostStatus, "Device ID copied.");
            }
            catch (ExternalException ex)
            {
                SetStatus(hostStatus, $"Could not copy the Device ID: {ex.Message}", error: true);
            }

            return;
        }

        var value = customMode ? customCode : verificationCode;
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        try
        {
            Clipboard.SetText(value);
            SetStatus(
                hostStatus,
                customMode ? "Custom code copied." : "Verification code copied.");
        }
        catch (ExternalException ex)
        {
            SetStatus(hostStatus, $"Could not copy the code: {ex.Message}", error: true);
        }
    }

    protected override void OnVisibleChanged(EventArgs eventArgs)
    {
        base.OnVisibleChanged(eventArgs);
        if (Visible)
        {
            ApplyVerificationMethod();
            TryApplyClipboardDetection();
        }
    }

    private void TryApplyClipboardDetection()
    {
        if (partnerId is null || !string.IsNullOrWhiteSpace(partnerId.Text))
        {
            return;
        }

        try
        {
            if (!AppPreferences.Load().RemoteSupportClipboardDetection ||
                !Clipboard.ContainsText())
            {
                return;
            }

            var text = Clipboard.GetText();
            var digits = new string(text.Where(char.IsDigit).ToArray());
            if (digits.Length != 9)
            {
                return;
            }

            partnerId.Text = digits;
            SetStatus(controllerStatus, "Device ID detected from the clipboard.");
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException or JsonException or
            ExternalException or ThreadStateException)
        {
        }
    }

    private void NormalizePartnerId()
    {
        if (normalizingPartnerId)
        {
            return;
        }

        var text = partnerId.Text;
        var digits = new string(text.Where(char.IsDigit).ToArray());
        if (digits == text)
        {
            return;
        }

        normalizingPartnerId = true;
        try
        {
            var selection = Math.Min(digits.Length, partnerId.SelectionStart);
            partnerId.Text = digits;
            partnerId.SelectionStart = selection;
        }
        finally
        {
            normalizingPartnerId = false;
        }
    }

    private bool TryReadPartnerSupportId(out long supportId)
    {
        supportId = 0;
        var digits = new string(partnerId.Text.Where(char.IsDigit).ToArray());
        return digits.Length == 9 &&
            long.TryParse(digits, out supportId) &&
            supportId is >= 100_000_000 and <= 999_999_999;
    }

    private void UpdateConnectButton()
    {
        connectButton.Enabled =
            !settingsBusy &&
            requestedSessionId is null &&
            viewer is null &&
            TryReadPartnerSupportId(out _);
    }

    private async Task ConnectAsync()
    {
        await ConnectAsync(null);
    }

    private async Task ConnectAsync(string? presetCode)
    {
        if (!TryReadPartnerSupportId(out var supportId))
        {
            SetStatus(controllerStatus, "Enter a valid 9-digit Partner's Device ID.", error: true);
            UpdateConnectButton();
            return;
        }

        if (!signedIn)
        {
            pendingAction = RemoteSupportLoginReason.ControlDevice;
            pendingConnectCode = presetCode;
            LoginRequested?.Invoke(this, RemoteSupportLoginReason.ControlDevice);
            return;
        }

        if (api is null || controllerIdentity is null)
        {
            return;
        }

        string code;
        if (string.IsNullOrWhiteSpace(presetCode))
        {
            using var codeDialog = new SupportCodeDialog();
            var owner = FindForm();
            var result = owner is null
                ? codeDialog.ShowDialog()
                : codeDialog.ShowDialog(owner);
            if (result != DialogResult.OK)
            {
                UpdateConnectButton();
                return;
            }

            code = codeDialog.Code;
        }
        else
        {
            code = presetCode.Trim().ToUpperInvariant();
        }

        connectButton.Enabled = false;
        SetStatus(controllerStatus, "Validating Device ID and verification code…");
        try
        {
            var session = await api.RequestSupportSessionAsync(
                supportId,
                code,
                controllerIdentity);
            requestedSessionId = session.Id;
            SetStatus(controllerStatus, "Code accepted. Connecting to the Host…");
            sessionTimer.Start();
        }
        catch (RemoteApiException ex)
        {
            SetStatus(controllerStatus, $"Connection failed: {ex.Message}", error: true);
            UpdateConnectButton();
        }
        catch (HttpRequestException ex)
        {
            SetStatus(controllerStatus, $"Server unavailable: {ex.Message}", error: true);
            UpdateConnectButton();
        }
        catch (TaskCanceledException ex)
        {
            SetStatus(controllerStatus, $"Connection request timed out: {ex.Message}", error: true);
            UpdateConnectButton();
        }
    }

    private async Task PollAsync()
    {
        if (polling || api is null || !signedIn || closing)
        {
            return;
        }

        polling = true;
        try
        {
            if (supportEnabled)
            {
                await RefreshActiveSessionsAsync();
            }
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
        if (api is null ||
            hostIdentity is null ||
            !supportEnabled ||
            !AppPreferences.LoadOrDefault().AllowRemoteSupport ||
            activeShareSessionId is not null)
        {
            return;
        }

        try
        {
            var sessions = await api.GetActiveSessionsAsync(hostIdentity.Fingerprint);
            var session = sessions.FirstOrDefault(entry => !entry.TransferOnly);
            if (session is not null)
            {
                StartHostShare(session);
            }
        }
        catch (RemoteApiException ex)
        {
            SetStatus(hostStatus, $"Could not check active sessions: {ex.Message}", error: true);
        }
        catch (HttpRequestException ex)
        {
            SetStatus(hostStatus, $"Server unavailable: {ex.Message}", error: true);
        }
        catch (TaskCanceledException ex)
        {
            SetStatus(hostStatus, $"Session check timed out: {ex.Message}", error: true);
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
        // The Host window stays hidden for the whole connection (with a tray
        // icon for status/stop) so it never covers the shared screen.
        var autoControl = session.FullAccess;
        using var notice = new HostScreenShareForm(
            session.ControllerName,
            cancellation.Cancel,
            trustController: null,
            autoControl: autoControl,
            startHidden: true);
        using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        try
        {
            if (api is null || hostIdentity is null)
            {
                return;
            }

            using var link = await HostSessionLink.ConnectScreenAsync(
                api,
                hostIdentity,
                session.Id,
                sessionCancellation.Token);
            var connection = link.Connection;
            SessionLiveness.CancelWhenCompleted(link.ReceiveTask, sessionCancellation);
            _ = SessionLiveness.WatchAsync(
                api,
                session.Id,
                () =>
                {
                    notice.SetStatus("The session was ended. Closing...");
                    sessionCancellation.Cancel();
                },
                sessionCancellation.Token);
            notice.AttachConnection(connection);
            if (AppPreferences.LoadOrDefault().AllowFileTransferDuringRemoteSupport)
            {
                _ = link.AttachDataAsync(
                    api,
                    hostIdentity,
                    session.Id,
                    notice.AttachDataChannel,
                    notice.SetFileStatus,
                    sessionCancellation.Token);
            }
            else
            {
                notice.SetFileStatus("File transfer is turned off in Settings.");
            }
            notice.SetStatus(autoControl
                ? "Connected · full control is active for this session."
                : "Connected · press Stop to end the session.");
            try
            {
                await ScreenFrameStreamer.StreamAsync(connection, notice, sessionCancellation.Token);
            }
            finally
            {
                sessionCancellation.Cancel();
                try
                {
                    await link.ReceiveTask;
                }
                catch (Exception ex) when (
                    ex is OperationCanceledException or WebSocketException or
                        ObjectDisposedException or IOException)
                {
                }
            }
            if (!cancellation.IsCancellationRequested)
            {
                SetStatus(hostStatus, "Partner disconnected. Remote Support is still on.");
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            SetStatus(hostStatus, "Screen sharing stopped.");
        }
        catch (OperationCanceledException ex) when (!cancellation.IsCancellationRequested)
        {
            if (!sessionCancellation.IsCancellationRequested && ex is TaskCanceledException)
            {
                SetStatus(hostStatus, $"Screen connection timed out: {ex.Message}", error: true);
            }
            else
            {
                // The linked session token is cancelled when the peer closes the
                // connection or the server reports the session ended.
                SetStatus(hostStatus, "Partner disconnected. Remote Support is still on.");
            }
        }
        catch (RemoteApiException ex)
        {
            SetStatus(hostStatus, $"Screen connection was rejected: {ex.Message}", error: true);
        }
        catch (HttpRequestException ex)
        {
            SetStatus(hostStatus, $"Screen server unavailable: {ex.Message}", error: true);
        }
        catch (WebSocketException ex)
        {
            if (!cancellation.IsCancellationRequested)
            {
                SetStatus(hostStatus, $"Screen sharing disconnected: {ex.Message}", error: true);
            }
        }
        catch (InvalidOperationException ex)
        {
            SetStatus(hostStatus, $"Screen sharing failed: {ex.Message}", error: true);
        }
        finally
        {
            if (!notice.IsDisposed)
            {
                notice.Close();
            }

            if (!closing && signedIn && api is not null && hostIdentity is not null)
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
                    SetStatus(hostStatus, $"Session could not end cleanly: {ex.Message}", error: true);
                }
                catch (HttpRequestException ex)
                {
                    SetStatus(hostStatus, $"Server unavailable while ending the session: {ex.Message}", error: true);
                }
                catch (TaskCanceledException ex)
                {
                    SetStatus(hostStatus, $"Ending the session timed out: {ex.Message}", error: true);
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
                SetStatus(controllerStatus, "Connected. The Host is sharing their screen.");
                connectButton.Enabled = false;
                viewer = new ScreenViewerForm(api, controllerIdentity, sessionId);
                viewer.FormClosed += async (_, _) =>
                {
                    viewer = null;
                    if (!closing)
                    {
                        await EndControllerSessionAsync(sessionId);
                    }
                    SetStatus(controllerStatus, "Session ended. You can connect again.");
                    UpdateConnectButton();
                };
                viewer.Show(FindForm());
            }
            else if (session.Status == "Ended")
            {
                requestedSessionId = null;
                SetStatus(controllerStatus, "The Host ended the session.");
                UpdateConnectButton();
            }
            else if (session.Status == "Rejected")
            {
                requestedSessionId = null;
                SetStatus(controllerStatus, "The Host rejected the session.");
                UpdateConnectButton();
            }
            else if (session.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                requestedSessionId = null;
                SetStatus(controllerStatus, "The connection request expired.");
                UpdateConnectButton();
            }
        }
        catch (RemoteApiException ex)
        {
            requestedSessionId = null;
            SetStatus(controllerStatus, $"Could not check the session: {ex.Message}", error: true);
            UpdateConnectButton();
        }
        catch (HttpRequestException ex)
        {
            SetStatus(controllerStatus, $"Server unavailable: {ex.Message}", error: true);
        }
        catch (TaskCanceledException ex)
        {
            SetStatus(controllerStatus, $"Session check timed out: {ex.Message}", error: true);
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
            SetStatus(controllerStatus, $"Could not end the session: {ex.Message}", error: true);
        }
        catch (HttpRequestException ex)
        {
            SetStatus(controllerStatus, $"Server unavailable while ending the session: {ex.Message}", error: true);
        }
        catch (TaskCanceledException ex)
        {
            SetStatus(controllerStatus, $"Ending the session timed out: {ex.Message}", error: true);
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
        viewer?.CloseWithoutPrompt();
        viewer = null;
        activeShareCancellation?.Cancel();
        activeShareCancellation = null;
        activeShareSessionId = null;
        requestedSessionId = null;
    }

    private static string FormatSupportId(long supportId)
    {
        var text = supportId.ToString("D9");
        return $"{text[..3]} {text[3..6]} {text[6..]}";
    }

    private static void SetStatus(Label label, string text, bool error = false)
    {
        label.Text = text;
        label.ForeColor = error ? Color.FromArgb(185, 28, 28) : BodyMuted;
        label.Visible = !string.IsNullOrWhiteSpace(text);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closing = true;
            shutdownStarted = true;
            sessionTimer.Stop();
            sessionTimer.Dispose();
            hostApprovalFont.Dispose();
            toolTip.Dispose();
            StopActiveViews();
        }

        base.Dispose(disposing);
    }

    private sealed class VerificationCodeDisplay : Control
    {
        private string code = string.Empty;
        private bool revealed;

        public VerificationCodeDisplay()
        {
            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor |
                ControlStyles.UserPaint,
                true);
            BackColor = Color.Transparent;
            Font = AppTheme.Font(9.5f);
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string Code
        {
            get => code;
            set
            {
                code = value ?? string.Empty;
                Invalidate();
            }
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Revealed
        {
            get => revealed;
            set
            {
                revealed = value;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs eventArgs)
        {
            eventArgs.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            eventArgs.Graphics.Clear(Parent?.BackColor ?? AppTheme.Surface);
            if (revealed && !string.IsNullOrEmpty(code))
            {
                using var font = AppTheme.Font(14f, FontStyle.Bold);
                TextRenderer.DrawText(
                    eventArgs.Graphics,
                    code,
                    font,
                    ClientRectangle,
                    AppTheme.Accent,
                    TextFormatFlags.Left |
                    TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix);
                return;
            }

            const int diameter = 10;
            const int gap = 9;
            using var brush = new SolidBrush(HeaderMuted);
            var top = Math.Max(0, (Height - diameter) / 2);
            var count = code.Length > 0 ? code.Length : 8;
            for (var index = 0; index < count; index++)
            {
                eventArgs.Graphics.FillEllipse(
                    brush,
                    1 + (index * (diameter + gap)),
                    top,
                    diameter,
                    diameter);
            }
        }
    }

internal sealed class CodeModePicker : Control
{
    private bool hovering;
    private bool menuOpen;
    private string modeText = "Temporary Code Only";

    public CodeModePicker()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor |
            ControlStyles.UserPaint,
            true);
        AccessibleRole = AccessibleRole.ComboBox;
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        Font = AppTheme.Font(8.7f);
        TabStop = true;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ModeText
    {
        get => modeText;
        set
        {
            var next = value ?? string.Empty;
            if (modeText == next)
            {
                return;
            }

            modeText = next;
            Invalidate();
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool MenuOpen
    {
        get => menuOpen;
        set
        {
            if (menuOpen == value)
            {
                return;
            }

            menuOpen = value;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs eventArgs)
    {
        hovering = true;
        Invalidate();
        base.OnMouseEnter(eventArgs);
    }

    protected override void OnMouseLeave(EventArgs eventArgs)
    {
        hovering = false;
        Invalidate();
        base.OnMouseLeave(eventArgs);
    }

    protected override void OnGotFocus(EventArgs eventArgs)
    {
        Invalidate();
        base.OnGotFocus(eventArgs);
    }

    protected override void OnLostFocus(EventArgs eventArgs)
    {
        Invalidate();
        base.OnLostFocus(eventArgs);
    }

    protected override void OnKeyDown(KeyEventArgs eventArgs)
    {
        if (eventArgs.KeyCode is Keys.Enter or Keys.Space or Keys.Down)
        {
            eventArgs.SuppressKeyPress = true;
            OnClick(EventArgs.Empty);
            return;
        }

        base.OnKeyDown(eventArgs);
    }

    protected override void OnPaint(PaintEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Parent?.BackColor ?? AppTheme.Surface);
        if (Enabled && (hovering || menuOpen || Focused))
        {
            using var path = AppTheme.RoundedRect(
                new RectangleF(0, 0, Width - 1, Height - 1),
                5f);
            using var fill = new SolidBrush(Color.FromArgb(243, 244, 246));
            graphics.FillPath(fill, path);
        }

        var textColor = Enabled
            ? Color.FromArgb(75, 85, 99)
            : Color.FromArgb(156, 163, 175);
        TextRenderer.DrawText(
            graphics,
            modeText,
            Font,
            new Rectangle(8, 0, Math.Max(10, Width - 28), Height),
            textColor,
            TextFormatFlags.Left |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPrefix |
            TextFormatFlags.SingleLine |
            TextFormatFlags.EndEllipsis);
        using var chevron = new Pen(
            Enabled
                ? Color.FromArgb(107, 114, 128)
                : Color.FromArgb(209, 213, 219),
            1.4f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round,
        };
        var centerX = Width - 17f;
        var centerY = Height / 2f;
        graphics.DrawLines(
            chevron,
            new[]
            {
                new PointF(centerX - 4f, centerY - 2.2f),
                new PointF(centerX, centerY + 2f),
                new PointF(centerX + 4f, centerY - 2.2f),
            });

        if (Enabled && Focused && ShowFocusCues)
        {
            using var focusPath = AppTheme.RoundedRect(
                new RectangleF(1.5f, 1.5f, Width - 3f, Height - 3f),
                5f);
            using var focusPen = new Pen(Color.FromArgb(58, 123, 252), 1.3f);
            graphics.DrawPath(focusPen, focusPath);
        }
    }
}

internal sealed class CodeModeMenuRenderer : ToolStripRenderer
{
    private static readonly Color ItemText = Color.FromArgb(75, 85, 99);
    private static readonly Color Hover = Color.FromArgb(243, 244, 246);
    private static readonly Color Line = Color.FromArgb(229, 231, 235);

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs eventArgs) =>
        eventArgs.Graphics.Clear(Color.White);

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs eventArgs)
    {
        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = AppTheme.RoundedRect(
            new RectangleF(0.5f, 0.5f, eventArgs.ToolStrip.Width - 1f, eventArgs.ToolStrip.Height - 1f),
            10);
        using var pen = new Pen(Line);
        graphics.DrawPath(pen, path);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs eventArgs)
    {
        if (eventArgs.Item is not ToolStripMenuItem item)
        {
            return;
        }

        var graphics = eventArgs.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (item.Selected && item.Enabled)
        {
            using var path = AppTheme.RoundedRect(
                new RectangleF(4, 1, item.Width - 8f, item.Height - 2f),
                6);
            using var fill = new SolidBrush(Hover);
            graphics.FillPath(fill, path);
        }

        if (item.Checked)
        {
            using var brush = new SolidBrush(ItemText);
            graphics.FillEllipse(brush, 18f, (item.Height - 4f) / 2f, 4f, 4f);
        }
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs eventArgs)
    {
        TextRenderer.DrawText(
            eventArgs.Graphics,
            eventArgs.Text,
            eventArgs.TextFont,
            new Rectangle(38, 0, Math.Max(10, eventArgs.Item.Width - 46), eventArgs.Item.Height),
            eventArgs.Item.Enabled ? ItemText : Color.FromArgb(156, 163, 175),
            TextFormatFlags.Left |
            TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPrefix);
    }
}
}
