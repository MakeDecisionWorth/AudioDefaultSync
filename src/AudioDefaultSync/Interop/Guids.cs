namespace AudioDefaultSync.Interop;

/// <summary>
/// CLSIDs / IIDs used by the audio endpoint interop.
///
/// Verified against the public MMDeviceAPI.h/MMDeviceAPI.idl values and the
/// reference implementations that use the undocumented IPolicyConfig
/// (EarTrumpet, AudioDeviceCmdlets, EndPointController).
/// </summary>
internal static class Guids
{
    // ---- Documented (mmdeviceapi.h) ----
    internal static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    internal static readonly Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    internal static readonly Guid IID_IMMDevice = new("D666063F-1587-4E43-81F1-B948E807363F");
    internal static readonly Guid IID_IMMDeviceCollection = new("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E");
    internal static readonly Guid IID_IMMNotificationClient = new("7991EEC9-7E89-4D85-8390-6C703CEC60C0");
    internal static readonly Guid IID_IPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");

    // ---- Undocumented: policy config (audiosrv / AudioSes.dll) ----
    //
    // There are two coclasses, and which interface each one hands out varies by
    // Windows build. Measured on Windows 11 26200 (x64):
    //
    //   CLSID_PolicyConfigClient      + IPolicyConfig       -> E_NOINTERFACE
    //   CLSID_PolicyConfigClient      + IPolicyConfigVista  -> E_NOINTERFACE
    //   CLSID_PolicyConfigVistaClient + IPolicyConfigVista  -> S_OK
    //
    // So the fallback has to walk CLSID/IID *pairs*, not just interfaces.
    // See PolicyConfigClient.Create.
    internal static readonly Guid CLSID_PolicyConfigClient = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    internal static readonly Guid CLSID_PolicyConfigVistaClient = new("294935CE-F637-4E7C-A41B-AB255460B862");
    internal static readonly Guid IID_IPolicyConfig = new("F8679F50-850A-4B0C-B6B0-B4A1A0A24AAE");
    internal static readonly Guid IID_IPolicyConfigVista = new("568B9108-44BF-40B4-9006-86AFE5B5A620");

    // PKEY_Device_FriendlyName, functiondiscoverykeys_devpkey.h
    internal static readonly PropertyKey PKEY_Device_FriendlyName =
        new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

    // PKEY_DeviceInterface_FriendlyName -- the adapter name ("Realtek(R) Audio"),
    // used only as a fallback when the endpoint name is unavailable.
    internal static readonly PropertyKey PKEY_DeviceInterface_FriendlyName =
        new(new Guid("026E516E-B814-414B-83CD-856D6FEF4822"), 2);
}
