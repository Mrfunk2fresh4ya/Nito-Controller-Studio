using Microsoft.Win32;
using System.Globalization;
using System.Security;
using System.Text.RegularExpressions;

namespace SteelplayBridge;

public sealed record HidDeviceRecord(string DeviceInstanceId, string FriendlyName, string Status);

public sealed partial record ControllerIdentity(string StableId, string FriendlyName, string Status,
    ushort VendorId, ushort ProductId, bool IsHid)
{
    private const ushort SteelplayVendorId = 0x0C12;
    private const ushort SteelplayProductId = 0x0E1A;

    public string HardwareId => $"{VendorId:X4}:{ProductId:X4}";
    public bool IsVerifiedSteelplayReceiver => IsHid && Status.Equals("OK", StringComparison.OrdinalIgnoreCase)
        && VendorId == SteelplayVendorId && ProductId == SteelplayProductId;

    public static ControllerIdentity FromHidRecord(HidDeviceRecord record)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(record.DeviceInstanceId);
        var match = HidVidPidPattern().Match(record.DeviceInstanceId);
        if (!record.DeviceInstanceId.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase) || !match.Success)
            throw new ArgumentException("The device record does not contain a HID VID/PID identity.", nameof(record));

        return new ControllerIdentity(record.DeviceInstanceId.ToUpperInvariant(), record.FriendlyName, record.Status,
            ushort.Parse(match.Groups["vid"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            ushort.Parse(match.Groups["pid"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture), true);
    }

    [GeneratedRegex("VID_(?<vid>[0-9A-F]{4}).*PID_(?<pid>[0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HidVidPidPattern();
}

public sealed record DeviceSelectionResult(ControllerIdentity? SelectedDevice, string DiagnosticCode)
{
    // Registry selection supplies no live slot correlation or virtual-input exclusion evidence.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Instance result API must fail closed until live correlation is implemented.")]
    public bool CanActivate => false;
}

public static class ControllerIdentitySelector
{
    public static DeviceSelectionResult Select(IReadOnlyList<ControllerIdentity> devices, string? requestedStableId)
    {
        ArgumentNullException.ThrowIfNull(devices);
        if (string.IsNullOrWhiteSpace(requestedStableId))
        {
            var verifiedDevices = devices.Where(device => device.IsVerifiedSteelplayReceiver).ToArray();
            return verifiedDevices.Length switch
            {
                0 => new DeviceSelectionResult(null, "no-verified-steelplay-receiver"),
                1 => new DeviceSelectionResult(verifiedDevices[0], "live-slot-correlation-required"),
                _ => new DeviceSelectionResult(null, "multiple-verified-devices-require-explicit-selection")
            };
        }

        var matches = devices.Where(device => string.Equals(device.StableId, requestedStableId, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0)
            return new DeviceSelectionResult(null, "requested-device-not-found");
        if (matches.Length != 1)
            return new DeviceSelectionResult(null, "requested-device-is-ambiguous");
        return matches[0].IsVerifiedSteelplayReceiver
            ? new DeviceSelectionResult(matches[0], "live-slot-correlation-required")
            : new DeviceSelectionResult(null, "selected-device-is-not-a-verified-steelplay-receiver");
    }
}

public sealed class HidIdentityDiscovery
{
    private readonly Func<IReadOnlyList<HidDeviceRecord>> readRecords;

    public HidIdentityDiscovery() : this(WindowsHidRegistry.ReadRecords) { }

    public HidIdentityDiscovery(Func<IReadOnlyList<HidDeviceRecord>> readRecords)
    {
        this.readRecords = readRecords ?? throw new ArgumentNullException(nameof(readRecords));
    }

    public string DiagnosticCode { get; private set; } = "hid-discovery-not-run";

    public IReadOnlyList<ControllerIdentity> Discover()
    {
        try
        {
            var identities = readRecords().Select(ControllerIdentity.FromHidRecord).ToArray();
            DiagnosticCode = identities.Length == 0 ? "hid-no-devices-found" : "hid-devices-discovered";
            return identities;
        }
        catch (Exception exception) when (exception is IOException or SecurityException or UnauthorizedAccessException)
        {
            DiagnosticCode = "hid-discovery-unavailable";
            return [];
        }
    }
}

internal static class WindowsHidRegistry
{
    private const string HidEnumPath = @"SYSTEM\CurrentControlSet\Enum\HID";
    private const string SteelplayHardwareId = "VID_0C12&PID_0E1A";

    internal static IReadOnlyList<HidDeviceRecord> ReadRecords()
    {
        using var hidRoot = Registry.LocalMachine.OpenSubKey(HidEnumPath, writable: false);
        if (hidRoot is null)
            return [];

        var records = new List<HidDeviceRecord>();
        foreach (var hardwareKeyName in hidRoot.GetSubKeyNames())
        {
            if (!hardwareKeyName.Contains(SteelplayHardwareId, StringComparison.OrdinalIgnoreCase))
                continue;

            using var hardwareKey = hidRoot.OpenSubKey(hardwareKeyName, writable: false);
            if (hardwareKey is null)
                continue;

            foreach (var instanceKeyName in hardwareKey.GetSubKeyNames())
            {
                using var instanceKey = hardwareKey.OpenSubKey(instanceKeyName, writable: false);
                if (instanceKey is null)
                    continue;

                records.Add(new HidDeviceRecord($"HID\\{hardwareKeyName}\\{instanceKeyName}",
                    ReadString(instanceKey, "FriendlyName", "DeviceDesc"), ReadString(instanceKey, "Status")));
            }
        }

        return records;
    }

    private static string ReadString(RegistryKey key, params string[] valueNames)
    {
        foreach (var valueName in valueNames)
        {
            if (key.GetValue(valueName) is string value && !string.IsNullOrWhiteSpace(value))
                return value;
        }

        return string.Empty;
    }
}
