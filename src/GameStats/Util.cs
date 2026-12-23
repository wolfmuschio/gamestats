using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace GameStats;

internal static partial class Util
{
    public const int MaxName = 80;

    /// <summary>The version and the commit this copy was built from, for "--version" and bug reports.</summary>
    public static string AppVersion =>
        VersionText(typeof(Util).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    /// <summary>"0.1.0+(commit id)", as the build writes it, made readable. The commit is missing if git wasn't there.</summary>
    internal static string VersionText(string? informational)
    {
        string[] parts = (informational ?? "").Split('+', 2);
        if (parts[0].Length == 0) return "(unknown version)";
        return parts.Length == 2 && parts[1].Length >= 7 ? $"{parts[0]} (commit {parts[1][..7]})" : parts[0];
    }

    /// <summary>Now, to the second (keeps the files small and readable).</summary>
    public static DateTime Now()
    {
        DateTime n = DateTime.Now;
        return n.AddTicks(-(n.Ticks % TimeSpan.TicksPerSecond));
    }

    /// <summary>Makes untrusted text (manifests, registry, exe info) safe to show and store: no control characters, length-capped.</summary>
    public static string? Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var sb = new StringBuilder(Math.Min(s.Length, 256));
        foreach (char c in s)
        {
            if (sb.Length >= 256) break;
            sb.Append(char.IsControl(c) ? ' ' : c);
        }
        string r = Spaces().Replace(sb.ToString(), " ").Trim();
        if (r.Length > MaxName) r = r[..MaxName].TrimEnd();
        return r.Length == 0 ? null : r;
    }

    /// <summary>True if path is inside dir, after resolving "..". Bad paths are never inside anything.</summary>
    public static bool IsUnder(string path, string dir)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string d = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) + Path.DirectorySeparatorChar;
            return full.StartsWith(d, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// A full path on one of this PC's own drives ("C:\…", fixed or removable). Network shares,
    /// mapped network drives and device paths are refused, so that looking at a path read from a
    /// launcher's files or the registry can never contact another computer (SECURITY-DESIGN.md 4, 5).
    /// </summary>
    public static bool IsLocalPath(string? path)
    {
        if (path is null || path.Length is < 3 or > 1024) return false;
        if (!char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/')) return false;
        if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
        try { return new DriveInfo(path[..1]).DriveType is DriveType.Fixed or DriveType.Removable; }
        catch (ArgumentException) { return false; }
    }

    /// <summary>Reads a small text file, or null if it is missing, unreadable or larger than the cap.</summary>
    public static string? ReadSmall(string path, long maxBytes = 1024 * 1024)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length > maxBytes) return null;
            return File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static string Duration(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        if (t.TotalMinutes < 1) return "under a minute";
        if (t.TotalHours < 1) return $"{(int)t.TotalMinutes} min";
        return t.Minutes == 0 ? $"{(int)t.TotalHours} h" : $"{(int)t.TotalHours} h {t.Minutes} min";
    }

    public static string Elapsed(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

    public static string F(double? v, string format, string suffix = "") =>
        v is double d ? d.ToString(format, CultureInfo.CurrentCulture) + suffix : "—";

    public static string Gb(double? mb) =>
        mb is double d ? (d / 1024).ToString("0.0", CultureInfo.CurrentCulture) + " GB" : "—";

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
