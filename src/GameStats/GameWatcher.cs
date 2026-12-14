using System.Collections.Concurrent;
using System.Diagnostics;

namespace GameStats;

/// <summary>
/// The background loop: once a second it takes readings, looks for a game starting, records the
/// session while one runs, and hands the window a <see cref="Snapshot"/>. All state lives on this
/// thread; the window talks to it only through <see cref="Post"/>.
/// </summary>
internal sealed class GameWatcher : IDisposable
{
    /// <summary>Processes that are never games, whatever they do with the GPU (lower-case, no ".exe").</summary>
    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "applicationframehost", "searchhost", "startmenuexperiencehost", "shellexperiencehost",
        "textinputhost", "lockapp", "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "discord",
        "steam", "steamwebhelper", "epicgameslauncher", "galaxyclient", "eadesktop", "ubisoftconnect",
        "obs64", "vlc", "mpc-hc64", "mpc-be64", "claude", "code", "gamestats", "nvidia overlay", "nvcontainer",
        "gamebar", "xboxpcapp", "windowsterminal", "powershell", "pwsh", "cmd", "conhost",
    };

    private const int RecentSeconds = 120;

    private readonly Storage _st;
    private readonly ConcurrentQueue<Action> _commands = new();
    private readonly ManualResetEventSlim _stop = new();
    private readonly GameDetector _detector = new();
    private readonly GameNamer _namer = new();
    private readonly Dictionary<uint, ProcInfo> _procCache = [];
    private readonly List<Sample> _recent = [];
    private readonly uint _selfPid = (uint)Environment.ProcessId;

    private Thread? _thread;
    private Sampler? _sampler;
    private FrameCapture? _frames;
    private DateTime _framesCheckedAt = DateTime.Now;
    private GameSettings _games = new();
    private HashSet<string> _ignore = [];
    private HashSet<string> _always = [];
    private List<SessionSummary> _summaries = [];
    private HashSet<string> _summaryKeys = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<GameTotal> _totals = [];
    private IReadOnlyList<SessionSummary> _history = [];
    private IReadOnlyList<GameRef> _hidden = [];
    private IReadOnlyList<GameRef> _alwaysRefs = [];
    private IReadOnlyList<GameRef> _candidateList = [];
    private readonly Dictionary<string, (GameRef Ref, DateTime Seen)> _candidates = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _candidatesListedAt = DateTime.Now;
    private const int MaxCandidates = 12;
    private static readonly TimeSpan CandidateTtl = TimeSpan.FromHours(3);
    private SessionSummary? _last;
    private Usual? _usual;
    private SessionRecorder? _rec;
    private ProcessWatch? _watch;
    private uint _sessionPid;
    private DateTime _cacheClearedAt = DateTime.Now;

    private uint _lastForeground;
    private string? _notice;

    /// <summary>What a process id stood for when it was looked up. Started: when that process began, if Windows said.</summary>
    private sealed record ProcInfo(string? Path, string Name, long? Started);

    public event Action<Snapshot>? Updated;

    /// <summary>Raised once if the watcher can't start at all, with a line to show in the window.</summary>
    public event Action<string>? Failed;

    public GameWatcher(Storage st) => _st = st;

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "gamestats watcher" };
        _thread.Start();
    }

    public void Post(Action command) => _commands.Enqueue(command);

    /// <summary>Renames a game, by its key, in the live session and all of its history.</summary>
    public void Rename(string key, string newName) => Post(() =>
    {
        if (Util.Clean(newName) is not string name || key.Length == 0) return;
        _games.Names[key] = name;
        _st.SaveGames(_games);
        if (_rec is not null && string.Equals(_rec.Header.Key, key, StringComparison.OrdinalIgnoreCase)) _rec.Header.Name = name;
        RebuildTotals();
    });

    /// <summary>
    /// Hides a program ("not a game") or shows it again. Hiding never deletes past sessions, it only
    /// leaves them out; a session running now is stopped and its readings so far deleted.
    /// </summary>
    public void SetHidden(string key, bool hide) => Post(() =>
    {
        if (key.Length == 0) return;
        if (!SetMember(_games.Ignore, key, hide)) return;
        if (hide) SetMember(_games.Always, key, false);
        _st.SaveGames(_games);
        ApplySettings();
        if (hide && _rec is not null && string.Equals(_rec.Header.Key, key, StringComparison.OrdinalIgnoreCase))
        {
            _rec.Abandon();
            _rec = null;
            CloseSession();
        }
        RebuildTotals();
    });

    /// <summary>Counts a program as a game even when it's windowed or light on the GPU, or stops doing so.</summary>
    public void SetAlways(string key, bool always) => Post(() =>
    {
        if (key.Length == 0) return;
        if (!SetMember(_games.Always, key, always)) return;
        if (always) SetMember(_games.Ignore, key, false);
        _st.SaveGames(_games);
        ApplySettings();
        RebuildTotals();
    });

    /// <returns>True if the list changed.</returns>
    internal static bool SetMember(List<string> list, string key, bool present)
    {
        int i = list.FindIndex(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        if (present == i >= 0) return false;
        if (present) list.Add(key.ToLowerInvariant());
        else list.RemoveAt(i);
        return true;
    }

    private void Run()
    {
        try
        {
            // Each step on its own: one unreadable file mustn't stop games being detected.
            Step(() => { _games = _st.LoadGames(); ApplySettings(); });
            _notice = _st.GamesProblem ?? _notice;
            // Without the list of saved sessions, recovery would add every one of them a second time.
            if (Step(() => _summaries = _st.LoadSummaries())) Step(() => _st.RecoverOrphans(_summaries));
            Step(_st.PruneSamples);
            Step(RebuildTotals);
            _sampler = new Sampler();
            _frames = new FrameCapture(_st);

            var clock = Stopwatch.StartNew();
            while (!_stop.IsSet)
            {
                long started = clock.ElapsedMilliseconds;
                try { Tick(); }
                catch (Exception e) { _st.LogError(e); }
                long spent = clock.ElapsedMilliseconds - started;
                _stop.Wait((int)Math.Clamp(1000 - spent, 50, 1000));
            }
        }
        catch (Exception e)
        {
            _st.LogError(e);
            Failed?.Invoke("gamestats couldn't start, so no games will be detected. The reason is in errors.log: right-click, Open data folder.");
        }
        finally
        {
            try { EndSession(Util.Now()); } catch (Exception e) { _st.LogError(e); }
            _frames?.Dispose();
            _sampler?.Dispose();
        }
    }

    /// <summary>One start-up step. If it fails, the reason is logged, the window says so, and the rest still run.</summary>
    private bool Step(Action step)
    {
        try
        {
            step();
            return true;
        }
        catch (Exception e)
        {
            _st.LogError(e);
            _notice ??= "Some saved data couldn't be loaded. The reason is in errors.log: right-click, Open data folder.";
            return false;
        }
    }

    private void Tick()
    {
        while (_commands.TryDequeue(out var command)) command();
        if (DateTime.Now - _cacheClearedAt > TimeSpan.FromMinutes(5)) { _procCache.Clear(); _cacheClearedAt = DateTime.Now; }

        var (sample, gpu3D) = _sampler!.Tick();

        if (_rec is null)
        {
            uint? pid = null;
            bool full = false, ignored = false, always = false;
            double share = 0;
            if (Native.GetForeground() is { } fg && fg.Pid != _selfPid)
            {
                var info = Identify(fg.Pid, verify: fg.Pid != _lastForeground);
                string key = Key(info);
                pid = fg.Pid;
                full = fg.Fullscreen;
                ignored = NotGames.Contains(info.Name) || _ignore.Contains(key);
                always = _always.Contains(key);
                share = gpu3D.GetValueOrDefault(fg.Pid);
                if (!ignored && !always && (full || share >= 1)) NoteCandidate(key, info);
            }
            _lastForeground = pid ?? 0;
            if (_detector.Update(pid, full, ignored, always, share) is uint start) StartSession(start, sample.Time);
            else if (DateTime.Now - _framesCheckedAt > TimeSpan.FromSeconds(10))
            {
                _frames!.Refresh(); // picks up PresentMon being installed while the app runs
                _framesCheckedAt = DateTime.Now;
            }
        }
        else
        {
            sample = sample with { Fps = _frames!.Tick() };
            _rec.Add(sample, gpu3D.TryGetValue(_sessionPid, out double s) ? s : null);
            _recent.Add(sample);
            if (_recent.Count > RecentSeconds) _recent.RemoveAt(0);
            if (_watch!.HasExited()) EndSession(sample.Time);
        }

        Updated?.Invoke(new Snapshot(
            _rec is not null, _rec?.Header.Name, _rec?.Header.Start, sample,
            _rec is not null ? _recent.ToArray() : [], _sampler.Info, _last, _totals, _usual, _rec?.Header.Key,
            new FrameInfo(_frames!.Status, _rec is not null ? _frames.Session.OnePercentLowFps : null),
            _history, _hidden, _alwaysRefs, _candidateList, _rec?.Played(sample.Time), _notice));
    }

    /// <summary>
    /// Remembers programs that were in front and fullscreen or drawing with the GPU but weren't
    /// counted as games, so the menu can offer them as "count this as a game". Kept in memory only,
    /// never written to disk, and only programs with no sessions yet.
    /// </summary>
    private void NoteCandidate(string key, ProcInfo info)
    {
        if (_summaryKeys.Contains(key)) return;
        if (!_candidates.TryGetValue(key, out var c))
        {
            c = (new GameRef(key, _namer.Name(info.Path, info.Name)), DateTime.Now);
            if (_candidates.Count >= MaxCandidates)
                _candidates.Remove(_candidates.MinBy(kv => kv.Value.Seen).Key);
        }
        bool isNew = !_candidates.ContainsKey(key);
        _candidates[key] = (c.Ref, DateTime.Now);
        if (isNew || DateTime.Now - _candidatesListedAt > TimeSpan.FromSeconds(30)) PublishCandidates();
    }

    private void PublishCandidates()
    {
        foreach (var old in _candidates.Where(kv => DateTime.Now - kv.Value.Seen > CandidateTtl || _summaryKeys.Contains(kv.Key) ||
                                                    _always.Contains(kv.Key) || _ignore.Contains(kv.Key)).Select(kv => kv.Key).ToList())
            _candidates.Remove(old);
        _candidateList = _candidates.Values.OrderByDescending(v => v.Seen).Select(v => v.Ref).ToList();
        _candidatesListedAt = DateTime.Now;
    }

    private void StartSession(uint pid, DateTime now)
    {
        var info = Identify(pid, verify: true);
        string key = Key(info);
        string name = _games.Names.TryGetValue(key, out var n) ? n : _namer.Name(info.Path, info.Name);
        var watch = ProcessWatch.Open(pid, info.Name);
        try { _rec = SessionRecorder.Begin(_st, key, name, info.Path, now); }
        catch
        {
            watch.Dispose(); // the readings file couldn't be created: don't keep the handle
            throw;
        }
        _watch = watch;
        _sessionPid = pid;
        _recent.Clear();

        var past = _summaries.Where(s => s.Key == key).ToList();
        _usual = past.Count == 0 ? null : new Usual(
            Mean(past.Select(s => s.GpuAvg)), Mean(past.Select(s => s.TempAvg)), Mean(past.Select(s => s.PowerAvg)),
            Mean(past.Select(s => s.ClockAvg)), Mean(past.Select(s => s.CpuAvg)), past.Count, Mean(past.Select(s => s.FpsAvg)));
        _frames!.Start(pid);
    }

    private void EndSession(DateTime now)
    {
        if (_rec is null) return;
        var summary = _rec.Finish(now);
        if (summary is not null)
        {
            // Frame rate from every frame, not the average of per-second rates the samples file holds.
            if (_frames?.Session is { Count: > 0 } fs)
            {
                summary.FpsAvg = fs.AverageFps is double a ? Math.Round(a, 1) : null;
                summary.Fps1Low = fs.OnePercentLowFps is double l ? Math.Round(l, 1) : null;
            }
            _st.AppendSummary(summary);
            _summaries.Add(summary);
            RebuildTotals();
        }
        _rec = null;
        CloseSession();
    }

    private void CloseSession()
    {
        _frames?.Stop();
        _watch?.Dispose();
        _watch = null;
        _recent.Clear();
        _usual = null;
        _lastForeground = 0;
        _detector.Reset();
    }

    /// <summary>
    /// What a process id stands for, remembered so it isn't looked up every second. Windows hands
    /// ids out again, so with <paramref name="verify"/> (a different window has come to the front,
    /// or a session is about to start) a remembered answer is used only if the process that has
    /// the id now started at the same moment.
    /// </summary>
    private ProcInfo Identify(uint pid, bool verify)
    {
        if (_procCache.TryGetValue(pid, out var known) &&
            (!verify || (known.Started is long started && Native.GetProcessInfo(pid, wantPath: false).Started == started)))
            return known;
        string name = "unknown";
        try
        {
            using var p = Process.GetProcessById((int)pid); // name from the system process list; limited rights at most
            name = p.ProcessName;
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        var (path, startedAt) = Native.GetProcessInfo(pid);
        var info = new ProcInfo(path, name, startedAt);
        if (_procCache.Count > 512) _procCache.Clear();
        _procCache[pid] = info;
        return info;
    }

    private static string Key(ProcInfo p) =>
        p.Path is string path ? path.ToLowerInvariant() : "name:" + p.Name.ToLowerInvariant();

    private void ApplySettings()
    {
        _ignore = new HashSet<string>(_games.Ignore, StringComparer.OrdinalIgnoreCase);
        _always = new HashSet<string>(_games.Always, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Rebuilds everything the window shows from history: hidden programs are left out, renames
    /// applied (sessions.jsonl keeps the original names; games.json wins). The lists handed to the
    /// window are new each time and never changed afterwards, so the two threads never share state.
    /// </summary>
    private void RebuildTotals()
    {
        foreach (var s in _summaries)
            if (_games.Names.TryGetValue(s.Key, out var renamed)) s.Name = renamed;
        _summaryKeys = new HashSet<string>(_summaries.Select(s => s.Key), StringComparer.OrdinalIgnoreCase);
        var shown = _summaries.Where(s => !_ignore.Contains(s.Key)).ToList();

        _last = shown.MaxBy(s => s.End)?.Copy();
        _history = shown.OrderByDescending(s => s.Start).Select(s => s.Copy()).ToList();
        _totals = shown
            .GroupBy(s => s.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var latest = g.MaxBy(s => s.End)!;
                return new GameTotal(g.Key, DisplayName(g.Key), g.Sum(s => s.Seconds), g.Count(), latest.End, GameAverages.From(g));
            })
            .OrderByDescending(t => t.LastPlayed)
            .ToList();
        _hidden = _ignore.Select(k => new GameRef(k, DisplayName(k))).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        _alwaysRefs = _always.Select(k => new GameRef(k, DisplayName(k))).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        PublishCandidates();
    }

    /// <summary>A program's name: the owner's rename, else its latest session's, else what it was seen as, else its file name.</summary>
    private string DisplayName(string key)
    {
        if (_games.Names.TryGetValue(key, out var n)) return n;
        if (_summaries.Where(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase)).MaxBy(s => s.End) is { } latest)
            return latest.Name;
        if (_candidates.TryGetValue(key, out var c)) return c.Ref.Name;
        string file = key.StartsWith("name:", StringComparison.Ordinal) ? key[5..] : Path.GetFileNameWithoutExtension(key);
        return Util.Clean(file) ?? "Unknown program";
    }

    private static double? Mean(IEnumerable<double?> values)
    {
        var v = values.OfType<double>().ToList();
        return v.Count == 0 ? null : v.Average();
    }

    public void Dispose()
    {
        _stop.Set();
        _thread?.Join(TimeSpan.FromSeconds(5));
        _stop.Dispose();
    }
}
