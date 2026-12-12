namespace GameStats;

/// <summary>Takes one set of readings a second: NVML for the GPU, performance counters for CPU and per-process 3D use.</summary>
internal sealed class Sampler : IDisposable
{
    private readonly PdhQuery _pdh = new();
    private readonly IntPtr? _cpu;
    private readonly IntPtr? _gpu3D;
    private readonly Nvml? _nvml;

    public StaticInfo Info { get; }

    public Sampler()
    {
        // "% Processor Utility" matches Task Manager; the older counter is the fallback.
        _cpu = _pdh.TryAdd(@"\Processor Information(_Total)\% Processor Utility")
               ?? _pdh.TryAdd(@"\Processor(_Total)\% Processor Time");
        _gpu3D = _pdh.TryAdd(@"\GPU Engine(*engtype_3D)\Utilization Percentage");
        _pdh.Collect(); // rate counters need two collections before they have a value
        _nvml = Nvml.TryOpen();
        Info = new StaticInfo(_nvml?.Name, _nvml?.PowerLimitW, _nvml?.VramTotalMb, Native.Ram().TotalMb, _gpu3D is not null);
    }

    /// <returns>The readings, plus each process's share of the GPU's 3D engines (0–100).</returns>
    public (Sample Sample, Dictionary<uint, double> Gpu3DByPid) Tick()
    {
        _pdh.Collect();
        double? cpu = _cpu is IntPtr c && _pdh.Value(c) is double v ? Math.Clamp(v, 0, 100) : null;

        var byPid = new Dictionary<uint, double>();
        if (_gpu3D is IntPtr g)
            foreach (var (name, value) in _pdh.Array(g))
                if (ParsePid(name) is uint pid)
                    byPid[pid] = byPid.GetValueOrDefault(pid) + value;
        foreach (uint pid in byPid.Keys.ToList())
            byPid[pid] = Math.Clamp(byPid[pid], 0, 100);

        var gpu = _nvml?.Read();
        var ram = Native.Ram();
        var sample = new Sample(Util.Now(), gpu?.Load, gpu?.Temp, gpu?.PowerW, gpu?.ClockMhz, gpu?.VramUsedMb, cpu,
            ram.TotalMb > 0 ? ram.UsedMb : null);
        return (sample, byPid);
    }

    /// <summary>Instance names look like "pid_1234_luid_0x00000000_0x0000D1B5_phys_0_eng_0_engtype_3D".</summary>
    public static uint? ParsePid(string instance)
    {
        if (!instance.StartsWith("pid_", StringComparison.Ordinal)) return null;
        int end = instance.IndexOf('_', 4);
        return end > 4 && uint.TryParse(instance.AsSpan(4, end - 4), out uint pid) ? pid : null;
    }

    public void Dispose()
    {
        _nvml?.Dispose();
        _pdh.Dispose();
    }
}
