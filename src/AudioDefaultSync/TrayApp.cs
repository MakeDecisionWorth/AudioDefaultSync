using System.Diagnostics;
using System.Reflection;
using AudioDefaultSync.Interop;

namespace AudioDefaultSync;

/// <summary>
/// Tray icon, menu and settings persistence. Owns the sync service and is the
/// only place that touches WinForms.
/// </summary>
internal sealed class TrayApp : IDisposable
{
    private const int TooltipLimit = 63;   // WinForms rejects anything longer
    private const int NameLimit = 18;

    private readonly Logger _log;
    private readonly Settings _settings;
    private readonly DeviceSyncService _service;
    private readonly NotifyIcon _icon;
    private readonly Icon _activeIcon;
    private readonly Icon _pausedIcon;

    // Handle-owning control used purely to marshal service events onto the UI
    // thread; NotifyIcon has no handle of its own to invoke through.
    private readonly Control _uiThread = new();

    private readonly ToolStripMenuItem _outputItem = new("輸出: —") { Enabled = false };
    private readonly ToolStripMenuItem _inputItem = new("輸入: —") { Enabled = false };
    private readonly ToolStripMenuItem _pauseItem = new("暫停同步");
    private readonly ToolStripMenuItem _startupItem = new("開機時啟動");
    private readonly ToolStripMenuItem _notifyItem = new("顯示通知");

    private int _disposed;

    public TrayApp(Logger log, Settings settings)
    {
        _log = log;
        _settings = settings;

        _ = _uiThread.Handle;   // force handle creation while we are on the UI thread

        _activeIcon = LoadIcon("app.ico");
        _pausedIcon = LoadIcon("app-paused.ico");

        _pauseItem.CheckOnClick = true;
        _pauseItem.Checked = settings.Paused;
        _pauseItem.Text = settings.Paused ? "恢復同步" : "暫停同步";
        _pauseItem.Click += (_, _) => TogglePause();

        _startupItem.CheckOnClick = true;
        _startupItem.Checked = StartupRegistration.IsEnabled(log);
        _startupItem.Click += (_, _) => ToggleStartup();

        _notifyItem.CheckOnClick = true;
        _notifyItem.Checked = settings.ShowNotifications;
        _notifyItem.Click += (_, _) =>
        {
            _settings.ShowNotifications = _notifyItem.Checked;
            _settings.Save();
        };

        var openLog = new ToolStripMenuItem("開啟記錄檔");
        openLog.Click += (_, _) => OpenLog();

        var exit = new ToolStripMenuItem("結束");
        exit.Click += (_, _) => Application.Exit();

        var menu = new ContextMenuStrip();
        menu.Items.AddRange(
        [
            _outputItem,
            _inputItem,
            new ToolStripSeparator(),
            _pauseItem,
            _startupItem,
            _notifyItem,
            new ToolStripSeparator(),
            openLog,
            exit,
        ]);

        _icon = new NotifyIcon
        {
            Icon = settings.Paused ? _pausedIcon : _activeIcon,
            Text = settings.Paused ? "已暫停" : "啟動中…",
            ContextMenuStrip = menu,
            Visible = true,
        };

        _service = new DeviceSyncService(log, settings.Paused);
        _service.StatusChanged += (_, status) => OnUiThread(() => ApplyStatus(status));
        _service.Synced += (_, sync) => OnUiThread(() => ShowSyncNotification(sync));
        _service.Start();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        // Order matters: stop the COM side (which unregisters the callback)
        // before tearing down the UI objects it reports into.
        _service.Dispose();

        _icon.Visible = false;
        _icon.Dispose();
        _activeIcon.Dispose();
        _pausedIcon.Dispose();
        _uiThread.Dispose();
        _log.Info("exited");
    }

    // -------------------------------------------------------- menu actions

    private void TogglePause()
    {
        bool paused = _pauseItem.Checked;
        _pauseItem.Text = paused ? "恢復同步" : "暫停同步";
        _service.Paused = paused;
        _settings.Paused = paused;
        _settings.Save();
        _icon.Icon = paused ? _pausedIcon : _activeIcon;
    }

    private void ToggleStartup()
    {
        bool wanted = _startupItem.Checked;
        if (!StartupRegistration.SetEnabled(wanted, _log))
        {
            // Put the tick back where reality is.
            _startupItem.Checked = !wanted;
            _icon.ShowBalloonTip(4000, AppPaths.AppName, "無法變更開機啟動設定，詳見記錄檔。", ToolTipIcon.Warning);
        }
    }

    private void OpenLog()
    {
        try
        {
            if (!File.Exists(_log.Path))
            {
                File.WriteAllText(_log.Path, string.Empty);
            }

            Process.Start(new ProcessStartInfo(_log.Path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _log.Error("could not open the log file", ex);
        }
    }

    // ------------------------------------------------------------ updates

    private void ApplyStatus(SyncStatus status)
    {
        if (_disposed != 0)
        {
            return;
        }

        if (!status.Running)
        {
            _icon.Icon = _pausedIcon;
            _icon.Text = Clamp("無法啟動 — 詳見記錄檔");
            _outputItem.Text = "輸出: —";
            _inputItem.Text = "輸入: —";
            _icon.ShowBalloonTip(6000, AppPaths.AppName,
                $"無法啟動同步：{status.Error}", ToolTipIcon.Error);
            return;
        }

        _outputItem.Text = $"輸出: {status.RenderName ?? "—"}";
        _inputItem.Text = $"輸入: {status.CaptureName ?? "—"}";

        string state = status.Paused ? "已暫停" : "同步中";
        _icon.Text = Clamp(
            $"{state}{Environment.NewLine}輸出: {Shorten(status.RenderName)}{Environment.NewLine}輸入: {Shorten(status.CaptureName)}");
        _icon.Icon = status.Paused ? _pausedIcon : _activeIcon;
    }

    private void ShowSyncNotification(SyncPerformed sync)
    {
        if (_disposed != 0 || !_settings.ShowNotifications)
        {
            return;
        }

        string what = sync.Flow == EDataFlow.eRender ? "輸出" : "輸入";
        _icon.ShowBalloonTip(3000, AppPaths.AppName,
            $"已將{what}通訊裝置切換為 {sync.DeviceName}", ToolTipIcon.Info);
    }

    private void OnUiThread(Action action)
    {
        try
        {
            if (_uiThread.IsHandleCreated && _uiThread.InvokeRequired)
            {
                _uiThread.BeginInvoke(action);
            }
            else
            {
                action();
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // The UI went away mid-flight during shutdown.
        }
    }

    // ------------------------------------------------------------ helpers

    private static string Shorten(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return "—";
        }

        return name.Length <= NameLimit ? name : name[..(NameLimit - 1)] + "…";
    }

    private static string Clamp(string text) =>
        text.Length <= TooltipLimit ? text : text[..(TooltipLimit - 1)] + "…";

    private Icon LoadIcon(string fileName)
    {
        Assembly assembly = typeof(TrayApp).Assembly;
        string resource = $"{nameof(AudioDefaultSync)}.Assets.{fileName}";

        using Stream? stream = assembly.GetManifestResourceStream(resource);
        if (stream is null)
        {
            // Worth saying out loud: otherwise a packaging mistake just shows up
            // as a generic tray icon that nobody can explain.
            _log.Warn($"embedded icon '{resource}' not found; falling back to the system icon");
            return (Icon)SystemIcons.Application.Clone();
        }

        return new Icon(stream);
    }
}
