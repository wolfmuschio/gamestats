using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace GameStats;

/// <summary>
/// Each game's icon, read from its program file on disk, the way Explorer shows exe icons.
/// <list type="bullet">
/// <item>Nothing from the game runs: Windows reads the icon out of the file as data
/// (<see cref="Icon.ExtractIcon(string, int, int)"/>, which skips Explorer's add-ons).</item>
/// <item>The running game is never touched, only its file, so anti-cheat has nothing to see.</item>
/// <item>Only local fixed drives: a network path would mean network access (SECURITY-DESIGN.md 5).</item>
/// <item>If the game's exe has no icon, a launcher in its install folder is tried; otherwise the
/// window draws a letter tile.</item>
/// </list>
/// Icons are read on a background thread once per game per run, kept in memory, never saved.
/// </summary>
internal sealed partial class GameIcons : IDisposable
{
    public const int Size = 256;
    private const int MaxExesPerFolder = 40;

    private readonly Control _owner;
    private readonly Storage _st;
    private readonly Dictionary<string, Image?> _icons = new(StringComparer.OrdinalIgnoreCase); // window thread only
    private readonly BlockingCollection<string> _queue = [];
    private readonly Thread _thread;

    /// <summary>Exes that are never a game's launcher: installers, crash reporters, anti-cheat, helpers.</summary>
    [GeneratedRegex(@"(unins|setup|install|crash|report|redist|vc_?redist|dxsetup|directx|helper|easyanticheat|eac_|_be$|beservice|battleye|update|patch|cef|webhelper|overlay|uploader|benchmark|server|editor|prereq)",
        RegexOptions.IgnoreCase)]
    private static partial Regex NotALauncher();

    /// <summary>Folders that hold many games: the search for a launcher stops below them.</summary>
    private static readonly HashSet<string> LibraryFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "program files", "program files (x86)", "common", "steamapps", "steamlibrary", "games", "epic games",
        "gog galaxy", "gog games", "xboxgames", "windowsapps",
    };

    public GameIcons(Control owner, Storage st)
    {
        _owner = owner;
        _st = st;
        _thread = new Thread(Load) { IsBackground = true, Name = "gamestats icons" };
        _thread.SetApartmentState(ApartmentState.STA); // shell icon functions expect it
        _thread.Start();
    }

    /// <summary>The icon for a game key (its exe path), or null for a letter tile. Starts loading it the first time.</summary>
    public Image? Get(string key)
    {
        if (_icons.TryGetValue(key, out var icon)) return icon;
        _icons[key] = null; // loading; a letter tile until it arrives
        if (!_queue.IsAddingCompleted) _queue.Add(key);
        return null;
    }

    private void Load()
    {
        try
        {
            foreach (string key in _queue.GetConsumingEnumerable())
            {
                Bitmap? bmp = null;
                try { bmp = Find(key).Icon; }
                catch (Exception e) { _st.LogError(e); }
                if (bmp is null) continue;
                try
                {
                    _owner.BeginInvoke(() =>
                    {
                        if (_owner.IsDisposed) { bmp.Dispose(); return; }
                        _icons[key] = bmp;
                        _owner.Invalidate();
                    });
                }
                catch (InvalidOperationException) { bmp.Dispose(); } // window closing
            }
        }
        catch (ObjectDisposedException) { }
    }

    /// <summary>The game's own icon, else the first launcher's in its install folders, and which file it came from.</summary>
    internal static (Bitmap? Icon, string? Source) Find(string key)
    {
        if (!IsLocalExe(key)) return (null, null);
        if (Extract(key) is Bitmap own) return (own, "the game's exe");
        if (StoreLogos.Find(key, Size) is { Icon: Bitmap logo } store) return (logo, store.Source);
        foreach (string dir in LauncherFolders(key))
        {
            IEnumerable<string> exes;
            try { exes = Directory.EnumerateFiles(dir, "*.exe").Take(MaxExesPerFolder).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { continue; }
            foreach (string exe in exes.Where(e => !NotALauncher().IsMatch(Path.GetFileNameWithoutExtension(e)) &&
                                                   !string.Equals(e, key, StringComparison.OrdinalIgnoreCase))
                                       .OrderBy(e => e.Length))
                if (Extract(exe) is Bitmap launcher) return (launcher, Path.GetFileName(exe));
        }
        return (null, null);
    }

    private static Bitmap? Extract(string exe)
    {
        try
        {
            using var icon = Icon.ExtractIcon(exe, 0, Size);
            return icon?.ToBitmap();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
                                       System.ComponentModel.Win32Exception or ExternalException) { return null; }
    }

    /// <summary>A full path to an .exe on a local fixed drive. Not a network, device or relative path.</summary>
    internal static bool IsLocalExe(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 1024 || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\') return false;
        if (path.Contains("..", StringComparison.Ordinal) || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
        try { return new DriveInfo(path[..1]).DriveType == DriveType.Fixed; }
        catch (ArgumentException) { return false; }
    }

    /// <summary>
    /// Where to look for a launcher: the exe's folder and its parents, up to the game's install
    /// folder (the one just inside a library folder such as Steam's "common"), at most five levels.
    /// </summary>
    internal static List<string> LauncherFolders(string exePath)
    {
        var folders = new List<string>();
        string? dir = Path.GetDirectoryName(exePath);
        for (int level = 0; level < 5 && dir is not null; level++)
        {
            string? parent = Path.GetDirectoryName(dir);
            if (parent is null || LibraryFolders.Contains(Path.GetFileName(dir))) break; // a drive root or a library folder
            folders.Add(dir);
            if (LibraryFolders.Contains(Path.GetFileName(parent))) break; // dir is the game's install folder
            dir = parent;
        }
        return folders;
    }

    /// <summary>The letter for a game without an icon.</summary>
    internal static string Letter(string name) =>
        name.FirstOrDefault(char.IsLetterOrDigit) is char c and not '\0' ? char.ToUpperInvariant(c).ToString() : "?";

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(2));
        _queue.Dispose();
        foreach (var icon in _icons.Values) icon?.Dispose();
        _icons.Clear();
    }
}
