namespace SteelplayBridge;

public sealed record InputSlotDiagnostic(uint UserIndex, bool IsConnected, InputAvailability Availability,
    uint PacketNumber, bool PacketChanged, string DiagnosticCode);

public sealed class XInputReader : IInputSource
{
    private const uint SlotCount = 4;
    private readonly XInputRead read;
    private readonly TimeProvider timeProvider;
    private readonly Dictionary<uint, uint> packetNumbers = [];
    private long latestSampleTimestamp;

    public XInputReader(XInputRead? read = null, TimeProvider? timeProvider = null)
    {
        this.read = read ?? XInputNative.Read;
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    public NormalizedInputState Read(uint userIndex)
    {
        try
        {
            var result = read(userIndex, out var raw);
            if (result == XInputResult.Connected) return CreateConnectedState(userIndex, raw);
            // Forget the packet so the first report after reconnect always counts as fresh input.
            packetNumbers.Remove(userIndex);
            return CreateUnavailableState(userIndex, InputAvailability.Disconnected);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return CreateUnavailableState(userIndex, InputAvailability.XInputRuntimeUnavailable);
        }
    }

    public IReadOnlyList<InputSlotDiagnostic> EnumerateSlots()
    {
        var slots = new List<InputSlotDiagnostic>((int)SlotCount);
        for (uint userIndex = 0; userIndex < SlotCount; userIndex++)
        {
            var state = Read(userIndex);
            slots.Add(new InputSlotDiagnostic(userIndex, state.IsConnected, state.Availability, state.PacketNumber,
                state.PacketChanged, ToDiagnosticCode(state.Availability)));
        }

        return slots;
    }

    private NormalizedInputState CreateConnectedState(uint userIndex, XInputStateRaw raw)
    {
        var packetChanged = !packetNumbers.TryGetValue(userIndex, out var previousPacket) || previousPacket != raw.PacketNumber;
        packetNumbers[userIndex] = raw.PacketNumber;
        return new NormalizedInputState(true, userIndex, raw.PacketNumber, (ControllerButtons)raw.Buttons,
            Normalize(raw.LeftX), Normalize(raw.LeftY), Normalize(raw.RightX), Normalize(raw.RightY),
            raw.LeftTrigger / 255f, raw.RightTrigger / 255f, DateTimeOffset.UtcNow,
            InputAvailability.Connected, packetChanged, GetMonotonicSampleTimestamp());
    }

    private NormalizedInputState CreateUnavailableState(uint userIndex, InputAvailability availability) =>
        new(false, userIndex, 0, ControllerButtons.None, 0, 0, 0, 0, 0, 0, DateTimeOffset.UtcNow,
            availability, false, GetMonotonicSampleTimestamp());

    private long GetMonotonicSampleTimestamp()
    {
        var timestamp = timeProvider.GetTimestamp();
        if (timestamp <= latestSampleTimestamp)
            timestamp = latestSampleTimestamp + 1;
        latestSampleTimestamp = timestamp;
        return timestamp;
    }

    private static float Normalize(short value) => value < 0 ? value / 32768f : value / 32767f;

    private static string ToDiagnosticCode(InputAvailability availability) => availability switch
    {
        InputAvailability.Connected => "xinput-connected",
        InputAvailability.Disconnected => "xinput-disconnected",
        InputAvailability.XInputRuntimeUnavailable => "xinput-runtime-unavailable",
        _ => throw new ArgumentOutOfRangeException(nameof(availability), availability, "Unknown input availability.")
    };
}
