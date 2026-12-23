using System.Runtime.InteropServices;
using SteelplayBridge.Output;

namespace SteelplayBridge;

/// <summary>
/// Attaches the real virtual pad for ~1 s and checks it appears as a Raw Input HID game controller.
/// </summary>
internal static class PadSelfTest
{
    public static int Run(VirtualPadType type)
    {
        var before = GamepadCount();
        using var controller = new VigemController(type);
        var preflight = controller.Preflight();
        Console.WriteLine($"Preflight: {preflight.DiagnosticCode} (can activate: {preflight.CanActivate})");
        if (!preflight.CanActivate) return 1;
        controller.Attach();
        try
        {
            Thread.Sleep(700); // PnP enumeration
            var during = GamepadCount();
            controller.UpdateReport(X360ControllerReport.Neutral with { Buttons = ControllerButtons.South });
            Thread.Sleep(50);
            controller.UpdateReport(X360ControllerReport.Neutral);
            Console.WriteLine($"Raw Input game controllers: before {before}, with virtual {type} {during}");
            Console.WriteLine(during > before ? "PASS: the virtual pad is visible to Raw Input games." : "FAIL: no new Raw Input controller appeared.");
            return during > before ? 0 : 1;
        }
        finally
        {
            controller.Detach();
        }
    }

    private static int GamepadCount()
    {
        uint count = 0;
        var size = (uint)Marshal.SizeOf<RawInputDeviceList>();
        if (GetRawInputDeviceList(null, ref count, size) != 0 || count == 0) return 0;
        var list = new RawInputDeviceList[count];
        var got = GetRawInputDeviceList(list, ref count, size);
        if (got == uint.MaxValue) return 0;
        var pads = 0;
        for (var i = 0; i < got; i++)
        {
            if (list[i].Type != 2) continue; // RIM_TYPEHID
            var infoSize = (uint)Marshal.SizeOf<RidDeviceInfo>();
            var info = new RidDeviceInfo { Size = infoSize };
            if (GetRawInputDeviceInfoW(list[i].Device, 0x2000000b, ref info, ref infoSize) == uint.MaxValue) continue;
            // Generic desktop page, usage 4 (joystick) or 5 (gamepad).
            if (info.Type == 2 && info.UsagePage == 1 && info.Usage is 4 or 5) pads++;
        }
        return pads;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDeviceList
    {
        public IntPtr Device;
        public uint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RidDeviceInfo
    {
        public uint Size;
        public uint Type;
        public uint VendorId;
        public uint ProductId;
        public uint VersionNumber;
        public ushort UsagePage;
        public ushort Usage;
        public uint Padding1;
        public uint Padding2;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList([Out] RawInputDeviceList[]? list, ref uint count, uint size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceInfoW(IntPtr device, uint command, ref RidDeviceInfo data, ref uint size);
}
