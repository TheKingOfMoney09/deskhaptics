using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace DeskHaptics;

public record Endpoint(string Id, string Name)
{
    public override string ToString() => $"{Name}   ·   {Id}";
}

public sealed class Audio : IMMNotificationClient, IDisposable
{
    readonly MMDeviceEnumerator devices = new();
    readonly Endpoint target;
    readonly Endpoint? primary;
    readonly CancellationTokenSource stop;
    public string? Loss { get; private set; }

    public static Endpoint[] List()
    {
        using var devices = new MMDeviceEnumerator();
        var result = new List<Endpoint>();
        foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (device) result.Add(new(device.ID, device.FriendlyName));
        }
        return result.ToArray();
    }

    public Audio(Endpoint target, Endpoint? primary, CancellationTokenSource stop)
    {
        if (target.Id == primary?.Id || string.IsNullOrWhiteSpace(target.Id))
            throw new ArgumentException("Choose a separate haptic output.");
        this.target = target;
        this.primary = primary;
        this.stop = stop;
        devices.RegisterEndpointNotificationCallback(this);
    }

    public void Dispose()
    {
        devices.UnregisterEndpointNotificationCallback(this);
        devices.Dispose();
    }

    public void OnDeviceStateChanged(string id, DeviceState state)
    {
        if (state != DeviceState.Active) OnDeviceRemoved(id);
    }

    public void OnDeviceRemoved(string id)
    {
        if (id != target.Id && id != primary?.Id) return;
        Loss = "Selected device disconnected. Refresh and rearm.";
        stop.Cancel();
    }

    public void OnDeviceAdded(string id) { }
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string id) { }
    public void OnPropertyValueChanged(string id, PropertyKey key) { }

    MMDevice Open(Endpoint endpoint)
    {
        var device = devices.GetDevice(endpoint.Id);
        if (device.ID == endpoint.Id && device.State == DeviceState.Active && device.DataFlow == DataFlow.Render)
            return device;
        device.Dispose();
        throw new InvalidOperationException("Selected endpoint unavailable.");
    }

    public static int ReadVolume(Endpoint target)
    {
        using var devices = new MMDeviceEnumerator();
        using var device = devices.GetDevice(target.Id);
        if (device.State != DeviceState.Active) throw new InvalidOperationException("Selected output unavailable.");
        return Percent(device.AudioEndpointVolume.MasterVolumeLevelScalar);
    }

    static int Percent(float scalar) => (int)Math.Round(scalar * 100);

    public static bool MatchesSweepVolume(int requested, int measured) =>
        measured <= 95 && Math.Abs(requested - measured) <= 1;

    public sealed class SweepVolume : IDisposable
    {
        readonly MMDevice device;
        readonly float original;
        int current;
        bool changed;

        public SweepVolume(Audio owner, int expected)
        {
            device = owner.Open(owner.target);
            original = device.AudioEndpointVolume.MasterVolumeLevelScalar;
            current = Percent(original);
            if (current != expected || device.AudioEndpointVolume.Mute)
            {
                device.Dispose();
                throw new InvalidOperationException("Check the Sony volume and rearm.");
            }
        }

        public int Set(int percent, CancellationToken token)
        {
            if (percent is < 60 or > 95 || percent % 5 != 0)
                throw new ArgumentOutOfRangeException(nameof(percent));
            var volume = device.AudioEndpointVolume;
            if (device.State != DeviceState.Active) throw new InvalidOperationException("Sony disconnected.");
            if (volume.Mute) throw new InvalidOperationException("Sony is muted.");
            int before = Percent(volume.MasterVolumeLevelScalar);
            if (!MatchesSweepVolume(current, before))
                throw new InvalidOperationException($"Before {percent}% row, Sony reported {before}% instead of {current}%.");
            if (before == percent) return current = before;
            token.ThrowIfCancellationRequested();
            changed = true;
            current = percent;
            volume.MasterVolumeLevelScalar = percent / 100f;
            int measured = before;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                token.WaitHandle.WaitOne(100);
                token.ThrowIfCancellationRequested();
                measured = Percent(volume.MasterVolumeLevelScalar);
                if (measured == percent) return measured;
            }
            if (!MatchesSweepVolume(percent, measured))
                throw new InvalidOperationException($"Requested {percent}% but Sony reported {measured}% after settling.");
            return measured;
        }

        public void Dispose()
        {
            using (device)
            {
                if (changed && device.State == DeviceState.Active &&
                    MatchesSweepVolume(current, Percent(device.AudioEndpointVolume.MasterVolumeLevelScalar)))
                    device.AudioEndpointVolume.MasterVolumeLevelScalar = original;
            }
        }
    }

    public void Play(Trial? trial, Action<string> format, Action<string>? progress = null,
        Action<int, int>? levels = null, int? expectedVolume = null, Action<long>? startedAt = null,
        CancellationToken trialToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, trialToken);
        var token = linked.Token;
        token.ThrowIfCancellationRequested();
        using var device = Open(target);
        using var source = primary == null ? null : Open(primary);
        using var client = device.AudioClient;
        var mix = client.MixFormat;
        var wave = WaveFormat.CreateIeeeFloatWaveFormat(mix.SampleRate, mix.Channels);
        var signal = new Signal(trial, wave.SampleRate, wave.Channels);
        client.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.None, 400000, 0, wave, Guid.Empty);
        format($"{wave.SampleRate} Hz, {wave.Channels} ch, float32 shared");
        var volume = device.AudioEndpointVolume;
        var session = device.AudioSessionManager.SimpleAudioVolume
            ?? throw new InvalidOperationException("Windows could not read the app's audio session.");
        int windows = Percent(volume.MasterVolumeLevelScalar);
        int app = Percent(session.Volume);
        levels?.Invoke(windows, app);
        if (expectedVolume != null && (trial?.SweepVolume != null
            ? !MatchesSweepVolume(expectedVolume.Value, windows) : windows != expectedVolume))
            throw new InvalidOperationException($"Expected {expectedVolume}% but Sony reported {windows}% at trial start.");
        if (volume.Mute || volume.MasterVolumeLevelScalar == 0 || session.Mute || session.Volume == 0)
            throw new InvalidOperationException("The selected output or DeskHaptics is muted in Windows Volume Mixer.");
        int capacity = client.BufferSize;
        if (capacity <= 0 || capacity > wave.SampleRate / 4)
            throw new InvalidOperationException("Unexpected WASAPI buffer size.");
        var samples = new float[capacity * wave.Channels];
        var render = client.AudioRenderClient;
        bool started = false;
        string? previousStage = null;
        long lastCheck = Environment.TickCount64;
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (Environment.TickCount64 - lastCheck >= 100)
                {
                    lastCheck = Environment.TickCount64;
                    int actual = Percent(volume.MasterVolumeLevelScalar);
                    if (volume.Mute || session.Mute) throw new InvalidOperationException("Output muted during trial.");
                    if (Percent(session.Volume) != app) throw new InvalidOperationException("App mixer volume changed during trial.");
                    if (trial?.SweepVolume is int setting ? !MatchesSweepVolume(setting, actual) : actual != windows)
                        throw new InvalidOperationException($"Sony reported {actual}% during the {windows}% trial.");
                }
                if (device.State != DeviceState.Active || (source != null && source.State != DeviceState.Active))
                    throw new InvalidOperationException("Audio device lost.");
                int padding = client.CurrentPadding;
                if (progress != null)
                {
                    string stage = signal.Stage(signal.Position - padding);
                    if (stage != previousStage)
                    {
                        progress(stage);
                        previousStage = stage;
                    }
                }
                int frames = signal.Fill(samples.AsSpan(0, (capacity - padding) * wave.Channels));
                if (frames == 0 && padding == 0) break;
                if (frames > 0)
                {
                    var buffer = render.GetBuffer(frames);
                    Marshal.Copy(samples, 0, buffer, frames * wave.Channels);
                    render.ReleaseBuffer(frames, AudioClientBufferFlags.None);
                }
                if (!started)
                {
                    token.ThrowIfCancellationRequested();
                    client.Start();
                    started = true;
                    startedAt?.Invoke(System.Diagnostics.Stopwatch.GetTimestamp());
                }
                token.WaitHandle.WaitOne(5);
            }
        }
        finally
        {
            if (started) client.Stop();
            client.Reset();
        }
    }
}
