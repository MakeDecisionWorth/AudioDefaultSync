using System.Runtime.InteropServices;

namespace AudioDefaultSync.Interop;

internal enum EDataFlow
{
    eRender = 0,
    eCapture = 1,
    eAll = 2,
}

internal enum ERole
{
    eConsole = 0,
    eMultimedia = 1,
    eCommunications = 2,
}

[Flags]
internal enum DeviceState : uint
{
    Active = 0x00000001,
    Disabled = 0x00000002,
    NotPresent = 0x00000004,
    Unplugged = 0x00000008,
    All = 0x0000000F,
}

internal static class HResult
{
    internal const int S_OK = 0;
    internal const int S_FALSE = 1;
    internal const int E_NOTFOUND = unchecked((int)0x80070490);
    internal const int E_NOINTERFACE = unchecked((int)0x80004002);
    internal const int E_POINTER = unchecked((int)0x80004003);

    internal static bool Failed(int hr) => hr < 0;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropertyKey
{
    public Guid fmtid;
    public uint pid;

    public PropertyKey(Guid formatId, uint propertyId)
    {
        fmtid = formatId;
        pid = propertyId;
    }
}

/// <summary>
/// Minimal PROPVARIANT. The union sits at offset 8 on both x86 and x64
/// (vt + 3 reserved words). Only the string cases are read here; everything
/// is released through PropVariantClear regardless of type.
/// </summary>
[StructLayout(LayoutKind.Explicit)]
internal struct PropVariant
{
    private const ushort VT_EMPTY = 0;
    private const ushort VT_LPSTR = 30;
    private const ushort VT_LPWSTR = 31;
    private const ushort VT_BSTR = 8;

    [FieldOffset(0)] public ushort vt;
    [FieldOffset(2)] public ushort wReserved1;
    [FieldOffset(4)] public ushort wReserved2;
    [FieldOffset(6)] public ushort wReserved3;
    [FieldOffset(8)] public IntPtr pointerValue;

    public readonly string? AsString() => vt switch
    {
        VT_LPWSTR or VT_BSTR => Marshal.PtrToStringUni(pointerValue),
        VT_LPSTR => Marshal.PtrToStringAnsi(pointerValue),
        _ => null,
    };

    public void Clear()
    {
        if (vt != VT_EMPTY)
        {
            Ole32.PropVariantClear(ref this);
        }
    }
}

[ComImport]
[Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig]
    int EnumAudioEndpoints(EDataFlow dataFlow, DeviceState dwStateMask, out IMMDeviceCollection ppDevices);

    [PreserveSig]
    int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice? ppEndpoint);

    [PreserveSig]
    int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice? ppDevice);

    [PreserveSig]
    int RegisterEndpointNotificationCallback(IMMNotificationClient pClient);

    [PreserveSig]
    int UnregisterEndpointNotificationCallback(IMMNotificationClient pClient);
}

[ComImport]
[Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig]
    int GetCount(out uint pcDevices);

    [PreserveSig]
    int Item(uint nDevice, out IMMDevice? ppDevice);
}

[ComImport]
[Guid("D666063F-1587-4E43-81F1-B948E807363F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig]
    int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams,
        [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);

    [PreserveSig]
    int OpenPropertyStore(uint stgmAccess, out IPropertyStore? ppProperties);

    [PreserveSig]
    int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? ppstrId);

    [PreserveSig]
    int GetState(out DeviceState pdwState);
}

[ComImport]
[Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    [PreserveSig]
    int GetCount(out uint cProps);

    [PreserveSig]
    int GetAt(uint iProp, out PropertyKey pkey);

    [PreserveSig]
    int GetValue(ref PropertyKey key, out PropVariant pv);

    [PreserveSig]
    int SetValue(ref PropertyKey key, ref PropVariant propvar);

    [PreserveSig]
    int Commit();
}

/// <summary>
/// Callback interface. Implementations must not call back into any MMDevice
/// API from these methods -- see AudioNotificationClient.
/// </summary>
[ComImport]
[Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMNotificationClient
{
    void OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, DeviceState newState);

    void OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string deviceId);

    void OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);

    void OnDefaultDeviceChanged(EDataFlow flow, ERole role,
        [MarshalAs(UnmanagedType.LPWStr)] string? defaultDeviceId);

    void OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, PropertyKey key);
}

internal static class Ole32
{
    internal const uint CLSCTX_INPROC_SERVER = 0x1;
    internal const uint CLSCTX_ALL = 0x17;
    internal const uint STGM_READ = 0x0;

    [DllImport("ole32.dll", ExactSpelling = true)]
    internal static extern int CoCreateInstance(
        ref Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        ref Guid riid,
        [MarshalAs(UnmanagedType.IUnknown)] out object? ppv);

    [DllImport("ole32.dll", ExactSpelling = true)]
    internal static extern int PropVariantClear(ref PropVariant pvar);

    internal static T CreateInstance<T>(Guid clsid, Guid iid)
    {
        int hr = TryCreateInstance(clsid, iid, out T? instance);
        if (HResult.Failed(hr) || instance is null)
        {
            Marshal.ThrowExceptionForHR(hr);
            throw new InvalidOperationException($"CoCreateInstance({clsid}) returned null.");
        }

        return instance;
    }

    /// <summary>
    /// Activation that reports the HRESULT instead of throwing, so callers can
    /// probe several CLSID/IID pairs without exception control flow.
    /// </summary>
    internal static int TryCreateInstance<T>(Guid clsid, Guid iid, out T? instance)
    {
        instance = default;
        int hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_ALL, ref iid, out object? obj);
        if (HResult.Failed(hr) || obj is null)
        {
            return HResult.Failed(hr) ? hr : HResult.E_POINTER;
        }

        try
        {
            instance = (T)obj;
            return HResult.S_OK;
        }
        catch (InvalidCastException)
        {
            Marshal.ReleaseComObject(obj);
            return HResult.E_NOINTERFACE;
        }
    }
}
