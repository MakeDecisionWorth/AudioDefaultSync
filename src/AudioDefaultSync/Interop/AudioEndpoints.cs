using System.Runtime.InteropServices;

namespace AudioDefaultSync.Interop;

internal sealed record AudioEndpoint(string Id, string Name, EDataFlow Flow, DeviceState State)
{
    public override string ToString() => Name;
}

/// <summary>
/// Thin convenience layer over IMMDeviceEnumerator.
///
/// Every instance is bound to the thread that constructed it: MMDevice objects
/// are apartment-sensitive, and this app deliberately keeps all of them on one
/// dedicated MTA worker thread rather than marshalling proxies around.
/// </summary>
internal sealed class AudioEndpointEnumerator
{
    private readonly IMMDeviceEnumerator _enumerator;

    public AudioEndpointEnumerator()
    {
        _enumerator = Ole32.CreateInstance<IMMDeviceEnumerator>(
            Guids.CLSID_MMDeviceEnumerator, Guids.IID_IMMDeviceEnumerator);
    }

    public IReadOnlyList<AudioEndpoint> GetEndpoints(EDataFlow flow, DeviceState stateMask = DeviceState.All)
    {
        int hr = _enumerator.EnumAudioEndpoints(flow, stateMask, out IMMDeviceCollection collection);
        Check(hr, nameof(IMMDeviceEnumerator.EnumAudioEndpoints));

        try
        {
            Check(collection.GetCount(out uint count), nameof(IMMDeviceCollection.GetCount));

            var result = new List<AudioEndpoint>((int)count);
            for (uint i = 0; i < count; i++)
            {
                Check(collection.Item(i, out IMMDevice? device), nameof(IMMDeviceCollection.Item));
                if (device is null)
                {
                    continue;
                }

                try
                {
                    var endpoint = Describe(device, flow);
                    if (endpoint is not null)
                    {
                        result.Add(endpoint);
                    }
                }
                finally
                {
                    Release(device);
                }
            }

            return result;
        }
        finally
        {
            Release(collection);
        }
    }

    /// <summary>
    /// Current default for the given flow/role, or null when the system has no
    /// device for it (E_NOTFOUND -- e.g. every endpoint unplugged).
    /// </summary>
    public AudioEndpoint? GetDefault(EDataFlow flow, ERole role)
    {
        int hr = _enumerator.GetDefaultAudioEndpoint(flow, role, out IMMDevice? device);
        if (hr == HResult.E_NOTFOUND || device is null)
        {
            return null;
        }

        Check(hr, nameof(IMMDeviceEnumerator.GetDefaultAudioEndpoint));

        try
        {
            return Describe(device, flow);
        }
        finally
        {
            Release(device);
        }
    }

    /// <summary>Default device id only -- avoids opening a property store.</summary>
    public string? GetDefaultId(EDataFlow flow, ERole role)
    {
        int hr = _enumerator.GetDefaultAudioEndpoint(flow, role, out IMMDevice? device);
        if (hr == HResult.E_NOTFOUND || device is null)
        {
            return null;
        }

        Check(hr, nameof(IMMDeviceEnumerator.GetDefaultAudioEndpoint));

        try
        {
            return device.GetId(out string? id) == HResult.S_OK ? id : null;
        }
        finally
        {
            Release(device);
        }
    }

    /// <summary>
    /// Friendly name for an id. Returns null when the device has disappeared,
    /// which is normal for the "old device" side of an unplug event.
    /// </summary>
    public string? TryGetName(string deviceId)
    {
        if (_enumerator.GetDevice(deviceId, out IMMDevice? device) != HResult.S_OK || device is null)
        {
            return null;
        }

        try
        {
            return ReadFriendlyName(device);
        }
        finally
        {
            Release(device);
        }
    }

    public void RegisterCallback(IMMNotificationClient client) =>
        Check(_enumerator.RegisterEndpointNotificationCallback(client),
            nameof(IMMDeviceEnumerator.RegisterEndpointNotificationCallback));

    public void UnregisterCallback(IMMNotificationClient client) =>
        Check(_enumerator.UnregisterEndpointNotificationCallback(client),
            nameof(IMMDeviceEnumerator.UnregisterEndpointNotificationCallback));

    private static AudioEndpoint? Describe(IMMDevice device, EDataFlow flow)
    {
        if (device.GetId(out string? id) != HResult.S_OK || string.IsNullOrEmpty(id))
        {
            return null;
        }

        device.GetState(out DeviceState state);
        return new AudioEndpoint(id, ReadFriendlyName(device) ?? id, flow, state);
    }

    private static string? ReadFriendlyName(IMMDevice device)
    {
        if (device.OpenPropertyStore(Ole32.STGM_READ, out IPropertyStore? store) != HResult.S_OK || store is null)
        {
            return null;
        }

        try
        {
            var key = Guids.PKEY_Device_FriendlyName;
            if (store.GetValue(ref key, out PropVariant value) != HResult.S_OK)
            {
                return null;
            }

            try
            {
                return value.AsString();
            }
            finally
            {
                value.Clear();
            }
        }
        finally
        {
            Release(store);
        }
    }

    private static void Release(object comObject)
    {
        if (Marshal.IsComObject(comObject))
        {
            Marshal.ReleaseComObject(comObject);
        }
    }

    private static void Check(int hr, string what)
    {
        if (HResult.Failed(hr))
        {
            throw new COMException($"{what} failed (0x{hr:X8}).", hr);
        }
    }
}
