using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace NexaRemote.App;

internal static class ScreenFrameStreamer
{
    private const int MaximumWidth = 1280;
    private const int MaximumFrameBytes = 4 * 1024 * 1024;
    private const long FeedbackStaleMs = 2000;
    private const int AdaptPollIntervalMs = 200;
    private const int FpsSampleWindowMs = 500;
    private const int LocalWorkWindowMs = 3000;
    private const int LocalWorkMaxSamples = 256;
    private const int LocalWorkMinSamples = 6;
    private const int SendSampleStaleMs = 1000;
    private static readonly bool DebugAdapt = Environment.GetEnvironmentVariable("NEXADESK_STREAM_DEBUG") == "1";

    public static Task StreamAsync(
        HostShareConnection connection,
        HostScreenShareForm notice,
        CancellationToken cancellationToken) =>
        Task.Run(
            () => StreamLoopAsync(connection, notice, cancellationToken),
            cancellationToken);

    private static async Task StreamLoopAsync(
        HostShareConnection connection,
        HostScreenShareForm notice,
        CancellationToken cancellationToken)
    {
        using var capture = new ScreenCaptureSource(MaximumWidth);
        capture.WarmUp();
        var width = capture.Width;
        var height = capture.Height;
        var jpegEncoder = ImageCodecInfo.GetImageEncoders()
            .First(value => value.MimeType == "image/jpeg");
        using var jpegParameters = new EncoderParameters(1);
        var jpegQuality = AdaptiveStreamRateController.JpegQualityForBitrate(
            AdaptiveStreamRateController.StartBitrate);
        jpegParameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)jpegQuality);

        var deviceCeilingFps = DisplayCapability.GetStreamFpsCeiling();
        var controller = new AdaptiveStreamRateController(
            deviceCeilingFps,
            Environment.TickCount64);
        H264Encoder? videoEncoder = null;
        byte[]? nv12 = null;
        byte[]? parameterSets = null;
        var sampleTime = 0L;
        var sequence = 0;
        var protocolAttempted = false;
        var usingVideo = false;
        var encoderStartedAtMs = 0L;
        var targetFps = controller.TargetFps;
        var targetBitrate = controller.TargetBitrate;
        var encoderFps = targetFps;
        var encoderBitrate = targetBitrate;
        var encoderWarmupFrames = 0;
        var jpegWarmupFrames = 2;

        var loopStarted = Environment.TickCount64;
        var statusWindowStarted = loopStarted;
        var statusWindowFrames = 0;
        long statusWindowBytes = 0;
        var fpsWindowStarted = loopStarted;
        var fpsWindowFrames = 0;
        var actualFps = 0d;
        var lastAdaptPollMs = loopStarted;
        var bitrateMeter = new RollingBitrateMeter();
        bitrateMeter.Reset(loopStarted, connection.BytesSent);
        var localWorkWindows = new Queue<(long AtMs, double WorkMs)>();
        var sendMsSamples = 0;
        var sendMsEwma = 0d;
        var lastProducedAtMs = loopStarted;
        var lastReplacedFrames = connection.ReplacedFrames;

        void RecreateEncoder(int fps, int bitrate)
        {
            videoEncoder?.Dispose();
            videoEncoder = null;
            videoEncoder = new H264Encoder(width, height, fps, bitrate);
            nv12 ??= new byte[width * height * 3 / 2];
            parameterSets = null;
            sampleTime = 0;
            encoderBitrate = bitrate;
            encoderFps = fps;
            encoderWarmupFrames = 2;
            encoderStartedAtMs = Environment.TickCount64;
        }

        void SetJpegQuality(int bitrate)
        {
            var quality = AdaptiveStreamRateController.JpegQualityForBitrate(bitrate);
            if (quality == jpegQuality)
            {
                return;
            }

            var previous = jpegParameters.Param[0];
            jpegParameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)quality);
            previous?.Dispose();
            jpegQuality = quality;
        }

        async Task SwitchToJpegAsync(string message)
        {
            videoEncoder?.Dispose();
            videoEncoder = null;
            usingVideo = false;
            protocolAttempted = true;
            jpegWarmupFrames = 2;
            SetJpegQuality(targetBitrate);
            await connection.SendScreenProtocolAsync(
                1,
                "jpeg",
                width,
                height,
                targetFps,
                targetBitrate,
                cancellationToken);
            notice.SetStatus(message);
        }

        var timerResolutionRaised = TryRaiseTimerResolution();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var frameStarted = Stopwatch.GetTimestamp();
                var requestedVersion = connection.RequestedScreenVersion;

                if (!usingVideo && requestedVersion >= 2 && !protocolAttempted)
                {
                    protocolAttempted = true;
                    try
                    {
                        RecreateEncoder(targetFps, targetBitrate);
                        usingVideo = true;
                        await connection.SendScreenProtocolAsync(
                            2,
                            "h264",
                            width,
                            height,
                            targetFps,
                            targetBitrate,
                            cancellationToken);
                        notice.SetStatus("Sharing is active · preparing H.264 streaming...");
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        await SwitchToJpegAsync($"H.264 is unavailable ({ex.Message}); using JPEG.");
                    }
                }
                else if (usingVideo && requestedVersion == 1)
                {
                    await SwitchToJpegAsync("The Controller requested JPEG; streaming switched.");
                }

                var producedFrame = false;
                var frameLocalWorkMs = 0d;
                var frameSendMs = 0d;
                var skipLocalWorkSample = false;

                if (usingVideo && videoEncoder is not null && nv12 is not null)
                {
                    if (connection.ConsumeKeyFrameRequest() &&
                        videoEncoder is not null &&
                        !videoEncoder.TryRequestKeyFrame())
                    {
                        try
                        {
                            // The stock H.264 encoder forces an IDR on the very
                            // next Encode call; only fall back to a full rebuild
                            // when its ICodecAPI does not accept the request.
                            RecreateEncoder(targetFps, targetBitrate);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            await SwitchToJpegAsync(
                                $"H.264 keyframe restart failed ({ex.Message}); switching to JPEG.");
                        }
                    }

                    if (usingVideo && videoEncoder is not null)
                    {
                        var currentEncoder = videoEncoder;
                        var currentFps = encoderFps;
                        try
                        {
                            var workStarted = Stopwatch.GetTimestamp();
                            capture.CaptureNv12(nv12);
                            var captureTimeMs16 = (ushort)(Environment.TickCount64 & 0xFFFF);
                            if (captureTimeMs16 == 0)
                            {
                                // Zero in the header means "no timestamp" (older
                                // hosts and JPEG frames), so reserve the one millisecond
                                // that wraps to zero and map it just below the wrap.
                                captureTimeMs16 = ushort.MaxValue;
                            }
                            var chunks = currentEncoder.Encode(
                                nv12,
                                sampleTime,
                                10_000_000L / currentFps);
                            sampleTime += 10_000_000L / currentFps;
                            frameLocalWorkMs = Stopwatch.GetElapsedTime(workStarted).TotalMilliseconds;
                            if (encoderWarmupFrames > 0)
                            {
                                // The first calls on a fresh encoder include Media
                                // Foundation initialization (and buffered frames on
                                // transforms without low-latency mode); do not let
                                // them look like steady-state capture/encode cost.
                                encoderWarmupFrames--;
                                skipLocalWorkSample = true;
                            }

                            var sendStarted = Stopwatch.GetTimestamp();
                            foreach (var chunk in chunks)
                            {
                                var keyFrame = H264NalUtil.ContainsIdr(chunk);
                                var payload = chunk;
                                if (keyFrame)
                                {
                                    var currentSets = H264NalUtil.ExtractParameterSets(chunk);
                                    if (currentSets.Length > 0)
                                    {
                                        parameterSets = currentSets;
                                    }
                                    else if (parameterSets is not null)
                                    {
                                        payload = H264NalUtil.Combine(parameterSets, chunk);
                                    }
                                }

                                var packet = ScreenFrameProtocol.CreateFrame(
                                    ScreenFrameProtocol.CodecH264,
                                    keyFrame,
                                    width,
                                    height,
                                    sequence++,
                                    payload,
                                    captureTimeMs16);
                                if (packet.Length > MaximumFrameBytes)
                                {
                                    throw new InvalidOperationException(
                                        "The H.264 frame exceeds the allowed size.");
                                }

                                await connection.SendFrameAsync(packet, cancellationToken);
                                statusWindowBytes += packet.Length;
                            }
                            frameSendMs = Stopwatch.GetElapsedTime(sendStarted).TotalMilliseconds;

                            if (chunks.Count > 0)
                            {
                                producedFrame = true;
                            }
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            await SwitchToJpegAsync(
                                $"H.264 streaming stopped ({ex.Message}); switching to JPEG.");
                        }
                    }
                }
                else
                {
                    var workStarted = Stopwatch.GetTimestamp();
                    var jpeg = CaptureJpeg(capture, jpegEncoder, jpegParameters);
                    if (jpeg.Length > MaximumFrameBytes)
                    {
                        throw new InvalidOperationException("The screen frame exceeds the allowed size.");
                    }

                    frameLocalWorkMs = Stopwatch.GetElapsedTime(workStarted).TotalMilliseconds;
                    if (jpegWarmupFrames > 0)
                    {
                        jpegWarmupFrames--;
                        skipLocalWorkSample = true;
                    }
                    connection.QueueLatestFrame(jpeg);
                    statusWindowBytes += jpeg.Length;
                    producedFrame = true;
                }

                if (frameLocalWorkMs > 0 && !skipLocalWorkSample)
                {
                    // Keep a short rolling window of per-frame capture/encode
                    // timings and feed the controller their median. One slow
                    // frame (scheduler hiccup, key frame, GC) should not distort
                    // the reported local work figure while a sustained cost
                    // increase still shows up in the diagnostics.
                    var sampleAt = Environment.TickCount64;
                    localWorkWindows.Enqueue((sampleAt, frameLocalWorkMs));
                    while (localWorkWindows.Count > LocalWorkMaxSamples)
                    {
                        localWorkWindows.Dequeue();
                    }
                    var cutoff = sampleAt - LocalWorkWindowMs;
                    while (localWorkWindows.Count > LocalWorkMinSamples &&
                           localWorkWindows.Peek().AtMs < cutoff)
                    {
                        localWorkWindows.Dequeue();
                    }
                }

                var now = Environment.TickCount64;
                if (producedFrame)
                {
                    statusWindowFrames++;
                    fpsWindowFrames++;
                    if (usingVideo)
                    {
                        // A send-time EWMA from before an idle stretch describes
                        // an old frame and an old moment on the connection. Start
                        // a fresh average when frames resume, and let older send
                        // samples expire below so a static screen cannot keep
                        // pressuring the rate long after its last frame was sent.
                        if (sendMsSamples == 0 || now - lastProducedAtMs > SendSampleStaleMs)
                        {
                            sendMsSamples = 1;
                            sendMsEwma = frameSendMs;
                        }
                        else
                        {
                            sendMsSamples++;
                            sendMsEwma = sendMsEwma * 0.85 + frameSendMs * 0.15;
                        }
                        lastProducedAtMs = now;
                    }
                }

                if (now - fpsWindowStarted >= FpsSampleWindowMs)
                {
                    var seconds = Math.Max(0.001, (now - fpsWindowStarted) / 1000d);
                    actualFps = fpsWindowFrames / seconds;
                    fpsWindowStarted = now;
                    fpsWindowFrames = 0;
                }

                if (now - lastAdaptPollMs >= AdaptPollIntervalMs)
                {
                    lastAdaptPollMs = now;
                    var feedback = connection.GetLatestFeedback();
                    var feedbackFresh = feedback is not null &&
                        now - feedback.ReceivedAtMs <= FeedbackStaleMs;
                    var replacedNow = connection.ReplacedFrames;
                    var replacedDelta = (int)Math.Clamp(
                        replacedNow - lastReplacedFrames,
                        0,
                        10_000);
                    lastReplacedFrames = replacedNow;
                    var localWorkMs = MedianLocalWorkMs(localWorkWindows);
                    var actualBitrate = bitrateMeter.Add(now, connection.BytesSent);
                    var recentVideoSend = sendMsSamples > 0 &&
                        now - lastProducedAtMs <= SendSampleStaleMs;
                    var sample = new StreamRateSample(
                        NowMs: now,
                        LocalWorkMs: localWorkMs,
                        ActualFps: actualFps,
                        ActualBitrate: actualBitrate,
                        SendMs: usingVideo
                            ? (recentVideoSend ? sendMsEwma : 0d)
                            : connection.SmoothedSendMs,
                        VideoMode: usingVideo,
                        FeedbackFresh: feedbackFresh,
                        RttMs: feedbackFresh ? feedback!.RttMs : -1,
                        RecvFps: feedbackFresh ? feedback!.RecvFps : 0,
                        QueueDepth: feedbackFresh ? feedback!.QueueDepth : 0,
                        DroppedFrames: feedbackFresh ? feedback!.DroppedFrames : 0,
                        FrameAgeMs: feedbackFresh ? feedback!.FrameAgeMs : 0,
                        FrameLagMs: feedbackFresh ? feedback!.FrameLagMs : -1,
                        ReplacedFrames: usingVideo ? 0 : replacedDelta,
                        EncoderStartedAtMs: usingVideo ? encoderStartedAtMs : 0);
                    var decision = controller.Update(sample);
                    if (DebugAdapt)
                    {
                        var cap = AdaptiveStreamRateController.EstimateLocalCapacityFps(
                            sample.LocalWorkMs,
                            deviceCeilingFps);
                        Console.Error.WriteLine(
                            $"[adapt {now / 1000d:F2}s] work={sample.LocalWorkMs:F1}ms cap={cap} actual={sample.ActualFps:F1} " +
                            $"recv={sample.RecvFps:F1} rtt={sample.RttMs} q={sample.QueueDepth} drop={sample.DroppedFrames} " +
                            $"age={sample.FrameAgeMs} lag={sample.FrameLagMs} send={sample.SendMs:F1}ms " +
                            $"bit={sample.ActualBitrate / 1_000_000d:F2}M video={sample.VideoMode} " +
                            $"fresh={sample.FeedbackFresh} -> {decision.TargetFps}fps/{decision.TargetBitrate / 1_000_000d:F2}M " +
                            $"pressure={decision.Pressure} severe={decision.Severe}");
                    }
                    if (decision.TargetFps != targetFps ||
                        decision.TargetBitrate != targetBitrate)
                    {
                        targetFps = decision.TargetFps;
                        targetBitrate = decision.TargetBitrate;
                        if (usingVideo && videoEncoder is not null)
                        {
                            if (encoderFps != targetFps)
                            {
                                try
                                {
                                    RecreateEncoder(targetFps, targetBitrate);
                                    await connection.SendScreenProtocolAsync(
                                        2,
                                        "h264",
                                        width,
                                        height,
                                        targetFps,
                                        targetBitrate,
                                        cancellationToken);
                                }
                                catch (Exception ex) when (ex is not OperationCanceledException)
                                {
                                    await SwitchToJpegAsync(
                                        $"H.264 profile update failed ({ex.Message}); switching to JPEG.");
                                }
                            }
                            else if (encoderBitrate != targetBitrate)
                            {
                                if (videoEncoder.TrySetBitrate(targetBitrate))
                                {
                                    // Bitrate-only retune: the running encoder
                                    // keeps its reference frames and timing, so
                                    // there is no IDR or decoder stall.
                                    encoderBitrate = targetBitrate;
                                }
                                else
                                {
                                    try
                                    {
                                        RecreateEncoder(targetFps, targetBitrate);
                                    }
                                    catch (Exception ex) when (ex is not OperationCanceledException)
                                    {
                                        await SwitchToJpegAsync(
                                            $"H.264 bitrate update failed ({ex.Message}); switching to JPEG.");
                                    }
                                }
                            }
                        }
                        else
                        {
                            SetJpegQuality(targetBitrate);
                        }
                    }
                }

                if (now - statusWindowStarted >= 1000)
                {
                    var seconds = Math.Max(0.001, (now - statusWindowStarted) / 1000d);
                    var statusFps = statusWindowFrames / seconds;
                    var mbps = statusWindowBytes * 8d / seconds / 1_000_000d;
                    var feedback = connection.GetLatestFeedback();
                    var feedbackFresh = feedback is not null &&
                        now - feedback.ReceivedAtMs <= FeedbackStaleMs;
                    var codec = usingVideo ? "H.264" : "JPEG";
                    var rttText = feedbackFresh && feedback!.RttMs >= 0
                        ? $" · {feedback.RttMs} ms"
                        : string.Empty;
                    var lagText = feedbackFresh && feedback!.FrameLagMs >= 0
                        ? $" · lag {feedback.FrameLagMs} ms"
                        : string.Empty;
                    notice.SetStatus(
                        $"{codec} · {width}×{height} · ±{Math.Max(1, (int)Math.Round(statusFps))} fps" +
                        $" · target {targetFps}/{deviceCeilingFps} fps" +
                        $" · {mbps:F1} Mbps · cap {targetBitrate / 1_000_000d:F1}M{rttText}{lagText}" +
                        $" · {capture.CapturePath}");
                    statusWindowFrames = 0;
                    statusWindowBytes = 0;
                    statusWindowStarted = now;
                }

                var intervalTicks = (long)Math.Round(
                    Stopwatch.Frequency * (1000d / Math.Max(1, targetFps)) / 1000d);
                await WaitUntilAsync(
                    frameStarted + intervalTicks,
                    cancellationToken);
            }
        }
        finally
        {
            videoEncoder?.Dispose();
            ReleaseTimerResolution(timerResolutionRaised);
        }
    }

    private static double MedianLocalWorkMs(Queue<(long AtMs, double WorkMs)> windows)
    {
        var count = windows.Count;
        if (count == 0)
        {
            return 0d;
        }

        var values = new double[count];
        var index = 0;
        foreach (var sample in windows)
        {
            values[index++] = sample.WorkMs;
        }

        Array.Sort(values);
        var middle = count / 2;
        return (count & 1) == 0
            ? (values[middle - 1] + values[middle]) / 2d
            : values[middle];
    }

    private static async Task WaitUntilAsync(
        long deadlineTicks,
        CancellationToken cancellationToken)
    {
        const double CoarseWakeMs = 1.5;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remainingTicks = deadlineTicks - Stopwatch.GetTimestamp();
            if (remainingTicks <= 0)
            {
                return;
            }

            var remainingMs = remainingTicks * 1000d / Stopwatch.Frequency;
            if (remainingMs > CoarseWakeMs + 1d)
            {
                var delayMs = (int)Math.Floor(remainingMs - CoarseWakeMs);
                if (delayMs >= 1)
                {
                    await Task.Delay(delayMs, cancellationToken);
                    continue;
                }
            }

            if (remainingMs > 0.6d)
            {
                Thread.Yield();
            }
            else
            {
                Thread.SpinWait(64);
            }
        }
    }

    private static bool TryRaiseTimerResolution()
    {
        try
        {
            return TimeBeginPeriod(1) == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static void ReleaseTimerResolution(bool raised)
    {
        if (!raised)
        {
            return;
        }

        try
        {
            TimeEndPeriod(1);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }
    }

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint period);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint period);

    private static byte[] CaptureJpeg(
        ScreenCaptureSource capture,
        ImageCodecInfo encoder,
        EncoderParameters parameters)
    {
        var frame = capture.Capture();
        using var payload = new MemoryStream();
        frame.Save(payload, encoder, parameters);
        return payload.ToArray();
    }
}
