using Microsoft.Win32;

static class WindowsStartup
{
    const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string EntryName = "OopzMoviesPlayer";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return key?.GetValue(EntryName) is string value &&
            string.Equals(value, Command(), StringComparison.OrdinalIgnoreCase);
    }

    public static void Set(bool enabled)
    {
        using var key = enabled ? Registry.CurrentUser.CreateSubKey(KeyPath) : Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
        if (enabled) key!.SetValue(EntryName, Command(), RegistryValueKind.String);
        else key?.DeleteValue(EntryName, throwOnMissingValue: false);
    }

    static string Command() => $"\"{Program.ExecutablePath}\"";
}
