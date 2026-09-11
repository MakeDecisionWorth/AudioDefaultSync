using System.Reflection;

namespace AudioDefaultSync;

internal static class Program
{
    private const string InstanceMutexName = @"Local\AudioDefaultSync.SingleInstance";

    [STAThread]
    private static void Main()
    {
        AppPaths.EnsureCreated();
        var log = new Logger(AppPaths.LogFile, AppPaths.PreviousLogFile);

        // A second copy would fight the first over every device change.
        using var instance = new Mutex(initiallyOwned: true, InstanceMutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            log.Warn("another instance is already running -- exiting");
            return;
        }

        string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown";
        log.Info($"--- {AppPaths.AppName} {version} starting (pid {Environment.ProcessId}) ---");

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => log.Error("unhandled UI exception", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                log.Error("unhandled exception", ex);
            }
        };

        ApplicationConfiguration.Initialize();

        Settings settings = Settings.Load(log);
        TrayApp? app = null;

        try
        {
            app = new TrayApp(log, settings);

            // Guarantees the endpoint callback is unregistered even when the
            // shell ends the session rather than the user choosing Exit.
            Application.ApplicationExit += (_, _) => app.Dispose();

            Application.Run();
        }
        catch (Exception ex)
        {
            log.Error("fatal", ex);
            MessageBox.Show($"{AppPaths.AppName} 無法啟動：\n{ex.Message}\n\n記錄檔：{AppPaths.LogFile}",
                AppPaths.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            app?.Dispose();
        }
    }
}
