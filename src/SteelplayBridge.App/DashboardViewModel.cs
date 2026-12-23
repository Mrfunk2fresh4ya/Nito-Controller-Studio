using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using SteelplayBridge.Capture;
using SteelplayBridge.Ds4Windows;
using SteelplayBridge.Output;
using SteelplayBridge.Profiles;

namespace SteelplayBridge.App;

public sealed class UiCommand(Action action, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;
    public void Execute(object? parameter) => action();
}

public sealed record SessionEntry(string Path, string Name, string Details)
{
    public override string ToString() => Name + "  ·  " + Details;
}
public sealed record MarkerRow(string Time, string Label);
public sealed record MappingRow(string Source, string Output);
public sealed class MacroStepRow(int index, string kind, string action, int durationMs) : INotifyPropertyChanged
{
    private int durationMs = durationMs;
    public int Index { get; } = index;
    public string Kind { get; } = kind;
    public string Action { get; } = action;
    public int DurationMs
    {
        get => durationMs;
        set
        {
            var next = Kind == "Wait" ? Math.Clamp(value, 1, 10000) : 0;
            if (next == durationMs) return;
            durationMs = next;
            PropertyChanged?.Invoke(this, new(null));
        }
    }
    public string Delay => Kind == "Wait" ? DurationMs.ToString(CultureInfo.InvariantCulture) + " ms" : "";
    public event PropertyChangedEventHandler? PropertyChanged;
}
/// <summary>A stick/touch macro source tile; turns gold with ★ when a macro is saved on it.</summary>
public sealed class MacroSourceOption(string key, string label) : INotifyPropertyChanged
{
    private bool hasMacro;
    public string Key { get; } = key;
    public string BaseLabel { get; } = label;
    public string Label => BaseLabel + (hasMacro ? " ★ macro" : "");
    public string Fill => hasMacro ? "#FDE68A" : "#F4F8FB";
    public void SetHasMacro(bool value) { if (value == hasMacro) return; hasMacro = value; PropertyChanged?.Invoke(this, new(null)); }
    public event PropertyChangedEventHandler? PropertyChanged;
}
public sealed record UnassignedMacroRow(string Key, string Label, string Details);
public sealed record Ds4ImportSummary(int Profiles, int Macros, int NeedButton, int Skipped, IReadOnlyList<string> Conflicts);
public sealed class ButtonLight(string name, ControllerButtons mask) : INotifyPropertyChanged
{
    public string Name { get; } = name;
    public ControllerButtons Mask { get; } = mask;
    private bool down;
    private bool hasMacro;
    public bool HasMacro => hasMacro;
    public string Fill => down ? "#6D28D9" : hasMacro ? "#FDE68A" : "#F2EDF9";
    public string TextColor => down ? "#FFFFFF" : hasMacro ? "#5B3A00" : "#686176";
    public string Label => Name + (hasMacro ? " ★" : "") + (down ? " ●" : "");
    public void SetHasMacro(bool value) { if (value == hasMacro) return; hasMacro = value; PropertyChanged?.Invoke(this, new(null)); }
    public string MacroLabel => Name;
    public string ToolTip => $"Left-click to edit or record the {Name} macro.";
    public void Update(ControllerButtons buttons) { var next = (buttons & Mask) == Mask; if (next == down) return; down = next; PropertyChanged?.Invoke(this, new(null)); }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class DashboardViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    // A directly-read DS4 (touchpad, PS, touchpad click) wins over XInput; each consumer gets its own XInput reader.
    private static readonly Ds4HidReader Ds4 = new();
    private readonly PreferredCaptureMonitor monitor = new(new PreferredInputSource(Ds4, new XInputReader()));
    private readonly PreferredInputSource bridgeInput = new(Ds4, new XInputReader());
    private bool userStoppedRemapper;
    private DateTime nextAutoStart;
    private readonly AppSettings settings = AppSettings.Load(AppSettings.DefaultPath);
    private VigemController bridgeOutput;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch replayClock = new();
    private readonly ProfileLibrary library = new(ProfileLibrary.DefaultRoot);
    private readonly MacroRecorder macroRecorder = new();
    private string activeProfileName = ProfileLibrary.DefaultName;
    private BridgeProfile activeProfile;
    private CompiledProfile compiledProfile;
    private BridgeHost? bridgeHost;
    private string loopStats = "";

    private CaptureSession? replay;
    private NormalizedInputState displayed;
    private MonitorSnapshot current = new(default, false, 0, 0, 0, "Waiting", "", null, 0);
    private double replayStart;
    private int position;
    private int revision;
    private int selectedSlot;
    private bool busy;
    private bool macroRecording;
    private bool selectedMacroUnbindSource = true;
    private bool selectedMacroRepeatWhileHeld;
    private int recordedStepCount;
    private string selectedMacroSource = ControllerButtons.South.ToString();
    private string notice = "Choose a slot, turn on your controller, then record a test.";
    public string CaptureName { get; set; } = "Controller test";
    public string MarkerNote { get; set; } = "";
    public ObservableCollection<SessionEntry> Sessions { get; } = [];
    public ObservableCollection<MarkerRow> Markers { get; } = [];
    public ObservableCollection<MappingRow> Mappings { get; } = [];
    public ObservableCollection<MacroStepRow> MacroSteps { get; } = [];
    public ObservableCollection<string> Profiles { get; } = [];
    public ObservableCollection<UnassignedMacroRow> UnassignedMacros { get; } = [];
    public UnassignedMacroRow? SelectedUnassignedMacro { get; set; }
    public string ProfileFolder => library.Root;
    /// <summary>Every controller button as a macro source, with PlayStation and Xbox names.</summary>
    public IReadOnlyList<MacroSourceOption> ButtonMacroSources { get; } =
    [
        new("South", "Cross / A"),
        new("East", "Circle / B"),
        new("West", "Square / X"),
        new("North", "Triangle / Y"),
        new("LeftShoulder", "L1 / LB"),
        new("RightShoulder", "R1 / RB"),
        new("LeftTrigger", "L2 / LT"),
        new("RightTrigger", "R2 / RT"),
        new("Back", "Share / Back"),
        new("Start", "Options / Start"),
        new("Guide", "PS / Guide"),
        new("DPadUp", "D-pad up"),
        new("DPadDown", "D-pad down"),
        new("DPadLeft", "D-pad left"),
        new("DPadRight", "D-pad right")
    ];
    public IReadOnlyList<MacroSourceOption> StickMacroSources { get; } =
    [
        new("LeftStick", "L3 Pressed In"),
        new("LeftStickUp", "L3 Up"),
        new("LeftStickDown", "L3 Down"),
        new("LeftStickLeft", "L3 Left"),
        new("LeftStickRight", "L3 Right"),
        new("RightStick", "R3 Pressed In"),
        new("RightStickUp", "R3 Up"),
        new("RightStickDown", "R3 Down"),
        new("RightStickLeft", "R3 Left"),
        new("RightStickRight", "R3 Right")
    ];
    public IReadOnlyList<string> Slots { get; } = ["Slot 1", "Slot 2", "Slot 3", "Slot 4"];
    public ObservableCollection<ButtonLight> Buttons { get; } = new(Enum.GetValues<ControllerButtons>()
        .Where(x => x != ControllerButtons.None).Select(x => new ButtonLight(ButtonName(x), x)));
    public SessionEntry? SelectedSession { get; set; }
    public int SelectedSlot
    {
        get => selectedSlot;
        set { if (value < 0 || value > 3 || value == selectedSlot) return; Safe(() => monitor.SelectSlot((uint)value)); selectedSlot = value; Changed(); }
    }
    public bool CanSelectSlot => !current.Recording && !busy && !IsReplay;
    public string Notice => notice;
    public string Mode => IsReplay ? "REPLAY · saved readings" : current.Recording ? "RECORDING · local capture" : "LIVE INPUT";
    public string ModeColor => IsReplay ? "#0E7490" : current.Recording ? "#C52C48" : "#6D28D9";
    public string Connection => displayed.IsConnected ? "Connected" : "Disconnected";
    public string InputStatus => IsReplay ? replay!.Header.Name + " · " + replay.StopReason : current.Status;
    public string Diagnostics => current.Error.Length > 0 ? current.Error : "Capture and remap are separate. Replay never sends input to a game.";
    public string Packet => displayed.PacketNumber.ToString(CultureInfo.InvariantCulture);
    public string Mask => $"0x{(ushort)displayed.Buttons:X4}";
    public string SampleCount => (IsReplay ? replay!.Samples.Count : current.Samples).ToString("N0", CultureInfo.CurrentCulture);
    public string Duration => TimeSpan.FromMilliseconds(IsReplay && replay!.Samples.Count > 0 ? replay.Samples[Math.Clamp(position, 0, replay.Samples.Count - 1)].ElapsedMs : current.ElapsedMs).ToString(@"mm\:ss\.fff", CultureInfo.InvariantCulture);
    public double LeftX => 54 + displayed.LeftX * 48;
    public double LeftY => 54 - displayed.LeftY * 48;
    public double RightX => 54 + displayed.RightX * 48;
    public double RightY => 54 - displayed.RightY * 48;
    public string LeftCoordinates => FormattableString.Invariant($"X {displayed.LeftX:+0.000;-0.000;0.000}   Y {displayed.LeftY:+0.000;-0.000;0.000}");
    public string RightCoordinates => FormattableString.Invariant($"X {displayed.RightX:+0.000;-0.000;0.000}   Y {displayed.RightY:+0.000;-0.000;0.000}");
    public double LeftTrigger => displayed.LeftTrigger * 100;
    public double RightTrigger => displayed.RightTrigger * 100;
    public string LeftTriggerText => $"LT  {LeftTrigger:F0}%";
    public string RightTriggerText => $"RT  {RightTrigger:F0}%";
    public bool IsReplay => replay is not null;
    public bool DuplicateInputAcknowledged
    {
        get => settings.DuplicateInputAcknowledged;
        set
        {
            settings.DuplicateInputAcknowledged = value;
            if (!value)
            {
                settings.AutoStartRemapper = false;
                if (bridgeHost is not null) StopRemapper();
            }
            SaveSettings();
            Changed();
            CommandManager.InvalidateRequerySuggested();
        }
    }
    public bool AutoStartRemapper
    {
        get => settings.AutoStartRemapper;
        set { settings.AutoStartRemapper = value; userStoppedRemapper = false; SaveSettings(); Changed(); }
    }
    public string InputDevice => bridgeInput.UsingDs4
        ? "Wired DS4 (touchpad + PS included)"
        : $"Xbox-style controller on XInput slot {bridgeInput.ActiveSlot + 1} (PS included, no touchpad)";
    public IReadOnlyList<string> InputChoices { get; } = ["Auto: the controller you use", "Selected XInput slot only", "Wired DS4"];
    public int SelectedInputChoice
    {
        get => (int)settings.InputPreference;
        set
        {
            var next = (InputPreference)Math.Clamp(value, 0, 2);
            if (next == settings.InputPreference) return;
            settings.InputPreference = next;
            ApplyInputPreference();
            SaveSettings();
            Changed();
        }
    }
    public IReadOnlyList<MacroSourceOption> TouchMacroSources { get; } =
    [
        new("TouchLeft", "Touch left"),
        new("TouchRight", "Touch right"),
        new("TouchUpper", "Touch upper"),
        new("TouchMulti", "Two fingers"),
        new("SwipeLeft", "Swipe left"),
        new("SwipeRight", "Swipe right"),
        new("SwipeUp", "Swipe up"),
        new("SwipeDown", "Swipe down"),
        new("Touchpad", "Touchpad click")
    ];
    public string TouchpadModeLabel => $"Touchpad mode: {activeProfile.TouchpadButtonMode} (from your DS4 profile)";
    public bool IsBridgeRunning => bridgeHost?.IsRunning == true;
    public string LoopStats => loopStats;
    public string SelectedProfile
    {
        get => activeProfileName;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || string.Equals(value, activeProfileName, StringComparison.OrdinalIgnoreCase)) return;
            Safe(() => { LoadProfile(value); activeProfileSource = "chosen by you"; RestartRemapperIfRunning(); });
        }
    }
    public bool CanChangeProfile => !busy && !IsMacroRecording;
    private string activeProfileSource = "loaded at start";
    public string ActiveProfileLabel => $"Active: {activeProfileName}  ·  {activeProfileSource}";
    public IReadOnlyList<string> PadTypes { get; } = ["PlayStation 4 controller (like DS4Windows)", "Xbox 360 controller"];
    public int SelectedPadType
    {
        get => settings.PadType == VirtualPadType.DualShock4 ? 0 : 1;
        set
        {
            var next = value == 1 ? VirtualPadType.Xbox360 : VirtualPadType.DualShock4;
            if (next == settings.PadType) return;
            if (IsBridgeRunning) { SetNotice("Stop the remapper before changing the virtual controller type."); Changed(); return; }
            settings.PadType = next;
            ApplyInputPreference();
            bridgeOutput.Dispose();
            bridgeOutput = new VigemController(next);
            SaveSettings();
            Changed();
        }
    }
    public bool CanChangePadType => !IsBridgeRunning;

    /// <summary>
    /// A virtual Xbox 360 pad occupies an XInput slot itself, so Auto must not scan other slots then (it would read
    /// its own output). With the virtual PS4 pad (default) Auto follows any XInput controller.
    /// </summary>
    private void ApplyInputPreference()
    {
        var effective = settings.PadType == VirtualPadType.Xbox360 && settings.InputPreference == InputPreference.Auto
            ? InputPreference.XInput : settings.InputPreference;
        monitor.Preference = effective;
        bridgeInput.Preference = effective;
    }

    private void SaveSettings()
    {
        settings.LastProfile = activeProfileName;
        try { settings.Save(AppSettings.DefaultPath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { SetNotice("Could not save settings: " + error.Message); }
    }
    public int MacroSpeedPercent
    {
        get => activeProfile.MacroSpeedPercent;
        set
        {
            var next = Math.Clamp(value, ProfileValidator.MinMacroSpeedPercent, ProfileValidator.MaxMacroSpeedPercent);
            if (next == activeProfile.MacroSpeedPercent) return;
            activeProfile.MacroSpeedPercent = next;
            Safe(() => { SaveActiveProfile(); RestartRemapperIfRunning(); });
            Changed();
        }
    }
    public string MacroSpeedLabel => MacroSpeedPercent == 100 ? "Macro speed: 100% (as recorded)"
        : $"Macro speed: {MacroSpeedPercent}% ({(MacroSpeedPercent > 100 ? "faster" : "slower")} than recorded)";
    public string RemapperStatus
    {
        get
        {
            var pad = settings.PadType == VirtualPadType.DualShock4 ? "PS4" : "Xbox 360";
            if (IsBridgeRunning) return $"REMAPPER RUNNING · virtual {pad} pad · 2000 Hz";
            var preflight = bridgeOutput.Preflight();
            return preflight.CanActivate ? $"Virtual {pad} output ready" : "Virtual output blocked: " + preflight.DiagnosticCode;
        }
    }
    public string DuplicateInputStatus => DuplicateInputAcknowledged
        ? "I understand both controllers can send input."
        : "I understand games may receive duplicate input.";
    public string SelectedMacroButtonName => MacroSourceLabel(selectedMacroSource);
    public string SelectedMacroSource
    {
        get => selectedMacroSource;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || string.Equals(value, selectedMacroSource, StringComparison.OrdinalIgnoreCase)) return;
            if (macroRecording) StopMacroRecording();
            selectedMacroSource = value;
            LoadSelectedMacroSteps();
            SetNotice($"Macro editor focused: {SelectedMacroButtonName}.");
            Changed();
        }
    }
    public bool IsMacroRecording
    {
        get => macroRecording;
        private set { macroRecording = value; Changed(); CommandManager.InvalidateRequerySuggested(); }
    }
    public string MacroRecordLabel => IsMacroRecording ? "Stop recording macro" : "Record macro";
    public bool SelectedMacroUnbindSource
    {
        get => selectedMacroUnbindSource;
        set { selectedMacroUnbindSource = value; Changed(); }
    }
    public bool SelectedMacroRepeatWhileHeld
    {
        get => selectedMacroRepeatWhileHeld;
        set { selectedMacroRepeatWhileHeld = value; Changed(); }
    }
    public string MacroEditorStatus
    {
        get
        {
            if (IsMacroRecording) return "Recording button transitions at the 8 ms input poll. Recorded input is not injected while recording.";
            return MacroSteps.Count == 0
                ? "No macro assigned to this button."
                : $"{MacroSteps.Count} steps saved for {SelectedMacroButtonName}. Use Start virtual Xbox output to run it in game.";
        }
    }
    public double MaximumPosition => Math.Max(0, (replay?.Samples.Count ?? 0) - 1);
    public double Position
    {
        get => position;
        set
        {
            if (replay is null || replay.Samples.Count == 0) return;
            position = Math.Clamp((int)value, 0, replay.Samples.Count - 1);
            replayStart = replay.Samples[position].ElapsedMs;
            if (replayClock.IsRunning) replayClock.Restart();
            Apply(replay.Samples[position].State);
        }
    }
    public string PlayLabel => replayClock.IsRunning ? "Pause" : "Play replay";
    public UiCommand Record { get; }
    public UiCommand Stop { get; }
    public UiCommand Refresh { get; }
    public UiCommand Replay { get; }
    public UiCommand ReturnLive { get; }
    public UiCommand Play { get; }
    public UiCommand Export { get; }
    public UiCommand OpenFolder { get; }
    public UiCommand StartBridge { get; }
    public UiCommand StopBridge { get; }
    public UiCommand SelectMacroButton { get; }
    public UiCommand ToggleMacroRecording { get; }
    public UiCommand ClearMacro { get; }
    public UiCommand SaveMacro { get; }
    public UiCommand AssignUnassignedMacro { get; }
    public UiCommand DeleteUnassignedMacro { get; }
    private string newProfileName = "";
    public string NewProfileName
    {
        get => newProfileName;
        set
        {
            newProfileName = value;
            CommandManager.InvalidateRequerySuggested();
        }
    }
    public UiCommand CreateProfile { get; }
    public bool CanImport => CanChangeProfile && !IsBridgeRunning;
    public UiCommand OpenProfileFolder { get; }
    public string LastMacroFired => bridgeHost?.Runtime.LastMacroStarted is { } last
        ? $"Last macro fired: {MacroSourceLabel(last.Source)} at {last.At:HH:mm:ss}"
        : "Last macro fired: none yet (press a macro button)";
    public UiCommand MarkM1 { get; }
    public UiCommand MarkM2 { get; }
    public UiCommand MarkM3 { get; }
    public UiCommand MarkM4 { get; }
    public UiCommand MarkNote { get; }

    public DashboardViewModel()
    {
        bridgeOutput = new VigemController(settings.PadType);
        ApplyInputPreference();
        var startup = library.OpenAtStartup(settings.LastProfile);
        activeProfileName = startup.Name;
        activeProfile = startup.Profile;
        compiledProfile = ProfileCompiler.Compile(activeProfile);
        if (startup.Recovered)
        {
            settings.AutoStartRemapper = false;
            settings.DuplicateInputAcknowledged = false;
            notice = "Could not load the last profile. The original is unchanged. Opened a blank recovery profile.";
            SaveSettings();
        }
        monitor.InputSampled += macroRecorder.Observe;
        Record = new(() => Run(async () => { await Task.Run(() => monitor.StartRecording(CaptureName)); Markers.Clear(); SetNotice("Recording started. Press buttons and use markers to label paddle tests."); }), () => !busy && !IsReplay && !current.Recording && current.Input.IsConnected);
        Stop = new(() => Run(async () => { await Task.Run(() => monitor.StopRecording()); SetNotice("Recording saved locally."); await RefreshAsync(); }), () => !busy && current.Recording);
        Refresh = new(() => Run(RefreshAsync), () => !busy);
        Replay = new(() => Run(LoadReplayAsync), () => !busy && !IsBridgeRunning && !current.Recording && SelectedSession is not null);
        ReturnLive = new(() => { replayClock.Reset(); replay = null; Markers.Clear(); SetNotice("Live input restored. Replay never sends input to a game."); Changed(); }, () => IsReplay && !busy);
        Play = new(TogglePlay, () => IsReplay && replay!.Samples.Count > 0 && !busy);
        Export = new(() => Run(ExportAsync), () => !busy && SelectedSession is not null);
        OpenFolder = new(() => Safe(() => { Directory.CreateDirectory(CaptureStore.DefaultRoot); Process.Start(new ProcessStartInfo(CaptureStore.DefaultRoot) { UseShellExecute = true }); }));
        StartBridge = new(() => { userStoppedRemapper = false; StartRemapper(); }, () => !busy && !IsReplay && !current.Recording && !IsBridgeRunning && current.Input.IsConnected && DuplicateInputAcknowledged && bridgeOutput.Preflight().CanActivate);
        StopBridge = new(() => { userStoppedRemapper = true; StopRemapper(); }, () => IsBridgeRunning);
        SelectMacroButton = new(() => { }, () => true);
        ToggleMacroRecording = new(ToggleMacroRecorder, () => !busy && !IsReplay && current.Input.IsConnected);
        ClearMacro = new(ClearSelectedMacro, () => !busy && !IsMacroRecording && MacroSteps.Count > 0);
        SaveMacro = new(() => Safe(SaveSelectedMacro), () => !busy && !IsMacroRecording);
        AssignUnassignedMacro = new(() => Safe(AssignSelectedUnassigned), () => !busy && !IsMacroRecording && SelectedUnassignedMacro is not null);
        DeleteUnassignedMacro = new(() => Safe(DeleteSelectedUnassigned), () => !busy && SelectedUnassignedMacro is not null);
        CreateProfile = new(() => Safe(() =>
        {
            var name = library.UniqueName(NewProfileName);
            library.Save(name, BridgeProfile.CreateDefault());
            LoadProfile(name);
            activeProfileSource = "new profile";
            NewProfileName = "";
            RefreshProfileList();
            RestartRemapperIfRunning();
            Changed();
        }), () => CanChangeProfile && !string.IsNullOrWhiteSpace(NewProfileName));
        OpenProfileFolder = new(() => Safe(() => { Directory.CreateDirectory(library.Root); Process.Start(new ProcessStartInfo(library.Root) { UseShellExecute = true }); }));
        MarkM1 = MarkerCommand("M1"); MarkM2 = MarkerCommand("M2"); MarkM3 = MarkerCommand("M3"); MarkM4 = MarkerCommand("M4");
        MarkNote = new(() => AddMarker(MarkerNote), () => current.Recording && !busy && !string.IsNullOrWhiteSpace(MarkerNote));
        RefreshProfileList();
        RefreshProfileViews();
        timer.Tick += Tick;
    }

    public void Start()
    {
        monitor.StartMonitoring();
        timer.Start();
        Run(RefreshAsync);
    }

    private UiCommand MarkerCommand(string label) => new(() => AddMarker(label), () => current.Recording && !busy);
    private void AddMarker(string label) => Run(async () =>
    {
        await Task.Run(() => monitor.Mark(label));
        Markers.Add(new(TimeSpan.FromMilliseconds(monitor.Snapshot.ElapsedMs).ToString(@"mm\:ss\.fff", CultureInfo.InvariantCulture), label));
        SetNotice($"Marker saved: {label}. This labels your observation, not an independent paddle signal.");
    });

    private void Tick(object? sender, EventArgs e)
    {
        current = monitor.Snapshot;
        if (bridgeHost is { } host)
        {
            if (host.Fault is { } fault)
            {
                userStoppedRemapper = true;
                host.Dispose();
                bridgeHost = null;
                SetNotice("Remapper faulted and stopped (virtual pad released): " + fault.Message);
            }
            else loopStats = FormattableString.Invariant($"Output loop {host.Ticks:N0} ticks · worst tick {host.MaxTickMilliseconds:F2} ms");
        }
        TryAutoStartRemapper();
        if (IsMacroRecording)
        {
            var count = macroRecorder.Count;
            if (count != recordedStepCount) { recordedStepCount = count; ShowSteps(macroRecorder.Snapshot()); }
            if (!macroRecorder.IsRecording) { StopMacroRecording(); SetNotice("Macro stopped at the 256-step safety limit."); }
        }
        if (!IsReplay) Apply(current.Input);
        else if (replayClock.IsRunning && replay!.Samples.Count > 0)
        {
            var elapsed = replayStart + replayClock.Elapsed.TotalMilliseconds;
            while (position + 1 < replay.Samples.Count && replay.Samples[position + 1].ElapsedMs <= elapsed) position++;
            if (position == replay.Samples.Count - 1) replayClock.Stop();
            Apply(replay.Samples[position].State);
        }
        Changed();
        CommandManager.InvalidateRequerySuggested();
        if (current.SaveRevision != revision && !busy) { revision = current.SaveRevision; Run(RefreshAsync); }
    }

    private void Apply(NormalizedInputState input)
    {
        displayed = input;
        foreach (var button in Buttons) button.Update(input.Buttons);
        Changed();
    }

    public void SelectMacroSource(object? source)
    {
        if (source is ButtonLight button) SelectedMacroButton = button.Mask;
        else if (source is ControllerButtons mask) SelectedMacroButton = mask;
        else if (source is MacroSourceOption option) SelectedMacroSource = option.Key;
    }

    private ControllerButtons SelectedMacroButton
    {
        set => SelectedMacroSource = value.ToString();
    }

    private void ToggleMacroRecorder()
    {
        if (IsMacroRecording) { StopMacroRecording(); return; }
        MacroSteps.Clear();
        recordedStepCount = 0;
        macroRecorder.Begin(current.Input.Buttons, monitor.Now);
        IsMacroRecording = true;
        SetNotice($"● Recording for {SelectedMacroButtonName}: do the inputs now (buttons, D-pad or left stick), then press Stop recording.");
    }

    private void StopMacroRecording()
    {
        if (!IsMacroRecording) return;
        IsMacroRecording = false;
        var recorded = macroRecorder.End();
        if (!recorded.Any(x => x.Kind != "Wait"))
        {
            // Nothing was pressed: keep the macro that was there instead of saving an empty one over it.
            LoadSelectedMacroSteps();
            SetNotice($"Nothing was recorded for {SelectedMacroButtonName} (press buttons or move the left stick while recording). Nothing was changed.");
            return;
        }
        ShowSteps(recorded);
        Safe(SaveSelectedMacro);
    }

    private void ShowSteps(IEnumerable<RecordedMacroStep> steps)
    {
        MacroSteps.Clear();
        foreach (var step in steps) MacroSteps.Add(new(MacroSteps.Count + 1, step.Kind, step.Action, step.DurationMs));
        Changed();
    }

    private DateTime clearArmedUntil;
    private string clearArmedFor = "";

    private void ClearSelectedMacro()
    {
        // Two clicks within 4 seconds: a single stray click must never delete a macro.
        if (clearArmedFor != SelectedMacroSource || DateTime.UtcNow > clearArmedUntil)
        {
            clearArmedFor = SelectedMacroSource;
            clearArmedUntil = DateTime.UtcNow.AddSeconds(4);
            SetNotice($"Click Clear again within 4 seconds to delete the macro on {SelectedMacroButtonName}.");
            return;
        }
        clearArmedFor = "";
        activeProfile.ButtonMacros.Remove(SelectedMacroSource);
        RestoreDefaultSourceMapping(SelectedMacroSource);
        MacroSteps.Clear();
        Safe(() => { SaveActiveProfile(); RestartRemapperIfRunning(); });
        SetNotice($"Macro cleared for {SelectedMacroButtonName}.");
    }

    private void SaveSelectedMacro()
    {
        if (MacroSteps.Count == 0)
        {
            // Deleting is only done by Clear; an empty Save never removes a macro.
            SetNotice($"No steps to save for {SelectedMacroButtonName}. Use Clear to remove a macro.");
            return;
        }
        else
        {
            activeProfile.ButtonMacros[SelectedMacroSource] = new RecordedMacro(
                SelectedMacroSource,
                MacroSteps.Select(row => new RecordedMacroStep(row.Kind, row.Action, row.DurationMs)).ToArray(),
                UnbindSource: SelectedMacroUnbindSource,
                Playback: SelectedMacroRepeatWhileHeld ? RecordedMacro.RepeatWhileHeld : RecordedMacro.PlayOnce);
            RestoreDefaultSourceMapping(SelectedMacroSource);
        }
        SaveActiveProfile();
        RestartRemapperIfRunning();
        SetNotice($"Macro saved for {SelectedMacroButtonName} in profile '{activeProfileName}'.");
    }

    private void LoadSelectedMacroSteps()
    {
        MacroSteps.Clear();
        selectedMacroUnbindSource = true;
        selectedMacroRepeatWhileHeld = false;
        if (!activeProfile.ButtonMacros.TryGetValue(SelectedMacroSource, out var macro)) { Changed(); return; }
        selectedMacroUnbindSource = macro.UnbindSource;
        selectedMacroRepeatWhileHeld = macro.RepeatsWhileHeld;
        ShowSteps(macro.Steps);
    }

    private void RestoreDefaultSourceMapping(string source)
    {
        var defaults = ProfileCompiler.DefaultControllerMappings();
        if (defaults.TryGetValue(source, out var action)) activeProfile.PrimaryMappings[source] = action;
    }

    private void SaveActiveProfile()
    {
        try
        {
            var next = ProfileCompiler.Compile(activeProfile);
            library.Save(activeProfileName, activeProfile);
            compiledProfile = next;
        }
        catch
        {
            // Discard a rejected in-memory edit before another setting can save it.
            activeProfile = ProfileStore.Load(library.PathFor(activeProfileName));
            compiledProfile = ProfileCompiler.Compile(activeProfile);
            RefreshProfileViews();
            throw;
        }
        RefreshMacroIndicators();
    }

    /// <summary>Marks every button/stick/touch source that has a macro, and rebuilds the mapping list.</summary>
    private void RefreshMacroIndicators()
    {
        foreach (var light in Buttons) light.SetHasMacro(activeProfile.ButtonMacros.ContainsKey(light.Mask.ToString()));
        foreach (var option in ButtonMacroSources.Concat(StickMacroSources).Concat(TouchMacroSources)) option.SetHasMacro(activeProfile.ButtonMacros.ContainsKey(option.Key));
        Mappings.Clear();
        foreach (var row in compiledProfile.PrimaryMappings.OrderBy(x => x.Key.ToString()))
        {
            var macro = activeProfile.ButtonMacros.GetValueOrDefault(row.Key.ToString());
            Mappings.Add(new(row.Key.ToString(), macro is null ? ActionLabel(row.Value) : $"★ Macro ({macro.Steps.Length} steps)"));
        }
        foreach (var (key, macro) in activeProfile.ButtonMacros.Where(m => !Enum.TryParse<ControllerButtons>(m.Key, out _)).OrderBy(m => m.Key))
            Mappings.Add(new(MacroSourceLabel(key), $"★ Macro ({macro.Steps.Length} steps)"));
    }

    private void LoadProfile(string name)
    {
        if (IsMacroRecording) StopMacroRecording();
        var loaded = library.LoadOrCreate(name);
        var compiled = ProfileCompiler.Compile(loaded);
        activeProfile = loaded;
        compiledProfile = compiled;
        activeProfileName = name;
        SaveSettings();
        RefreshProfileViews();
        SetNotice($"Profile '{name}' loaded: {loaded.ButtonMacros.Count} button macros, {loaded.UnassignedMacros.Count} waiting for a button.");
    }

    private void RefreshProfileList()
    {
        Profiles.Clear();
        foreach (var name in library.List()) Profiles.Add(name);
        if (!Profiles.Contains(activeProfileName, StringComparer.OrdinalIgnoreCase)) Profiles.Insert(0, activeProfileName);
        // Clearing the list blanks the ComboBox; re-announce the selection once the new items are in place.
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() =>
            PropertyChanged?.Invoke(this, new(nameof(SelectedProfile))), DispatcherPriority.Background);
    }

    private void RefreshProfileViews()
    {
        RefreshMacroIndicators();
        UnassignedMacros.Clear();
        foreach (var (key, macro) in activeProfile.UnassignedMacros.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            UnassignedMacros.Add(new(key, key.StartsWith("DS4 ", StringComparison.Ordinal) ? key[4..] : key,
                FormattableString.Invariant($"{macro.Steps.Length} steps · {macro.Steps.Where(x => x.Kind == "Wait").Sum(x => x.DurationMs)} ms{(macro.RepeatsWhileHeld ? " · hold" : "")}")));
        SelectedUnassignedMacro = null;
        LoadSelectedMacroSteps();
        Changed();
    }

    private void AssignSelectedUnassigned()
    {
        var row = SelectedUnassignedMacro ?? throw new InvalidOperationException("Select an imported macro first.");
        if (!activeProfile.UnassignedMacros.Remove(row.Key, out var macro)) return;
        var replaced = activeProfile.ButtonMacros.TryGetValue(SelectedMacroSource, out var previous);
        activeProfile.ButtonMacros[SelectedMacroSource] = macro with { SourceButton = SelectedMacroSource };
        // The replaced macro is parked, not lost.
        if (replaced)
        {
            var parked = "Was " + SelectedMacroSource;
            for (var i = 2; activeProfile.UnassignedMacros.ContainsKey(parked); i++) parked = $"Was {SelectedMacroSource} ({i})";
            activeProfile.UnassignedMacros[parked] = previous! with { SourceButton = parked };
        }
        RestoreDefaultSourceMapping(SelectedMacroSource);
        SaveActiveProfile();
        RestartRemapperIfRunning();
        RefreshProfileViews();
        SetNotice($"'{row.Label}' now plays from {SelectedMacroButtonName}." + (replaced ? " The previous macro was moved to the unassigned list." : ""));
    }

    private void DeleteSelectedUnassigned()
    {
        var row = SelectedUnassignedMacro ?? throw new InvalidOperationException("Select an imported macro first.");
        activeProfile.UnassignedMacros.Remove(row.Key);
        SaveActiveProfile();
        RefreshProfileViews();
        SetNotice($"Removed '{row.Label}' from profile '{activeProfileName}'. The DS4Windows original is untouched.");
    }

    public static IReadOnlyList<string> FindDs4ProfileFolders() => Ds4ProfileImporter.FindProfileFolders();

    /// <summary>Profiles in <paramref name="folder"/> that already exist here, so the window can ask before replacing.</summary>
    public IReadOnlyList<string> Ds4ImportConflicts(string folder) => Directory.EnumerateFiles(folder, "*.xml")
        .Select(Path.GetFileNameWithoutExtension).OfType<string>()
        .Where(name => library.Exists(name)).ToArray();

    /// <summary>Reads a DS4Windows profile folder (never writing to it) and saves each profile into this app's library.</summary>
    public void ImportDs4Profiles(string folder, bool replaceExisting) => Run(async () =>
    {
        if (IsBridgeRunning) throw new InvalidOperationException("Stop the remapper before importing profiles.");
        var results = await Task.Run(() => Ds4ProfileImporter.ImportFolder(folder));
        int saved = 0, macros = 0, needButton = 0, skipped = 0, unchanged = 0;
        var names = new List<string>();
        await Task.Run(() =>
        {
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var result in results)
            {
                skipped += result.SkippedCount;
                if (result.AssignedCount + result.UnassignedCount == 0) continue;
                if (library.IsIdentical(result.Name, result.Profile)) { unchanged++; continue; } // already imported, nothing new
                var target = ProfileLibrary.SafeName(result.Name);
                var name = replaceExisting && destinations.Add(target) ? target : library.UniqueName(target);
                destinations.Add(name);
                library.Save(name, result.Profile);
                names.Add(name);
                saved++; macros += result.AssignedCount; needButton += result.UnassignedCount;
            }
        });
        RefreshProfileList();
        if (names.Contains(activeProfileName, StringComparer.OrdinalIgnoreCase)) LoadProfile(activeProfileName);
        Ds4ImportReport = FormattableString.Invariant(
            $"Imported {saved} profiles ({macros} macros on buttons, {needButton} waiting for a button, {skipped} empty/unsupported skipped{(unchanged > 0 ? $", {unchanged} already up to date" : "")}). DS4Windows files were only read.");
        SetNotice(Ds4ImportReport + (saved > 0 ? " Select a profile to use it." : ""));
    });

    public string Ds4ImportReport { get; private set; } = "Reads DS4Windows .xml profiles without changing them.";

    /// <summary>Applies the active profile to a running remapper without disconnecting the virtual pad.</summary>
    private void RestartRemapperIfRunning()
    {
        if (bridgeHost is not { IsRunning: true } host) return;
        compiledProfile = ProfileCompiler.Compile(activeProfile);
        host.Runtime.SwapProfile(compiledProfile, activeProfile.ButtonMacros.Values);
    }

    private async Task RefreshAsync()
    {
        var entries = await Task.Run(() =>
        {
            Directory.CreateDirectory(CaptureStore.DefaultRoot);
            return Directory.EnumerateFiles(CaptureStore.DefaultRoot, "*.jsonl*")
                .OrderByDescending(File.GetLastWriteTimeUtc).Take(100).Select(path =>
                {
                    try
                    {
                        var s = CaptureStore.Load(path);
                        return new SessionEntry(path, s.Header.Name, $"{s.Header.StartedUtc.ToLocalTime():g} · {s.Samples.Count:N0} samples · {(s.IsComplete ? "saved" : "partial")}");
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                    { return new SessionEntry(path, Path.GetFileName(path), "Unreadable: " + error.Message); }
                }).ToArray();
        });
        var selected = SelectedSession?.Path ?? current.SavedPath;
        Sessions.Clear(); foreach (var entry in entries) Sessions.Add(entry);
        SelectedSession = Sessions.FirstOrDefault(x => x.Path == selected) ?? Sessions.FirstOrDefault();
        Changed();
    }

    private async Task LoadReplayAsync()
    {
        var path = SelectedSession?.Path ?? throw new InvalidOperationException("Select a saved capture.");
        if (IsBridgeRunning) throw new InvalidOperationException("Stop the remapper before replay.");
        var loaded = await Task.Run(() => CaptureStore.Load(path));
        if (loaded.Samples.Count == 0) throw new InvalidDataException("This capture has no readable samples.");
        replayClock.Reset(); replay = loaded; position = 0; replayStart = loaded.Samples[0].ElapsedMs;
        Markers.Clear(); foreach (var marker in loaded.Markers) Markers.Add(new(TimeSpan.FromMilliseconds(marker.ElapsedMs).ToString(@"mm\:ss\.fff", CultureInfo.InvariantCulture), marker.Label));
        Apply(loaded.Samples[0].State);
        SetNotice(loaded.Warning.Length > 0 ? loaded.Warning : "Replay loaded. Press Play or drag the timeline to inspect every saved sample.");
    }

    private void TogglePlay()
    {
        if (replayClock.IsRunning) replayClock.Stop();
        else if (replay is not null)
        {
            if (position == replay.Samples.Count - 1) position = 0;
            replayStart = replay.Samples[position].ElapsedMs;
            replayClock.Restart();
        }
        Changed();
    }

    private async Task ExportAsync()
    {
        var path = SelectedSession?.Path ?? throw new InvalidOperationException("Select a saved capture.");
        var target = Path.Combine(CaptureStore.DefaultRoot, Path.GetFileNameWithoutExtension(path) + "-" + Guid.NewGuid().ToString("N")[..8] + ".csv");
        await Task.Run(() => CaptureStore.ExportCsv(CaptureStore.Load(path), target));
        SetNotice("CSV exported: " + target);
    }

    /// <summary>
    /// Keeps the virtual controller on like DS4Windows: starts when a controller is connected and again after a
    /// reconnect. A manual Stop is respected until Start is pressed; failures back off for 5 seconds.
    /// </summary>
    private void TryAutoStartRemapper()
    {
        if (!settings.AutoStartRemapper || IsMacroRecording || userStoppedRemapper || IsBridgeRunning || busy || IsReplay || current.Recording) return;
        if (!current.Input.IsConnected || !settings.DuplicateInputAcknowledged || DateTime.UtcNow < nextAutoStart) return;
        nextAutoStart = DateTime.UtcNow.AddSeconds(5);
        if (!bridgeOutput.Preflight().CanActivate) return;
        StartRemapper();
    }

    private void StartRemapper()
    {
        Safe(() =>
        {
            // A host whose controller disconnected has already released the pad; clear it before starting again.
            bridgeHost?.Dispose();
            bridgeHost = null;
            compiledProfile = ProfileCompiler.Compile(activeProfile);
            var runtime = new BridgeRuntime(bridgeInput, bridgeOutput, (uint)SelectedSlot, compiledProfile, activeProfile.ButtonMacros.Values);
            var host = new BridgeHost(runtime);
            host.Start();
            bridgeHost = host;
            SetNotice($"Remapper ON · profile '{activeProfileName}' · {InputDevice} → virtual {(settings.PadType == VirtualPadType.DualShock4 ? "PS4" : "Xbox 360")} pad.");
        });
    }

    private void StopRemapper()
    {
        Safe(() =>
        {
            bridgeHost?.Dispose();
            bridgeHost = null;
            SetNotice("Remapper stopped and virtual controller detached.");
        });
    }


    private async void Run(Func<Task> action)
    {
        if (busy) return;
        busy = true; Changed();
        try { await action(); }
        catch (Exception error) { SetNotice("Could not complete action: " + error.Message); }
        finally { busy = false; Changed(); CommandManager.InvalidateRequerySuggested(); }
    }
    private void Safe(Action action) { try { action(); } catch (Exception error) { SetNotice(error.Message); } }
    private void SetNotice(string message) { notice = message; Changed(); }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed() => PropertyChanged?.Invoke(this, new(null));
    private static string ButtonName(ControllerButtons button) => button switch
    {
        ControllerButtons.South => "A / South", ControllerButtons.East => "B / East", ControllerButtons.West => "X / West", ControllerButtons.North => "Y / North",
        ControllerButtons.LeftShoulder => "LB", ControllerButtons.RightShoulder => "RB", ControllerButtons.LeftStick => "L3 Pressed In", ControllerButtons.RightStick => "R3 Pressed In",
        ControllerButtons.Guide => "PS / Guide", ControllerButtons.Touchpad => "Touchpad click",
        ControllerButtons.Back => "Share / Back", ControllerButtons.Start => "Options / Start",
        _ => button.ToString()
    };

    private static string MacroSourceLabel(string key)
    {
        foreach (var button in Enum.GetValues<ControllerButtons>().Where(x => x != ControllerButtons.None))
            if (string.Equals(key, button.ToString(), StringComparison.OrdinalIgnoreCase)) return ButtonName(button);
        return key switch
        {
            "LeftStickUp" => "L3 Up",
            "LeftStickDown" => "L3 Down",
            "LeftStickLeft" => "L3 Left",
            "LeftStickRight" => "L3 Right",
            "RightStickUp" => "R3 Up",
            "RightStickDown" => "R3 Down",
            "RightStickLeft" => "R3 Left",
            "RightStickRight" => "R3 Right",
            "LeftTrigger" => "LT / L2",
            "RightTrigger" => "RT / R2",
            "TouchLeft" => "Touch left",
            "TouchRight" => "Touch right",
            "TouchUpper" => "Touch upper",
            "TouchMulti" => "Two-finger touch",
            "SwipeLeft" => "Swipe left",
            "SwipeRight" => "Swipe right",
            "SwipeUp" => "Swipe up",
            "SwipeDown" => "Swipe down",
            _ => key
        };
    }

    private static string ActionLabel(OutputAction action) => action.Kind switch
    {
        OutputKind.Disabled => "Disabled",
        OutputKind.VirtualButton => action.Button.ToString(),
        OutputKind.KeyboardKey => "Key " + action.Code,
        OutputKind.MouseButton => "Mouse " + action.Code,
        OutputKind.Analog => action.Analog.ToString(),
        _ => action.Kind.ToString()
    };

    public async ValueTask DisposeAsync()
    {
        timer.Stop();
        monitor.InputSampled -= macroRecorder.Observe;
        try { bridgeHost?.Dispose(); }
        finally
        {
            bridgeHost = null;
            bridgeOutput.Dispose();
            await monitor.DisposeAsync();
        }
    }
}
