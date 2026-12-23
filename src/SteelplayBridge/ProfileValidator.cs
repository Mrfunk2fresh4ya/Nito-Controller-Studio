namespace SteelplayBridge;

public static class ProfileValidator
{
    public static IReadOnlySet<string> AnalogMacroSources { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "LeftStickUp", "LeftStickDown", "LeftStickLeft", "LeftStickRight",
        "RightStickUp", "RightStickDown", "RightStickLeft", "RightStickRight",
        "LeftTrigger", "RightTrigger"
    };

    /// <summary>DS4 touchpad gestures usable as macro triggers (DS4Windows control names).</summary>
    public static IReadOnlySet<string> TouchMacroSources { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "TouchLeft", "TouchRight", "TouchMulti", "TouchUpper", "SwipeLeft", "SwipeRight", "SwipeUp", "SwipeDown"
    };

    private static readonly HashSet<string> SupportedMacroSources = new(AnalogMacroSources.Concat(TouchMacroSources)
        .Concat(Enum.GetValues<ControllerButtons>().Where(x => x != ControllerButtons.None).Select(x => x.ToString())),
        StringComparer.OrdinalIgnoreCase);

    public static bool IsSupportedMacroSource(string? source) => source is not null && SupportedMacroSources.Contains(source);

    private static readonly HashSet<string> SupportedActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "Unassigned", "Disabled", "VirtualButtonA", "VirtualButtonB", "VirtualButtonX", "VirtualButtonY",
        "VirtualButtonSouth", "VirtualButtonEast", "VirtualButtonWest", "VirtualButtonNorth",
        "LeftShoulder", "RightShoulder", "LeftTrigger", "RightTrigger",
        "DPadUp", "DPadDown", "DPadLeft", "DPadRight", "Start", "Back", "LeftStick", "RightStick", "Guide", "Touchpad",
        "LeftStickUp", "LeftStickDown", "LeftStickLeft", "LeftStickRight",
        "RightStickUp", "RightStickDown", "RightStickLeft", "RightStickRight"
    };

    internal static bool IsSupportedAction(string? action)
    {
        if (string.IsNullOrWhiteSpace(action)) return false;
        if (SupportedActions.Contains(action)) return true;
        return action.StartsWith("Key:", StringComparison.OrdinalIgnoreCase)
            || action.StartsWith("Mouse:", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDesktopAction(string? action) => action?.StartsWith("Key:", StringComparison.OrdinalIgnoreCase) == true
        || action?.StartsWith("Mouse:", StringComparison.OrdinalIgnoreCase) == true;

    public static IReadOnlyList<string> Validate(BridgeProfile? profile)
    {
        var errors = new List<string>();
        if (profile is null) return ["Profile is required."];
        if (profile.SchemaVersion != 2) errors.Add("SchemaVersion must be 2.");
        if (profile.SequenceTimeoutMs is < 1 or > 2000)
            errors.Add("SequenceTimeoutMs must be between 1 and 2000 ms.");
        if (profile.MacroSpeedPercent is < MinMacroSpeedPercent or > MaxMacroSpeedPercent)
            errors.Add($"MacroSpeedPercent must be between {MinMacroSpeedPercent} and {MaxMacroSpeedPercent}.");
        if (profile.Description is null || profile.Description.Length > 500) errors.Add("Description must be 0-500 characters.");
        if (!Enum.TryParse<TouchButtonMode>(profile.TouchpadButtonMode, true, out _) || int.TryParse(profile.TouchpadButtonMode, out _))
            errors.Add("TouchpadButtonMode must be Release, Click or Touch.");
        if (profile.PrimaryMappings is null) errors.Add("PrimaryMappings are required.");
        else foreach (var pair in profile.PrimaryMappings)
            ValidateAction(errors, pair.Key, pair.Value, profile.AllowDesktopOutput);
        if (profile.ShiftMappings is null) errors.Add("ShiftMappings are required.");
        else foreach (var pair in profile.ShiftMappings)
            ValidateAction(errors, pair.Key, pair.Value, profile.AllowDesktopOutput);
        if (profile.ButtonMacros is null) errors.Add("ButtonMacros are required.");
        else ValidateButtonMacros(errors, profile.ButtonMacros, profile.AllowDesktopOutput, requireSupportedSource: true);
        if (profile.UnassignedMacros is null) errors.Add("UnassignedMacros are required.");
        else if (profile.UnassignedMacros.Count > 64) errors.Add("At most 64 unassigned macros are allowed.");
        else ValidateButtonMacros(errors, profile.UnassignedMacros, profile.AllowDesktopOutput, requireSupportedSource: false);
        if (profile.Macros is null) return ["Macros are required."];
        var bindings = new Dictionary<string, MacroBinding>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in profile.Macros)
            if (!bindings.TryAdd(pair.Key, pair.Value)) errors.Add("Duplicate binding name.");
        if (profile.Macros.Count != 4) errors.Add("Exactly four bindings are required.");
        foreach (var name in new[] { "M1", "M2", "M3", "M4" })
        {
            if (!bindings.TryGetValue(name, out var binding) || binding is null)
            { errors.Add($"{name} binding is required."); continue; }
            if (binding.Sequence is null || binding.Sequence.Length == 0)
                errors.Add($"{name} must contain at least one button step.");
            if (binding.Sequence?.Any(step => step == 0 || (step & 0x0C00) != 0) == true)
                errors.Add($"{name} contains an invalid button mask.");
            ValidateAction(errors, name, binding.OutputAction, profile.AllowDesktopOutput);
        }
        return errors;
    }

    public const int MinMacroSpeedPercent = 25;
    public const int MaxMacroSpeedPercent = 400;

    private static void ValidateButtonMacros(List<string> errors, Dictionary<string, RecordedMacro> macros, bool allowDesktopOutput,
        bool requireSupportedSource)
    {
        foreach (var pair in macros)
        {
            if (requireSupportedSource && !SupportedMacroSources.Contains(pair.Key)) errors.Add($"{pair.Key} is not a supported macro source.");
            if (string.IsNullOrWhiteSpace(pair.Key) || pair.Key.Length > 64) errors.Add("Macro names must be 1-64 characters.");
            var macro = pair.Value;
            if (macro is null) { errors.Add($"{pair.Key} macro is required."); continue; }
            if (!string.Equals(macro.Playback, RecordedMacro.PlayOnce, StringComparison.OrdinalIgnoreCase) && !macro.RepeatsWhileHeld)
                errors.Add($"{pair.Key} macro playback must be '{RecordedMacro.PlayOnce}' or '{RecordedMacro.RepeatWhileHeld}'.");
            if (!string.Equals(pair.Key, macro.SourceButton, StringComparison.OrdinalIgnoreCase))
                errors.Add($"{pair.Key} macro source does not match its profile key.");
            if (macro.RepeatCount is < 1 or > 100)
                errors.Add($"{pair.Key} macro repeat count must be between 1 and 100.");
            if (macro.Steps is null || macro.Steps.Length == 0)
            {
                errors.Add($"{pair.Key} macro needs at least one step.");
                continue;
            }
            if (macro.Steps.Length > MacroTimeline.MaxSteps)
                errors.Add($"{pair.Key} macro cannot exceed {MacroTimeline.MaxSteps} steps.");
            var duration = 0;
            foreach (var step in macro.Steps)
            {
                if (step.Kind is not ("ButtonDown" or "ButtonUp" or "Wait"))
                    errors.Add($"{pair.Key} macro contains unsupported step kind '{step.Kind}'.");
                if (step.Kind == "Wait")
                {
                    if (step.DurationMs is < 1 or > 10000) errors.Add($"{pair.Key} macro waits must be between 1 and 10000 ms.");
                    duration += Math.Max(0, step.DurationMs);
                }
                else ValidateAction(errors, pair.Key, step.Action, allowDesktopOutput);
            }
            if (duration * macro.RepeatCount > (int)MacroTimeline.MaxExpandedDuration.TotalMilliseconds)
                errors.Add($"{pair.Key} macro expanded duration cannot exceed 60000 ms.");
        }
    }

    private static void ValidateAction(List<string> errors, string name, string? action, bool allowDesktopOutput)
    {
        if (!IsSupportedAction(action))
            errors.Add($"{name} uses unsupported output action '{action}'.");
        else if (!allowDesktopOutput && IsDesktopAction(action))
            errors.Add($"{name} uses desktop output but AllowDesktopOutput is false.");
    }
}
