using System.Drawing.Drawing2D;

namespace GameStats;

/// <summary>What a drawing produced: where things were drawn (for clicks and menus) and how far the list can scroll.</summary>
internal sealed class RenderResult
{
    public List<HitArea> Hits { get; } = [];
    public int MaxScroll { get; set; }
}

/// <summary>The pages shown when no game is running: home, a game, a session, and the comparison.</summary>
internal sealed partial class MainForm
{
    private static readonly Color Track = Color.FromArgb(30, 34, 42);
    private static readonly Color Grid = Color.FromArgb(45, 50, 60);

    private sealed record Chart(string Label, Func<SampleLine, double?> Pick, Func<double, string> Format,
        double Lo, double Hi, string Summary, double? Ref = null, string? RefLabel = null, string? ScaleNote = null);

    // ---- Home

    private static void DrawHome(Graphics g, Snapshot s, ViewState v, RectangleF a, float u, RenderResult res)
    {
        float x = a.X, y = a.Y, w = a.Width;
        if (s.Notice is string notice) y += Para(g, notice, u * 0.55f, Amber, x, y, w) + u * 0.6f;
        y += Line(g, "No game running", u * 1.2f, Fg, x, y, w, bold: true);
        y += Line(g, "Stats appear here on their own when a game starts.", u * 0.6f, Dim, x, y, w);
        if (s.Games.Count > 0)
        {
            y += Line(g, "Click a game to see its sessions.", u * 0.6f, Dim, x, y, w);
            y += Line(g, "Right-click to rename it or hide it.", u * 0.6f, Dim, x, y, w);
        }
        y += u * 0.9f;

        float footer = u * 0.5f * 1.4f;
        float bottom = a.Bottom - footer - u * 0.4f;

        if (s.Last is { } last)
        {
            float p = u * 0.5f;
            bool hasFps = last.FpsAvg is not null;
            float cardH = p * 1.6f + u * (0.48f + 0.95f + 0.6f + 0.55f + 0.55f + (hasFps ? 0.55f : 0)) * 1.35f;
            var card = new RectangleF(x, y, w, cardH);
            using (var b = new SolidBrush(CardBg)) FillRounded(g, b, card, u * 0.35f);
            res.Hits.Add(new HitArea(card, last.Key, last.Name, HitKind.Session, last));
            float cy = y + p * 0.8f, cx = x + p, cw = w - 2 * p;
            Line(g, "›", u * 0.95f, Dim, cx, cy + u * 0.48f * 1.35f, cw, right: true);
            cy += Line(g, "LAST SESSION", u * 0.48f, Dim, cx, cy, cw);
            float isz = u * 0.95f * 1.35f;
            DrawIcon(g, last.Key, last.Name, new RectangleF(cx, cy, isz, isz));
            cy += Line(g, last.Name, u * 0.95f, Fg, cx + isz + u * 0.35f, cy, cw - u - isz - u * 0.35f, bold: true);
            cy += Line(g, $"{Day(last.Start)}  ·  {Util.Duration(last.Seconds)}", u * 0.6f, Dim, cx, cy, cw);
            if (hasFps)
                cy += Line(g, $"{Util.F(last.FpsAvg, "0", " fps")} avg" + (last.Fps1Low is double low ? $"  ·  1% low {low:0}" : ""),
                    u * 0.55f, Fg, cx, cy, cw);
            cy += Line(g, $"GPU {Util.F(last.GpuAvg, "0", "%")} avg  ·  {Util.F(last.TempMax, "0", "°C")} max  ·  {Util.F(last.PowerAvg, "0", " W")} avg",
                u * 0.55f, Fg, cx, cy, cw);
            Line(g, $"CPU {Util.F(last.CpuAvg, "0", "%")} avg  ·  graphics memory {Util.Gb(last.VramMaxMb)} max",
                u * 0.55f, Fg, cx, cy, cw);
            y += cardH + u * 0.9f;
        }

        if (s.Games.Count > 0 && y + u * 2 < bottom)
        {
            float lh = Line(g, "YOUR GAMES", u * 0.48f, Dim, x, y, w);
            if (s.Games.Count >= 2) Link(g, "Compare games  ›", u * 0.55f, x + w, y - u * 0.04f, res, HitKind.Compare, right: true);
            y += lh + u * 0.3f;
            float rowH = u * (0.8f + 0.5f) * 1.35f + u * 0.35f;
            var (first, count) = Window(s.Games.Count, bottom - y, rowH, u * 0.35f, u, v.Scroll, res);
            for (int i = first; i < first + count; i++)
            {
                var game = s.Games[i];
                res.Hits.Add(new HitArea(new RectangleF(x, y, w, rowH), game.Key, game.Name));
                float textH = u * (0.8f + 0.5f) * 1.35f, isz = u * 1.5f, tx = x + isz + u * 0.45f;
                DrawIcon(g, game.Key, game.Name, new RectangleF(x, y + (textH - isz) / 2, isz, isz));
                Line(g, Util.Duration(game.Seconds), u * 0.8f, Fg, x, y, w, right: true);
                y += Line(g, game.Name, u * 0.8f, Fg, tx, y, w * 0.68f - (tx - x));
                y += Line(g, $"{Sessions(game.Sessions)}  ·  last played {game.LastPlayed:d MMM}", u * 0.5f, Dim, tx, y, w - (tx - x));
                y += u * 0.35f;
            }
            More(g, first, count, s.Games.Count, u, x, y, w);
        }

        string gpu = s.Info.GpuName ?? "No NVIDIA GPU found";
        string detect = !s.Info.GpuCountersOk ? "GPU counters unavailable: games can't be detected"
            : s.Frames?.Status == FrameStatus.Ready ? "Frame rate: on"
            : "Frame rate: " + FrameStatusText(s.Frames?.Status);
        Line(g, $"{gpu}  ·  {detect}", u * 0.5f, Dim, x, a.Bottom - footer, w);
    }

    // ---- One game: its averages and sessions

    private static void DrawGame(Graphics g, Snapshot s, ViewState v, RectangleF a, float u, RenderResult res)
    {
        float x = a.X, y = BackLink(g, a.X, a.Y, u, res), w = a.Width;
        var game = s.Games.FirstOrDefault(t => Same(t.Key, v.GameKey));
        if (game is null)
        {
            Line(g, "This game is hidden or has no sessions.", u * 0.6f, Dim, x, y, w);
            return;
        }
        float isz = u * 1.2f * 1.35f;
        DrawIcon(g, game.Key, game.Name, new RectangleF(x, y, isz, isz));
        y += Line(g, game.Name, u * 1.2f, Fg, x + isz + u * 0.4f, y, w - isz - u * 0.4f, bold: true);
        y += Line(g, $"{Sessions(game.Sessions)}  ·  {Util.Duration(game.Seconds)} played  ·  last {Day(game.LastPlayed)}",
            u * 0.55f, Dim, x, y, w);
        if (s.Always?.Any(r => Same(r.Key, game.Key)) == true) y += Line(g, "Always counted as a game", u * 0.5f, Dim, x, y, w);
        y += u * 0.6f;

        // Averages, as a 3 × 2 grid of figures.
        var avg = game.Avg ?? new GameAverages(null, null, null, null, null, null, null);
        (string Label, string Value)[] figures =
        [
            ("Frame rate", Util.F(avg.Fps, "0", " fps")), ("1% low", Util.F(avg.Fps1Low, "0", " fps")),
            ("GPU load", Util.F(avg.Gpu, "0", "%")), ("GPU power", Util.F(avg.Power, "0", " W")),
            ("CPU", Util.F(avg.Cpu, "0", "%")), ("Graphics memory", Util.Gb(avg.VramPeakMb)),
        ];
        float pad = u * 0.5f, cellH = u * (0.45f + 0.85f) * 1.35f + u * 0.25f;
        float cardH = pad * 1.6f + u * 0.48f * 1.35f + u * 0.2f + 2 * cellH;
        using (var b = new SolidBrush(CardBg)) FillRounded(g, b, new RectangleF(x, y, w, cardH), u * 0.35f);
        float cx = x + pad, cy = y + pad * 0.8f, cw = (w - 2 * pad) / 3;
        cy += Line(g, "AVERAGE SESSION, WEIGHTED BY TIME PLAYED", u * 0.48f, Dim, cx, cy, w - 2 * pad) + u * 0.2f;
        for (int i = 0; i < figures.Length; i++)
        {
            float fx = cx + (i % 3) * cw, fy = cy + (i / 3) * cellH;
            fy += Line(g, figures[i].Label, u * 0.45f, Dim, fx, fy, cw - u * 0.2f);
            Line(g, figures[i].Value, u * 0.85f, Fg, fx, fy, cw - u * 0.2f, bold: true);
        }
        y += cardH + u * 0.8f;

        // Its sessions, newest first.
        var sessions = (s.History ?? []).Where(h => Same(h.Key, game.Key)).ToList();
        y += Line(g, "SESSIONS", u * 0.48f, Dim, x, y, w) + u * 0.3f;
        float rowH = u * (0.7f + 0.5f) * 1.35f + u * 0.35f;
        var (first, count) = Window(sessions.Count, a.Bottom - y, rowH, u * 0.35f, u, v.Scroll, res);
        for (int i = first; i < first + count; i++)
        {
            var ses = sessions[i];
            res.Hits.Add(new HitArea(new RectangleF(x, y, w, rowH), game.Key, game.Name, HitKind.Session, ses));
            Line(g, Util.Duration(ses.Seconds), u * 0.7f, Fg, x, y, w, right: true);
            y += Line(g, Day(ses.Start), u * 0.7f, Fg, x, y, w * 0.7f);
            y += Line(g, Join(
                ses.FpsAvg is double f ? $"{f:0} fps" : null, ses.Fps1Low is double l ? $"1% low {l:0}" : null,
                ses.GpuAvg is double gp ? $"GPU {gp:0}%" : null, ses.PowerAvg is double pw ? $"{pw:0} W" : null,
                ses.CpuAvg is double c ? $"CPU {c:0}%" : null) ?? "", u * 0.5f, Dim, x, y, w);
            y += u * 0.35f;
        }
        More(g, first, count, sessions.Count, u, x, y, w);
    }

    // ---- One session: its readings over time

    private static void DrawSession(Graphics g, Snapshot s, ViewState v, RectangleF a, float u, RenderResult res)
    {
        var ses = v.Session!;
        string name = s.Games.FirstOrDefault(t => Same(t.Key, ses.Key))?.Name ?? ses.Name;
        float x = a.X, y = BackLink(g, a.X, a.Y, u, res), w = a.Width;
        float isz = u * 1.1f * 1.35f;
        DrawIcon(g, ses.Key, name, new RectangleF(x, y, isz, isz));
        y += Line(g, name, u * 1.1f, Fg, x + isz + u * 0.4f, y, w - isz - u * 0.4f, bold: true);
        y += Line(g, $"{Day(ses.Start)} to {ses.End:HH:mm}  ·  {Util.Duration(ses.Seconds)}", u * 0.6f, Dim, x, y, w);
        y += u * 0.5f;

        if (v.Samples is not { Count: >= 2 } samples)
        {
            y += Line(g, v.SamplesNote ?? "Loading…", u * 0.6f, Dim, x, y, w) + u * 0.4f;
            if (ses.FpsAvg is double f)
                y += Line(g, $"Frame rate {f:0} fps avg" + (ses.Fps1Low is double l ? $"  ·  1% low {l:0}" : ""), u * 0.55f, Fg, x, y, w);
            y += Line(g, $"GPU {Util.F(ses.GpuAvg, "0", "%")} avg  ·  {Util.F(ses.PowerAvg, "0", " W")} avg  ·  {Util.F(ses.TempMax, "0", "°C")} max",
                u * 0.55f, Fg, x, y, w);
            Line(g, $"CPU {Util.F(ses.CpuAvg, "0", "%")} avg  ·  graphics memory {Util.Gb(ses.VramMaxMb)} max", u * 0.55f, Fg, x, y, w);
            return;
        }

        var charts = Charts(s.Info, ses, samples);
        int cols = a.Width > a.Height * 1.1f ? 2 : 1;
        int rows = (charts.Count + cols - 1) / cols;
        float axisH = u * 0.45f * 1.35f + u * 0.2f, gap = u * 0.55f, colGap = u * 0.9f;
        float cw = (w - colGap * (cols - 1)) / cols;
        float ch = (a.Bottom - y - axisH - gap * (rows - 1)) / rows;
        if (ch < u * 1.5f) { Line(g, "Make the window taller to see the charts.", u * 0.55f, Dim, x, y, w); return; }

        for (int i = 0; i < charts.Count; i++)
        {
            var r = new RectangleF(x + (i % cols) * (cw + colGap), y + (i / cols) * (ch + gap), cw, ch);
            DrawChart(g, charts[i], r, samples, v.Hover, u, res);
        }
        // One time axis under each column: all the charts share it.
        float ay = y + rows * ch + (rows - 1) * gap + u * 0.15f;
        DateTime t0 = samples[0].T, t1 = samples[^1].T;
        for (int c = 0; c < cols; c++)
        {
            float cx = x + c * (cw + colGap);
            Line(g, $"{t0:HH:mm}", u * 0.45f, Dim, cx, ay, cw / 3);
            Line(g, $"{t0 + (t1 - t0) / 2:HH:mm}", u * 0.45f, Dim, cx + cw / 3, ay, cw / 3, center: true);
            Line(g, $"{t1:HH:mm}", u * 0.45f, Dim, cx + 2 * cw / 3, ay, cw / 3, right: true);
        }
    }

    private static List<Chart> Charts(StaticInfo info, SessionSummary ses, IReadOnlyList<SampleLine> samples)
    {
        (double Avg, double Max)? Stats(Func<SampleLine, double?> pick)
        {
            var vals = samples.Select(pick).OfType<double>().ToList();
            return vals.Count == 0 ? null : (vals.Average(), vals.Max());
        }
        string Summary((double Avg, double Max)? st, Func<double, string> f) =>
            st is { } t ? $"avg {f(t.Avg)}  ·  max {f(t.Max)}" : "no readings";

        static string Pct(double d) => $"{d:0}%";
        var charts = new List<Chart>();

        var fps = Stats(x => x.Fps);
        double fpsAvg = ses.FpsAvg ?? fps?.Avg ?? 0;
        charts.Add(new Chart("Frame rate", x => x.Fps, d => $"{d:0} fps", 0, NiceMax((fps?.Max ?? 60) * 1.1),
            fps is null ? "no readings" : $"avg {fpsAvg:0} fps" + (ses.Fps1Low is double l ? $"  ·  1% low {l:0}" : ""),
            ses.Fps1Low, ses.Fps1Low is double low ? $"1% low {low:0}" : null));

        charts.Add(new Chart("GPU load", x => x.Gpu, Pct, 0, 100, Summary(Stats(x => x.Gpu), Pct)));

        var pw = Stats(x => x.Power);
        charts.Add(new Chart("GPU power", x => x.Power, d => $"{d:0} W", 0, info.PowerLimitW ?? NiceMax((pw?.Max ?? 100) * 1.1),
            Summary(pw, d => $"{d:0} W"), ScaleNote: info.PowerLimitW is not null ? "the card's limit" : null));

        var temps = samples.Select(x => x.Temp).OfType<double>().ToList();
        double tLo = temps.Count > 0 ? Math.Min(30, Math.Floor((temps.Min() - 5) / 10) * 10) : 30;
        double tHi = temps.Count > 0 ? Math.Max(90, Math.Ceiling((temps.Max() + 5) / 10) * 10) : 90;
        charts.Add(new Chart("GPU temperature", x => x.Temp, d => $"{d:0}°C", tLo, tHi, Summary(Stats(x => x.Temp), d => $"{d:0}°C")));

        charts.Add(new Chart("CPU", x => x.Cpu, Pct, 0, 100, Summary(Stats(x => x.Cpu), Pct)));

        var vram = Stats(x => x.VramMb);
        charts.Add(new Chart("Graphics memory", x => x.VramMb, d => Util.Gb(d), 0, info.VramTotalMb ?? NiceMax((vram?.Max ?? 1000) * 1.1),
            Summary(vram, d => Util.Gb(d))));
        return charts;
    }

    /// <summary>
    /// One measure over the session: a line of each moment's average, inside a faint band from its
    /// lowest to highest reading (a long session has more seconds than the chart has pixels).
    /// </summary>
    private static void DrawChart(Graphics g, Chart c, RectangleF r, IReadOnlyList<SampleLine> samples, float? hover, float u, RenderResult res)
    {
        float headH = u * 0.48f * 1.35f + u * 0.2f;
        var plot = new RectangleF(r.X, r.Y + headH, r.Width, r.Height - headH);
        if (plot.Height < u * 0.5f) return;
        res.Hits.Add(new HitArea(plot, "", "", HitKind.Plot));

        DateTime t0 = samples[0].T;
        double span = Math.Max(1, (samples[^1].T - t0).TotalSeconds);
        double lo = c.Lo, hi = c.Hi <= c.Lo ? c.Lo + 1 : c.Hi;
        float Y(double val) => plot.Bottom - (float)((Math.Clamp(val, lo, hi) - lo) / (hi - lo)) * plot.Height;

        int buckets = Math.Max(2, (int)(plot.Width / Math.Max(2f, u * 0.08f)));
        var sum = new double[buckets];
        var n = new int[buckets];
        var min = new double[buckets];
        var max = new double[buckets];
        foreach (var smp in samples)
        {
            if (c.Pick(smp) is not double val || !double.IsFinite(val)) continue;
            int b = Math.Clamp((int)Math.Round((smp.T - t0).TotalSeconds / span * (buckets - 1)), 0, buckets - 1);
            if (n[b] == 0) { min[b] = val; max[b] = val; }
            else { min[b] = Math.Min(min[b], val); max[b] = Math.Max(max[b], val); }
            sum[b] += val;
            n[b]++;
        }
        float X(int b) => plot.X + b * plot.Width / (buckets - 1);

        using (var grid = new Pen(Grid, Math.Max(1f, u * 0.03f)))
        {
            g.DrawLine(grid, plot.Left, plot.Bottom, plot.Right, plot.Bottom);
            g.DrawLine(grid, plot.Left, plot.Top, plot.Right, plot.Top);
        }

        // Runs of time with readings: a gap (no readings) breaks the line rather than bridging it.
        using var band = new SolidBrush(Color.FromArgb(55, Accent));
        using var pen = new Pen(Accent, Math.Max(1.5f, u * 0.045f)) { LineJoin = LineJoin.Round };
        int i = 0;
        while (i < buckets)
        {
            if (n[i] == 0) { i++; continue; }
            int j = i;
            while (j + 1 < buckets && n[j + 1] > 0) j++;
            if (j == i)
            {
                float d = Math.Max(3f, u * 0.08f);
                using var point = new SolidBrush(Accent);
                g.FillEllipse(point, X(i) - d / 2, Y(sum[i] / n[i]) - d / 2, d, d);
            }
            else
            {
                var top = Enumerable.Range(i, j - i + 1).Select(b => new PointF(X(b), Y(max[b])));
                var bottom = Enumerable.Range(i, j - i + 1).Reverse().Select(b => new PointF(X(b), Y(min[b])));
                g.FillPolygon(band, top.Concat(bottom).ToArray());
                g.DrawLines(pen, Enumerable.Range(i, j - i + 1).Select(b => new PointF(X(b), Y(sum[b] / n[b]))).ToArray());
            }
            i = j + 1;
        }

        if (c.Ref is double rv && rv > lo && rv < hi * 1.001)
        {
            using var dash = new Pen(Dim, Math.Max(1f, u * 0.03f)) { DashStyle = DashStyle.Dash };
            float ry = Y(rv);
            g.DrawLine(dash, plot.Left, ry, plot.Right, ry);
            if (c.RefLabel is string label)
                Line(g, label, u * 0.4f, Dim, plot.X, ry - u * 0.4f * 1.35f - u * 0.02f, plot.Width, right: true);
        }

        string right = c.Summary;
        bool hovering = false;
        if (hover is float f && f >= 0 && f <= 1)
        {
            hovering = true;
            float hx = plot.X + f * plot.Width;
            using (var cross = new Pen(Color.FromArgb(150, Fg), Math.Max(1f, u * 0.03f)))
                g.DrawLine(cross, hx, plot.Top, hx, plot.Bottom);
            var at = Nearest(samples, t0.AddSeconds(f * span));
            if (c.Pick(at) is double val)
            {
                right = $"{at.T:HH:mm:ss}  ·  {c.Format(val)}";
                float d = Math.Max(8f, u * 0.2f);
                using (var ring = new SolidBrush(Bg)) g.FillEllipse(ring, hx - d / 2 - 2, Y(val) - d / 2 - 2, d + 4, d + 4);
                using (var dot = new SolidBrush(Accent)) g.FillEllipse(dot, hx - d / 2, Y(val) - d / 2, d, d);
            }
            else right = $"{at.T:HH:mm:ss}  ·  no reading";
        }
        // Header: the measure and its scale on the left; its summary, or the hovered reading, on the right.
        float rightW = Math.Min(r.Width * 0.6f, TextWidth(g, right, u * 0.48f, false) + 4);
        Line(g, right, u * 0.48f, hovering ? Fg : Dim, r.Right - rightW, r.Y, rightW, right: true);
        string title = c.Label.ToUpperInvariant();
        float leftW = r.Width - rightW - u * 0.5f, labelW = Math.Min(leftW, TextWidth(g, title, u * 0.48f, false) + 2);
        Line(g, title, u * 0.48f, Dim, r.X, r.Y, labelW);
        string scale = (lo == 0 ? "0" : c.Format(lo)) + "\u2013" + c.Format(hi) + (c.ScaleNote is string note ? $", {note}" : "");
        if (leftW - labelW > u * 1.5f)
            Line(g, scale, u * 0.4f, Dim, r.X + labelW + u * 0.35f, r.Y + u * 0.07f, leftW - labelW - u * 0.35f);
    }

    private static SampleLine Nearest(IReadOnlyList<SampleLine> samples, DateTime t)
    {
        int lo = 0, hi = samples.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (samples[mid].T < t) lo = mid + 1; else hi = mid;
        }
        if (lo > 0 && (t - samples[lo - 1].T) < (samples[lo].T - t)) lo--;
        return samples[lo];
    }

    // ---- Compare games

    private static readonly (Measure Measure, string Label)[] Measures =
        [(Measure.Power, "Power"), (Measure.Gpu, "GPU"), (Measure.Cpu, "CPU"), (Measure.Vram, "Video memory"), (Measure.Fps, "FPS")];

    internal static double? ValueOf(GameAverages? avg, Measure m) => avg is null ? null : m switch
    {
        Measure.Power => avg.Power,
        Measure.Gpu => avg.Gpu,
        Measure.Cpu => avg.Cpu,
        Measure.Vram => avg.VramPeakMb,
        Measure.Fps => avg.Fps,
        _ => null,
    };

    private static void DrawCompare(Graphics g, Snapshot s, ViewState v, RectangleF a, float u, RenderResult res)
    {
        float x = a.X, y = BackLink(g, a.X, a.Y, u, res), w = a.Width;
        y += Line(g, "Compare games", u * 1.2f, Fg, x, y, w, bold: true);
        y += Line(g, "Averages over every session, weighted by time played.", u * 0.55f, Dim, x, y, w);
        y += Line(g, "A game's settings matter as much as the game itself.", u * 0.55f, Dim, x, y, w);
        y += u * 0.6f;

        // "Compare by" choices, wrapping if the window is narrow.
        float tabPx = u * 0.62f, tabH = tabPx * 1.35f, tx = x;
        foreach (var (m, label) in Measures)
        {
            bool selected = m == v.Measure;
            float tw = TextWidth(g, label, tabPx, selected);
            if (tx > x && tx + tw > x + w) { tx = x; y += tabH + u * 0.55f; }
            Line(g, label, tabPx, selected ? Fg : Dim, tx, y, tw + 2, bold: selected);
            if (selected)
                using (var b = new SolidBrush(Accent)) g.FillRectangle(b, tx, y + tabH + u * 0.06f, tw, Math.Max(2f, u * 0.06f));
            res.Hits.Add(new HitArea(new RectangleF(tx - u * 0.25f, y - u * 0.2f, tw + u * 0.5f, tabH + u * 0.45f), "", "", HitKind.Measure, Measure: m));
            tx += tw + u * 0.9f;
        }
        y += tabH + u * 0.6f;

        var rows = s.Games.Select(t => (Game: t, Value: ValueOf(t.Avg, v.Measure)))
            .OrderByDescending(r => r.Value.HasValue).ThenByDescending(r => r.Value ?? 0).ToList();
        double dataMax = rows.Max(r => r.Value) ?? 1;
        static string Watts(double d) => $"{d:0} W";
        static string Percent(double d) => $"{d:0}%";
        static string Gb(double d) => Util.Gb(d);
        static string Fps(double d) => $"{d:0} fps";
        (double scale, bool isLimit, string caption, Func<double, string> fmt) = v.Measure switch
        {
            Measure.Power when s.Info.PowerLimitW is double lim =>
                (lim, true, $"Average GPU power. A full bar is the card's {lim:0} W limit.", (Func<double, string>)Watts),
            Measure.Power => (NiceMax(dataMax), false, "Average GPU power.", (Func<double, string>)Watts),
            Measure.Gpu => (100, true, "Average GPU load.", (Func<double, string>)Percent),
            Measure.Cpu => (100, true, "Average CPU use, across all cores.", (Func<double, string>)Percent),
            Measure.Vram when s.Info.VramTotalMb is double total =>
                (total, true, $"Typical peak graphics memory, of the card's {Util.Gb(total)}.", (Func<double, string>)Gb),
            Measure.Vram => (NiceMax(dataMax), false, "Typical peak graphics memory.", (Func<double, string>)Gb),
            _ => (NiceMax(dataMax * 1.05), false, "Average frame rate. The white tick marks the 1% low.", (Func<double, string>)Fps),
        };
        y += Line(g, caption, u * 0.5f, Dim, x, y, w) + u * 0.45f;

        float nameH = u * 0.75f * 1.35f, barH = Math.Max(4f, u * 0.3f), subH = u * 0.45f * 1.35f;
        float rowH = nameH + u * 0.12f + barH + u * 0.1f + subH + u * 0.5f;
        var (first, count) = Window(rows.Count, a.Bottom - y, rowH, u * 0.5f, u, v.Scroll, res);
        for (int i = first; i < first + count; i++)
        {
            var (game, value) = rows[i];
            float ry = y, isz = nameH + u * 0.12f + barH, ix = x + isz + u * 0.4f, iw = w - (ix - x);
            DrawIcon(g, game.Key, game.Name, new RectangleF(x, ry, isz, isz));
            res.Hits.Add(new HitArea(new RectangleF(x, ry, w, rowH - u * 0.25f), game.Key, game.Name));
            Line(g, value is double val ? fmt(val) : "—", u * 0.75f, value is null ? Dim : Fg, x, ry, w, bold: true, right: true);
            Line(g, game.Name, u * 0.75f, Fg, ix, ry, iw * 0.72f);
            ry += nameH + u * 0.12f;

            float radius = Math.Min(barH / 2, Math.Max(2f, u * 0.08f));
            if (isLimit) using (var tb = new SolidBrush(Track)) FillRounded(g, tb, new RectangleF(ix, ry, iw, barH), radius);
            if (value is double vv && vv > 0)
            {
                float bw = Math.Max(radius * 2, (float)Math.Min(1, vv / scale) * iw);
                using var fill = new SolidBrush(Accent);
                FillRounded(g, fill, new RectangleF(ix, ry, bw, barH), radius);
                if (v.Measure == Measure.Fps && game.Avg?.Fps1Low is double low && low > 0)
                {
                    float lx = ix + (float)Math.Min(1, low / scale) * iw;
                    using var tick = new SolidBrush(Fg);
                    g.FillRectangle(tick, lx - Math.Max(1f, u * 0.03f), ry - u * 0.08f, Math.Max(2f, u * 0.06f), barH + u * 0.16f);
                }
            }
            ry += barH + u * 0.1f;
            string sub = $"{Util.Duration(game.Seconds)} played  ·  {Sessions(game.Sessions)}";
            if (value is null) sub += v.Measure == Measure.Fps ? "  ·  no frame-rate readings yet" : "  ·  no readings";
            else if (v.Measure == Measure.Fps && game.Avg?.Fps1Low is double l1) sub += $"  ·  1% low {l1:0}";
            Line(g, sub, u * 0.45f, Dim, ix, ry, iw);
            y += rowH;
        }
        More(g, first, count, rows.Count, u, x, y, w);
    }

    // ---- Helpers

    private static readonly Color IconTile = Color.FromArgb(40, 45, 56);

    /// <summary>Set by <see cref="Render"/> for the drawing in progress: a game key to its icon, if loaded.</summary>
    [ThreadStatic] private static Func<string, Image?>? _iconLookup;

    /// <summary>A game's icon, or a tile with its first letter while it loads or if it has none.</summary>
    private static void DrawIcon(Graphics g, string key, string name, RectangleF r)
    {
        if (key.Length > 0 && _iconLookup?.Invoke(key) is Image img)
        {
            var (mode, offset) = (g.InterpolationMode, g.PixelOffsetMode);
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(img, r);
            (g.InterpolationMode, g.PixelOffsetMode) = (mode, offset);
            return;
        }
        using (var b = new SolidBrush(IconTile)) FillRounded(g, b, r, r.Width * 0.22f);
        using var font = new Font("Segoe UI", r.Height * 0.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        TextRenderer.DrawText(g, GameIcons.Letter(name), font, Rectangle.Round(r), Dim,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }

    private static float BackLink(Graphics g, float x, float y, float u, RenderResult res)
    {
        float h = Link(g, "‹  Back", u * 0.6f, x, y, res, HitKind.Back);
        return y + h + u * 0.45f;
    }

    /// <summary>Draws clickable text (x is its right edge when right-aligned). Returns its line height.</summary>
    private static float Link(Graphics g, string text, float px, float x, float y, RenderResult res, HitKind kind, bool right = false)
    {
        float tw = TextWidth(g, text, px, false) + 2;
        float left = right ? x - tw : x;
        float h = Line(g, text, px, Accent, left, y, tw);
        float slop = px * 0.5f;
        res.Hits.Add(new HitArea(new RectangleF(left - slop, y - slop, tw + 2 * slop, h + 2 * slop), "", "", kind));
        return h;
    }

    /// <summary>
    /// Which rows of a list to draw, given the room for it and the scroll position. Each row is
    /// <paramref name="rowH"/> tall including the <paramref name="gap"/> below it, which the last row doesn't need.
    /// A list that doesn't fit gives up only the height of the "scroll for more" line (<paramref name="moreH"/>).
    /// </summary>
    internal static (int First, int Count) ListWindow(int total, float room, float rowH, float gap, float moreH,
        int scroll, out int maxScroll)
    {
        int Fit(float space) => rowH > 0 ? Math.Max(1, (int)((space + gap) / rowH + 0.001f)) : 1;
        int fit = Fit(room);
        if (total <= fit) { maxScroll = 0; return (0, total); }
        fit = Fit(room - moreH);
        maxScroll = total - fit;
        return (Math.Clamp(scroll, 0, maxScroll), fit);
    }

    private static (int First, int Count) Window(int total, float room, float rowH, float gap, float u, int scroll, RenderResult res)
    {
        var w = ListWindow(total, room, rowH, gap, MoreHeight(u), scroll, out int max);
        res.MaxScroll = max;
        return w;
    }

    private static float MoreHeight(float u) => u * 0.1f + (int)Math.Ceiling(u * 0.5f * 1.35f);

    /// <summary>
    /// The line under a list that doesn't fit: which rows are showing, and an arrow for each way it can
    /// scroll, e.g. "Showing 4–8 of 12 · ↑ 3 more above · ↓ 4 more below".
    /// </summary>
    private static void More(Graphics g, int first, int count, int total, float u, float x, float y, float w)
    {
        if (count >= total) return;
        float px = u * 0.5f, ty = y + u * 0.1f, cx = x, right = x + w;
        float wide = px * 0.55f, narrow = px * 0.27f; // about two spaces, and one

        void Part(string text, Color color, float after)
        {
            if (cx >= right) return;
            Line(g, text, px, color, cx, ty, right - cx);
            cx += TextWidth(g, text, px, false) + after;
        }

        Part($"Showing {first + 1}–{first + count} of {total}", Dim, wide);
        int above = first, below = total - first - count;
        if (above > 0)
        {
            Part("·", Dim, wide);
            Part("↑", Fg, narrow);
            Part($"{above} more above", Dim, wide);
        }
        if (below > 0)
        {
            Part("·", Dim, wide);
            Part("↓", Fg, narrow);
            Part($"{below} more below", Dim, wide);
        }
    }

    /// <summary>A round number at or above v, for a chart's top line.</summary>
    internal static double NiceMax(double v)
    {
        if (!(v > 0) || !double.IsFinite(v)) return 1;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (double m in new[] { 1, 1.2, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10 })
            if (m * mag >= v - 1e-9) return m * mag;
        return 10 * mag;
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string Sessions(int n) => n == 1 ? "1 session" : $"{n} sessions";

    private static string Day(DateTime t) =>
        t.Year == DateTime.Now.Year ? $"{t:ddd d MMM, HH:mm}" : $"{t:ddd d MMM yyyy, HH:mm}";

    private static string? Join(params string?[] parts) =>
        parts.Any(p => p is not null) ? string.Join("  ·  ", parts.Where(p => p is not null)) : null;

    private static float TextWidth(Graphics g, string text, float px, bool bold)
    {
        using var font = new Font("Segoe UI", px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        return TextRenderer.MeasureText(g, text, font, Size.Empty,
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
    }
}
