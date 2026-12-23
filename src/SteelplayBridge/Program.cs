using System.Globalization;
using SteelplayBridge.Ds4Windows;

namespace SteelplayBridge;

internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length >= 3 && args[0] == "--loopback")
            return LoopbackTest.Run(args[1], args[2]);
        if (args.Length >= 1 && args[0] == "--audit-ds4")
        {
            var folders = Ds4ProfileImporter.FindProfileFolders();
            var ds4Folder = args.Length >= 2 ? args[1] : folders.Count > 0 ? folders[0] : throw new DirectoryNotFoundException("No DS4Windows profiles.");
            var lib = new ProfileLibrary(ProfileLibrary.DefaultRoot);
            var results = Directory.EnumerateFiles(ds4Folder, "*.xml").Order(StringComparer.OrdinalIgnoreCase).Select(f =>
            {
                var n = Path.GetFileNameWithoutExtension(f);
                return Ds4ImportAudit.AuditFile(f, lib.Exists(n) ? lib.LoadOrCreate(n) : null);
            });
            Console.Write(Ds4ImportAudit.Format(results));
            return 0;
        }
        if (args.Length >= 1 && args[0] == "--ds4-probe")
        {
            void List(string when) { foreach (var (id, isVirtual) in Ds4HidReader.ListDs4Interfaces()) Console.WriteLine($"  {when}: {(isVirtual ? "VIRTUAL (ignored)" : "PHYSICAL")}  {id}"); }
            List("before");
            using var ds4 = new Ds4HidReader();
            Thread.Sleep(1500);
            var s0 = ds4.Read(0);
            Console.WriteLine($"Reading: {ds4.DeviceName} connected={s0.IsConnected} packets={s0.PacketNumber} buttons={s0.Buttons} LX={s0.LeftX:F2} LY={s0.LeftY:F2} RX={s0.RightX:F2} touch={s0.Touch.Count}");
            using var pad = new SteelplayBridge.Output.VigemController(SteelplayBridge.Output.VirtualPadType.DualShock4);
            pad.Attach();
            Thread.Sleep(1000);
            List("with our virtual DS4");
            var s1 = ds4.Read(0);
            Console.WriteLine($"Still reading physical: {ds4.DeviceName} packets advanced={s1.PacketNumber > s0.PacketNumber}");
            pad.Detach();
            return 0;
        }
        if (args.Length >= 1 && args[0] == "--pad-selftest")
            return PadSelfTest.Run(args.Contains("--xbox") ? SteelplayBridge.Output.VirtualPadType.Xbox360 : SteelplayBridge.Output.VirtualPadType.DualShock4);
        if (args.Length >= 1 && args[0] == "--latency-bench")
            return LatencyBenchmark.Run(args.Length >= 2 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 500);
        if (args.Length >= 1 && args[0] == "--import-ds4")
            return ImportDs4(args.Length >= 2 ? args[1] : null, write: args.Contains("--write"));

        Console.WriteLine("Steelplay Wireless Bridge input probe");
        Console.WriteLine("Press M1-M4 separately. Press Esc to exit.");
        var reader = new XInputReader();
        while (!Console.KeyAvailable || Console.ReadKey(true).Key != ConsoleKey.Escape)
        {
            var slots = reader.EnumerateSlots();
            var connected = slots.FirstOrDefault(slot => slot.IsConnected);
            if (connected is not null)
            {
                var state = reader.Read(connected.UserIndex);
                Console.Write($"\rController {state.UserIndex + 1}: buttons=0x{(ushort)state.Buttons:X4} LT={state.LeftTrigger:P0} RT={state.RightTrigger:P0}   ");
            }
            else
                Console.Write($"\rNo XInput controller available ({slots[0].DiagnosticCode}).                              ");
            Thread.Sleep(25);
        }
        return 0;
    }

    /// <summary>Reports (and with --write, saves) Steelplay profiles converted from a DS4Windows profile folder.</summary>
    private static int ImportDs4(string? folder, bool write)
    {
        var found = Ds4ProfileImporter.FindProfileFolders();
        folder ??= found.Count > 0 ? found[0] : null;
        if (folder is null || !Directory.Exists(folder))
        {
            Console.Error.WriteLine("No DS4Windows profile folder found. Usage: --import-ds4 <Profiles folder> [--write]");
            return 2;
        }
        Console.WriteLine($"DS4Windows profiles: {folder} (read-only)");
        var library = new ProfileLibrary(ProfileLibrary.DefaultRoot);
        foreach (var result in Ds4ProfileImporter.ImportFolder(folder))
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{result.Name}: {result.AssignedCount} assigned, {result.UnassignedCount} need a button, {result.SkippedCount} skipped"));
            foreach (var macro in result.Macros)
            {
                var steps = macro.Macro?.Steps;
                var ms = steps?.Where(x => x.Kind == "Wait").Sum(x => x.DurationMs) ?? 0;
                var target = macro.Macro is null ? "SKIPPED" : macro.Source ?? "(unassigned)";
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"  {macro.Ds4Control,-12} -> {target,-16} {steps?.Length ?? 0,4} steps {ms,6} ms {macro.Macro?.Playback}"));
                foreach (var note in macro.Notes) Console.WriteLine("      " + note);
            }
            if (write && result.AssignedCount + result.UnassignedCount > 0)
            {
                var name = library.UniqueName(result.Name);
                library.Save(name, result.Profile);
                Console.WriteLine("  saved as " + library.PathFor(name));
            }
        }
        return 0;
    }
}
