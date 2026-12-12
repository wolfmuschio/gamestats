using System.Runtime.InteropServices;

namespace GameStats;

/// <summary>Windows performance counters through pdh.dll (no package needed).</summary>
internal sealed class PdhQuery : IDisposable
{
    private const uint PDH_FMT_DOUBLE = 0x00000200;
    private const uint PDH_FMT_NOCAP100 = 0x00008000;
    private const uint PDH_MORE_DATA = 0x800007D2;
    private const uint Format = PDH_FMT_DOUBLE | PDH_FMT_NOCAP100;
    private const int MaxItems = 20000;

    [StructLayout(LayoutKind.Explicit)]
    private struct PDH_FMT_COUNTERVALUE
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_ITEM
    {
        public IntPtr szName;
        public PDH_FMT_COUNTERVALUE FmtValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);

    private IntPtr _query;

    public PdhQuery()
    {
        if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) _query = IntPtr.Zero;
    }

    public IntPtr? TryAdd(string path)
    {
        if (_query == IntPtr.Zero) return null;
        return PdhAddEnglishCounterW(_query, path, IntPtr.Zero, out IntPtr c) == 0 ? c : null;
    }

    public void Collect()
    {
        if (_query != IntPtr.Zero) PdhCollectQueryData(_query);
    }

    public double? Value(IntPtr counter)
    {
        if (PdhGetFormattedCounterValue(counter, Format, out _, out var v) != 0 || v.CStatus > 1) return null;
        return double.IsFinite(v.DoubleValue) ? v.DoubleValue : null;
    }

    /// <summary>All instances of a wildcard counter, e.g. one per GPU engine per process.</summary>
    public List<(string Name, double Value)> Array(IntPtr counter)
    {
        var result = new List<(string, double)>();
        uint size = 0;
        if (PdhGetFormattedCounterArrayW(counter, Format, ref size, out _, IntPtr.Zero) != PDH_MORE_DATA || size == 0) return result;
        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, Format, ref size, out uint count, buf) != 0) return result;
            int stride = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
            for (int i = 0; i < Math.Min(count, MaxItems); i++)
            {
                var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(buf + i * stride);
                if (item.FmtValue.CStatus > 1 || !double.IsFinite(item.FmtValue.DoubleValue)) continue;
                string? name = Marshal.PtrToStringUni(item.szName);
                if (name != null) result.Add((name, item.FmtValue.DoubleValue));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return result;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) { PdhCloseQuery(_query); _query = IntPtr.Zero; }
    }
}
