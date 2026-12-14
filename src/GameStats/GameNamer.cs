using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GameStats;

/// <summary>
/// Works out a game's name from its exe path: Steam, Epic and GOG install records first, then the
/// exe's own product name, then a tidied exe file name. Everything read here is untrusted text
/// (SECURITY-DESIGN.md 4): it is only compared and displayed, never used to open or run anything.
/// </summary>
internal sealed partial class GameNamer
{
    public sealed record LibraryGame(string Source, string Name, string Folder);

    private static readonly HashSet<string> GenericProductNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "unity player", "unreal engine", "unrealgame", "ue4game", "ue5game", "game", "launcher", "application",
        "microsoft® windows® operating system", "microsoft windows operating system", "directx", "vulkan",
    };

    /// <summary>Exe names that say nothing about which game it is (compared after tidying).</summary>
    private static readonly HashSet<string> GenericExeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "game", "gameclient", "game client", "client", "main", "app", "application", "launcher", "start", "play",
        "run", "engine", "player", "release", "bin", "program", "unknown game",
    };

    /// <summary>Folder names to skip when looking for the game's own folder.</summary>
    private static readonly HashSet<string> GenericFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "x64", "x86", "x86_64", "win64", "win32", "wingdk", "bin", "bin64", "bin32", "binaries", "binary", "live",
        "retail", "release", "shipping", "game", "games", "client", "app", "data", "build", "builds", "current",
        "launcher", "common", "steamapps", "program files", "program files (x86)", "windowsapps", "content",
        "engine", "exe", "executable", "dx11", "dx12", "vulkan", "pc", "windows", "windowsnoeditor",
    };

    public string Name(string? exePath, string processName)
    {
        if (exePath is not null)
        {
            foreach (var g in ListLibraries())
                if (Util.IsUnder(exePath, g.Folder)) return g.Name;
            if (Util.IsLocalPath(exePath) && FromVersionInfo(exePath) is string vi) return vi;
        }
        string fromExe = CleanExeName(exePath ?? processName);
        if (exePath is not null && GenericExeNames.Contains(fromExe) && FromFolders(exePath) is string folder) return folder;
        return fromExe;
    }

    /// <summary>
    /// For an exe with a generic name ("GameClient.exe"), the nearest parent folder that isn't
    /// generic itself: "…\Example Galaxy\Live\x64\GameClient.exe" gives "Example Galaxy".
    /// Stops at the drive root and never looks more than six folders up.
    /// </summary>
    public static string? FromFolders(string exePath)
    {
        try
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(exePath)) ?? "");
            for (int i = 0; i < 6 && dir?.Parent is not null; i++, dir = dir.Parent)
            {
                string name = dir.Name;
                if (GenericFolders.Contains(name) || name.Length < 2) continue;
                return Util.Clean(name.Replace('_', ' '));
            }
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException) { }
        return null;
    }

    /// <summary>Every game the Steam, Epic and GOG install records know about.</summary>
    public static List<LibraryGame> ListLibraries()
    {
        var list = new List<LibraryGame>();
        try { list.AddRange(Steam()); } catch (Exception e) when (IsReadError(e)) { }
        try { list.AddRange(Epic()); } catch (Exception e) when (IsReadError(e)) { }
        try { list.AddRange(Gog()); } catch (Exception e) when (IsReadError(e)) { }
        return list;
    }

    private static bool IsReadError(Exception e) =>
        e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or JsonException or NotSupportedException;

    // ---- Steam: libraryfolders.vdf lists the libraries, appmanifest_*.acf maps install folders to names.

    private static IEnumerable<LibraryGame> Steam()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        // Local drives only: a network path here would make the folder checks below contact that server.
        if (key?.GetValue("SteamPath") is not string steamPath || steamPath.Length > 260 || !Util.IsLocalPath(steamPath)) yield break;
        steamPath = Path.GetFullPath(steamPath);

        var libraries = new List<string> { steamPath };
        if (Util.ReadSmall(Path.Combine(steamPath, "steamapps", "libraryfolders.vdf")) is string vdf)
            foreach (var (k, v) in Vdf.Pairs(vdf))
                if (k.Equals("path", StringComparison.OrdinalIgnoreCase) && v.Length <= 260 && Util.IsLocalPath(v))
                    libraries.Add(Path.GetFullPath(v));

        foreach (string lib in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (string acf in Directory.EnumerateFiles(apps, "appmanifest_*.acf").Take(5000))
            {
                if (Util.ReadSmall(acf) is not string text) continue;
                string? name = Util.Clean(Vdf.First(text, "name"));
                string? dir = Vdf.First(text, "installdir");
                if (name is null || string.IsNullOrWhiteSpace(dir) || dir.Length > 200 || dir.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
                yield return new LibraryGame("Steam", name, Path.Combine(apps, "common", dir));
            }
        }
    }

    // ---- Epic: one JSON manifest per installed game.

    private static IEnumerable<LibraryGame> Epic()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(dir)) yield break;
        foreach (string item in Directory.EnumerateFiles(dir, "*.item").Take(5000))
        {
            if (Util.ReadSmall(item) is not string json) continue;
            string? name = null, location = null;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                if (doc.RootElement.TryGetProperty("DisplayName", out var n) && n.ValueKind == JsonValueKind.String) name = Util.Clean(n.GetString());
                if (doc.RootElement.TryGetProperty("InstallLocation", out var l) && l.ValueKind == JsonValueKind.String) location = l.GetString();
            }
            catch (JsonException) { continue; }
            if (name is null || location is null || location.Length > 260 || !Util.IsLocalPath(location)) continue;
            yield return new LibraryGame("Epic", name, location);
        }
    }

    // ---- GOG: one registry key per installed game.

    private static IEnumerable<LibraryGame> Gog()
    {
        using var games = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        if (games is null) yield break;
        foreach (string id in games.GetSubKeyNames().Take(5000))
        {
            using var k = games.OpenSubKey(id);
            string? name = Util.Clean(k?.GetValue("gameName") as string);
            string? path = k?.GetValue("path") as string;
            if (name is null || path is null || path.Length > 260 || !Util.IsLocalPath(path)) continue;
            yield return new LibraryGame("GOG", name, path);
        }
    }

    // ---- Fallbacks

    private static string? FromVersionInfo(string exePath)
    {
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(exePath);
            foreach (string? candidate in new[] { vi.ProductName, vi.FileDescription })
                if (Util.Clean(candidate) is string c && !GenericProductNames.Contains(c)) return c;
        }
        catch (Exception e) when (e is FileNotFoundException or IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    /// <summary>"FooGame-Win64-Shipping.exe" becomes "FooGame"; "my_game_dx12.exe" becomes "my game".</summary>
    public static string CleanExeName(string pathOrName)
    {
        string raw = Path.GetFileNameWithoutExtension(pathOrName);
        string name = raw;
        string previous;
        do { previous = name; name = BuildSuffix().Replace(name, ""); } while (name != previous);
        name = name.Replace('_', ' ');
        return Util.Clean(name) ?? Util.Clean(raw) ?? "Unknown game";
    }

    [GeneratedRegex(@"[-_ ](win64|wingdk|win32|x64|x86|dx11|dx12|d3d11|d3d12|vulkan|vk|shipping|release|retail)$", RegexOptions.IgnoreCase)]
    private static partial Regex BuildSuffix();
}

/// <summary>The minimal part of Valve's KeyValues text format needed here: "key" "value" pairs.</summary>
internal static partial class Vdf
{
    public static IEnumerable<(string Key, string Value)> Pairs(string text)
    {
        foreach (Match m in Pair().Matches(text))
            yield return (Unescape(m.Groups[1].Value), Unescape(m.Groups[2].Value));
    }

    public static string? First(string text, string key)
    {
        foreach (var (k, v) in Pairs(text))
            if (k.Equals(key, StringComparison.OrdinalIgnoreCase)) return v;
        return null;
    }

    private static string Unescape(string s)
    {
        if (!s.Contains('\\')) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length) { sb.Append(s[++i]); continue; }
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    [GeneratedRegex("\"((?:[^\"\\\\\\r\\n]|\\\\.){0,1024})\"[ \\t]+\"((?:[^\"\\\\\\r\\n]|\\\\.){0,1024})\"")]
    private static partial Regex Pair();
}
