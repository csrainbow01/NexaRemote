using System.Drawing.Imaging;
using System.Diagnostics;
using NexaRemote.App;

namespace NexaRemote.CodecSmokeTest;

internal static class Program
{
    private const int Width = 1280;
    private const int Height = 720;
    private const int FrameCount = 90;
    private const int Fps = 30;

    private static int Main()
    {
        try
        {
            return Run();
        }
        catch (Exception exception)
        {
            Console.WriteLine($"FAIL: {exception}");
            return 1;
        }
    }

    private static int Run()
    {
        Console.WriteLine($"Generating {FrameCount} frames at {Width}x{Height}...");
        using var encoder = new H264Encoder(Width, Height, Fps, 4_000_000);
        using var decoder = new H264Decoder();

        var nv12 = new byte[Width * Height * 3 / 2];
        var bgra = new byte[Width * Height * 4];
        var packets = new List<(byte[] Payload, bool KeyFrame)>();
        var encodeWatch = Stopwatch.StartNew();
        var firstChunkFrame = -1;
        var firstChunk = true;
        byte[]? firstParameterSets = null;
        var sampleTime = 0L;

        for (var frameIndex = 0; frameIndex < FrameCount; frameIndex++)
        {
            FillBgra(bgra, frameIndex);
            unsafe
            {
                fixed (byte* source = bgra)
                fixed (byte* destination = nv12)
                {
                    Nv12Converter.BgraToNv12(
                        (IntPtr)source,
                        Width * 4,
                        Width,
                        Height,
                        (IntPtr)destination);
                }
            }

            foreach (var chunk in encoder.Encode(nv12, sampleTime, 10_000_000L / Fps))
            {
                if (firstChunkFrame < 0)
                {
                    firstChunkFrame = frameIndex;
                }

                var keyFrame = H264NalUtil.ContainsIdr(chunk);
                var payload = chunk;
                var currentSets = keyFrame
                    ? H264NalUtil.ExtractParameterSets(chunk)
                    : Array.Empty<byte>();
                if (firstChunk)
                {
                    firstParameterSets = currentSets;
                    if (!keyFrame)
                    {
                        Console.WriteLine("FAIL: first encoded chunk is not an IDR access unit.");
                        return 1;
                    }
                    firstChunk = false;
                }
                else if (keyFrame &&
                         currentSets.Length == 0 &&
                         firstParameterSets is { Length: > 0 })
                {
                    payload = H264NalUtil.Combine(firstParameterSets, chunk);
                }

                var captureTimeMs16 = (ushort)((frameIndex * 37 + 11) & 0xFFFF);
                var packet = ScreenFrameProtocol.CreateFrame(
                    ScreenFrameProtocol.CodecH264,
                    keyFrame,
                    Width,
                    Height,
                    packets.Count,
                    payload,
                    captureTimeMs16);
                if (!ScreenFrameProtocol.TryReadHeader(packet, out var header) ||
                    header.Codec != ScreenFrameProtocol.CodecH264 ||
                    header.Width != Width ||
                    header.Height != Height ||
                    header.Sequence != packets.Count ||
                    header.KeyFrame != keyFrame ||
                    header.CaptureTimeMs16 != captureTimeMs16)
                {
                    Console.WriteLine("FAIL: packet header did not round-trip.");
                    return 1;
                }

                packets.Add((packet[ScreenFrameProtocol.HeaderSize..], keyFrame));
            }

            sampleTime += 10_000_000L / Fps;
        }

        foreach (var chunk in encoder.Flush())
        {
            var keyFrame = H264NalUtil.ContainsIdr(chunk);
            packets.Add((chunk, keyFrame));
        }

        encodeWatch.Stop();
        if (firstChunkFrame != 0)
        {
            Console.WriteLine(
                $"FAIL: low-latency encoder did not emit its first chunk on input frame 0 " +
                $"(got frame {firstChunkFrame}, lowLatency={encoder.LowLatencyEnabled}).");
            return 1;
        }
        if (firstParameterSets is null || firstParameterSets.Length == 0)
        {
            Console.WriteLine("FAIL: no SPS/PPS parameter sets were found in the first chunk.");
            return 1;
        }

        var decodeWatch = Stopwatch.StartNew();
        var firstDecodedPacket = -1;
        var decodedFrames = 0;
        var decodedSize = Size.Empty;
        var decodeTime = 0L;
        for (var packetIndex = 0; packetIndex < packets.Count; packetIndex++)
        {
            var payload = packets[packetIndex].Payload;
            var frame = decoder.Decode(payload, 0, payload.Length, decodeTime);
            decodeTime += 333_333;
            if (frame is null)
            {
                continue;
            }
            if (firstDecodedPacket < 0)
            {
                firstDecodedPacket = packetIndex;
            }

            decodedFrames++;
            decodedSize = new Size(frame.Width, frame.Height);
            if (decodedFrames == 1)
            {
                using var bitmap = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppRgb);
                var bits = bitmap.LockBits(
                    new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                    ImageLockMode.WriteOnly,
                    PixelFormat.Format32bppRgb);
                try
                {
                    Nv12Converter.Nv12ToBgra(
                        frame.Nv12,
                        frame.Width,
                        frame.Height,
                        bits.Scan0,
                        bits.Stride);
                }
                finally
                {
                    bitmap.UnlockBits(bits);
                }

                var center = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
                Console.WriteLine($"First decoded frame center pixel: {center.R},{center.G},{center.B}");
            }
        }

        while (decoder.Flush() is { } remaining)
        {
            decodedFrames++;
            decodedSize = new Size(remaining.Width, remaining.Height);
        }

        decodeWatch.Stop();

        // MF_LOW_LATENCY emits frames immediately instead of buffering ~19
        // inputs. The MFT may occasionally defer its very first output by one
        // access unit and then drain two frames in the same Decode call;
        // H264Decoder keeps only the newest frame for display, so allow one
        // coalesced display frame while requiring every input to be decoded.
        if (!decoder.LowLatencyEnabled || firstDecodedPacket < 0 || firstDecodedPacket > 1)
        {
            Console.WriteLine(
                $"FAIL: low-latency decoder did not return its first frame within two inputs " +
                $"(first={firstDecodedPacket}, lowLatency={decoder.LowLatencyEnabled}).");
            return 1;
        }
        if (packets.Count != FrameCount || decoder.TotalDecodedFrames != FrameCount ||
            decodedFrames < FrameCount - 2)
        {
            Console.WriteLine(
                $"FAIL: decoder produced {decoder.TotalDecodedFrames} frames and returned " +
                $"{decodedFrames} for {packets.Count} inputs ({FrameCount} expected, " +
                $"lowLatency={decoder.LowLatencyEnabled}).");
            return 1;
        }

        var minimumFrames = FrameCount * 6 / 10;
        if (decodedFrames < minimumFrames)
        {
            Console.WriteLine(
                $"FAIL: only {decodedFrames} of {FrameCount} frames were returned for display.");
            return 1;
        }

        var inputBytes = packets.Sum(packet => (long)packet.Payload.Length);
        var encodeFps = FrameCount / encodeWatch.Elapsed.TotalSeconds;
        var decodeFps = decodedFrames / decodeWatch.Elapsed.TotalSeconds;
        var keyFrames = packets
            .Select((packet, index) => (packet.KeyFrame, index))
            .Where(value => value.KeyFrame)
            .Select(value => value.index)
            .ToArray();
        Console.WriteLine(
            $"Keyframes ({keyFrames.Length}): {string.Join(", ", keyFrames.Take(20))}" +
            (keyFrames.Length > 20 ? " ..." : string.Empty));
        Console.WriteLine($"PASS: encoded {FrameCount} frames ({packets.Count} packets, " +
            $"{inputBytes / 1024} KiB, {encodeFps:F1} fps).");
        Console.WriteLine(
            $"PASS: decoded {decoder.TotalDecodedFrames} frames total, " +
            $"{decodedFrames} returned for display at {decodedSize.Width}x{decodedSize.Height} " +
            $"({decodeFps:F1} fps).");
        Console.WriteLine(
            $"PASS: low-latency codec path (encoder={encoder.LowLatencyEnabled}, " +
            $"decoder={decoder.LowLatencyEnabled}) emitted the first chunk at input frame 0, " +
            $"returned the first decoded frame by input {firstDecodedPacket}, and decoded " +
            $"{decoder.TotalDecodedFrames}/{FrameCount} frames ({decodedFrames} returned for display).");

        if (!TestPipeline(packets))
        {
            return 1;
        }

        return TestAdaptiveRate() && TestScreenFrameScaler() ? 0 : 1;
    }

    private static bool TestScreenFrameScaler()
    {
        // 1:1 conversion must stay byte-identical to the existing converter.
        const int eqWidth = 320;
        const int eqHeight = 240;
        var eqSource = new byte[eqWidth * eqHeight * 4];
        FillScalerPattern(eqSource, eqWidth, eqHeight);
        var eqExpected = new byte[eqWidth * eqHeight * 3 / 2];
        var eqActual = new byte[eqWidth * eqHeight * 3 / 2];
        unsafe
        {
            fixed (byte* source = eqSource)
            fixed (byte* expected = eqExpected)
            fixed (byte* actual = eqActual)
            {
                Nv12Converter.BgraToNv12(
                    (IntPtr)source,
                    eqWidth * 4,
                    eqWidth,
                    eqHeight,
                    (IntPtr)expected);
                new ScreenFrameScaler(eqWidth, eqHeight, eqWidth, eqHeight)
                    .ScaleToNv12((IntPtr)source, eqWidth * 4, (IntPtr)actual);
            }
        }

        if (!eqExpected.AsSpan().SequenceEqual(eqActual))
        {
            Console.WriteLine("FAIL: ScreenFrameScaler 1:1 NV12 output differs from Nv12Converter.");
            return false;
        }

        Console.WriteLine("PASS: ScreenFrameScaler 1:1 NV12 output matches Nv12Converter byte-for-byte.");

        // Solid colour downscale: every luma and chroma sample must stay exact.
        const int sourceWidth = 1920;
        const int sourceHeight = 1080;
        const int targetWidth = 1280;
        const int targetHeight = 720;
        var frame = new byte[sourceWidth * sourceHeight * 4];
        for (var i = 0; i < frame.Length; i += 4)
        {
            frame[i] = 30;
            frame[i + 1] = 50;
            frame[i + 2] = 200;
            frame[i + 3] = 255;
        }

        var nv12 = new byte[targetWidth * targetHeight * 3 / 2];
        var multi = new ScreenFrameScaler(sourceWidth, sourceHeight, targetWidth, targetHeight);
        unsafe
        {
            fixed (byte* source = frame)
            fixed (byte* destination = nv12)
            {
                multi.ScaleToNv12((IntPtr)source, sourceWidth * 4, (IntPtr)destination);
            }
        }

        var expectedY = (byte)(((66 * 200 + 129 * 50 + 25 * 30 + 128) >> 8) + 16);
        var expectedU = (byte)(((-38 * 200 - 74 * 50 + 112 * 30 + 128) >> 8) + 128);
        var expectedV = (byte)(((112 * 200 - 94 * 50 - 18 * 30 + 128) >> 8) + 128);
        var lumaCount = targetWidth * targetHeight;
        for (var i = 0; i < lumaCount; i++)
        {
            if (nv12[i] != expectedY)
            {
                Console.WriteLine(
                    $"FAIL: solid downscale luma mismatch at {i}: {nv12[i]} != {expectedY}.");
                return false;
            }
        }
        for (var i = lumaCount; i < nv12.Length; i += 2)
        {
            if (nv12[i] != expectedU || nv12[i + 1] != expectedV)
            {
                Console.WriteLine(
                    $"FAIL: solid downscale chroma mismatch at {i}: ({nv12[i]},{nv12[i + 1]}) != ({expectedU},{expectedV}).");
                return false;
            }
        }

        // Parallel row partitions must produce exactly the sequential result.
        FillScalerPattern(frame, sourceWidth, sourceHeight);
        var single = new ScreenFrameScaler(sourceWidth, sourceHeight, targetWidth, targetHeight, partitionCount: 1);
        var singleNv12 = new byte[nv12.Length];
        var multiNv12 = new byte[nv12.Length];
        unsafe
        {
            fixed (byte* source = frame)
            fixed (byte* sequential = singleNv12)
            fixed (byte* parallel = multiNv12)
            {
                single.ScaleToNv12((IntPtr)source, sourceWidth * 4, (IntPtr)sequential);
                multi.ScaleToNv12((IntPtr)source, sourceWidth * 4, (IntPtr)parallel);
            }
        }

        if (!singleNv12.AsSpan().SequenceEqual(multiNv12))
        {
            Console.WriteLine("FAIL: parallel ScreenFrameScaler output differs from sequential output.");
            return false;
        }

        var benchmarkWatch = Stopwatch.StartNew();
        for (var run = 0; run < 10; run++)
        {
            unsafe
            {
                fixed (byte* source = frame)
                fixed (byte* destination = nv12)
                {
                    multi.ScaleToNv12((IntPtr)source, sourceWidth * 4, (IntPtr)destination);
                }
            }
        }
        benchmarkWatch.Stop();
        Console.WriteLine(
            $"PASS: solid 1080p->720p NV12 downscale exact; parallel output matches sequential " +
            $"({benchmarkWatch.Elapsed.TotalMilliseconds / 10d:F2} ms/frame).");

        // Gradient/scaled output must agree with a floating-point bilinear reference.
        const int gradSourceWidth = 640;
        const int gradSourceHeight = 360;
        const int gradTargetWidth = 424;
        const int gradTargetHeight = 240;
        var gradient = new byte[gradSourceWidth * gradSourceHeight * 4];
        FillScalerPattern(gradient, gradSourceWidth, gradSourceHeight);
        var gradientNv12 = new byte[gradTargetWidth * gradTargetHeight * 3 / 2];
        unsafe
        {
            fixed (byte* source = gradient)
            fixed (byte* destination = gradientNv12)
            {
                new ScreenFrameScaler(gradSourceWidth, gradSourceHeight, gradTargetWidth, gradTargetHeight)
                    .ScaleToNv12((IntPtr)source, gradSourceWidth * 4, (IntPtr)destination);
            }
        }

        var reference = ReferenceScaledNv12(gradient, gradSourceWidth, gradSourceHeight, gradTargetWidth, gradTargetHeight);
        var maxLumaDiff = 0;
        var maxChromaDiff = 0;
        var referenceLumaCount = gradTargetWidth * gradTargetHeight;
        for (var i = 0; i < referenceLumaCount; i++)
        {
            maxLumaDiff = Math.Max(maxLumaDiff, Math.Abs(gradientNv12[i] - reference[i]));
        }
        for (var i = referenceLumaCount; i < gradientNv12.Length; i++)
        {
            maxChromaDiff = Math.Max(maxChromaDiff, Math.Abs(gradientNv12[i] - reference[i]));
        }
        if (maxLumaDiff > 2 || maxChromaDiff > 2)
        {
            Console.WriteLine(
                $"FAIL: scaled NV12 differs from bilinear reference (max luma {maxLumaDiff}, max chroma {maxChromaDiff}).");
            return false;
        }
        Console.WriteLine(
            $"PASS: scaled {gradSourceWidth}x{gradSourceHeight} -> {gradTargetWidth}x{gradTargetHeight} NV12 matches " +
            $"bilinear reference (max luma diff {maxLumaDiff}, max chroma diff {maxChromaDiff}).");

        // Region scaling (cursor overlay path) must equal the cropped full frame.
        const int regionTargetWidth = 320;
        const int regionTargetHeight = 180;
        var regionScaler = new ScreenFrameScaler(
            gradSourceWidth,
            gradSourceHeight,
            regionTargetWidth,
            regionTargetHeight);
        var fullBgra = new byte[regionTargetWidth * regionTargetHeight * 4];
        const int rx0 = 100;
        const int ry0 = 50;
        const int rx1 = 164;
        const int ry1 = 98;
        const int patchWidth = rx1 - rx0;
        const int patchHeight = ry1 - ry0;
        var patchBgra = new byte[patchWidth * patchHeight * 4];
        unsafe
        {
            fixed (byte* source = gradient)
            fixed (byte* full = fullBgra)
            fixed (byte* patch = patchBgra)
            {
                regionScaler.ScaleBgra((IntPtr)source, gradSourceWidth * 4, (IntPtr)full, regionTargetWidth * 4);
                regionScaler.ScaleBgraRegion(
                    (IntPtr)source,
                    gradSourceWidth * 4,
                    (IntPtr)patch,
                    patchWidth * 4,
                    rx0,
                    ry0,
                    rx1,
                    ry1);
            }
        }
        for (var y = 0; y < patchHeight; y++)
        {
            for (var x = 0; x < patchWidth; x++)
            {
                var fullOffset = ((ry0 + y) * regionTargetWidth + rx0 + x) * 4;
                var patchOffset = (y * patchWidth + x) * 4;
                for (var channel = 0; channel < 4; channel++)
                {
                    if (patchBgra[patchOffset + channel] != fullBgra[fullOffset + channel])
                    {
                        Console.WriteLine(
                            $"FAIL: ScaleBgraRegion differs from full frame at ({rx0 + x},{ry0 + y}) channel {channel}.");
                        return false;
                    }
                }
            }
        }

        Console.WriteLine("PASS: ScaleBgraRegion matches the cropped ScaleBgra output byte-for-byte.");
        return true;
    }

    private static byte[] ReferenceScaledNv12(
        byte[] source,
        int sourceWidth,
        int sourceHeight,
        int targetWidth,
        int targetHeight)
    {
        var bgra = new byte[targetWidth * targetHeight * 4];
        for (var dy = 0; dy < targetHeight; dy++)
        {
            var sourceY = Math.Clamp((dy + 0.5) * sourceHeight / targetHeight - 0.5, 0, sourceHeight - 1);
            var y0 = (int)sourceY;
            var y1 = Math.Min(y0 + 1, sourceHeight - 1);
            var fy = sourceY - y0;
            for (var dx = 0; dx < targetWidth; dx++)
            {
                var sourceX = Math.Clamp((dx + 0.5) * sourceWidth / targetWidth - 0.5, 0, sourceWidth - 1);
                var x0 = (int)sourceX;
                var x1 = Math.Min(x0 + 1, sourceWidth - 1);
                var fx = sourceX - x0;
                var offset = (dy * targetWidth + dx) * 4;
                for (var channel = 0; channel < 3; channel++)
                {
                    var p00 = source[(y0 * sourceWidth + x0) * 4 + channel];
                    var p01 = source[(y0 * sourceWidth + x1) * 4 + channel];
                    var p10 = source[(y1 * sourceWidth + x0) * 4 + channel];
                    var p11 = source[(y1 * sourceWidth + x1) * 4 + channel];
                    var top = p00 + (p01 - p00) * fx;
                    var bottom = p10 + (p11 - p10) * fx;
                    var value = top + (bottom - top) * fy;
                    bgra[offset + channel] = (byte)Math.Clamp(
                        (int)Math.Round(value, MidpointRounding.AwayFromZero),
                        0,
                        255);
                }
                bgra[offset + 3] = 255;
            }
        }

        var nv12 = new byte[targetWidth * targetHeight * 3 / 2];
        unsafe
        {
            fixed (byte* sourcePointer = bgra)
            fixed (byte* destinationPointer = nv12)
            {
                Nv12Converter.BgraToNv12(
                    (IntPtr)sourcePointer,
                    targetWidth * 4,
                    targetWidth,
                    targetHeight,
                    (IntPtr)destinationPointer);
            }
        }
        return nv12;
    }

    private static void FillScalerPattern(byte[] bgra, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 4;
                var block = ((x / 37) + (y / 29)) & 1;
                bgra[offset] = (byte)((x * 3 + y * 5 + (block == 0 ? 0 : 90)) & 0xFF);
                bgra[offset + 1] = (byte)((x * 7 + y * 2 + 40) & 0xFF);
                bgra[offset + 2] = (byte)((x + y * 11 + (block == 0 ? 90 : 0)) & 0xFF);
                bgra[offset + 3] = 255;
            }
        }
    }

    private static bool TestPipeline(List<(byte[] Payload, bool KeyFrame)> packets)
    {
        if (packets.Count < 90 ||
            !packets[0].KeyFrame ||
            !packets[30].KeyFrame ||
            !packets[60].KeyFrame)
        {
            Console.WriteLine("FAIL: pipeline test expects IDRs at packets 0, 30 and 60.");
            return false;
        }

        static void WaitForQuiet(H264VideoPipeline pipeline, int expectedDecoded, int timeoutMs)
        {
            var deadline = Environment.TickCount64 + timeoutMs;
            while (Environment.TickCount64 < deadline)
            {
                if (pipeline.DecodedFrames >= expectedDecoded && pipeline.QueueDepth == 0)
                {
                    Thread.Sleep(40);
                    if (pipeline.DecodedFrames >= expectedDecoded && pipeline.QueueDepth == 0)
                    {
                        return;
                    }
                }
                Thread.Sleep(10);
            }
        }

        // A. Paced stream: every access unit decodes in order, no drops or
        // keyframe requests, and frames are coalesced only when the UI lags.
        using (var pipeline = new H264VideoPipeline())
        {
            var rendered = 0;
            var keyFrameRequests = 0;
            string? failure = null;
            pipeline.FrameReady += bitmap =>
            {
                bitmap.Dispose();
                Interlocked.Increment(ref rendered);
            };
            pipeline.Failed += message => failure ??= message;
            pipeline.KeyFrameNeeded += () => Interlocked.Increment(ref keyFrameRequests);

            foreach (var (payload, keyFrame) in packets)
            {
                pipeline.Enqueue(payload, 0, payload.Length, keyFrame);
                Thread.Sleep(15);
            }
            WaitForQuiet(pipeline, packets.Count, 5000);
            if (failure is not null)
            {
                Console.WriteLine($"FAIL: paced pipeline reported an error: {failure}");
                return false;
            }
            if (pipeline.DecodedFrames != packets.Count)
            {
                Console.WriteLine(
                    $"FAIL: paced pipeline decoded {pipeline.DecodedFrames}/{packets.Count} frames " +
                    $"(dropped {pipeline.DroppedFrames}, queue {pipeline.QueueDepth}, " +
                    $"keyframe requests {keyFrameRequests}).");
                return false;
            }
            if (pipeline.DroppedFrames != 0 || Volatile.Read(ref keyFrameRequests) != 0)
            {
                Console.WriteLine(
                    $"FAIL: paced pipeline dropped {pipeline.DroppedFrames} frames or requested " +
                    $"{keyFrameRequests} keyframes.");
                return false;
            }
            if (Volatile.Read(ref rendered) < 20 || pipeline.DecodedFrames < Volatile.Read(ref rendered))
            {
                Console.WriteLine(
                    $"FAIL: paced pipeline rendered only {rendered} frames for {pipeline.DecodedFrames} decoded.");
                return false;
            }
            Console.WriteLine(
                $"PASS: paced H264VideoPipeline decoded {pipeline.DecodedFrames}/{packets.Count} frames, " +
                $"rendered {rendered}, dropped 0.");
        }

        // B. Byte cap: a frame over the 16 MB queue budget is rejected and
        // requests a keyframe; non-key frames are ignored until the next IDR.
        using (var pipeline = new H264VideoPipeline())
        {
            var rendered = 0;
            var keyFrameRequests = 0;
            string? failure = null;
            pipeline.FrameReady += bitmap =>
            {
                bitmap.Dispose();
                Interlocked.Increment(ref rendered);
            };
            pipeline.Failed += message => failure ??= message;
            pipeline.KeyFrameNeeded += () => Interlocked.Increment(ref keyFrameRequests);

            var oversized = new byte[16 * 1024 * 1024 + 1];
            pipeline.Enqueue(oversized, 0, oversized.Length, keyFrame: false);
            if (Volatile.Read(ref keyFrameRequests) < 1 || pipeline.DroppedFrames < 1)
            {
                Console.WriteLine(
                    $"FAIL: oversized frame did not trigger a keyframe request " +
                    $"(requests {keyFrameRequests}, dropped {pipeline.DroppedFrames}).");
                return false;
            }
            pipeline.Enqueue(packets[1].Payload, 0, packets[1].Payload.Length, keyFrame: false);
            if (pipeline.DroppedFrames < 2)
            {
                Console.WriteLine("FAIL: non-key frame was accepted while waiting for a keyframe after byte-cap overflow.");
                return false;
            }

            for (var index = 30; index < packets.Count; index++)
            {
                var (payload, keyFrame) = packets[index];
                pipeline.Enqueue(payload, 0, payload.Length, keyFrame);
                Thread.Sleep(10);
            }
            WaitForQuiet(pipeline, 60, 5000);
            if (failure is not null)
            {
                Console.WriteLine($"FAIL: byte-cap recovery pipeline reported an error: {failure}");
                return false;
            }
            if (pipeline.DecodedFrames != 60 || Volatile.Read(ref rendered) < 20 ||
                Volatile.Read(ref keyFrameRequests) < 1)
            {
                Console.WriteLine(
                    $"FAIL: byte-cap recovery decoded {pipeline.DecodedFrames}/60, rendered {rendered}, " +
                    $"requests {keyFrameRequests}, dropped {pipeline.DroppedFrames}.");
                return false;
            }
            Console.WriteLine(
                $"PASS: H264VideoPipeline rejected a >16 MB frame, requested a keyframe, and recovered {rendered} rendered frames.");
        }

        // C. Queue capacity (60): fill the queue while the decoder worker is
        // parked in FrameReady, then enqueue one more non-key frame. The stale
        // queue is dropped, a keyframe is requested, and IDR 60 recovers.
        using (var pipeline = new H264VideoPipeline())
        {
            var rendered = 0;
            var keyFrameRequests = 0;
            string? failure = null;
            var firstRendered = new ManualResetEventSlim(false);
            var releaseFirst = new ManualResetEventSlim(false);
            var firstClaimed = 0;
            pipeline.FrameReady += bitmap =>
            {
                bitmap.Dispose();
                Interlocked.Increment(ref rendered);
                if (Interlocked.Exchange(ref firstClaimed, 1) == 0)
                {
                    firstRendered.Set();
                    releaseFirst.Wait(5000);
                }
            };
            pipeline.Failed += message => failure ??= message;
            pipeline.KeyFrameNeeded += () => Interlocked.Increment(ref keyFrameRequests);

            try
            {
                pipeline.Enqueue(packets[0].Payload, 0, packets[0].Payload.Length, keyFrame: true);
                if (!firstRendered.Wait(3000))
                {
                    Console.WriteLine("FAIL: capacity test setup never rendered its first frame.");
                    return false;
                }

                for (var index = 1; index <= 59; index++)
                {
                    pipeline.Enqueue(packets[index].Payload, 0, packets[index].Payload.Length, keyFrame: false);
                }
                // Duplicate one non-key payload only to reach 60 queued items;
                // the whole queue is cleared before anything else decodes.
                pipeline.Enqueue(packets[1].Payload, 0, packets[1].Payload.Length, keyFrame: false);
                if (pipeline.QueueDepth != 60)
                {
                    Console.WriteLine($"FAIL: capacity test queue depth was {pipeline.QueueDepth} before overflow (expected 60).");
                    return false;
                }
                pipeline.Enqueue(packets[61].Payload, 0, packets[61].Payload.Length, keyFrame: false);
                if (Volatile.Read(ref keyFrameRequests) < 1 ||
                    pipeline.QueueDepth != 0 ||
                    pipeline.DroppedFrames < 61)
                {
                    Console.WriteLine(
                        $"FAIL: capacity overflow produced requests={keyFrameRequests}, " +
                        $"queue={pipeline.QueueDepth}, dropped={pipeline.DroppedFrames} (expected >=1, 0, >=61).");
                    return false;
                }
            }
            finally
            {
                releaseFirst.Set();
                firstRendered.Dispose();
                releaseFirst.Dispose();
            }

            Thread.Sleep(60);
            for (var index = 60; index < packets.Count; index++)
            {
                var (payload, keyFrame) = packets[index];
                pipeline.Enqueue(payload, 0, payload.Length, keyFrame);
                Thread.Sleep(10);
            }
            WaitForQuiet(pipeline, 31, 5000);
            if (failure is not null)
            {
                Console.WriteLine($"FAIL: capacity recovery pipeline reported an error: {failure}");
                return false;
            }
            if (pipeline.DecodedFrames != 31 || Volatile.Read(ref rendered) < 20)
            {
                Console.WriteLine(
                    $"FAIL: capacity recovery decoded {pipeline.DecodedFrames}/31, rendered {rendered}, " +
                    $"dropped {pipeline.DroppedFrames}, requests {keyFrameRequests}.");
                return false;
            }
            Console.WriteLine(
                $"PASS: H264VideoPipeline overflowed its 60-frame queue, requested a keyframe, and recovered {rendered} rendered frames.");
        }

        // D. Stale queued frames (over 350 ms): the decoder worker drops the
        // expired queue, resets its decoder, requests a keyframe, and recovers
        // from the next IDR.
        using (var pipeline = new H264VideoPipeline())
        {
            var rendered = 0;
            var keyFrameRequests = 0;
            string? failure = null;
            var firstRendered = new ManualResetEventSlim(false);
            var releaseFirst = new ManualResetEventSlim(false);
            var firstClaimed = 0;
            pipeline.FrameReady += bitmap =>
            {
                bitmap.Dispose();
                Interlocked.Increment(ref rendered);
                if (Interlocked.Exchange(ref firstClaimed, 1) == 0)
                {
                    firstRendered.Set();
                    releaseFirst.Wait(5000);
                }
            };
            pipeline.Failed += message => failure ??= message;
            pipeline.KeyFrameNeeded += () => Interlocked.Increment(ref keyFrameRequests);

            try
            {
                pipeline.Enqueue(packets[0].Payload, 0, packets[0].Payload.Length, keyFrame: true);
                if (!firstRendered.Wait(3000))
                {
                    Console.WriteLine("FAIL: stale-age test setup never rendered its first frame.");
                    return false;
                }
                pipeline.Enqueue(packets[1].Payload, 0, packets[1].Payload.Length, keyFrame: false);
                pipeline.Enqueue(packets[2].Payload, 0, packets[2].Payload.Length, keyFrame: false);
                Thread.Sleep(500);
                releaseFirst.Set();

                var requestDeadline = Environment.TickCount64 + 3000;
                while (Volatile.Read(ref keyFrameRequests) < 1 &&
                       Environment.TickCount64 < requestDeadline)
                {
                    Thread.Sleep(10);
                }
                if (Volatile.Read(ref keyFrameRequests) < 1 || pipeline.DroppedFrames < 2)
                {
                    Console.WriteLine(
                        $"FAIL: stale queued frames produced requests={keyFrameRequests}, " +
                        $"dropped={pipeline.DroppedFrames} (expected >=1, >=2).");
                    return false;
                }
            }
            finally
            {
                releaseFirst.Set();
                firstRendered.Dispose();
                releaseFirst.Dispose();
            }

            for (var index = 30; index < packets.Count; index++)
            {
                var (payload, keyFrame) = packets[index];
                pipeline.Enqueue(payload, 0, payload.Length, keyFrame);
                Thread.Sleep(10);
            }
            WaitForQuiet(pipeline, 61, 5000);
            if (failure is not null)
            {
                Console.WriteLine($"FAIL: stale-age recovery pipeline reported an error: {failure}");
                return false;
            }
            if (pipeline.DecodedFrames != 61 || Volatile.Read(ref rendered) < 20)
            {
                Console.WriteLine(
                    $"FAIL: stale-age recovery decoded {pipeline.DecodedFrames}/61, rendered {rendered}, " +
                    $"dropped {pipeline.DroppedFrames}, requests {keyFrameRequests}.");
                return false;
            }
            Console.WriteLine(
                $"PASS: H264VideoPipeline dropped frames older than 350 ms, requested a keyframe, and recovered {rendered} rendered frames.");
        }

        return TestAdaptiveProfile();
    }
    private static bool TestAdaptiveProfile()
    {
        var nv12 = new byte[Width * Height * 3 / 2];
        // Cover both a mid profile and the lowest adaptive profile the
        // controller can select: both must emit an IDR on input frame 0 with
        // low-latency enabled and produce one chunk for every input frame.
        var profiles = new[]
        {
            (Fps: 15, Bitrate: 600_000),
            (Fps: AdaptiveStreamRateController.MinFps, Bitrate: AdaptiveStreamRateController.MinBitrate),
        };
        foreach (var (profileFps, bitrate) in profiles)
        {
            using var encoder = new H264Encoder(Width, Height, profileFps, bitrate);
            var chunkCount = 0;
            var firstKeyFrame = -1;
            var firstChunk = -1;
            var sampleTime = 0L;
            var frameCount = profileFps * 2;
            for (var frame = 0; frame < frameCount; frame++)
            {
                var chunks = encoder.Encode(nv12, sampleTime, 10_000_000L / profileFps);
                sampleTime += 10_000_000L / profileFps;
                foreach (var chunk in chunks)
                {
                    if (firstChunk < 0)
                    {
                        firstChunk = frame;
                    }
                    if (firstKeyFrame < 0 && H264NalUtil.ContainsIdr(chunk))
                    {
                        firstKeyFrame = frame;
                    }
                    chunkCount++;
                }
            }
            if (!encoder.LowLatencyEnabled ||
                firstChunk != 0 ||
                firstKeyFrame != 0 ||
                chunkCount != frameCount)
            {
                Console.WriteLine(
                    $"FAIL: adaptive encoder profile ({profileFps} fps / {bitrate} bps) did not emit " +
                    $"an immediate IDR with low-latency (lowLatency={encoder.LowLatencyEnabled}, " +
                    $"chunks {chunkCount}/{frameCount}, first chunk at frame {firstChunk}, " +
                    $"first IDR at frame {firstKeyFrame}).");
                return false;
            }

            Console.WriteLine(
                $"PASS: adaptive encoder profile ({profileFps} fps / {bitrate / 1000} kbps) emitted " +
                $"an IDR at input frame 0 ({chunkCount} chunks from {frameCount} frames).");
        }

        return true;
    }

    private static void FillBgra(byte[] bgra, int frameIndex)
    {
        var shift = frameIndex * 6;
        for (var y = 0; y < Height; y++)
        {
            var row = y * Width * 4;
            for (var x = 0; x < Width; x++)
            {
                var offset = row + x * 4;
                var band = ((x + shift) / 64 + y / 64) & 1;
                bgra[offset] = (byte)(40 + (x * 160 / Width) + band * 30);
                bgra[offset + 1] = (byte)(60 + (y * 140 / Height) + band * 20);
                bgra[offset + 2] = (byte)(80 + ((x + shift) % Width) * 120 / Width);
                bgra[offset + 3] = 255;
            }
        }
    }

    private static bool TestAdaptiveRate()
    {
        return TestDisplayCeilings()
            && TestFrameLagClock()
            && TestProtocolTimestamp()
            && TestRollingBitrateMeter()
            && TestAdaptiveControllerPolicy()
            && TestDynamicEncoderControls();
    }

    private static bool TestRollingBitrateMeter()
    {
        var meter = new RollingBitrateMeter();
        meter.Reset(2000, 500_000);
        var tooSoon = meter.Add(2050, 506_250);
        if (tooSoon != 0d)
        {
            Console.WriteLine($"FAIL: bitrate meter sampled a 50 ms span as {tooSoon:F0} bps.");
            return false;
        }

        const long stepBytes = 25_000;
        for (var step = 1; step <= 10; step++)
        {
            var rate = meter.Add(2000 + step * 200L, 500_000 + step * stepBytes);
            if (Math.Abs(rate - 1_000_000d) > 1d)
            {
                Console.WriteLine(
                    $"FAIL: steady 1 Mbps stream reported {rate:F0} bps at step {step}.");
                return false;
            }
        }

        // With no new bytes the rolling window must decay to zero.
        var staticAt = 4200L;
        var totalBytes = 500_000 + 10 * stepBytes;
        var lastRate = double.MaxValue;
        for (var step = 0; step < 10; step++)
        {
            staticAt += 200;
            lastRate = meter.Add(staticAt, totalBytes);
            if (lastRate < -0.01)
            {
                Console.WriteLine($"FAIL: bitrate meter produced a negative rate ({lastRate:F0} bps).");
                return false;
            }
        }
        if (lastRate > 1d)
        {
            Console.WriteLine($"FAIL: static stream still reported {lastRate:F0} bps after 2 s with no bytes.");
            return false;
        }

        var reset = new RollingBitrateMeter();
        reset.Reset(0, 0);
        var afterReset = reset.Add(200, 25_000);
        if (Math.Abs(afterReset - 1_000_000d) > 1d)
        {
            Console.WriteLine($"FAIL: bitrate meter after reset reported {afterReset:F0} bps.");
            return false;
        }
        Console.WriteLine("PASS: rolling bitrate meter reports actual sent bitrate over its 1 s window and decays to zero.");
        return true;
    }

    private static bool TestDisplayCeilings()
    {
        var cases = new (int Refresh, int Ceiling)[]
        {
            (0, 60),
            (1, 60),
            (-5, 60),
            (24, 24),
            (30, 30),
            (59, 59),
            (60, 60),
            (120, 120),
            (144, 120),
            (240, 120),
        };
        foreach (var (refresh, ceiling) in cases)
        {
            var actual = DisplayCapability.ComputeStreamFpsCeiling(refresh);
            if (actual != ceiling)
            {
                Console.WriteLine(
                    $"FAIL: refresh {refresh} Hz produced stream ceiling {actual} fps (expected {ceiling}).");
                return false;
            }
        }

        var refreshHz = DisplayCapability.GetPrimaryRefreshRateHz();
        var ceilingFps = DisplayCapability.GetStreamFpsCeiling();
        if (refreshHz < 0 || ceilingFps < 1 || ceilingFps > AdaptiveStreamRateController.MaxFps)
        {
            Console.WriteLine(
                $"FAIL: display capability returned refresh {refreshHz} Hz and ceiling {ceilingFps} fps.");
            return false;
        }
        var expectedDetected = refreshHz <= 1
            ? 60
            : Math.Clamp(refreshHz, 1, AdaptiveStreamRateController.MaxFps);
        if (ceilingFps != expectedDetected)
        {
            Console.WriteLine(
                $"FAIL: detected refresh {refreshHz} Hz produced ceiling {ceilingFps} fps (expected {expectedDetected}).");
            return false;
        }
        Console.WriteLine(
            $"PASS: display capability detected {refreshHz} Hz refresh, {ceilingFps} fps stream ceiling.");

        var tiny = new AdaptiveStreamRateController(1, 0);
        if (tiny.DeviceCeilingFps != 1 || tiny.TargetFps != 1)
        {
            Console.WriteLine(
                $"FAIL: 1 Hz display produced {tiny.DeviceCeilingFps} fps ceiling / {tiny.TargetFps} fps target.");
            return false;
        }
        var slow = new AdaptiveStreamRateController(24, 0);
        if (slow.DeviceCeilingFps != 24 || slow.TargetFps != 24)
        {
            Console.WriteLine(
                $"FAIL: 24 Hz display produced {slow.DeviceCeilingFps} fps ceiling / {slow.TargetFps} fps target (expected 24/24).");
            return false;
        }
        var normal = new AdaptiveStreamRateController(60, 0);
        if (normal.DeviceCeilingFps != 60 || normal.TargetFps != 30)
        {
            Console.WriteLine(
                $"FAIL: 60 Hz display produced {normal.DeviceCeilingFps} fps ceiling / {normal.TargetFps} fps target (expected 60/30).");
            return false;
        }
        var high = new AdaptiveStreamRateController(500, 0);
        if (high.DeviceCeilingFps != AdaptiveStreamRateController.MaxFps ||
            high.TargetFps != AdaptiveStreamRateController.StartFps)
        {
            Console.WriteLine(
                $"FAIL: high device ceiling clamp produced {high.DeviceCeilingFps} fps ceiling / {high.TargetFps} fps target.");
            return false;
        }

        // A 24 Hz display keeps a pinned 24 fps target while bitrate adapts.
        slow.Update(RateSample(0, actualFps: 24));
        for (var now = 600L; now <= 7600; now += 200)
        {
            var decision = slow.Update(RateSample(now, actualFps: 24, recvFps: 24));
            if (decision.TargetFps != 24 || decision.Pressure || decision.Severe)
            {
                Console.WriteLine(
                    $"FAIL: 24 Hz controller changed to {decision.TargetFps} fps / pressure={decision.Pressure} at t={now} ms.");
                return false;
            }
        }
        if (slow.TargetBitrate != AdaptiveStreamRateController.MaxBitrate)
        {
            Console.WriteLine(
                $"FAIL: 24 Hz controller did not ramp bitrate to {AdaptiveStreamRateController.MaxBitrate} (got {slow.TargetBitrate}).");
            return false;
        }

        var capacityCases = new (double WorkMs, int Ceiling, int Expected)[]
        {
            (0d, 60, 60),
            (20d, 60, 47),
            (50d, 60, 19),
            (20d, 24, 24),
            (50d, 24, 19),
            (500d, 60, 1),
            (5d, 1, 1),
            (1d, 24, 24),
        };
        foreach (var (workMs, ceiling, expected) in capacityCases)
        {
            var actual = AdaptiveStreamRateController.EstimateLocalCapacityFps(workMs, ceiling);
            if (actual != expected)
            {
                Console.WriteLine(
                    $"FAIL: EstimateLocalCapacityFps({workMs}, {ceiling}) = {actual} (expected {expected}).");
                return false;
            }
        }

        var jpegMin = AdaptiveStreamRateController.JpegQualityForBitrate(AdaptiveStreamRateController.MinBitrate);
        var jpegStart = AdaptiveStreamRateController.JpegQualityForBitrate(AdaptiveStreamRateController.StartBitrate);
        var jpegMax = AdaptiveStreamRateController.JpegQualityForBitrate(AdaptiveStreamRateController.MaxBitrate);
        if (AdaptiveStreamRateController.JpegQualityForBitrate(AdaptiveStreamRateController.MinBitrate / 2) != jpegMin ||
            jpegMin != 50 ||
            AdaptiveStreamRateController.JpegQualityForBitrate(AdaptiveStreamRateController.MaxBitrate * 2) != jpegMax ||
            jpegMax != 95 ||
            jpegStart is < 69 or > 71 ||
            AdaptiveStreamRateController.JpegQualityForBitrate(3_300_000) >= jpegStart ||
            AdaptiveStreamRateController.JpegQualityForBitrate(1_000_000) <= jpegMin ||
            AdaptiveStreamRateController.JpegQualityForBitrate(10_000_000) <=
                AdaptiveStreamRateController.JpegQualityForBitrate(7_000_000) ||
            AdaptiveStreamRateController.JpegQualityForBitrate(7_000_000) >= jpegMax)
        {
            Console.WriteLine(
                $"FAIL: JPEG quality mapping is not bounded or monotonic " +
                $"(min={jpegMin}, start={jpegStart}, max={jpegMax}).");
            return false;
        }

        Console.WriteLine(
            "PASS: display ceilings keep targets at min(30, refresh) without forcing sub-30 Hz displays up to 30.");
        return true;
    }

    private static bool TestFrameLagClock()
    {
        var cases = new (int Capture16, long NowMs, int Expected)[]
        {
            (4264, 70_000, 200),        // same 16-bit epoch
            (4464, 70_000, 0),          // captured this millisecond
            (65480, 65_600, 120),       // wraps across the 65536 ms boundary
            (65535, 65_636, 101),       // zero mapped to 65535 adds at most 1 ms
            (5000, 70_000, 60_000),     // future-looking => clamped stale value
            (1000, 200_000, 2392),      // three epochs back
        };
        foreach (var (capture16, nowMs, expected) in cases)
        {
            var actual = FrameLagClock.ComputeFrameLagMs(capture16, nowMs);
            if (actual != expected)
            {
                Console.WriteLine(
                    $"FAIL: frame lag for capture16={capture16}, now={nowMs} was {actual} ms (expected {expected}).");
                return false;
            }
        }
        Console.WriteLine(
            "PASS: host-clock frame lag reconstruction handles epoch wrap and clamping.");
        return true;
    }

    private static bool TestProtocolTimestamp()
    {
        var payload = new byte[] { 0x00, 0x00, 0x00, 0x01, 0x65, 0x88 };
        var packet = ScreenFrameProtocol.CreateFrame(
            ScreenFrameProtocol.CodecH264,
            keyFrame: true,
            width: 640,
            height: 360,
            sequence: 42,
            payload,
            captureTimeMs16: 0xBEEF);
        if (!ScreenFrameProtocol.TryReadHeader(packet, out var header) ||
            header.Codec != ScreenFrameProtocol.CodecH264 ||
            !header.KeyFrame ||
            header.Width != 640 ||
            header.Height != 360 ||
            header.Sequence != 42 ||
            header.CaptureTimeMs16 != 0xBEEF ||
            !packet.AsSpan(ScreenFrameProtocol.HeaderSize).SequenceEqual(payload))
        {
            Console.WriteLine("FAIL: screen frame header capture timestamp did not round-trip.");
            return false;
        }

        var legacy = ScreenFrameProtocol.CreateFrame(
            ScreenFrameProtocol.CodecH264,
            keyFrame: false,
            width: 640,
            height: 360,
            sequence: 43,
            payload);
        if (!ScreenFrameProtocol.TryReadHeader(legacy, out var legacyHeader) ||
            legacyHeader.CaptureTimeMs16 != 0)
        {
            Console.WriteLine("FAIL: screen frame header without a timestamp must read as zero.");
            return false;
        }

        Console.WriteLine("PASS: screen frame header carries the 16-bit host capture timestamp.");
        return true;
    }

    private static bool PolicyConstantsDiffer(
        int minBitrate,
        int maxBitrate,
        int startBitrate,
        int startFps,
        int minFps,
        int maxFps)
    {
        return minBitrate != 500_000 ||
            maxBitrate != 50_000_000 ||
            startBitrate != 4_000_000 ||
            startFps != 30 ||
            minFps != 30 ||
            maxFps != 120;
    }

    private static bool TestAdaptiveControllerPolicy()
    {
        var MinBitrate = AdaptiveStreamRateController.MinBitrate;
        var MaxBitrate = AdaptiveStreamRateController.MaxBitrate;
        var StartBitrate = AdaptiveStreamRateController.StartBitrate;
        var PinnedFps = AdaptiveStreamRateController.StartFps;

        static int Cut(int value, double factor, int floor) =>
            Math.Max(floor, (int)Math.Round(value * factor));

        if (PolicyConstantsDiffer(
                MinBitrate,
                MaxBitrate,
                StartBitrate,
                PinnedFps,
                AdaptiveStreamRateController.MinFps,
                AdaptiveStreamRateController.MaxFps))
        {
            Console.WriteLine(
                $"FAIL: adaptive policy constants changed unexpectedly " +
                $"({MinBitrate}/{StartBitrate}/{MaxBitrate} bps, " +
                $"{AdaptiveStreamRateController.MinFps}-{AdaptiveStreamRateController.MaxFps} fps, start {PinnedFps} fps).");
            return false;
        }

        // 1. Healthy stream: FPS stays pinned at 30 while bitrate ramps 1.5x
        // every 350 ms after the 550 ms settle window.
        var controller = new AdaptiveStreamRateController(75, 0);
        if (controller.DeviceCeilingFps != 75 ||
            controller.TargetFps != PinnedFps ||
            controller.TargetBitrate != StartBitrate)
        {
            Console.WriteLine(
                $"FAIL: controller did not start at 75 Hz ceiling / {PinnedFps} fps / {StartBitrate} bps " +
                $"(got {controller.DeviceCeilingFps} Hz / {controller.TargetFps} fps / {controller.TargetBitrate} bps).");
            return false;
        }
        var initial = controller.Update(RateSample(0));
        var settleSample = controller.Update(RateSample(300));
        if (initial.Changed || initial.Pressure || initial.Severe ||
            settleSample.Changed || controller.TargetBitrate != StartBitrate)
        {
            Console.WriteLine("FAIL: controller changed rate during the 550 ms settle window.");
            return false;
        }
        var raiseTimes = new List<long>();
        var previousBitrate = controller.TargetBitrate;
        for (var now = 600L; now <= 3600; now += 200)
        {
            var decision = controller.Update(RateSample(now));
            if (decision.Pressure || decision.Severe)
            {
                Console.WriteLine($"FAIL: healthy stream produced pressure at t={now} ms.");
                return false;
            }
            if (decision.TargetFps != PinnedFps || controller.TargetFps != PinnedFps)
            {
                Console.WriteLine($"FAIL: healthy ramp moved FPS to {controller.TargetFps} at t={now} ms.");
                return false;
            }
            if (decision.Changed != (controller.TargetBitrate != previousBitrate))
            {
                Console.WriteLine($"FAIL: controller Changed flag was wrong at t={now} ms.");
                return false;
            }
            if (decision.Changed)
            {
                raiseTimes.Add(now);
            }
            previousBitrate = controller.TargetBitrate;
        }
        var expectedRaiseTimes = new long[] { 600, 1000, 1400, 1800, 2200, 2600, 3000 };
        if (controller.TargetBitrate != MaxBitrate ||
            !raiseTimes.SequenceEqual(expectedRaiseTimes))
        {
            Console.WriteLine(
                $"FAIL: healthy ramp ended at {controller.TargetBitrate} bps with raises at " +
                $"[{string.Join(", ", raiseTimes)}] ms.");
            return false;
        }
        Console.WriteLine(
            $"PASS: healthy ramp kept {PinnedFps} fps pinned and raised bitrate 1.5x every 350 ms " +
            $"to {MaxBitrate / 1_000_000d:F1} Mbps ({raiseTimes.Count} changes).");

        // 2. The ramp only runs when the encoder actually uses at least 70% of
        // the current budget; static/compressible content keeps its bitrate low.
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0, actualBitrate: 0));
        var underused = controller.Update(RateSample(600, actualBitrate: 1_000_000));
        if (underused.Pressure || underused.Changed || controller.TargetBitrate != StartBitrate)
        {
            Console.WriteLine("FAIL: bitrate ramp ignored an underused 1 Mbps stream.");
            return false;
        }
        var usedAtEdge = controller.Update(RateSample(1000, actualBitrate: 2_800_000));
        if (usedAtEdge.Pressure || !usedAtEdge.Changed || controller.TargetBitrate != 6_000_000)
        {
            Console.WriteLine(
                $"FAIL: exact 70% usage did not raise bitrate to 6000000 (got {controller.TargetBitrate}).");
            return false;
        }
        var underNext = controller.Update(RateSample(1400, actualBitrate: 4_199_999));
        if (underNext.Pressure || underNext.Changed || controller.TargetBitrate != 6_000_000)
        {
            Console.WriteLine(
                $"FAIL: under-70% usage raised bitrate to {controller.TargetBitrate} at t=1400 ms.");
            return false;
        }
        var usedNext = controller.Update(RateSample(1800, actualBitrate: 4_200_000));
        if (usedNext.Pressure || !usedNext.Changed || controller.TargetBitrate != 9_000_000)
        {
            Console.WriteLine(
                $"FAIL: 70% usage of the 6 Mbps budget did not raise bitrate to 9000000 (got {controller.TargetBitrate}).");
            return false;
        }
        Console.WriteLine("PASS: bitrate ramp required actual usage of at least 70% of the current budget.");

        // 3. Non-severe pressure cuts 0.85x every 250 ms down to the 500 kbps floor.
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0));
        var expected = Cut(StartBitrate, 0.85, MinBitrate);
        var cut = controller.Update(RateSample(600, queue: 8));
        if (!cut.Pressure || cut.Severe || !cut.Changed ||
            cut.TargetFps != PinnedFps || controller.TargetBitrate != expected)
        {
            Console.WriteLine(
                $"FAIL: first non-severe queue cut produced {controller.TargetBitrate} bps / " +
                $"{controller.TargetFps} fps (pressure={cut.Pressure}, severe={cut.Severe}).");
            return false;
        }
        var tooSoon = controller.Update(RateSample(849, queue: 8));
        if (!tooSoon.Pressure || tooSoon.Severe || tooSoon.Changed ||
            controller.TargetBitrate != expected)
        {
            Console.WriteLine("FAIL: non-severe bitrate cut repeated before the 250 ms interval.");
            return false;
        }
        var nonSevereCuts = 1;
        var reachedFloor = false;
        for (var at = 850L; at <= 6000; at += 250)
        {
            var before = controller.TargetBitrate;
            expected = Cut(expected, 0.85, MinBitrate);
            var decision = controller.Update(RateSample(at, queue: 8));
            if (!decision.Pressure || decision.Severe ||
                decision.TargetFps != PinnedFps ||
                controller.TargetBitrate != expected ||
                decision.Changed != (controller.TargetBitrate != before))
            {
                Console.WriteLine(
                    $"FAIL: non-severe cut at t={at} ms produced {controller.TargetFps} fps / " +
                    $"{controller.TargetBitrate} bps (expected {PinnedFps} fps / {expected} bps; " +
                    $"pressure={decision.Pressure}, severe={decision.Severe}).");
                return false;
            }
            if (decision.Changed)
            {
                nonSevereCuts++;
            }
            if (!reachedFloor && controller.TargetBitrate == MinBitrate)
            {
                reachedFloor = true;
            }
            if (reachedFloor && at >= 4000)
            {
                break;
            }
        }
        if (!reachedFloor || controller.TargetBitrate != MinBitrate)
        {
            Console.WriteLine("FAIL: non-severe pressure did not reach the 0.5 Mbps floor.");
            return false;
        }
        Console.WriteLine(
            $"PASS: non-severe pressure cut 0.85x every 250 ms to the {MinBitrate / 1_000_000d:F1} Mbps floor " +
            $"({nonSevereCuts} cuts) while FPS stayed at 30.");

        // 4. Severe pressure cuts 0.65x every 250 ms down to the same floor.
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0));
        expected = StartBitrate;
        var severeCuts = 0;
        for (var at = 600L; at <= 2600; at += 250)
        {
            var before = controller.TargetBitrate;
            expected = Cut(expected, 0.65, MinBitrate);
            var decision = controller.Update(RateSample(at, dropped: 8));
            if (!decision.Pressure || !decision.Severe ||
                decision.TargetFps != PinnedFps ||
                controller.TargetBitrate != expected ||
                decision.Changed != (controller.TargetBitrate != before))
            {
                Console.WriteLine(
                    $"FAIL: severe cut at t={at} ms produced {controller.TargetFps} fps / " +
                    $"{controller.TargetBitrate} bps (expected {PinnedFps} fps / {expected} bps; " +
                    $"pressure={decision.Pressure}, severe={decision.Severe}).");
                return false;
            }
            if (decision.Changed)
            {
                severeCuts++;
            }
        }
        if (controller.TargetBitrate != MinBitrate || severeCuts < 5)
        {
            Console.WriteLine(
                $"FAIL: severe pressure ended at {controller.TargetBitrate} bps after {severeCuts} cuts.");
            return false;
        }
        Console.WriteLine(
            "PASS: severe pressure cut 0.65x every 250 ms to the 0.5 Mbps floor without moving FPS.");

        // 5. Recovery waits for the 900 ms pressure hold, raises 1.25x every
        // 650 ms while the congestion episode is remembered, then forgets it
        // after 4 s of calm so the ramp returns to 1.5x every 350 ms.
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0));
        var severeSetup = controller.Update(RateSample(600, dropped: 8));
        if (!severeSetup.Pressure || !severeSetup.Severe || controller.TargetBitrate != 2_600_000)
        {
            Console.WriteLine(
                $"FAIL: recovery setup expected 2600000 bps after a severe cut (got {controller.TargetBitrate}).");
            return false;
        }
        var calmEarly = controller.Update(RateSample(849));
        var calmBeforeHold = controller.Update(RateSample(1499));
        if (calmEarly.Pressure || calmEarly.Changed || calmBeforeHold.Pressure ||
            calmBeforeHold.Changed || controller.TargetBitrate != 2_600_000)
        {
            Console.WriteLine(
                $"FAIL: recovery began before the 900 ms hold expired (bitrate {controller.TargetBitrate}).");
            return false;
        }
        var firstRecovery = controller.Update(RateSample(1500));
        if (firstRecovery.Pressure || !firstRecovery.Changed ||
            firstRecovery.TargetFps != PinnedFps || controller.TargetBitrate != 3_250_000)
        {
            Console.WriteLine(
                $"FAIL: first recovery raise produced {controller.TargetBitrate} bps (expected 3250000).");
            return false;
        }
        var congestedEarly = controller.Update(RateSample(2149));
        if (congestedEarly.Changed || congestedEarly.Pressure || controller.TargetBitrate != 3_250_000)
        {
            Console.WriteLine(
                $"FAIL: congested recovery raised again before 650 ms (bitrate {controller.TargetBitrate}).");
            return false;
        }
        var secondRecovery = controller.Update(RateSample(2150));
        if (secondRecovery.Pressure || !secondRecovery.Changed ||
            controller.TargetBitrate != 4_062_500)
        {
            Console.WriteLine(
                $"FAIL: second congested raise produced {controller.TargetBitrate} bps (expected 4062500).");
            return false;
        }
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0));
        controller.Update(RateSample(600, dropped: 8));
        var forgotten = controller.Update(RateSample(4600));
        if (forgotten.Pressure || !forgotten.Changed || controller.TargetBitrate != 3_900_000)
        {
            Console.WriteLine(
                $"FAIL: congestion memory after 4 s of calm produced {controller.TargetBitrate} bps " +
                "(expected 1.5x raise to 3900000).");
            return false;
        }
        Console.WriteLine(
            "PASS: recovery waited 900 ms, raised 1.25x every 650 ms while congested, and returned to 1.5x after 4 s calm.");

        // 6. Unhealthy-but-not-congested readings block recovery without cutting.
        var blockers = new (string Name, StreamRateSample Sample)[]
        {
            ("under-70% actual bitrate", RateSample(1000, actualBitrate: 4_199_999)),
            ("send time above half interval", RateSample(1000, sendMs: 17d)),
            ("decoded FPS below ramp threshold", RateSample(1000, recvFps: 24d)),
            ("frame age above 100 ms", RateSample(1000, frameAgeMs: 101)),
            ("RTT above healthy allowance", RateSample(1000, rttMs: 81)),
            ("frame lag above healthy allowance", RateSample(1000, frameLagMs: 181)),
            ("queued frames above 3", RateSample(1000, queue: 4)),
            ("dropped frames above 0", RateSample(1000, dropped: 2)),
            ("single replaced JPEG frame", RateSample(1000, videoMode: false, recvFps: 30d, replacedFrames: 1)),
        };
        foreach (var (name, blockedSample) in blockers)
        {
            controller = new AdaptiveStreamRateController(60, 0);
            controller.Update(RateSample(0));
            var ramp = controller.Update(RateSample(600));
            if (!ramp.Changed || controller.TargetBitrate != 6_000_000)
            {
                Console.WriteLine(
                    $"FAIL: setup for recovery blocker '{name}' did not raise bitrate to 6000000 " +
                    $"(got {controller.TargetBitrate}).");
                return false;
            }
            var blocked = controller.Update(blockedSample);
            if (blocked.Pressure || blocked.Severe || blocked.Changed ||
                controller.TargetBitrate != 6_000_000)
            {
                Console.WriteLine(
                    $"FAIL: blocker '{name}' pressure={blocked.Pressure} severe={blocked.Severe} " +
                    $"changed={blocked.Changed} bitrate={controller.TargetBitrate} (expected no cut, no raise).");
                return false;
            }
            var allowed = controller.Update(RateSample(1001));
            if (!allowed.Changed || allowed.Pressure || controller.TargetBitrate != 9_000_000)
            {
                Console.WriteLine(
                    $"FAIL: healthy sample after blocker '{name}' produced {controller.TargetBitrate} bps " +
                    "(expected 9000000).");
                return false;
            }
        }
        Console.WriteLine(
            "PASS: unhealthy-but-not-congested readings blocked the bitrate ramp, and the next healthy reading raised it.");

        // 7. RTT pressure cuts bitrate without moving FPS and keeps a 20 s
        // sliding-minimum baseline.
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0, rttMs: 20));
        var rttPressure = controller.Update(RateSample(600, rttMs: 120));
        if (!rttPressure.Pressure || rttPressure.Severe ||
            rttPressure.TargetFps != PinnedFps ||
            controller.TargetBitrate != 3_400_000 ||
            Math.Abs(controller.BaselineRttMs - 20d) > 0.01)
        {
            Console.WriteLine(
                $"FAIL: RTT inflation above baseline produced pressure={rttPressure.Pressure} " +
                $"severe={rttPressure.Severe} target={controller.TargetBitrate} baseline={controller.BaselineRttMs:F1} ms.");
            return false;
        }
        var rttSevere = controller.Update(RateSample(850, rttMs: 250));
        if (!rttSevere.Pressure || !rttSevere.Severe ||
            rttSevere.TargetFps != PinnedFps ||
            controller.TargetBitrate != 2_210_000)
        {
            Console.WriteLine(
                $"FAIL: RTT spike produced pressure={rttSevere.Pressure} severe={rttSevere.Severe} " +
                $"bitrate={controller.TargetBitrate} (expected 2210000).");
            return false;
        }
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0, rttMs: 20));
        controller.Update(RateSample(8000, rttMs: 120));
        controller.Update(RateSample(15000, rttMs: 120));
        controller.Update(RateSample(20000, rttMs: 120));
        if (Math.Abs(controller.BaselineRttMs - 20d) > 0.01)
        {
            Console.WriteLine(
                $"FAIL: RTT baseline forgot the 20 ms sample before the 20 s window expired " +
                $"(baseline {controller.BaselineRttMs:F1} ms).");
            return false;
        }
        controller.Update(RateSample(20001, rttMs: 120));
        if (Math.Abs(controller.BaselineRttMs - 120d) > 0.01)
        {
            Console.WriteLine(
                $"FAIL: RTT baseline did not expire the old 20 ms sample after 20 s " +
                $"(baseline {controller.BaselineRttMs:F1} ms).");
            return false;
        }
        Console.WriteLine(
            "PASS: RTT pressure cuts bitrate only and uses a 20 s sliding-minimum baseline.");

        // 8. Host-clock delivery lag drives pressure independently of RTT.
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0, rttMs: 20));
        var lagAtLimit = controller.Update(RateSample(600, rttMs: 20, frameLagMs: 270));
        if (lagAtLimit.Pressure || lagAtLimit.Changed || controller.TargetBitrate != StartBitrate)
        {
            Console.WriteLine(
                $"FAIL: lag at the 270 ms threshold produced pressure={lagAtLimit.Pressure} " +
                $"changed={lagAtLimit.Changed} bitrate={controller.TargetBitrate}.");
            return false;
        }
        var lagPressure = controller.Update(RateSample(850, rttMs: 20, frameLagMs: 271));
        if (!lagPressure.Pressure || lagPressure.Severe ||
            controller.TargetBitrate != 3_400_000 || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: lag above the threshold produced pressure={lagPressure.Pressure} " +
                $"severe={lagPressure.Severe} bitrate={controller.TargetBitrate}.");
            return false;
        }
        var lagSevere = controller.Update(RateSample(1100, rttMs: 20, frameLagMs: 471));
        if (!lagSevere.Pressure || !lagSevere.Severe ||
            controller.TargetBitrate != 2_210_000 || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: severe delivery lag produced pressure={lagSevere.Pressure} " +
                $"severe={lagSevere.Severe} bitrate={controller.TargetBitrate}.");
            return false;
        }
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0, rttMs: 100));
        var slowLagAtLimit = controller.Update(RateSample(600, rttMs: 100, frameLagMs: 350));
        var slowLagPressure = controller.Update(RateSample(850, rttMs: 100, frameLagMs: 351));
        var slowLagSevere = controller.Update(RateSample(1100, rttMs: 100, frameLagMs: 551));
        if (slowLagAtLimit.Pressure || slowLagAtLimit.Changed ||
            !slowLagPressure.Pressure || slowLagPressure.Severe ||
            !slowLagSevere.Pressure || !slowLagSevere.Severe ||
            controller.TargetBitrate != 2_210_000)
        {
            Console.WriteLine(
                $"FAIL: lag thresholds on a 100 ms baseline were " +
                $"ok={slowLagAtLimit.Pressure}/{slowLagAtLimit.Changed} " +
                $"pressure={slowLagPressure.Pressure}/{slowLagPressure.Severe} " +
                $"severe={slowLagSevere.Pressure}/{slowLagSevere.Severe} " +
                $"bitrate={controller.TargetBitrate}.");
            return false;
        }
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0, frameLagMs: -1));
        var lagAbsent = controller.Update(RateSample(600, frameLagMs: -1));
        if (lagAbsent.Pressure || !lagAbsent.Changed || controller.TargetBitrate != 6_000_000)
        {
            Console.WriteLine("FAIL: an absent frame-lag measurement (older viewer) should be ignored.");
            return false;
        }
        Console.WriteLine("PASS: host-clock delivery lag pressure and recovery-gating thresholds are correct.");

        // 9. Receiver warm-up is ignored; a sustained decoded-FPS deficit needs
        // 800 ms of fresh confirmation, and healthy feedback resets the timer.
        controller = new AdaptiveStreamRateController(60, 0);
        for (var now = 0L; now <= 2400; now += 200)
        {
            var warm = controller.Update(RateSample(now, actualFps: 30, recvFps: 0, actualBitrate: 0));
            if (warm.Pressure || warm.Severe)
            {
                Console.WriteLine($"FAIL: receiver warm-up (recvFps=0) triggered pressure at t={now} ms.");
                return false;
            }
        }
        if (controller.TargetBitrate != StartBitrate || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: receiver warm-up changed rate to {controller.TargetFps} fps / {controller.TargetBitrate} bps.");
            return false;
        }
        var stalledA = controller.Update(RateSample(2600, actualFps: 30, recvFps: 0));
        var stalledB = controller.Update(RateSample(3200, actualFps: 30, recvFps: 0));
        var stalledC = controller.Update(RateSample(3400, actualFps: 30, recvFps: 0));
        if (stalledA.Pressure || stalledA.Severe ||
            stalledB.Pressure || stalledB.Severe ||
            !stalledC.Pressure || !stalledC.Severe ||
            controller.TargetBitrate != 2_600_000 || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: sustained receiver stall produced A={stalledA.Pressure}/{stalledA.Severe} " +
                $"B={stalledB.Pressure}/{stalledB.Severe} C={stalledC.Pressure}/{stalledC.Severe} " +
                $"bitrate={controller.TargetBitrate} fps={controller.TargetFps}.");
            return false;
        }
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0, actualFps: 30, recvFps: 30));
        var dipA = controller.Update(RateSample(600, actualFps: 30, recvFps: 5));
        var dipB = controller.Update(RateSample(1300, actualFps: 30, recvFps: 5));
        if (dipA.Pressure || dipB.Pressure || controller.TargetBitrate != StartBitrate)
        {
            Console.WriteLine("FAIL: decoded-FPS dip triggered pressure before 800 ms confirmation.");
            return false;
        }
        var healthyBlip = controller.Update(RateSample(1400, actualFps: 30, recvFps: 30));
        if (healthyBlip.Pressure || !healthyBlip.Changed || controller.TargetBitrate != 6_000_000)
        {
            Console.WriteLine(
                $"FAIL: healthy blip after a dip produced pressure={healthyBlip.Pressure} " +
                $"changed={healthyBlip.Changed} bitrate={controller.TargetBitrate}.");
            return false;
        }
        var dipC = controller.Update(RateSample(1500, actualFps: 30, recvFps: 5));
        var dipD = controller.Update(RateSample(2200, actualFps: 30, recvFps: 5));
        if (dipC.Pressure || dipD.Pressure)
        {
            Console.WriteLine("FAIL: low-FPS confirmation timer was not reset by healthy feedback.");
            return false;
        }
        var dipConfirmed = controller.Update(RateSample(2300, actualFps: 30, recvFps: 5));
        if (!dipConfirmed.Pressure || !dipConfirmed.Severe ||
            controller.TargetBitrate != 3_900_000 || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: sustained decoded-FPS deficit produced pressure={dipConfirmed.Pressure} " +
                $"severe={dipConfirmed.Severe} bitrate={controller.TargetBitrate}.");
            return false;
        }
        Console.WriteLine(
            "PASS: receiver warm-up was ignored and decoded-FPS deficits needed 800 ms of fresh confirmation.");

        // 10. Static/idle streams are not congestion and do not ramp.
        controller = new AdaptiveStreamRateController(60, 0);
        for (var now = 0L; now <= 4000; now += 200)
        {
            var idle = controller.Update(RateSample(now, actualFps: 0, recvFps: 0, actualBitrate: 0));
            if (idle.Pressure || idle.Severe || controller.TargetFps != PinnedFps ||
                controller.TargetBitrate != StartBitrate)
            {
                Console.WriteLine(
                    $"FAIL: static screen triggered pressure or ramp at t={now} ms " +
                    $"(pressure={idle.Pressure}, bitrate={controller.TargetBitrate}).");
                return false;
            }
        }
        controller = new AdaptiveStreamRateController(60, 0);
        for (var now = 0L; now <= 4000; now += 200)
        {
            var idleLow = controller.Update(RateSample(now, actualFps: 1, recvFps: 0, actualBitrate: 0));
            if (idleLow.Pressure || idleLow.Severe || controller.TargetFps != PinnedFps ||
                controller.TargetBitrate != StartBitrate)
            {
                Console.WriteLine(
                    $"FAIL: 1 fps idle screen triggered pressure or ramp at t={now} ms " +
                    $"(pressure={idleLow.Pressure}, bitrate={controller.TargetBitrate}).");
                return false;
            }
        }
        Console.WriteLine("PASS: static and 1 fps idle streams produced no pressure and kept the 30 fps / 4 Mbps baseline.");

        // 11. Decoded-FPS lag after encoder start waits for the 1.1 s receiver
        // lag window, then applies the normal 800 ms confirmation.
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0, actualFps: 30, recvFps: 30));
        var lagEarly = controller.Update(
            RateSample(600, actualFps: 30, recvFps: 5, encoderStartedAtMs: 600));
        var lagMid = controller.Update(
            RateSample(1200, actualFps: 30, recvFps: 5, encoderStartedAtMs: 600));
        var lagStarted = controller.Update(
            RateSample(1700, actualFps: 30, recvFps: 5, encoderStartedAtMs: 600));
        var lagPending = controller.Update(
            RateSample(2200, actualFps: 30, recvFps: 5, encoderStartedAtMs: 600));
        var lagConfirmed = controller.Update(
            RateSample(2500, actualFps: 30, recvFps: 5, encoderStartedAtMs: 600));
        if (lagEarly.Pressure || lagEarly.Severe ||
            lagMid.Pressure || lagMid.Severe ||
            lagStarted.Pressure || lagStarted.Severe ||
            lagPending.Pressure || !lagConfirmed.Pressure || !lagConfirmed.Severe ||
            controller.TargetBitrate != 2_600_000 || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: encoder-start decoded-FPS lag produced early={lagEarly.Pressure}/{lagEarly.Severe} " +
                $"mid={lagMid.Pressure}/{lagMid.Severe} started={lagStarted.Pressure}/{lagStarted.Severe} " +
                $"pending={lagPending.Pressure}/{lagPending.Severe} " +
                $"confirmed={lagConfirmed.Pressure}/{lagConfirmed.Severe} " +
                $"bitrate={controller.TargetBitrate}.");
            return false;
        }
        Console.WriteLine(
            "PASS: receiver FPS lag after encoder start was ignored until the lag window expired, then sustained low FPS cut bitrate.");

        // 12. Host send stalls cut bitrate even when viewer feedback is stale;
        // stale queue/drop/age numbers are ignored.
        controller = new AdaptiveStreamRateController(60, 0);
        var sendOk = controller.Update(
            RateSample(600, sendMs: 26.6, feedbackFresh: false, rttMs: -1, recvFps: 0));
        var sendEdge = controller.Update(
            RateSample(850, sendMs: 28.3, feedbackFresh: false, rttMs: -1, recvFps: 0));
        if (sendOk.Pressure || sendOk.Changed || sendEdge.Pressure || sendEdge.Changed ||
            controller.TargetBitrate != StartBitrate)
        {
            Console.WriteLine("FAIL: send time below the 85% pressure threshold should not change rate.");
            return false;
        }
        var sendPressure = controller.Update(
            RateSample(1100, sendMs: 28.4, feedbackFresh: false, rttMs: -1, recvFps: 0, queue: 3, dropped: 5));
        if (!sendPressure.Pressure || sendPressure.Severe ||
            controller.TargetBitrate != 3_400_000 || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: slow host send produced pressure={sendPressure.Pressure} " +
                $"severe={sendPressure.Severe} bitrate={controller.TargetBitrate}.");
            return false;
        }
        var sendSevere = controller.Update(
            RateSample(1350, sendMs: 41.7, feedbackFresh: false, rttMs: -1, recvFps: 0));
        if (!sendSevere.Pressure || !sendSevere.Severe ||
            controller.TargetBitrate != 2_210_000 || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: send stall above 125% of the frame interval produced " +
                $"pressure={sendSevere.Pressure} severe={sendSevere.Severe} bitrate={controller.TargetBitrate}.");
            return false;
        }
        var sendStale = controller.Update(
            RateSample(1600, sendMs: 1d, feedbackFresh: false, rttMs: 20, recvFps: 30));
        if (sendStale.Pressure || sendStale.Changed || controller.TargetBitrate != 2_210_000)
        {
            Console.WriteLine("FAIL: stale receiver feedback changed or raised the stream rate.");
            return false;
        }
        Console.WriteLine("PASS: host send stalls cut bitrate while stale feedback was ignored.");

        // 13. Queue, drop, frame-age and JPEG replacement thresholds (fresh feedback only).
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0));
        var staleDrop = controller.Update(
            RateSample(
                600,
                feedbackFresh: false,
                rttMs: -1,
                recvFps: 0,
                dropped: 5,
                queue: 3,
                frameAgeMs: 500));
        if (staleDrop.Pressure || staleDrop.Changed || controller.TargetBitrate != StartBitrate)
        {
            Console.WriteLine("FAIL: queue/drop/frame-age readings were used even though feedback was stale.");
            return false;
        }
        var queueBelow = controller.Update(RateSample(850, queue: 7));
        if (queueBelow.Pressure || queueBelow.Changed || controller.TargetBitrate != StartBitrate)
        {
            Console.WriteLine("FAIL: seven queued frames should block a ramp without pressure.");
            return false;
        }
        var queueAtPressure = controller.Update(RateSample(1100, queue: 8));
        if (!queueAtPressure.Pressure || queueAtPressure.Severe ||
            controller.TargetBitrate != 3_400_000 || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: queue depth 8 produced pressure={queueAtPressure.Pressure} " +
                $"severe={queueAtPressure.Severe} bitrate={controller.TargetBitrate}.");
            return false;
        }
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0));
        var queueAtSevere = controller.Update(RateSample(600, queue: 16));
        if (!queueAtSevere.Pressure || !queueAtSevere.Severe ||
            controller.TargetBitrate != 2_600_000 || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: queue depth 16 produced pressure={queueAtSevere.Pressure} " +
                $"severe={queueAtSevere.Severe} bitrate={controller.TargetBitrate}.");
            return false;
        }
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0));
        var age150 = controller.Update(RateSample(850, frameAgeMs: 150));
        if (age150.Pressure || age150.Changed || controller.TargetBitrate != StartBitrate)
        {
            Console.WriteLine(
                $"FAIL: frame age 150 ms should block a ramp without pressure " +
                $"(pressure={age150.Pressure}, changed={age150.Changed}, bitrate={controller.TargetBitrate}).");
            return false;
        }
        var age151 = controller.Update(RateSample(1100, frameAgeMs: 151));
        if (!age151.Pressure || age151.Severe ||
            controller.TargetBitrate != 3_400_000 || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: frame age 151 ms produced pressure={age151.Pressure} " +
                $"severe={age151.Severe} bitrate={controller.TargetBitrate}.");
            return false;
        }
        var age301 = controller.Update(RateSample(1350, frameAgeMs: 301));
        if (!age301.Pressure || !age301.Severe ||
            controller.TargetBitrate != 2_210_000 || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: frame age 301 ms produced pressure={age301.Pressure} " +
                $"severe={age301.Severe} bitrate={controller.TargetBitrate}.");
            return false;
        }
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0));
        var droppedBelow = controller.Update(RateSample(600, dropped: 2));
        var droppedAtPressure = controller.Update(RateSample(850, dropped: 3));
        if (droppedBelow.Pressure || droppedBelow.Changed ||
            !droppedAtPressure.Pressure || droppedAtPressure.Severe ||
            controller.TargetBitrate != 3_400_000 || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: dropped thresholds produced below={droppedBelow.Pressure}/{droppedBelow.Changed} " +
                $"atPressure={droppedAtPressure.Pressure}/{droppedAtPressure.Severe} " +
                $"bitrate={controller.TargetBitrate}.");
            return false;
        }
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0));
        var droppedSevere = controller.Update(RateSample(600, dropped: 8));
        if (!droppedSevere.Pressure || !droppedSevere.Severe ||
            controller.TargetBitrate != 2_600_000 || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: dropped frames 8 produced pressure={droppedSevere.Pressure} " +
                $"severe={droppedSevere.Severe} bitrate={controller.TargetBitrate}.");
            return false;
        }
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0, videoMode: false, recvFps: 30));
        var jpegIdle = controller.Update(
            RateSample(600, videoMode: false, recvFps: 30, replacedFrames: 1));
        if (jpegIdle.Pressure || jpegIdle.Changed || controller.TargetBitrate != StartBitrate)
        {
            Console.WriteLine("FAIL: one replaced JPEG frame should block a ramp without pressure.");
            return false;
        }
        var jpegPressure = controller.Update(
            RateSample(850, videoMode: false, recvFps: 30, replacedFrames: 2));
        if (!jpegPressure.Pressure || jpegPressure.Severe ||
            controller.TargetBitrate != 3_400_000 || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: JPEG replacements produced pressure={jpegPressure.Pressure} " +
                $"severe={jpegPressure.Severe} bitrate={controller.TargetBitrate}.");
            return false;
        }
        var jpegSevere = controller.Update(
            RateSample(1100, videoMode: false, recvFps: 30, replacedFrames: 4));
        if (!jpegSevere.Pressure || !jpegSevere.Severe ||
            controller.TargetBitrate != 2_210_000 || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: heavy JPEG replacements produced pressure={jpegSevere.Pressure} " +
                $"severe={jpegSevere.Severe} bitrate={controller.TargetBitrate}.");
            return false;
        }
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0));
        var videoReplaced = controller.Update(RateSample(600, videoMode: true, replacedFrames: 4));
        if (videoReplaced.Pressure || !videoReplaced.Changed || controller.TargetBitrate != 6_000_000)
        {
            Console.WriteLine("FAIL: video samples must ignore JPEG replacement counts.");
            return false;
        }
        Console.WriteLine("PASS: queue, drop, frame-age and JPEG replacement thresholds behave as documented.");

        // 14. The settle window and encoder restart grace block cuts even under pressure.
        controller = new AdaptiveStreamRateController(60, 0);
        var settlePressure = controller.Update(RateSample(300, queue: 16));
        var afterSettle = controller.Update(RateSample(600, queue: 16));
        if (!settlePressure.Pressure || !settlePressure.Severe ||
            settlePressure.Changed || controller.TargetBitrate != 2_600_000 ||
            !afterSettle.Pressure || !afterSettle.Severe || !afterSettle.Changed)
        {
            Console.WriteLine(
                $"FAIL: initial settle pressure produced earlyChanged={settlePressure.Changed} " +
                $"afterChanged={afterSettle.Changed} target={controller.TargetBitrate}.");
            return false;
        }
        controller = new AdaptiveStreamRateController(60, 0);
        controller.Update(RateSample(0));
        var startSettle = controller.Update(
            RateSample(700, queue: 16, encoderStartedAtMs: 700));
        var startAfter = controller.Update(
            RateSample(1250, queue: 16, encoderStartedAtMs: 700));
        if (!startSettle.Pressure || !startSettle.Severe || startSettle.Changed ||
            !startAfter.Pressure || !startAfter.Severe || !startAfter.Changed ||
            controller.TargetBitrate != 2_600_000 || controller.TargetFps != PinnedFps)
        {
            Console.WriteLine(
                $"FAIL: encoder-start settle pressure produced earlyChanged={startSettle.Changed} " +
                $"afterChanged={startAfter.Changed} target={controller.TargetBitrate}.");
            return false;
        }
        Console.WriteLine("PASS: initial and encoder-start settle windows blocked pressure cuts until they expired.");
        return true;
    }
    private static bool TestDynamicEncoderControls()
    {
        const int width = 640;
        const int height = 360;
        var nv12 = new byte[width * height * 3 / 2];
        var sampleTime = 0L;
        using var encoder = new H264Encoder(width, height, 30, 4_000_000);
        if (encoder.Bitrate != 4_000_000 || !encoder.LowLatencyEnabled)
        {
            Console.WriteLine(
                $"FAIL: dynamic encoder test setup failed " +
                $"(bitrate={encoder.Bitrate}, lowLatency={encoder.LowLatencyEnabled}).");
            return false;
        }

        bool EncodeFrame(int frame, out bool keyFrame)
        {
            var ySize = width * height;
            for (var y = 0; y < height; y++)
            {
                var row = y * width;
                for (var x = 0; x < width; x++)
                {
                    var block = ((x + frame * 5) / 24 + y / 18) & 1;
                    nv12[row + x] = (byte)(40 + (x * 180 / width) + block * 28);
                }
            }
            for (var i = ySize; i < nv12.Length; i += 2)
            {
                nv12[i] = 110;
                nv12[i + 1] = 140;
            }

            var chunks = encoder.Encode(nv12, sampleTime, 10_000_000L / 30);
            sampleTime += 10_000_000L / 30;
            keyFrame = false;
            foreach (var chunk in chunks)
            {
                if (H264NalUtil.ContainsIdr(chunk))
                {
                    keyFrame = true;
                }
            }
            return chunks.Count == 1;
        }

        if (!EncodeFrame(0, out var firstKey) || !firstKey)
        {
            Console.WriteLine("FAIL: dynamic encoder test did not get an immediate IDR on frame 0.");
            return false;
        }
        for (var frame = 1; frame <= 3; frame++)
        {
            if (!EncodeFrame(frame, out var key) || key)
            {
                Console.WriteLine(
                    $"FAIL: unexpected frame output/IDR before bitrate retune at frame {frame}.");
                return false;
            }
        }

        if (!encoder.TrySetBitrate(800_000) || encoder.Bitrate != 800_000)
        {
            Console.WriteLine(
                $"FAIL: runtime bitrate change to 800 kbps was rejected (bitrate={encoder.Bitrate}).");
            return false;
        }
        for (var frame = 4; frame <= 8; frame++)
        {
            if (!EncodeFrame(frame, out var key))
            {
                Console.WriteLine($"FAIL: encoder did not emit one chunk at frame {frame} after bitrate retune.");
                return false;
            }
            if (key)
            {
                Console.WriteLine(
                    $"FAIL: runtime bitrate change forced an IDR at frame {frame} (no encoder rebuild expected).");
                return false;
            }
        }

        if (!encoder.TryRequestKeyFrame())
        {
            Console.WriteLine("FAIL: runtime forced keyframe request was rejected.");
            return false;
        }
        if (!EncodeFrame(9, out var forcedKey) || !forcedKey)
        {
            Console.WriteLine("FAIL: forced keyframe did not produce an IDR on the next encoded frame.");
            return false;
        }

        if (!encoder.TrySetBitrate(2_000_000) || encoder.Bitrate != 2_000_000)
        {
            Console.WriteLine(
                $"FAIL: second runtime bitrate change was rejected (bitrate={encoder.Bitrate}).");
            return false;
        }
        for (var frame = 10; frame <= 12; frame++)
        {
            if (!EncodeFrame(frame, out var key) || key)
            {
                Console.WriteLine(
                    $"FAIL: second bitrate change forced an unexpected IDR at frame {frame}.");
                return false;
            }
        }
        if (encoder.TrySetBitrate(0) || encoder.TrySetBitrate(-5) || encoder.Bitrate != 2_000_000)
        {
            Console.WriteLine(
                $"FAIL: invalid bitrate was accepted or changed state (bitrate={encoder.Bitrate}).");
            return false;
        }
        if (!encoder.TrySetBitrate(2_000_000))
        {
            Console.WriteLine("FAIL: setting the current bitrate should succeed.");
            return false;
        }

        Console.WriteLine(
            "PASS: H.264 encoder retunes bitrate without IDR/rebuild and forces an IDR on the next frame.");
        return true;
    }

    private static StreamRateSample RateSample(
        long nowMs,
        double actualFps = 30d,
        double localWorkMs = 5d,
        double sendMs = 1d,
        bool videoMode = true,
        bool feedbackFresh = true,
        int rttMs = 20,
        double? recvFps = null,
        int queue = 0,
        int dropped = 0,
        int frameAgeMs = 20,
        int frameLagMs = -1,
        int replacedFrames = 0,
        long encoderStartedAtMs = 0,
        double actualBitrate = 60_000_000d)
    {
        return new StreamRateSample(
            NowMs: nowMs,
            LocalWorkMs: localWorkMs,
            ActualFps: actualFps,
            ActualBitrate: actualBitrate,
            SendMs: sendMs,
            VideoMode: videoMode,
            FeedbackFresh: feedbackFresh,
            RttMs: rttMs,
            RecvFps: recvFps ?? actualFps,
            QueueDepth: queue,
            DroppedFrames: dropped,
            FrameAgeMs: frameAgeMs,
            FrameLagMs: frameLagMs,
            ReplacedFrames: replacedFrames,
            EncoderStartedAtMs: encoderStartedAtMs);
    }
}
