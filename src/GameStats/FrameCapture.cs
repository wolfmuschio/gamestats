using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Principal;

namespace GameStats;

internal enum FrameStatus { NotInstalled, NeedsPermission, Ready, Starting, Running, NoFrames, Failed }

/// <summary>
/// Frame rate through Intel's PresentMon, the only third-party program (SECURITY-DESIGN.md 3):
/// a pinned version, checked against its SHA-256 before every run, started with fixed arguments,
/// never as admin. It reads Windows' own present events (ETW), so nothing touches the game.
/// Needs the account in "Performance Log Users"; without it, everything else still works.
/// </summary>
internal sealed class FrameCapture : IDisposable
{
    public const string Version = "2.6.1";
    public const string FileName = "PresentMon-" + Version + "-x64.exe";
    public const string Sha256 = "809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a";
    private const string SessionName = "gamestats";
    private const int MaxQueuedLines = 100_000;
    private static readonly SecurityIdentifier PerformanceLogUsers = new("S-1-5-32-559");

    private readonly Storage _st;
    private readonly string _exe = Path.Combine(AppContext.BaseDirectory, "tools", FileName);
    private readonly ConcurrentQueue<string> _lines = new();
    private readonly Queue<string> _errors = new();
    private readonly Dictionary<string, long> _swapChains = [];
    private PresentMonCsv _csv = new();
    private Process? _proc;
    private DateTime _startedAt;

    public FrameStatus Status { get; private set; }
    public FrameStats Session { get; private set; } = new();

    public FrameCapture(Storage st)
    {
        _st = st;
        Status = Availability();
        StopLeftoverTrace();
    }

    /// <summary>
    /// If gamestats was killed during a session, PresentMon's trace session can be left running
    /// with nothing reading it. End it at start-up (SECURITY-DESIGN.md 7). Like every run of
    /// PresentMon: only if it's installed, permitted and matches its pinned hash.
    /// </summary>
    private void StopLeftoverTrace()
    {
        if (Status != FrameStatus.Ready || !HashMatches()) return;
        try { EndTraceSession(); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { _st.LogError(e); }
    }

    /// <summary>Asks PresentMon to end the trace session named "gamestats", if there is one.</summary>
    private void EndTraceSession()
    {
        var psi = NewStartInfo();
        foreach (string a in new[] { "--session_name", SessionName, "--terminate_existing_session" }) psi.ArgumentList.Add(a);
        using var stopper = Process.Start(psi);
        if (stopper is null) return;
        // Its few lines of output are read and dropped, so it can never wait on a full pipe.
        stopper.OutputDataReceived += (_, _) => { };
        stopper.ErrorDataReceived += (_, _) => { };
        stopper.BeginOutputReadLine();
        stopper.BeginErrorReadLine();
        stopper.WaitForExit(5000);
    }

    /// <summary>Re-checks whether frame rate can work (installed, permitted), when no capture is running.</summary>
    public void Refresh()
    {
        if (_proc is null) Status = Availability();
    }

    private FrameStatus Availability()
    {
        if (!File.Exists(_exe)) return FrameStatus.NotInstalled;
        return HasPermission() ? FrameStatus.Ready : FrameStatus.NeedsPermission;
    }

    /// <summary>In "Performance Log Users" (or elevated). Takes effect after signing out and in again.</summary>
    private static bool HasPermission()
    {
        using var id = WindowsIdentity.GetCurrent();
        var p = new WindowsPrincipal(id);
        return p.IsInRole(PerformanceLogUsers) || p.IsInRole(WindowsBuiltInRole.Administrator);
    }

    private bool HashMatches()
    {
        try
        {
            using var f = File.OpenRead(_exe);
            return Convert.ToHexStringLower(SHA256.HashData(f)) == Sha256;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public void Start(uint pid)
    {
        Stop();
        Session = new FrameStats();
        _csv = new PresentMonCsv();
        _swapChains.Clear();
        _lines.Clear();
        lock (_errors) _errors.Clear();

        Status = Availability();
        if (Status != FrameStatus.Ready) return;
        if (!HashMatches())
        {
            Status = FrameStatus.Failed;
            _st.LogError(new InvalidDataException($"{FileName} doesn't match its pinned SHA-256, so it was not run."));
            return;
        }

        var psi = NewStartInfo();
        foreach (string a in new[]
                 {
                     "--process_id", pid.ToString(CultureInfo.InvariantCulture), "--output_stdout", "--no_console_stats",
                     "--session_name", SessionName, "--stop_existing_session", "--terminate_on_proc_exit",
                     "--no_track_gpu", "--no_track_input", "--no_track_display",
                 })
            psi.ArgumentList.Add(a);
        try
        {
            var p = new Process { StartInfo = psi };
            p.OutputDataReceived += (_, e) => { if (e.Data is string d && _lines.Count < MaxQueuedLines) _lines.Enqueue(d); };
            p.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not string d || d.Length == 0) return;
                lock (_errors)
                {
                    _errors.Enqueue(d.Length > 300 ? d[..300] : d);
                    while (_errors.Count > 8) _errors.Dequeue();
                }
            };
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            _proc = p;
            _startedAt = DateTime.Now;
            Status = FrameStatus.Starting;
        }
        catch (Win32Exception e)
        {
            _st.LogError(e);
            Status = FrameStatus.Failed;
        }
    }

    /// <summary>Called once a second. Returns the frame rate over the frames that arrived since the last call.</summary>
    public double? Tick()
    {
        var frames = new List<Frame>();
        while (_lines.TryDequeue(out string? line))
        {
            if (_csv.Parse(line) is not Frame f) continue;
            frames.Add(f);
            if (_swapChains.Count < 64 || _swapChains.ContainsKey(f.SwapChain))
                _swapChains[f.SwapChain] = _swapChains.GetValueOrDefault(f.SwapChain) + 1;
        }
        if (_proc is null) return null;

        // A game can have more than one swap chain (an overlay, a launcher view): count only its busiest.
        string? main = _swapChains.Count == 0 ? null : _swapChains.MaxBy(kv => kv.Value).Key;
        var mine = frames.Where(f => f.SwapChain == main).ToList();
        foreach (var f in mine) Session.Add(f.Ms);

        if (mine.Count > 0)
        {
            Status = FrameStatus.Running;
            return 1000.0 / mine.Average(f => f.Ms);
        }
        if (_proc.HasExited && Status is FrameStatus.Starting)
        {
            string errors;
            lock (_errors) errors = string.Join(" | ", _errors);
            Status = errors.Contains("denied", StringComparison.OrdinalIgnoreCase) || errors.Contains("Performance Log", StringComparison.OrdinalIgnoreCase)
                ? FrameStatus.NeedsPermission : FrameStatus.Failed;
            _st.LogError(new InvalidOperationException($"PresentMon exited ({_proc.ExitCode}): {errors}"));
        }
        else if (Status is FrameStatus.Starting && DateTime.Now - _startedAt > TimeSpan.FromSeconds(15))
            Status = FrameStatus.NoFrames;
        return null;
    }

    /// <summary>Ends the capture. Asks PresentMon to stop its trace session cleanly; a killed process would leave it running.</summary>
    public void Stop()
    {
        if (_proc is null) return;
        try
        {
            if (!_proc.HasExited)
            {
                if (HashMatches()) EndTraceSession();
                if (!_proc.WaitForExit(5000))
                {
                    _proc.Kill();
                    if (HashMatches()) EndTraceSession(); // a killed PresentMon leaves its trace session behind
                }
            }
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { _st.LogError(e); }
        finally
        {
            _proc.Dispose();
            _proc = null;
            Status = Availability();
        }
    }

    private ProcessStartInfo NewStartInfo() => new(_exe)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        WorkingDirectory = Path.GetDirectoryName(_exe)!,
    };

    public void Dispose() => Stop();
}
