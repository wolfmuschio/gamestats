using System.Text.Json.Serialization;

namespace GameStats;

/// <summary>One second of readings. Null means "not available".</summary>
internal sealed record Sample(
    DateTime Time, double? Gpu, double? Temp, double? Power, double? Clock, double? VramMb, double? Cpu, double? RamMb, double? Fps = null);

internal sealed record StaticInfo(string? GpuName, double? PowerLimitW, double? VramTotalMb, double RamTotalMb, bool GpuCountersOk);

/// <summary>A game's usual readings, averaged over its earlier sessions.</summary>
internal sealed record Usual(double? Gpu, double? Temp, double? Power, double? Clock, double? Cpu, int Sessions, double? Fps = null);

internal sealed record GameTotal(string Key, string Name, double Seconds, int Sessions, DateTime LastPlayed, GameAverages? Avg = null);

/// <summary>A program by its key (lower-case exe path) and the name to show.</summary>
internal sealed record GameRef(string Key, string Name);

/// <summary>
/// A game's readings over all its sessions, each session weighted by how long it ran, so a
/// two-minute test doesn't count as much as a three-hour evening.
/// </summary>
internal sealed record GameAverages(
    double? Gpu, double? Power, double? Cpu, double? Temp, double? VramPeakMb, double? Fps, double? Fps1Low)
{
    public static GameAverages From(IEnumerable<SessionSummary> sessions)
    {
        var list = sessions.ToList();
        double? W(Func<SessionSummary, double?> pick)
        {
            double sum = 0, weight = 0;
            foreach (var s in list)
                if (pick(s) is double v && double.IsFinite(v) && s.Seconds > 0) { sum += v * s.Seconds; weight += s.Seconds; }
            return weight > 0 ? Math.Round(sum / weight, 1) : null;
        }
        return new GameAverages(W(s => s.GpuAvg), W(s => s.PowerAvg), W(s => s.CpuAvg), W(s => s.TempAvg),
            W(s => s.VramMaxMb), W(s => s.FpsAvg), W(s => s.Fps1Low));
    }
}

/// <summary>Which pages the window can show when no game is running.</summary>
internal enum Page { Home, Game, Session, Compare }

/// <summary>What the "Compare games" page ranks by.</summary>
internal enum Measure { Power, Gpu, Cpu, Vram, Fps }

/// <summary>Where the window is, for drawing: the page, and what it's showing.</summary>
internal sealed record ViewState(
    Page Page = Page.Home,
    string? GameKey = null,
    SessionSummary? Session = null,
    IReadOnlyList<SampleLine>? Samples = null,
    string? SamplesNote = null,
    Measure Measure = Measure.Power,
    float? Hover = null,
    int Scroll = 0);

/// <summary>Everything the window needs to draw, handed over once a second.</summary>
internal sealed record Snapshot(
    bool Live,
    string? GameName,
    DateTime? SessionStart,
    Sample Latest,
    IReadOnlyList<Sample> Recent,
    StaticInfo Info,
    SessionSummary? Last,
    IReadOnlyList<GameTotal> Games,
    Usual? Usual,
    string? GameKey = null,
    FrameInfo? Frames = null,
    IReadOnlyList<SessionSummary>? History = null,
    IReadOnlyList<GameRef>? Hidden = null,
    IReadOnlyList<GameRef>? Always = null,
    IReadOnlyList<GameRef>? Candidates = null,
    double? SessionSeconds = null,
    string? Notice = null);

/// <summary>Frame rate status for the window: whether capture works, and the session's 1% low so far.</summary>
internal sealed record FrameInfo(FrameStatus Status, double? OnePercentLow);

internal enum HitKind { Game, Session, Back, Compare, Measure, Plot }

/// <summary>
/// A part of the window that does something: a game (click opens it, right-click renames or hides
/// it), a session, a back link, a "compare by" choice, or a chart (hover shows readings).
/// Key and Name are the game's, or empty.
/// </summary>
internal sealed record HitArea(RectangleF Rect, string Key, string Name, HitKind Kind = HitKind.Game,
    SessionSummary? Session = null, Measure Measure = Measure.Power);

/// <summary>First line of a session's samples file.</summary>
internal sealed class SessionHeader
{
    /// <summary>
    /// The version of the samples file's format, written as "version" so that anything reading
    /// these files can tell what it has. Raise it when a line's fields change meaning or a new
    /// kind of line is added; adding an optional reading doesn't need it.
    /// </summary>
    public const int CurrentVersion = 1;

    public string Type { get; set; } = "start";

    /// <summary>Missing in files written before the version was recorded; those are version 1.</summary>
    public int? Version { get; set; }

    /// <summary>The format version of a file with this header.</summary>
    public int FormatVersion() => Version ?? 1;

    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Exe { get; set; }
    public DateTime Start { get; set; }
}

/// <summary>Every other line of a session's samples file. Short names keep the file small.</summary>
internal sealed class SampleLine
{
    [JsonPropertyName("t")] public DateTime T { get; set; }
    [JsonPropertyName("gpu")] public double? Gpu { get; set; }
    [JsonPropertyName("temp")] public double? Temp { get; set; }
    [JsonPropertyName("pw")] public double? Power { get; set; }
    [JsonPropertyName("clk")] public double? Clock { get; set; }
    [JsonPropertyName("vram")] public double? VramMb { get; set; }
    [JsonPropertyName("cpu")] public double? Cpu { get; set; }
    [JsonPropertyName("ram")] public double? RamMb { get; set; }
    [JsonPropertyName("g3d")] public double? Game3D { get; set; }
    [JsonPropertyName("fps")] public double? Fps { get; set; }

    public static SampleLine From(Sample s, double? game3D) => new()
    {
        T = s.Time, Gpu = R(s.Gpu), Temp = R(s.Temp), Power = R(s.Power), Clock = R(s.Clock),
        VramMb = R(s.VramMb, 0), Cpu = R(s.Cpu), RamMb = R(s.RamMb, 0), Game3D = R(game3D), Fps = R(s.Fps),
    };

    private static double? R(double? v, int digits = 1) => v is double d ? Math.Round(d, digits) : null;
}

/// <summary>One line of sessions.jsonl, written when a game closes.</summary>
internal sealed class SessionSummary
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Exe { get; set; }
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public double Seconds { get; set; }
    public int Samples { get; set; }
    public double? GpuAvg { get; set; }
    public double? GpuMax { get; set; }
    public double? TempAvg { get; set; }
    public double? TempMax { get; set; }
    public double? PowerAvg { get; set; }
    public double? PowerMax { get; set; }
    public double? ClockAvg { get; set; }
    public double? VramMaxMb { get; set; }
    public double? CpuAvg { get; set; }
    public double? CpuMax { get; set; }
    public double? RamMaxMb { get; set; }
    public double? Game3dAvg { get; set; }
    public double? FpsAvg { get; set; }
    public double? Fps1Low { get; set; }
    public string? SamplesFile { get; set; }

    /// <summary>A copy for the window, so the watcher thread can keep changing its own.</summary>
    public SessionSummary Copy() => (SessionSummary)MemberwiseClone();
}

/// <summary>games.json: the owner's corrections. Keys are lower-case exe paths.</summary>
internal sealed class GameSettings
{
    /// <summary>Exe path → the name to show.</summary>
    public Dictionary<string, string> Names { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Exe paths that are never games.</summary>
    public List<string> Ignore { get; set; } = [];
    /// <summary>Exe paths that are always games, even windowed or light on the GPU.</summary>
    public List<string> Always { get; set; } = [];
}

/// <summary>settings.json: the owner's choices from the menu.</summary>
internal sealed class AppSettings
{
    /// <summary>
    /// True: minimising or closing the window hides it to the system tray.
    /// False: minimising keeps it in the taskbar, and closing quits.
    /// </summary>
    public bool MinimiseToTray { get; set; }
}

internal sealed class WindowPlacement
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>Running averages and maximums for one session.</summary>
internal sealed class SessionStats
{
    private sealed class Metric
    {
        private double _sum;
        private int _n;
        public double? Max { get; private set; }
        public double? Avg => _n > 0 ? Math.Round(_sum / _n, 1) : null;

        public void Add(double? v)
        {
            if (v is not double x || !double.IsFinite(x)) return;
            _sum += x;
            _n++;
            Max = Max is double m ? Math.Max(m, x) : x;
        }
    }

    private readonly Metric _gpu = new(), _temp = new(), _power = new(), _clock = new(), _vram = new(),
        _cpu = new(), _ram = new(), _g3d = new(), _fps = new();

    /// <summary>Readings come once a second. A longer gap than this isn't play time: the PC slept, or the clock was changed.</summary>
    private const double MaxGapSeconds = 30;

    private DateTime? _first;
    private double _between;

    public int Count { get; private set; }
    public DateTime? Last { get; private set; }

    public void Add(SampleLine s)
    {
        _gpu.Add(s.Gpu); _temp.Add(s.Temp); _power.Add(s.Power); _clock.Add(s.Clock);
        _vram.Add(s.VramMb); _cpu.Add(s.Cpu); _ram.Add(s.RamMb); _g3d.Add(s.Game3D); _fps.Add(s.Fps);
        if (Last is DateTime previous) _between += Gap(previous, s.T);
        else _first = s.T;
        Count++;
        Last = s.T;
    }

    /// <summary>
    /// Seconds played between start and end: the gaps between readings, added up. Times are local
    /// clock times, so "end minus start" would be an hour out across a daylight-saving change and
    /// would count time the PC spent asleep. A gap that runs backwards or is too long counts as
    /// one second (one reading).
    /// </summary>
    public double PlayedSeconds(DateTime start, DateTime end) =>
        _first is DateTime first && Last is DateTime last ? Math.Round(Gap(start, first) + _between + Gap(last, end)) : 0;

    private static double Gap(DateTime from, DateTime to)
    {
        double seconds = (to - from).TotalSeconds;
        return seconds is >= 0 and <= MaxGapSeconds ? seconds : 1;
    }

    public SessionSummary ToSummary(SessionHeader h, DateTime end, string? file) => new()
    {
        Key = h.Key, Name = h.Name, Exe = h.Exe, Start = h.Start, End = end,
        Seconds = PlayedSeconds(h.Start, end), Samples = Count,
        GpuAvg = _gpu.Avg, GpuMax = _gpu.Max, TempAvg = _temp.Avg, TempMax = _temp.Max,
        PowerAvg = _power.Avg, PowerMax = _power.Max, ClockAvg = _clock.Avg, VramMaxMb = _vram.Max,
        CpuAvg = _cpu.Avg, CpuMax = _cpu.Max, RamMaxMb = _ram.Max, Game3dAvg = _g3d.Avg, FpsAvg = _fps.Avg, SamplesFile = file,
    };
}
