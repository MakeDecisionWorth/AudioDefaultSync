using Microsoft.Win32;

namespace AudioDefaultSync;

/// <summary>
/// "Run at login" via the per-user Run key. No elevation, no scheduled task,
/// and it survives the app being moved because the path is rewritten each time
/// the option is switched on.
/// </summary>
internal static class StartupRegistration
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    internal static bool IsEnabled(Logger log)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(AppPaths.AppName) is string value && value.Length > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            log.Warn($"could not read the Run key: {ex.Message}");
            return false;
        }
    }

    internal static bool SetEnabled(bool enabled, Logger log)
    {
        string? exe = Environment.ProcessPath;
        if (enabled && string.IsNullOrEmpty(exe))
        {
            log.Error("cannot enable run-at-login: executable path is unknown");
            return false;
        }

        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
                ?? throw new InvalidOperationException("Run key could not be opened for writing.");

            if (enabled)
            {
                key.SetValue(AppPaths.AppName, $"\"{exe}\"", RegistryValueKind.String);
                log.Info($"run at login enabled -> {exe}");
            }
            else
            {
                key.DeleteValue(AppPaths.AppName, throwOnMissingValue: false);
                log.Info("run at login disabled");
            }

            return true;
        }
        catch (Exception ex)
        {
            log.Error("could not update the Run key", ex);
            return false;
        }
    }
}
