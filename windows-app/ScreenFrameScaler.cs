namespace NexaRemote.App;

// Scales captured top-down BGRA desktop frames to the streamed size with a
// precomputed bilinear kernel. The NV12 path writes Y and interleaved UV
// directly using the same BT.601 limited-range coefficients as
// Nv12Converter.BgraToNv12, so capturing and encoding no longer go through
// GDI+/Bitmap allocations or a separate colour-conversion pass for each frame.
internal sealed unsafe class ScreenFrameScaler
{
    private const int WeightBits = 12;
    private const int WeightScale = 1 << WeightBits;
    private const int WeightHalf = WeightScale >> 1;

    private readonly int sourceWidth;
    private readonly int sourceHeight;
    private readonly int[] column0;
    private readonly int[] column1;
    private readonly int[] columnWeight;
    private readonly int[] row0;
    private readonly int[] row1;
    private readonly int[] rowWeight;
    private readonly int partitionLimit;

    public ScreenFrameScaler(
        int sourceWidth,
        int sourceHeight,
        int destinationWidth,
        int destinationHeight,
        int? partitionCount = null)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sourceWidth),
                "Source dimensions must be positive.");
        }

        if (destinationWidth < 2 ||
            destinationHeight < 2 ||
            (destinationWidth & 1) != 0 ||
            (destinationHeight & 1) != 0)
        {
            throw new ArgumentException("Destination dimensions must be positive and even.");
        }

        this.sourceWidth = sourceWidth;
        this.sourceHeight = sourceHeight;
        DestinationWidth = destinationWidth;
        DestinationHeight = destinationHeight;

        column0 = new int[destinationWidth];
        column1 = new int[destinationWidth];
        columnWeight = new int[destinationWidth];
        BuildTable(sourceWidth, destinationWidth, column0, column1, columnWeight, byteOffset: true);

        row0 = new int[destinationHeight];
        row1 = new int[destinationHeight];
        rowWeight = new int[destinationHeight];
        BuildTable(sourceHeight, destinationHeight, row0, row1, rowWeight, byteOffset: false);

        // Scaling dominates the per-frame capture cost and runs on the same
        // cores as encode and send; leaving one logical core free measured
        // fastest on the 4-thread hosts, with more partitions capped at 4.
        var defaultPartitions = Math.Clamp(Environment.ProcessorCount - 1, 1, 4);
        var requested = partitionCount ?? defaultPartitions;
        partitionLimit = Math.Clamp(requested, 1, Math.Max(1, destinationHeight / 2));
    }

    public int DestinationWidth { get; }

    public int DestinationHeight { get; }

    public void ScaleToNv12(IntPtr source, int sourceStride, IntPtr destination)
    {
        if (sourceWidth == DestinationWidth && sourceHeight == DestinationHeight)
        {
            Nv12Converter.BgraToNv12(source, sourceStride, DestinationWidth, DestinationHeight, destination);
            return;
        }

        var partitions = EffectivePartitions();
        if (partitions <= 1)
        {
            ScaleToNv12Rows((byte*)source, sourceStride, (byte*)destination, 0, DestinationHeight);
            return;
        }

        var options = new ParallelOptions { MaxDegreeOfParallelism = partitions };
        Parallel.For(
            0,
            partitions,
            options,
            partition =>
            {
                // Each partition owns whole destination rows. Boundaries stay
                // even so a chroma row is never split between two threads.
                var start = (int)((long)DestinationHeight * partition / partitions) & ~1;
                var end = (int)((long)DestinationHeight * (partition + 1) / partitions) & ~1;
                ScaleToNv12Rows((byte*)source, sourceStride, (byte*)destination, start, end);
            });
    }

    public void ScaleBgra(IntPtr source, int sourceStride, IntPtr destination, int destinationStride)
    {
        ScaleBgraRows(
            (byte*)source,
            sourceStride,
            (byte*)destination,
            destinationStride,
            0,
            0,
            DestinationWidth,
            DestinationHeight);
    }

    // Scales only the requested destination rectangle into a tightly packed
    // BGRA buffer (stride = region width * 4). The result is pixel-identical to
    // the same rectangle cut out of ScaleBgra.
    public void ScaleBgraRegion(
        IntPtr source,
        int sourceStride,
        IntPtr destination,
        int destinationStride,
        int x0,
        int y0,
        int x1,
        int y1)
    {
        if (x0 < 0 ||
            y0 < 0 ||
            x1 > DestinationWidth ||
            y1 > DestinationHeight ||
            x0 >= x1 ||
            y0 >= y1)
        {
            throw new ArgumentOutOfRangeException(nameof(x0), "Region is outside the destination frame.");
        }

        ScaleBgraRows(
            (byte*)source,
            sourceStride,
            (byte*)destination,
            destinationStride,
            x0,
            y0,
            x1,
            y1);
    }

    private int EffectivePartitions() => DestinationHeight >= 32 ? partitionLimit : 1;

    private static void BuildTable(
        int sourceLength,
        int destinationLength,
        int[] index0,
        int[] index1,
        int[] weight,
        bool byteOffset)
    {
        for (var i = 0; i < destinationLength; i++)
        {
            var position = ((i + 0.5) * sourceLength / destinationLength) - 0.5;
            if (position <= 0)
            {
                index0[i] = 0;
                index1[i] = 0;
                weight[i] = 0;
                continue;
            }

            if (position >= sourceLength - 1)
            {
                var last = byteOffset ? (sourceLength - 1) * 4 : sourceLength - 1;
                index0[i] = last;
                index1[i] = last;
                weight[i] = 0;
                continue;
            }

            var lower = (int)position;
            var w = (int)Math.Round((position - lower) * WeightScale, MidpointRounding.AwayFromZero);
            if (w >= WeightScale)
            {
                lower++;
                w = 0;
            }

            var upper = Math.Min(lower + 1, sourceLength - 1);
            index0[i] = byteOffset ? lower * 4 : lower;
            index1[i] = byteOffset ? upper * 4 : upper;
            weight[i] = w;
        }
    }

    private void ScaleToNv12Rows(byte* source, int sourceStride, byte* destination, int startRow, int endRow)
    {
        var width = DestinationWidth;
        var uvPlane = destination + (long)width * DestinationHeight;
        var cols0 = column0;
        var cols1 = column1;
        var colWeights = columnWeight;
        var rows0 = row0;
        var rows1 = row1;
        var rowWeights = rowWeight;

        for (var y = startRow; y < endRow; y++)
        {
            var y0 = rows0[y];
            var y1 = rows1[y];
            var wy = rowWeights[y];
            var iwy = WeightScale - wy;
            var top = source + (long)y0 * sourceStride;
            var bottom = source + (long)y1 * sourceStride;
            var yRow = destination + (long)y * width;

            if ((y & 1) == 0)
            {
                var uvRow = uvPlane + (long)(y >> 1) * width;
                for (var x = 0; x < width; x += 2)
                {
                    Bilinear(top, bottom, cols0[x], cols1[x], colWeights[x], iwy, wy, out var b0, out var g0, out var r0);
                    Bilinear(top, bottom, cols0[x + 1], cols1[x + 1], colWeights[x + 1], iwy, wy, out var b1, out var g1, out var r1);
                    yRow[x] = (byte)(((66 * r0 + 129 * g0 + 25 * b0 + 128) >> 8) + 16);
                    yRow[x + 1] = (byte)(((66 * r1 + 129 * g1 + 25 * b1 + 128) >> 8) + 16);
                    var b = (b0 + b1) >> 1;
                    var g = (g0 + g1) >> 1;
                    var r = (r0 + r1) >> 1;
                    uvRow[x] = (byte)(((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128);
                    uvRow[x + 1] = (byte)(((112 * r - 94 * g - 18 * b + 128) >> 8) + 128);
                }
            }
            else
            {
                for (var x = 0; x < width; x++)
                {
                    Bilinear(top, bottom, cols0[x], cols1[x], colWeights[x], iwy, wy, out var b, out var g, out var r);
                    yRow[x] = (byte)(((66 * r + 129 * g + 25 * b + 128) >> 8) + 16);
                }
            }
        }
    }

    private void ScaleBgraRows(
        byte* source,
        int sourceStride,
        byte* destination,
        int destinationStride,
        int x0,
        int y0,
        int x1,
        int y1)
    {
        var cols0 = column0;
        var cols1 = column1;
        var colWeights = columnWeight;
        var rows0 = row0;
        var rows1 = row1;
        var rowWeights = rowWeight;

        for (var y = y0; y < y1; y++)
        {
            var sy0 = rows0[y];
            var sy1 = rows1[y];
            var wy = rowWeights[y];
            var iwy = WeightScale - wy;
            var top = source + (long)sy0 * sourceStride;
            var bottom = source + (long)sy1 * sourceStride;
            var outRow = destination + (long)(y - y0) * destinationStride;

            for (var x = x0; x < x1; x++)
            {
                var c0 = cols0[x];
                var c1 = cols1[x];
                var wx = colWeights[x];
                var iwx = WeightScale - wx;
                var outPixel = outRow + (long)(x - x0) * 4;

                var tb = (top[c0] * iwx + top[c1] * wx + WeightHalf) >> WeightBits;
                var bb = (bottom[c0] * iwx + bottom[c1] * wx + WeightHalf) >> WeightBits;
                outPixel[0] = (byte)((tb * iwy + bb * wy + WeightHalf) >> WeightBits);

                var tg = (top[c0 + 1] * iwx + top[c1 + 1] * wx + WeightHalf) >> WeightBits;
                var bg = (bottom[c0 + 1] * iwx + bottom[c1 + 1] * wx + WeightHalf) >> WeightBits;
                outPixel[1] = (byte)((tg * iwy + bg * wy + WeightHalf) >> WeightBits);

                var tr = (top[c0 + 2] * iwx + top[c1 + 2] * wx + WeightHalf) >> WeightBits;
                var br = (bottom[c0 + 2] * iwx + bottom[c1 + 2] * wx + WeightHalf) >> WeightBits;
                outPixel[2] = (byte)((tr * iwy + br * wy + WeightHalf) >> WeightBits);

                outPixel[3] = 255;
            }
        }
    }

    private static void Bilinear(
        byte* top,
        byte* bottom,
        int c0,
        int c1,
        int wx,
        int iwy,
        int wy,
        out int b,
        out int g,
        out int r)
    {
        var iwx = WeightScale - wx;

        var tb = (top[c0] * iwx + top[c1] * wx + WeightHalf) >> WeightBits;
        var bb = (bottom[c0] * iwx + bottom[c1] * wx + WeightHalf) >> WeightBits;
        b = (tb * iwy + bb * wy + WeightHalf) >> WeightBits;

        var tg = (top[c0 + 1] * iwx + top[c1 + 1] * wx + WeightHalf) >> WeightBits;
        var bg = (bottom[c0 + 1] * iwx + bottom[c1 + 1] * wx + WeightHalf) >> WeightBits;
        g = (tg * iwy + bg * wy + WeightHalf) >> WeightBits;

        var tr = (top[c0 + 2] * iwx + top[c1 + 2] * wx + WeightHalf) >> WeightBits;
        var br = (bottom[c0 + 2] * iwx + bottom[c1 + 2] * wx + WeightHalf) >> WeightBits;
        r = (tr * iwy + br * wy + WeightHalf) >> WeightBits;
    }
}
