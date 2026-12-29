using Microsoft.Win32;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;

namespace DeskHaptics;

public sealed class MotorFeed
{
    // One atomic snapshot so the output worker cannot mix two different reports.
    long snapshot;
    public void Update(byte large, byte small, long now) =>
        Interlocked.Exchange(ref snapshot, (now << 16) | ((long)large << 8) | small);

    public MotorLevels Read(long now)
    {
        long value = Interlocked.Read(ref snapshot);
        if (now - (value >> 16) >= 3000) return default;
        return new(((value >> 8) & 255) / 255f, (value & 255) / 255f);
    }
}

public sealed class VirtualPad : IDisposable
{
    public const string DriverUrl = "https://github.com/nefarius/ViGEmBus/releases/tag/v1.22.0";
    public static bool Installed
    {
        get
        {
            using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\ViGEmBus");
            return service != null;
        }
    }

    readonly ViGEmClient client;
    readonly IXbox360Controller pad;
    readonly MotorFeed feedback = new();
    public MotorLevels Motors => feedback.Read(Environment.TickCount64);

    public VirtualPad()
    {
        if (!Installed) throw new InvalidOperationException("Controller mode requires the ViGEmBus driver. Open Driver setup.");
        client = new ViGEmClient();
        try
        {
            pad = client.CreateXbox360Controller();
            pad.FeedbackReceived += (_, e) => feedback.Update(e.LargeMotor, e.SmallMotor, Environment.TickCount64);
            pad.Connect();
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        try { pad.Disconnect(); }
        finally { client.Dispose(); }
    }
}
