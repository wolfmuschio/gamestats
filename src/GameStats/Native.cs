using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

// Every DllImport in this assembly loads from System32 only (SECURITY-DESIGN.md 3).
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace GameStats;

/// <summary>Windows calls. Other processes are opened with limited query rights only (SECURITY-DESIGN.md 1).</summary>
internal static class Native
{
    public const uint LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x00000800;
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    public const uint SYNCHRONIZE = 0x00100000;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetDefaultDllDirectories(uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO info);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, [Out] char[] buffer, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint processId);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int which);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public uint cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    public readonly record struct Foreground(uint Pid, bool Fullscreen);

    /// <summary>The process that owns the foreground window, and whether that window covers its whole monitor.</summary>
    public static Foreground? GetForeground()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || !GetWindowRect(hwnd, out RECT r)) return null;
        var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), ref mi)) return new Foreground(pid, false);
        RECT m = mi.rcMonitor;
        bool full = r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
        return new Foreground(pid, full);
    }

    /// <summary>
    /// A process's exe path and the time it started, using limited query rights only. Either is
    /// null if Windows refuses. A process id alone doesn't identify a process, because Windows
    /// hands ids out again; the id and the start time together do.
    /// </summary>
    public static (string? Path, long? Started) GetProcessInfo(uint pid, bool wantPath = true)
    {
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return (null, null);
        try
        {
            long? started = GetProcessTimes(h, out long creation, out _, out _, out _) ? creation : null;
            if (!wantPath) return (null, started);
            var buf = new char[1024];
            uint size = (uint)buf.Length;
            return (QueryFullProcessImageNameW(h, 0, buf, ref size) ? new string(buf, 0, (int)size) : null, started);
        }
        finally { CloseHandle(h); }
    }

    /// <summary>
    /// For the command-line modes. A Windows program has no console of its own, so typed into a
    /// terminal it would print nothing: borrow the terminal's. Output that is already going to a
    /// pipe or a file is left alone.
    /// </summary>
    public static void UseParentConsole()
    {
        IntPtr std = GetStdHandle(-11); // STD_OUTPUT_HANDLE
        uint type = std == IntPtr.Zero || std == new IntPtr(-1) ? 0 : GetFileType(std);
        if (type is 1 or 3) return; // FILE_TYPE_DISK, FILE_TYPE_PIPE: redirected
        if (!AttachConsole(0xFFFFFFFF)) return; // ATTACH_PARENT_PROCESS: fails if there is no terminal
        // GENERIC_WRITE, FILE_SHARE_WRITE, OPEN_EXISTING
        SafeFileHandle console = CreateFileW("CONOUT$", 0x40000000, 2, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (console.IsInvalid) return;
        var writer = new StreamWriter(new FileStream(console, FileAccess.Write), Console.OutputEncoding) { AutoFlush = true };
        Console.SetOut(writer);
        Console.SetError(writer);
        writer.WriteLine(); // the terminal has already drawn its next prompt: start on a new line
    }

    public static (double TotalMb, double UsedMb) Ram()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) return (0, 0);
        const double mb = 1024 * 1024;
        return (m.ullTotalPhys / mb, (m.ullTotalPhys - m.ullAvailPhys) / mb);
    }

    /// <summary>Dark title bar (Windows 11). Purely cosmetic; failure is ignored.</summary>
    public static void UseDarkTitleBar(IntPtr hwnd)
    {
        int on = 1;
        try { DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); } catch (DllNotFoundException) { } catch (EntryPointNotFoundException) { }
    }
}

/// <summary>Notices when a game process ends. Opened with limited query + SYNCHRONIZE rights only.</summary>
internal sealed class ProcessWatch : IDisposable
{
    private IntPtr _handle;
    private readonly uint _pid;
    private readonly string _name;

    private ProcessWatch(IntPtr handle, uint pid, string name) { _handle = handle; _pid = pid; _name = name; }

    public static ProcessWatch Open(uint pid, string name) =>
        new(Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.SYNCHRONIZE, false, pid), pid, name);

    public bool HasExited()
    {
        if (_handle != IntPtr.Zero)
        {
            uint r = Native.WaitForSingleObject(_handle, 0);
            if (r == 0) return true;            // WAIT_OBJECT_0: the process has ended
            if (r == 0x102) return false;       // WAIT_TIMEOUT: still running
        }
        // No usable handle (some protected games refuse even limited rights): check the process list instead.
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById((int)_pid);
            return !string.Equals(p.ProcessName, _name, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return true; }
        catch (InvalidOperationException) { return true; }
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero) { Native.CloseHandle(_handle); _handle = IntPtr.Zero; }
    }
}
