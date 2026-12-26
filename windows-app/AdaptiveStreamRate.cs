using System.Runtime.InteropServices;

namespace NexaRemote.App;

internal static class DisplayCapability
{
    private const int EnumCurrentSettings = -1;

    public static int GetPrimaryRefreshRateHz()
    {
        try
        {
            var mode = new DevMode
            {
                DeviceName = string.Empty,
                FormName = string.Empty,
                Size = (short)Marshal.SizeOf<DevMode>(),
            };
            if (EnumDisplaySettings(null, EnumCurrentSettings, ref mode) &&
                mode.DisplayFrequency > 1)
            {
                return mode.DisplayFrequency;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
        }

        return 0;
    }

    public static int GetStreamFpsCeiling() => ComputeStreamFpsCeiling(GetPrimaryRefreshRateHz());

    // The stream targets a stable 30 fps whenever the display supports it.
    // Displays below 30 Hz keep their real refresh rate instead of inventing
    // frames, and faster panels stay at the 30 fps target while only bitrate
    // adapts. 120 fps remains the protocol ceiling for explicit profiles.
    public static int ComputeStreamFpsCeiling(int refreshRate)
    {
        if (refreshRate <= 1)
        {
            return 60;
        }

        return Math.Clamp(
            refreshRate,
            1,
            AdaptiveStreamRateController.MaxFps);
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DevMode devMode);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        public short SpecVersion;
        public short DriverVersion;
        public short Size;
        public short DriverExtra;
        public int Fields;
        public int PositionX;
        public int PositionY;
        public int DisplayOrientation;
        public int DisplayFixedOutput;
        public short Color;
        public short Duplex;
        public short YResolution;
        public short TTOption;
        public short Collate;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string FormName;

        public short LogPixels;
        public int BitsPerPel;
        public int PelsWidth;
        public int PelsHeight;
        public int DisplayFlags;
        public int DisplayFrequency;
        public int IcmMethod;
        public int IcmIntent;
        public int MediaType;
        public int DitherType;
        public int Reserved1;
        public int Reserved2;
        public int PanningWidth;
        public int PanningHeight;
    }
}

internal static class FrameLagClock
{
    // Rebuild the Host-clock capture time from the low 16 bits echoed by the
    // viewer. Negative results are impossible; anything older than 60 s is a
    // bogus/very stale value and is clamped.
    public static int ComputeFrameLagMs(int captureMs16, long nowMs)
    {
        var candidate = (nowMs & ~0xFFFFL) | (uint)(captureMs16 & 0xFFFF);
        if (candidate > nowMs)
        {
            candidate -= 0x10000L;
        }

        return (int)Math.Clamp(nowMs - candidate, 0, 60_000);
    }
}

// Samples the Host connection's cumulative sent-byte counter roughly once
// per controller poll and reports the actual encoded/sent bitrate over the
// last second. The controller uses this to distinguish a screen that needs
// more quality bits from a static/compressible screen that does not.
internal sealed class RollingBitrateMeter
{
    private const long WindowMs = 1000;
    private const long MinimumSpanMs = 100;
    private readonly Queue<(long AtMs, long Bytes)> samples = new();

    public void Reset(long atMs, long totalBytes)
    {
        samples.Clear();
        samples.Enqueue((atMs, totalBytes));
    }

    public double Add(long atMs, long totalBytes)
    {
        samples.Enqueue((atMs, totalBytes));
        var cutoff = atMs - WindowMs;
        (long AtMs, long Bytes)? reference = null;
        while (samples.Count > 1 && samples.Peek().AtMs < cutoff)
        {
            reference = samples.Dequeue();
        }

        var baseline = reference ?? samples.Peek();
        var elapsedMs = atMs - baseline.AtMs;
        if (elapsedMs < MinimumSpanMs)
        {
            return 0d;
        }

        var bytes = Math.Max(0, totalBytes - baseline.Bytes);
        return bytes * 8000d / elapsedMs;
    }
}

internal readonly record struct StreamRateSample(
    long NowMs,
    double LocalWorkMs,
    double ActualFps,
    double ActualBitrate,
    double SendMs,
    bool VideoMode,
    bool FeedbackFresh,
    int RttMs,
    double RecvFps,
    int QueueDepth,
    int DroppedFrames,
    int FrameAgeMs,
    int FrameLagMs,
    int ReplacedFrames,
    long EncoderStartedAtMs);

internal readonly record struct StreamRateDecision(
    int TargetFps,
    int TargetBitrate,
    bool Pressure,
    bool Severe,
    bool Changed);

internal sealed class AdaptiveStreamRateController
{
    // FPS stays pinned at a stable 30 fps target (or the display refresh when
    // it is below 30 Hz). Bandwidth is deliberately flexible: the bitrate
    // starts at a crisp baseline, ramps up while the encoder actually uses
    // the budget and the link stays healthy, and keeps probing upward after
    // congestion so it follows the maximum the Host PC and network path can
    // sustain. 50 Mbps is the protocol/server ceiling, not a quality cap.
    public const int MinFps = 30;
    public const int MaxFps = 120;
    public const int MinBitrate = 500_000;
    public const int StartBitrate = 4_000_000;
    public const int MaxBitrate = 50_000_000;
    public const int StartFps = 30;

    private const double LocalUtilization = 0.95;
    private const int SettleMs = 550;
    private const int PressureIntervalMs = 250;
    private const int PressureRecoveryHoldMs = 900;
    private const int InitialRaiseIntervalMs = 350;
    private const int CongestedRaiseIntervalMs = 650;
    private const int CongestionMemoryMs = 4000;
    private const double InitialRaiseFactor = 1.5;
    private const double CongestedRaiseFactor = 1.25;
    private const double RaiseUsageThreshold = 0.7;
    private const double NormalCutFactor = 0.85;
    private const double SevereCutFactor = 0.65;
    private const double FpsTolerance = 0.75;
    // A long sliding minimum keeps the baseline at the true uncongested RTT
    // instead of creeping up toward the bufferbloated RTT.
    private const int RttBaselineWindowMs = 20_000;
    private const int ReceiverWarmupGraceMs = 2500;
    private const int ReceiverRateLagMs = 1100;
    private const int ReceiverFpsConfirmMs = 800;

    private readonly int deviceCeilingFps;
    private readonly int targetFps;
    private readonly long receiverWarmupUntilMs;
    private readonly Queue<(long AtMs, int RttMs)> rttSamples = new();
    private int targetBitrate;
    private double baselineRttMs = -1;
    private bool receiverWarm;
    private bool congested;
    private long settleUntilMs;
    private long lastPressureAtMs;
    private long lastCutAtMs;
    private long lastRaiseAtMs;
    private long receiverLowFpsSinceMs = -1;
    private long receiverSevereLowFpsSinceMs = -1;

    public AdaptiveStreamRateController(int deviceCeilingFps, long nowMs)
    {
        this.deviceCeilingFps = Math.Clamp(deviceCeilingFps, 1, MaxFps);
        targetFps = Math.Min(this.deviceCeilingFps, StartFps);
        targetBitrate = StartBitrate;
        settleUntilMs = nowMs + SettleMs;
        receiverWarmupUntilMs = nowMs + ReceiverWarmupGraceMs;
        lastPressureAtMs = nowMs - 1_000_000;
        lastCutAtMs = nowMs - 1_000_000;
        lastRaiseAtMs = nowMs - InitialRaiseIntervalMs;
    }

    public int DeviceCeilingFps => deviceCeilingFps;

    public int TargetFps => targetFps;

    public int TargetBitrate => targetBitrate;

    public double BaselineRttMs => baselineRttMs;

    public static int JpegQualityForBitrate(int bitrate)
    {
        var clamped = Math.Clamp(bitrate, MinBitrate, MaxBitrate);
        var ratio = Math.Log(clamped / (double)MinBitrate) /
            Math.Log(MaxBitrate / (double)MinBitrate);
        return (int)Math.Round(50d + Math.Clamp(ratio, 0d, 1d) * 45d);
    }

    public static int EstimateLocalCapacityFps(double localWorkMs, int deviceCeilingFps)
    {
        var ceiling = Math.Clamp(deviceCeilingFps, 1, MaxFps);
        if (localWorkMs <= 0)
        {
            return ceiling;
        }

        var capacity = (int)Math.Floor(
            1000d * LocalUtilization / Math.Max(0.25, localWorkMs));
        return Math.Clamp(capacity, 1, ceiling);
    }

    public StreamRateDecision Update(in StreamRateSample sample)
    {
        var now = sample.NowMs;
        var previousBitrate = targetBitrate;
        var settling = now < settleUntilMs ||
            (sample.VideoMode &&
             sample.EncoderStartedAtMs > 0 &&
             now - sample.EncoderStartedAtMs < SettleMs);
        var intervalMs = 1000d / Math.Max(1, targetFps);

        if (sample.FeedbackFresh && sample.RttMs >= 0)
        {
            rttSamples.Enqueue((now, sample.RttMs));
            while (rttSamples.Count > 1 &&
                   rttSamples.Peek().AtMs < now - RttBaselineWindowMs)
            {
                rttSamples.Dequeue();
            }

            var minimum = int.MaxValue;
            foreach (var entry in rttSamples)
            {
                if (entry.RttMs < minimum)
                {
                    minimum = entry.RttMs;
                }
            }
            baselineRttMs = minimum;
        }

        var pressure = false;
        var severe = false;

        // A send call that starts blocking means the local socket/relay can no
        // longer absorb the current frame size at 30 fps.
        if (sample.SendMs > intervalMs * 0.85)
        {
            pressure = true;
        }
        if (sample.SendMs > intervalMs * 1.25)
        {
            severe = true;
        }
        if (!sample.VideoMode && sample.ReplacedFrames >= 2)
        {
            pressure = true;
        }
        if (!sample.VideoMode && sample.ReplacedFrames >= 4)
        {
            severe = true;
        }

        if (sample.FeedbackFresh && baselineRttMs >= 0)
        {
            if (sample.RttMs >= 0)
            {
                var rttPressure = baselineRttMs + Math.Max(90d, baselineRttMs * 0.5);
                var rttSevere = baselineRttMs + Math.Max(200d, baselineRttMs);
                if (sample.RttMs > rttPressure)
                {
                    pressure = true;
                }
                if (sample.RttMs > rttSevere)
                {
                    severe = true;
                }
            }

            // Fresh capture timestamps echo through the viewer feedback
            // cadence, so allow a small constant margin on top of the
            // measured uncongested RTT. 250 ms of extra lag already signals a
            // queue forming; 450 ms is severe and must clear quickly.
            if (sample.FrameLagMs >= 0)
            {
                var lagPressure = baselineRttMs + 250d;
                var lagSevere = baselineRttMs + 450d;
                if (sample.FrameLagMs > lagPressure)
                {
                    pressure = true;
                }
                if (sample.FrameLagMs > lagSevere)
                {
                    severe = true;
                }
            }
        }

        // Compare the viewer against what the Host actually encoded, not the
        // configured target. A static screen makes the encoder emit tiny
        // frames; actual FPS then reflects idleness rather than congestion.
        var expectedFps = sample.ActualFps > 0.5
            ? Math.Clamp(Math.Min(targetFps, sample.ActualFps), 0d, targetFps)
            : 0d;
        if (sample.FeedbackFresh &&
            expectedFps > 1d &&
            sample.RecvFps >= expectedFps * 0.5 - FpsTolerance)
        {
            receiverWarm = true;
        }
        var receiverFpsReliable = receiverWarm || now >= receiverWarmupUntilMs;
        var recvFpsSettled = !sample.VideoMode ||
            sample.EncoderStartedAtMs <= 0 ||
            now - sample.EncoderStartedAtMs >= ReceiverRateLagMs;

        if (sample.FeedbackFresh)
        {
            if (sample.DroppedFrames >= 3)
            {
                pressure = true;
            }
            if (sample.DroppedFrames >= 8)
            {
                severe = true;
            }
            if (sample.QueueDepth >= 8)
            {
                pressure = true;
            }
            if (sample.QueueDepth >= 16)
            {
                severe = true;
            }
            if (sample.VideoMode)
            {
                if (sample.FrameAgeMs > 150)
                {
                    pressure = true;
                }
                if (sample.FrameAgeMs > 300)
                {
                    severe = true;
                }
            }

            if (receiverFpsReliable && recvFpsSettled && expectedFps > 1d)
            {
                var lowFps = sample.RecvFps < expectedFps * 0.8 - FpsTolerance;
                var severeLowFps = sample.RecvFps < expectedFps * 0.55 - FpsTolerance;
                if (lowFps)
                {
                    if (receiverLowFpsSinceMs < 0)
                    {
                        receiverLowFpsSinceMs = now;
                    }
                }
                else
                {
                    receiverLowFpsSinceMs = -1;
                }
                if (severeLowFps)
                {
                    if (receiverSevereLowFpsSinceMs < 0)
                    {
                        receiverSevereLowFpsSinceMs = now;
                    }
                }
                else
                {
                    receiverSevereLowFpsSinceMs = -1;
                }
                if (lowFps && now - receiverLowFpsSinceMs >= ReceiverFpsConfirmMs)
                {
                    pressure = true;
                }
                if (severeLowFps &&
                    now - receiverSevereLowFpsSinceMs >= ReceiverFpsConfirmMs)
                {
                    severe = true;
                }
            }
            else
            {
                receiverLowFpsSinceMs = -1;
                receiverSevereLowFpsSinceMs = -1;
            }
        }
        else
        {
            receiverLowFpsSinceMs = -1;
            receiverSevereLowFpsSinceMs = -1;
        }

        if (pressure)
        {
            lastPressureAtMs = now;
            if (!settling && now - lastCutAtMs >= PressureIntervalMs)
            {
                lastCutAtMs = now;
                congested = true;
                if (targetBitrate > MinBitrate)
                {
                    var factor = severe ? SevereCutFactor : NormalCutFactor;
                    var next = Math.Max(MinBitrate, (int)Math.Round(targetBitrate * factor));
                    if (next < targetBitrate)
                    {
                        targetBitrate = next;
                    }
                }
            }
        }
        else
        {
            // Forget the congestion episode after a sustained calm period so
            // a one-off burst does not permanently slow probing back toward
            // the maximum the PC and network can sustain.
            if (now - lastPressureAtMs >= CongestionMemoryMs)
            {
                congested = false;
            }
            var raiseInterval = congested
                ? CongestedRaiseIntervalMs
                : InitialRaiseIntervalMs;
            var usageSaturated =
                sample.ActualBitrate >= targetBitrate * RaiseUsageThreshold;
            if (!settling &&
                sample.FeedbackFresh &&
                usageSaturated &&
                now - lastPressureAtMs >= PressureRecoveryHoldMs &&
                now - lastRaiseAtMs >= raiseInterval &&
                targetBitrate < MaxBitrate &&
                sample.QueueDepth <= 3 &&
                sample.DroppedFrames == 0 &&
                sample.SendMs <= intervalMs * 0.5 &&
                expectedFps > 1d &&
                sample.RecvFps >= expectedFps * 0.85 - FpsTolerance &&
                (!sample.VideoMode || sample.FrameAgeMs <= 100) &&
                (sample.VideoMode || sample.ReplacedFrames == 0) &&
                RttHealthy(sample) &&
                FrameLagHealthy(sample))
            {
                var raiseFactor = congested ? CongestedRaiseFactor : InitialRaiseFactor;
                var next = Math.Min(
                    MaxBitrate,
                    Math.Max(targetBitrate + 1, (int)Math.Round(targetBitrate * raiseFactor)));
                if (next > targetBitrate)
                {
                    targetBitrate = next;
                    lastRaiseAtMs = now;
                }
            }
        }

        var changed = targetBitrate != previousBitrate;
        return new StreamRateDecision(
            targetFps,
            targetBitrate,
            pressure,
            severe,
            changed);
    }

    private bool RttHealthy(in StreamRateSample sample)
    {
        if (sample.RttMs < 0 || baselineRttMs < 0)
        {
            return true;
        }

        var allowance = Math.Max(60d, baselineRttMs * 0.35);
        return sample.RttMs <= baselineRttMs + allowance;
    }

    private bool FrameLagHealthy(in StreamRateSample sample)
    {
        if (sample.FrameLagMs < 0 || baselineRttMs < 0)
        {
            return true;
        }

        var allowance = Math.Max(160d, baselineRttMs * 0.5);
        return sample.FrameLagMs <= baselineRttMs + allowance;
    }
}
