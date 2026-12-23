using System.Diagnostics;
using SteelplayBridge.Output;

namespace SteelplayBridge;

/// <summary>
/// End-to-end check on the real machine: profile + scripted stick push → runtime → ViGEm virtual DS4 → read the virtual
/// device's HID reports back from Windows (what a game receives) and print every button change with its time.
/// </summary>
internal static class LoopbackTest
{
    public static int Run(string profileName, string source)
    {
        var library = new ProfileLibrary(ProfileLibrary.DefaultRoot);
        var profile = library.LoadOrCreate(profileName);
        var compiled = SteelplayBridge.Profiles.ProfileCompiler.Compile(profile);
        var before = Ds4HidReader.ListDs4Interfaces().Where(x => x.IsVirtual).Select(x => x.InstanceId).ToHashSet();
        var input = new Scripted(source);
        using var pad = new VigemController(VirtualPadType.DualShock4);
        var runtime = new BridgeRuntime(input, pad, 0, compiled, profile.ButtonMacros.Values);
        using var host = new BridgeHost(runtime);
        host.Start();
        Thread.Sleep(800);
        var mine = Ds4HidReader.ListDs4Interfaces().FirstOrDefault(x => x.IsVirtual && !before.Contains(x.InstanceId)).InstanceId;
        if (mine is null) { Console.WriteLine("FAIL: our virtual DS4 did not appear."); return 1; }
        var (handle, length) = Ds4HidReader.OpenInstance(mine);
        if (handle is null) { Console.WriteLine("FAIL: could not open our virtual DS4."); return 1; }
        Console.WriteLine($"Reading back virtual pad {mine}");
        var log = new List<string>();
        var clock = Stopwatch.StartNew();
        using var stream = new FileStream(handle, FileAccess.Read, 0, false);
        var reader = new Thread(() =>
        {
            var buffer = new byte[Math.Max(64, length)];
            var last = (ControllerButtons)ushort.MaxValue;
            try
            {
                while (true)
                {
                    var n = stream.Read(buffer, 0, buffer.Length);
                    if (n <= 0 || !Ds4Report.TryParse(buffer.AsSpan(0, n), out var s)) continue;
                    if (s.Buttons != last) { lock (log) log.Add($"{clock.Elapsed.TotalMilliseconds,8:F1} ms  {s.Buttons}"); last = s.Buttons; }
                }
            }
            catch (Exception) { }
        }) { IsBackground = true };
        reader.Start();
        Thread.Sleep(300);
        var pushAt = clock.Elapsed.TotalMilliseconds;
        input.Active = true;
        Thread.Sleep(120);
        input.Active = false;
        Thread.Sleep(2500);
        host.Stop();
        handle.Dispose();
        Console.WriteLine($"Pushed {source} at {pushAt:F1} ms for 120 ms. Virtual pad button changes seen by Windows:");
        lock (log) foreach (var line in log) Console.WriteLine("  " + line);
        var expected = profile.ButtonMacros.TryGetValue(source, out var macro) ? macro.Steps.Count(x => x.Kind != "Wait") : 0;
        Console.WriteLine($"Macro has {expected} press/release steps; runtime status {runtime.Status}; fault: {runtime.Fault?.Message ?? "none"}");
        return 0;
    }

    private sealed class Scripted(string source) : IInputSource
    {
        public volatile bool Active;
        public NormalizedInputState Read(uint userIndex)
        {
            var s = new NormalizedInputState(true, userIndex, 1, ControllerButtons.None, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow);
            if (!Active) return s;
            return source switch
            {
                "RightStickLeft" => s with { RightX = -1 }, "RightStickRight" => s with { RightX = 1 },
                "RightStickUp" => s with { RightY = 1 }, "RightStickDown" => s with { RightY = -1 },
                "LeftStickLeft" => s with { LeftX = -1 }, "LeftStickRight" => s with { LeftX = 1 },
                "LeftStickUp" => s with { LeftY = 1 }, "LeftStickDown" => s with { LeftY = -1 },
                _ => Enum.TryParse<ControllerButtons>(source, out var b) ? s with { Buttons = b } : s
            };
        }
    }
}
