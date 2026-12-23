namespace SteelplayBridge;

public sealed class ButtonTracker
{
    private ushort previous;

    public ushort Update(ushort current)
    {
        var newlyPressed = (ushort)(current & ~previous);
        previous = current;
        return newlyPressed;
    }
}
