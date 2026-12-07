using System.Net.WebSockets;
using NexaRemote.Windows.Shared;

namespace NexaRemote.App;

internal sealed class ScreenViewerForm : Form
{
    private const int MaximumFrameBytes = 2 * 1024 * 1024;
    private readonly RemoteApiClient api;
    private readonly DeviceIdentity identity;
    private readonly Guid sessionId;
    private readonly CancellationTokenSource stop = new();
    private readonly Label status;
    private readonly Panel viewport;
    private readonly PictureBox screen;
    private bool fitToWindow = true;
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

        var header = new Panel
        {
            BackColor = Color.White,
            Dock = DockStyle.Top,
            Height = 52,
        };
        status = new Label
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Location = new Point(16, 16),
            Size = new Size(640, 24),
            Text = "Menghubungkan ke Host…",
        };
        header.Controls.Add(status);
        var fitButton = new Button
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Location = new Point(660, 10),
            Size = new Size(80, 32),
            Text = "Fit",
        };
        fitButton.Click += (_, _) => SetViewMode(fit: true);
        header.Controls.Add(fitButton);
        var actualSizeButton = new Button
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Location = new Point(745, 10),
            Size = new Size(80, 32),
            Text = "100%",
        };
        actualSizeButton.Click += (_, _) => SetViewMode(fit: false);
        header.Controls.Add(actualSizeButton);
        var closeButton = new Button
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Location = new Point(830, 10),
            Size = new Size(140, 32),
            Text = "Tutup tampilan",
        };
        closeButton.Click += (_, _) => Close();
        header.Controls.Add(closeButton);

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
        viewport.Controls.Add(screen);
        Controls.Add(viewport);
        Controls.Add(header);
        Shown += async (_, _) => await ReceiveScreenAsync();
        FormClosing += (_, _) =>
        {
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
            status.Text = "Terhubung · tampilan saja, kendali input tidak aktif.";
            var buffer = new byte[32 * 1024];

            while (socket.State == WebSocketState.Open && !stop.IsCancellationRequested)
            {
                using var frame = new MemoryStream();
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer.AsMemory(), stop.Token);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        status.Text = "Host menghentikan berbagi layar.";
                        return;
                    }
                    if (result.MessageType != WebSocketMessageType.Binary)
                    {
                        throw new WebSocketException("Server mengirim pesan layar dengan format yang tidak didukung.");
                    }

                    if (frame.Length + result.Count > MaximumFrameBytes)
                    {
                        throw new WebSocketException("Frame layar melebihi batas ukuran yang diizinkan.");
                    }

                    frame.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                DisplayFrame(frame.ToArray());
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
            socket?.Dispose();
        }
    }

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
