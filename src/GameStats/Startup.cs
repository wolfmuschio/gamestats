using Microsoft.Win32;

namespace GameStats;

/// <summary>
/// "Start when I sign in": one value in the current user's Run key, pointing at this exe. Only ever
/// set or removed when the owner asks (menu or "--startup on|off"); no admin rights needed.
/// </summary>
internal static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "gamestats";

    /// <summary>The Run value for an exe path: quoted, so paths with spaces work.</summary>
    public static string CommandFor(string exePath) => "\"" + exePath + "\"";

    private static string? ThisExe => Environment.ProcessPath;

    /// <summary>True only if the Run value exists and starts this copy of the app.</summary>
    public static bool IsEnabled()
    {
        if (ThisExe is not string exe) return false;
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string v && string.Equals(v, CommandFor(exe), StringComparison.OrdinalIgnoreCase);
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (enabled && ThisExe is string exe) key.SetValue(ValueName, CommandFor(exe), RegistryValueKind.String);
        else if (!enabled && key.GetValue(ValueName) is not null) key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>"gamestats --startup on|off": sets it and reports, for setting up without the window.</summary>
    public static int RunCommand(string? arg)
    {
        if (arg is not ("on" or "off"))
        {
            Console.WriteLine("Usage: gamestats --startup on|off");
            return 2;
        }
        Set(arg == "on");
        Console.WriteLine($"Start when I sign in: {(IsEnabled() ? "on" : "off")}");
        return 0;
    }
}
