using System.Drawing.Imaging;
using System.Net.WebSockets;

namespace NexaRemote.App;

internal static class ScreenFrameStreamer
{
    private const int MaximumWidth = 1280;
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(250);

    public static async Task StreamAsync(
        ClientWebSocket socket,
        HostScreenShareForm notice,
        CancellationToken cancellationToken)
    {
        var bounds = Screen.PrimaryScreen?.Bounds
            ?? throw new InvalidOperationException("Layar utama Windows tidak ditemukan.");
        var scale = Math.Min(1d, MaximumWidth / (double)bounds.Width);
        var width = Math.Max(1, (int)Math.Round(bounds.Width * scale));
        var height = Math.Max(1, (int)Math.Round(bounds.Height * scale));
        var encoder = ImageCodecInfo.GetImageEncoders()
            .First(value => value.MimeType == "image/jpeg");
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, 60L);

        while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            using var frame = new Bitmap(width, height);
            using (var graphics = Graphics.FromImage(frame))
            {
                graphics.CopyFromScreen(
                    bounds.Location,
                    Point.Empty,
                    bounds.Size,
                    CopyPixelOperation.SourceCopy);
            }

            using var payload = new MemoryStream();
            frame.Save(payload, encoder, parameters);
            if (payload.Length > 2 * 1024 * 1024)
            {
                throw new InvalidOperationException("Frame layar melebihi batas ukuran yang diizinkan.");
            }

            await socket.SendAsync(
                payload.GetBuffer().AsMemory(0, (int)payload.Length),
                WebSocketMessageType.Binary,
                endOfMessage: true,
                cancellationToken: cancellationToken);
            notice.SetStatus($"Berbagi aktif · {width} × {height} · 4 fps");
            await Task.Delay(FrameInterval, cancellationToken);
        }
    }
}
