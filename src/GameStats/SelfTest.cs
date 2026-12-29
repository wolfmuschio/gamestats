using System.Text;

namespace GameStats;

/// <summary>
/// Built-in checks of the pure logic, run with "gamestats --selftest" (no test framework, so no
/// extra packages). Prints each check and returns the number of failures as the exit code.
/// </summary>
internal static class SelfTest
{
    private static readonly StringBuilder Out = new();
    private static int _failed;

    public static int Run()
    {
        Out.Clear();
        _failed = 0;

        // Valve KeyValues text
        string lib = "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n\t}\n" +
                     "\t\"1\"\n\t{\n\t\t\"path\"\t\t\"D:\\\\SteamLibrary\"\n\t}\n}";
        var paths = Vdf.Pairs(lib).Where(p => p.Key == "path").Select(p => p.Value).ToList();
        Check(paths.SequenceEqual([@"C:\Program Files (x86)\Steam", @"D:\SteamLibrary"]), "Steam library paths are read and unescaped");
        string acf = "\"AppState\"\n{\n\t\"appid\"\t\t\"12345\"\n\t\"name\"\t\t\"Example \\\"Quoted\\\" Game\"\n\t\"installdir\"\t\t\"Example Game\"\n}";
        Check(Vdf.First(acf, "name") == "Example \"Quoted\" Game", "Steam manifest name, with escaped quotes");
        Check(Vdf.First(acf, "installdir") == "Example Game", "Steam manifest install folder");
        Check(Vdf.First(acf, "missing") is null, "missing key gives null");

        // Names
        Check(GameNamer.CleanExeName(@"C:\G\Foo\Binaries\Win64\FooGame-Win64-Shipping.exe") == "FooGame", "Unreal-style exe name is tidied");
        Check(GameNamer.CleanExeName(@"C:\G\my_game_dx12.exe") == "my game", "underscores and build suffix removed");
        Check(GameNamer.CleanExeName("Win64") == "Win64", "a name that is only a suffix is kept");
        Check(GameNamer.FromFolders(@"C:\Games\Space Game\Live\x64\GameClient.exe") == "Space Game",
            "generic exe: named from the nearest non-generic folder");
        Check(GameNamer.FromFolders(@"D:\Games\Some_Game\Binaries\Win64\Game.exe") == "Some Game",
            "generic folders skipped, underscores become spaces");
        Check(GameNamer.FromFolders(@"C:\x64\Game.exe") is null, "nothing found before the drive root gives null");
        Check(new GameNamer().Name(@"C:\NoSuchFolder\Space Game\Live\x64\GameClient.exe", "GameClient") == "Space Game",
            "Name() uses the folder for a generic exe");
        Check(new GameNamer().Name(@"C:\NoSuchFolder\Racer\racer_dx12.exe", "racer_dx12") == "racer",
            "Name() keeps a meaningful exe name");
        Check(Util.Clean("  A\tB\u0007C  ") == "A B C", "control characters become spaces");
        Check(Util.Clean(new string('x', 500))!.Length == Util.MaxName, "names are length-capped");
        Check(Util.Clean("   ") is null, "blank names are rejected");

        // Paths
        Check(Util.IsUnder(@"C:\Games\Foo\bin\a.exe", @"C:\Games\Foo"), "exe inside its install folder");
        Check(!Util.IsUnder(@"C:\Games\Foobar\a.exe", @"C:\Games\Foo"), "a folder with a longer name is not inside");
        Check(Util.IsUnder(@"c:\games\foo\a.exe", @"C:\Games\Foo\"), "case and trailing slash don't matter");
        Check(!Util.IsUnder(@"C:\Games\Foo\..\Bar\a.exe", @"C:\Games\Foo"), "\"..\" can't escape the folder");
        Check(!Util.IsUnder("C:\\Games\\\0bad", @"C:\Games"), "malformed paths are never inside");

        // Version text
        Check(Util.VersionText("1.2.3+0123456789abcdef") == "1.2.3 (commit 0123456)" && Util.VersionText("1.2.3") == "1.2.3" &&
              Util.VersionText(null) == "(unknown version)", "the version names its commit when the build recorded one");

        // Start at sign-in
        Check(Startup.CommandFor(@"C:\Program Files\gamestats\gamestats.exe") == "\"C:\\Program Files\\gamestats\\gamestats.exe\"",
            "startup command is quoted, so paths with spaces work");

        // GPU counter instance names
        Check(Sampler.ParsePid("pid_1234_luid_0x00000000_0x0000D1B5_phys_0_eng_0_engtype_3D") == 1234, "process id from a GPU counter name");
        Check(Sampler.ParsePid("garbage") is null && Sampler.ParsePid("pid__x") is null, "bad counter names are ignored");

        // Detection
        Check(StartTick(Repeat(20, Q(1, full: true, gpu: 50))) == 8, "fullscreen game starts after 8 s");
        Check(StartTick(Repeat(20, Q(1, full: false, gpu: 30))) is null, "windowed at 30% is not a game");
        Check(StartTick(Repeat(20, Q(1, full: false, gpu: 70))) == 8, "windowed at 70% is a game");
        Check(StartTick(Repeat(20, Q(1, full: true, gpu: 90, ignored: true))) is null, "ignored exe never starts");
        Check(StartTick(Repeat(20, Q(1, full: false, gpu: 5, always: true))) == 8, "\"always\" exe starts at low GPU use");
        Check(StartTick(Repeat(20, Q(null, full: true, gpu: 90))) is null, "no foreground process, no game");
        Check(StartTick([.. Repeat(5, Q(1, true, 50)), .. Repeat(2, Q(1, true, 0)), .. Repeat(10, Q(1, true, 50))]) == 10,
            "a 2 s dip is forgiven");
        Check(StartTick([.. Repeat(5, Q(1, true, 50)), .. Repeat(4, Q(1, true, 0)), .. Repeat(10, Q(1, true, 50))]) == 17,
            "a 4 s dip starts the count again");
        Check(StartTick([.. Repeat(5, Q(1, true, 50)), .. Repeat(10, Q(2, true, 50))]) == 13,
            "a different process starts its own count");

        // PresentMon CSV
        var csv = new PresentMonCsv();
        Check(csv.Parse("Application,ProcessID,SwapChainAddress,PresentRuntime,CPUStartTime,MsBetweenPresents,MsInPresentAPI") is null
              && csv.FrameTimeColumn == "MsBetweenPresents", "CSV header: frame-time column found by name");
        Check(csv.Parse("game.exe,1234,0x0000021F,DXGI,10.5,6.944,0.1") is { SwapChain: "0x0000021F", Ms: 6.944 }, "a frame line is read");
        Check(csv.Parse("game.exe,1234,0x0000021F,DXGI,10.5,NA,0.1") is null, "NA frame time is skipped");
        Check(csv.Parse("my,game.exe,1234,0x0000021F,DXGI,10.5,6.9,0.1") is null, "a line with the wrong column count is skipped");
        Check(csv.Parse("game.exe,1234,0x1,DXGI,10.5,-3,0.1") is null && csv.Parse("game.exe,1234,0x1,DXGI,10.5,99999,0.1") is null,
            "impossible frame times are skipped");
        var csv2 = new PresentMonCsv();
        csv2.Parse("Application,ProcessID,SwapChainAddress,CPUStartTime,MsBetweenAppStart");
        Check(csv2.FrameTimeColumn == "MsBetweenAppStart" && csv2.Parse("g.exe,1,0x2,1.0,16.7") is { Ms: 16.7 }, "newer column names also work");
        Check(new PresentMonCsv().Parse("g.exe,1,0x2,1.0,16.7") is null, "no frames before a header");

        // Frame rate statistics
        var fs = new FrameStats();
        for (int i = 0; i < 980; i++) fs.Add(10);
        for (int i = 0; i < 20; i++) fs.Add(25);
        Check(Math.Abs(fs.AverageFps!.Value - 1000 / 10.3) < 0.01, "average frame rate is frames over time");
        Check(fs.OnePercentLowFps is double low && Math.Abs(low - 40) < 0.01, "1% low is the 99th-percentile frame time");
        var few = new FrameStats();
        for (int i = 0; i < 50; i++) few.Add(10);
        Check(few.OnePercentLowFps is null && few.AverageFps is double f50 && Math.Abs(f50 - 100) < 0.01, "no 1% low from under 100 frames");

        // Per-game averages, weighted by time played
        var avg = GameAverages.From(
        [
            new SessionSummary { Seconds = 3000, GpuAvg = 90, PowerAvg = 300, FpsAvg = 60 },
            new SessionSummary { Seconds = 1000, GpuAvg = 50, PowerAvg = null, FpsAvg = null },
        ]);
        Check(avg.Gpu == 80, "averages are weighted by session length");
        Check(avg.Power == 300 && avg.Fps == 60, "sessions without a reading don't drag an average down");
        Check(avg.Cpu is null && GameAverages.From([]).Gpu is null, "no readings gives no average");
        Check(MainForm.ValueOf(avg, Measure.Gpu) == 80 && MainForm.ValueOf(null, Measure.Power) is null, "compare picks the chosen measure");

        // Game icons: where they may be read from
        Check(GameIcons.IsLocalExe(@"c:\program files\game\game.exe"), "an exe on a local drive can give its icon");
        Check(!GameIcons.IsLocalExe(@"\\server\share\game.exe") && !GameIcons.IsLocalExe(@"\\?\c:\game.exe") &&
              !GameIcons.IsLocalExe("name:game") && !GameIcons.IsLocalExe(@"c:\games\..\x.exe") &&
              !GameIcons.IsLocalExe(@"c:\games\game.dll") && !GameIcons.IsLocalExe("game.exe"),
            "network, device, relative and non-exe paths are never read");
        Check(GameIcons.LauncherFolders(@"c:\steam\steamapps\common\big game\game\binaries\win64\game-win64-shipping.exe")
                  .SequenceEqual([@"c:\steam\steamapps\common\big game\game\binaries\win64", @"c:\steam\steamapps\common\big game\game\binaries",
                                  @"c:\steam\steamapps\common\big game\game", @"c:\steam\steamapps\common\big game"]),
            "launcher search climbs to the game's install folder and no further");
        Check(GameIcons.LauncherFolders(@"c:\game.exe").Count == 0 && GameIcons.LauncherFolders(@"c:\program files\game.exe").Count == 0,
            "launcher search never lists a drive or Program Files");
        Check(GameIcons.Letter("  the game") == "T" && GameIcons.Letter("7 Days") == "7" && GameIcons.Letter("--") == "?",
            "a game without an icon gets its first letter");

        // Xbox and Store manifests
        const string xboxConfig = """
            <?xml version="1.0" encoding="utf-8"?>
            <Game configVersion="1">
              <ExecutableList>
                <Executable Name="Example.exe" Id="Game" OverrideSquare44x44Logo="Images\Taskbar.png"/>
                <Executable Name="Other.exe" Id="Tool" OverrideSquare480x480Logo="Images\Tool.png"/>
              </ExecutableList>
              <ShellVisuals DefaultDisplayName="Example" Square150x150Logo="Images\Logo150.png"
                            Square480x480Logo="Images\Logo480.png" StoreLogo="Images\Store.png" Square44x44Logo="Images\Logo44.png"/>
            </Game>
            """;
        Check(StoreLogos.Logos(xboxConfig, "example.exe").SequenceEqual(
                [@"Images\Logo480.png", @"Images\Logo150.png", @"Images\Store.png", @"Images\Taskbar.png", @"Images\Logo44.png"]),
            "Xbox manifest logos, biggest first, ignoring other exes' overrides");
        const string appx = """
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                     xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10">
              <Properties><Logo>Assets\StoreLogo.png</Logo></Properties>
              <Applications><Application Id="App"><uap:VisualElements Square150x150Logo="Assets\Square150.png" Square44x44Logo="Assets\Square44.png"/></Application></Applications>
            </Package>
            """;
        Check(StoreLogos.Logos(appx, "x.exe").SequenceEqual([@"Assets\Square150.png", @"Assets\StoreLogo.png", @"Assets\Square44.png"]),
            "Store manifest logos, biggest first");
        Check(StoreLogos.Logos("<!DOCTYPE x [<!ENTITY e SYSTEM \"file:///c:/x\">]><Game><ShellVisuals StoreLogo=\"&e;\"/></Game>", "x.exe").Count == 0 &&
              StoreLogos.Logos("not xml", "x.exe").Count == 0, "manifests with a DTD, or that aren't XML, give nothing");
        string logoDir = Path.Combine(Path.GetTempPath(), "gamestats-selftest-logos-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(logoDir, "Images"));
            foreach (string f in new[] { "Logo.png", "Tile.scale-100.png", "Tile.scale-200.png", "Tile.scale-200_contrast-black.png" })
                File.WriteAllText(Path.Combine(logoDir, "Images", f), "x");
            Check(StoreLogos.Resolve(logoDir, @"Images\Logo.png") == Path.Combine(logoDir, "Images", "Logo.png"), "a manifest logo inside the game's folder is found");
            Check(StoreLogos.Resolve(logoDir, @"Images\Tile.png") == Path.Combine(logoDir, "Images", "Tile.scale-200.png"),
                "a Store logo with only scaled copies uses the biggest, not a high-contrast one");
            Check(StoreLogos.Resolve(logoDir, @"..\Images\Logo.png") is null && StoreLogos.Resolve(logoDir, @"c:\windows\x.png") is null &&
                  StoreLogos.Resolve(logoDir, @"\\server\x.png") is null && StoreLogos.Resolve(logoDir, @"Images\Logo.exe") is null &&
                  StoreLogos.Resolve(logoDir, @"Images\Missing.png") is null,
                "a manifest can't point outside the game's folder, at a share, or at a non-image");
        }
        finally
        {
            try { Directory.Delete(logoDir, true); } catch (IOException) { }
        }

        // Always / hidden lists in games.json
        var list = new List<string> { "c:\\games\\a.exe" };
        Check(!GameWatcher.SetMember(list, "C:\\GAMES\\A.EXE", true) && list.Count == 1, "adding a program twice, in any case, changes nothing");
        Check(GameWatcher.SetMember(list, "C:\\Games\\B.exe", true) && list[1] == "c:\\games\\b.exe", "added programs are stored lower-case");
        Check(GameWatcher.SetMember(list, "c:\\games\\A.exe", false) && list.Count == 1, "removing ignores case");

        // Lists that scroll, and chart scales
        // Rows 100 tall including a 20 gap below each; the "scroll for more" line is 40.
        Check(MainForm.ListWindow(5, 1000, 100, 20, 40, 3, out int max0) == (0, 5) && max0 == 0, "a short list doesn't scroll");
        Check(MainForm.ListWindow(7, 680, 100, 20, 40, 0, out int max7) == (0, 7) && max7 == 0,
            "the last row's gap isn't needed, so 7 rows fit in 680");
        Check(MainForm.ListWindow(20, 600, 100, 20, 40, 0, out int max1) == (0, 5) && max1 == 15,
            "a long list makes room for \"scroll for more\"");
        Check(MainForm.ListWindow(20, 650, 100, 20, 40, 0, out _) == (0, 6),
            "\"scroll for more\" takes its own height, not a whole row");
        Check(MainForm.ListWindow(20, 600, 100, 20, 40, 99, out _) == (15, 5), "scrolling stops at the end");
        Check(MainForm.NiceMax(147) == 150 && MainForm.NiceMax(61) == 80 && MainForm.NiceMax(0) == 1, "chart tops are round numbers");

        // Reconnecting to the GPU driver when readings go missing
        {
            const int all = NvmlHealth.Load | NvmlHealth.Temp | NvmlHealth.Power | NvmlHealth.Clock | NvmlHealth.Vram;
            const int noLoadOrPower = all & ~NvmlHealth.Load & ~NvmlHealth.Power;
            // How many readings in a row with only `present` until it says to reconnect (0: not within `limit`).
            static int Until(NvmlHealth h, int present, int limit = 1000)
            {
                for (int i = 1; i <= limit; i++) if (h.Next(present)) return i;
                return 0;
            }

            var never = new NvmlHealth();
            Check(Until(never, noLoadOrPower) == 0, "readings this GPU never gave don't cause reconnects");

            var h = new NvmlHealth();
            h.Next(all);
            Check(Until(h, noLoadOrPower) == 10, "load and power missing for 10 s reconnects, though temperature still works");
            Check(Until(h, noLoadOrPower) == 20 && Until(h, noLoadOrPower) == 40, "if that doesn't help, the wait doubles");
            int last = 0;
            for (int i = 0; i < 6; i++) last = Until(h, noLoadOrPower);
            Check(last == NvmlHealth.MaxWait, "the wait stops at about 5 minutes");
            h.Next(all);
            Check(Until(h, 0) == 10, "once readings are back, the next problem waits 10 s again");
        }

        // Session statistics
        var st = new SessionStats();
        st.Add(new SampleLine { T = DateTime.Today, Gpu = 50, Temp = null });
        st.Add(new SampleLine { T = DateTime.Today.AddSeconds(1), Gpu = 100, Temp = 70 });
        var sum = st.ToSummary(new SessionHeader { Key = "k", Name = "n", Start = DateTime.Today }, DateTime.Today.AddSeconds(3), "f");
        Check(sum.GpuAvg == 75 && sum.GpuMax == 100, "average and maximum");
        Check(sum.TempAvg == 70 && sum.TempMax == 70, "missing readings are skipped, not counted as zero");
        Check(sum.Seconds == 3 && sum.Samples == 2, "duration and sample count");

        // Session length is the readings' gaps added up, so a clock change or sleep doesn't distort it
        DateTime before = new(2026, 10, 25, 1, 59, 0), after = before.AddSeconds(60).AddHours(-1);
        var clocksBack = new SessionStats();
        for (int i = 1; i <= 60; i++) clocksBack.Add(new SampleLine { T = before.AddSeconds(i) });
        for (int i = 1; i <= 60; i++) clocksBack.Add(new SampleLine { T = after.AddSeconds(i) });
        Check(clocksBack.PlayedSeconds(before, after.AddSeconds(60)) == 120, "a session across the clocks going back keeps its real length");
        var clocksForward = new SessionStats();
        for (int i = 1; i <= 60; i++) clocksForward.Add(new SampleLine { T = before.AddSeconds(i) });
        for (int i = 1; i <= 60; i++) clocksForward.Add(new SampleLine { T = before.AddHours(1).AddSeconds(60 + i) });
        Check(clocksForward.PlayedSeconds(before, before.AddHours(1).AddSeconds(120)) == 120, "a session across the clocks going forward doesn't gain an hour");
        var slept = new SessionStats();
        for (int i = 0; i < 10; i++) slept.Add(new SampleLine { T = before.AddSeconds(i) });
        for (int i = 0; i < 10; i++) slept.Add(new SampleLine { T = before.AddHours(2).AddSeconds(i) });
        Check(slept.PlayedSeconds(before, before.AddHours(2).AddSeconds(9)) == 19, "time the PC spent asleep isn't play time");

        // Paths from launcher files and the registry: only this PC's own drives are ever looked at
        string system = Environment.SystemDirectory;
        Check(Util.IsLocalPath(system) && Util.IsLocalPath(system.Replace('\\', '/')), "a folder on this PC's own drive is local");
        Check(!Util.IsLocalPath(@"\\server\share\steam") && !Util.IsLocalPath(@"\\?\UNC\server\share\steam") && !Util.IsLocalPath("//server/share") &&
              !Util.IsLocalPath(@"\\.\C:\steam") && !Util.IsLocalPath("C:steam") && !Util.IsLocalPath("steam") && !Util.IsLocalPath(null),
            "network, device and relative paths are never local");

        // A logo's data must be PNG or JPEG, whatever the file is called
        Check(StoreLogos.IsPngOrJpeg([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00]) && StoreLogos.IsPngOrJpeg([0xFF, 0xD8, 0xFF, 0xE0]),
            "PNG and JPEG data is recognised");
        Check(!StoreLogos.IsPngOrJpeg([0x01, 0x00, 0x00, 0x00, 0x6C, 0x00, 0x00, 0x00]) && !StoreLogos.IsPngOrJpeg("BM6"u8) &&
              !StoreLogos.IsPngOrJpeg("GIF89a"u8) && !StoreLogos.IsPngOrJpeg([]),
            "other image data is refused, even in a file named .png");

        // Recording, and recovery after a crash
        string dir = Path.Combine(Path.GetTempPath(), "gamestats-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new Storage(dir);
            DateTime t0 = DateTime.Today.AddHours(20);
            var rec = SessionRecorder.Begin(storage, @"c:\games\a\a.exe", "Game A", @"C:\Games\A\a.exe", t0);
            for (int i = 0; i < 70; i++) rec.Add(new Sample(t0.AddSeconds(i), 90, 70, 300, 2700, 8000, 30, 20000), 88);
            var a = rec.Finish(t0.AddSeconds(70));
            Check(a is { Samples: 70, Seconds: 70, GpuAvg: 90, Game3dAvg: 88 }, "a finished session is summarised");
            {
                string first = File.ReadLines(rec.FilePath).First();
                Check(first.StartsWith("{\"type\":\"start\",\"version\":1,", StringComparison.Ordinal), "a session file's first line says which format version it is");
                Check(System.Text.Json.JsonSerializer.Deserialize<SessionHeader>(first, Storage.Json)!.FormatVersion() == 1, "and the version reads back");
                Check(System.Text.Json.JsonSerializer.Deserialize<SessionHeader>("{\"type\":\"start\",\"key\":\"k\",\"name\":\"n\"}", Storage.Json)!.FormatVersion() == 1, "a file from before versions were written counts as version 1");
            }
            storage.AppendSummary(a!);

            var shortRec = SessionRecorder.Begin(storage, "k2", "Short", null, t0);
            shortRec.Add(new Sample(t0, 1, 1, 1, 1, 1, 1, 1), null);
            Check(shortRec.Finish(t0.AddSeconds(20)) is null && !File.Exists(shortRec.FilePath), "sessions under a minute are dropped");

            var crashed = SessionRecorder.Begin(storage, @"c:\games\b\b.exe", "Game B", @"C:\Games\B\b.exe", t0.AddHours(1));
            for (int i = 0; i < 95; i++) crashed.Add(new Sample(t0.AddHours(1).AddSeconds(i), 80, 65, 250, 2600, 7000, 25, 19000), 75);
            crashed.Dispose(); // no Finish: as if the app had crashed

            var summaries = storage.LoadSummaries();
            Check(summaries.Count == 1, "summaries file reads back");
            storage.RecoverOrphans(summaries);
            var reloaded = storage.LoadSummaries();
            Check(reloaded.Count == 2 && reloaded[1] is { Name: "Game B", Samples: 95, Seconds: 94 }, "a crashed session is recovered from its readings");
            storage.RecoverOrphans(reloaded);
            Check(storage.LoadSummaries().Count == 2, "recovery doesn't repeat itself");

            var loaded = storage.LoadSamples(a!.SamplesFile);
            Check(loaded.Samples is { Count: 70 } && loaded.Note is null, "a session's readings load for its detail page");
            File.WriteAllText(Path.Combine(dir, "outside.jsonl"), "{}\n{\"t\":\"2026-01-01T00:00:00\"}\n{\"t\":\"2026-01-01T00:00:01\"}");
            Check(storage.LoadSamples("..\\outside.jsonl").Samples is null && storage.LoadSamples("../outside.jsonl").Samples is null &&
                  storage.LoadSamples(Path.Combine(dir, "outside.jsonl")).Samples is null, "a samples file name can't reach outside the sessions folder");
            Check(storage.LoadSamples("missing.jsonl").Note?.Contains("removed") == true, "a pruned session says its readings were removed");

            var games = new GameSettings();
            games.Names[@"c:\games\a\a.exe"] = "Renamed\u0007 A";
            games.Ignore.Add(@"C:\Tools\Thing.exe");
            storage.SaveGames(games);
            var back = storage.LoadGames();
            Check(back.Names[@"C:\GAMES\A\A.EXE"] == "Renamed A" && back.Ignore.Single() == @"c:\tools\thing.exe",
                "games.json round trip, cleaned and lower-cased");

            // games.json is edited by hand
            string gamesFile = Path.Combine(dir, "games.json");
            File.WriteAllText(gamesFile, """
                {
                  // my corrections
                  "names":  { "c:\\games\\a\\a.exe": "Game A", "c:\\games\\b\\b.exe": null, },
                  "ignore": null,
                  "always": [ null, "C:\\Games\\C\\c.exe", ],
                }
                """);
            var lenient = storage.LoadGames();
            Check(storage.GamesProblem is null && lenient.Names.Count == 1 && lenient.Ignore.Count == 0 && lenient.Always.Single() == @"c:\games\c\c.exe",
                "a hand-edited games.json may have comments, trailing commas and empty entries");
            File.WriteAllText(gamesFile, """{ "ignore": [ "c:\games\x\x.exe" ] }"""); // single backslashes: not valid JSON
            var broken = storage.LoadGames();
            Check(storage.GamesProblem is not null && broken.Ignore.Count == 0 && File.ReadAllText(gamesFile + ".bad").Contains("x.exe"),
                "a games.json with a mistake is kept as games.json.bad, and the window says so");
            storage.SaveGames(broken);
            Check(storage.LoadGames().Ignore.Count == 0 && storage.GamesProblem is null && File.Exists(gamesFile + ".bad"),
                "the kept copy survives the next change made in the window");

            // A summary line cut short by a power cut
            int kept = storage.LoadSummaries().Count;
            File.AppendAllText(Path.Combine(dir, "sessions.jsonl"), "{\"key\":\"c:\\\\games\\\\torn");
            storage.AppendSummary(a!);
            Check(storage.LoadSummaries().Count == kept + 1, "a summary cut short by a crash costs only its own line");

            Check(MainForm.ClosingHides(0x0112, 0xF060, true) && MainForm.ClosingHides(0x0112, 0xF063, true),
                "in tray mode the X button hides the window");
            Check(!MainForm.ClosingHides(0x0112, 0xF060, false), "in taskbar mode the X button quits");
            Check(!MainForm.ClosingHides(0x0010, 0, true) && !MainForm.ClosingHides(0x0112, 0xF020, true),
                "another program asking it to close, or minimising, isn't taken for the X button");
            Check(!storage.LoadSettings().MinimiseToTray, "minimise to taskbar by default");
            storage.SaveSettings(new AppSettings { MinimiseToTray = true });
            Check(storage.LoadSettings().MinimiseToTray, "settings.json round trip");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }

        Out.AppendLine(_failed == 0 ? "All checks passed." : $"{_failed} check(s) FAILED.");
        Console.Write(Out.ToString());
        return _failed;
    }

    private readonly record struct Input(uint? Pid, bool Full, double Gpu, bool Ignored, bool Always);

    private static Input Q(uint? pid, bool full, double gpu, bool ignored = false, bool always = false) =>
        new(pid, full, gpu, ignored, always);

    private static Input[] Repeat(int n, Input i) => Enumerable.Repeat(i, n).ToArray();

    /// <summary>The 1-based second on which the detector starts a session, or null.</summary>
    private static int? StartTick(Input[] inputs)
    {
        var d = new GameDetector();
        for (int i = 0; i < inputs.Length; i++)
            if (d.Update(inputs[i].Pid, inputs[i].Full, inputs[i].Ignored, inputs[i].Always, inputs[i].Gpu) is not null)
                return i + 1;
        return null;
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) _failed++;
        Out.AppendLine((ok ? "  ok    " : "  FAIL  ") + what);
    }
}
