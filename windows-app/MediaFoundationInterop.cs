using System.Runtime.InteropServices;
using System.Text;

namespace NexaRemote.App;

internal static class MfGuids
{
    public static readonly Guid MfMediaTypeVideo = new("73646976-0000-0010-8000-00AA00389B71");
    public static readonly Guid MfVideoFormatH264 = new("34363248-0000-0010-8000-00AA00389B71");
    public static readonly Guid MfVideoFormatNv12 = new("3231564E-0000-0010-8000-00AA00389B71");

    public static readonly Guid MfMtMajorType = new("48EBA18E-F8C9-4687-BF11-0A74C9F96A8F");
    public static readonly Guid MfMtSubtype = new("F7E34C9A-42E8-4714-B74B-CB29D72C35E5");
    public static readonly Guid MfMtAvgBitrate = new("20332624-FB0D-4D9E-BD0D-CBF6786C102E");
    public static readonly Guid MfMtFrameSize = new("1652C33D-D6B2-4012-B834-72030849A37D");
    public static readonly Guid MfMtFrameRate = new("C459A2E8-3D2C-4E44-B132-FEE5156C7BB0");
    public static readonly Guid MfMtPixelAspectRatio = new("C6376A1E-8D0A-4027-BE45-6D9A0AD39BB6");
    public static readonly Guid MfMtInterlaceMode = new("E2724BB8-E676-4806-B4B2-A8D6EFB44CCD");
    public static readonly Guid MfMtMpeg2Profile = new("AD76A80B-2D5C-4E0B-B375-64E520137036");
    public static readonly Guid MfMtAllSamplesIndependent = new("C9173739-5E56-461C-B713-46FB995CB95F");
    public static readonly Guid MfMtMaxKeyframeSpacing = new("C16EB52B-73A1-476F-8D62-839D6A020652");
    public static readonly Guid MfMtDefaultStride = new("644B4E48-1E02-4516-B0EB-C01CA9D49AC6");
    public static readonly Guid MfLowLatency = new("9C27891A-ED7A-40E1-88E8-B22727A024EE");

    public static readonly Guid ClsidH264Encoder = new("6CA50344-051A-4DED-9779-A43305165E35");
    public static readonly Guid ClsidH264Decoder = new("62CE7E72-4C71-4D20-B15D-452831A87D9D");

    public static readonly Guid CodecApiAvEncCommonMeanBitRate = new("F7222374-2144-4815-B550-A37F8E12EE52");
    public static readonly Guid CodecApiAvEncVideoForceKeyFrame = new("398C1B98-8353-475A-9EF2-8F265D260345");
}

internal static class MfNative
{
    public const int MfVersion = 0x00020070;

    public const int MftMessageCommandFlush = 0x00000000;
    public const int MftMessageCommandDrain = 0x00000001;
    public const int MftMessageNotifyBeginStreaming = 0x10000000;
    public const int MftMessageNotifyEndStreaming = 0x10000001;
    public const int MftMessageNotifyEndOfStream = 0x10000002;

    public const int MftOutputStreamProvidesSamples = 0x00000100;

    public const int MfETransformNeedMoreInput = unchecked((int)0xC00D6D72);
    public const int MfETransformStreamChange = unchecked((int)0xC00D6D61);
    public const int MfEBufferTooSmall = unchecked((int)0xC00D36B1);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFStartup(int version, int dwFlags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFShutdown();

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateMediaType(out IMFMediaType ppMFType);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateMemoryBuffer(int cbMaxLength, out IMFMediaBuffer ppBuffer);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateSample(out IMFSample ppIMFSample);
}

[StructLayout(LayoutKind.Sequential)]
internal struct MftInputStreamInfo
{
    public long HnsMaxLatency;
    public uint DwFlags;
    public uint CbSize;
    public uint CbMaxLookahead;
    public uint CbAlignment;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MftOutputStreamInfo
{
    public uint DwFlags;
    public uint CbSize;
    public uint CbAlignment;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MftOutputDataBuffer
{
    public uint DwStreamId;
    public IntPtr PSample;
    public uint DwStatus;
    public IntPtr PEvents;
}

[ComImport]
[Guid("44AE0FA8-EA31-4109-8D2E-4CAE4997C555")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaType
{
    [PreserveSig] int GetItem(in Guid guidKey, IntPtr pValue);
    [PreserveSig] int GetItemType(in Guid guidKey, out int pType);
    [PreserveSig] int CompareItem(in Guid guidKey, IntPtr value, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
    [PreserveSig] int Compare(IntPtr pTheirs, int matchType, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
    [PreserveSig] int GetUINT32(in Guid guidKey, out uint punValue);
    [PreserveSig] int GetUINT64(in Guid guidKey, out ulong punValue);
    [PreserveSig] int GetDouble(in Guid guidKey, out double pfValue);
    [PreserveSig] int GetGUID(in Guid guidKey, out Guid pguidValue);
    [PreserveSig] int GetStringLength(in Guid guidKey, out uint pcchLength);
    [PreserveSig] int GetString(in Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszValue, uint cchBufSize, out uint pcchLength);
    [PreserveSig] int GetAllocatedString(in Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
    [PreserveSig] int GetBlobSize(in Guid guidKey, out uint pcbBlobSize);
    [PreserveSig] int GetBlob(in Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
    [PreserveSig] int GetAllocatedBlob(in Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
    [PreserveSig] int GetUnknown(in Guid guidKey, in Guid riid, out IntPtr ppv);
    [PreserveSig] int SetItem(in Guid guidKey, IntPtr value);
    [PreserveSig] int DeleteItem(in Guid guidKey);
    [PreserveSig] int DeleteAllItems();
    [PreserveSig] int SetUINT32(in Guid guidKey, uint unValue);
    [PreserveSig] int SetUINT64(in Guid guidKey, ulong unValue);
    [PreserveSig] int SetDouble(in Guid guidKey, double fValue);
    [PreserveSig] int SetGUID(in Guid guidKey, in Guid guidValue);
    [PreserveSig] int SetString(in Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
    [PreserveSig] int SetBlob(in Guid guidKey, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] pBuf, uint cbBufSize);
    [PreserveSig] int SetUnknown(in Guid guidKey, IntPtr pUnknown);
    [PreserveSig] int LockStore();
    [PreserveSig] int UnlockStore();
    [PreserveSig] int GetCount(out uint pcItems);
    [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
    [PreserveSig] int CopyAllItems(IntPtr pDest);
}

[ComImport]
[Guid("045FA593-8799-42B8-BC8D-8968C6453507")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaBuffer
{
    [PreserveSig] int Lock(out IntPtr ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
    [PreserveSig] int Unlock();
    [PreserveSig] int GetCurrentLength(out uint pcbCurrentLength);
    [PreserveSig] int SetCurrentLength(uint cbCurrentLength);
    [PreserveSig] int GetMaxLength(out uint pcbMaxLength);
}

[ComImport]
[Guid("C40A00F2-B93A-4D80-AE8C-5A1C634F58E4")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSample
{
    [PreserveSig] int GetItem(in Guid guidKey, IntPtr pValue);
    [PreserveSig] int GetItemType(in Guid guidKey, out int pType);
    [PreserveSig] int CompareItem(in Guid guidKey, IntPtr value, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
    [PreserveSig] int Compare(IntPtr pTheirs, int matchType, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
    [PreserveSig] int GetUINT32(in Guid guidKey, out uint punValue);
    [PreserveSig] int GetUINT64(in Guid guidKey, out ulong punValue);
    [PreserveSig] int GetDouble(in Guid guidKey, out double pfValue);
    [PreserveSig] int GetGUID(in Guid guidKey, out Guid pguidValue);
    [PreserveSig] int GetStringLength(in Guid guidKey, out uint pcchLength);
    [PreserveSig] int GetString(in Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszValue, uint cchBufSize, out uint pcchLength);
    [PreserveSig] int GetAllocatedString(in Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
    [PreserveSig] int GetBlobSize(in Guid guidKey, out uint pcbBlobSize);
    [PreserveSig] int GetBlob(in Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
    [PreserveSig] int GetAllocatedBlob(in Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
    [PreserveSig] int GetUnknown(in Guid guidKey, in Guid riid, out IntPtr ppv);
    [PreserveSig] int SetItem(in Guid guidKey, IntPtr value);
    [PreserveSig] int DeleteItem(in Guid guidKey);
    [PreserveSig] int DeleteAllItems();
    [PreserveSig] int SetUINT32(in Guid guidKey, uint unValue);
    [PreserveSig] int SetUINT64(in Guid guidKey, ulong unValue);
    [PreserveSig] int SetDouble(in Guid guidKey, double fValue);
    [PreserveSig] int SetGUID(in Guid guidKey, in Guid guidValue);
    [PreserveSig] int SetString(in Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
    [PreserveSig] int SetBlob(in Guid guidKey, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] pBuf, uint cbBufSize);
    [PreserveSig] int SetUnknown(in Guid guidKey, IntPtr pUnknown);
    [PreserveSig] int LockStore();
    [PreserveSig] int UnlockStore();
    [PreserveSig] int GetCount(out uint pcItems);
    [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
    [PreserveSig] int CopyAllItems(IntPtr pDest);
    [PreserveSig] int GetSampleFlags(out uint pdwSampleFlags);
    [PreserveSig] int SetSampleFlags(uint dwSampleFlags);
    [PreserveSig] int GetSampleTime(out long phnsSampleTime);
    [PreserveSig] int SetSampleTime(long hnsSampleTime);
    [PreserveSig] int GetSampleDuration(out long phnsSampleDuration);
    [PreserveSig] int SetSampleDuration(long hnsSampleDuration);
    [PreserveSig] int GetBufferCount(out uint pdwBufferCount);
    [PreserveSig] int GetBufferByIndex(uint dwIndex, out IMFMediaBuffer ppBuffer);
    [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer ppBuffer);
    [PreserveSig] int AddBuffer(IMFMediaBuffer pBuffer);
    [PreserveSig] int RemoveBufferByIndex(uint dwIndex);
    [PreserveSig] int RemoveAllBuffers();
    [PreserveSig] int GetTotalLength(out uint pcbTotalLength);
    [PreserveSig] int CopyToBuffer(IMFMediaBuffer pBuffer);
}

[ComImport]
[Guid("2CD2D921-C447-44A7-A13C-4ADABFC247E3")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFAttributes
{
    [PreserveSig] int GetItem(in Guid guidKey, IntPtr pValue);
    [PreserveSig] int GetItemType(in Guid guidKey, out int pType);
    [PreserveSig] int CompareItem(in Guid guidKey, IntPtr value, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
    [PreserveSig] int Compare(IntPtr pTheirs, int matchType, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
    [PreserveSig] int GetUINT32(in Guid guidKey, out uint punValue);
    [PreserveSig] int GetUINT64(in Guid guidKey, out ulong punValue);
    [PreserveSig] int GetDouble(in Guid guidKey, out double pfValue);
    [PreserveSig] int GetGUID(in Guid guidKey, out Guid pguidValue);
    [PreserveSig] int GetStringLength(in Guid guidKey, out uint pcchLength);
    [PreserveSig] int GetString(in Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] StringBuilder pwszValue, uint cchBufSize, out uint pcchLength);
    [PreserveSig] int GetAllocatedString(in Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
    [PreserveSig] int GetBlobSize(in Guid guidKey, out uint pcbBlobSize);
    [PreserveSig] int GetBlob(in Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
    [PreserveSig] int GetAllocatedBlob(in Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
    [PreserveSig] int GetUnknown(in Guid guidKey, in Guid riid, out IntPtr ppv);
    [PreserveSig] int SetItem(in Guid guidKey, IntPtr value);
    [PreserveSig] int DeleteItem(in Guid guidKey);
    [PreserveSig] int DeleteAllItems();
    [PreserveSig] int SetUINT32(in Guid guidKey, uint unValue);
    [PreserveSig] int SetUINT64(in Guid guidKey, ulong unValue);
    [PreserveSig] int SetDouble(in Guid guidKey, double fValue);
    [PreserveSig] int SetGUID(in Guid guidKey, in Guid guidValue);
    [PreserveSig] int SetString(in Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
    [PreserveSig] int SetBlob(in Guid guidKey, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] pBuf, uint cbBufSize);
    [PreserveSig] int SetUnknown(in Guid guidKey, IntPtr pUnknown);
    [PreserveSig] int LockStore();
    [PreserveSig] int UnlockStore();
    [PreserveSig] int GetCount(out uint pcItems);
    [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
    [PreserveSig] int CopyAllItems(IntPtr pDest);
}

[ComImport]
[Guid("BF94C121-5B05-4E6F-8000-BA598961414D")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFTransform
{
    [PreserveSig] int GetStreamLimits(out uint pdwInputMinimum, out uint pdwOutputMinimum, out uint pdwInputMaximum, out uint pdwOutputMaximum);
    [PreserveSig] int GetStreamCount(out uint pcInputStreams, out uint pcOutputStreams);
    [PreserveSig] int GetStreamIDs(uint dwInputIDArraySize, IntPtr pdwInputIDs, uint dwOutputIDArraySize, IntPtr pdwOutputIDs);
    [PreserveSig] int GetInputStreamInfo(uint dwInputStreamID, out MftInputStreamInfo pStreamInfo);
    [PreserveSig] int GetOutputStreamInfo(uint dwOutputStreamID, out MftOutputStreamInfo pStreamInfo);
    [PreserveSig] int GetAttributes(out IMFAttributes pAttributes);
    [PreserveSig] int GetInputStreamAttributes(uint dwInputStreamID, out IntPtr pAttributes);
    [PreserveSig] int GetOutputStreamAttributes(uint dwOutputStreamID, out IntPtr pAttributes);
    [PreserveSig] int DeleteInputStream(uint dwStreamID);
    [PreserveSig] int AddInputStreams(uint cStreams, IntPtr adwStreamIDs);
    [PreserveSig] int GetInputAvailableType(uint dwInputStreamID, uint dwTypeIndex, out IMFMediaType ppType);
    [PreserveSig] int GetOutputAvailableType(uint dwOutputStreamID, uint dwTypeIndex, out IMFMediaType ppType);
    [PreserveSig] int SetInputType(uint dwInputStreamID, IMFMediaType pType, uint dwFlags);
    [PreserveSig] int SetOutputType(uint dwOutputStreamID, IMFMediaType pType, uint dwFlags);
    [PreserveSig] int GetInputCurrentType(uint dwInputStreamID, out IMFMediaType ppType);
    [PreserveSig] int GetOutputCurrentType(uint dwOutputStreamID, out IMFMediaType ppType);
    [PreserveSig] int GetInputStatus(uint dwInputStreamID, out uint pdwFlags);
    [PreserveSig] int GetOutputStatus(out uint pdwFlags);
    [PreserveSig] int SetOutputBounds(long hnsLowerBound, long hnsUpperBound);
    [PreserveSig] int ProcessEvent(uint dwInputStreamID, IntPtr pEvent);
    [PreserveSig] int ProcessMessage(int eMessage, IntPtr ulParam);
    [PreserveSig] int ProcessInput(uint dwInputStreamID, IMFSample pSample, uint dwFlags);
    [PreserveSig] int ProcessOutput(uint dwFlags, uint cOutputBufferCount, [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] MftOutputDataBuffer[] pOutputSamples, out uint pdwStatus);
}

// ICodecAPI lets the H.264 encoder change its average bitrate and force an
// IDR without rebuilding the transform (which would reset the stream and
// stall the receiver with a fresh parameter-set handshake).
[ComImport]
[Guid("901DB4C7-31CE-41A2-85DC-8FA0BF41B8DA")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ICodecApi
{
    [PreserveSig] int IsSupported(in Guid api);
    [PreserveSig] int IsModifiable(in Guid api);
    [PreserveSig] int GetParameterRange(in Guid api, IntPtr valueMin, IntPtr valueMax, IntPtr steppingDelta);
    [PreserveSig] int GetParameterValues(in Guid api, out IntPtr values, out uint valuesCount);
    [PreserveSig] int GetDefaultValue(in Guid api, IntPtr value);
    [PreserveSig] int GetValue(in Guid api, IntPtr value);
    [PreserveSig] int SetValue(in Guid api, IntPtr value);
    [PreserveSig] int RegisterForEvent(in Guid api, IntPtr userData);
    [PreserveSig] int UnregisterForEvent(in Guid api);
    [PreserveSig] int SetAllDefaults();
    [PreserveSig] int SetValueWithNotify(in Guid api, IntPtr value, out IntPtr changed);
    [PreserveSig] int SetAllDefaultsWithNotify(out IntPtr changed);
    [PreserveSig] int GetAllSettings(IntPtr stream);
    [PreserveSig] int SetAllSettings(IntPtr stream);
    [PreserveSig] int SetAllSettingsWithNotify(IntPtr stream, out IntPtr changed);
}

internal static class MfCodecApi
{
    // VARIANT is 16 bytes on x86 and 24 bytes on x64; VT_UI4 = 19 and its value
    // starts at offset 8 on both architectures. Over-allocating 24 bytes is
    // harmless on x86 and keeps the helper pointer-size agnostic.
    private const int VariantSize = 24;
    private const short VariantTypeUi4 = 19;

    public static bool TrySetUInt32(ICodecApi api, Guid key, uint value)
    {
        var variant = Marshal.AllocHGlobal(VariantSize);
        try
        {
            for (var index = 0; index < VariantSize; index++)
            {
                Marshal.WriteByte(variant, index, 0);
            }
            Marshal.WriteInt16(variant, 0, VariantTypeUi4);
            Marshal.WriteInt32(variant, 8, unchecked((int)value));
            return api.SetValue(key, variant) >= 0;
        }
        finally
        {
            Marshal.FreeHGlobal(variant);
        }
    }
}

internal static class MediaFoundationRuntime
{
    private static readonly object Gate = new();
    private static bool started;

    public static void EnsureStarted()
    {
        lock (Gate)
        {
            if (started)
            {
                return;
            }

            var hr = MfNative.MFStartup(MfNative.MfVersion, 0);
            if (hr < 0)
            {
                throw new COMException($"Media Foundation could not start (0x{hr:X8}).", hr);
            }

            started = true;
        }
    }
}

internal static class MfLowLatency
{
    // MF_LOW_LATENCY must be set before media types are negotiated. The stock
    // Microsoft H.264 encoder and decoder otherwise buffer several frames
    // (the decoder holds roughly 19 inputs) before producing the first output,
    // which turns low-FPS streaming into multi-second display lag. Older or
    // third-party transforms may not expose the attribute; in that case the
    // codec keeps working with its default buffering.
    public static bool TryEnable(IMFTransform transform)
    {
        if (transform.GetAttributes(out var attributes) < 0 || attributes is null)
        {
            return false;
        }

        try
        {
            if (attributes.SetUINT32(MfGuids.MfLowLatency, 1) < 0)
            {
                return false;
            }

            return attributes.GetUINT32(MfGuids.MfLowLatency, out var enabled) >= 0 &&
                enabled != 0;
        }
        finally
        {
            MfUtil.Release(attributes);
        }
    }
}

internal static class MfUtil
{
    public static void ThrowIfFailed(int hr, string operation)
    {
        if (hr < 0)
        {
            throw new COMException($"{operation} failed (0x{hr:X8}).", hr);
        }
    }

    public static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            Marshal.ReleaseComObject(value);
        }
    }

    public static IMFMediaType CreateVideoType(
        Guid subtype,
        int width,
        int height,
        int fps,
        uint? bitrate = null,
        uint? profile = null)
    {
        MfUtil.ThrowIfFailed(MfNative.MFCreateMediaType(out var type), "Create media type");
        try
        {
            type.SetGUID(MfGuids.MfMtMajorType, MfGuids.MfMediaTypeVideo);
            type.SetGUID(MfGuids.MfMtSubtype, subtype);
            type.SetUINT64(MfGuids.MfMtFrameSize, Pack(width, height));
            type.SetUINT64(MfGuids.MfMtFrameRate, Pack(fps, 1));
            type.SetUINT64(MfGuids.MfMtPixelAspectRatio, Pack(1, 1));
            type.SetUINT32(MfGuids.MfMtInterlaceMode, 2);
            if (bitrate is uint bitrateValue)
            {
                type.SetUINT32(MfGuids.MfMtAvgBitrate, bitrateValue);
            }
            if (profile is uint profileValue)
            {
                type.SetUINT32(MfGuids.MfMtMpeg2Profile, profileValue);
            }
            return type;
        }
        catch
        {
            MfUtil.Release(type);
            throw;
        }
    }

    public static ulong Pack(int high, int low) => ((ulong)(uint)high << 32) | (uint)low;

    public static void Unpack(ulong value, out int high, out int low)
    {
        high = (int)(value >> 32);
        low = (int)(value & 0xFFFFFFFF);
    }
}
