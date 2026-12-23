using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SteelplayBridge;

/// <summary>
/// Reads a physical DualShock 4 directly over HID (USB or Bluetooth), including touchpad, touchpad click and PS —
/// data XInput never exposes. A background thread keeps only the latest report, so <see cref="Read"/> is instant.
/// The device is opened shared (read-only); virtual pads on ViGEm's software bus (our own output) are ignored.
/// </summary>
public sealed class Ds4HidReader : IInputSource, IDisposable
{
    private const ushort SonyVendorId = 0x054C;
    private static readonly ushort[] Ds4ProductIds = [0x05C4, 0x09CC, 0x0BA0]; // DS4 v1, DS4 v2, Sony wireless adapter

    private readonly object gate = new();
    private readonly Thread thread;
    private volatile bool stopping;
    private SafeFileHandle? device;
    private NormalizedInputState latest;
    private uint packet;

    public Ds4HidReader()
    {
        thread = new Thread(Loop) { IsBackground = true, Name = "DS4 HID reader", Priority = ThreadPriority.Highest };
        thread.Start();
    }

    public bool IsConnected { get { lock (gate) return latest.IsConnected; } }
    public string DeviceName { get; private set; } = "";

    public NormalizedInputState Read(uint userIndex)
    {
        lock (gate) return latest with { UserIndex = userIndex };
    }

    public void Dispose()
    {
        stopping = true;
        lock (gate) { device?.Dispose(); device = null; } // unblocks a pending ReadFile
        thread.Join(TimeSpan.FromSeconds(1));
    }

    private void Loop()
    {
        var buffer = new byte[1024];
        while (!stopping)
        {
            var (handle, reportLength, name) = OpenFirstPhysicalDs4();
            if (handle is null) { Thread.Sleep(1000); continue; }
            lock (gate) { device = handle; DeviceName = name; }
            try
            {
                using var stream = new FileStream(handle, FileAccess.Read, 0, isAsync: false);
                var length = Math.Clamp(reportLength, 64, buffer.Length);
                while (!stopping)
                {
                    var read = stream.Read(buffer, 0, length);
                    if (read <= 0) break;
                    if (Ds4Report.TryParse(buffer.AsSpan(0, read), out var state))
                        lock (gate) latest = state with { PacketNumber = ++packet, Timestamp = DateTimeOffset.UtcNow };
                }
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException or UnauthorizedAccessException or OperationCanceledException) { }
            finally
            {
                lock (gate)
                {
                    latest = default; // unplugged: report disconnected
                    device?.Dispose();
                    device = null;
                    DeviceName = "";
                }
            }
            if (!stopping) Thread.Sleep(250);
        }
    }

    /// <summary>Finds the first real (USB/Bluetooth) DS4, skipping software-bus virtual pads such as ViGEm's.</summary>
    public static (SafeFileHandle? Handle, int ReportLength, string Name) OpenFirstPhysicalDs4()
    {
        foreach (var (path, instanceId) in Native.EnumerateHidInterfaces())
        {
            if (!IsDs4Path(path) || Native.IsSoftwareBusDevice(instanceId)) continue;
            var handle = Native.CreateFileW(path, Native.GenericRead, Native.FileShareRead | Native.FileShareWrite,
                IntPtr.Zero, Native.OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid) { handle.Dispose(); continue; }
            var length = Native.InputReportLength(handle);
            Native.RequestFullBluetoothReports(handle, length);
            return (handle, length, instanceId);
        }
        return (null, 0, "");
    }

    /// <summary>Every Sony DS4 HID interface present, and whether it sits on a software (virtual) bus.</summary>
    public static IReadOnlyList<(string InstanceId, bool IsVirtual)> ListDs4Interfaces() =>
        Native.EnumerateHidInterfaces().Where(x => IsDs4Path(x.Path))
            .Select(x => (x.InstanceId, Native.IsSoftwareBusDevice(x.InstanceId))).ToArray();

    /// <summary>Opens one specific DS4 interface (diagnostics: e.g. reading back our own virtual pad).</summary>
    public static (SafeFileHandle? Handle, int ReportLength) OpenInstance(string instanceId)
    {
        foreach (var (path, id) in Native.EnumerateHidInterfaces())
        {
            if (!string.Equals(id, instanceId, StringComparison.OrdinalIgnoreCase)) continue;
            var handle = Native.CreateFileW(path, Native.GenericRead, Native.FileShareRead | Native.FileShareWrite,
                IntPtr.Zero, Native.OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid) { handle.Dispose(); return (null, 0); }
            return (handle, Native.InputReportLength(handle));
        }
        return (null, 0);
    }

    private static bool IsDs4Path(string path)
    {
        var upper = path.ToUpperInvariant();
        if (!upper.Contains($"VID_{SonyVendorId:X4}", StringComparison.Ordinal)) return false;
        return Ds4ProductIds.Any(pid => upper.Contains($"PID_{pid:X4}", StringComparison.Ordinal));
    }

    private static class Native
    {
        public const uint GenericRead = 0x80000000;
        public const uint FileShareRead = 1, FileShareWrite = 2, OpenExisting = 3;
        private const int DigcfPresent = 0x2, DigcfDeviceInterface = 0x10;

        [StructLayout(LayoutKind.Sequential)]
        private struct SpDeviceInterfaceData { public int CbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        private struct SpDevinfoData { public int CbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        private struct HidpCaps
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
                NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
                NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        public static IEnumerable<(string Path, string InstanceId)> EnumerateHidInterfaces()
        {
            HidD_GetHidGuid(out var hidGuid);
            var set = SetupDiGetClassDevsW(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
            if (set == new IntPtr(-1)) yield break;
            try
            {
                for (var index = 0; ; index++)
                {
                    var iface = new SpDeviceInterfaceData { CbSize = Marshal.SizeOf<SpDeviceInterfaceData>() };
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, index, ref iface)) yield break;
                    var info = new SpDevinfoData { CbSize = Marshal.SizeOf<SpDevinfoData>() };
                    SetupDiGetDeviceInterfaceDetailW(set, ref iface, IntPtr.Zero, 0, out var needed, ref info);
                    if (needed <= 0) continue;
                    var detail = Marshal.AllocHGlobal(needed);
                    try
                    {
                        Marshal.WriteInt32(detail, 8); // sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W) on x64
                        if (!SetupDiGetDeviceInterfaceDetailW(set, ref iface, detail, needed, out _, ref info)) continue;
                        var path = Marshal.PtrToStringUni(detail + 4) ?? "";
                        var id = new char[512];
                        var instance = SetupDiGetDeviceInstanceIdW(set, ref info, id, id.Length, out var idLength)
                            ? new string(id, 0, Math.Max(0, idLength - 1)) : "";
                        yield return (path, instance);
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        /// <summary>True when any ancestor is a ROOT-enumerated software bus (ViGEmBus and other virtual pads).</summary>
        public static bool IsSoftwareBusDevice(string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId) || CM_Locate_DevNodeW(out var node, instanceId, 0) != 0) return false;
            var buffer = new char[512];
            for (var depth = 0; depth < 6; depth++)
            {
                if (CM_Get_Parent(out var parent, node, 0) != 0) return false;
                if (CM_Get_Device_IDW(parent, buffer, buffer.Length, 0) != 0) return false;
                var id = new string(buffer).TrimEnd('\0');
                if (id.StartsWith("ROOT\\", StringComparison.OrdinalIgnoreCase)) return true;
                if (id.StartsWith("HTREE\\", StringComparison.OrdinalIgnoreCase)) return false;
                node = parent;
            }
            return false;
        }

        public static int InputReportLength(SafeFileHandle handle)
        {
            if (!HidD_GetPreparsedData(handle, out var data)) return 64;
            try { return HidP_GetCaps(data, out var caps) == 0x110000 ? caps.InputReportByteLength : 64; }
            finally { HidD_FreePreparsedData(data); }
        }

        /// <summary>Over Bluetooth a DS4 sends short reports until feature 0x05 is read (what DS4Windows does).</summary>
        public static void RequestFullBluetoothReports(SafeFileHandle handle, int reportLength)
        {
            if (reportLength <= 64) return; // USB
            var feature = new byte[41];
            feature[0] = 0x05;
            _ = HidD_GetFeature(handle, feature, feature.Length);
        }

        [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr data);
        [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr data, out HidpCaps caps);
        [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_GetFeature(SafeFileHandle device, byte[] buffer, int length);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr parent, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid guid, int index, ref SpDeviceInterfaceData data);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SpDeviceInterfaceData data, IntPtr detail, int size, out int required, ref SpDevinfoData info);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SpDevinfoData info, char[] id, int size, out int required);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Locate_DevNodeW(out int node, string id, int flags);
        [DllImport("cfgmgr32.dll")] private static extern int CM_Get_Parent(out int parent, int node, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] private static extern int CM_Get_Device_IDW(int node, char[] buffer, int length, int flags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    }
}

/// <summary>Decodes DS4 input reports: USB report 0x01 and Bluetooth report 0x11 (2 bytes further in).</summary>
public static class Ds4Report
{
    public static bool TryParse(ReadOnlySpan<byte> report, out NormalizedInputState state)
    {
        state = default;
        int o;
        if (report.Length >= 64 && report[0] == 0x01) o = 1;           // USB full report
        else if (report.Length >= 78 && report[0] == 0x11) o = 3;      // Bluetooth full report
        else if (report.Length >= 10 && report[0] == 0x01) o = 1;      // Bluetooth short report (no touchpad)
        else return false;

        var b5 = report[o + 4];
        var b6 = report[o + 5];
        var b7 = report[o + 6];
        var buttons = (b5 & 0x0F) switch
        {
            0 => ControllerButtons.DPadUp,
            1 => ControllerButtons.DPadUp | ControllerButtons.DPadRight,
            2 => ControllerButtons.DPadRight,
            3 => ControllerButtons.DPadDown | ControllerButtons.DPadRight,
            4 => ControllerButtons.DPadDown,
            5 => ControllerButtons.DPadDown | ControllerButtons.DPadLeft,
            6 => ControllerButtons.DPadLeft,
            7 => ControllerButtons.DPadUp | ControllerButtons.DPadLeft,
            _ => ControllerButtons.None
        };
        void Bit(int value, int mask, ControllerButtons button) { if ((value & mask) != 0) buttons |= button; }
        Bit(b5, 0x10, ControllerButtons.West);   // Square
        Bit(b5, 0x20, ControllerButtons.South);  // Cross
        Bit(b5, 0x40, ControllerButtons.East);   // Circle
        Bit(b5, 0x80, ControllerButtons.North);  // Triangle
        Bit(b6, 0x01, ControllerButtons.LeftShoulder);
        Bit(b6, 0x02, ControllerButtons.RightShoulder);
        Bit(b6, 0x10, ControllerButtons.Back);   // Share
        Bit(b6, 0x20, ControllerButtons.Start);  // Options
        Bit(b6, 0x40, ControllerButtons.LeftStick);
        Bit(b6, 0x80, ControllerButtons.RightStick);
        Bit(b7, 0x01, ControllerButtons.Guide);  // PS
        Bit(b7, 0x02, ControllerButtons.Touchpad);

        var touch = default(TouchpadState);
        if (report.Length >= o + 42)
            touch = new(Contact(report.Slice(o + 34, 4)), Contact(report.Slice(o + 38, 4)));

        state = new NormalizedInputState(true, 0, 0, buttons,
            Axis(report[o + 0]), -Axis(report[o + 1]), Axis(report[o + 2]), -Axis(report[o + 3]),
            report[o + 7] / 255f, report[o + 8] / 255f, DateTimeOffset.UtcNow,
            InputAvailability.Connected, true, 0, touch);
        return true;
    }

    // 0..255 with 128 centre → -1..1 (DS4 Y grows downward; callers negate it to XInput's up-positive).
    private static float Axis(byte value) => Math.Clamp((value - 128) / 127f, -1f, 1f);

    private static TouchPoint Contact(ReadOnlySpan<byte> c) => new(
        (c[0] & 0x80) == 0,
        (ushort)(((c[2] & 0x0F) << 8) | c[1]),
        (ushort)((c[3] << 4) | ((c[2] & 0xF0) >> 4)));
}
