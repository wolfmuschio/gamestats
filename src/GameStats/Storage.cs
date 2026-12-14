using System.Text;
using System.Text.Json;

namespace GameStats;

/// <summary>
/// The data folder:
///   sessions.jsonl      one summary per finished session (kept)
///   sessions\*.jsonl    one file of per-second readings per session (pruned after <see cref="KeepSamples"/>)
///   games.json          the owner's renames, ignores and "always a game" list
///   window.json         where the window was
///   settings.json       menu choices (minimise to tray or taskbar)
///   errors.log          problems, rate-limited and size-capped
/// </summary>
internal sealed class Storage
{
    public static readonly TimeSpan KeepSamples = TimeSpan.FromDays(180);
    public const int MinSessionSeconds = 60;
    private const int MaxLine = 64 * 1024;
    private const long MaxLog = 1024 * 1024;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        // games.json is edited by hand: forgive a trailing comma or a comment.
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    private static readonly JsonSerializerOptions JsonIndented = new(Json) { WriteIndented = true };

    private readonly object _logLock = new();
    private string? _lastError;
    private DateTime _lastErrorAt;

    public string Dir { get; }
    public string SessionsDir { get; }
    private string SummaryFile => Path.Combine(Dir, "sessions.jsonl");
    private string GamesFile => Path.Combine(Dir, "games.json");
    private string WindowFile => Path.Combine(Dir, "window.json");
    private string SettingsFile => Path.Combine(Dir, "settings.json");
    private string ErrorFile => Path.Combine(Dir, "errors.log");

    public Storage(string dir)
    {
        Dir = dir;
        SessionsDir = Path.Combine(dir, "sessions");
        Directory.CreateDirectory(SessionsDir);
    }

    // ---- Summaries

    public List<SessionSummary> LoadSummaries()
    {
        var list = new List<SessionSummary>();
        if (!File.Exists(SummaryFile)) return list;
        foreach (string line in File.ReadLines(SummaryFile))
        {
            if (line.Length == 0 || line.Length > MaxLine) continue;
            try
            {
                if (JsonSerializer.Deserialize<SessionSummary>(line, Json) is { Key.Length: > 0 } s)
                {
                    s.Name = Util.Clean(s.Name) ?? "Unknown game";
                    list.Add(s);
                }
            }
            catch (JsonException) { }
        }
        return list;
    }

    /// <summary>
    /// Adds one line to sessions.jsonl. If a crash or power cut left the file ending in half a line,
    /// a new line is started first, so only that one broken line is skipped when the file is read
    /// (and <see cref="RecoverOrphans"/> rebuilds its session from the readings).
    /// </summary>
    public void AppendSummary(SessionSummary s)
    {
        byte[] line = new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(s, Json) + "\n");
        using var f = new FileStream(SummaryFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        if (f.Length > 0)
        {
            f.Seek(-1, SeekOrigin.End);
            if (f.ReadByte() != '\n') f.WriteByte((byte)'\n');
        }
        f.Seek(0, SeekOrigin.End);
        f.Write(line);
        f.Flush(flushToDisk: true);
    }

    /// <summary>
    /// After a crash or power cut a samples file has no summary. Rebuild it from the readings, or
    /// delete the file if the session was too short to keep. Adds recovered summaries to the list.
    /// </summary>
    public void RecoverOrphans(List<SessionSummary> summaries)
    {
        var known = new HashSet<string>(summaries.Select(s => s.SamplesFile ?? ""), StringComparer.OrdinalIgnoreCase);
        foreach (string path in Directory.EnumerateFiles(SessionsDir, "*.jsonl"))
        {
            string file = Path.GetFileName(path);
            if (known.Contains(file)) continue;
            SessionHeader? header = null;
            var stats = new SessionStats();
            try
            {
                foreach (string line in File.ReadLines(path))
                {
                    if (line.Length == 0 || line.Length > MaxLine) continue;
                    try
                    {
                        if (header is null) { header = JsonSerializer.Deserialize<SessionHeader>(line, Json); continue; }
                        if (JsonSerializer.Deserialize<SampleLine>(line, Json) is { } s) stats.Add(s);
                    }
                    catch (JsonException) { }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LogError(e); continue; }

            if (header is { Key.Length: > 0 } && stats.Last is DateTime end && stats.PlayedSeconds(header.Start, end) >= MinSessionSeconds)
            {
                header.Name = Util.Clean(header.Name) ?? "Unknown game";
                var summary = stats.ToSummary(header, end, file);
                AppendSummary(summary);
                summaries.Add(summary);
            }
            else TryDelete(path);
        }
    }

    public void PruneSamples()
    {
        DateTime cutoff = DateTime.Now - KeepSamples;
        foreach (string path in Directory.EnumerateFiles(SessionsDir, "*.jsonl"))
            if (File.GetLastWriteTime(path) < cutoff) TryDelete(path);
    }

    /// <summary>At most this many readings are loaded for one session: over 27 hours at one a second.</summary>
    public const int MaxSamplesLoaded = 100_000;

    /// <summary>
    /// A past session's per-second readings, for its detail page. The file name comes from
    /// sessions.jsonl, which could have been edited, so it must be a bare name in the sessions folder.
    /// </summary>
    /// <returns>The readings, or null with a reason to show instead.</returns>
    public (List<SampleLine>? Samples, string? Note) LoadSamples(string? samplesFile)
    {
        if (string.IsNullOrEmpty(samplesFile) || samplesFile != Path.GetFileName(samplesFile) ||
            !samplesFile.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) ||
            samplesFile.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return (null, "This session has no detailed readings.");
        string path = Path.Combine(SessionsDir, samplesFile);
        if (!File.Exists(path))
            return (null, $"Detailed readings are kept for {KeepSamples.TotalDays:0} days; this session's have been removed.");

        var samples = new List<SampleLine>();
        bool first = true;
        try
        {
            foreach (string line in File.ReadLines(path))
            {
                if (first) { first = false; continue; } // the header
                if (line.Length == 0 || line.Length > MaxLine) continue;
                try
                {
                    if (JsonSerializer.Deserialize<SampleLine>(line, Json) is { } s && s.T != default) samples.Add(s);
                }
                catch (JsonException) { }
                if (samples.Count >= MaxSamplesLoaded) break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogError(e);
            return (null, "Couldn't read this session's readings.");
        }
        samples.Sort((a, b) => a.T.CompareTo(b.T));
        return samples.Count < 2 ? (null, "This session has too few readings to draw.") : (samples, null);
    }

    // ---- Small settings files

    /// <summary>
    /// Set by <see cref="LoadGames"/> when games.json exists but couldn't be used: what to tell the
    /// owner. The file is kept as games.json.bad, because the next change made in the window writes
    /// a new games.json.
    /// </summary>
    public string? GamesProblem { get; private set; }

    public GameSettings LoadGames()
    {
        GamesProblem = null;
        GameSettings? g = null;
        if (File.Exists(GamesFile))
        {
            try
            {
                if (Util.ReadSmall(GamesFile) is not string text) throw new IOException("games.json is unreadable or too large.");
                g = JsonSerializer.Deserialize<GameSettings>(text, Json);
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
                LogError(e);
                try { File.Copy(GamesFile, GamesFile + ".bad", overwrite: true); }
                catch (Exception c) when (c is IOException or UnauthorizedAccessException) { LogError(c); }
                GamesProblem = "games.json couldn't be read, so your renames and hidden programs aren't applied. " +
                               "It was kept as games.json.bad: right-click, Open data folder.";
            }
        }
        g ??= new GameSettings();

        // A hand-edited file can hold nulls where lists belong.
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (g.Names is not null)
            foreach (var (key, value) in g.Names)
                if (Util.Clean(value) is string clean) names[key.ToLowerInvariant()] = clean;
        g.Names = names;
        g.Ignore = Keys(g.Ignore);
        g.Always = Keys(g.Always);
        return g;

        static List<string> Keys(List<string>? list) =>
            (list ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.ToLowerInvariant()).Distinct().ToList();
    }

    public void SaveGames(GameSettings g) => WriteAtomic(GamesFile, JsonSerializer.Serialize(g, JsonIndented));

    public AppSettings LoadSettings() => Load<AppSettings>(SettingsFile) ?? new AppSettings();

    public void SaveSettings(AppSettings s) => WriteAtomic(SettingsFile, JsonSerializer.Serialize(s, JsonIndented));

    public WindowPlacement? LoadWindow() => Load<WindowPlacement>(WindowFile);

    public void SaveWindow(WindowPlacement w) => WriteAtomic(WindowFile, JsonSerializer.Serialize(w, JsonIndented));

    private T? Load<T>(string path) where T : class
    {
        if (Util.ReadSmall(path) is not string text) return null;
        try { return JsonSerializer.Deserialize<T>(text, Json); }
        catch (JsonException e) { LogError(e); return null; }
    }

    /// <summary>Write to a temporary file, then swap it in, so a crash never leaves half a file.</summary>
    private static void WriteAtomic(string path, string text)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        if (File.Exists(path)) File.Replace(tmp, path, null);
        else File.Move(tmp, path);
    }

    public static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ---- Errors

    public void LogError(Exception e)
    {
        lock (_logLock)
        {
            string key = e.GetType().Name + ": " + e.Message;
            if (key == _lastError && DateTime.Now - _lastErrorAt < TimeSpan.FromMinutes(10)) return;
            _lastError = key;
            _lastErrorAt = DateTime.Now;
            try
            {
                if (File.Exists(ErrorFile) && new FileInfo(ErrorFile).Length > MaxLog)
                    File.Move(ErrorFile, ErrorFile + ".old", overwrite: true);
                File.AppendAllText(ErrorFile, $"{DateTime.Now:s} {e}\n\n");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
