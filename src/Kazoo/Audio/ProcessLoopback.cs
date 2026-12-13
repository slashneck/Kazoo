using System.Runtime.InteropServices;

namespace Kazoo.Audio;

/// <summary>
/// Windows can hand out the sound of one single program instead of the whole desktop ("process loopback").
/// This opens an audio client that only hears that one program, or everything but that program. Needs Windows 11, or Windows 10 build 20348.
/// </summary>
internal static class ProcessLoopback
{
    private const string VirtualDevice = "VAD\\Process_Loopback";
    private const int VT_BLOB = 65;

    public const uint AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000;

    public static bool Supported { get; } = Environment.OSVersion.Version.Build >= 20348;

    /// <summary>
    /// Opens an audio client that hears one program and everything it started, or with <paramref name="exclude"/>,
    /// everything on the PC except that program.
    /// </summary>
    public static IAudioClient Open(int processId, bool exclude = false)
    {
        int size = Marshal.SizeOf<ActivationParams>();
        IntPtr blob = Marshal.AllocHGlobal(size);
        IntPtr variant = Marshal.AllocHGlobal(Marshal.SizeOf<PropVariant>());
        try
        {
            Marshal.StructureToPtr(new ActivationParams { Type = 1, ProcessId = (uint)processId, Mode = exclude ? 1u : 0u }, blob, false);
            Marshal.StructureToPtr(new PropVariant { vt = VT_BLOB, pointer = size, pointer2 = blob }, variant, false);

            var handler = new Completion();
            var iid = Wasapi.IID_IAudioClient;
            ActivateAudioInterfaceAsync(VirtualDevice, ref iid, variant, handler, out var operation);
            if (!handler.Wait(4000)) throw new TimeoutException("Windows did not answer the audio request");
            operation.GetActivateResult(out int hr, out object client);
            Marshal.ReleaseComObject(operation);
            Marshal.ThrowExceptionForHR(hr);
            return (IAudioClient)client;
        }
        finally
        {
            Marshal.FreeHGlobal(variant);
            Marshal.FreeHGlobal(blob);
        }
    }

    /// <summary>The first process of a program, e.g. Discord itself instead of one of its helpers. 0 when it isn't running.</summary>
    public static int FindRoot(params string[] exeNames)
    {
        var tree = ProcessTree();
        foreach (string exe in exeNames)
        foreach (var (pid, entry) in tree)
        {
            if (!entry.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)) continue;
            if (tree.TryGetValue(entry.Parent, out var parent) && parent.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)) continue;
            return pid;
        }
        return 0;
    }

    private static Dictionary<int, (int Parent, string Exe)> ProcessTree()
    {
        var map = new Dictionary<int, (int, string)>();
        IntPtr snap = CreateToolhelp32Snapshot(0x2 /* processes */, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
        try
        {
            var entry = new ProcessEntry32 { dwSize = (uint)Marshal.SizeOf<ProcessEntry32>() };
            if (!Process32First(snap, ref entry)) return map;
            do
            {
                map[(int)entry.th32ProcessID] = ((int)entry.th32ParentProcessID, entry.szExeFile);
            } while (Process32Next(snap, ref entry));
        }
        finally
        {
            CloseHandle(snap);
        }
        return map;
    }

    [ComVisible(true)]
    private sealed class Completion : IActivateAudioInterfaceCompletionHandler
    {
        private readonly ManualResetEventSlim _done = new(false);
        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation) => _done.Set();
        public bool Wait(int ms) => _done.Wait(ms);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ActivationParams
    {
        public uint Type;      // 1 = process loopback
        public uint ProcessId;
        public uint Mode;      // 0 = this program and the ones it started, 1 = everything except them
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("Mmdevapi.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid iid,
        IntPtr activationParams, IActivateAudioInterfaceCompletionHandler handler,
        out IActivateAudioInterfaceAsyncOperation operation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
    private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
    private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}

[ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IActivateAudioInterfaceCompletionHandler
{
    void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation);
}

[ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IActivateAudioInterfaceAsyncOperation
{
    void GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
}
