using System.Net.WebSockets;
using System.Text.Json;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class ScreenViewerForm : Form
{
    private const int MaximumFrameBytes = 2 * 1024 * 1024;
    private const int MaximumTextBytes = 4 * 1024;
    private const int MouseMoveIntervalMs = 10;
    private const int SettingsPanelWidth = 310;
    private readonly RemoteApiClient api;
    private readonly DeviceIdentity identity;
    private readonly Guid sessionId;
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim sendGate = new(1, 1);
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
    private long lastMouseMoveSent;
    private ClientWebSocket? socket;

    public ScreenViewerForm(RemoteApiClient api, DeviceIdentity identity, Guid sessionId)
    {
        this.api = api;
        this.identity = identity;
        this.sessionId = sessionId;
        Text = "Nexa Remote - Tampilan Layar";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(760, 520);
        ClientSize = new Size(1180, 760);
        BackColor = AppTheme.Canvas;
        Font = AppTheme.Font(9.5f);
        KeyPreview = true;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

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
            Text = "Menghubungkan ke Host…",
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
            Text = "Kendali nonaktif · Host dapat mengizinkan kendali dari jendela berbagi layar.",
        };
        header.Controls.Add(controlStatus);
        resolutionStatus = new Label
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            AutoSize = false,
            Font = AppTheme.Font(8.4f),
            ForeColor = AppTheme.Muted,
            Size = new Size(222, 20),
            Text = "Menunggu resolusi Host…",
            TextAlign = ContentAlignment.MiddleRight,
        };
        header.Controls.Add(resolutionStatus);

        var actions = new FlowLayoutPanel
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            FlowDirection = FlowDirection.LeftToRight,
            Size = new Size(426, 38),
            WrapContents = false,
        };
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
            Text = "Pengaturan",
        };
        settingsButton.Click += (_, _) => ToggleSettingsPanel();
        var closeButton = new FlatButton
        {
            Margin = Padding.Empty,
            Size = new Size(96, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Tutup",
        };
        closeButton.Click += (_, _) => Close();
        actions.Controls.Add(fitButton);
        actions.Controls.Add(actualButton);
        actions.Controls.Add(settingsButton);
        actions.Controls.Add(closeButton);
        header.Controls.Add(actions);
        header.Resize += (_, _) =>
        {
            actions.Location = new Point(
                Math.Max(8, header.ClientSize.Width - actions.Width - 10),
                9);
            resolutionStatus.Location = new Point(
                Math.Max(8, actions.Left - resolutionStatus.Width - 10),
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

        Shown += async (_, _) => await ReceiveScreenAsync();
        KeyDown += OnKeyDown;
        KeyUp += OnKeyUp;
        Deactivate += (_, _) => ReleasePressedInput();
        FormClosing += (_, _) =>
        {
            pressedKeys.Clear();
            pressedButtons.Clear();
            stop.Cancel();
            socket?.Abort();
        };
        FormClosed += (_, _) =>
        {
            screen.Image?.Dispose();
            stop.Dispose();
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

        var heading = AppTheme.Label("Tampilan & mouse", 12f, AppTheme.Text, FontStyle.Bold);
        heading.Margin = new Padding(0, 0, 0, 4);
        content.Controls.Add(heading);
        var subtitle = new Label
        {
            AutoEllipsis = true,
            Font = AppTheme.Font(8.6f),
            ForeColor = AppTheme.Muted,
            Margin = new Padding(0, 0, 0, 14),
            Size = new Size(258, 36),
            Text = "Atur cara layar Host ditampilkan dan bagaimana input dikirim.",
        };
        content.Controls.Add(subtitle);

        content.Controls.Add(CreateFieldLabel("Mode tampilan"));
        modeCombo = AppTheme.Combo();
        modeCombo.Items.AddRange(new object[]
        {
            "Ikuti resolusi Host",
            "Sesuaikan jendela (fit)",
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
            Text = "Resolusi Host belum diterima.",
        };
        content.Controls.Add(hostInfo);
        modeCombo.Tag = hostInfo;

        content.Controls.Add(CreateSeparator());

        content.Controls.Add(CreateFieldLabel("Mode mouse"));
        pointerCombo = AppTheme.Combo();
        pointerCombo.Items.AddRange(new object[]
        {
            "Mouse langsung",
            "Touchpad (HP/tablet)",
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
            Text = "Mouse langsung memetakan posisi kursor. Touchpad menggerakkan pointer secara relatif, cocok untuk HP atau tablet.",
        };
        content.Controls.Add(mouseHint);

        content.Controls.Add(CreateFieldLabel("Sensitivitas touchpad"));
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
            Text = "Balik arah gulir",
        };
        invertCheck.CheckedChanged += (_, _) => invertScrollChecked = invertCheck.Checked;
        content.Controls.Add(invertCheck);

        var centerButton = new FlatButton
        {
            Glyph = "\uE81C",
            Margin = new Padding(0, 0, 0, 8),
            Size = new Size(150, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Pusatkan pointer",
        };
        centerButton.Click += (_, _) => ResetTouchpadPointer();
        content.Controls.Add(centerButton);

        var fullScreenButton = new FlatButton
        {
            Glyph = "\uE740",
            Margin = new Padding(0, 0, 0, 12),
            Size = new Size(150, 34),
            Style = FlatButtonStyle.Secondary,
            Text = "Layar penuh",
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
            Text = "F11: layar penuh · Esc: keluar dari layar penuh. Pengaturan ini hanya memengaruhi jendela tampilan.",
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
            _ = SendInputAsync(new { type = "input", kind = "mouse-move", x = pointerX, y = pointerY });
        }
    }

    private async Task ReceiveScreenAsync()
    {
        try
        {
            socket = await api.ConnectScreenAsync(
                sessionId,
                identity,
                DeviceKeyRole.Controller,
                stop.Token);
            status.Text = "Terhubung · tampilan layar aktif.";
            var buffer = new byte[32 * 1024];

            while (socket.State == WebSocketState.Open && !stop.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer.AsMemory(), stop.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    status.Text = "Host menghentikan berbagi layar.";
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
                        throw new WebSocketException("Frame layar melebihi batas ukuran yang diizinkan.");
                    }
                    if (messageType == WebSocketMessageType.Text &&
                        message.Length + result.Count > MaximumTextBytes)
                    {
                        throw new WebSocketException("Pesan kendali melebihi batas ukuran yang diizinkan.");
                    }

                    message.Write(buffer, 0, result.Count);
                    if (result.EndOfMessage)
                    {
                        break;
                    }

                    result = await socket.ReceiveAsync(buffer.AsMemory(), stop.Token);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        status.Text = "Host menghentikan berbagi layar.";
                        SetControlState(enabled: false);
                        return;
                    }
                    if (result.MessageType != messageType)
                    {
                        throw new WebSocketException("Server mencampur jenis pesan layar dan kendali.");
                    }
                }

                if (messageType == WebSocketMessageType.Binary)
                {
                    await DisplayFrameAsync(message.ToArray());
                }
                else if (messageType == WebSocketMessageType.Text)
                {
                    HandleControlMessage(message.ToArray());
                }
                else
                {
                    throw new WebSocketException("Server mengirim pesan dengan format yang tidak didukung.");
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        catch (RemoteApiException ex)
        {
            status.Text = $"Koneksi ditolak: {ex.Message}";
        }
        catch (HttpRequestException ex)
        {
            status.Text = $"Server tidak terjangkau: {ex.Message}";
        }
        catch (WebSocketException ex)
        {
            if (!stop.IsCancellationRequested)
            {
                status.Text = $"Berbagi layar terputus: {ex.Message}";
            }
        }
        catch (ArgumentException ex)
        {
            status.Text = $"Frame layar tidak valid: {ex.Message}";
        }
        catch (TaskCanceledException ex)
        {
            status.Text = $"Batas waktu koneksi: {ex.Message}";
        }
        finally
        {
            SetControlState(enabled: false);
            socket?.Dispose();
        }
    }

    private void HandleControlMessage(byte[] payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("type", out var type) &&
                type.ValueKind == JsonValueKind.String &&
                type.GetString() == "control" &&
                root.TryGetProperty("enabled", out var enabled) &&
                enabled.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                SetControlState(enabled.GetBoolean());
            }
        }
        catch (JsonException)
        {
            status.Text = "Server mengirim pesan kendali yang tidak valid.";
        }
    }

    private void SetControlState(bool enabled)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }
        if (InvokeRequired)
        {
            if (IsHandleCreated)
            {
                BeginInvoke(() => SetControlState(enabled));
            }
            return;
        }

        controlEnabled = enabled;
        if (!enabled)
        {
            pressedKeys.Clear();
            pressedButtons.Clear();
            controlStatus.ForeColor = AppTheme.Muted;
            controlStatus.Text = "Kendali nonaktif · Host hanya mengizinkan tampilan layar.";
            viewport.BackColor = Color.FromArgb(15, 23, 42);
        }
        else
        {
            controlStatus.ForeColor = AppTheme.Danger;
            controlStatus.Text = "Kendali AKTIF · keyboard dan mouse Anda mengendalikan Host.";
            viewport.BackColor = Color.FromArgb(127, 29, 29);
        }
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

        var now = Environment.TickCount64;
        if (now - lastMouseMoveSent < MouseMoveIntervalMs)
        {
            return;
        }
        if (!TryGetNormalizedPoint(location, out var x, out var y))
        {
            return;
        }

        lastPointerX = x;
        lastPointerY = y;
        lastMouseMoveSent = now;
        _ = SendInputAsync(new { type = "input", kind = "mouse-move", x, y });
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
        _ = SendInputAsync(new { type = "input", kind = "mouse-move", x = pointerX, y = pointerY });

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

        _ = SendInputAsync(new { type = "input", kind = "mouse-button", button = name, down, x, y });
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

        _ = SendInputAsync(new
        {
            type = "input",
            kind = "wheel",
            delta = invertScrollChecked ? -delta : delta,
            x,
            y,
        });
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
        _ = SendInputAsync(new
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
        _ = SendInputAsync(new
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
            _ = SendInputAsync(new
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
            _ = SendInputAsync(new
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

    private async Task SendInputAsync(object payload)
    {
        var currentSocket = socket;
        if (!controlEnabled || currentSocket is null || currentSocket.State != WebSocketState.Open)
        {
            return;
        }

        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        try
        {
            await sendGate.WaitAsync(stop.Token);
            try
            {
                await currentSocket.SendAsync(
                    bytes,
                    WebSocketMessageType.Text,
                    endOfMessage: true,
                    stop.Token);
            }
            finally
            {
                sendGate.Release();
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        catch (WebSocketException ex)
        {
            if (!stop.IsCancellationRequested)
            {
                status.Text = $"Koneksi input terputus: {ex.Message}";
            }
        }
        catch (ObjectDisposedException)
        {
        }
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
            stop.Token);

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

    private void UpdateResolutionStatus()
    {
        if (hostResolution.IsEmpty)
        {
            resolutionStatus.Text = "Menunggu resolusi Host…";
            return;
        }

        var scale = GetEffectiveScale();
        var percent = (int)Math.Round(scale * 100);
        resolutionStatus.Text = $"Host {hostResolution.Width}×{hostResolution.Height} · {percent}%";
        if (viewModeCombo.Tag is Label hostInfo)
        {
            hostInfo.Text = $"Resolusi Host: {hostResolution.Width}×{hostResolution.Height}. " +
                            $"Jendela saat ini menampilkan {percent}%.";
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
