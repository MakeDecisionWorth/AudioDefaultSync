using AudioDefaultSync.Interop;

namespace AudioDefaultSync;

internal enum DeviceEventKind
{
    /// <summary>A default endpoint changed for some flow/role.</summary>
    DefaultChanged,

    /// <summary>A device appeared, vanished or changed state -- status refresh only.</summary>
    TopologyChanged,
}

internal readonly record struct DeviceEvent(
    DeviceEventKind Kind,
    EDataFlow Flow,
    ERole Role,
    string? DeviceId);

/// <summary>
/// IMMNotificationClient implementation.
///
/// These methods run on threads owned by the audio service. MSDN forbids
/// calling back into the MMDevice API from here -- doing so can deadlock -- so
/// the only thing that happens is handing the event to a queue. All
/// interpretation, name lookup and policy writing happens on the worker thread
/// in DeviceSyncService.
///
/// The instance must be kept alive by managed code for as long as it is
/// registered: COM holds an unmanaged reference the GC cannot see.
/// </summary>
internal sealed class AudioNotificationClient(Action<DeviceEvent> sink, Logger log) : IMMNotificationClient
{
    public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? defaultDeviceId) =>
        Post(new DeviceEvent(DeviceEventKind.DefaultChanged, flow, role, defaultDeviceId));

    public void OnDeviceStateChanged(string deviceId, DeviceState newState) =>
        Post(new DeviceEvent(DeviceEventKind.TopologyChanged, EDataFlow.eAll, ERole.eConsole, deviceId));

    public void OnDeviceAdded(string deviceId) =>
        Post(new DeviceEvent(DeviceEventKind.TopologyChanged, EDataFlow.eAll, ERole.eConsole, deviceId));

    public void OnDeviceRemoved(string deviceId) =>
        Post(new DeviceEvent(DeviceEventKind.TopologyChanged, EDataFlow.eAll, ERole.eConsole, deviceId));

    public void OnPropertyValueChanged(string deviceId, PropertyKey key)
    {
        // Fires constantly (volume, format, ...) and never affects defaults.
    }

    /// <summary>
    /// Nothing may escape into the COM caller: an exception crossing the CCW
    /// boundary becomes a failure HRESULT for the audio service.
    /// </summary>
    private void Post(DeviceEvent e)
    {
        try
        {
            sink(e);
        }
        catch (Exception ex)
        {
            try
            {
                log.Error("notification callback failed", ex);
            }
            catch
            {
                // Nothing left to do here.
            }
        }
    }
}
