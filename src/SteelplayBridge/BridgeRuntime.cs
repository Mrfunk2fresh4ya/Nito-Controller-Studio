namespace SteelplayBridge;

public interface IInputSource
{
    NormalizedInputState Read(uint userIndex);
}

public interface IVirtualControllerOutput
{
    void UpdateInput(NormalizedInputState state);
    void Activate(MacroActivation activation);
    void Detach();
}

public interface IVirtualReportOutput : IVirtualControllerOutput
{
    void UpdateReport(SteelplayBridge.Output.X360ControllerReport report);
}

public sealed class BridgeRuntime
{
    private readonly IInputSource input;
    private readonly IVirtualControllerOutput output;
    private readonly uint userIndex;
    private readonly TimeSpan macroTimeout;
    private MacroEngine macros;
    private SteelplayBridge.Profiles.CompiledProfile? profile;
    private IReadOnlyDictionary<string, (MacroTimeline Timeline, bool RepeatWhileHeld)> buttonMacros =
        new Dictionary<string, (MacroTimeline, bool)>(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, MacroTimeline> chordTaps = new(StringComparer.OrdinalIgnoreCase);
    private NormalizedInputState lastState;
    private TimeSpan? droppedAt;

    /// <summary>True while the physical controller is disconnected and the virtual pad is holding neutral.</summary>
    public bool InputDropped => droppedAt is not null;
    private readonly TouchGestureTracker touchGestures = new();
    private TouchGestures gestures;
    private readonly MacroScheduler scheduler = new();
    private readonly Dictionary<string, bool> triggerState = new(StringComparer.OrdinalIgnoreCase);
    private readonly object gate = new();
    private readonly TimeProvider clock;
    private readonly long started;
    private bool stopped;
    private BridgeRuntimeState status;

    public BridgeRuntime(IInputSource input, IVirtualControllerOutput output, uint userIndex,
        IEnumerable<MacroDefinition> definitions, TimeSpan? macroTimeout = null, TimeProvider? timeProvider = null)
    {
        this.input = input ?? throw new ArgumentNullException(nameof(input));
        this.output = output ?? throw new ArgumentNullException(nameof(output));
        clock = timeProvider ?? TimeProvider.System;
        started = clock.GetTimestamp();
        this.userIndex = userIndex;
        this.macroTimeout = macroTimeout ?? TimeSpan.FromMilliseconds(180);
        macros = new MacroEngine(definitions, this.macroTimeout);
        status = output is SteelplayBridge.Output.IVirtualController ? BridgeRuntimeState.Stopped : BridgeRuntimeState.Running;
    }

    public BridgeRuntime(IInputSource input, IVirtualControllerOutput output, uint userIndex,
        SteelplayBridge.Profiles.CompiledProfile profile, IEnumerable<RecordedMacro> recordedMacros,
        TimeSpan? macroTimeout = null, TimeProvider? timeProvider = null)
        : this(input, output, userIndex, profile.Macros, macroTimeout, timeProvider)
    {
        ApplyProfile(profile, recordedMacros);
    }

    /// <summary>
    /// Switches profile while running without detaching the virtual pad, so the game never sees a disconnect.
    /// Running macros are cancelled; sources already held stay latched until released, so nothing fires by surprise.
    /// </summary>
    public void SwapProfile(SteelplayBridge.Profiles.CompiledProfile next, IEnumerable<RecordedMacro> recordedMacros)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(recordedMacros);
        if (profile is null) throw new InvalidOperationException("Only profile-driven runtimes can swap profiles.");
        var engine = new MacroEngine(next.Macros, macroTimeout); // validate before touching live state
        lock (gate)
        {
            ApplyProfile(next, recordedMacros);
            macros = engine;
            scheduler.CancelAll();
            triggerState.Clear();
            touchGestures.Reset();
            foreach (var key in buttonMacros.Keys) triggerState[key] = IsMacroSourceActive(key, lastState, gestures);
        }
    }

    private void ApplyProfile(SteelplayBridge.Profiles.CompiledProfile next, IEnumerable<RecordedMacro> recordedMacros)
    {
        var timelines = recordedMacros.ToDictionary(x => x.SourceButton, x => (ToTimeline(x), x.RepeatsWhileHeld),
            StringComparer.OrdinalIgnoreCase);
        var taps = new Dictionary<string, MacroTimeline>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in next.Macros)
        {
            var action = SteelplayBridge.Profiles.ProfileCompiler.ParseAction(definition.OutputAction);
            if (action.Kind is SteelplayBridge.Profiles.OutputKind.VirtualButton or SteelplayBridge.Profiles.OutputKind.Analog)
                taps[definition.Name] = new MacroTimeline(definition.Name,
                    [MacroStep.ButtonDown(action), MacroStep.Wait(ChordTapDuration), MacroStep.ButtonUp(action)], 1);
        }
        profile = next;
        touchGestures.Mode = next.TouchpadButtonMode;
        buttonMacros = timelines;
        chordTaps = taps;
        scheduler.SpeedPercent = next.MacroSpeedPercent;
    }

    /// <summary>How long a chord-sequence (M1-M4) activation holds its output: two 60 Hz frames plus margin.</summary>
    public static readonly TimeSpan ChordTapDuration = TimeSpan.FromMilliseconds(40);

    /// <summary>DS4Windows treats a stick direction as pressed beyond 55/127 of full travel.</summary>
    public const float StickDirectionThreshold = 55f / 127f;

    /// <summary>DS4Windows treats L2/R2 as pressed above 100/255.</summary>
    public const float TriggerThreshold = 100f / 255f;

    public Exception? Fault { get; private set; }

    /// <summary>Last recorded macro started and when (for the app's "last macro fired" line).</summary>
    public (string Source, DateTimeOffset At)? LastMacroStarted { get; private set; }

    /// <summary>Plays a timeline on the virtual pad right away (diagnostic test presses).</summary>
    public void Inject(MacroTimeline timeline)
    {
        lock (gate) scheduler.Start(timeline, clock.GetElapsedTime(started));
    }

    public BridgeRuntimeState Status => status;

    public void Start()
    {
        lock (gate)
        {
            if (status == BridgeRuntimeState.Running) return;
            if (status == BridgeRuntimeState.Faulted)
                throw new InvalidOperationException("Runtime must be recreated after a fault.");
            status = BridgeRuntimeState.Starting;
            try
            {
                if (output is SteelplayBridge.Output.IVirtualController virtualController)
                {
                    var preflight = virtualController.Preflight();
                    if (!preflight.CanActivate || !(preflight.Capabilities.SupportsX360 || preflight.Capabilities.SupportsDualShock4))
                        throw new InvalidOperationException($"Virtual output preflight failed: {preflight.DiagnosticCode}.");
                    virtualController.Attach();
                }
                stopped = false;
                status = BridgeRuntimeState.Running;
            }
            catch
            {
                stopped = true;
                status = BridgeRuntimeState.Faulted;
                throw;
            }
        }
    }

    public void ProcessOnce()
    {
        lock (gate)
        {
            if (stopped || status != BridgeRuntimeState.Running) return;
            try
            {
                var state = input.Read(userIndex);
                lastState = state;
                if (stopped) return;
                if (!state.IsConnected)
                {
                    if (profile is null) { Stop(); return; }
                    HoldNeutralDuringDrop();
                    return;
                }
                if (droppedAt is { } since)
                {
                    BridgeEventLog.Write($"controller back after {(clock.GetElapsedTime(started) - since).TotalMilliseconds:F0} ms");
                    droppedAt = null;
                }
                var now = clock.GetElapsedTime(started);
                var activations = macros.Observe((ushort)state.Buttons, now);
                if (profile is not null && output is IVirtualReportOutput reportOutput)
                {
                    gestures = touchGestures.Update(state.Touch, state.IsPressed(ControllerButtons.Touchpad), now);
                    StartRecordedMacros(state, now);
                    // Chord macros become timed taps on the same scheduler, so they share ownership rules.
                    foreach (var activation in activations)
                        if (chordTaps.TryGetValue(activation.Name, out var tap)) scheduler.Start(tap, now);
                    scheduler.Tick(now);
                    reportOutput.UpdateReport(SteelplayBridge.Output.OutputCoordinator.BuildReport(profile, state, scheduler.ActiveOutputs));
                    return;
                }
                output.UpdateInput(state);
                foreach (var activation in activations)
                {
                    if (stopped) break;
                    output.Activate(activation);
                }
            }
            catch (Exception primary)
            {
                Fault = primary;
                BridgeEventLog.Write("remapper fault: " + primary.GetType().Name + ": " + primary.Message);
                try { Stop(); }
                catch (Exception cleanup) { Fault = new AggregateException(primary, cleanup); throw Fault; }
                finally { status = BridgeRuntimeState.Faulted; }
                throw;
            }
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            if (stopped) return;
            status = BridgeRuntimeState.Stopping;
            stopped = true;
            macros.Reset();
            scheduler.CancelAll();
            triggerState.Clear();
            try { output.Detach(); }
            finally { status = BridgeRuntimeState.Stopped; }
        }
    }

    /// <summary>
    /// A wireless link hiccup must not unplug the virtual pad: re-plugging makes the game drop the controller and
    /// can pop up Windows dialogs that steal focus. Instead release everything and keep the pad connected, neutral.
    /// </summary>
    private void HoldNeutralDuringDrop()
    {
        if (droppedAt is null)
        {
            droppedAt = clock.GetElapsedTime(started);
            BridgeEventLog.Write("controller dropped: holding the virtual pad neutral (still connected)");
            scheduler.CancelAll();
            macros.Reset();
            triggerState.Clear();
            touchGestures.Reset();
            if (output is IVirtualReportOutput reportOutput) reportOutput.UpdateReport(SteelplayBridge.Output.X360ControllerReport.Neutral);
        }
    }

    private void StartRecordedMacros(NormalizedInputState state, TimeSpan now)
    {
        foreach (var pair in buttonMacros)
        {
            var active = IsMacroSourceActive(pair.Key, state, gestures);
            var wasActive = triggerState.TryGetValue(pair.Key, out var previous) && previous;
            triggerState[pair.Key] = active;
            var (timeline, repeatWhileHeld) = pair.Value;
            if (active && !wasActive)
            {
                // A repeat-while-held macro that is still finishing its last pass simply resumes repeating.
                if (repeatWhileHeld && scheduler.IsRunning(pair.Key)) scheduler.ResumeTrigger(pair.Key);
                else scheduler.Start(timeline, now, pair.Key, repeatWhileHeld);
                LastMacroStarted = (pair.Key, DateTimeOffset.Now);
            }
            else if (!active && wasActive && repeatWhileHeld) scheduler.ReleaseTrigger(pair.Key);
        }
    }

    private static bool IsMacroSourceActive(string source, NormalizedInputState state, TouchGestures touch)
    {
        if (Enum.TryParse<TouchGestures>(source, true, out var gesture) && gesture != TouchGestures.None && !int.TryParse(source, out _))
            return (touch & gesture) != 0;
        if (Enum.TryParse<ControllerButtons>(source, true, out var button) && button != ControllerButtons.None)
            return state.IsPressed(button);
        const float threshold = StickDirectionThreshold;
        return source switch
        {
            "LeftStickUp" => state.LeftY > threshold,
            "LeftStickDown" => state.LeftY < -threshold,
            "LeftStickLeft" => state.LeftX < -threshold,
            "LeftStickRight" => state.LeftX > threshold,
            "RightStickUp" => state.RightY > threshold,
            "RightStickDown" => state.RightY < -threshold,
            "RightStickLeft" => state.RightX < -threshold,
            "RightStickRight" => state.RightX > threshold,
            "LeftTrigger" => state.LeftTrigger > TriggerThreshold,
            "RightTrigger" => state.RightTrigger > TriggerThreshold,
            _ => false
        };
    }

    private static MacroTimeline ToTimeline(RecordedMacro macro) => new(
        macro.SourceButton,
        macro.Steps.Select(step => step.Kind switch
        {
            "ButtonDown" => MacroStep.ButtonDown(SteelplayBridge.Profiles.ProfileCompiler.ParseAction(step.Action)),
            "ButtonUp" => MacroStep.ButtonUp(SteelplayBridge.Profiles.ProfileCompiler.ParseAction(step.Action)),
            "Wait" => MacroStep.Wait(TimeSpan.FromMilliseconds(step.DurationMs)),
            _ => throw new InvalidDataException($"Unsupported macro step kind '{step.Kind}'.")
        }),
        macro.RepeatCount);
}
