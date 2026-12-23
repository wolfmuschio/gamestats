namespace GameStats;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // DLLs asked for by name load from System32 only: never the app's folder, the current
        // folder or PATH (SECURITY-DESIGN.md 3).
        bool dllPathSet = Native.SetDefaultDllDirectories(Native.LOAD_LIBRARY_SEARCH_SYSTEM32);
        int dllPathError = dllPathSet ? 0 : System.Runtime.InteropServices.Marshal.GetLastWin32Error();

        if (args.Any(a => a is "--selftest" or "--diagnose" or "--startup" or "--preview" or "--version")) Native.UseParentConsole();

        string dataDir = ArgValue(args, "--data") ?? Path.Combine(AppContext.BaseDirectory, "data");
        if (args.Contains("--version")) { Console.WriteLine("gamestats " + Util.AppVersion); return 0; }
        if (args.Contains("--selftest")) return SelfTest.Run();
        if (args.Contains("--diagnose")) return Diagnose.Run(dataDir);
        if (Array.IndexOf(args, "--startup") is int si && si >= 0)
            return Startup.RunCommand(si + 1 < args.Length ? args[si + 1].ToLowerInvariant() : null);
        if (ArgValue(args, "--preview") is string previewDir)
        {
            int i = Array.IndexOf(args, "--preview");
            int w = args.Length > i + 2 && int.TryParse(args[i + 2], out int pw) ? pw : 1440;
            int h = args.Length > i + 3 && int.TryParse(args[i + 3], out int ph) ? ph : 2560;
            return Preview.Run(previewDir, Math.Clamp(w, 200, 8000), Math.Clamp(h, 200, 8000));
        }

        using var single = new Mutex(true, @"Local\gamestats-single-instance", out bool first);
        if (!first) return 0;

        ApplicationConfiguration.Initialize();
        var storage = new Storage(dataDir);
        if (!dllPathSet)
            storage.LogError(new System.ComponentModel.Win32Exception(dllPathError, "The DLL search path couldn't be limited to System32."));
        using var watcher = new GameWatcher(storage);
        Application.Run(new MainForm(watcher, storage));
        return 0;
    }

    private static string? ArgValue(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? Path.GetFullPath(args[i + 1]) : null;
    }
}
