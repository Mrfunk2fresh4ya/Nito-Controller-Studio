using SteelplayBridge.Profiles;

namespace SteelplayBridge;

public enum MacroStepKind { ButtonDown, ButtonUp, Wait }

public sealed record MacroStep(MacroStepKind Kind, OutputAction Action, TimeSpan Duration)
{
    public static MacroStep ButtonDown(OutputAction action) => new(MacroStepKind.ButtonDown, action, TimeSpan.Zero);
    public static MacroStep ButtonUp(OutputAction action) => new(MacroStepKind.ButtonUp, action, TimeSpan.Zero);
    public static MacroStep Wait(TimeSpan duration) => new(MacroStepKind.Wait, OutputAction.Disabled, duration);
}

public sealed class MacroTimeline
{
    public const int MaxSteps = 256;
    public static readonly TimeSpan MaxExpandedDuration = TimeSpan.FromSeconds(60);

    public MacroTimeline(string name, IEnumerable<MacroStep> steps, int repeatCount)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("Macro name is required.");
        ArgumentNullException.ThrowIfNull(steps);
        var materialized = steps.ToArray();
        if (materialized.Length is 0 or > MaxSteps) throw new InvalidDataException("Macro must contain 1 to 256 steps.");
        if (repeatCount is < 1 or > 100) throw new InvalidDataException("Macro repeat count must be between 1 and 100.");
        var duration = TimeSpan.FromTicks(materialized.Sum(step =>
        {
            if (step.Kind != MacroStepKind.Wait) return 0L;
            if (step.Duration <= TimeSpan.Zero || step.Duration > TimeSpan.FromSeconds(10))
                throw new InvalidDataException("Macro waits must be between 1 ms and 10000 ms.");
            return step.Duration.Ticks;
        }) * repeatCount);
        if (duration > MaxExpandedDuration) throw new InvalidDataException("Macro expanded duration cannot exceed 60 seconds.");
        Name = name;
        Steps = materialized;
        RepeatCount = repeatCount;
    }

    public string Name { get; }
    public IReadOnlyList<MacroStep> Steps { get; }
    public int RepeatCount { get; }
}

/// <summary>
/// Plays macro timelines against a monotonic clock. Every instance owns the outputs it pressed, and the
/// published output set is the union of all owners, so overlapping passes never release each other's buttons.
/// </summary>
public sealed class MacroScheduler
{
    /// <summary>Gap between passes of a repeat-while-held macro; matches DS4Windows "Hold Macro".</summary>
    public static readonly TimeSpan HoldRepeatGap = TimeSpan.FromMilliseconds(50);

    private readonly Dictionary<OutputAction, int> owners = [];
    private readonly List<Instance> running = [];
    private readonly List<OutputAction> emitted = [];
    private int speedPercent = 100;

    public IReadOnlyCollection<OutputAction> ActiveOutputs => owners.Keys;
    public int RunningCount => running.Count;

    /// <summary>Scales every wait: 200 plays twice as fast, 50 half as fast.</summary>
    public int SpeedPercent
    {
        get => speedPercent;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1000);
            speedPercent = value;
        }
    }

    public void Start(MacroTimeline timeline, TimeSpan now) => Start(timeline, now, key: null, repeatWhileHeld: false);

    public void Start(MacroTimeline timeline, TimeSpan now, string? key, bool repeatWhileHeld)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        ArgumentOutOfRangeException.ThrowIfLessThan(now, TimeSpan.Zero);
        if (repeatWhileHeld && key is null) throw new ArgumentException("Repeat-while-held macros need a trigger key.", nameof(key));
        running.Add(new(timeline, now, key, repeatWhileHeld));
    }

    public bool IsRunning(string key) => running.Exists(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>The trigger was released: repeat-while-held instances finish their current pass and stop.</summary>
    public void ReleaseTrigger(string key)
    {
        foreach (var instance in running)
            if (string.Equals(instance.Key, key, StringComparison.OrdinalIgnoreCase)) instance.TriggerHeld = false;
    }

    /// <summary>The trigger was pressed again before a repeat-while-held instance finished: keep repeating.</summary>
    public void ResumeTrigger(string key)
    {
        foreach (var instance in running)
            if (string.Equals(instance.Key, key, StringComparison.OrdinalIgnoreCase)) instance.TriggerHeld = true;
    }

    /// <summary>Advances all macros. The returned list is reused and valid until the next call.</summary>
    public IReadOnlyList<OutputAction> Tick(TimeSpan now)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(now, TimeSpan.Zero);
        emitted.Clear();
        if (running.Count == 0) return emitted;
        for (var i = 0; i < running.Count; i++)
        {
            var instance = running[i];
            instance.Touched.Clear();
            while (!instance.IsComplete && instance.ReadyAt <= now)
            {
                // Like DS4Windows, a held macro checks its trigger after the repeat gap, not when the pass ends.
                if (instance.AwaitingRepeat)
                {
                    instance.AwaitingRepeat = false;
                    if (!instance.TriggerHeld) { instance.IsComplete = true; break; }
                }
                // The pass ends only once its final wait has actually elapsed.
                if (instance.AtPassEnd)
                {
                    EndPass(instance, emitted);
                    continue;
                }
                var step = instance.Current;
                if (step.Kind == MacroStepKind.Wait)
                {
                    instance.ReadyAt += Scale(step.Duration);
                    instance.Advance();
                    continue;
                }

                // A press and its release in the same tick would never reach an output report.
                // Defer the opposite edge to the next tick; later steps keep their scheduled times.
                if (!instance.Touched.Add(step.Action)) break;
                if (step.Kind == MacroStepKind.ButtonDown) { if (instance.Held.Add(step.Action)) Acquire(step.Action); }
                else if (instance.Held.Remove(step.Action)) Release(step.Action);
                emitted.Add(step.Action);
                instance.Advance();
            }
        }
        running.RemoveAll(static x => x.IsComplete);
        return emitted;
    }

    public IReadOnlyList<OutputAction> CancelAll()
    {
        running.Clear();
        var releases = owners.Keys.ToArray();
        owners.Clear();
        return releases;
    }

    private void EndPass(Instance instance, List<OutputAction> emitted)
    {
        instance.BeginNextPass();
        // End of a pass: release anything the macro left pressed, as DS4Windows does.
        foreach (var action in instance.Held)
        {
            Release(action);
            instance.Touched.Add(action);
            emitted.Add(action);
        }
        instance.Held.Clear();
        if (instance.RepeatWhileHeld)
        {
            instance.ReadyAt += HoldRepeatGap;
            instance.AwaitingRepeat = true;
        }
        else if (instance.Pass > instance.Timeline.RepeatCount) instance.IsComplete = true;
    }

    private TimeSpan Scale(TimeSpan duration) => speedPercent == 100
        ? duration
        : TimeSpan.FromTicks(Math.Max(1, duration.Ticks * 100 / speedPercent));

    private void Acquire(OutputAction action) => owners[action] = owners.GetValueOrDefault(action) + 1;

    private void Release(OutputAction action)
    {
        if (!owners.TryGetValue(action, out var count)) return;
        if (count <= 1) owners.Remove(action);
        else owners[action] = count - 1;
    }

    private sealed class Instance(MacroTimeline timeline, TimeSpan readyAt, string? key, bool repeatWhileHeld)
    {
        private int index;
        public MacroTimeline Timeline { get; } = timeline;
        public string? Key { get; } = key;
        public bool RepeatWhileHeld { get; } = repeatWhileHeld;
        public bool TriggerHeld { get; set; } = true;
        public int Pass { get; private set; } = 1;
        public TimeSpan ReadyAt { get; set; } = readyAt;
        public bool IsComplete { get; set; }
        public bool AwaitingRepeat { get; set; }
        public HashSet<OutputAction> Held { get; } = [];
        public HashSet<OutputAction> Touched { get; } = [];
        public MacroStep Current => Timeline.Steps[index];
        public bool AtPassEnd => index == Timeline.Steps.Count;

        public void Advance() => index++;

        public void BeginNextPass()
        {
            index = 0;
            Pass++;
        }
    }
}
