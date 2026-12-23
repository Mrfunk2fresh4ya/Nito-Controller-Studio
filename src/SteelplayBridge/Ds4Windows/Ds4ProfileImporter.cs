using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace SteelplayBridge.Ds4Windows;

public sealed record Ds4MacroImport(string Ds4Control, string? Source, RecordedMacro? Macro, IReadOnlyList<string> Notes);

public sealed record Ds4ProfileImport(string Name, string SourcePath, BridgeProfile Profile, IReadOnlyList<Ds4MacroImport> Macros)
{
    public int AssignedCount => Macros.Count(x => x.Macro is not null && x.Source is not null);
    public int UnassignedCount => Macros.Count(x => x.Macro is not null && x.Source is null);
    public int SkippedCount => Macros.Count(x => x.Macro is null);
}

/// <summary>
/// Reads DS4Windows profile XML and converts its per-control macros into Steelplay profiles.
/// DS4Windows files are opened read-only with sharing enabled and are never modified, moved, or locked.
/// </summary>
/// <remarks>
/// DS4Windows macro strings are '/'-separated integers (DS4Control/Mapping.cs, PlayMacroCodeValue):
/// 0-255 keyboard virtual keys, 256-260 mouse buttons, 261-286 gamepad outputs, 300-999999 a delay of
/// (value - 300) ms, and larger values lightbar/rumble effects. Each key/button code toggles its own
/// pressed state; anything still pressed at the end of a pass is released.
/// </remarks>
public static class Ds4ProfileImporter
{
    public const long MaxProfileBytes = 1024 * 1024;
    private const int FirstGamepadCode = 261;
    private const int LastGamepadCode = 286;
    private const int FirstDelayCode = 300;
    private const int FirstEffectCode = 1_000_000;

    /// <summary>DS4Windows macro gamepad codes (261 + macroControl index) to Steelplay output actions.</summary>
    private static readonly string?[] GamepadOutputs =
    [
        "VirtualButtonSouth", "VirtualButtonEast", "VirtualButtonWest", "VirtualButtonNorth", // 261-264 Cross Circle Square Triangle
        "Start", "Back",                                                                      // 265-266 Options Share
        "DPadUp", "DPadDown", "DPadLeft", "DPadRight",                                        // 267-270
        "Guide",                                                                              // 271 PS
        "LeftShoulder", "RightShoulder",                                                      // 272-273 L1 R1
        "LeftTrigger", "RightTrigger",                                                        // 274-275 L2 R2 (full press)
        "LeftStick", "RightStick",                                                            // 276-277 L3 R3
        "LeftStickRight", "LeftStickLeft", "LeftStickDown", "LeftStickUp",                    // 278-281 (DS4 Y grows downward)
        "RightStickRight", "RightStickLeft", "RightStickDown", "RightStickUp",                // 282-285
        "Touchpad"                                                                            // 286 touchpad click
    ];

    /// <summary>DS4Windows control names to Steelplay macro sources. DS4 LY/RY negative is stick up.</summary>
    private static readonly Dictionary<string, string> Sources = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Cross"] = "South", ["Circle"] = "East", ["Square"] = "West", ["Triangle"] = "North",
        ["Options"] = "Start", ["Share"] = "Back",
        ["DpadUp"] = "DPadUp", ["DpadDown"] = "DPadDown", ["DpadLeft"] = "DPadLeft", ["DpadRight"] = "DPadRight",
        ["L1"] = "LeftShoulder", ["R1"] = "RightShoulder", ["L2"] = "LeftTrigger", ["R2"] = "RightTrigger",
        ["L3"] = "LeftStick", ["R3"] = "RightStick",
        ["LXNeg"] = "LeftStickLeft", ["LXPos"] = "LeftStickRight", ["LYNeg"] = "LeftStickUp", ["LYPos"] = "LeftStickDown",
        ["RXNeg"] = "RightStickLeft", ["RXPos"] = "RightStickRight", ["RYNeg"] = "RightStickUp", ["RYPos"] = "RightStickDown",
        ["PS"] = "Guide",
        ["TouchLeft"] = "TouchLeft", ["TouchRight"] = "TouchRight", ["TouchMulti"] = "TouchMulti", ["TouchUpper"] = "TouchUpper",
        ["SwipeLeft"] = "SwipeLeft", ["SwipeRight"] = "SwipeRight", ["SwipeUp"] = "SwipeUp", ["SwipeDown"] = "SwipeDown"
    };

    private static readonly string[] KnownDs4Controls =
    [
        "PS", "Mute", "TouchLeft", "TouchRight", "TouchMulti", "TouchUpper", "SwipeLeft", "SwipeRight", "SwipeUp", "SwipeDown",
        "GyroXPos", "GyroXNeg", "GyroZPos", "GyroZNeg", "Capture", "SideL", "SideR", "FnL", "FnR", "BLP", "BRP"
    ];

    /// <summary>Likely DS4Windows profile folders: %APPDATA%\DS4Windows and portable installs under Downloads/Desktop/Documents.</summary>
    public static IReadOnlyList<string> FindProfileFolders()
    {
        var found = new List<string>();
        void Add(string path)
        {
            if (Directory.Exists(path) && Directory.EnumerateFiles(path, "*.xml").Any()
                && !found.Contains(path, StringComparer.OrdinalIgnoreCase)) found.Add(path);
        }
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DS4Windows", "Profiles"));
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var parent in new[] { Path.Combine(profile, "Downloads"), Path.Combine(profile, "Desktop"),
                     Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"C:\Program Files\DS4Windows" })
        {
            if (!Directory.Exists(parent)) continue;
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(parent, "*DS4*", SearchOption.TopDirectoryOnly))
                {
                    Add(Path.Combine(dir, "Profiles"));
                    foreach (var child in Directory.EnumerateDirectories(dir)) Add(Path.Combine(child, "Profiles"));
                }
                if (Path.GetFileName(parent).Equals("DS4Windows", StringComparison.OrdinalIgnoreCase)) Add(Path.Combine(parent, "Profiles"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return found;
    }

    public static IReadOnlyList<Ds4ProfileImport> ImportFolder(string folder)
    {
        var results = new List<Ds4ProfileImport>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.xml").Order(StringComparer.OrdinalIgnoreCase))
        {
            try { results.Add(ImportFile(file)); }
            catch (Exception error) when (error is InvalidDataException or XmlException or IOException or UnauthorizedAccessException)
            {
                results.Add(new(Path.GetFileNameWithoutExtension(file), file, BridgeProfile.CreateDefault(),
                    [new("(file)", null, null, ["Not imported: " + error.Message])]));
            }
        }
        return results;
    }

    public static Ds4ProfileImport ImportFile(string path)
    {
        XDocument document;
        // Read-only, share everything: DS4Windows may keep running and save while we read.
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (stream.Length > MaxProfileBytes) throw new InvalidDataException("DS4Windows profile exceeds 1 MiB.");
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxProfileBytes
            });
            document = XDocument.Load(reader);
        }
        return Import(Path.GetFileNameWithoutExtension(path), path, document);
    }

    public static Ds4ProfileImport Import(string name, string sourcePath, XDocument document)
    {
        var root = document.Root;
        if (root is null || root.Name.LocalName != "DS4Windows")
            throw new InvalidDataException("Not a DS4Windows controller profile.");

        var profile = BridgeProfile.CreateDefault();
        profile.Description = "Imported from DS4Windows.";
        if (Enum.TryParse<TouchButtonMode>(root.Element("TouchpadButtonMode")?.Value, true, out var touchMode))
            profile.TouchpadButtonMode = touchMode.ToString();
        // DS4Windows only forwards a touchpad click to the game when TouchpadClickPassthru is on.
        if (!string.Equals(root.Element("TouchpadClickPassthru")?.Value, "True", StringComparison.OrdinalIgnoreCase))
            profile.PrimaryMappings["Touchpad"] = "Unassigned";
        var imports = new List<Ds4MacroImport>();
        ImportLayer(root.Element("Control"), shift: false, profile, imports);
        if (root.Element("ShiftControl") is { HasElements: true } shift)
            ImportLayer(shift, shift: true, profile, imports);
        return new(name, sourcePath, profile, imports);
    }

    private static void ImportLayer(XElement? layer, bool shift, BridgeProfile profile, List<Ds4MacroImport> imports)
    {
        var macros = layer?.Element("Macro");
        if (macros is null) return;
        var keyTypes = layer!.Element("KeyType");
        foreach (var element in macros.Elements())
        {
            var control = element.Name.LocalName;
            var label = shift ? "Shift+" + control : control;
            var notes = new List<string>();
            if (shift)
            {
                imports.Add(new(label, null, null, ["Shift-layer macros are not imported yet; the DS4 profile is unchanged."]));
                continue;
            }
            if (string.IsNullOrWhiteSpace(element.Value))
            {
                imports.Add(new(label, null, null, ["Empty macro in DS4Windows; nothing to import."]));
                continue;
            }

            var keyType = keyTypes?.Element(control)?.Value ?? "";
            var hold = keyType.Contains("HoldMacro", StringComparison.OrdinalIgnoreCase);
            if (keyType.Contains("RepeatMacro", StringComparison.OrdinalIgnoreCase))
                notes.Add("DS4 'Repeat' flag imported as repeat-while-held.");
            RecordedMacroStep[] steps;
            try { steps = ConvertSteps(element.Value, notes); }
            catch (InvalidDataException error)
            {
                imports.Add(new(label, null, null, ["Not imported: " + error.Message]));
                continue;
            }
            if (!steps.Any(x => x.Kind != "Wait"))
            {
                notes.Add("Not imported: no gamepad presses remain after conversion.");
                imports.Add(new(label, null, null, notes));
                continue;
            }

            var target = Sources.GetValueOrDefault(control);
            var key = target ?? "DS4 " + control;
            var macro = new RecordedMacro(key, steps, UnbindSource: true,
                Playback: hold || keyType.Contains("RepeatMacro", StringComparison.OrdinalIgnoreCase)
                    ? RecordedMacro.RepeatWhileHeld : RecordedMacro.PlayOnce);
            var errors = ValidateMacro(key, macro, target is not null);
            if (errors.Count > 0)
            {
                imports.Add(new(label, null, null, [.. notes, .. errors.Select(e => "Not imported: " + e)]));
                continue;
            }

            if (target is not null) profile.ButtonMacros[target] = macro;
            else
            {
                notes.Add(KnownDs4Controls.Contains(control, StringComparer.OrdinalIgnoreCase)
                    ? $"The Steelplay controller has no {control}; assign this macro to another button."
                    : $"Unknown DS4 control '{control}'; assign this macro to another button.");
                profile.UnassignedMacros[key] = macro;
            }
            imports.Add(new(label, target, macro, notes));
        }
    }

    /// <summary>
    /// Brings a profile imported by an older version up to date without touching the user's edits: touchpad and PS
    /// macros parked as "DS4 X" move onto their real triggers, and the DS4 touchpad mode/click setting is applied.
    /// Only uses the source file explicitly selected by the caller. Returns true if anything changed.
    /// </summary>
    public static bool Upgrade(BridgeProfile profile, string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var fresh = ImportFile(sourcePath).Profile;
        var changed = false;
        foreach (var control in Sources.Keys)
        {
            var target = Sources[control];
            var parkedKey = "DS4 " + control;
            if (!profile.UnassignedMacros.ContainsKey(parkedKey) || profile.ButtonMacros.ContainsKey(target)) continue;
            if (!fresh.ButtonMacros.TryGetValue(target, out var macro)) continue;
            profile.UnassignedMacros.Remove(parkedKey);
            profile.ButtonMacros[target] = macro;
            changed = true;
        }
        if (!string.Equals(profile.TouchpadButtonMode, fresh.TouchpadButtonMode, StringComparison.OrdinalIgnoreCase))
        {
            profile.TouchpadButtonMode = fresh.TouchpadButtonMode;
            changed = true;
        }
        if (!profile.PrimaryMappings.ContainsKey("Touchpad") && fresh.PrimaryMappings.TryGetValue("Touchpad", out var touchpad))
        {
            profile.PrimaryMappings["Touchpad"] = touchpad;
            changed = true;
        }
        return changed;
    }

    private static List<string> ValidateMacro(string key, RecordedMacro macro, bool assigned)
    {
        var probe = BridgeProfile.CreateDefault();
        if (assigned) probe.ButtonMacros[key] = macro;
        else probe.UnassignedMacros[key] = macro;
        return [.. ProfileValidator.Validate(probe)];
    }

    /// <summary>Converts a DS4Windows macro string into explicit press/release/wait steps.</summary>
    public static RecordedMacroStep[] ConvertSteps(string macro, List<string> notes)
    {
        ArgumentNullException.ThrowIfNull(macro);
        var steps = new List<RecordedMacroStep>();
        var down = new HashSet<string>(StringComparer.Ordinal);
        var skippedKeys = new SortedSet<string>(StringComparer.Ordinal);
        var skippedEffects = 0;
        var pendingWait = 0L;

        void FlushWait()
        {
            // DS4Windows delays can exceed our per-step cap; split them so the timing stays exact.
            while (pendingWait > 0)
            {
                var chunk = (int)Math.Min(pendingWait, 10_000);
                steps.Add(new("Wait", "", chunk));
                pendingWait -= chunk;
            }
        }

        foreach (var token in macro.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (!long.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var code))
                throw new InvalidDataException($"Macro value '{token}' is not a DS4Windows macro code.");
            if (code >= FirstEffectCode) { skippedEffects++; continue; }
            if (code >= FirstDelayCode) { pendingWait += code - FirstDelayCode; continue; }
            if (code is >= FirstGamepadCode and <= LastGamepadCode && GamepadOutputs[code - FirstGamepadCode] is { } action)
            {
                FlushWait();
                steps.Add(new(down.Add(action) ? "ButtonDown" : "ButtonUp", action, 0));
                if (steps[^1].Kind == "ButtonUp") down.Remove(action);
                continue;
            }
            skippedKeys.Add(DescribeCode(code));
        }
        // DS4Windows plays a trailing delay before its end-of-macro release, which also sets hold-repeat cadence.
        FlushWait();
        foreach (var action in down) steps.Add(new("ButtonUp", action, 0));

        if (skippedKeys.Count > 0)
            notes.Add("Skipped outputs with no Xbox controller equivalent: " + string.Join(", ", skippedKeys) + ".");
        if (skippedEffects > 0) notes.Add($"Skipped {skippedEffects} lightbar/rumble effect step(s).");
        if (steps.Count > MacroTimeline.MaxSteps)
            throw new InvalidDataException($"Macro has {steps.Count} steps; the limit is {MacroTimeline.MaxSteps}.");
        return [.. steps];
    }

    private static string DescribeCode(long code) => code switch
    {
        256 => "mouse left", 257 => "mouse right", 258 => "mouse middle", 259 => "mouse X1", 260 => "mouse X2",
        271 => "PS button", 286 => "touchpad click",
        >= 'A' and <= 'Z' or >= '0' and <= '9' => $"keyboard {(char)code}",
        < 256 => $"keyboard key 0x{code:X2}",
        _ => $"code {code}"
    };
}
