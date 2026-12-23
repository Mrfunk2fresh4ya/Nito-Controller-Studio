namespace SteelplayBridge;

public sealed class MacroMatcher
{
    private readonly ushort[] sequence;
    private int index;

    public MacroMatcher(ushort[] sequence)
    {
        if (sequence is null || sequence.Length == 0) throw new ArgumentException("A macro needs at least one step.", nameof(sequence));
        this.sequence = sequence.ToArray();
    }

    public bool Observe(ushort newlyPressed)
    {
        if (newlyPressed == 0) return false;
        var expected = sequence[index];
        if ((newlyPressed & expected) == expected)
        {
            index++;
            if (index == sequence.Length) { index = 0; return true; }
            return false;
        }
        index = (newlyPressed & sequence[0]) == sequence[0] ? 1 : 0;
        return false;
    }
}
