namespace SteelplayBridge;

public sealed class BridgeProfile
{
    public int SchemaVersion { get; set; } = 2;
    public bool AllowDesktopOutput { get; set; }
    public int SequenceTimeoutMs { get; set; } = 180;
    public string Description { get; set; } = "";
    /// <summary>Percent playback speed for recorded macro waits (100 = as recorded, 200 = twice as fast).</summary>
    public int MacroSpeedPercent { get; set; } = 100;
    /// <summary>When touchpad regions press: Release (default), Click or Touch — DS4Windows TouchpadButtonMode.</summary>
    public string TouchpadButtonMode { get; set; } = "Release";
    public string ShiftButton { get; set; } = "";
    public Dictionary<string, string> PrimaryMappings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> ShiftMappings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, MacroBinding> Macros { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, RecordedMacro> ButtonMacros { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Imported macros whose original DS4 trigger (touchpad, swipe, PS) has no Steelplay equivalent yet.</summary>
    public Dictionary<string, RecordedMacro> UnassignedMacros { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public SteelplayBridge.Profiles.StickTransform LeftStick { get; set; } = new();
    public SteelplayBridge.Profiles.StickTransform RightStick { get; set; } = new();
    public SteelplayBridge.Profiles.TriggerTransform LeftTrigger { get; set; } = new();
    public SteelplayBridge.Profiles.TriggerTransform RightTrigger { get; set; } = new();

    public static BridgeProfile CreateDefault() => new()
    {
        PrimaryMappings = SteelplayBridge.Profiles.ProfileCompiler.DefaultControllerMappings(),
        ShiftMappings = new(StringComparer.OrdinalIgnoreCase),
        Macros = new(StringComparer.OrdinalIgnoreCase)
        {
            ["M1"] = new(new ushort[] { 1, 2, 3, 4 }, "Unassigned"),
            ["M2"] = new(new ushort[] { 2, 3 }, "Unassigned"),
            ["M3"] = new(new ushort[] { 1, 4 }, "Unassigned"),
            ["M4"] = new(new ushort[] { 1, 3, 4 }, "Unassigned")
        },
        ButtonMacros = new(StringComparer.OrdinalIgnoreCase)
    };

    public static BridgeProfile LoadOrCreate(string path)
    {
        return ProfileStore.LoadOrCreate(path);
    }

    public void Save(string path) => ProfileStore.Save(path, this);
}

public sealed record MacroBinding(ushort[] Sequence, string OutputAction);
public sealed record RecordedMacro(string SourceButton, RecordedMacroStep[] Steps, int RepeatCount = 1, bool PreserveRecordedDelays = true, bool UnbindSource = true,
    string Playback = RecordedMacro.PlayOnce)
{
    /// <summary>Plays once per press; a re-press while it runs starts another pass (DS4Windows "Macro").</summary>
    public const string PlayOnce = "Once";
    /// <summary>Repeats with a 50 ms gap while the source stays held (DS4Windows "Macro + Hold Macro").</summary>
    public const string RepeatWhileHeld = "RepeatWhileHeld";
    public bool RepeatsWhileHeld => string.Equals(Playback, RepeatWhileHeld, StringComparison.OrdinalIgnoreCase);
}
public sealed record RecordedMacroStep(string Kind, string Action, int DurationMs);
