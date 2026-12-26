using System.Buffers.Binary;

namespace NexaRemote.App;

internal readonly struct ScreenVideoFrameHeader
{
    public ScreenVideoFrameHeader(
        int codec,
        bool keyFrame,
        int width,
        int height,
        int sequence,
        int captureTimeMs16)
    {
        Codec = codec;
        KeyFrame = keyFrame;
        Width = width;
        Height = height;
        Sequence = sequence;
        CaptureTimeMs16 = captureTimeMs16;
    }

    public int Codec { get; }

    public bool KeyFrame { get; }

    public int Width { get; }

    public int Height { get; }

    public int Sequence { get; }

    // Low 16 bits of the Host's Environment.TickCount64 at capture time.
    // The Host compares this timestamp echoed in stream-feedback with its own
    // clock to measure true delivery lag without clock synchronisation.
    // Zero means the sender did not stamp the frame; senders that do stamp
    // map a timestamp whose low bits are zero to 65535 so zero stays reserved.
    public int CaptureTimeMs16 { get; }
}

internal static class ScreenFrameProtocol
{
    public const int HeaderSize = 16;
    public const byte CodecH264 = 1;
    private static ReadOnlySpan<byte> Magic => "NXV2"u8;

    public static bool IsVideoFrame(ReadOnlySpan<byte> payload) =>
        payload.Length >= HeaderSize && payload[..Magic.Length].SequenceEqual(Magic);

    public static bool TryReadHeader(ReadOnlySpan<byte> payload, out ScreenVideoFrameHeader header)
    {
        header = default;
        if (!IsVideoFrame(payload))
        {
            return false;
        }

        var flags = payload[4];
        var codec = payload[5];
        var width = BinaryPrimitives.ReadUInt16LittleEndian(payload[8..]);
        var height = BinaryPrimitives.ReadUInt16LittleEndian(payload[10..]);
        var sequence = BinaryPrimitives.ReadInt32LittleEndian(payload[12..]);
        var captureTimeMs16 = BinaryPrimitives.ReadUInt16LittleEndian(payload[6..]);
        if (width == 0 || height == 0)
        {
            return false;
        }

        header = new ScreenVideoFrameHeader(
            codec,
            (flags & 0x01) != 0,
            width,
            height,
            sequence,
            captureTimeMs16);
        return true;
    }

    public static byte[] CreateFrame(
        byte codec,
        bool keyFrame,
        int width,
        int height,
        int sequence,
        ReadOnlySpan<byte> payload,
        ushort captureTimeMs16 = 0)
    {
        var packet = new byte[HeaderSize + payload.Length];
        Magic.CopyTo(packet);
        packet[4] = keyFrame ? (byte)0x01 : (byte)0x00;
        packet[5] = codec;
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(6), captureTimeMs16);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(8), checked((ushort)width));
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(10), checked((ushort)height));
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(12), sequence);
        payload.CopyTo(packet.AsSpan(HeaderSize));
        return packet;
    }
}

internal static class H264NalUtil
{
    public static bool ContainsIdr(ReadOnlySpan<byte> accessUnit)
    {
        foreach (var (offset, length) in ParseNalUnits(accessUnit))
        {
            if (length > 0 && (accessUnit[offset] & 0x1F) == 5)
            {
                return true;
            }
        }

        return false;
    }

    public static byte[] ExtractParameterSets(ReadOnlySpan<byte> accessUnit)
    {
        using var stream = new MemoryStream();
        foreach (var (offset, length) in ParseNalUnits(accessUnit))
        {
            if (length == 0)
            {
                continue;
            }

            var nalType = accessUnit[offset] & 0x1F;
            if (nalType is not (7 or 8))
            {
                continue;
            }

            var start = offset - StartCodeLength(accessUnit, offset);
            stream.Write(accessUnit[start..(offset + length)]);
        }

        return stream.ToArray();
    }

    public static byte[] Combine(ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> accessUnit)
    {
        var result = new byte[prefix.Length + accessUnit.Length];
        prefix.CopyTo(result);
        accessUnit.CopyTo(result.AsSpan(prefix.Length));
        return result;
    }

    private static int StartCodeLength(ReadOnlySpan<byte> data, int nalOffset)
    {
        if (nalOffset >= 4 && data[nalOffset - 4] == 0 && data[nalOffset - 3] == 0 &&
            data[nalOffset - 2] == 0 && data[nalOffset - 1] == 1)
        {
            return 4;
        }

        return 3;
    }

    private static List<(int Offset, int Length)> ParseNalUnits(ReadOnlySpan<byte> data)
    {
        var units = new List<(int Offset, int Length)>();
        var index = 0;
        var nalStart = -1;
        while (index + 3 <= data.Length)
        {
            var isStartCode =
                data[index] == 0 && data[index + 1] == 0 && data[index + 2] == 1;
            var isLongStartCode =
                index + 4 <= data.Length &&
                data[index] == 0 && data[index + 1] == 0 && data[index + 2] == 0 &&
                data[index + 3] == 1;
            if (isStartCode || isLongStartCode)
            {
                if (nalStart >= 0)
                {
                    units.Add((nalStart, index - nalStart));
                }

                index += isLongStartCode ? 4 : 3;
                nalStart = index;
                continue;
            }

            index++;
        }

        if (nalStart >= 0 && nalStart < data.Length)
        {
            units.Add((nalStart, data.Length - nalStart));
        }

        return units;
    }
}
