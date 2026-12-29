using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameStats;

/// <summary>
/// Writes one game session: a header line, then one line of readings a second, each flushed as it
/// is written so a crash loses at most the current second. The summary is built as it goes.
/// </summary>
internal sealed partial class SessionRecorder : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly SessionStats _stats = new();
    private bool _closed;

    public SessionHeader Header { get; }
    public string FilePath { get; }

    /// <summary>Seconds played so far (see <see cref="SessionStats.PlayedSeconds"/>).</summary>
    public double Played(DateTime now) => _stats.PlayedSeconds(Header.Start, now);

    private SessionRecorder(SessionHeader header, string path, StreamWriter writer)
    {
        Header = header;
        FilePath = path;
        _writer = writer;
    }

    public static SessionRecorder Begin(Storage st, string key, string name, string? exe, DateTime start)
    {
        string slug = Slug().Replace(name, "");
        if (slug.Length > 40) slug = slug[..40];
        if (slug.Length == 0) slug = "game";
        string path = Path.Combine(st.SessionsDir, $"{start:yyyyMMdd-HHmmss}-{slug}.jsonl");
        for (int i = 2; File.Exists(path); i++)
            path = Path.Combine(st.SessionsDir, $"{start:yyyyMMdd-HHmmss}-{slug}-{i}.jsonl");

        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        var header = new SessionHeader { Version = SessionHeader.CurrentVersion, Key = key, Name = name, Exe = exe, Start = start };
        writer.WriteLine(JsonSerializer.Serialize(header, Storage.Json));
        return new SessionRecorder(header, path, writer);
    }

    public void Add(Sample s, double? game3D)
    {
        var line = SampleLine.From(s, game3D);
        _writer.WriteLine(JsonSerializer.Serialize(line, Storage.Json));
        _stats.Add(line);
    }

    /// <summary>Closes the session. Returns its summary, or null (and deletes the file) if it was too short to keep.</summary>
    public SessionSummary? Finish(DateTime end)
    {
        Dispose();
        if (_stats.PlayedSeconds(Header.Start, end) < Storage.MinSessionSeconds)
        {
            Storage.TryDelete(FilePath);
            return null;
        }
        return _stats.ToSummary(Header, end, Path.GetFileName(FilePath));
    }

    /// <summary>Not a game after all: close and delete everything recorded.</summary>
    public void Abandon()
    {
        Dispose();
        Storage.TryDelete(FilePath);
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _writer.Dispose();
    }

    [GeneratedRegex("[^A-Za-z0-9]+")]
    private static partial Regex Slug();
}
