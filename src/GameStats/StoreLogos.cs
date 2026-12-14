using System.Drawing.Drawing2D;
using System.Text.RegularExpressions;
using System.Xml;

namespace GameStats;

/// <summary>
/// Logos for games installed by the Xbox app or the Microsoft Store. Their exe often has no icon;
/// instead the game ships tile images listed in its manifest: MicrosoftGame.config (Xbox games)
/// or appxmanifest.xml (Store apps), next to the exe.
/// <list type="bullet">
/// <item>Manifests are written by the game's installer, so they're untrusted: no DTDs, no external
/// references, a size cap, and an image path must stay inside the manifest's folder.</item>
/// <item>Only PNG or JPEG files under 8 MB are decoded, as data, and scaled to the icon size.</item>
/// </list>
/// </summary>
internal static partial class StoreLogos
{
    private static readonly string[] ManifestNames = ["MicrosoftGame.config", "appxmanifest.xml"];
    private const long MaxImageBytes = 8 * 1024 * 1024;

    /// <summary>Logo attributes, with the square size each one usually is, to prefer the biggest.</summary>
    private static readonly Dictionary<string, int> LogoSizes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Square480x480Logo"] = 480, ["OverrideSquare480x480Logo"] = 480,
        ["Square310x310Logo"] = 310,
        ["Square150x150Logo"] = 150, ["OverrideSquare150x150Logo"] = 150,
        ["StoreLogo"] = 100, ["OverrideStoreLogo"] = 100,
        ["Square71x71Logo"] = 71,
        ["Square44x44Logo"] = 44, ["OverrideSquare44x44Logo"] = 44,
    };

    [GeneratedRegex(@"\.(scale|targetsize)-(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex Qualifier();

    /// <summary>The biggest logo named by a manifest in the game's folders, and which manifest it came from.</summary>
    public static (Bitmap? Icon, string? Source) Find(string exePath, int size)
    {
        foreach (string dir in GameIcons.LauncherFolders(exePath))
            foreach (string name in ManifestNames)
            {
                string manifest = Path.Combine(dir, name);
                if (!File.Exists(manifest)) continue;
                foreach (string logo in Logos(Util.ReadSmall(manifest), Path.GetFileName(exePath)))
                    if (Load(dir, logo, size) is Bitmap bmp) return (bmp, name);
            }
        return (null, null);
    }

    /// <summary>
    /// The logo paths a manifest names, biggest first. An &lt;Executable&gt; entry's overrides for
    /// this exe come before the game's general ones of the same size.
    /// </summary>
    internal static List<string> Logos(string? xml, string exeName)
    {
        var found = new List<(string Path, int Size, bool Override)>();
        if (string.IsNullOrEmpty(xml)) return [];
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 1_000_000,
            IgnoreComments = true,
        };
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element) continue;
                string element = reader.LocalName;
                if (element == "Logo" && !reader.IsEmptyElement)
                {
                    // appxmanifest: <Properties><Logo>Images\StoreLogo.png</Logo>
                    string text = reader.ReadElementContentAsString().Trim();
                    if (text.Length > 0) found.Add((text, 50, false));
                    continue;
                }
                bool isExe = element == "Executable";
                if (isExe && !string.Equals(reader.GetAttribute("Name"), exeName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!isExe && element is not ("ShellVisuals" or "VisualElements" or "DefaultTile")) continue;
                while (reader.MoveToNextAttribute())
                    if (LogoSizes.TryGetValue(reader.LocalName, out int px) && reader.Value.Trim().Length > 0)
                        found.Add((reader.Value.Trim(), px, isExe));
                reader.MoveToElement();
            }
        }
        catch (XmlException) { }
        return found.OrderByDescending(f => f.Size).ThenByDescending(f => f.Override)
            .Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The full path of a logo named in a manifest, if it's a PNG or JPEG inside the manifest's
    /// folder. Store packages often hold only scaled copies (Logo.scale-200.png): the biggest is used.
    /// </summary>
    internal static string? Resolve(string dir, string relative)
    {
        if (relative.Length is 0 or > 260 || Path.IsPathRooted(relative) || relative.Contains("..", StringComparison.Ordinal) ||
            relative.Contains(':') || relative.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return null;
        string ext = Path.GetExtension(relative).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg")) return null;
        string full;
        try { full = Path.GetFullPath(Path.Combine(dir, relative.Replace('/', '\\'))); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
        if (!Util.IsUnder(full, dir)) return null;
        if (File.Exists(full)) return full;

        string? folder = Path.GetDirectoryName(full);
        if (folder is null || !Directory.Exists(folder)) return null;
        try
        {
            return Directory.EnumerateFiles(folder, Path.GetFileNameWithoutExtension(full) + ".*" + ext)
                .Take(64)
                .Select(f => (File: f, Match: Qualifier().Match(Path.GetFileName(f))))
                .Where(x => x.Match.Success && !Path.GetFileName(x.File).Contains("contrast", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => int.TryParse(x.Match.Groups[2].Value, out int n) ? n : 0)
                .Select(x => x.File)
                .FirstOrDefault();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// True if the data starts as a PNG or JPEG does. The file's name isn't proof: Windows picks
    /// its image reader from the data, and it has readers (metafiles, for one) that shouldn't be
    /// given an installer's file.
    /// </summary>
    internal static bool IsPngOrJpeg(ReadOnlySpan<byte> data) =>
        data.StartsWith<byte>([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) || data.StartsWith<byte>([0xFF, 0xD8, 0xFF]);

    private static Bitmap? Load(string dir, string relative, int size)
    {
        if (Resolve(dir, relative) is not string path) return null;
        try
        {
            if (new FileInfo(path).Length is 0 or > MaxImageBytes) return null;
            byte[] bytes = File.ReadAllBytes(path);
            if (!IsPngOrJpeg(bytes)) return null;
            using var ms = new MemoryStream(bytes);
            using var img = Image.FromStream(ms, useEmbeddedColorManagement: false, validateImageData: true);
            if (img.Width is < 16 or > 4096 || img.Height is < 16 or > 4096) return null;
            var bmp = new Bitmap(size, size);
            using var g = Graphics.FromImage(bmp);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(img, new Rectangle(0, 0, size, size));
            return bmp;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or
                                       System.Runtime.InteropServices.ExternalException)
        {
            return null;
        }
    }
}
