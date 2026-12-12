using System.Runtime.InteropServices;

// Every DllImport in this assembly loads from System32 only (SECURITY-DESIGN.md 3).
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace GameStats;

/// <summary>Windows calls. Other processes are opened with limited query rights only (SECURITY-DESIGN.md 1).</summary>
internal static class Native
{
    public const uint LOAD_LIBRARY_SEARCH_DEFAULT_DIRS = 0x00001000;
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

    [DllImport("kernel32.dll")]
    public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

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

    /// <summary>The exe path of a process, using limited query rights only. Null if Windows refuses.</summary>
    public static string? GetExePath(uint pid)
    {
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var buf = new char[1024];
            uint size = (uint)buf.Length;
            return QueryFullProcessImageNameW(h, 0, buf, ref size) ? new string(buf, 0, (int)size) : null;
        }
        finally { CloseHandle(h); }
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
