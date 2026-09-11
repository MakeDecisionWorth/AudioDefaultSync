using System.Runtime.InteropServices;
using AudioDefaultSync.Interop;

namespace AudioDefaultSync.Probe;

/// <summary>
/// Raw CoCreateInstance probing. Deliberately works in IntPtr rather than RCWs
/// so the reported HRESULT is the one COM returned, with no managed cast in the
/// way to disguise it.
/// </summary>
internal static class Diagnostics
{
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(
        ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

    private static readonly Guid IID_IUnknown = new("00000000-0000-0000-C000-000000000046");

    private static readonly (string Name, Guid Value)[] Clsids =
    [
        ("CLSID_PolicyConfigClient       ", new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")),
        ("CLSID_PolicyConfigVistaClient  ", new Guid("294935CE-F637-4E7C-A41B-AB255460B862")),
    ];

    private static readonly (string Name, Guid Value)[] Iids =
    [
        ("IID_IUnknown          ", IID_IUnknown),
        ("IID_IPolicyConfig     ", new Guid("F8679F50-850A-4B0C-B6B0-B4A1A0A24AAE")),
        ("IID_IPolicyConfigVista", new Guid("568B9108-44BF-40B4-9006-86AFE5B5A620")),
        ("IID_IPolicyConfig1    ", new Guid("00000000-0000-0000-0000-000000000000")), // placeholder, skipped
    ];

    internal static int Run()
    {
        Console.WriteLine($"Apartment: {Thread.CurrentThread.GetApartmentState()}");
        Console.WriteLine();

        foreach (var (clsidName, clsid) in Clsids)
        {
            Console.WriteLine($"{clsidName} {{{clsid}}}");
            foreach (var (iidName, iid) in Iids)
            {
                if (iid == Guid.Empty)
                {
                    continue;
                }

                Guid c = clsid;
                Guid i = iid;
                int hr = CoCreateInstance(ref c, IntPtr.Zero, Ole32.CLSCTX_ALL, ref i, out IntPtr ppv);
                string verdict = hr == 0 ? "OK  " : "fail";
                Console.WriteLine($"   {iidName}  {verdict}  hr=0x{hr:X8}  {Describe(hr)}");

                if (ppv != IntPtr.Zero)
                {
                    ProbeVtable(ppv, iidName);
                    Marshal.Release(ppv);
                }
            }

            Console.WriteLine();
        }

        return 0;
    }

    /// <summary>Report how many entries the vtable plausibly has, for slot sanity.</summary>
    private static void ProbeVtable(IntPtr punk, string iidName)
    {
        IntPtr vtbl = Marshal.ReadIntPtr(punk);
        Console.WriteLine($"      vtable={vtbl:X}  slot[3]={Marshal.ReadIntPtr(vtbl, 3 * IntPtr.Size):X} ({iidName.Trim()} first method after IUnknown)");
    }

    private static string Describe(int hr) => hr switch
    {
        0 => "S_OK",
        unchecked((int)0x80004002) => "E_NOINTERFACE",
        unchecked((int)0x80040154) => "REGDB_E_CLASSNOTREG",
        unchecked((int)0x80070005) => "E_ACCESSDENIED",
        unchecked((int)0x800401F0) => "CO_E_NOTINITIALIZED",
        unchecked((int)0x80040155) => "REGDB_E_IIDNOTREG",
        _ => "",
    };
}
