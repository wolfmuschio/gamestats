using System.Drawing.Imaging;

namespace GameStats;

/// <summary>
/// "gamestats --preview &lt;folder&gt; [width] [height]": draws the live and idle views with made-up
/// data to PNG files, to check the layout without a game running.
/// </summary>
internal static class Preview
{
    public static int Run(string folder, int width, int height)
    {
        Directory.CreateDirectory(folder);
        var info = new StaticInfo("Example GPU", 360, 16303, 64700, true);
        DateTime now = Util.Now();

        var recent = Enumerable.Range(0, 120).Select(i =>
        {
            double wave = Math.Sin(i / 9.0);
            return new Sample(now.AddSeconds(i - 119), 94 + 4 * wave, 70 + 2 * Math.Sin(i / 30.0), 305 + 25 * wave,
                2715 + 40 * wave, 9300 + 150 * Math.Sin(i / 20.0), 31 + 9 * Math.Sin(i / 5.0), 21500 + 100 * wave,
                i % 37 == 20 ? 96 : 141 + 6 * Math.Sin(i / 7.0));
        }).ToArray();

        var last = new SessionSummary
        {
            Key = "a", Name = "Example Adventure", Start = now.AddHours(-26), End = now.AddHours(-24.4), Seconds = 5760,
            GpuAvg = 93, TempMax = 74, PowerAvg = 298, CpuAvg = 33, VramMaxMb = 10240, FpsAvg = 138.4, Fps1Low = 91.2,
        };
        var games = new List<GameTotal>
        {
            new("a", "Example Adventure", 45600, 14, now.AddHours(-24.4), new GameAverages(92, 301, 31, 70, 10100, 139, 93)),
            new("b", "Strategy Game With a Rather Long Name: Definitive Edition", 30000, 9, now.AddDays(-3),
                new GameAverages(61, 188, 47, 63, 7400, 58.6, 44)),
            new("c", "Racing Example", 7200, 3, now.AddDays(-12), new GameAverages(97, 342, 22, 76, 13900, 74, 61)),
            new("d", "Old Favourite", 1800, 1, now.AddDays(-40), new GameAverages(18, 72, 9, 45, 2100, null, null)),
        };
        var history = Enumerable.Range(0, 14).Select(i => new SessionSummary
        {
            Key = "a", Name = "Example Adventure", Start = now.AddHours(-26 - 30 * i), End = now.AddHours(-24.4 - 30 * i),
            Seconds = 5760 - 300 * (i % 4), GpuAvg = 90 + i % 5, PowerAvg = 290 + 3 * (i % 6), CpuAvg = 28 + i % 7,
            FpsAvg = i > 10 ? null : 136 + i % 6, Fps1Low = i > 10 ? null : 88 + i % 9, SamplesFile = "x.jsonl",
        }).ToList();
        history[0] = last;

        // A made-up 96-minute session: settling in, a heavy stretch, a loading screen, then steady play.
        var rnd = new Random(7);
        var samples = Enumerable.Range(0, 5760).Select(i =>
        {
            bool heavy = i is > 2400 and < 2700, loading = i is > 3800 and < 3860;
            double gpu = loading ? 20 : heavy ? 99 : 88 + 6 * Math.Sin(i / 300.0) + rnd.NextDouble() * 4;
            return new SampleLine
            {
                T = last.Start.AddSeconds(i), Gpu = gpu, Power = loading ? 90 : heavy ? 352 : 285 + 20 * Math.Sin(i / 300.0) + rnd.NextDouble() * 10,
                Temp = Math.Min(74, 45 + i / 40.0) - (loading ? 3 : 0), Cpu = (loading ? 70 : 28) + rnd.NextDouble() * 10,
                VramMb = 8200 + Math.Min(1800, i * 1.2), Fps = loading ? 30 + rnd.NextDouble() * 10 : heavy ? 96 + rnd.NextDouble() * 6 : 138 + rnd.NextDouble() * 8,
            };
        }).ToList();

        var live = new Snapshot(true, "Example Adventure", now.AddMinutes(-83), recent[^1], recent, info, last, games,
            new Usual(92, 71, 300, 2700, 30, 14, 140), "a", new FrameInfo(FrameStatus.Running, 94));
        var hot = live with
        {
            Latest = recent[^1] with { Temp = 84, VramMb = 15500 },
            GameName = "Strategy Game With a Rather Long Name: Definitive Edition",
            Frames = new FrameInfo(FrameStatus.NeedsPermission, null),
        };
        var idle = new Snapshot(false, null, null, recent[^1], [], info, last, games, null, null, new FrameInfo(FrameStatus.Ready, null),
            History: history, Always: [new GameRef("c", "Racing Example")]);
        var sessionView = new ViewState(Page.Session, "a", last, samples);

        Save(live, width, height, Path.Combine(folder, "live.png"));
        Save(hot, width, height, Path.Combine(folder, "live-warnings.png"));
        Save(idle, width, height, Path.Combine(folder, "idle.png"));
        Save(live, height, width, Path.Combine(folder, "live-landscape.png"));
        Save(idle, width, height, Path.Combine(folder, "game.png"), new ViewState(Page.Game, "a"));
        Save(idle, width, height, Path.Combine(folder, "game-scrolled.png"), new ViewState(Page.Game, "a", Scroll: 3));
        Save(idle, height, width, Path.Combine(folder, "game-scrolled-end.png"), new ViewState(Page.Game, "a", Scroll: 99));
        Save(idle, width, height, Path.Combine(folder, "session.png"), sessionView);
        Save(idle, width, height, Path.Combine(folder, "session-hover.png"), sessionView with { Hover = 0.27f });
        Save(idle, height, width, Path.Combine(folder, "session-landscape.png"), sessionView);
        Save(idle, width, height, Path.Combine(folder, "session-old.png"),
            new ViewState(Page.Session, "a", history[13], SamplesNote: "Detailed readings are kept for 180 days; this session's have been removed."));
        Save(idle, width, height, Path.Combine(folder, "compare.png"), new ViewState(Page.Compare));
        Save(idle, width, height, Path.Combine(folder, "compare-fps.png"), new ViewState(Page.Compare, Measure: Measure.Fps));
        Save(idle, height, width, Path.Combine(folder, "compare-landscape.png"), new ViewState(Page.Compare, Measure: Measure.Vram));
        Save(idle with { Notice = "games.json couldn't be read, so your renames and hidden programs aren't applied. " +
                                  "It was kept as games.json.bad: right-click, Open data folder." },
            width, height, Path.Combine(folder, "idle-notice.png"));
        Save(null, width, height, Path.Combine(folder, "start-failed.png"),
            problem: "gamestats couldn't start, so no games will be detected. The reason is in errors.log: right-click, Open data folder.");
        SaveDialog(1f, Path.Combine(folder, "rename-100.png"));
        SaveDialog(2f, Path.Combine(folder, "rename-200.png"));
        foreach (int size in new[] { 16, 32, 256 })
        {
            using var icon = AppIcon.Draw(size);
            icon.Save(Path.Combine(folder, $"icon-{size}.png"), ImageFormat.Png);
        }
        Console.WriteLine($"Wrote 21 previews to {folder}");
        return 0;
    }

    /// <summary>The rename dialog, with its font and sizes scaled up to stand in for display scaling.</summary>
    private static void SaveDialog(float scale, string path)
    {
        using var dialog = new RenameDialog("Strategy Game With a Rather Long Name: Definitive Edition");
        dialog.Font = new Font(dialog.Font.FontFamily, dialog.Font.Size * scale);
        dialog.Scale(new SizeF(scale, scale));
        _ = dialog.Handle;
        dialog.PerformLayout();
        using var bmp = new Bitmap(dialog.Width, dialog.Height);
        dialog.DrawToBitmap(bmp, new Rectangle(Point.Empty, dialog.Size));
        bmp.Save(path, ImageFormat.Png);

        // An unshown form draws without its controls, so also report whether every control fits.
        var client = dialog.ClientRectangle;
        foreach (var c in Descendants(dialog).Where(c => c is TextBox or Button))
        {
            var r = c.Bounds;
            for (var p = c.Parent; p is not null && p != dialog; p = p.Parent) r.Offset(p.Location);
            Console.WriteLine($"  {scale * 100:0}%  {c.GetType().Name,-8} {c.Text[..Math.Min(12, c.Text.Length)],-12} {r}  {(client.Contains(r) ? "fits" : "CUT OFF")} (client {client.Size})");
        }
    }

    private static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));

    /// <summary>A stand-in icon for one game; the others show letter tiles, as games without an icon do.</summary>
    private static readonly Bitmap SampleIcon = AppIcon.Draw(GameIcons.Size);

    private static void Save(Snapshot? s, int w, int h, string path, ViewState? view = null, string? problem = null)
    {
        using var bmp = new Bitmap(w, h);
        using (var g = Graphics.FromImage(bmp))
            MainForm.Render(g, new Size(w, h), s, view, key => key == "a" ? SampleIcon : null, problem);
        bmp.Save(path, ImageFormat.Png);
    }
}
