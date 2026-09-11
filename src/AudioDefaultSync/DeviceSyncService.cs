using System.Collections.Concurrent;
using System.Diagnostics;
using AudioDefaultSync.Interop;

namespace AudioDefaultSync;

internal sealed record SyncStatus(bool Running, bool Paused, string? RenderName, string? CaptureName, string? Error);

internal sealed record SyncPerformed(EDataFlow Flow, string DeviceName);

/// <summary>
/// Watches the multimedia default endpoint and drags the communications
/// endpoint along behind it, per flow.
///
/// Everything COM-related lives on one dedicated MTA thread. The UI thread only
/// ever sets flags and reads events; it never touches an MMDevice object.
/// </summary>
internal sealed class DeviceSyncService : IDisposable
{
    /// <summary>
    /// Quiet period before a burst is acted on. One user-visible device change
    /// produces several notifications (measured: eConsole and eMultimedia both
    /// fire for a single write, twice over), and unplugging a device makes
    /// Windows hop between defaults several times in a row.
    /// </summary>
    private const int DebounceMs = 250;

    /// <summary>
    /// How long a device id we wrote ourselves is ignored if it comes back at
    /// us. Belt and braces: the role filter already prevents the loop, this
    /// catches the case where a future Windows build reports our write as a
    /// multimedia change too.
    /// </summary>
    private static readonly TimeSpan SelfWriteWindow = TimeSpan.FromSeconds(2);

    private static readonly EDataFlow[] Flows = [EDataFlow.eRender, EDataFlow.eCapture];

    private readonly BlockingCollection<DeviceEvent> _queue = new();
    private readonly Dictionary<EDataFlow, (string Id, long Timestamp)> _selfWrites = new();
    private readonly Logger _log;
    private readonly CancellationTokenSource _stop = new();

    // Worker-thread-only state. Created on that thread, used only from it.
    private AudioEndpointEnumerator? _enumerator;
    private PolicyConfigClient? _policy;

    // Strong reference for as long as the callback is registered, otherwise the
    // GC collects the object out from under COM and events stop silently.
    private AudioNotificationClient? _client;

    private Thread? _worker;
    private volatile bool _paused;
    private int _disposed;

    public DeviceSyncService(Logger log, bool startPaused)
    {
        _log = log;
        _paused = startPaused;
    }

    public event EventHandler<SyncStatus>? StatusChanged;

    public event EventHandler<SyncPerformed>? Synced;

    public bool Paused
    {
        get => _paused;
        set
        {
            if (_paused == value)
            {
                return;
            }

            _paused = value;
            _log.Info(value ? "sync paused by user" : "sync resumed by user");

            // Refresh the tray text from the worker thread, where COM is legal.
            RequestStatusRefresh();
        }
    }

    public void Start()
    {
        _worker = new Thread(WorkerLoop)
        {
            Name = "AudioDefaultSync.Worker",
            IsBackground = true,
        };

        // MTA: the audio service delivers notifications on MTA threads, so
        // living in the same apartment avoids proxy marshalling entirely.
        _worker.SetApartmentState(ApartmentState.MTA);
        _worker.Start();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stop.Cancel();
        _queue.CompleteAdding();

        // Give the worker a moment to unregister the callback before the
        // process goes away.
        _worker?.Join(TimeSpan.FromSeconds(3));
        _stop.Dispose();
        _queue.Dispose();
    }

    private void RequestStatusRefresh()
    {
        if (!_queue.IsAddingCompleted)
        {
            try
            {
                _queue.Add(new DeviceEvent(DeviceEventKind.TopologyChanged, EDataFlow.eAll, ERole.eConsole, null));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                // Queue closed during shutdown.
            }
        }
    }

    // ------------------------------------------------------------- worker

    private void WorkerLoop()
    {
        try
        {
            _enumerator = new AudioEndpointEnumerator();
            _policy = PolicyConfigClient.Create();
            _log.Info($"policy config interface: {_policy.InterfaceName}");

            _client = new AudioNotificationClient(Enqueue, _log);
            _enumerator.RegisterCallback(_client);
            _log.Info("endpoint notification callback registered");
            _log.Info($"defaults at start: {DescribeDefaults(_enumerator)}");

            PublishStatus();
            ProcessEvents();
        }
        catch (Exception ex)
        {
            _log.Error("sync worker stopped", ex);
            StatusChanged?.Invoke(this, new SyncStatus(false, _paused, null, null, ex.Message));
        }
        finally
        {
            Unregister();
        }
    }

    private void Enqueue(DeviceEvent e)
    {
        if (_queue.IsAddingCompleted)
        {
            return;
        }

        try
        {
            _queue.Add(e);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // A callback can still be in flight while the queue is torn down;
            // dropping the event is exactly the right thing to do here.
        }
    }

    /// <summary>
    /// Collects a burst of events, then acts once per flow on the last
    /// multimedia change seen in that burst.
    /// </summary>
    private void ProcessEvents()
    {
        var pending = new Dictionary<EDataFlow, DeviceEvent>();
        CancellationToken token = _stop.Token;

        while (!token.IsCancellationRequested)
        {
            DeviceEvent first;
            try
            {
                if (!_queue.TryTake(out first, Timeout.Infinite, token))
                {
                    break;
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            {
                break;
            }

            pending.Clear();
            bool refreshOnly = true;
            Record(first, pending, ref refreshOnly);

            // Drain until the notifications go quiet. Events of every role
            // extend the window, but only multimedia changes get acted on.
            try
            {
                while (_queue.TryTake(out DeviceEvent next, DebounceMs, token))
                {
                    Record(next, pending, ref refreshOnly);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            {
                break;
            }

            foreach (DeviceEvent e in pending.Values)
            {
                try
                {
                    Synchronise(e);
                }
                catch (Exception ex)
                {
                    _log.Error($"sync for {e.Flow} failed", ex);
                }
            }

            if (pending.Count > 0 || refreshOnly)
            {
                PublishStatus();
            }
        }
    }

    private void Record(DeviceEvent e, Dictionary<EDataFlow, DeviceEvent> pending, ref bool refreshOnly)
    {
        if (e.Kind != DeviceEventKind.DefaultChanged)
        {
            return;
        }

        _log.Info($"event  {e.Flow}/{e.Role}  id={e.DeviceId ?? "(null)"}");

        // Only the multimedia role is authoritative. eConsole moves in lockstep
        // with it, and reacting to eCommunications is what would create a loop.
        if (e.Role == ERole.eMultimedia)
        {
            pending[e.Flow] = e;
            refreshOnly = false;
        }
    }

    private void Synchronise(DeviceEvent e)
    {
        if (_enumerator is null || _policy is null)
        {
            return;
        }

        // No usable device on the system: Windows passes null here.
        if (string.IsNullOrEmpty(e.DeviceId))
        {
            _log.Info($"{e.Flow}: default cleared (no device), nothing to sync");
            return;
        }

        if (_paused)
        {
            _log.Info($"{e.Flow}: paused, ignoring change to {Name(e.DeviceId)}");
            return;
        }

        if (WasWrittenByUs(e.Flow, e.DeviceId))
        {
            _log.Info($"{e.Flow}: ignoring echo of our own write");
            return;
        }

        string? currentComms = _enumerator.GetDefaultId(e.Flow, ERole.eCommunications);
        if (string.Equals(currentComms, e.DeviceId, StringComparison.OrdinalIgnoreCase))
        {
            _log.Info($"{e.Flow}: communications already on {Name(e.DeviceId)}, no action");
            return;
        }

        string newName = Name(e.DeviceId);
        string oldName = currentComms is null ? "(none)" : Name(currentComms);

        // Recorded before the call: the notification can reach us on another
        // thread before SetDefaultEndpoint has even returned.
        RememberSelfWrite(e.Flow, e.DeviceId);

        int hr = _policy.SetDefaultEndpoint(e.DeviceId, ERole.eCommunications);
        if (HResult.Failed(hr))
        {
            _log.Error($"{e.Flow}: SetDefaultEndpoint({newName}) failed with 0x{hr:X8}");
            return;
        }

        _log.Info($"{e.Flow}: communications {oldName} -> {newName} (0x{hr:X8})");
        Synced?.Invoke(this, new SyncPerformed(e.Flow, newName));
    }

    private void RememberSelfWrite(EDataFlow flow, string deviceId)
    {
        lock (_selfWrites)
        {
            _selfWrites[flow] = (deviceId, Stopwatch.GetTimestamp());
        }
    }

    private bool WasWrittenByUs(EDataFlow flow, string deviceId)
    {
        lock (_selfWrites)
        {
            if (!_selfWrites.TryGetValue(flow, out var entry))
            {
                return false;
            }

            if (Stopwatch.GetElapsedTime(entry.Timestamp) > SelfWriteWindow)
            {
                _selfWrites.Remove(flow);
                return false;
            }

            return string.Equals(entry.Id, deviceId, StringComparison.OrdinalIgnoreCase);
        }
    }

    private string Name(string deviceId) => _enumerator?.TryGetName(deviceId) ?? deviceId;

    private void PublishStatus()
    {
        if (_enumerator is null)
        {
            return;
        }

        try
        {
            string? render = _enumerator.GetDefault(EDataFlow.eRender, ERole.eMultimedia)?.Name;
            string? capture = _enumerator.GetDefault(EDataFlow.eCapture, ERole.eMultimedia)?.Name;
            StatusChanged?.Invoke(this, new SyncStatus(true, _paused, render, capture, null));
        }
        catch (Exception ex)
        {
            _log.Error("could not read current defaults", ex);
        }
    }

    /// <summary>
    /// Required before exit: leaving a callback registered on a dead object is
    /// how the audio service ends up calling into freed memory.
    /// </summary>
    private void Unregister()
    {
        if (_enumerator is null || _client is null)
        {
            return;
        }

        try
        {
            _enumerator.UnregisterCallback(_client);
            _log.Info("endpoint notification callback unregistered");
        }
        catch (Exception ex)
        {
            _log.Error("unregister failed", ex);
        }
        finally
        {
            GC.KeepAlive(_client);
            _client = null;
        }
    }

    /// <summary>Current defaults for every flow/role -- used by the log-on-start dump.</summary>
    internal static string DescribeDefaults(AudioEndpointEnumerator enumerator)
    {
        var lines = new List<string>();
        foreach (EDataFlow flow in Flows)
        {
            foreach (ERole role in new[] { ERole.eMultimedia, ERole.eCommunications })
            {
                lines.Add($"{flow}/{role}={enumerator.GetDefault(flow, role)?.Name ?? "(none)"}");
            }
        }

        return string.Join("; ", lines);
    }
}
