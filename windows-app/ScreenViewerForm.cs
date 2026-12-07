using System.Net.WebSockets;
using System.Text.Json;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class ScreenViewerForm : Form
{
    private const int MaximumFrameBytes = 2 * 1024 * 1024;
    private const int MaximumTextBytes = 4 * 1024;
    private const int MouseMoveIntervalMs = 10;
    private readonly RemoteApiClient api;
    private readonly DeviceIdentity identity;
    private readonly Guid sessionId;
    private readonly CancellationTokenSource stop = new();
    private readonly SemaphoreSlim sendGate = new(1, 1);
    private readonly Label status;
    private readonly Label controlStatus;
    private readonly Panel viewport;
    private readonly PictureBox screen;
    private readonly HashSet<int> pressedKeys = [];
    private readonly HashSet<string> pressedButtons = [];
    private bool fitToWindow = true;
    private volatile bool controlEnabled;
    private long lastMouseMoveSent;
    private ClientWebSocket? socket;

    public ScreenViewerForm(RemoteApiClient api, DeviceIdentity identity, Guid sessionId)
    {
        this.api = api;
        this.identity = identity;
        this.sessionId = sessionId;
        Text = "Nexa Remote - Tampilan Layar";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(640, 480);
        ClientSize = new Size(1024, 700);
        BackColor = Color.FromArgb(245, 247, 251);
        Font = new Font("Segoe UI", 10);
        KeyPreview = true;

        var header = new Panel
        {
            BackColor = Color.White,
            Dock = DockStyle.Top,
            Height = 82,
        };
        var headerActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(0, 10, 8, 0),
            Size = new Size(320, 44),
            WrapContents = false,
        };
        status = new Label
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Location = new Point(16, 10),
            Size = new Size(660, 24),
            Text = "Menghubungkan ke Host…",
        };
        header.Controls.Add(status);
        controlStatus = new Label
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Font = new Font("Segoe UI Semibold", 10, FontStyle.Bold),
            ForeColor = Color.FromArgb(112, 121, 139),
            Location = new Point(16, 38),
            Size = new Size(660, 32),
            Text = "Kendali nonaktif · minta Host menekan \"Izinkan kendali\" di jendela berbagi.",
        };
        header.Controls.Add(controlStatus);
        var fitButton = new Button
        {
            Margin = new Padding(4, 0, 4, 0),
            Size = new Size(80, 32),
            Text = "Fit",
        };
        fitButton.Click += (_, _) => SetViewMode(fit: true);
        headerActions.Controls.Add(fitButton);
        var actualSizeButton = new Button
        {
            Margin = new Padding(0, 0, 4, 0),
            Size = new Size(80, 32),
            Text = "100%",
        };
        actualSizeButton.Click += (_, _) => SetViewMode(fit: false);
        headerActions.Controls.Add(actualSizeButton);
        var closeButton = new Button
        {
            Margin = Padding.Empty,
            Size = new Size(118, 32),
            Text = "Tutup tampilan",
        };
        closeButton.Click += (_, _) => Close();
        headerActions.Controls.Add(closeButton);
        header.Controls.Add(headerActions);

        viewport = new Panel
        {
            AutoScroll = false,
            Dock = DockStyle.Fill,
        };
        screen = new PictureBox
        {
            BackColor = Color.FromArgb(24, 28, 36),
            Location = Point.Empty,
            SizeMode = PictureBoxSizeMode.Zoom,
        };
        screen.MouseMove += (_, eventArgs) => SendMouseMove(eventArgs.Location);
        screen.MouseDown += (_, eventArgs) =>
        {
            screen.Focus();
            SendMouseButton(eventArgs.Button, down: true, eventArgs.Location);
        };
        screen.MouseUp += (_, eventArgs) => SendMouseButton(eventArgs.Button, down: false, eventArgs.Location);
        screen.MouseWheel += (_, eventArgs) => SendWheel(eventArgs.Delta, eventArgs.Location);
        viewport.Controls.Add(screen);
        Controls.Add(viewport);
        Controls.Add(header);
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
                    DisplayFrame(message.ToArray());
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
            controlStatus.ForeColor = Color.FromArgb(112, 121, 139);
            controlStatus.Text = "Kendali nonaktif · Host hanya mengizinkan tampilan layar.";
            viewport.BackColor = Color.FromArgb(245, 247, 251);
        }
        else
        {
            controlStatus.ForeColor = Color.FromArgb(178, 34, 34);
            controlStatus.Text = "Kendali AKTIF · keyboard dan mouse Anda mengendalikan Host.";
            viewport.BackColor = Color.FromArgb(178, 34, 34);
        }
    }

    private void SendMouseMove(Point location)
    {
        if (!controlEnabled)
        {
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

        lastMouseMoveSent = now;
        _ = SendInputAsync(new { type = "input", kind = "mouse-move", x, y });
    }

    private void SendMouseButton(MouseButtons button, bool down, Point location)
    {
        if (!controlEnabled || !TryGetNormalizedPoint(location, out var x, out var y))
        {
            return;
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
        if (!controlEnabled || !TryGetNormalizedPoint(location, out var x, out var y))
        {
            return;
        }

        _ = SendInputAsync(new { type = "input", kind = "wheel", delta, x, y });
    }

    private void OnKeyDown(object? sender, KeyEventArgs eventArgs)
    {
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

        foreach (var button in pressedButtons.ToArray())
        {
            _ = SendInputAsync(new
            {
                type = "input",
                kind = "mouse-button",
                button,
                down = false,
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

    private void DisplayFrame(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        using var image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
        var next = new Bitmap(image);
        var previous = screen.Image;
        screen.Image = next;
        if (!fitToWindow)
        {
            screen.Size = next.Size;
        }
        previous?.Dispose();
    }

    private void SetViewMode(bool fit)
    {
        fitToWindow = fit;
        viewport.AutoScroll = !fit;
        screen.Dock = fit ? DockStyle.Fill : DockStyle.None;
        screen.SizeMode = fit ? PictureBoxSizeMode.Zoom : PictureBoxSizeMode.Normal;
        screen.Location = Point.Empty;
        if (!fit && screen.Image is not null)
        {
            screen.Size = screen.Image.Size;
        }
        viewport.AutoScrollPosition = Point.Empty;
    }
}
