namespace SteelplayBridge.Profiles;

public enum OutputKind { Disabled, VirtualButton, KeyboardKey, MouseButton, Analog }

/// <summary>Full-scale analog outputs a macro can hold (DS4Windows macro codes 274, 275 and 278–285).</summary>
public enum AnalogOutput
{
    None, LeftTrigger, RightTrigger,
    LeftStickUp, LeftStickDown, LeftStickLeft, LeftStickRight,
    RightStickUp, RightStickDown, RightStickLeft, RightStickRight
}

public sealed record OutputAction(OutputKind Kind, ControllerButtons Button = ControllerButtons.None, string Code = "",
    AnalogOutput Analog = AnalogOutput.None)
{
    public static OutputAction Disabled { get; } = new(OutputKind.Disabled);
    public static OutputAction ForAnalog(AnalogOutput analog) => new(OutputKind.Analog, Analog: analog);
}

public sealed record CompiledProfile(
    IReadOnlyDictionary<ControllerButtons, OutputAction> PrimaryMappings,
    IReadOnlyDictionary<ControllerButtons, OutputAction> ShiftMappings,
    IReadOnlyDictionary<string, OutputAction> MacroBindings,
    IReadOnlyList<MacroDefinition> Macros,
    ControllerButtons ShiftButton,
    bool AllowDesktopOutput,
    StickTransform LeftStick,
    StickTransform RightStick,
    TriggerTransform LeftTrigger,
    TriggerTransform RightTrigger)
{
    /// <summary>Analog macro sources (stick directions, triggers) whose physical output is replaced by their macro.</summary>
    public IReadOnlySet<string> SuppressedAnalogSources { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Macro wait scaling: 200 plays recorded waits twice as fast.</summary>
    public int MacroSpeedPercent { get; init; } = 100;

    public TouchButtonMode TouchpadButtonMode { get; init; } = TouchButtonMode.Release;
}

public static class ProfileCompiler
{
    private static readonly IReadOnlyDictionary<string, ControllerButtons> Buttons =
        Enum.GetValues<ControllerButtons>().Where(x => x != ControllerButtons.None)
            .ToDictionary(x => x.ToString(), x => x, StringComparer.OrdinalIgnoreCase);

    public static Dictionary<string, string> DefaultControllerMappings() => Buttons.Values.ToDictionary(
        button => button.ToString(),
        button => ToActionName(button),
        StringComparer.OrdinalIgnoreCase);

    public static CompiledProfile Compile(BridgeProfile profile)
    {
        var errors = ProfileValidator.Validate(profile);
        if (errors.Count > 0) throw new InvalidDataException(string.Join(" ", errors));

        var macros = profile.Macros.ToDictionary(
            pair => pair.Key,
            pair => ParseAction(pair.Value.OutputAction),
            StringComparer.OrdinalIgnoreCase);

        var primary = CompileMappings(profile.PrimaryMappings);
        // Buttons a profile never mentions (e.g. PS and touchpad click in profiles made before they existed) pass through.
        foreach (var button in Buttons.Values)
            if (!profile.PrimaryMappings.Keys.Any(k => string.Equals(k, button.ToString(), StringComparison.OrdinalIgnoreCase)))
                primary.TryAdd(button, new(OutputKind.VirtualButton, button));
        var suppressed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var macro in profile.ButtonMacros.Values.Where(x => x.UnbindSource))
        {
            if (Buttons.TryGetValue(macro.SourceButton, out var sourceButton)) primary[sourceButton] = OutputAction.Disabled;
            else suppressed.Add(macro.SourceButton);
        }

        return new(
            primary,
            CompileMappings(profile.ShiftMappings),
            macros,
            profile.Macros.Select(pair => new MacroDefinition(
                pair.Key,
                pair.Value.Sequence.Select(mask => new ButtonChord(mask)).ToArray(),
                pair.Value.OutputAction)).ToArray(),
            string.IsNullOrWhiteSpace(profile.ShiftButton) ? ControllerButtons.None : ToButton(profile.ShiftButton),
            profile.AllowDesktopOutput,
            profile.LeftStick,
            profile.RightStick,
            profile.LeftTrigger,
            profile.RightTrigger)
        {
            SuppressedAnalogSources = suppressed,
            MacroSpeedPercent = profile.MacroSpeedPercent,
            TouchpadButtonMode = Enum.TryParse<TouchButtonMode>(profile.TouchpadButtonMode, true, out var mode) ? mode : TouchButtonMode.Release
        };
    }

    private static Dictionary<ControllerButtons, OutputAction> CompileMappings(Dictionary<string, string> mappings)
    {
        var compiled = new Dictionary<ControllerButtons, OutputAction>();
        foreach (var pair in mappings)
        {
            if (!Buttons.TryGetValue(pair.Key, out var source))
                throw new InvalidDataException($"{pair.Key} is not a supported controller input.");
            compiled[source] = ParseAction(pair.Value);
        }
        return compiled;
    }

    public static OutputAction ParseAction(string action)
    {
        if (string.Equals(action, "Unassigned", StringComparison.OrdinalIgnoreCase)
            || string.Equals(action, "Disabled", StringComparison.OrdinalIgnoreCase))
            return OutputAction.Disabled;
        if (action.StartsWith("Key:", StringComparison.OrdinalIgnoreCase))
            return new(OutputKind.KeyboardKey, Code: action[4..].Trim());
        if (action.StartsWith("Mouse:", StringComparison.OrdinalIgnoreCase))
            return new(OutputKind.MouseButton, Code: action[6..].Trim());
        if (TryParseAnalog(action, out var analog))
            return OutputAction.ForAnalog(analog);
        return new(OutputKind.VirtualButton, ToButton(action));
    }

    public static bool TryParseAnalog(string? action, out AnalogOutput analog)
    {
        analog = AnalogOutput.None;
        return !string.IsNullOrEmpty(action) && char.IsLetter(action[0])
            && Enum.TryParse(action, true, out analog) && analog != AnalogOutput.None;
    }

    private static ControllerButtons ToButton(string action)
    {
        var normalized = action.StartsWith("VirtualButton", StringComparison.OrdinalIgnoreCase)
            ? action["VirtualButton".Length..]
            : action;
        return normalized.ToUpperInvariant() switch
        {
            "A" or "SOUTH" => ControllerButtons.South,
            "B" or "EAST" => ControllerButtons.East,
            "X" or "WEST" => ControllerButtons.West,
            "Y" or "NORTH" => ControllerButtons.North,
            _ when Buttons.TryGetValue(normalized, out var button) => button,
            _ => throw new InvalidDataException($"{action} is not a supported virtual controller output.")
        };
    }

    private static string ToActionName(ControllerButtons button) => button switch
    {
        ControllerButtons.South => "VirtualButtonSouth",
        ControllerButtons.East => "VirtualButtonEast",
        ControllerButtons.West => "VirtualButtonWest",
        ControllerButtons.North => "VirtualButtonNorth",
        _ => button.ToString()
    };
}
