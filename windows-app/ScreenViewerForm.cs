using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class ScreenViewerForm : Form
{
    private const int MaximumFrameBytes = 4 * 1024 * 1024;
    private const int MaximumTextBytes = 4 * 1024;
    private const int MouseMoveMaxHz = 120;
    private const int SettingsPanelWidth = 310;
    private const int StatsWindowMs = 500;
    private const int StatsStaleMs = 1500;
    // How recently a frame must have arrived before its age/capture stamp is
    // reported as current latency. A static or idle stream must not feed the
    // Host a stale timestamp that looks like growing queueing delay.
    private const int FrameLagFreshMs = 600;
    private readonly RemoteApiClient api;
    private readonly DeviceIdentity identity;
    private readonly Guid sessionId;
    private readonly bool localPreview;
    private readonly bool localViewOnly;
    private readonly bool startHidden;
    private readonly bool allowTerminal;
    private readonly string hostLabel;
    private readonly string deviceName;
    private bool closingConfirmed;
    private int receiveStarted;
    private readonly CancellationTokenSource stop = new();
    private readonly CancellationToken stopToken;
    private readonly SemaphoreSlim sendGate = new(1, 1);
    private readonly ConcurrentQueue<byte[]> controlSendQueue = new();
    private readonly ConcurrentQueue<byte[]> inputSendQueue = new();
    private readonly SemaphoreSlim sendPumpSignal = new(0, 1);
    private readonly Label status;
    private readonly Label controlStatus;
    private readonly Label resolutionStatus;
    private readonly Panel header;
    private readonly TableLayoutPanel root;
    private readonly Panel viewport;
    private readonly PictureBox screen;
    private readonly Panel settingsPanel;
    private readonly ComboBox viewModeCombo;
    private readonly ComboBox mouseModeCombo;
    private readonly TrackBar sensitivityTrack;
    private readonly Label sensitivityValue;
    private readonly CheckBox invertScroll;
    private readonly HashSet<int> pressedKeys = [];
    private readonly HashSet<string> pressedButtons = [];
    private Size hostResolution = Size.Empty;
    private ViewMode viewMode = ViewMode.Host;
    private MouseMode mouseMode = MouseMode.Direct;
    private double pointerX = 0.5;
    private double pointerY = 0.5;
    private double sensitivity = 1.0;
    private bool suppressViewModeChange;
    private bool suppressMouseModeChange;
    private bool userSizedWindow;
    private bool fullScreen;
    private bool suppressNextTouchpadMove;
    private FormBorderStyle previousBorderStyle;
    private FormWindowState previousWindowState;
    private Point lastTouchpadPoint;
    private double lastPointerX = 0.5;
    private double lastPointerY = 0.5;
    private volatile bool controlEnabled;
    private byte[]? pendingMouseMove;
    private int sendPumpStarted;
    private long lastMouseMoveSentAt;
    private WebSocket? socket;
    private SessionDataChannel? dataChannel;
    private Action? dataChannelClosedHandler;
    private FileTransferForm? transferForm;
    private TerminalManagerForm? terminalForm;
    private bool pendingTerminalShow;
    private ClipboardFileSync? clipboardSync;
    private bool pendingTransferShow;
    private bool fileTransferUnavailable;
    private FlowLayoutPanel actionsBar = null!;
    private FlatButton fileButton = null!;
    private FlatButton terminalButton = null!;
    private H264VideoPipeline? h264Pipeline;
    private Bitmap? pendingDecodedFrame;
    private int decodedFramePostQueued;
    private int h264Failures;
    private int protocolFallbackRequested;
    private string activeCodec = "JPEG";
    private long statsWindowStarted;
    private long statsWindowBytes;
    private long statsWindowPresentedBase;
    private long h264PresentedFrames;
    private int statsWindowJpegFrames;
    private long statsLastActivityAt;
    private double measuredRecvFps;
    private double measuredMbps;
    private volatile int measuredRttMs = -1;
    private readonly ConcurrentDictionary<long, long> pendingProbes = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<RemotePowerResult>> pendingPowerRequests = new();
    private long latencyProbeId;
    private long lastKeyFrameRequestAt;
    private int lastReportedDroppedFrames;
    private int latestFrameHostMs16;
    private long latestFrameHostAt;
    private readonly HashSet<ShortcutChord> controllerShortcutChords = [];
    private readonly Dictionary<ShortcutChord, KeyboardShortcutAction> functionShortcutActions = [];

    public ScreenViewerForm(
        RemoteApiClient api,
        DeviceIdentity identity,
        Guid sessionId,
        bool localPreview = false,
        bool localViewOnly = false,
        string? hostLabel = null,
        bool startHidden = false,
        bool allowTerminal = false,
        string? deviceName = null)
    {
        this.api = api;
        this.identity = identity;
        this.sessionId = sessionId;
        this.localPreview = localPreview;
        this.localViewOnly = localViewOnly;
        this.startHidden = startHidden;
        this.allowTerminal = allowTerminal && !localPreview && !localViewOnly;
        stopToken = stop.Token;
        this.hostLabel = hostLabel ?? (localPreview ? "this PC" : "the Host");
        this.deviceName = string.IsNullOrWhiteSpace(deviceName)
            ? this.hostLabel
            : deviceName.Trim();
        Text = localPreview
            ? localViewOnly ? "NexaDesk - Local View" : "NexaDesk - Local Desktop"
            : "NexaDesk - Screen View";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(920, 520);
        ClientSize = new Size(1180, 760);
        BackColor = AppTheme.Canvas;
        Font = AppTheme.Font(9.5f);
        KeyPreview = true;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        if (startHidden)
        {
            ShowInTaskbar = false;
        }
        LoadKeyboardShortcuts();

        root = new TableLayoutPanel
        {
            BackColor = AppTheme.Canvas,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            RowCount = 2,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);

        header = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
            Padding = new Padding(18, 10, 12, 8),
        };
        root.Controls.Add(header, 0, 0);
        root.SetColumnSpan(header, 2);

        status = new Label
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            AutoEllipsis = true,
            Font = AppTheme.Font(10, FontStyle.Bold),
            ForeColor = AppTheme.Text,
            Location = new Point(18, 12),
            Size = new Size(600, 24),
            Text = localPreview
                ? localViewOnly ? "Starting local view mode..." : "Starting the local desktop..."
                : "Connecting to the Host...",
        };
        header.Controls.Add(status);
        controlStatus = new Label
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            AutoEllipsis = true,
            Font = AppTheme.Font(8.8f),
            ForeColor = AppTheme.Muted,
            Location = new Point(18, 39),
            Size = new Size(600, 22),
            Text = localPreview
                ? localViewOnly
                    ? "Local view · control is disabled for this PC."
                    : "Local desktop · control is disabled for this PC."
                : "Connecting control...",
        };
        header.Controls.Add(controlStatus);
        resolutionStatus = new Label
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            AutoSize = false,
            Font = AppTheme.Font(8.4f),
            ForeColor = AppTheme.Muted,
            Size = new Size(222, 20),
            Text = localPreview ? "Waiting for the local screen..." : "Waiting for the Host resolution...",
            TextAlign = ContentAlignment.MiddleRight,
        };
        header.Controls.Add(resolutionStatus);

        actionsBar = new FlowLayoutPanel
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            FlowDirection = FlowDirection.LeftToRight,
            Size = new Size(658, 38),
            WrapContents = false,
        };
        fileButton = new FlatButton
        {
            Glyph = "\uE8B7",
            Enabled = false,
            Margin = new Padding(0, 0, 6, 0),
            Size = new Size(104, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Files",
        };
        fileButton.Click += (_, _) => ShowFileTransfer();
        terminalButton = new FlatButton
        {
            Glyph = "\uE756",
            Enabled = false,
            Margin = new Padding(0, 0, 6, 0),
            Size = new Size(116, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Terminal",
        };
        terminalButton.Click += (_, _) => _ = TryShowTerminalWindow(out _);
        var fitButton = new FlatButton
        {
            Glyph = "\uE9A6",
            Margin = new Padding(0, 0, 6, 0),
            Size = new Size(76, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Fit",
        };
        fitButton.Click += (_, _) => SetViewMode(ViewMode.Fit);
        var actualButton = new FlatButton
        {
            Margin = new Padding(0, 0, 6, 0),
            Size = new Size(80, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "1:1",
        };
        actualButton.Click += (_, _) => SetViewMode(ViewMode.Host);
        var settingsButton = new FlatButton
        {
            Glyph = "\uE713",
            Margin = new Padding(0, 0, 6, 0),
            Size = new Size(124, 34),
            Style = FlatButtonStyle.Ghost,
            Text = "Settings",
        };
        settingsButton.Click += (_, _) => ToggleSettingsPanel();
        var closeButton = new FlatButton
        {
            Margin = Padding.Empty,
            Size = new Size(96, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Close",
        };
        closeButton.Click += (_, _) => Close();
        actionsBar.Controls.Add(fileButton);
        actionsBar.Controls.Add(terminalButton);
        actionsBar.Controls.Add(fitButton);
        actionsBar.Controls.Add(actualButton);
        actionsBar.Controls.Add(settingsButton);
        actionsBar.Controls.Add(closeButton);
        header.Controls.Add(actionsBar);
        header.Resize += (_, _) =>
        {
            actionsBar.Location = new Point(
                Math.Max(8, header.ClientSize.Width - actionsBar.Width - 10),
                9);
            resolutionStatus.Location = new Point(
                Math.Max(8, actionsBar.Left - resolutionStatus.Width - 10),
                11);
            var labelWidth = Math.Max(120, resolutionStatus.Left - 28);
            status.Width = labelWidth;
            controlStatus.Width = labelWidth;
        };

        viewport = new Panel
        {
            AutoScroll = false,
            BackColor = Color.FromArgb(15, 23, 42),
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
        };
        screen = new FocusablePictureBox
        {
            BackColor = Color.FromArgb(15, 23, 42),
            Location = Point.Empty,
            SizeMode = PictureBoxSizeMode.Zoom,
        };
        screen.MouseMove += (_, eventArgs) => SendMouseMove(eventArgs.Location);
        screen.MouseDown += (_, eventArgs) =>
        {
            screen.Focus();
            screen.Capture = true;
            SendMouseButton(eventArgs.Button, down: true, eventArgs.Location);
        };
        screen.MouseUp += (_, eventArgs) =>
        {
            SendMouseButton(eventArgs.Button, down: false, eventArgs.Location);
            screen.Capture = false;
        };
        screen.MouseWheel += (_, eventArgs) => SendWheel(eventArgs.Delta, eventArgs.Location);
        screen.MouseCaptureChanged += (_, _) =>
        {
            if (!screen.Capture)
            {
                ReleasePressedButtons();
            }
        };
        viewport.Controls.Add(screen);
        root.Controls.Add(viewport, 0, 1);

        var settings = BuildSettingsPanel();
        settingsPanel = settings.Panel;
        viewModeCombo = settings.ViewMode;
        mouseModeCombo = settings.MouseMode;
        sensitivityTrack = settings.Sensitivity;
        sensitivityValue = settings.SensitivityValue;
        invertScroll = settings.InvertScroll;
        root.Controls.Add(settingsPanel, 1, 1);
        header.SizeChanged += (_, _) => UpdateResolutionStatus();
        viewport.Resize += (_, _) => UpdateResolutionStatus();

        Shown += (_, _) => StartReceive();
        KeyDown += OnKeyDown;
        KeyUp += OnKeyUp;
        Deactivate += (_, _) => ReleasePressedInput();
        FormClosing += (_, eventArgs) =>
        {
            if (!closingConfirmed && eventArgs.CloseReason == CloseReason.UserClosing)
            {
                var result = MessageBox.Show(
                    this,
                    $"Disconnect from {hostLabel}?",
                    "Disconnect",
                    MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Question);
                if (result != DialogResult.OK)
                {
                    eventArgs.Cancel = true;
                    return;
                }
                closingConfirmed = true;
            }

            pressedKeys.Clear();
            pressedButtons.Clear();
            DisposeDataChannelUi();
            FailPendingPowerRequests("The session was closed before the Host replied.");
            stop.Cancel();
            socket?.Abort();
        };
        FormClosed += (_, _) =>
        {
            var pipeline = Interlocked.Exchange(ref h264Pipeline, null);
            pipeline?.Dispose();
            Interlocked.Exchange(ref pendingDecodedFrame, null)?.Dispose();
            screen.Image?.Dispose();
            // The stop CTS is intentionally left undisposed: receive, send,
            // feedback, decode and data-channel tasks may still be unwinding
            // and registering the cached stopToken must never throw.
        };
    }

    private (
        Panel Panel,
        ComboBox ViewMode,
        ComboBox MouseMode,
        TrackBar Sensitivity,
        Label SensitivityValue,
        CheckBox InvertScroll) BuildSettingsPanel()
    {
        ComboBox modeCombo;
        ComboBox pointerCombo;
        TrackBar sensitivityBar;
        Label sensitivityLabel;
        CheckBox invertCheck;
        var panel = new Panel
        {
            BackColor = AppTheme.Surface,
            Dock = DockStyle.Fill,
            Padding = new Padding(20, 18, 20, 18),
            Visible = false,
        };

        var content = new FlowLayoutPanel
        {
            AutoScroll = true,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
        };
        panel.Controls.Add(content);

        var heading = AppTheme.Label("Display & mouse", 12f, AppTheme.Text, FontStyle.Bold);
        heading.Margin = new Padding(0, 0, 0, 4);
        content.Controls.Add(heading);
        var subtitle = new Label
        {
            AutoEllipsis = true,
            Font = AppTheme.Font(8.6f),
            ForeColor = AppTheme.Muted,
            Margin = new Padding(0, 0, 0, 14),
            Size = new Size(258, 36),
            Text = "Choose how the Host screen is shown and how input is sent.",
        };
        content.Controls.Add(subtitle);

        content.Controls.Add(CreateFieldLabel("View mode"));
        modeCombo = AppTheme.Combo();
        modeCombo.Items.AddRange(new object[]
        {
            "Follow Host resolution",
            "Fit window",
            "100%",
            "75%",
            "50%",
        });
        modeCombo.Margin = new Padding(0, 0, 0, 12);
        modeCombo.SelectedIndex = 0;
        modeCombo.Width = 258;
        modeCombo.SelectedIndexChanged += (_, _) =>
        {
            if (!suppressViewModeChange)
            {
                SetViewMode(modeCombo.SelectedIndex switch
                {
                    0 => ViewMode.Host,
                    2 => ViewMode.Percent100,
                    3 => ViewMode.Percent75,
                    4 => ViewMode.Percent50,
                    _ => ViewMode.Fit,
                });
            }
        };
        content.Controls.Add(modeCombo);

        var hostInfo = new Label
        {
            AutoEllipsis = true,
            Font = AppTheme.Font(8.5f),
            ForeColor = AppTheme.Muted,
            Margin = new Padding(0, 0, 0, 16),
            Size = new Size(258, 36),
            Text = "The Host resolution has not been received yet.",
        };
        content.Controls.Add(hostInfo);
        modeCombo.Tag = hostInfo;

        content.Controls.Add(CreateSeparator());

        content.Controls.Add(CreateFieldLabel("Mouse mode"));
        pointerCombo = AppTheme.Combo();
        pointerCombo.Items.AddRange(new object[]
        {
            "Direct mouse",
            "Touchpad (phone/tablet)",
        });
        pointerCombo.Margin = new Padding(0, 0, 0, 6);
        pointerCombo.SelectedIndex = 0;
        pointerCombo.Width = 258;
        pointerCombo.SelectedIndexChanged += (_, _) =>
        {
            if (!suppressMouseModeChange)
            {
                SetMouseMode(pointerCombo.SelectedIndex == 1 ? MouseMode.Touchpad : MouseMode.Direct);
            }
        };
        content.Controls.Add(pointerCombo);

        var mouseHint = new Label
        {
            Font = AppTheme.Font(8.4f),
            ForeColor = AppTheme.Muted,
            Margin = new Padding(0, 0, 0, 12),
            Size = new Size(258, 52),
            Text = "Direct mouse maps the cursor position. Touchpad moves the pointer relatively, which suits phones or tablets.",
        };
        content.Controls.Add(mouseHint);

        content.Controls.Add(CreateFieldLabel("Touchpad sensitivity"));
        sensitivityBar = new TrackBar
        {
            LargeChange = 25,
            Margin = new Padding(0, 0, 0, 0),
            Maximum = 200,
            Minimum = 50,
            SmallChange = 10,
            TickFrequency = 50,
            TickStyle = TickStyle.None,
            Value = 100,
            Width = 258,
        };
        sensitivityLabel = AppTheme.MutedLabel("100%", 8.5f);
        sensitivityBar.Scroll += (_, _) =>
        {
            sensitivity = sensitivityBar.Value / 100d;
            sensitivityLabel.Text = $"{sensitivityBar.Value}%";
        };
        content.Controls.Add(sensitivityBar);
        content.Controls.Add(sensitivityLabel);

        invertCheck = new CheckBox
        {
            AutoSize = true,
            Font = AppTheme.Font(9),
            Margin = new Padding(0, 10, 0, 12),
            Text = "Invert scroll direction",
        };
        invertCheck.CheckedChanged += (_, _) => invertScrollChecked = invertCheck.Checked;
        content.Controls.Add(invertCheck);

        var centerButton = new FlatButton
        {
            Glyph = "\uE81C",
            Margin = new Padding(0, 0, 0, 8),
            Size = new Size(150, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Center pointer",
        };
        centerButton.Click += (_, _) => ResetTouchpadPointer();
        content.Controls.Add(centerButton);

        var fullScreenButton = new FlatButton
        {
            Glyph = "\uE740",
            Margin = new Padding(0, 0, 0, 12),
            Size = new Size(150, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Full screen",
        };
        fullScreenButton.Click += (_, _) => ToggleFullScreen();
        content.Controls.Add(fullScreenButton);

        content.Controls.Add(CreateSeparator());
        var shortcutHint = new Label
        {
            Font = AppTheme.Font(8.3f),
            ForeColor = AppTheme.Muted,
            Margin = new Padding(0, 0, 0, 0),
            Size = new Size(258, 48),
            Text = "F11: full screen · Esc: leave full screen. These settings only affect the view window.",
        };
        content.Controls.Add(shortcutHint);

        panel.Resize += (_, _) =>
        {
            var width = Math.Max(220, panel.ClientSize.Width - 44);
            foreach (Control control in content.Controls)
            {
                if (control is ComboBox or TrackBar or Label or CheckBox or FlatButton)
                {
                    control.Width = Math.Min(width, control.MaximumSize.Width > 0
                        ? control.MaximumSize.Width
                        : width);
                }
            }
        };
        return (panel, modeCombo, pointerCombo, sensitivityBar, sensitivityLabel, invertCheck);
    }

    private static Label CreateFieldLabel(string text)
    {
        var label = AppTheme.Label(text, 8.7f, AppTheme.Text, FontStyle.Bold);
        label.Margin = new Padding(0, 0, 0, 5);
        return label;
    }

    private static Panel CreateSeparator() => new()
    {
        BackColor = AppTheme.Border,
        Height = 1,
        Margin = new Padding(0, 6, 0, 14),
        Width = 258,
    };

    private void ToggleSettingsPanel()
    {
        settingsPanel.Visible = !settingsPanel.Visible;
        root.ColumnStyles[1].Width = settingsPanel.Visible ? SettingsPanelWidth : 0;
        if (settingsPanel.Visible)
        {
            sensitivityTrack.Value = (int)Math.Round(sensitivity * 100);
            sensitivityValue.Text = $"{sensitivityTrack.Value}%";
            invertScroll.Checked = invertScrollChecked;
        }
        if (viewMode == ViewMode.Host && !hostResolution.IsEmpty)
        {
            FitWindowToHost(hostResolution);
        }
        ApplyScreenLayout();
    }

    private bool invertScrollChecked;

    private void SetViewMode(ViewMode mode)
    {
        viewMode = mode;
        suppressViewModeChange = true;
        viewModeCombo.SelectedIndex = mode switch
        {
            ViewMode.Host => 0,
            ViewMode.Fit => 1,
            ViewMode.Percent100 => 2,
            ViewMode.Percent75 => 3,
            ViewMode.Percent50 => 4,
            _ => 1,
        };
        suppressViewModeChange = false;

        if (mode == ViewMode.Host && !hostResolution.IsEmpty)
        {
            FitWindowToHost(hostResolution);
        }

        ApplyScreenLayout();
        UpdateResolutionStatus();
    }

    private void ApplyScreenLayout()
    {
        var fit = viewMode == ViewMode.Fit;
        viewport.AutoScroll = !fit;
        screen.Dock = fit ? DockStyle.Fill : DockStyle.None;
        screen.Location = Point.Empty;
        if (fit)
        {
            screen.SizeMode = PictureBoxSizeMode.Zoom;
            screen.Size = viewport.ClientSize;
            return;
        }

        if (hostResolution.IsEmpty)
        {
            screen.SizeMode = PictureBoxSizeMode.StretchImage;
            return;
        }

        var scale = viewMode switch
        {
            ViewMode.Host => 1d,
            ViewMode.Percent100 => 1d,
            ViewMode.Percent75 => 0.75d,
            ViewMode.Percent50 => 0.5d,
            _ => 1d,
        };
        screen.SizeMode = scale == 1d
            ? PictureBoxSizeMode.Normal
            : PictureBoxSizeMode.StretchImage;
        screen.Size = new Size(
            Math.Max(1, (int)Math.Round(hostResolution.Width * scale)),
            Math.Max(1, (int)Math.Round(hostResolution.Height * scale)));
        UpdateResolutionStatus();
    }

    private void FitWindowToHost(Size resolution)
    {
        if (resolution.IsEmpty)
        {
            return;
        }

        userSizedWindow = true;
        var working = Screen.FromControl(this).WorkingArea;
        var maxWidth = Math.Max(640, working.Width - 80);
        var maxHeight = Math.Max(480, working.Height - 120);
        var headerHeight = fullScreen ? 0 : header.Height;
        var width = Math.Min(resolution.Width, maxWidth);
        var height = Math.Min(resolution.Height + headerHeight, maxHeight);
        ClientSize = new Size(
            Math.Max(640, width + (settingsPanel.Visible ? SettingsPanelWidth : 0)),
            Math.Max(480, height));
        CenterToScreen();
    }

    private void SizeWindowToHostAspect(Size resolution)
    {
        if (resolution.IsEmpty || userSizedWindow)
        {
            return;
        }

        var working = Screen.FromControl(this).WorkingArea;
        var maxWidth = Math.Max(640, working.Width - 100);
        var maxHeight = Math.Max(480, working.Height - 140);
        var scale = Math.Min(
            1d,
            Math.Min(
                (maxWidth - SettingsPanelWidth) / (double)resolution.Width,
                (maxHeight - header.Height) / (double)resolution.Height));
        scale = Math.Max(0.35d, scale);
        var viewportWidth = Math.Max(640, (int)Math.Round(resolution.Width * scale));
        var viewportHeight = Math.Max(420, (int)Math.Round(resolution.Height * scale));
        ClientSize = new Size(viewportWidth, viewportHeight + header.Height);
        CenterToScreen();
    }

    private void SetMouseMode(MouseMode mode)
    {
        mouseMode = mode;
        suppressMouseModeChange = true;
        mouseModeCombo.SelectedIndex = mode == MouseMode.Touchpad ? 1 : 0;
        suppressMouseModeChange = false;
        if (mode == MouseMode.Touchpad)
        {
            ResetTouchpadPointer();
        }
    }

    private void ResetTouchpadPointer()
    {
        pointerX = 0.5;
        pointerY = 0.5;
        lastTouchpadPoint = new Point(screen.ClientSize.Width / 2, screen.ClientSize.Height / 2);
        suppressNextTouchpadMove = true;
        if (!screen.IsDisposed && screen.IsHandleCreated)
        {
            Cursor.Position = screen.PointToScreen(lastTouchpadPoint);
        }
        if (controlEnabled)
        {
            QueueMouseMove(pointerX, pointerY);
        }
    }

    private async Task ReceiveScreenAsync()
    {
        try
        {
            var directSocket = await DirectSessionClient.TryConnectAsync(
                api,
                sessionId,
                identity,
                "screen",
                waitForRegistration: true,
                registrationWait: TimeSpan.FromMilliseconds(1600),
                stopToken);
            var screenDirect = directSocket is not null;
            socket = directSocket ?? await api.ConnectScreenAsync(
                sessionId,
                identity,
                DeviceKeyRole.Controller,
                stopToken);
            PostToUi(() =>
            {
                if (!IsDisposed && !Disposing)
                {
                    fileButton.Enabled = true;
                }
            });
            SetStatus(
                localPreview
                    ? localViewOnly
                        ? "Connected · local view is active."
                        : "Connected · local desktop is active."
                    : screenDirect
                        ? "Connected · direct peer-to-peer screen sharing is active."
                        : "Connected · screen sharing is active.");
            _ = SessionLiveness.WatchAsync(
                api,
                sessionId,
                () => PostToUi(() =>
                {
                    if (stop.IsCancellationRequested || IsDisposed || Disposing)
                    {
                        return;
                    }

                    SetStatus("The session has ended.");
                    CloseWithoutPrompt();
                }),
                stopToken);
            var statsStarted = Environment.TickCount64;
            statsWindowStarted = statsStarted;
            statsWindowBytes = 0;
            statsWindowPresentedBase = Interlocked.Read(ref h264PresentedFrames);
            statsWindowJpegFrames = 0;
            Volatile.Write(ref statsLastActivityAt, statsStarted);
            Volatile.Write(ref measuredRecvFps, 0d);
            measuredMbps = 0;
            EnsureSendPump();
            if (!startHidden)
            {
                await SendScreenProtocolRequestAsync(2);
                _ = FeedbackLoopAsync(stopToken);
                _ = AttachDataChannelAsync(screenDirect);
            }
            var buffer = new byte[32 * 1024];

            while (socket.State == WebSocketState.Open && !stop.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer.AsMemory(), stopToken);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    SetStatus("The Host stopped sharing the screen.");
                    SetControlState(enabled: false);
                    return;
                }

                var messageType = result.MessageType;
                using var message = new MemoryStream();
                while (true)
                {
                    if (messageType == WebSocketMessageType.Binary &&
                        message.Length + result.Count > MaximumFrameBytes)
                    {
                        throw new WebSocketException("The screen frame exceeds the allowed size.");
                    }
                    if (messageType == WebSocketMessageType.Text &&
                        message.Length + result.Count > MaximumTextBytes)
                    {
                        throw new WebSocketException("The control message exceeds the allowed size.");
                    }

                    message.Write(buffer, 0, result.Count);
                    if (result.EndOfMessage)
                    {
                        break;
                    }

                    result = await socket.ReceiveAsync(buffer.AsMemory(), stopToken);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        SetStatus("The Host stopped sharing the screen.");
                        SetControlState(enabled: false);
                        return;
                    }
                    if (result.MessageType != messageType)
                    {
                        throw new WebSocketException("The server mixed screen and control message types.");
                    }
                }

                if (messageType == WebSocketMessageType.Binary)
                {
                    // Hidden power sessions never show a viewer; read and drop
                    // screen frames so the Host stream cannot stall the channel.
                    if (!startHidden)
                    {
                        await HandleFrameAsync(message.ToArray());
                    }
                }
                else if (messageType == WebSocketMessageType.Text)
                {
                    HandleControlMessage(message.ToArray());
                }
                else
                {
                    throw new WebSocketException("The server sent an unsupported message format.");
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        catch (RemoteApiException ex)
        {
            SetStatus($"Connection refused: {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            SetStatus($"The server is unreachable: {ex.Message}");
        }
        catch (WebSocketException ex)
        {
            if (!stop.IsCancellationRequested)
            {
                SetStatus($"Screen sharing disconnected: {ex.Message}");
            }
        }
        catch (ArgumentException ex)
        {
            SetStatus($"Invalid screen frame: {ex.Message}");
        }
        catch (TaskCanceledException ex)
        {
            SetStatus($"Connection timed out: {ex.Message}");
        }
        finally
        {
            FailPendingPowerRequests("The screen connection closed before the Host replied.");
            SetControlState(enabled: false);
            socket?.Dispose();
        }
    }

    public bool CanRequestPowerAction =>
        !localPreview &&
        !localViewOnly &&
        controlEnabled &&
        !stop.IsCancellationRequested &&
        socket is { State: WebSocketState.Open };

    public void StartHiddenSession()
    {
        if (!startHidden || IsDisposed || Disposing)
        {
            return;
        }
        _ = Handle;
        StartReceive();
    }

    private void StartReceive()
    {
        if (Interlocked.Exchange(ref receiveStarted, 1) != 0)
        {
            return;
        }
        _ = Task.Run(ReceiveScreenAsync);
    }

    public async Task<bool> WaitForControlEnabledAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (localPreview || localViewOnly || stop.IsCancellationRequested)
        {
            return false;
        }
        var deadline = Environment.TickCount64 + (long)Math.Max(0, timeout.TotalMilliseconds);
        while (!stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            if (controlEnabled && socket is { State: WebSocketState.Open })
            {
                return true;
            }

            var remaining = deadline - Environment.TickCount64;
            if (remaining <= 0)
            {
                return false;
            }

            try
            {
                await Task.Delay((int)Math.Min(100, remaining), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        return false;
    }

    public async Task<bool> WaitForTerminalReadyAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (!allowTerminal || localPreview || localViewOnly)
        {
            return false;
        }
        var deadline = Environment.TickCount64 + (long)Math.Max(0, timeout.TotalMilliseconds);
        while (!stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            if (controlEnabled && dataChannel is { IsOpen: true })
            {
                return true;
            }
            if (IsDisposed || Disposing)
            {
                return false;
            }

            var remaining = deadline - Environment.TickCount64;
            if (remaining <= 0)
            {
                return false;
            }

            try
            {
                await Task.Delay((int)Math.Min(100, remaining), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        return false;
    }

    public async Task<RemotePowerResult> RequestPowerActionAsync(
        RemotePowerAction action,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (localPreview || localViewOnly)
        {
            return RemotePowerResult.Failure("Restart and Shut Down are only available for another PC.");
        }
        if (!controlEnabled)
        {
            return RemotePowerResult.Failure("Full control is not active for this session.");
        }
        var currentSocket = socket;
        if (stop.IsCancellationRequested || currentSocket is null || currentSocket.State != WebSocketState.Open)
        {
            return RemotePowerResult.Failure("The screen connection is not ready.");
        }

        var requestId = Guid.NewGuid().ToString("D");
        var completion = new TaskCompletionSource<RemotePowerResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (!pendingPowerRequests.TryAdd(requestId, completion))
        {
            return RemotePowerResult.Failure("Could not send the power request.");
        }
        if (!controlEnabled || stop.IsCancellationRequested || currentSocket.State != WebSocketState.Open)
        {
            pendingPowerRequests.TryRemove(requestId, out _);
            return RemotePowerResult.Failure(!controlEnabled
                ? "Full control is not active for this session."
                : "The screen connection is not ready.");
        }

        try
        {
            EnqueueControlSend(JsonSerializer.SerializeToUtf8Bytes(new
            {
                type = "power-request",
                requestId,
                action = RemotePowerProtocol.ToWire(action),
            }));
            SetStatus(action == RemotePowerAction.Restart
                ? "Sending restart request to the Host..."
                : "Sending shut down request to the Host...");
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopToken, cancellationToken);
            var result = await completion.Task.WaitAsync(timeout, linked.Token).ConfigureAwait(false);
            SetStatus(result.Message);
            return result;
        }
        catch (TimeoutException)
        {
            return RemotePowerResult.Failure(
                "The Host did not reply in time. The PC may still restart or shut down; check it before trying again.");
        }
        catch (OperationCanceledException)
        {
            return RemotePowerResult.Failure(
                stop.IsCancellationRequested
                    ? "The session closed before the Host replied."
                    : "The power request was cancelled.");
        }
        finally
        {
            pendingPowerRequests.TryRemove(requestId, out _);
        }
    }

    private void FailPendingPowerRequests(string message)
    {
        foreach (var entry in pendingPowerRequests)
        {
            if (pendingPowerRequests.TryRemove(entry.Key, out var completion))
            {
                completion.TrySetResult(RemotePowerResult.Failure(message));
            }
        }
    }

    private void HandleControlMessage(byte[] payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String)
            {
                return;
            }

            if (type.GetString() == "control" &&
                root.TryGetProperty("enabled", out var enabled) &&
                enabled.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                SetControlState(enabled.GetBoolean());
                return;
            }

            if (type.GetString() == "screen-protocol" &&
                root.TryGetProperty("version", out var version) &&
                version.TryGetInt32(out var versionValue) &&
                versionValue == 1)
            {
                SetStatus("The Host is using JPEG streaming.");
                return;
            }

            if (type.GetString() == "latency-probe" &&
                root.TryGetProperty("id", out var probeIdElement) &&
                probeIdElement.ValueKind == JsonValueKind.Number &&
                probeIdElement.TryGetInt64(out var probeId) &&
                pendingProbes.TryRemove(probeId, out var sentAt))
            {
                var rtt = Environment.TickCount64 - sentAt;
                if (rtt is >= 0 and <= 60_000)
                {
                    measuredRttMs = (int)rtt;
                }
                return;
            }

            if (type.GetString() == "power-result" &&
                root.TryGetProperty("requestId", out var powerRequestIdElement) &&
                powerRequestIdElement.ValueKind == JsonValueKind.String &&
                powerRequestIdElement.GetString() is { Length: > 0 and <= 64 } powerRequestId &&
                root.TryGetProperty("action", out var powerActionElement) &&
                powerActionElement.ValueKind == JsonValueKind.String &&
                RemotePowerProtocol.TryParseAction(powerActionElement.GetString(), out _) &&
                root.TryGetProperty("ok", out var okElement) &&
                okElement.ValueKind is JsonValueKind.True or JsonValueKind.False &&
                root.TryGetProperty("message", out var messageElement) &&
                messageElement.ValueKind == JsonValueKind.String)
            {
                var resultOk = okElement.GetBoolean();
                var resultMessage = RemotePowerProtocol.LimitMessage(
                    messageElement.GetString() ?? string.Empty,
                    resultOk);
                if (pendingPowerRequests.TryRemove(powerRequestId, out var powerCompletion))
                {
                    powerCompletion.TrySetResult(new RemotePowerResult(
                        resultOk,
                        resultMessage));
                }
            }
        }
        catch (JsonException)
        {
            SetStatus("The server sent an invalid control message.");
        }
    }

    private async Task AttachDataChannelAsync(bool preferDirect)
    {
        SessionDataChannel? channel = null;
        try
        {
            WebSocket? dataSocket = null;
            if (preferDirect)
            {
                dataSocket = await DirectSessionClient.TryConnectAsync(
                    api,
                    sessionId,
                    identity,
                    "data",
                    waitForRegistration: false,
                    registrationWait: TimeSpan.Zero,
                    stopToken).ConfigureAwait(false);
            }

            dataSocket ??= await api.ConnectDataAsync(
                sessionId,
                identity,
                DeviceKeyRole.Controller,
                stopToken).ConfigureAwait(false);
            channel = new SessionDataChannel(dataSocket);
            var attached = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var posted = PostToUi(() =>
            {
                if (stop.IsCancellationRequested || IsDisposed || Disposing)
                {
                    attached.TrySetResult(false);
                    return;
                }

                dataChannel = channel;
                dataChannelClosedHandler = () => PostToUi(() =>
                {
                    if (ReferenceEquals(dataChannel, channel))
                    {
                        UpdateTerminalAvailability();
                    }
                });
                channel.Closed += dataChannelClosedHandler;
                fileTransferUnavailable = false;
                transferForm = new FileTransferForm(
                    channel,
                    "Host",
                    GetTransferBudgetBytesPerSecond);
                if (!localPreview)
                {
                    clipboardSync = new ClipboardFileSync(
                        transferForm.Session,
                        SetStatus);
                    clipboardSync.Start(announceCurrent: false);
                }
                if (pendingTransferShow)
                {
                    pendingTransferShow = false;
                    transferForm.ShowWindow();
                }
                fileButton.Enabled = true;
                UpdateTerminalAvailability();
                attached.TrySetResult(true);
            });
            if (!posted)
            {
                attached.TrySetResult(false);
            }

            var ready = false;
            try
            {
                ready = await attached.Task.WaitAsync(stopToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

            if (!ready || stop.IsCancellationRequested)
            {
                PostToUi(DisposeDataChannelUi);
                channel.Dispose();
                return;
            }

            _ = channel.ReceiveAsync(stopToken);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            channel?.Dispose();
        }
        catch (Exception ex) when (
            ex is RemoteApiException or HttpRequestException or WebSocketException or
                TaskCanceledException or InvalidOperationException or ObjectDisposedException)
        {
            channel?.Dispose();
            PostToUi(() =>
            {
                pendingTransferShow = false;
                fileTransferUnavailable = true;
                if (!IsDisposed && !Disposing)
                {
                    fileButton.Enabled = false;
                    UpdateTerminalAvailability();
                }
            });
            SetStatus(allowTerminal
                ? $"File transfer and Terminal are unavailable: {ex.Message}"
                : $"File transfer is unavailable: {ex.Message}");
        }
    }

    private void DisposeDataChannelUi()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        clipboardSync?.Dispose();
        clipboardSync = null;
        pendingTransferShow = false;
        pendingTerminalShow = false;
        fileTransferUnavailable = true;
        var activeTerminal = terminalForm;
        terminalForm = null;
        activeTerminal?.Shutdown();
        transferForm?.Shutdown();
        transferForm = null;
        if (dataChannel is not null)
        {
            if (dataChannelClosedHandler is not null)
            {
                dataChannel.Closed -= dataChannelClosedHandler;
                dataChannelClosedHandler = null;
            }
            dataChannel.Dispose();
            dataChannel = null;
        }
        fileButton.Enabled = false;
        terminalButton.Enabled = false;
    }

    public void ShowTransferWindow() => ShowFileTransfer();

    public bool TryShowTerminalWindow(out string error)
    {
        error = string.Empty;
        if (IsDisposed || Disposing)
        {
            error = "The session is closing.";
            return false;
        }
        if (InvokeRequired)
        {
            PostToUi(() => TryShowTerminalWindow(out _));
            return true;
        }
        if (!allowTerminal || localPreview || localViewOnly)
        {
            error = "Remote terminal is only available for another PC with full control.";
            SetStatus(error);
            return false;
        }
        if (terminalForm is { IsDisposed: false } existing)
        {
            existing.ShowWindow();
            return true;
        }
        if (!controlEnabled)
        {
            error = "Full control is required for Remote terminal. Reconnect with full control before opening Terminal.";
            SetStatus(error);
            return false;
        }
        if (dataChannel is not { IsOpen: true })
        {
            pendingTerminalShow = true;
            SetStatus("Preparing the remote terminal connection...");
            return true;
        }

        ShowTerminalFormNow();
        return true;
    }

    private bool CanUseTerminal =>
        allowTerminal &&
        !localPreview &&
        !localViewOnly &&
        controlEnabled &&
        !stop.IsCancellationRequested &&
        dataChannel is { IsOpen: true };

    private string TerminalUnavailableReason()
    {
        if (!allowTerminal || localPreview || localViewOnly)
        {
            return "Remote terminal is only available for another PC with full control.";
        }
        if (!controlEnabled)
        {
            return "Full control is required for Remote terminal.";
        }
        if (dataChannel is null)
        {
            return "The terminal connection is not ready yet.";
        }
        if (!dataChannel.IsOpen)
        {
            return "The data connection was closed.";
        }
        return "Remote terminal is not available for this session.";
    }

    private void UpdateTerminalAvailability()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        var canUse = CanUseTerminal;
        terminalButton.Enabled = canUse;
        if (!canUse)
        {
            pendingTerminalShow = false;
            terminalForm?.SetAvailability(false, TerminalUnavailableReason());
            return;
        }

        terminalForm?.SetAvailability(true, null);
        if (pendingTerminalShow)
        {
            pendingTerminalShow = false;
            ShowTerminalFormNow();
        }
    }

    private void ShowTerminalFormNow()
    {
        if (IsDisposed || Disposing || !CanUseTerminal)
        {
            return;
        }
        if (dataChannel is not { IsOpen: true } channel)
        {
            return;
        }
        if (terminalForm is { IsDisposed: false } existing)
        {
            existing.ShowWindow();
            return;
        }

        var form = new TerminalManagerForm(channel, deviceName);
        terminalForm = form;
        form.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(terminalForm, form))
            {
                terminalForm = null;
            }
        };
        form.SetAvailability(true, null);
        form.Show();
        form.Activate();
    }

    public void CloseWithoutPrompt()
    {
        closingConfirmed = true;
        Close();
    }

    private void ShowFileTransfer()
    {
        if (transferForm is not null && !transferForm.IsDisposed)
        {
            pendingTransferShow = false;
            transferForm.ShowWindow();
            return;
        }

        if (fileTransferUnavailable)
        {
            status.Text = "File transfer is not available for this session.";
            return;
        }

        pendingTransferShow = true;
        status.Text = "Preparing the file transfer window…";
    }

    private void SetControlState(bool enabled)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        if (InvokeRequired || !IsHandleCreated)
        {
            // Reflect the change immediately for code reading the volatile
            // flag, then marshal the control updates onto the UI thread.
            controlEnabled = enabled;
            if (!enabled)
            {
                Interlocked.Exchange(ref pendingMouseMove, null);
                while (inputSendQueue.TryDequeue(out _))
                {
                }
                FailPendingPowerRequests(
                    "Full control was turned off before the Host replied. Check the remote PC before trying again.");
            }
            if (IsHandleCreated)
            {
                PostToUi(() => ApplyControlState(enabled));
            }
            return;
        }

        ApplyControlState(enabled);
    }

    private void ApplyControlState(bool enabled)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        controlEnabled = enabled;
        if (!enabled)
        {
            pressedKeys.Clear();
            pressedButtons.Clear();
            Interlocked.Exchange(ref pendingMouseMove, null);
            while (inputSendQueue.TryDequeue(out _))
            {
            }
            FailPendingPowerRequests(
                "Full control was turned off before the Host replied. Check the remote PC before trying again.");
            controlStatus.ForeColor = AppTheme.Muted;
            controlStatus.Text = localPreview
                ? localViewOnly
                    ? "Local view · control is disabled for this PC."
                    : "Local desktop · control is disabled for this PC."
                : "Control is off · you are viewing the screen only.";
            viewport.BackColor = Color.FromArgb(15, 23, 42);
        }
        else
        {
            controlStatus.ForeColor = AppTheme.Danger;
            controlStatus.Text = "Control is ACTIVE · your keyboard and mouse control the Host.";
            viewport.BackColor = Color.FromArgb(127, 29, 29);
        }

        UpdateTerminalAvailability();
    }

    private void SendMouseMove(Point location)
    {
        if (!controlEnabled)
        {
            return;
        }

        if (mouseMode == MouseMode.Touchpad)
        {
            MoveTouchpadPointer(location);
            return;
        }

        if (!TryGetNormalizedPoint(location, out var x, out var y))
        {
            return;
        }

        lastPointerX = x;
        lastPointerY = y;
        QueueMouseMove(x, y);
    }

    private void MoveTouchpadPointer(Point location)
    {
        if (suppressNextTouchpadMove)
        {
            suppressNextTouchpadMove = false;
            lastTouchpadPoint = location;
            return;
        }

        if (screen.ClientSize.Width <= 0 || screen.ClientSize.Height <= 0)
        {
            return;
        }

        var deltaX = location.X - lastTouchpadPoint.X;
        var deltaY = location.Y - lastTouchpadPoint.Y;
        lastTouchpadPoint = location;
        if (deltaX == 0 && deltaY == 0)
        {
            return;
        }

        pointerX = Math.Clamp(
            pointerX + (deltaX * sensitivity / screen.ClientSize.Width),
            0,
            1);
        pointerY = Math.Clamp(
            pointerY + (deltaY * sensitivity / screen.ClientSize.Height),
            0,
            1);
        QueueMouseMove(pointerX, pointerY);

        var margin = 12;
        if (location.X <= margin ||
            location.Y <= margin ||
            location.X >= screen.ClientSize.Width - margin ||
            location.Y >= screen.ClientSize.Height - margin)
        {
            var center = new Point(screen.ClientSize.Width / 2, screen.ClientSize.Height / 2);
            lastTouchpadPoint = center;
            suppressNextTouchpadMove = true;
            Cursor.Position = screen.PointToScreen(center);
        }
    }

    private void SendMouseButton(MouseButtons button, bool down, Point location)
    {
        if (!controlEnabled)
        {
            return;
        }

        double x;
        double y;
        if (mouseMode == MouseMode.Touchpad)
        {
            x = pointerX;
            y = pointerY;
        }
        else if (TryGetNormalizedPoint(location, out x, out y))
        {
            lastPointerX = x;
            lastPointerY = y;
        }
        else if (down)
        {
            return;
        }
        else
        {
            x = lastPointerX;
            y = lastPointerY;
        }

        var name = button switch
        {
            MouseButtons.Left => "left",
            MouseButtons.Right => "right",
            MouseButtons.Middle => "middle",
            MouseButtons.XButton1 => "x1",
            MouseButtons.XButton2 => "x2",
            _ => null,
        };
        if (name is null)
        {
            return;
        }

        if (down)
        {
            pressedButtons.Add(name);
        }
        else
        {
            pressedButtons.Remove(name);
        }

        SendInput(new { type = "input", kind = "mouse-button", button = name, down, x, y });
    }

    private void SendWheel(int delta, Point location)
    {
        if (!controlEnabled)
        {
            return;
        }

        double x;
        double y;
        if (mouseMode == MouseMode.Touchpad)
        {
            x = pointerX;
            y = pointerY;
        }
        else if (!TryGetNormalizedPoint(location, out x, out y))
        {
            return;
        }

        SendInput(new
        {
            type = "input",
            kind = "wheel",
            delta = invertScrollChecked ? -delta : delta,
            x,
            y,
        });
    }

    private void LoadKeyboardShortcuts()
    {
        var preferences = AppPreferences.LoadOrDefault();
        foreach (var value in preferences.ControllerShortcuts)
        {
            if (ShortcutChord.TryParse(value, out var chord) && !chord.IsEmpty)
            {
                controllerShortcutChords.Add(chord);
            }
        }

        var resolved = KeyboardShortcutCatalog.Resolve(preferences.FunctionShortcuts);
        foreach (var definition in KeyboardShortcutCatalog.Definitions)
        {
            if (resolved.TryGetValue(definition.Id, out var value) &&
                ShortcutChord.TryParse(value, out var chord) &&
                !chord.IsEmpty)
            {
                functionShortcutActions[chord] = definition.Action;
            }
        }
    }

    private bool TryHandleLocalShortcut(ShortcutChord chord)
    {
        if (chord.IsEmpty)
        {
            return false;
        }

        if (controllerShortcutChords.Contains(chord))
        {
            return true;
        }

        if (!functionShortcutActions.TryGetValue(chord, out var action))
        {
            return false;
        }

        switch (action)
        {
            case KeyboardShortcutAction.ToggleFullscreen:
                ToggleFullScreen();
                break;
            case KeyboardShortcutAction.OpenFileTransfer:
                ShowFileTransfer();
                break;
            case KeyboardShortcutAction.Disconnect:
                Close();
                break;
            case KeyboardShortcutAction.ShowHideToolbar:
                actionsBar.Visible = !actionsBar.Visible;
                break;
            default:
                status.Text = "This shortcut is not available in this view window.";
                break;
        }

        return true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs eventArgs)
    {
        if (eventArgs.KeyCode == Keys.F11)
        {
            ToggleFullScreen();
            eventArgs.Handled = true;
            eventArgs.SuppressKeyPress = true;
            return;
        }
        if (eventArgs.KeyCode == Keys.Escape && fullScreen)
        {
            ToggleFullScreen();
            eventArgs.Handled = true;
            eventArgs.SuppressKeyPress = true;
            return;
        }
        var chord = ShortcutChord.FromKeyEvent(eventArgs.KeyCode, eventArgs.Modifiers);
        if (TryHandleLocalShortcut(chord))
        {
            eventArgs.Handled = true;
            eventArgs.SuppressKeyPress = true;
            return;
        }
        if (!controlEnabled || eventArgs.KeyCode == Keys.None)
        {
            return;
        }
        var vk = (int)eventArgs.KeyCode;
        if (vk is < 1 or > 254)
        {
            return;
        }

        eventArgs.Handled = true;
        eventArgs.SuppressKeyPress = true;
        pressedKeys.Add(vk);
        SendInput(new
        {
            type = "input",
            kind = "key",
            vk,
            down = true,
            extended = IsExtendedKey(vk),
        });
    }

    private void OnKeyUp(object? sender, KeyEventArgs eventArgs)
    {
        if (!controlEnabled)
        {
            return;
        }
        var vk = (int)eventArgs.KeyCode;
        if (vk is < 1 or > 254)
        {
            return;
        }

        eventArgs.Handled = true;
        eventArgs.SuppressKeyPress = true;
        pressedKeys.Remove(vk);
        SendInput(new
        {
            type = "input",
            kind = "key",
            vk,
            down = false,
            extended = IsExtendedKey(vk),
        });
    }

    private void ReleasePressedInput()
    {
        if (!controlEnabled)
        {
            return;
        }

        foreach (var vk in pressedKeys.ToArray())
        {
            SendInput(new
            {
                type = "input",
                kind = "key",
                vk,
                down = false,
                extended = IsExtendedKey(vk),
            });
        }
        pressedKeys.Clear();

        ReleasePressedButtons();
    }

    private void ReleasePressedButtons()
    {
        foreach (var button in pressedButtons.ToArray())
        {
            SendInput(new
            {
                type = "input",
                kind = "mouse-button",
                button,
                down = false,
                x = lastPointerX,
                y = lastPointerY,
            });
        }
        pressedButtons.Clear();
    }

    private void SendInput(object payload)
    {
        if (!controlEnabled || stop.IsCancellationRequested)
        {
            return;
        }

        inputSendQueue.Enqueue(JsonSerializer.SerializeToUtf8Bytes(payload));
        SignalSendPump();
    }

    private void QueueMouseMove(double x, double y)
    {
        if (!controlEnabled || stop.IsCancellationRequested)
        {
            return;
        }

        Interlocked.Exchange(
            ref pendingMouseMove,
            JsonSerializer.SerializeToUtf8Bytes(new
            {
                type = "input",
                kind = "mouse-move",
                x,
                y,
            }));
        SignalSendPump();
    }

    private void EnqueueControlSend(byte[] payload)
    {
        if (stop.IsCancellationRequested)
        {
            return;
        }

        controlSendQueue.Enqueue(payload);
        SignalSendPump();
    }

    private void SignalSendPump()
    {
        if (sendPumpSignal.CurrentCount == 0)
        {
            try
            {
                sendPumpSignal.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        }
    }

    private void EnsureSendPump()
    {
        if (Interlocked.CompareExchange(ref sendPumpStarted, 1, 0) == 0)
        {
            _ = Task.Run(() => SendPumpAsync(stopToken));
        }
    }

    private async Task SendPumpAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                // Protocol, feedback, and probe traffic always drains ahead of
                // input so control/pacing messages never sit behind a burst of
                // keyboard or button events.
                if (controlSendQueue.TryDequeue(out var control))
                {
                    await SendRawAsync(control, cancellationToken);
                    continue;
                }

                if (inputSendQueue.TryDequeue(out var input))
                {
                    if (controlEnabled)
                    {
                        await SendRawAsync(input, cancellationToken);
                    }
                    continue;
                }

                var move = Interlocked.Exchange(ref pendingMouseMove, null);
                if (move is not null)
                {
                    if (!controlEnabled)
                    {
                        continue;
                    }

                    var wait = 1000 / MouseMoveMaxHz -
                        (Environment.TickCount64 - lastMouseMoveSentAt);
                    if (wait > 0)
                    {
                        await Task.Delay((int)wait, cancellationToken);
                        move = Interlocked.Exchange(ref pendingMouseMove, null) ?? move;
                    }

                    if (controlEnabled)
                    {
                        await SendRawAsync(move, cancellationToken);
                        lastMouseMoveSentAt = Environment.TickCount64;
                    }
                    continue;
                }

                await sendPumpSignal.WaitAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (WebSocketException ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                PostToUi(() =>
                {
                    if (!IsDisposed)
                    {
                        status.Text = $"Input connection lost: {ex.Message}";
                    }
                });
            }
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task SendRawAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        var currentSocket = socket;
        if (currentSocket is null || currentSocket.State != WebSocketState.Open)
        {
            throw new WebSocketException("The screen connection is closed.");
        }

        await sendGate.WaitAsync(cancellationToken);
        try
        {
            await currentSocket.SendAsync(
                bytes,
                WebSocketMessageType.Text,
                endOfMessage: true,
                cancellationToken);
        }
        finally
        {
            sendGate.Release();
        }
    }

    private async Task FeedbackLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var currentSocket = socket;
                if (currentSocket is not null && currentSocket.State == WebSocketState.Open)
                {
                    var probeId = Interlocked.Increment(ref latencyProbeId);
                    var sentAt = Environment.TickCount64;
                    pendingProbes[probeId] = sentAt;
                    // Drop probes whose reply never arrived so the dictionary
                    // stays bounded even when the Host answers only some probes.
                    var cutoff = sentAt - 5000;
                    foreach (var entry in pendingProbes)
                    {
                        if (entry.Value < cutoff)
                        {
                            pendingProbes.TryRemove(entry.Key, out _);
                        }
                    }
                    EnqueueControlSend(JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        type = "latency-probe",
                        id = probeId,
                        t0 = sentAt,
                    }));
                    SendStreamFeedback(requestKeyFrame: false);
                }

                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private void SendStreamFeedback(bool requestKeyFrame)
    {
        var pipeline = h264Pipeline;
        var queue = pipeline?.QueueDepth ?? 0;
        var droppedTotal = pipeline?.DroppedFrames ?? 0;
        var previousDropped = requestKeyFrame
            ? Volatile.Read(ref lastReportedDroppedFrames)
            : Interlocked.Exchange(ref lastReportedDroppedFrames, droppedTotal);
        var droppedDelta = Math.Max(0, droppedTotal - previousDropped);
        var lastActivityAt = Volatile.Read(ref statsLastActivityAt);
        var now = Environment.TickCount64;
        var activityFresh = now - lastActivityAt <= FrameLagFreshMs;
        var recvFps = now - lastActivityAt > StatsStaleMs
            ? 0d
            : Volatile.Read(ref measuredRecvFps);
        var frameHostMs16 = Volatile.Read(ref latestFrameHostMs16);
        if (frameHostMs16 <= 0 || now - Volatile.Read(ref latestFrameHostAt) > FrameLagFreshMs)
        {
            frameHostMs16 = 0;
        }
        var recentFrameAgeMs = pipeline is null
            ? 0
            : Math.Max(pipeline.LastFrameAgeMs, pipeline.QueueAgeMs);
        EnqueueControlSend(JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "stream-feedback",
            rttMs = measuredRttMs,
            recvFps = Math.Round(recvFps, 1),
            queue,
            dropped = droppedDelta,
            frameAgeMs = activityFresh ? recentFrameAgeMs : 0,
            frameHostMs = frameHostMs16,
            requestKeyframe = requestKeyFrame,
        }));
    }

    private void RequestKeyFrameFromHost()
    {
        if (Volatile.Read(ref protocolFallbackRequested) != 0)
        {
            return;
        }

        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref lastKeyFrameRequestAt);
        if (now - last < 250)
        {
            return;
        }

        Interlocked.Exchange(ref lastKeyFrameRequestAt, now);
        SendStreamFeedback(requestKeyFrame: true);
    }

    private long GetTransferBudgetBytesPerSecond()
    {
        var queue = h264Pipeline?.QueueDepth ?? 0;
        if (measuredRttMs > 150 || queue >= 2)
        {
            return 1536L * 1024;
        }

        return measuredRttMs >= 0 && measuredRttMs <= 80
            ? 6L * 1024 * 1024
            : 3L * 1024 * 1024;
    }

    private bool TryGetNormalizedPoint(Point location, out double x, out double y)
    {
        x = 0;
        y = 0;
        var image = screen.Image;
        if (image is null)
        {
            return false;
        }

        var client = screen.ClientSize;
        var displayWidth = (double)client.Width;
        var displayHeight = (double)client.Height;
        var offsetX = 0d;
        var offsetY = 0d;
        if (screen.SizeMode == PictureBoxSizeMode.Zoom)
        {
            var scale = Math.Min(
                client.Width / (double)image.Width,
                client.Height / (double)image.Height);
            displayWidth = image.Width * scale;
            displayHeight = image.Height * scale;
            offsetX = (client.Width - displayWidth) / 2;
            offsetY = (client.Height - displayHeight) / 2;
        }

        if (displayWidth <= 0 || displayHeight <= 0 ||
            location.X < offsetX || location.Y < offsetY ||
            location.X > offsetX + displayWidth || location.Y > offsetY + displayHeight)
        {
            return false;
        }

        x = Math.Clamp((location.X - offsetX) / displayWidth, 0, 1);
        y = Math.Clamp((location.Y - offsetY) / displayHeight, 0, 1);
        return true;
    }

    private static bool IsExtendedKey(int vk) => vk is
        0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or
        0x2D or 0x2E or 0x5B or 0x5C or 0x5D or 0x6F or 0x90 or 0xA3 or 0xA5;

    private async Task HandleFrameAsync(byte[] data)
    {
        if (ScreenFrameProtocol.IsVideoFrame(data))
        {
            if (!ScreenFrameProtocol.TryReadHeader(data, out var header))
            {
                SetStatus("The Host video frame is invalid.");
                return;
            }
            if (header.Codec != ScreenFrameProtocol.CodecH264)
            {
                SetStatus($"Video codec {header.Codec} is not supported.");
                return;
            }

            if (header.CaptureTimeMs16 > 0)
            {
                Volatile.Write(ref latestFrameHostMs16, header.CaptureTimeMs16);
                Volatile.Write(ref latestFrameHostAt, Environment.TickCount64);
            }
            activeCodec = "H.264";
            EnsureH264Pipeline();
            h264Pipeline?.Enqueue(
                data,
                ScreenFrameProtocol.HeaderSize,
                data.Length - ScreenFrameProtocol.HeaderSize,
                header.KeyFrame);
        }
        else
        {
            activeCodec = "JPEG";
            await DisplayFrameAsync(data).ConfigureAwait(false);
            statsWindowJpegFrames++;
        }

        UpdateTransferStats(data.Length);
    }

    private async Task DisplayFrameAsync(byte[] data)
    {
        var next = await Task.Run(
            () =>
            {
                using var stream = new MemoryStream(data, writable: false);
                using var image = Image.FromStream(
                    stream,
                    useEmbeddedColorManagement: false,
                    validateImageData: true);
                return new Bitmap(image);
            },
            stopToken).ConfigureAwait(false);

        if (!PostToUi(() => PresentFrame(next)))
        {
            next.Dispose();
        }
    }

    private void PresentFrame(Bitmap next)
    {
        if (IsDisposed || Disposing)
        {
            next.Dispose();
            return;
        }

        var previous = screen.Image;
        screen.Image = next;
        var firstFrame = hostResolution.IsEmpty;
        if (next.Size != hostResolution)
        {
            hostResolution = next.Size;
            if (viewMode == ViewMode.Host)
            {
                FitWindowToHost(hostResolution);
            }
            else if (firstFrame)
            {
                SizeWindowToHostAspect(hostResolution);
            }
            ApplyScreenLayout();
        }
        previous?.Dispose();
        UpdateResolutionStatus();
    }

    private void EnsureH264Pipeline()
    {
        if (Volatile.Read(ref h264Pipeline) is not null ||
            stop.IsCancellationRequested ||
            IsDisposed ||
            Disposing)
        {
            return;
        }

        var pipeline = new H264VideoPipeline();
        pipeline.FrameReady += OnDecodedFrame;
        pipeline.Failed += OnDecoderFailed;
        pipeline.KeyFrameNeeded += RequestKeyFrameFromHost;
        if (Interlocked.CompareExchange(ref h264Pipeline, pipeline, null) is not null)
        {
            pipeline.Dispose();
            return;
        }
        if (stop.IsCancellationRequested || IsDisposed || Disposing)
        {
            if (Interlocked.CompareExchange(ref h264Pipeline, null, pipeline) == pipeline)
            {
                pipeline.Dispose();
            }
        }
    }

    private void OnDecodedFrame(Bitmap bitmap)
    {
        if (IsDisposed || Disposing)
        {
            bitmap.Dispose();
            return;
        }

        var previous = Interlocked.Exchange(ref pendingDecodedFrame, bitmap);
        previous?.Dispose();
        if (Interlocked.Exchange(ref decodedFramePostQueued, 1) != 0)
        {
            return;
        }

        try
        {
            BeginInvoke(DrainDecodedFrame);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            Interlocked.Exchange(ref decodedFramePostQueued, 0);
            Interlocked.Exchange(ref pendingDecodedFrame, null)?.Dispose();
        }
    }

    private void DrainDecodedFrame()
    {
        Interlocked.Exchange(ref decodedFramePostQueued, 0);
        var frame = Interlocked.Exchange(ref pendingDecodedFrame, null);
        if (frame is not null)
        {
            PresentFrame(frame);
            Interlocked.Increment(ref h264PresentedFrames);
        }
    }

    private void OnDecoderFailed(string message)
    {
        var failures = Interlocked.Increment(ref h264Failures);
        SetStatus($"H.264 decoder failed: {message}");

        if (failures >= 2 &&
            Interlocked.Exchange(ref protocolFallbackRequested, 1) == 0)
        {
            SetStatus("Switching to JPEG streaming...");
            _ = SendScreenProtocolRequestAsync(1);
        }
        else
        {
            RequestKeyFrameFromHost();
        }
    }

    private void SetStatus(string text)
    {
        PostToUi(() =>
        {
            if (!IsDisposed && !Disposing)
            {
                status.Text = text;
            }
        });
    }

    private bool PostToUi(Action action)
    {
        if (IsDisposed || Disposing)
        {
            return false;
        }
        if (InvokeRequired)
        {
            if (!IsHandleCreated)
            {
                return false;
            }
            try
            {
                BeginInvoke(action);
                return true;
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                return false;
            }
        }

        action();
        return true;
    }

    private void UpdateTransferStats(int bytes)
    {
        statsWindowBytes += bytes;
        var now = Environment.TickCount64;
        Volatile.Write(ref statsLastActivityAt, now);
        if (statsWindowStarted == 0)
        {
            statsWindowStarted = now;
            statsWindowPresentedBase = Interlocked.Read(ref h264PresentedFrames);
            return;
        }
        var elapsed = now - statsWindowStarted;
        if (elapsed < StatsWindowMs)
        {
            return;
        }

        var seconds = Math.Max(0.001, elapsed / 1000d);
        var pipeline = h264Pipeline;
        double fps;
        if (activeCodec == "H.264" && pipeline is not null)
        {
            var presentedDelta = Math.Max(
                0,
                Interlocked.Read(ref h264PresentedFrames) - statsWindowPresentedBase);
            fps = presentedDelta / seconds;
        }
        else
        {
            fps = statsWindowJpegFrames / seconds;
        }

        var mbps = statsWindowBytes * 8d / seconds / 1_000_000d;
        Volatile.Write(ref measuredRecvFps, fps);
        measuredMbps = mbps;
        var details = $"Connected · {activeCodec} · ±{Math.Max(1, (int)Math.Round(fps))} fps · {mbps:F1} Mbps";
        var queue = pipeline?.QueueDepth ?? 0;
        var dropped = pipeline?.DroppedFrames ?? 0;
        if (measuredRttMs >= 0)
        {
            details += $" · {measuredRttMs} ms";
        }
        if (activeCodec == "H.264")
        {
            details += $" · q{queue}";
            if (dropped > 0)
            {
                details += $" · drop {dropped}";
            }
        }
        SetStatus(details);
        statsWindowStarted = now;
        statsWindowBytes = 0;
        statsWindowPresentedBase = Interlocked.Read(ref h264PresentedFrames);
        statsWindowJpegFrames = 0;
    }

    private Task SendScreenProtocolRequestAsync(int version)
    {
        EnqueueControlSend(JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "screen-protocol",
            version,
        }));
        return Task.CompletedTask;
    }

    private void UpdateResolutionStatus()
    {
        if (hostResolution.IsEmpty)
        {
            resolutionStatus.Text = localPreview
                ? "Waiting for the local screen..."
                : "Waiting for the Host resolution...";
            return;
        }

        var scale = GetEffectiveScale();
        var percent = (int)Math.Round(scale * 100);
        resolutionStatus.Text = $"Host {hostResolution.Width}×{hostResolution.Height} · {percent}%";
        if (viewModeCombo.Tag is Label hostInfo)
        {
            hostInfo.Text = $"Host resolution: {hostResolution.Width}×{hostResolution.Height}. " +
                            $"The window currently shows {percent}%.";
        }
    }

    private double GetEffectiveScale()
    {
        if (hostResolution.IsEmpty)
        {
            return 1;
        }

        return viewMode switch
        {
            ViewMode.Fit => Math.Min(
                screen.ClientSize.Width / (double)hostResolution.Width,
                screen.ClientSize.Height / (double)hostResolution.Height),
            ViewMode.Percent75 => 0.75d,
            ViewMode.Percent50 => 0.5d,
            _ => 1d,
        };
    }

    private void ToggleFullScreen()
    {
        fullScreen = !fullScreen;
        if (fullScreen)
        {
            previousBorderStyle = FormBorderStyle;
            previousWindowState = WindowState;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Normal;
            WindowState = FormWindowState.Maximized;
            header.Visible = false;
            settingsPanel.Visible = false;
            root.RowStyles[0].Height = 0;
            root.ColumnStyles[1].Width = 0;
        }
        else
        {
            FormBorderStyle = previousBorderStyle;
            WindowState = previousWindowState;
            header.Visible = true;
            root.RowStyles[0].Height = 76;
        }

        ApplyScreenLayout();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (localPreview)
        {
            SetWindowDisplayAffinity(Handle, 0x00000011);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
}

internal sealed class FocusablePictureBox : PictureBox
{
    public FocusablePictureBox()
    {
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
    }
}

internal enum ViewMode
{
    Host,
    Fit,
    Percent100,
    Percent75,
    Percent50,
}

internal enum MouseMode
{
    Direct,
    Touchpad,
}
