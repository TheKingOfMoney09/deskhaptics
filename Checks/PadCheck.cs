using DeskHaptics;
using System.Runtime.InteropServices;

static class PadCheck
{
    [StructLayout(LayoutKind.Sequential)]
    struct Vibration { public ushort Large, Small; }
    [StructLayout(LayoutKind.Sequential)]
    struct State
    {
        public uint Packet;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LeftX, LeftY, RightX, RightY;
    }
    [DllImport("xinput1_4.dll")]
    static extern uint XInputSetState(uint index, ref Vibration vibration);
    [DllImport("xinput1_4.dll")]
    static extern uint XInputGetState(uint index, out State state);

    static uint[] Slots() => Enumerable.Range(0, 4).Select(n => (uint)n).Where(n => XInputGetState(n, out _) == 0).ToArray();

    public static void Run()
    {
        if (!VirtualPad.Installed)
        {
            Console.WriteLine("ViGEmBus is absent. Checking the disconnected path.");
            try { using var device = new VirtualPad(); }
            catch (InvalidOperationException ex) { Console.WriteLine(ex.Message); return; }
            throw new Exception("Emulator unexpectedly active.");
        }
        if (Slots().Length != 0) throw new Exception("Disconnect physical controllers for this test.");
        using var pad = new VirtualPad();
        if (!SpinWait.SpinUntil(() => Slots().Length == 1, 4000)) throw new Exception("No new XInput slot.");
        uint slot = Slots().Single();
        var command = new Vibration { Large = 48000, Small = 16000 };
        try
        {
            if (XInputSetState(slot, ref command) != 0 ||
                !SpinWait.SpinUntil(() => pad.Motors is { Large: > 0.65f and < 0.8f, Small: > 0.18f and < 0.3f }, 1200))
                throw new Exception($"No matching rumble feedback. Last motors {pad.Motors}");
            Console.WriteLine($"Virtual Xbox slot {slot} · feedback {pad.Motors}");
        }
        finally
        {
            command = default;
            XInputSetState(slot, ref command);
        }
        if (!SpinWait.SpinUntil(() => pad.Motors == default, 1000)) throw new Exception("Rumble stop missing.");
        Console.WriteLine("Controller feedback and release passed with no sound output.");
    }
}
