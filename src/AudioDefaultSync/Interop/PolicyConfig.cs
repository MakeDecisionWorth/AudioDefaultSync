using System.Runtime.InteropServices;

namespace AudioDefaultSync.Interop;

/// <summary>
/// Undocumented interface exposed by CLSID_PolicyConfigClient. Only
/// SetDefaultEndpoint is ever called; the preceding methods exist purely to
/// occupy their vtable slots, so their declared signatures are irrelevant but
/// their *count and order* are not.
/// </summary>
[ComImport]
[Guid("F8679F50-850A-4B0C-B6B0-B4A1A0A24AAE")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPolicyConfig
{
    [PreserveSig] int GetMixFormat();
    [PreserveSig] int GetDeviceFormat();
    [PreserveSig] int ResetDeviceFormat();
    [PreserveSig] int SetDeviceFormat();
    [PreserveSig] int GetProcessingPeriod();
    [PreserveSig] int SetProcessingPeriod();
    [PreserveSig] int GetShareMode();
    [PreserveSig] int SetShareMode();
    [PreserveSig] int GetPropertyValue();
    [PreserveSig] int SetPropertyValue();

    [PreserveSig]
    int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, ERole eRole);

    [PreserveSig] int SetEndpointVisibility();
}

/// <summary>
/// Vista-era variant of the same object: no ResetDeviceFormat, so every method
/// after it shifts up one slot.
/// </summary>
[ComImport]
[Guid("568B9108-44BF-40B4-9006-86AFE5B5A620")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPolicyConfigVista
{
    [PreserveSig] int GetMixFormat();
    [PreserveSig] int GetDeviceFormat();
    [PreserveSig] int SetDeviceFormat();
    [PreserveSig] int GetProcessingPeriod();
    [PreserveSig] int SetProcessingPeriod();
    [PreserveSig] int GetShareMode();
    [PreserveSig] int SetShareMode();
    [PreserveSig] int GetPropertyValue();
    [PreserveSig] int SetPropertyValue();

    [PreserveSig]
    int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId, ERole eRole);

    [PreserveSig] int SetEndpointVisibility();
}

/// <summary>
/// Wraps whichever policy-config flavour this machine exposes.
/// Must be created and used on a single COM-initialised thread.
/// </summary>
internal sealed class PolicyConfigClient
{
    private readonly IPolicyConfig? _modern;
    private readonly IPolicyConfigVista? _vista;

    /// <summary>Which CLSID/IID pair the machine accepted -- logged at startup.</summary>
    public string InterfaceName { get; }

    private PolicyConfigClient(IPolicyConfig? modern, IPolicyConfigVista? vista, string interfaceName)
    {
        _modern = modern;
        _vista = vista;
        InterfaceName = interfaceName;
    }

    /// <summary>
    /// Walks the known coclass/interface pairs in preference order. Which pair
    /// works depends on the Windows build (see Guids.cs), so all four are tried
    /// before giving up.
    /// </summary>
    public static PolicyConfigClient Create()
    {
        var attempts = new List<string>();

        foreach (var (clsid, clsidName) in new[]
                 {
                     (Guids.CLSID_PolicyConfigClient, nameof(Guids.CLSID_PolicyConfigClient)),
                     (Guids.CLSID_PolicyConfigVistaClient, nameof(Guids.CLSID_PolicyConfigVistaClient)),
                 })
        {
            int hr = Ole32.TryCreateInstance(clsid, Guids.IID_IPolicyConfig, out IPolicyConfig? modern);
            if (hr == HResult.S_OK && modern is not null)
            {
                return new PolicyConfigClient(modern, null, $"{clsidName} + {nameof(IPolicyConfig)}");
            }

            attempts.Add($"{clsidName}+{nameof(IPolicyConfig)}=0x{hr:X8}");

            hr = Ole32.TryCreateInstance(clsid, Guids.IID_IPolicyConfigVista, out IPolicyConfigVista? vista);
            if (hr == HResult.S_OK && vista is not null)
            {
                return new PolicyConfigClient(null, vista, $"{clsidName} + {nameof(IPolicyConfigVista)}");
            }

            attempts.Add($"{clsidName}+{nameof(IPolicyConfigVista)}=0x{hr:X8}");
        }

        throw new NotSupportedException(
            "No usable IPolicyConfig interface on this system. Tried: " + string.Join(", ", attempts));
    }

    /// <summary>Returns the raw HRESULT so callers can log failures verbatim.</summary>
    public int SetDefaultEndpoint(string deviceId, ERole role)
    {
        ArgumentException.ThrowIfNullOrEmpty(deviceId);

        return _modern is not null
            ? _modern.SetDefaultEndpoint(deviceId, role)
            : _vista!.SetDefaultEndpoint(deviceId, role);
    }
}
