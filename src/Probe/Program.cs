using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using AudioDefaultSync.Interop;

namespace AudioDefaultSync.Probe;

/// <summary>
/// Diagnostic tool. Verifies the COM interop independently of the tray app and
/// doubles as the "print the current device for all three roles" utility the
/// acceptance tests call for.
///
///   list      -- endpoints plus the current default for every flow x role
///   listen    -- print IMMNotificationClient events until Enter is pressed
///   watch     -- listen, but stop after --seconds N (for unattended runs)
///   set       -- set &lt;render|capture&gt; &lt;role&gt; &lt;deviceId|index&gt;
///   selftest  -- exercise IPolicyConfig.SetDefaultEndpoint and restore state
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        string command = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        try
        {
            return command switch
            {
                "list" => List(),
                "defaults" => Defaults(),
                "listen" => Listen(TimeSpan.FromDays(1)),
                "watch" => Listen(TimeSpan.FromSeconds(ParseSeconds(args))),
                "set" => Set(args),
                "selftest" => SelfTest(),
                "diag" => Diagnostics.Run(),
                _ => Usage(),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAILED: {ex.GetType().Name}: {ex.Message}");
            if (ex is COMException com)
            {
                Console.Error.WriteLine($"        HRESULT 0x{com.HResult:X8}");
            }

            return 1;
        }
    }

    private static int Usage()
    {
        Console.WriteLine("usage: AudioDefaultSync.Probe [list|listen|watch --seconds N|set <flow> <role> <id|index>|selftest]");
        return 2;
    }

    private static int ParseSeconds(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] is "--seconds" or "-s" && int.TryParse(args[i + 1], out int value))
            {
                return value;
            }
        }

        return 30;
    }

    // ---------------------------------------------------------------- list

    private static int List()
    {
        var enumerator = new AudioEndpointEnumerator();
        Console.WriteLine($"Apartment: {Thread.CurrentThread.GetApartmentState()}");
        Console.WriteLine();

        foreach (var flow in new[] { EDataFlow.eRender, EDataFlow.eCapture })
        {
            Console.WriteLine($"=== {flow} ===");
            var endpoints = enumerator.GetEndpoints(flow);
            for (int i = 0; i < endpoints.Count; i++)
            {
                var e = endpoints[i];
                Console.WriteLine($"  [{i}] {e.Name}");
                Console.WriteLine($"      state={e.State}");
                Console.WriteLine($"      id={e.Id}");
            }

            Console.WriteLine("  -- defaults --");
            foreach (var role in new[] { ERole.eConsole, ERole.eMultimedia, ERole.eCommunications })
            {
                var def = enumerator.GetDefault(flow, role);
                Console.WriteLine($"  {role,-16} {def?.Name ?? "(none)"}");
                Console.WriteLine($"  {"",-16} {def?.Id ?? "-"}");
            }

            Console.WriteLine();
        }

        return 0;
    }

    /// <summary>Compact one-line-per-role view, for eyeballing sync state.</summary>
    private static int Defaults()
    {
        var enumerator = new AudioEndpointEnumerator();
        foreach (var flow in new[] { EDataFlow.eRender, EDataFlow.eCapture })
        {
            foreach (var role in new[] { ERole.eConsole, ERole.eMultimedia, ERole.eCommunications })
            {
                Console.WriteLine($"{flow,-9} {role,-16} {enumerator.GetDefault(flow, role)?.Name ?? "(none)"}");
            }
        }

        return 0;
    }

    // -------------------------------------------------------------- listen

    private static int Listen(TimeSpan duration)
    {
        var enumerator = new AudioEndpointEnumerator();
        var events = new BlockingCollection<string>();

        // Kept in a local that outlives the loop: the COM side holds only a raw
        // pointer, so dropping the managed reference would let the GC collect it.
        var client = new PrintingNotificationClient(events);
        enumerator.RegisterCallback(client);
        Console.WriteLine($"Listening for {duration.TotalSeconds:F0}s. Change the default device now (Enter to stop early).");
        Console.WriteLine($"{"time",-13} {"event",-22} detail");

        var stop = new CancellationTokenSource(duration);
        var reader = Task.Run(() =>
        {
            if (!Console.IsInputRedirected)
            {
                Console.ReadLine();
                stop.Cancel();
            }
        });

        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (!events.TryTake(out string? line, 200))
                {
                    continue;
                }

                Console.WriteLine(line);

                // Name resolution happens here, on this thread -- never inside
                // the callback, where calling back into MMDevice can deadlock.
                if (line.Contains("id=") && !line.Contains("id=(null)"))
                {
                    string id = line[(line.IndexOf("id=", StringComparison.Ordinal) + 3)..].Trim();
                    string? name = enumerator.TryGetName(id);
                    if (name is not null)
                    {
                        Console.WriteLine($"{"",-13} {"",-22}   -> {name}");
                    }
                }
            }
        }
        finally
        {
            enumerator.UnregisterCallback(client);
            GC.KeepAlive(client);
        }

        Console.WriteLine("stopped.");
        return 0;
    }

    private sealed class PrintingNotificationClient(BlockingCollection<string> sink) : IMMNotificationClient
    {
        private static string Stamp => DateTime.Now.ToString("HH:mm:ss.fff");

        public void OnDeviceStateChanged(string deviceId, DeviceState newState) =>
            sink.Add($"{Stamp,-13} {"StateChanged",-22} {newState} id={deviceId}");

        public void OnDeviceAdded(string deviceId) =>
            sink.Add($"{Stamp,-13} {"DeviceAdded",-22} id={deviceId}");

        public void OnDeviceRemoved(string deviceId) =>
            sink.Add($"{Stamp,-13} {"DeviceRemoved",-22} id={deviceId}");

        public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? defaultDeviceId) =>
            sink.Add($"{Stamp,-13} {"DefaultDeviceChanged",-22} {flow}/{role} id={defaultDeviceId ?? "(null)"}");

        public void OnPropertyValueChanged(string deviceId, PropertyKey key)
        {
            // Extremely chatty (volume, format, ...). Ignored.
        }
    }

    // ----------------------------------------------------------------- set

    private static int Set(string[] args)
    {
        if (args.Length < 4)
        {
            return Usage();
        }

        EDataFlow flow = args[1].ToLowerInvariant() switch
        {
            "render" or "out" or "output" => EDataFlow.eRender,
            "capture" or "in" or "input" => EDataFlow.eCapture,
            _ => throw new ArgumentException($"unknown flow '{args[1]}'"),
        };

        ERole role = args[2].ToLowerInvariant() switch
        {
            "console" => ERole.eConsole,
            "multimedia" => ERole.eMultimedia,
            "communications" or "comms" => ERole.eCommunications,
            _ => throw new ArgumentException($"unknown role '{args[2]}'"),
        };

        var enumerator = new AudioEndpointEnumerator();
        string target = args[3];
        if (int.TryParse(target, out int index))
        {
            var endpoints = enumerator.GetEndpoints(flow, DeviceState.Active);
            if (index < 0 || index >= endpoints.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(args), $"index {index} out of range (0..{endpoints.Count - 1})");
            }

            target = endpoints[index].Id;
        }

        var policy = PolicyConfigClient.Create();
        Console.WriteLine($"using {policy.InterfaceName}");
        int hr = policy.SetDefaultEndpoint(target, role);
        Console.WriteLine($"SetDefaultEndpoint({role}) -> 0x{hr:X8}");
        Console.WriteLine($"now: {enumerator.GetDefault(flow, role)?.Name ?? "(none)"}");
        return HResult.Failed(hr) ? 1 : 0;
    }

    // ------------------------------------------------------------ selftest

    /// <summary>
    /// Proves the CLSID/IID/vtable slot are right by actually moving the
    /// communications default to a different device, reading it back, and
    /// putting it where it was. Anything less can pass on a wrong vtable slot.
    /// </summary>
    private static int SelfTest()
    {
        var enumerator = new AudioEndpointEnumerator();

        PolicyConfigClient policy;
        try
        {
            policy = PolicyConfigClient.Create();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL  could not create PolicyConfigClient: {ex.Message}");
            return 1;
        }

        Console.WriteLine($"PASS  CLSID_PolicyConfigClient activated as {policy.InterfaceName}");

        bool ok = true;
        foreach (var flow in new[] { EDataFlow.eRender, EDataFlow.eCapture })
        {
            ok &= SelfTestFlow(enumerator, policy, flow);
        }

        Console.WriteLine();
        Console.WriteLine(ok ? "SELFTEST PASSED" : "SELFTEST FAILED");
        return ok ? 0 : 1;
    }

    private static bool SelfTestFlow(AudioEndpointEnumerator enumerator, PolicyConfigClient policy, EDataFlow flow)
    {
        Console.WriteLine();
        Console.WriteLine($"--- {flow} ---");

        var active = enumerator.GetEndpoints(flow, DeviceState.Active);
        if (active.Count == 0)
        {
            Console.WriteLine("SKIP  no active endpoints");
            return true;
        }

        string? original = enumerator.GetDefaultId(flow, ERole.eCommunications);
        if (original is null)
        {
            Console.WriteLine("SKIP  no current communications default");
            return true;
        }

        var target = active.FirstOrDefault(e => !string.Equals(e.Id, original, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            Console.WriteLine($"WEAK  only one active endpoint ({active[0].Name}); re-setting it to itself");
            int selfHr = policy.SetDefaultEndpoint(original, ERole.eCommunications);
            Console.WriteLine($"      SetDefaultEndpoint -> 0x{selfHr:X8}");
            return !HResult.Failed(selfHr);
        }

        Console.WriteLine($"      original comms default: {enumerator.TryGetName(original) ?? original}");
        Console.WriteLine($"      switching to:           {target.Name}");

        int hr = policy.SetDefaultEndpoint(target.Id, ERole.eCommunications);
        Console.WriteLine($"      SetDefaultEndpoint -> 0x{hr:X8}");
        if (HResult.Failed(hr))
        {
            return false;
        }

        // The change is synchronous from the caller's point of view, but give
        // the audio service a beat before reading it back.
        Thread.Sleep(150);
        string? readBack = enumerator.GetDefaultId(flow, ERole.eCommunications);
        bool applied = string.Equals(readBack, target.Id, StringComparison.OrdinalIgnoreCase);
        Console.WriteLine(applied
            ? "PASS  read-back matches -- vtable slot is correct"
            : $"FAIL  read-back is {enumerator.TryGetName(readBack ?? "") ?? readBack ?? "(none)"}, expected {target.Name}");

        int restoreHr = policy.SetDefaultEndpoint(original, ERole.eCommunications);
        Thread.Sleep(150);
        string? restored = enumerator.GetDefaultId(flow, ERole.eCommunications);
        bool restoredOk = string.Equals(restored, original, StringComparison.OrdinalIgnoreCase);
        Console.WriteLine(restoredOk
            ? "PASS  original communications default restored"
            : $"WARN  restore returned 0x{restoreHr:X8}; comms default is now {enumerator.TryGetName(restored ?? "") ?? "(none)"}");

        return applied && restoredOk;
    }
}
