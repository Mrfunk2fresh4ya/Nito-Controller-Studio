using System.Globalization;
using System.Xml.Linq;

namespace SteelplayBridge.Ds4Windows;

/// <summary>
/// Compares each DS4Windows profile with the Steelplay profile made from it: every macro step by step, plus a list of
/// DS4Windows settings that differ from DS4Windows defaults but that this app does not apply. Read-only on both sides.
/// </summary>
public static class Ds4ImportAudit
{
    /// <summary>DS4Windows defaults for settings people commonly change; anything else differing is reported too.</summary>
    private static readonly Dictionary<string, string> Defaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LSDeadZone"] = "10", ["RSDeadZone"] = "10", ["LSAntiDeadZone"] = "20", ["RSAntiDeadZone"] = "20",
        ["LSMaxZone"] = "100", ["RSMaxZone"] = "100", ["L2DeadZone"] = "0", ["R2DeadZone"] = "0",
        ["L2AntiDeadZone"] = "0", ["R2AntiDeadZone"] = "0", ["L2MaxZone"] = "100", ["R2MaxZone"] = "100",
        ["LSRotation"] = "0", ["RSRotation"] = "0", ["LSSquareStick"] = "False", ["RSSquareStick"] = "False",
        ["LSOutputCurveMode"] = "linear", ["RSOutputCurveMode"] = "linear", ["L2OutputCurveMode"] = "linear", ["R2OutputCurveMode"] = "linear",
        ["LSOutputMode"] = "Controls", ["RSOutputMode"] = "Controls", ["TouchpadOutputMode"] = "Passthru",
        ["DebouncingMs"] = "0", ["BTPollRate"] = "4", ["OutputContDevice"] = "X360",
        ["LSAntiSnapback"] = "False", ["RSAntiSnapback"] = "False", ["LSFuzz"] = "0", ["RSFuzz"] = "0"
    };

    /// <summary>Settings this app imports or deliberately matches.</summary>
    private static readonly HashSet<string> Handled = new(StringComparer.OrdinalIgnoreCase)
    {
        "Control", "ShiftControl", "TouchpadButtonMode", "TouchpadClickPassthru", "OutputContDevice"
    };

    public sealed record Result(string Name, int Ds4Macros, int Matched, IReadOnlyList<string> MacroProblems, IReadOnlyList<string> NotApplied);

    public static Result AuditFile(string ds4Path, BridgeProfile? ours)
    {
        var fresh = Ds4ProfileImporter.ImportFile(ds4Path);
        var root = XDocument.Load(ds4Path).Root!;
        var problems = new List<string>();
        var matched = 0;
        var total = 0;
        foreach (var macro in fresh.Macros)
        {
            if (macro.Macro is null) continue; // empty in DS4Windows
            total++;
            if (ours is null) { problems.Add($"{macro.Ds4Control}: profile missing"); continue; }
            var mine = macro.Source is not null ? ours.ButtonMacros.GetValueOrDefault(macro.Source)
                : ours.UnassignedMacros.GetValueOrDefault("DS4 " + macro.Ds4Control);
            if (mine is null) { problems.Add($"{macro.Ds4Control}: not in our profile"); continue; }
            if (!mine.Steps.SequenceEqual(macro.Macro.Steps)) problems.Add($"{macro.Ds4Control}: steps differ ({mine.Steps.Length} vs DS4 {macro.Macro.Steps.Length}) — edited in the app?");
            else if (mine.Playback != macro.Macro.Playback) problems.Add($"{macro.Ds4Control}: playback {mine.Playback} vs DS4 {macro.Macro.Playback}");
            else matched++;
            foreach (var note in macro.Notes.Where(n => n.StartsWith("Skipped", StringComparison.Ordinal)))
                problems.Add($"{macro.Ds4Control}: {note}");
        }
        if (ours is not null && !string.Equals(ours.TouchpadButtonMode, fresh.Profile.TouchpadButtonMode, StringComparison.OrdinalIgnoreCase))
            problems.Add($"Touchpad mode {ours.TouchpadButtonMode} vs DS4 {fresh.Profile.TouchpadButtonMode}");

        var notApplied = new List<string>();
        foreach (var element in root.Elements())
        {
            if (Handled.Contains(element.Name.LocalName) || element.HasElements) continue;
            if (Defaults.TryGetValue(element.Name.LocalName, out var value)
                && !string.Equals(value, element.Value.Trim(), StringComparison.OrdinalIgnoreCase))
                notApplied.Add($"{element.Name.LocalName}={element.Value.Trim()} (DS4Windows default {value})");
        }
        return new(fresh.Name, total, matched, problems, notApplied);
    }

    public static string Format(IEnumerable<Result> results)
    {
        var w = new StringWriter(CultureInfo.InvariantCulture);
        foreach (var r in results)
        {
            w.WriteLine($"{r.Name}: {r.Matched}/{r.Ds4Macros} macros identical to DS4Windows");
            foreach (var p in r.MacroProblems) w.WriteLine("   macro: " + p);
            foreach (var n in r.NotApplied) w.WriteLine("   not applied: " + n);
        }
        return w.ToString();
    }
}
