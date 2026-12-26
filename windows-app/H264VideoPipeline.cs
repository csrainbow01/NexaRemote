using System.Drawing.Imaging;

namespace NexaRemote.App;

internal sealed class H264VideoPipeline : IDisposable
{
    private const int QueueCapacity = 60;
    private const int MaximumQueueBytes = 16 * 1024 * 1024;
    private const int MaximumQueueAgeMs = 350;
    private readonly object sync = new();
    private readonly Queue<QueuedFrame> queue = new();
    private readonly SemaphoreSlim available = new(0);
    private readonly CancellationTokenSource stop = new();
    private readonly Task worker;
    private int disposed;
    private int queueDepth;
    private int queuedBytes;
    private int droppedFrames;
    private int lastFrameAgeMs;
    private long decodedFrames;
    private bool waitingForKeyFrame;
    private bool resetDecoderOnKeyFrame;

    public H264VideoPipeline()
    {
        worker = Task.Factory.StartNew(
            Run,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    public event Action<Bitmap>? FrameReady;

    public event Action<string>? Failed;

    public event Action? KeyFrameNeeded;

    public int QueueDepth => Volatile.Read(ref queueDepth);

    public int DroppedFrames => Volatile.Read(ref droppedFrames);

    public int LastFrameAgeMs => Volatile.Read(ref lastFrameAgeMs);

    public int QueueAgeMs
    {
        get
        {
            lock (sync)
            {
                if (queue.Count == 0)
                {
                    return 0;
                }

                return (int)Math.Clamp(
                    Environment.TickCount64 - queue.Peek().EnqueuedAt,
                    0,
                    int.MaxValue);
            }
        }
    }

    public long DecodedFrames => Interlocked.Read(ref decodedFrames);

    public void Enqueue(byte[] data, int offset, int count, bool keyFrame)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        var requestKeyFrame = false;
        var acceptFrame = true;
        var now = Environment.TickCount64;
        lock (sync)
        {
            if (Volatile.Read(ref disposed) != 0)
            {
                return;
            }

            var resetDecoder = false;
            if (waitingForKeyFrame)
            {
                if (!keyFrame)
                {
                    droppedFrames++;
                    return;
                }

                waitingForKeyFrame = false;
                resetDecoder = resetDecoderOnKeyFrame;
                resetDecoderOnKeyFrame = false;
            }

            // A burst of frames is normal on a relay connection; the decoder
            // thread drains far faster than real time, so only treat the queue
            // as overloaded when it is genuinely full, too large, or an old
            // frame would otherwise wait too long to be shown. Clearing a
            // nearly empty queue on every small burst forced a keyframe wait
            // and turned a momentary network burst into seconds of stutter.
            var oldestAgeMs = queue.Count == 0
                ? 0
                : now - queue.Peek().EnqueuedAt;
            var overloaded = queue.Count >= QueueCapacity ||
                queuedBytes + count > MaximumQueueBytes ||
                oldestAgeMs > MaximumQueueAgeMs;
            if (overloaded)
            {
                droppedFrames += queue.Count;
                queuedBytes = 0;
                queue.Clear();
                queueDepth = 0;
                if (keyFrame && count <= MaximumQueueBytes)
                {
                    // The incoming frame is already a fresh IDR; let it reset
                    // the decoder instead of dropping it too and waiting for
                    // yet another keyframe round trip.
                    resetDecoder = true;
                }
                else
                {
                    droppedFrames++;
                    waitingForKeyFrame = true;
                    resetDecoderOnKeyFrame = true;
                    requestKeyFrame = true;
                    acceptFrame = false;
                }
            }

            if (acceptFrame)
            {
                queue.Enqueue(new QueuedFrame(
                    data,
                    offset,
                    count,
                    keyFrame,
                    resetDecoder,
                    now));
                queuedBytes += count;
                queueDepth = queue.Count;
                available.Release();
            }
        }

        if (requestKeyFrame)
        {
            KeyFrameNeeded?.Invoke();
        }
    }

    private void Run()
    {
        H264Decoder? decoder = null;
        var sampleTime = 0L;
        var lastSampleAtMs = 0L;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                available.Wait(stop.Token);
                QueuedFrame frame;
                lock (sync)
                {
                    if (queue.Count == 0)
                    {
                        queueDepth = 0;
                        queuedBytes = 0;
                        continue;
                    }

                    frame = queue.Dequeue();
                    queuedBytes = Math.Max(0, queuedBytes - frame.Count);
                    queueDepth = queue.Count;
                }

                if (Environment.TickCount64 - frame.EnqueuedAt > MaximumQueueAgeMs)
                {
                    // The decoder fell behind by more than the latency budget.
                    // Drop the stale queue and ask for a fresh keyframe instead
                    // of continuing to display old frames.
                    lock (sync)
                    {
                        droppedFrames += queue.Count + 1;
                        queuedBytes = 0;
                        queue.Clear();
                        queueDepth = 0;
                        waitingForKeyFrame = true;
                        resetDecoderOnKeyFrame = true;
                    }

                    decoder?.Dispose();
                    decoder = null;
                    sampleTime = 0;
                    lastSampleAtMs = 0;
                    KeyFrameNeeded?.Invoke();
                    continue;
                }

                try
                {
                    if (frame.ResetDecoder)
                    {
                        decoder?.Dispose();
                        decoder = null;
                    }

                    if (decoder is null)
                    {
                        if (!frame.KeyFrame)
                        {
                            continue;
                        }

                        decoder = new H264Decoder();
                        sampleTime = 0;
                        lastSampleAtMs = 0;
                    }

                    var frameSampleTime = 0L;
                    if (lastSampleAtMs == 0)
                    {
                        frameSampleTime = 0;
                    }
                    else
                    {
                        var elapsedMs = Math.Clamp(
                            frame.EnqueuedAt - lastSampleAtMs,
                            1,
                            1000);
                        sampleTime += elapsedMs * 10_000L;
                        frameSampleTime = sampleTime;
                    }
                    lastSampleAtMs = frame.EnqueuedAt;

                    var decoded = decoder.Decode(
                        frame.Data,
                        frame.Offset,
                        frame.Count,
                        frameSampleTime);
                    if (decoder.LastDecodedFrameCount > 0)
                    {
                        Interlocked.Add(ref decodedFrames, decoder.LastDecodedFrameCount);
                    }
                    if (decoded is null)
                    {
                        continue;
                    }

                    // A relay burst can deliver several access units at once.
                    // Decode all of them so the reference chain stays intact,
                    // but only convert/present the newest one; converting an
                    // already-superseded frame would add latency and GDI+
                    // allocations without changing what the user sees.
                    if (HasQueuedFrame())
                    {
                        continue;
                    }

                    var bitmap = new Bitmap(decoded.Width, decoded.Height, PixelFormat.Format32bppRgb);
                    try
                    {
                        var bits = bitmap.LockBits(
                            new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                            ImageLockMode.WriteOnly,
                            PixelFormat.Format32bppRgb);
                        try
                        {
                            Nv12Converter.Nv12ToBgra(
                                decoded.Nv12,
                                decoded.Width,
                                decoded.Height,
                                bits.Scan0,
                                bits.Stride);
                        }
                        finally
                        {
                            bitmap.UnlockBits(bits);
                        }
                    }
                    catch
                    {
                        bitmap.Dispose();
                        throw;
                    }

                    var age = Environment.TickCount64 - frame.EnqueuedAt;
                    Volatile.Write(
                        ref lastFrameAgeMs,
                        (int)Math.Clamp(age, 0, int.MaxValue));
                    FrameReady?.Invoke(bitmap);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    decoder?.Dispose();
                    decoder = null;
                    sampleTime = 0;
                    lastSampleAtMs = 0;
                    lock (sync)
                    {
                        droppedFrames += queue.Count;
                        queuedBytes = 0;
                        queue.Clear();
                        queueDepth = 0;
                        waitingForKeyFrame = true;
                        resetDecoderOnKeyFrame = true;
                    }

                    Failed?.Invoke(ex.Message);
                    KeyFrameNeeded?.Invoke();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            decoder?.Dispose();
        }
    }

    private bool HasQueuedFrame()
    {
        lock (sync)
        {
            return queue.Count > 0;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        stop.Cancel();
        lock (sync)
        {
            queue.Clear();
            queuedBytes = 0;
            queueDepth = 0;
        }

        try
        {
            available.Release();
        }
        catch (SemaphoreFullException)
        {
        }
    }

    private readonly record struct QueuedFrame(
        byte[] Data,
        int Offset,
        int Count,
        bool KeyFrame,
        bool ResetDecoder,
        long EnqueuedAt);
}
