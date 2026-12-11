using System.Runtime.InteropServices;

namespace IterVC.Audio.Interop;

/// <summary>
/// Point-in-time list of running processes (PID, parent PID and short name) taken with a single
/// <c>CreateToolhelp32Snapshot</c> call. Unlike <see cref="System.Diagnostics.Process"/>, it opens
/// no process handles and does not take a full system snapshot per lookup, so resolving names and
/// parents for dozens of browser processes costs one native call instead of one per process.
/// </summary>
internal sealed class ProcessSnapshot
{
    // Guards against PID reuse cycles (A's parent is B, B's parent is A) and absurdly deep trees.
    private const int MaxParentDepth = 64;

    private readonly Dictionary<int, Entry> _entries;

    internal ProcessSnapshot(Dictionary<int, Entry> entries) => _entries = entries;

    internal readonly record struct Entry(int ParentProcessId, string Name);

    public IEnumerable<KeyValuePair<int, Entry>> Entries => _entries;

    /// <summary>Takes a snapshot of the running processes. Returns an empty snapshot on failure.</summary>
    public static ProcessSnapshot Capture()
    {
        var entries = new Dictionary<int, Entry>();
        var snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == InvalidHandleValue)
            return new ProcessSnapshot(entries);

        try
        {
            var entry = new PROCESSENTRY32W { dwSize = Marshal.SizeOf<PROCESSENTRY32W>() };
            if (!Process32FirstW(snapshot, ref entry))
                return new ProcessSnapshot(entries);

            do
            {
                entries[entry.th32ProcessID] = new Entry(entry.th32ParentProcessID, ToShortName(entry.szExeFile));
            } while (Process32NextW(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return new ProcessSnapshot(entries);
    }

    public bool TryGetName(int processId, out string name)
    {
        if (_entries.TryGetValue(processId, out var entry))
        {
            name = entry.Name;
            return true;
        }

        name = string.Empty;
        return false;
    }

    /// <summary>
    /// Walks up the parent chain while the parent has the same process name. Browsers spawn child
    /// processes for tabs, rendering and audio, while process loopback with
    /// <c>IncludeTargetProcessTree</c> needs the root one.
    /// </summary>
    public int GetRootProcessId(int processId, string processName)
    {
        var current = processId;
        for (var depth = 0; depth < MaxParentDepth; depth++)
        {
            if (!_entries.TryGetValue(current, out var entry)) break;

            var parent = entry.ParentProcessId;
            if (parent <= 0 || parent == current) break;
            if (!_entries.TryGetValue(parent, out var parentEntry)) break;
            if (!parentEntry.Name.Equals(processName, StringComparison.OrdinalIgnoreCase)) break;

            current = parent;
        }

        return current;
    }

    /// <summary>Matches <see cref="System.Diagnostics.Process.ProcessName"/>: the image name without ".exe".</summary>
    internal static string ToShortName(string? exeFile)
    {
        if (string.IsNullOrEmpty(exeFile)) return string.Empty;
        return exeFile.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? exeFile[..^4]
            : exeFile;
    }

    private const uint Th32csSnapProcess = 0x00000002;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public int dwSize;
        public int cntUsage;
        public int th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public int th32ModuleID;
        public int cntThreads;
        public int th32ParentProcessID;
        public int pcPriClassBase;
        public int dwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
