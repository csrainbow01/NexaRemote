using System.Runtime.InteropServices;

namespace NexaRemote.App;

internal sealed class DecodedVideoFrame
{
    public DecodedVideoFrame(int width, int height, byte[] nv12)
    {
        Width = width;
        Height = height;
        Nv12 = nv12;
    }

    public int Width { get; }

    public int Height { get; }

    public byte[] Nv12 { get; }
}

internal sealed class H264Encoder : IDisposable
{
    private const uint MainProfile = 77;
    private const int MinimumOutputBufferSize = 1024 * 1024;
    private readonly IMFTransform transform;
    private ICodecApi? codecApi;
    private int bitrate;
    private bool disposed;

    public H264Encoder(int width, int height, int fps, int bitrate)
    {
        MediaFoundationRuntime.EnsureStarted();
        Width = width;
        Height = height;
        Fps = fps;
        this.bitrate = bitrate;

        var comType = Type.GetTypeFromCLSID(MfGuids.ClsidH264Encoder, throwOnError: true)!;
        transform = (IMFTransform)Activator.CreateInstance(comType)!;
        LowLatencyEnabled = MfLowLatency.TryEnable(transform);

        var outputType = MfUtil.CreateVideoType(
            MfGuids.MfVideoFormatH264,
            width,
            height,
            fps,
            (uint)bitrate,
            MainProfile);
        try
        {
            outputType.SetUINT32(MfGuids.MfMtAllSamplesIndependent, 0);
            outputType.SetUINT32(MfGuids.MfMtMaxKeyframeSpacing, (uint)(fps * 2));
            MfUtil.ThrowIfFailed(transform.SetOutputType(0, outputType, 0), "Set H.264 output type");
        }
        finally
        {
            MfUtil.Release(outputType);
        }

        var inputType = MfUtil.CreateVideoType(MfGuids.MfVideoFormatNv12, width, height, fps);
        try
        {
            inputType.SetUINT32(MfGuids.MfMtDefaultStride, (uint)width);
            MfUtil.ThrowIfFailed(transform.SetInputType(0, inputType, 0), "Set NV12 input type");
        }
        finally
        {
            MfUtil.Release(inputType);
        }

        // With MF_LOW_LATENCY the encoder emits each access unit (and an IDR on
        // the first frame) immediately instead of buffering four frames first.
        MfUtil.ThrowIfFailed(
            transform.ProcessMessage(MfNative.MftMessageNotifyBeginStreaming, IntPtr.Zero),
            "Start H.264 encoder");
        codecApi = TryQueryCodecApi(transform);
    }

    public int Width { get; }

    public int Height { get; }

    public int Fps { get; }

    public int Bitrate => bitrate;

    public bool LowLatencyEnabled { get; }

    // The stock Microsoft H.264 encoder accepts runtime mean-bitrate changes
    // through ICodecAPI. Keeping the same transform alive avoids the IDR,
    // parameter-set reset and pipeline stall caused by recreating it for every
    // adaptive bitrate step. Returns false when the transform cannot retune
    // dynamically so callers can fall back to recreation.
    public bool TrySetBitrate(int value)
    {
        if (disposed || value < 1)
        {
            return false;
        }
        if (value == bitrate)
        {
            return true;
        }
        if (codecApi is null ||
            !MfCodecApi.TrySetUInt32(codecApi, MfGuids.CodecApiAvEncCommonMeanBitRate, (uint)value))
        {
            return false;
        }

        bitrate = value;
        return true;
    }

    public bool TryRequestKeyFrame()
    {
        if (disposed || codecApi is null)
        {
            return false;
        }

        return MfCodecApi.TrySetUInt32(codecApi, MfGuids.CodecApiAvEncVideoForceKeyFrame, 1);
    }

    private static ICodecApi? TryQueryCodecApi(IMFTransform transform)
    {
        var unknown = Marshal.GetIUnknownForObject(transform);
        try
        {
            var iid = typeof(ICodecApi).GUID;
            var hr = Marshal.QueryInterface(unknown, in iid, out var apiPointer);
            if (hr < 0 || apiPointer == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                return Marshal.GetObjectForIUnknown(apiPointer) as ICodecApi;
            }
            finally
            {
                Marshal.Release(apiPointer);
            }
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    public IReadOnlyList<byte[]> Encode(byte[] nv12, long sampleTime, long duration)
    {
        MfUtil.ThrowIfFailed(MfNative.MFCreateSample(out var sample), "Create video sample");
        try
        {
            MfUtil.ThrowIfFailed(MfNative.MFCreateMemoryBuffer(nv12.Length, out var buffer), "Create video buffer");
            try
            {
                MfUtil.ThrowIfFailed(buffer.Lock(out var pointer, out _, out _), "Lock video buffer");
                try
                {
                    Marshal.Copy(nv12, 0, pointer, nv12.Length);
                }
                finally
                {
                    buffer.Unlock();
                }

                MfUtil.ThrowIfFailed(buffer.SetCurrentLength((uint)nv12.Length), "Set video buffer length");
                MfUtil.ThrowIfFailed(sample.AddBuffer(buffer), "Attach video buffer");
                MfUtil.ThrowIfFailed(sample.SetSampleTime(sampleTime), "Set video sample time");
                MfUtil.ThrowIfFailed(sample.SetSampleDuration(duration), "Set video sample duration");
                MfUtil.ThrowIfFailed(transform.ProcessInput(0, sample, 0), "Encode video frame");
            }
            finally
            {
                MfUtil.Release(buffer);
            }
        }
        finally
        {
            MfUtil.Release(sample);
        }

        return Drain();
    }

    public IReadOnlyList<byte[]> Flush()
    {
        if (disposed)
        {
            return Array.Empty<byte[]>();
        }

        transform.ProcessMessage(MfNative.MftMessageNotifyEndOfStream, IntPtr.Zero);
        transform.ProcessMessage(MfNative.MftMessageCommandDrain, IntPtr.Zero);
        return Drain();
    }

    private List<byte[]> Drain()
    {
        var output = new List<byte[]>();
        var outputBufferSize = 0;
        while (true)
        {
            MfUtil.ThrowIfFailed(transform.GetOutputStreamInfo(0, out var info), "Read encoder output info");
            IMFSample? sample = null;
            var samplePointer = IntPtr.Zero;
            if ((info.DwFlags & MfNative.MftOutputStreamProvidesSamples) == 0)
            {
                MfUtil.ThrowIfFailed(MfNative.MFCreateSample(out sample), "Create encoder output sample");
                if (outputBufferSize == 0)
                {
                    outputBufferSize = Math.Max((int)info.CbSize, MinimumOutputBufferSize);
                }
                MfUtil.ThrowIfFailed(MfNative.MFCreateMemoryBuffer(outputBufferSize, out var buffer), "Create encoder output buffer");
                try
                {
                    MfUtil.ThrowIfFailed(sample.AddBuffer(buffer), "Attach encoder output buffer");
                }
                finally
                {
                    MfUtil.Release(buffer);
                }

                samplePointer = Marshal.GetIUnknownForObject(sample);
            }

            var buffers = new[] { new MftOutputDataBuffer { DwStreamId = 0, PSample = samplePointer } };
            var hr = transform.ProcessOutput(0, 1, buffers, out _);
            var returnedPointer = buffers[0].PSample;
            var needMoreInput = hr == MfNative.MfETransformNeedMoreInput;
            var streamChange = hr == MfNative.MfETransformStreamChange;
            var bufferTooSmall = hr == MfNative.MfEBufferTooSmall;

            try
            {
                if (needMoreInput)
                {
                    break;
                }
                if (streamChange)
                {
                    ResetOutputType();
                    continue;
                }
                if (bufferTooSmall)
                {
                    outputBufferSize = Math.Max(outputBufferSize, MinimumOutputBufferSize) * 2;
                    continue;
                }

                MfUtil.ThrowIfFailed(hr, "Read encoded frame");
                if (returnedPointer == IntPtr.Zero)
                {
                    continue;
                }

                var returnedSample = (IMFSample)Marshal.GetObjectForIUnknown(returnedPointer);
                try
                {
                    MfUtil.ThrowIfFailed(returnedSample.ConvertToContiguousBuffer(out var buffer), "Read encoded buffer");
                    try
                    {
                        MfUtil.ThrowIfFailed(buffer.Lock(out var pointer, out _, out var length), "Lock encoded buffer");
                        try
                        {
                            if (length > 0)
                            {
                                var data = new byte[length];
                                Marshal.Copy(pointer, data, 0, (int)length);
                                output.Add(data);
                            }
                        }
                        finally
                        {
                            buffer.Unlock();
                        }
                    }
                    finally
                    {
                        MfUtil.Release(buffer);
                    }
                }
                finally
                {
                    MfUtil.Release(returnedSample);
                }
            }
            finally
            {
                if (returnedPointer != IntPtr.Zero && returnedPointer != samplePointer)
                {
                    Marshal.Release(returnedPointer);
                }
                if (samplePointer != IntPtr.Zero)
                {
                    Marshal.Release(samplePointer);
                }
                MfUtil.Release(sample);
            }
        }

        return output;
    }

    private void ResetOutputType()
    {
        MfUtil.ThrowIfFailed(transform.GetOutputAvailableType(0, 0, out var type), "Read encoder output type");
        try
        {
            MfUtil.ThrowIfFailed(transform.SetOutputType(0, type, 0), "Reset encoder output type");
        }
        finally
        {
            MfUtil.Release(type);
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        transform.ProcessMessage(MfNative.MftMessageNotifyEndStreaming, IntPtr.Zero);
        if (codecApi is not null)
        {
            try
            {
                Marshal.ReleaseComObject(codecApi);
            }
            catch (InvalidComObjectException)
            {
            }
            codecApi = null;
        }
        MfUtil.Release(transform);
    }
}

internal sealed class H264Decoder : IDisposable
{
    private readonly IMFTransform transform;
    private int width;
    private int height;
    private byte[] frameBuffer = Array.Empty<byte>();
    private bool frameSizeVerified;
    private bool disposed;

    public H264Decoder()
    {
        MediaFoundationRuntime.EnsureStarted();
        var comType = Type.GetTypeFromCLSID(MfGuids.ClsidH264Decoder, throwOnError: true)!;
        transform = (IMFTransform)Activator.CreateInstance(comType)!;
        LowLatencyEnabled = MfLowLatency.TryEnable(transform);

        MfUtil.ThrowIfFailed(MfNative.MFCreateMediaType(out var inputType), "Create H.264 decoder input type");
        try
        {
            inputType.SetGUID(MfGuids.MfMtMajorType, MfGuids.MfMediaTypeVideo);
            inputType.SetGUID(MfGuids.MfMtSubtype, MfGuids.MfVideoFormatH264);
            MfUtil.ThrowIfFailed(transform.SetInputType(0, inputType, 0), "Set H.264 decoder input");
        }
        finally
        {
            MfUtil.Release(inputType);
        }

        var outputType = FindOutputType();
        try
        {
            MfUtil.ThrowIfFailed(transform.SetOutputType(0, outputType, 0), "Set decoder output type");
            ReadFrameSize(outputType);
        }
        finally
        {
            MfUtil.Release(outputType);
        }

        MfUtil.ThrowIfFailed(
            transform.ProcessMessage(MfNative.MftMessageNotifyBeginStreaming, IntPtr.Zero),
            "Start H.264 decoder");
    }

    public int Width => width;

    public int Height => height;

    public bool LowLatencyEnabled { get; }

    public long TotalDecodedFrames { get; private set; }

    // Number of frames drained by the latest Decode/Flush call. More than one
    // frame can surface at once when the transform defers an output until the
    // next input; Decode returns only the newest frame for display.
    public int LastDecodedFrameCount { get; private set; }

    /// <summary>
    /// Decodes one Annex B access unit. The returned frame buffer is reused by
    /// the next call, so the caller must convert or copy it before decoding again.
    /// </summary>
    public DecodedVideoFrame? Decode(byte[] h264, int offset, int count, long sampleTime)
    {
        MfUtil.ThrowIfFailed(MfNative.MFCreateSample(out var sample), "Create decoder sample");
        try
        {
            MfUtil.ThrowIfFailed(MfNative.MFCreateMemoryBuffer(count, out var buffer), "Create decoder buffer");
            try
            {
                MfUtil.ThrowIfFailed(buffer.Lock(out var pointer, out _, out _), "Lock decoder buffer");
                try
                {
                    Marshal.Copy(h264, offset, pointer, count);
                }
                finally
                {
                    buffer.Unlock();
                }

                MfUtil.ThrowIfFailed(buffer.SetCurrentLength((uint)count), "Set decoder buffer length");
                MfUtil.ThrowIfFailed(sample.AddBuffer(buffer), "Attach decoder buffer");
                MfUtil.ThrowIfFailed(sample.SetSampleTime(sampleTime), "Set decoder sample time");
                MfUtil.ThrowIfFailed(transform.ProcessInput(0, sample, 0), "Decode video frame");
            }
            finally
            {
                MfUtil.Release(buffer);
            }
        }
        finally
        {
            MfUtil.Release(sample);
        }

        return Drain();
    }

    public DecodedVideoFrame? Flush()
    {
        if (disposed)
        {
            return null;
        }

        transform.ProcessMessage(MfNative.MftMessageNotifyEndOfStream, IntPtr.Zero);
        transform.ProcessMessage(MfNative.MftMessageCommandDrain, IntPtr.Zero);
        return Drain();
    }

    private DecodedVideoFrame? Drain()
    {
        DecodedVideoFrame? latest = null;
        LastDecodedFrameCount = 0;
        var outputBufferSize = 0;
        while (true)
        {
            MfUtil.ThrowIfFailed(transform.GetOutputStreamInfo(0, out var info), "Read decoder output info");
            IMFSample? sample = null;
            var samplePointer = IntPtr.Zero;
            if ((info.DwFlags & MfNative.MftOutputStreamProvidesSamples) == 0)
            {
                MfUtil.ThrowIfFailed(MfNative.MFCreateSample(out sample), "Create decoder output sample");
                if (outputBufferSize == 0)
                {
                    outputBufferSize = Math.Max((int)info.CbSize, width * height * 2);
                }
                MfUtil.ThrowIfFailed(MfNative.MFCreateMemoryBuffer(outputBufferSize, out var buffer), "Create decoder output buffer");
                try
                {
                    MfUtil.ThrowIfFailed(sample.AddBuffer(buffer), "Attach decoder output buffer");
                }
                finally
                {
                    MfUtil.Release(buffer);
                }

                samplePointer = Marshal.GetIUnknownForObject(sample);
            }

            var buffers = new[] { new MftOutputDataBuffer { DwStreamId = 0, PSample = samplePointer } };
            var hr = transform.ProcessOutput(0, 1, buffers, out _);
            var returnedPointer = buffers[0].PSample;
            var needMoreInput = hr == MfNative.MfETransformNeedMoreInput;
            var streamChange = hr == MfNative.MfETransformStreamChange;
            var bufferTooSmall = hr == MfNative.MfEBufferTooSmall;

            try
            {
                if (needMoreInput)
                {
                    break;
                }
                if (streamChange)
                {
                    ResetOutputType();
                    continue;
                }
                if (bufferTooSmall)
                {
                    outputBufferSize = Math.Max(outputBufferSize, width * height * 2) * 2;
                    continue;
                }

                MfUtil.ThrowIfFailed(hr, "Read decoded frame");
                if (returnedPointer == IntPtr.Zero)
                {
                    continue;
                }

                if (!frameSizeVerified)
                {
                    UpdateFrameSize();
                    frameSizeVerified = true;
                }
                var returnedSample = (IMFSample)Marshal.GetObjectForIUnknown(returnedPointer);
                try
                {
                    MfUtil.ThrowIfFailed(returnedSample.ConvertToContiguousBuffer(out var buffer), "Read decoded buffer");
                    try
                    {
                        MfUtil.ThrowIfFailed(buffer.Lock(out var pointer, out _, out var length), "Lock decoded buffer");
                        try
                        {
                            var required = width * height * 3 / 2;
                            if (length < required)
                            {
                                throw new InvalidOperationException(
                                    $"Decoded frame is smaller than expected ({length} < {required}).");
                            }
                            if (frameBuffer.Length < required)
                            {
                                frameBuffer = new byte[required];
                            }

                            Marshal.Copy(pointer, frameBuffer, 0, required);
                            latest = new DecodedVideoFrame(width, height, frameBuffer);
                            TotalDecodedFrames++;
                            LastDecodedFrameCount++;
                        }
                        finally
                        {
                            buffer.Unlock();
                        }
                    }
                    finally
                    {
                        MfUtil.Release(buffer);
                    }
                }
                finally
                {
                    MfUtil.Release(returnedSample);
                }
            }
            finally
            {
                if (returnedPointer != IntPtr.Zero && returnedPointer != samplePointer)
                {
                    Marshal.Release(returnedPointer);
                }
                if (samplePointer != IntPtr.Zero)
                {
                    Marshal.Release(samplePointer);
                }
                MfUtil.Release(sample);
            }
        }

        return latest;
    }

    private IMFMediaType FindOutputType()
    {
        for (uint index = 0; ; index++)
        {
            if (transform.GetOutputAvailableType(0, index, out var type) < 0)
            {
                break;
            }

            if (type.GetGUID(MfGuids.MfMtSubtype, out var subtype) >= 0 &&
                subtype == MfGuids.MfVideoFormatNv12)
            {
                return type;
            }

            MfUtil.Release(type);
        }

        throw new InvalidOperationException("The H.264 decoder does not provide an NV12 output type.");
    }

    private void ResetOutputType()
    {
        var type = FindOutputType();
        try
        {
            MfUtil.ThrowIfFailed(transform.SetOutputType(0, type, 0), "Reset decoder output type");
            ReadFrameSize(type);
            frameSizeVerified = true;
        }
        finally
        {
            MfUtil.Release(type);
        }
    }

    private void UpdateFrameSize()
    {
        if (transform.GetOutputCurrentType(0, out var type) < 0)
        {
            return;
        }

        try
        {
            ReadFrameSize(type);
        }
        finally
        {
            MfUtil.Release(type);
        }
    }

    private void ReadFrameSize(IMFMediaType type)
    {
        if (type.GetUINT64(MfGuids.MfMtFrameSize, out var frameSize) >= 0)
        {
            MfUtil.Unpack(frameSize, out width, out height);
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        transform.ProcessMessage(MfNative.MftMessageNotifyEndStreaming, IntPtr.Zero);
        MfUtil.Release(transform);
    }
}

internal static class Nv12Converter
{
    public static unsafe void BgraToNv12(IntPtr source, int stride, int width, int height, IntPtr destination)
    {
        var bgra = (byte*)source;
        var nv12 = (byte*)destination;
        var uvPlane = nv12 + width * height;
        for (var y = 0; y < height; y++)
        {
            var row = bgra + (long)y * stride;
            var yRow = nv12 + (long)y * width;
            for (var x = 0; x < width; x++)
            {
                var offset = x * 4;
                int b = row[offset];
                int g = row[offset + 1];
                int r = row[offset + 2];
                yRow[x] = (byte)(((66 * r + 129 * g + 25 * b + 128) >> 8) + 16);
            }

            if ((y & 1) != 0)
            {
                continue;
            }

            var uvRow = uvPlane + (long)(y / 2) * width;
            for (var x = 0; x < width; x += 2)
            {
                var offset = x * 4;
                int b = (row[offset] + row[offset + 4]) / 2;
                int g = (row[offset + 1] + row[offset + 5]) / 2;
                int r = (row[offset + 2] + row[offset + 6]) / 2;
                uvRow[x] = (byte)(((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128);
                uvRow[x + 1] = (byte)(((112 * r - 94 * g - 18 * b + 128) >> 8) + 128);
            }
        }
    }

    public static unsafe void Nv12ToBgra(ReadOnlySpan<byte> nv12, int width, int height, IntPtr destination, int stride)
    {
        var bgra = (byte*)destination;
        fixed (byte* source = nv12)
        {
            ConvertNv12(source, width, height, bgra, stride);
        }
    }

    private static unsafe void ConvertNv12(byte* source, int width, int height, byte* bgra, int stride)
    {
        var uvPlane = source + width * height;
        for (var y = 0; y < height; y++)
        {
            var yRow = source + (long)y * width;
            var uvRow = uvPlane + (long)(y / 2) * width;
            var row = bgra + (long)y * stride;
            for (var x = 0; x < width; x++)
            {
                var uvIndex = x & ~1;
                int c = Math.Max(0, yRow[x] - 16);
                int d = uvRow[uvIndex] - 128;
                int e = uvRow[uvIndex + 1] - 128;
                var r = (298 * c + 409 * e + 128) >> 8;
                var g = (298 * c - 100 * d - 208 * e + 128) >> 8;
                var b = (298 * c + 516 * d + 128) >> 8;
                var offset = x * 4;
                row[offset] = Clamp(b);
                row[offset + 1] = Clamp(g);
                row[offset + 2] = Clamp(r);
                row[offset + 3] = 255;
            }
        }
    }

    private static byte Clamp(int value) => value < 0 ? (byte)0 : value > 255 ? (byte)255 : (byte)value;
}
