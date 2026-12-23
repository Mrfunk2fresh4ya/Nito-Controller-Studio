namespace SteelplayBridge;

public enum InputPreference
{
    /// <summary>Follow the controller that was used last (default).</summary>
    Auto,
    /// <summary>Always the selected XInput slot (e.g. the wireless Steelplay receiver).</summary>
    XInput,
    /// <summary>Always the directly-read DualShock 4.</summary>
    Ds4
}

/// <summary>
/// Chooses between a directly-read DualShock 4 and the XInput controllers (Steelplay receiver, Q300, …).
/// In Auto it scans all four XInput slots and follows whichever controller was touched last, so a controller left
/// plugged in but idle never steals input. With everything idle it keeps the selected slot.
/// </summary>
public sealed class PreferredInputSource(IInputSource ds4, IInputSource xinput) : IInputSource
{
    private const uint SlotCount = 4;
    private readonly object gate = new();
    private readonly long[] slotActiveAt = new long[SlotCount];
    private long ds4ActiveAt;
    private long sequence;

    public InputPreference Preference { get; set; } = InputPreference.Auto;

    /// <summary>True when the last <see cref="Read"/> returned the DualShock 4.</summary>
    public bool UsingDs4 { get; private set; }

    /// <summary>XInput slot (0–3) the last <see cref="Read"/> used when not on the DS4.</summary>
    public uint ActiveSlot { get; private set; }

    public NormalizedInputState Read(uint userIndex)
    {
        lock (gate)
        {
            if (Preference == InputPreference.XInput) { UsingDs4 = false; ActiveSlot = userIndex; return xinput.Read(userIndex); }
            var sony = ds4.Read(userIndex);
            if (IsActive(sony)) ds4ActiveAt = ++sequence;
            if (Preference == InputPreference.Ds4) { UsingDs4 = true; return sony; }

            // Auto: every XInput slot, so a second pad (e.g. Q300 on slot 2) works without changing settings.
            NormalizedInputState best = default;
            long bestAt = -1;
            for (uint slot = 0; slot < SlotCount; slot++)
            {
                var state = xinput.Read(slot);
                if (!state.IsConnected) continue;
                if (IsActive(state)) slotActiveAt[slot] = ++sequence;
                // Ties (nothing used yet) go to the selected slot.
                var at = slotActiveAt[slot] * 2 + (slot == userIndex ? 1 : 0);
                if (at > bestAt) { bestAt = at; best = state; ActiveSlot = slot; }
            }
            var useDs4 = sony.IsConnected && (!best.IsConnected || ds4ActiveAt > slotActiveAt[ActiveSlot]);
            UsingDs4 = useDs4;
            // Report as the selected slot so capture files stay consistent.
            return useDs4 ? sony : best with { UserIndex = userIndex };
        }
    }

    /// <summary>A deliberate touch: any button, a stick pushed past half, a trigger past half, or a finger on the touchpad.</summary>
    private static bool IsActive(NormalizedInputState s) => s.IsConnected && (s.Buttons != ControllerButtons.None
        || Math.Abs(s.LeftX) > 0.5f || Math.Abs(s.LeftY) > 0.5f || Math.Abs(s.RightX) > 0.5f || Math.Abs(s.RightY) > 0.5f
        || s.LeftTrigger > 0.5f || s.RightTrigger > 0.5f || s.Touch.AnyActive);
}
