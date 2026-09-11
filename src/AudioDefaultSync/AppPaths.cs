namespace AudioDefaultSync;

internal static class AppPaths
{
    internal const string AppName = "AudioDefaultSync";

    internal static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);

    internal static string LogFile => Path.Combine(DataDirectory, "log.txt");

    internal static string PreviousLogFile => Path.Combine(DataDirectory, "log.old.txt");

    internal static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    internal static void EnsureCreated() => Directory.CreateDirectory(DataDirectory);
}
