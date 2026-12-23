using System.Diagnostics;
using System.Text;

namespace GameStats;

/// <summary>
/// "gamestats --diagnose": prints what the app can see right now (GPU readings, the busiest 3D
/// processes, the foreground window, screens, installed games), for checking a new setup.
/// </summary>
internal static class Diagnose
{
    public static int Run(string dataDir)
    {
        var o = new StringBuilder();
        o.AppendLine($"gamestats {Util.AppVersion} diagnose, {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        o.AppendLine($"Data folder: {dataDir}");

        using (var s = new Sampler())
        {
            var i = s.Info;
            o.AppendLine($"GPU: {i.GpuName ?? "NVML not available"}; power limit {Util.F(i.PowerLimitW, "0", " W")}; " +
                         $"graphics memory {Util.Gb(i.VramTotalMb)}; RAM {Util.Gb(i.RamTotalMb)}; per-process GPU counters {(i.GpuCountersOk ? "ok" : "MISSING")}");
            Thread.Sleep(1100);
            s.Tick();
            Thread.Sleep(1100);
            var (a, byPid) = s.Tick();
            o.AppendLine($"Readings: GPU {Util.F(a.Gpu, "0", "%")}, {Util.F(a.Temp, "0", "°C")}, {Util.F(a.Power, "0.0", " W")}, " +
                         $"{Util.F(a.Clock, "0", " MHz")}, graphics memory {Util.Gb(a.VramMb)}; CPU {Util.F(a.Cpu, "0", "%")}; RAM {Util.Gb(a.RamMb)}");
            o.AppendLine($"Processes using the GPU's 3D engines ({byPid.Count} seen), busiest first:");
            foreach (var (pid, share) in byPid.OrderByDescending(kv => kv.Value).Take(6))
                o.AppendLine($"  {share,5:0.0}%  {NameOf(pid)} (pid {pid})");
        }

        if (Native.GetForeground() is { } fg)
            o.AppendLine($"Foreground: {NameOf(fg.Pid)} (pid {fg.Pid}), fills its screen: {(fg.Fullscreen ? "yes" : "no")}");

        foreach (var screen in Screen.AllScreens)
            o.AppendLine($"Screen {screen.DeviceName}: {screen.Bounds.Width}x{screen.Bounds.Height}{(screen.Primary ? " (main)" : "")}");

        var games = GameNamer.ListLibraries();
        o.AppendLine($"Installed games found in launcher records: {games.Count}");
        foreach (var g in games.OrderBy(g => g.Source).ThenBy(g => g.Name))
            o.AppendLine($"  [{g.Source}] {g.Name}  →  {g.Folder}{(Directory.Exists(g.Folder) ? "" : "  (folder missing)")}");

        var st = new Storage(dataDir);
        var tracked = st.LoadSummaries().GroupBy(s => s.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.Last()).ToList();
        o.AppendLine($"Icons for tracked games ({tracked.Count}):");
        foreach (var s in tracked)
        {
            var (icon, source) = GameIcons.Find(s.Key);
            o.AppendLine($"  {s.Name}: {(icon is null ? "none, letter tile" : $"{icon.Width}x{icon.Height} from {source}")}");
            icon?.Dispose();
        }

        Console.Write(o.ToString());
        return 0;
    }

    private static string NameOf(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch (ArgumentException) { return "(ended)"; }
        catch (InvalidOperationException) { return "(ended)"; }
    }
}
