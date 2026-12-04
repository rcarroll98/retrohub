using Microsoft.Win32;

namespace RetroHub.App;

internal static class WindowsStartup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string Command => "\"" + Environment.ProcessPath! + "\" --background";
    public static bool Enabled
    {
        get
        {
            using var key=Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("RetroHub") is string value && string.Equals(value,Command,StringComparison.OrdinalIgnoreCase);
        }
    }
    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue("RetroHub", Command, RegistryValueKind.String);
        else key.DeleteValue("RetroHub", false);
    }
}
