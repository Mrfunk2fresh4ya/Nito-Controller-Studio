namespace SteelplayBridge;

public readonly record struct ButtonChord(ushort Buttons)
{
    public bool Matches(ushort buttons) => Buttons != 0 && (buttons & Buttons) == Buttons;
}

public sealed record MacroDefinition(string Name, IReadOnlyList<ButtonChord> Steps, string OutputAction);
public sealed record MacroActivation(string Name, string OutputAction, DateTimeOffset Timestamp);

public sealed class MacroEngine
{
    private readonly MacroDefinition[] definitions;
    private readonly TimeSpan timeout;
    private readonly Dictionary<int, TimeSpan>[] progress;
    private ushort previous;
    private TimeSpan? lastTimestamp;

    public MacroEngine(IEnumerable<MacroDefinition> definitions, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMilliseconds(2000))
            throw new ArgumentOutOfRangeException(nameof(timeout));
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        this.definitions = definitions.Select(d =>
        {
            if (d is null || string.IsNullOrWhiteSpace(d.Name) || !names.Add(d.Name)
                || d.Steps is null || d.Steps.Count == 0 || d.Steps.Any(s => s.Buttons == 0 || (s.Buttons & 0x0C00) != 0)
                || !ProfileValidator.IsSupportedAction(d.OutputAction))
                throw new ArgumentException("Invalid or duplicate macro definition.", nameof(definitions));
            return d with { Steps = d.Steps.ToArray() };
        }).ToArray();
        this.timeout = timeout;
        progress = this.definitions.Select(_ => new Dictionary<int, TimeSpan>()).ToArray();
    }

    public IReadOnlyList<MacroActivation> Observe(ushort buttons, TimeSpan timestamp)
    {
        if (timestamp < TimeSpan.Zero || (lastTimestamp.HasValue && timestamp < lastTimestamp.Value))
            throw new ArgumentOutOfRangeException(nameof(timestamp));
        lastTimestamp = timestamp;
        if (buttons == previous)
        {
            // Hot path (most 1 ms ticks): nothing can advance without a button change, only expire.
            foreach (var state in progress)
                foreach (var (index, last) in state)
                    if (timestamp - last > timeout) state.Remove(index);
            return [];
        }
        List<MacroActivation>? activations = null;
        for (int i = 0; i < definitions.Length; i++)
        {
            var definition = definitions[i];
            bool Rising(ButtonChord chord) => chord.Matches(buttons) && !chord.Matches(previous);
            var newlyPressed = buttons & ~previous;
            var next = new Dictionary<int, TimeSpan>();
            bool matched = false;
            // Retain all viable prefixes so overlapping chord predicates and suffixes survive.
            foreach (var (index, last) in progress[i])
            {
                if (timestamp - last > timeout) continue;
                if (Rising(definition.Steps[index]))
                {
                    if (index + 1 == definition.Steps.Count) matched = true;
                    else next[index + 1] = timestamp;
                }
                // Partial chord presses and releases preserve the original step deadline.
                // A newly pressed button outside the expected chord is a mismatch.
                else if ((newlyPressed & ~definition.Steps[index].Buttons) == 0) next[index] = last;
            }
            if (Rising(definition.Steps[0]))
            {
                if (definition.Steps.Count == 1) matched = true;
                else next[1] = timestamp;
            }
            if (matched) (activations ??= []).Add(new(definition.Name, definition.OutputAction, DateTimeOffset.UtcNow));
            progress[i] = next;
        }
        previous = buttons;
        return activations ?? (IReadOnlyList<MacroActivation>)[];
    }

    public void Reset()
    {
        foreach (var state in progress) state.Clear();
        previous = 0;
        lastTimestamp = null;
    }
}
