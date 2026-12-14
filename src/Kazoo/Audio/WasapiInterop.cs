using System.Runtime.InteropServices;

namespace Kazoo.Audio;

// The few Windows Core Audio (WASAPI) definitions process loopback needs.

internal static class Wasapi
{
    public const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    public const uint AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY = 0x08000000;
    public const uint AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM = 0x80000000;
    public const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

    public static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    public static readonly Guid IID_IAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropVariant
{
    public ushort vt;
    public ushort r1, r2, r3;
    public IntPtr pointer;
    public IntPtr pointer2;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct WaveFormatEx
{
    public ushort wFormatTag;
    public ushort nChannels;
    public uint nSamplesPerSec;
    public uint nAvgBytesPerSec;
    public ushort nBlockAlign;
    public ushort wBitsPerSample;
    public ushort cbSize;
}

/// <summary>Reads a device's names by key. Going through all of its properties instead takes Windows over 100 ms per name.</summary>
internal static class DeviceNames
{
    public static (string Name, string Adapter) Read(string id)
    {
        var en = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
        IMMDevice? device = null;
        IPropertyStore? store = null;
        try
        {
            en.GetDevice(id, out device);
            device.OpenPropertyStore(0, out store);
            return (Text(store, new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14), Text(store, new Guid("026E516E-B814-414B-83CD-856D6FEF4822"), 2));
        }
        finally
        {
            if (store != null) Marshal.ReleaseComObject(store);
            if (device != null) Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(en);
        }
    }

    private static string Text(IPropertyStore store, Guid group, int id)
    {
        var key = new PropertyKey { Group = group, Id = id };
        store.GetValue(ref key, out var value);
        string text = value.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(value.pointer) ?? "" : "";
        PropVariantClear(ref value);
        return text;
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
}

/// <summary>Windows turns other programs down during a call, by 80 % unless told otherwise.</summary>
internal static class Ducking
{
    public static void OptOut(string deviceId)
    {
        var en = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
        en.GetDevice(deviceId, out var device);
        var iid = typeof(IAudioSessionManager).GUID;
        device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out object manager);
        ((IAudioSessionManager)manager).GetAudioSessionControl(IntPtr.Zero, 0, out object session);
        Marshal.ThrowExceptionForHR(((NAudio.CoreAudioApi.Interfaces.IAudioSessionControl2)session).SetDuckingPreference(true));
        foreach (object o in new[] { session, manager, device, en }) Marshal.ReleaseComObject(o);
    }
}

[ComImport, Guid("BFA971F1-4D5E-40BB-935E-967039BFBEE4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager
{
    void GetAudioSessionControl(IntPtr sessionGuid, int flags, [MarshalAs(UnmanagedType.IUnknown)] out object session);
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropertyKey
{
    public Guid Group;
    public int Id;
}

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    void EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
    void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    void Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    void OpenPropertyStore(int access, out IPropertyStore properties);
}

[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    void GetCount(out int count);
    void GetAt(int index, out PropertyKey key);
    void GetValue(ref PropertyKey key, out PropVariant value);
}

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient
{
    void Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
    void GetBufferSize(out uint frames);
    void GetStreamLatency(out long latency);
    void GetCurrentPadding(out uint frames);
    [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
    void GetMixFormat(out IntPtr format);
    void GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
    void Start();
    void Stop();
    void Reset();
    void SetEventHandle(IntPtr handle);
    void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
}

[ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioCaptureClient
{
    [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
    [PreserveSig] int ReleaseBuffer(uint frames);
    [PreserveSig] int GetNextPacketSize(out uint frames);
}
