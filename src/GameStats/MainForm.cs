using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace GameStats;

/// <summary>
/// The window. Meant to sit on a second screen: a quiet idle view, and a live view that appears on
/// its own while a game runs. Everything is drawn from the latest <see cref="Snapshot"/> and
/// scales with the window, so it suits a portrait or landscape screen.
/// </summary>
internal sealed partial class MainForm : Form
{
    private static readonly Color Bg = Color.FromArgb(15, 17, 21);
    private static readonly Color CardBg = Color.FromArgb(25, 28, 35);
    private static readonly Color Fg = Color.FromArgb(232, 234, 237);
    private static readonly Color Dim = Color.FromArgb(140, 146, 156);
    private static readonly Color Accent = Color.FromArgb(79, 195, 247);
    private static readonly Color Amber = Color.FromArgb(255, 179, 0);
    private static readonly Color Red = Color.FromArgb(255, 82, 82);
    private const int SparkSeconds = 120;

    private readonly GameWatcher _watcher;
    private readonly Storage _st;
    private readonly ToolStripMenuItem _rename;
    private readonly ToolStripMenuItem _always;
    private readonly ToolStripMenuItem _hide;
    private readonly ToolStripMenuItem _compare;
    private readonly ToolStripMenuItem _countMenu;
    private readonly ToolStripMenuItem _hiddenMenu;
    private Snapshot? _snap;
    private string? _problem;
    private List<HitArea> _hits = [];
    private int _maxScroll;
    private ViewState _view = new();
    private readonly Stack<ViewState> _back = new();
    private Measure _measure = Measure.Power;
    private int _loadVersion;
    private HitArea? _menuTarget;
    private readonly AppSettings _settings;
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _startup;
    private readonly ToolStripMenuItem _toTaskbar;
    private readonly ToolStripMenuItem _toTray;
    private FormWindowState _restoreState = FormWindowState.Normal;
    private readonly GameIcons _icons;

    private sealed record Tile(string Label, string Value, string? Sub, Color ValueColor,
        Func<Sample, double?>? Series = null, double? Min = null, double? Max = null);

    public MainForm(GameWatcher watcher, Storage st)
    {
        _watcher = watcher;
        _st = st;
        Text = "gamestats";
        BackColor = Bg;
        ForeColor = Fg;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        MinimumSize = new Size(360, 520);

        KeyPreview = true;

        var menu = new ContextMenuStrip();
        _rename = new ToolStripMenuItem("Rename…", null, (_, _) => RenameTarget());
        _always = new ToolStripMenuItem("Always count as a game", null, (_, _) => ToggleAlwaysTarget());
        _hide = new ToolStripMenuItem("Hide: it isn't a game…", null, (_, _) => HideTarget());
        _compare = new ToolStripMenuItem("Compare games", null, (_, _) => Navigate(new ViewState(Page.Compare, Measure: _measure)));
        _countMenu = new ToolStripMenuItem("Count a program as a game");
        _hiddenMenu = new ToolStripMenuItem("Hidden programs");
        menu.Items.AddRange([_rename, _always, _hide, new ToolStripSeparator(), _compare, _countMenu, _hiddenMenu]);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Open data folder", null, (_, _) => OpenDataFolder()));
        menu.Items.Add(new ToolStripSeparator());
        _startup = new ToolStripMenuItem("Start when I sign in", null, (_, _) => ToggleStartup());
        _toTaskbar = new ToolStripMenuItem("Keep in the taskbar", null, (_, _) => SetMinimiseToTray(false));
        _toTray = new ToolStripMenuItem("Hide in the system tray (closing hides it too)", null, (_, _) => SetMinimiseToTray(true));
        menu.Items.Add(_startup);
        menu.Items.Add(new ToolStripMenuItem("When minimised", null, [_toTaskbar, _toTray]));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Quit gamestats", null, (_, _) => Close()));

        _settings = st.LoadSettings();
        Icon = AppIcon.Create(64);
        _icons = new GameIcons(this, st);
        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add(new ToolStripMenuItem("Show gamestats", null, (_, _) => RestoreFromTray()));
        trayMenu.Items.Add(new ToolStripMenuItem("Quit", null, (_, _) => Close()));
        _tray = new NotifyIcon
        {
            Icon = AppIcon.Create(SystemInformation.SmallIconSize.Width),
            Text = "gamestats",
            ContextMenuStrip = trayMenu,
            Visible = _settings.MinimiseToTray,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) RestoreFromTray(); };

        menu.Opening += (_, _) =>
        {
            _startup.Checked = SafeIsStartupEnabled();
            _toTray.Checked = _settings.MinimiseToTray;
            _toTaskbar.Checked = !_settings.MinimiseToTray;

            // The game right-clicked; else the running game; else the game whose page is open.
            Point at = PointToClient(Cursor.Position);
            _menuTarget = _hits.LastOrDefault(h => h.Key.Length > 0 && h.Rect.Contains(at)) ?? PageGame();
            bool has = _menuTarget is not null;
            string name = has ? Shorten(_menuTarget!.Name) : "";
            _rename.Enabled = _always.Enabled = _hide.Enabled = has;
            _rename.Text = has ? $"Rename \"{name}\"…" : "Rename… (right-click a game)";
            _always.Text = has ? $"Always count \"{name}\" as a game" : "Always count as a game (right-click a game)";
            _always.Checked = has && (_snap?.Always?.Any(r => Same(r.Key, _menuTarget!.Key)) ?? false);
            _hide.Text = has ? $"Hide \"{name}\": it isn't a game…" : "Hide: it isn't a game… (right-click a game)";
            _compare.Enabled = _snap is { Live: false, Games.Count: >= 2 };
            FillCountMenu();
            FillHiddenMenu();
        };
        ContextMenuStrip = menu;

        _watcher.Updated += OnUpdated;
        _watcher.Failed += OnFailed;
    }

    // ---- Lifecycle

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.UseDarkTitleBar(Handle);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ApplyPlacement();
        _watcher.Start();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _watcher.Updated -= OnUpdated;
        _watcher.Failed -= OnFailed;
        SavePlacement();
        base.OnFormClosing(e);
    }

    private void OnUpdated(Snapshot s)
    {
        if (!IsHandleCreated || IsDisposed) return;
        try
        {
            BeginInvoke(() =>
            {
                bool started = s.Live && _snap is not { Live: true };
                _snap = s;
                // A game starting takes over the window; afterwards it opens at home. A page whose
                // game was just hidden goes home too.
                if (started || (_view.Page is Page.Game or Page.Session && !s.Games.Any(t => Same(t.Key, _view.GameKey))))
                    GoHome();
                Invalidate();
            });
        }
        catch (InvalidOperationException) { } // window closing
    }

    private void OnFailed(string problem)
    {
        if (!IsHandleCreated || IsDisposed) return;
        try
        {
            BeginInvoke(() =>
            {
                _problem = problem;
                Invalidate();
            });
        }
        catch (InvalidOperationException) { } // window closing
    }

    private void ApplyPlacement()
    {
        StartPosition = FormStartPosition.Manual;
        if (_st.LoadWindow() is { Width: > 0, Height: > 0 } w)
        {
            var r = new Rectangle(w.X, w.Y, w.Width, w.Height);
            if (Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(r)))
            {
                Bounds = r;
                if (w.Maximized) WindowState = FormWindowState.Maximized;
                return;
            }
        }
        // First run: fill the second screen if there is one.
        var second = Screen.AllScreens.FirstOrDefault(s => !s.Primary);
        var screen = second ?? Screen.PrimaryScreen ?? Screen.AllScreens[0];
        if (second is not null)
        {
            Bounds = screen.WorkingArea;
            WindowState = FormWindowState.Maximized;
        }
        else
        {
            var size = new Size(Math.Min(640, screen.WorkingArea.Width), Math.Min(960, screen.WorkingArea.Height));
            Bounds = new Rectangle(screen.WorkingArea.X + (screen.WorkingArea.Width - size.Width) / 2,
                screen.WorkingArea.Y + (screen.WorkingArea.Height - size.Height) / 2, size.Width, size.Height);
        }
    }

    private void SavePlacement()
    {
        var r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        try
        {
            _st.SaveWindow(new WindowPlacement
            {
                X = r.X, Y = r.Y, Width = r.Width, Height = r.Height,
                Maximized = WindowState == FormWindowState.Maximized,
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _st.LogError(e); }
    }

    // ---- Menu actions

    private void ToggleStartup()
    {
        try { Startup.Set(!Startup.IsEnabled()); }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            _st.LogError(e);
            MessageBox.Show(this, "Windows didn't allow changing the startup setting.", "gamestats",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private bool SafeIsStartupEnabled()
    {
        try { return Startup.IsEnabled(); }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { return false; }
    }

    private void SetMinimiseToTray(bool toTray)
    {
        _settings.MinimiseToTray = toTray;
        try { _st.SaveSettings(_settings); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _st.LogError(e); }
        _tray.Visible = toTray;
        if (!toTray && !Visible) RestoreFromTray();
    }

    // ---- Minimising and closing

    /// <summary>
    /// In tray mode the X button, Alt+F4 and the taskbar's Close hide the window, so recording carries
    /// on. They all arrive as SC_CLOSE. Quit in the menus, other programs asking the window to close
    /// (WM_CLOSE) and signing out still close it for good.
    /// </summary>
    protected override void WndProc(ref Message m)
    {
        if (ClosingHides(m.Msg, m.WParam, _settings?.MinimiseToTray ?? false))
        {
            Hide(); // the tray icon brings it back
            return;
        }
        base.WndProc(ref m);
    }

    internal static bool ClosingHides(int msg, nint wParam, bool toTray)
    {
        const int WM_SYSCOMMAND = 0x0112, SC_CLOSE = 0xF060;
        return toTray && msg == WM_SYSCOMMAND && (wParam & 0xFFF0) == SC_CLOSE; // Windows uses the low 4 bits itself
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState == FormWindowState.Minimized)
        {
            if (_settings.MinimiseToTray) Hide(); // the tray icon brings it back
        }
        else _restoreState = WindowState;
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = _restoreState;
        Activate();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _tray.Visible = false;
        _tray.Dispose();
        _icons.Dispose();
        base.OnFormClosed(e);
    }

    private void RenameTarget()
    {
        if (_menuTarget is not { } target) return;
        using var dialog = new RenameDialog(target.Name);
        if (dialog.ShowDialog(this) == DialogResult.OK) _watcher.Rename(target.Key, dialog.GetName());
    }

    private static string Shorten(string s) => s.Length <= 40 ? s : s[..39] + "…";

    /// <summary>The running game, or the game whose page is open, as a menu target.</summary>
    private HitArea? PageGame()
    {
        if (_snap is { Live: true, GameKey: string k, GameName: string n }) return new HitArea(RectangleF.Empty, k, n);
        if (_view.Page is Page.Game or Page.Session && _snap?.Games.FirstOrDefault(t => Same(t.Key, _view.GameKey)) is { } g)
            return new HitArea(RectangleF.Empty, g.Key, g.Name);
        return null;
    }

    private void ToggleAlwaysTarget()
    {
        if (_menuTarget is not { } target) return;
        _watcher.SetAlways(target.Key, !_always.Checked);
    }

    private void HideTarget()
    {
        if (_menuTarget is not { } target) return;
        bool running = _snap is { Live: true } && Same(_snap.GameKey, target.Key);
        int past = _snap?.Games.FirstOrDefault(t => Same(t.Key, target.Key))?.Sessions ?? 0;
        string kept = past == 0 ? "" : past == 1 ? "Its 1 earlier session is kept, just hidden. " : $"Its {past} earlier sessions are kept, just hidden. ";
        string message = running
            ? $"Stop tracking \"{target.Name}\" and hide it?\n\nThe readings from this session so far are deleted. {kept}" +
              "To bring it back, use \"Hidden programs\" in this menu."
            : $"Hide \"{target.Name}\"? It won't be counted as a game again.\n\n{kept}Nothing is deleted. " +
              "To bring it back, use \"Hidden programs\" in this menu.";
        var answer = MessageBox.Show(this, message, "gamestats", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2);
        if (answer == DialogResult.Yes) _watcher.SetHidden(target.Key, true);
    }

    /// <summary>
    /// "Count a program as a game": programs already counted (ticked, click to stop), programs seen
    /// recently in front and using the GPU but not counted, and a way to pick a program file.
    /// </summary>
    private void FillCountMenu()
    {
        var items = _countMenu.DropDownItems;
        items.Clear();
        var always = _snap?.Always ?? [];
        var candidates = _snap?.Candidates ?? [];
        foreach (var r in always)
            items.Add(new ToolStripMenuItem(Shorten(r.Name), null, (_, _) => _watcher.SetAlways(r.Key, false))
                { Checked = true, ToolTipText = "Counted as a game. Click to stop." });
        if (candidates.Count > 0)
        {
            if (always.Count > 0) items.Add(new ToolStripSeparator());
            items.Add(new ToolStripMenuItem("Recently in front, not counted:") { Enabled = false });
            foreach (var r in candidates)
                items.Add(new ToolStripMenuItem(Shorten(r.Name), null, (_, _) => _watcher.SetAlways(r.Key, true)));
        }
        if (items.Count == 0)
            items.Add(new ToolStripMenuItem("Play the game for a minute and it will be listed here") { Enabled = false });
        items.Add(new ToolStripSeparator());
        items.Add(new ToolStripMenuItem("Choose its program file…", null, (_, _) => BrowseForGame()));
    }

    private void FillHiddenMenu()
    {
        var items = _hiddenMenu.DropDownItems;
        items.Clear();
        var hidden = _snap?.Hidden ?? [];
        foreach (var r in hidden)
            items.Add(new ToolStripMenuItem($"Show \"{Shorten(r.Name)}\" again", null, (_, _) => _watcher.SetHidden(r.Key, false)));
        if (hidden.Count == 0) items.Add(new ToolStripMenuItem("None") { Enabled = false });
    }

    private void BrowseForGame()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Choose the game's program (not its launcher)",
            Filter = "Programs (*.exe)|*.exe",
            CheckFileExists = true,
            DereferenceLinks = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string path;
        try { path = Path.GetFullPath(dialog.FileName); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return; }
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return;
        _watcher.SetAlways(path.ToLowerInvariant(), true);
        MessageBox.Show(this, $"\"{Path.GetFileName(path)}\" will be counted as a game whenever it's in front and drawing.",
            "gamestats", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    // ---- Pages

    private void Navigate(ViewState next)
    {
        if (_snap is { Live: true }) return;
        _back.Push(_view with { Hover = null });
        Show(next);
    }

    private void GoBack()
    {
        if (_back.Count == 0) return;
        Show(_back.Pop());
    }

    private void GoHome()
    {
        _back.Clear();
        _view = new ViewState(Measure: _measure);
    }

    private void Show(ViewState next)
    {
        _view = next;
        if (next is { Page: Page.Session, Session: { } ses, Samples: null }) LoadSamples(ses);
        Invalidate();
    }

    /// <summary>Reads a session's readings off the window's thread; a long session can be several MB.</summary>
    private void LoadSamples(SessionSummary ses)
    {
        int version = ++_loadVersion;
        _view = _view with { SamplesNote = "Loading…" };
        Task.Run(() => _st.LoadSamples(ses.SamplesFile)).ContinueWith(t =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            var (samples, note) = t.IsCompletedSuccessfully ? t.Result : (null, "Couldn't read this session's readings.");
            try
            {
                BeginInvoke(() =>
                {
                    if (version != _loadVersion || _view.Session != ses) return;
                    _view = _view with { Samples = samples, SamplesNote = note };
                    Invalidate();
                });
            }
            catch (InvalidOperationException) { } // window closing
        }, TaskScheduler.Default);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left || _snap is { Live: true }) return;
        var hit = _hits.LastOrDefault(h => h.Kind != HitKind.Plot && h.Rect.Contains(e.Location));
        switch (hit?.Kind)
        {
            case HitKind.Game:
                Navigate(new ViewState(Page.Game, hit.Key, Measure: _measure));
                break;
            case HitKind.Session when hit.Session is not null:
                Navigate(new ViewState(Page.Session, hit.Key, hit.Session, Measure: _measure));
                break;
            case HitKind.Back:
                GoBack();
                break;
            case HitKind.Compare:
                Navigate(new ViewState(Page.Compare, Measure: _measure));
                break;
            case HitKind.Measure:
                _measure = hit.Measure;
                _view = _view with { Measure = hit.Measure, Scroll = 0 };
                Invalidate();
                break;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.XButton1) GoBack(); // the mouse's back button
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Escape or Keys.Back or Keys.BrowserBack) { GoBack(); e.Handled = true; }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = _hits.LastOrDefault(h => h.Rect.Contains(e.Location));
        Cursor = hit is { Kind: not HitKind.Plot } && _snap is not { Live: true } ? Cursors.Hand : Cursors.Default;
        float? hover = hit is { Kind: HitKind.Plot } ? (e.X - hit.Rect.X) / hit.Rect.Width : null;
        if (hover != _view.Hover)
        {
            _view = _view with { Hover = hover };
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_view.Hover is null) return;
        _view = _view with { Hover = null };
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        int rows = -e.Delta / 120 * Math.Max(1, SystemInformation.MouseWheelScrollLines / 3);
        int next = Math.Clamp(_view.Scroll + rows, 0, _maxScroll);
        if (next == _view.Scroll) return;
        _view = _view with { Scroll = next };
        Invalidate();
    }

    private void OpenDataFolder()
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(_st.Dir);
        try { Process.Start(psi)?.Dispose(); }
        catch (System.ComponentModel.Win32Exception e) { _st.LogError(e); }
    }

    // ---- Drawing

    protected override void OnPaint(PaintEventArgs e)
    {
        var res = Render(e.Graphics, ClientSize, _snap, _view, _icons.Get, _problem);
        _hits = res.Hits;
        _maxScroll = res.MaxScroll;
    }

    /// <summary>
    /// Draws a snapshot and page at a given size, and returns where things were drawn (for clicks and
    /// the right-click menu). Also used by "--preview" to draw to an image. A running game always
    /// shows the live view.
    /// </summary>
    public static RenderResult Render(Graphics g, Size size, Snapshot? snap, ViewState? view = null, Func<string, Image?>? icons = null,
        string? problem = null)
    {
        _iconLookup = icons;
        try { return RenderPage(g, size, snap, view, problem); }
        finally { _iconLookup = null; }
    }

    private static RenderResult RenderPage(Graphics g, Size size, Snapshot? snap, ViewState? view, string? problem)
    {
        var res = new RenderResult();
        view ??= new ViewState();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Bg);
        float u = Math.Max(10f, Math.Min(size.Width / 18f, size.Height / 30f));
        var area = new RectangleF(u, u * 0.8f, size.Width - 2 * u, size.Height - 1.6f * u);

        if (snap is null)
        {
            if (problem is null) Line(g, "Starting…", u, Dim, area.X, area.Y, area.Width);
            else Para(g, problem, u * 0.7f, Amber, area.X, area.Y, area.Width);
            return res;
        }
        if (snap.Live) DrawLive(g, snap, area, u);
        else if (view.Page == Page.Game) DrawGame(g, snap, view, area, u, res);
        else if (view is { Page: Page.Session, Session: not null }) DrawSession(g, snap, view, area, u, res);
        else if (view.Page == Page.Compare) DrawCompare(g, snap, view, area, u, res);
        else DrawHome(g, snap, view, area, u, res);
        return res;
    }

    private static void DrawLive(Graphics g, Snapshot s, RectangleF a, float u)
    {
        float x = a.X, y = a.Y, w = a.Width;
        y += Line(g, "NOW PLAYING", u * 0.55f, Dim, x, y, w);
        float isz = u * 1.4f * 1.35f;
        DrawIcon(g, s.GameKey ?? "", s.GameName ?? "", new RectangleF(x, y, isz, isz));
        y += Line(g, s.GameName ?? "", u * 1.4f, Fg, x + isz + u * 0.45f, y, w - isz - u * 0.45f, bold: true);
        if (s.SessionStart is DateTime start)
        {
            // Time played, not "now minus start": the clock can change during a session.
            var played = s.SessionSeconds is double sec ? TimeSpan.FromSeconds(sec) : s.Latest.Time - start;
            y += Line(g, $"{Util.Elapsed(played)}  ·  since {start:HH:mm}", u * 0.75f, Dim, x, y, w);
        }
        y += u * 0.6f;

        var tiles = Tiles(s);
        const int cols = 2;
        int rows = (tiles.Count + cols - 1) / cols;
        float gap = u * 0.45f;
        float tw = (w - gap * (cols - 1)) / cols;
        float th = Math.Min((a.Bottom - y - gap * (rows - 1)) / rows, tw * 1.1f);
        for (int i = 0; i < tiles.Count; i++)
        {
            var r = new RectangleF(x + (i % cols) * (tw + gap), y + (i / cols) * (th + gap), tw, th);
            DrawTile(g, tiles[i], r, s.Recent, u);
        }
    }

    private static List<Tile> Tiles(Snapshot s)
    {
        var l = s.Latest;
        var info = s.Info;
        var us = s.Usual;
        string? Usual(double? v, string format, string suffix) => v is double ? "usual " + Util.F(v, format, suffix) : null;
        double? vramPct = l.VramMb / info.VramTotalMb * 100;
        double? ramPct = info.RamTotalMb > 0 ? l.RamMb / info.RamTotalMb * 100 : null;

        Tile frameRate = s.Frames?.Status switch
        {
            FrameStatus.Running or FrameStatus.Starting or FrameStatus.NoFrames when l.Fps is double =>
                new("Frame rate", Util.F(l.Fps, "0", " fps"),
                    Join(s.Frames.OnePercentLow is double low ? $"1% low {low:0}" : null, Usual(us?.Fps, "0", " fps")),
                    Fg, x => x.Fps, 0, null),
            FrameStatus.Starting => new("Frame rate", "…", "starting", Dim),
            FrameStatus.NoFrames => new("Frame rate", "—", "no frames seen yet", Dim),
            FrameStatus.Running => new("Frame rate", "—", "paused or in a menu", Dim, x => x.Fps, 0, null),
            _ => new("Frame rate", "—", FrameStatusText(s.Frames?.Status), Dim),
        };

        return
        [
            frameRate,
            new("GPU load", Util.F(l.Gpu, "0", "%"), Usual(us?.Gpu, "0", "%"), Fg, x => x.Gpu, 0, 100),
            new("GPU temperature", Util.F(l.Temp, "0", "°C"), Usual(us?.Temp, "0", "°C"), Level(l.Temp, 80, 86), x => x.Temp, 30, 95),
            new("GPU power", Util.F(l.Power, "0", " W"),
                Join(Usual(us?.Power, "0", " W"), info.PowerLimitW is double pl ? $"limit {pl:0} W" : null), Fg, x => x.Power, 0, info.PowerLimitW),
            new("Graphics memory", Util.Gb(l.VramMb), info.VramTotalMb is double vt ? "of " + Util.Gb(vt) : null,
                Level(vramPct, 90, 97), x => x.VramMb, 0, info.VramTotalMb),
            new("CPU", Util.F(l.Cpu, "0", "%"), Usual(us?.Cpu, "0", "%"), Fg, x => x.Cpu, 0, 100),
            new("Memory", Util.Gb(l.RamMb), info.RamTotalMb > 0 ? "of " + Util.Gb(info.RamTotalMb) : null,
                Level(ramPct, 85, 95), x => x.RamMb, 0, info.RamTotalMb > 0 ? info.RamTotalMb : null),
            new("GPU clock", Util.F(l.Clock, "N0", " MHz"), Usual(us?.Clock, "N0", " MHz"), Fg, x => x.Clock, 0, null),
        ];
    }

    private static string FrameStatusText(FrameStatus? status) => status switch
    {
        FrameStatus.NotInstalled => "PresentMon not installed",
        FrameStatus.NeedsPermission => "needs a one-time permission",
        FrameStatus.Failed => "couldn't start (see errors.log)",
        FrameStatus.Ready => "ready",
        _ => "not available",
    };

    private static Color Level(double? v, double amber, double red) =>
        v is double d ? d >= red ? Red : d >= amber ? Amber : Fg : Fg;

    private static void DrawTile(Graphics g, Tile t, RectangleF r, IReadOnlyList<Sample> recent, float u)
    {
        using (var b = new SolidBrush(CardBg)) FillRounded(g, b, r, u * 0.35f);
        float p = u * 0.5f, x = r.X + p, y = r.Y + p * 0.8f, w = r.Width - 2 * p;
        y += Line(g, t.Label.ToUpperInvariant(), u * 0.48f, Dim, x, y, w);
        y += Line(g, t.Value, u * 1.25f, t.ValueColor, x, y, w, bold: true);
        if (t.Sub is not null) y += Line(g, t.Sub, u * 0.48f, Dim, x, y, w);
        var spark = new RectangleF(x, y + p * 0.4f, w, r.Bottom - p * 0.8f - (y + p * 0.4f));
        if (t.Series is not null && spark.Height > u * 0.6f) DrawSpark(g, recent, t.Series, spark, t.Min, t.Max, u);
    }

    private static void DrawSpark(Graphics g, IReadOnlyList<Sample> recent, Func<Sample, double?> series,
        RectangleF r, double? min, double? max, float u)
    {
        var values = recent.Select(series).ToList();
        var known = values.OfType<double>().ToList();
        if (known.Count < 2) return;
        double lo = min ?? known.Min();
        double hi = max ?? Math.Max(known.Max() * 1.1, lo + 1);
        if (hi <= lo) hi = lo + 1;
        float step = r.Width / (SparkSeconds - 1);

        var points = new List<PointF>();
        for (int i = 0; i < values.Count; i++)
        {
            if (values[i] is not double v) continue;
            float px = r.Right - (values.Count - 1 - i) * step;
            float py = r.Bottom - (float)((Math.Clamp(v, lo, hi) - lo) / (hi - lo)) * r.Height;
            points.Add(new PointF(px, py));
        }
        using var baseline = new Pen(Color.FromArgb(45, 50, 60), Math.Max(1f, u * 0.03f));
        g.DrawLine(baseline, r.Left, r.Bottom, r.Right, r.Bottom);
        if (points.Count < 2) return;
        using var pen = new Pen(Accent, Math.Max(1.5f, u * 0.07f)) { LineJoin = LineJoin.Round };
        g.DrawLines(pen, points.ToArray());
    }

    // ---- Drawing helpers

    /// <summary>Draws one line of text, cut with "…" if too long. Returns the line height.</summary>
    private static float Line(Graphics g, string text, float px, Color color, float x, float y, float w,
        bool bold = false, bool right = false, bool center = false)
    {
        using var font = new Font("Segoe UI", px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        int h = (int)Math.Ceiling(px * 1.35f);
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
                    (right ? TextFormatFlags.Right : center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left);
        TextRenderer.DrawText(g, text, font, new Rectangle((int)x, (int)y, (int)w, h), color, flags);
        return h;
    }

    /// <summary>Draws text wrapped to the width, for a message longer than a line. Returns its height.</summary>
    private static float Para(Graphics g, string text, float px, Color color, float x, float y, float w)
    {
        using var font = new Font("Segoe UI", px, FontStyle.Regular, GraphicsUnit.Pixel);
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
        int h = TextRenderer.MeasureText(g, text, font, new Size(Math.Max(1, (int)w), int.MaxValue), flags).Height;
        TextRenderer.DrawText(g, text, font, new Rectangle((int)x, (int)y, Math.Max(1, (int)w), h), color, flags);
        return h;
    }

    private static void FillRounded(Graphics g, Brush b, RectangleF r, float radius)
    {
        float d = radius * 2;
        using var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        g.FillPath(b, path);
    }
}

/// <summary>
/// The rename box. Laid out with self-sizing panels rather than fixed positions, so it fits its
/// contents at any display scaling (fixed sizes cut the buttons off at 200%).
/// </summary>
internal sealed class RenameDialog : Form
{
    private readonly TextBox _box;

    public RenameDialog(string current)
    {
        Text = "Rename game";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        Font = SystemFonts.MessageBoxFont ?? Font;

        _box = new TextBox { Text = current, MaxLength = Util.MaxName, Width = 400, Margin = new Padding(0, 0, 0, 12) };
        var save = new Button { Text = "Save", DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(84, 0), Padding = new Padding(4, 2, 4, 2) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(84, 0), Padding = new Padding(4, 2, 4, 2), Margin = new Padding(8, 3, 0, 3) };

        // Buttons right-aligned: a right-to-left flow puts Cancel at the far right, Save beside it.
        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false,
        };
        buttons.Controls.AddRange([cancel, save]);

        var layout = new TableLayoutPanel
        {
            ColumnCount = 1, RowCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill, Margin = Padding.Empty,
        };
        layout.Controls.Add(_box, 0, 0);
        layout.Controls.Add(buttons, 0, 1);
        Controls.Add(layout);

        AcceptButton = save;
        CancelButton = cancel;
    }

    public string GetName() => _box.Text;
}
