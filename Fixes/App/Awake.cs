using System.Runtime.InteropServices;

namespace Yug;

// Windows sleeps after a few idle minutes, which stops every microphone, and then locks. While voice
// control is on Yug asks it not to, the way a video player does. Nothing in Windows' settings changes,
// and Windows drops the request by itself when Yug closes.
internal static class Awake
{
    const uint Continuous = 0x80000000, System_ = 1, Display = 2;
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
    [DllImport("wtsapi32.dll", SetLastError = true)] static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int info, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr memory);

    [StructLayout(LayoutKind.Sequential)] struct Input { public int Type, Pad, X, Y, Data; public uint Flags, Time; public IntPtr Extra; }
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, Input[] inputs, int size);

    // Turns the screen back on, so Yug doesn't open on a dark one. Moves the pointer one step and back,
    // the same as touching the mouse; asking Windows to keep the screen on doesn't light it again.
    public static void ScreenOn() => SendInput(2, [new() { X = 1, Flags = 1 }, new() { X = -1, Flags = 1 }], Marshal.SizeOf<Input>());

    public static bool On { get; private set; }
    // Always called on the window's thread, because Windows ties the request to the thread.
    public static void Keep(bool on)
    {
        if (on == On) return;
        if (SetThreadExecutionState(on ? Continuous | System_ | Display : Continuous) != 0) On = on;
    }

    public static bool EnoughPower
    {
        get
        {
            var p = System.Windows.Forms.SystemInformation.PowerStatus;
            return p.PowerLineStatus != System.Windows.Forms.PowerLineStatus.Offline || p.BatteryLifePercent > 0.2f;
        }
    }

    // Whether Windows is locked right now; null when it can't tell.
    public static bool? Locked()
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, -1, 25, out var buffer, out int bytes)) return null;   // WTSSessionInfoEx
        try { return bytes < 20 ? null : Marshal.ReadInt32(buffer, 16) switch { 0 => true, 1 => false, _ => null }; }
        finally { WTSFreeMemory(buffer); }
    }
}
