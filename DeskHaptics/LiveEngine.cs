using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace DeskHaptics;

public sealed class LiveControls
{
    public volatile int Strength = 65;
    public volatile int BoostDb = 15;
    public volatile int Assist = 45;
}

public record LiveMeters(double Input, double Output, MotorLevels Motors, int Volume, int Mixer);

public sealed record LiveRoute(LiveMode Mode, Endpoint? Source, DeskProfile Profile, ResponseRow Row)
{
    public void Validate()
    {
        if (Mode == LiveMode.Sound && (Source == null || Source.Id == Profile.Speaker.Id))
            throw new InvalidOperationException("Select a separate Windows playback device for game audio.");
        if (!Profile.Speaker.Name.Contains("SRS-XB12", StringComparison.OrdinalIgnoreCase) ||
            !Profile.Rows.Contains(Row) || Row.Volume is < 60 or > 95 || Row.Volume % 5 != 0 ||
            Profile.Db is < -60 or > Trial.DefaultDb)
            throw new InvalidOperationException("Load a matching Sony calibration.");
    }
}

public static class LiveEngine
{
    // One long-running MTA owns every COM interface, from acquisition to disposal.
    public static void Run(LiveRoute route, LiveControls settings, CancellationTokenSource stop,
        Action<LiveMeters> report, bool silentCheck = false)
    {
        route.Validate();
        var target = route.Profile.Speaker;
        var source = route.Mode == LiveMode.Sound ? route.Source : null;
        var token = stop.Token;
        token.ThrowIfCancellationRequested();
        using var audio = new Audio(target, source, stop) { DedicatedOnly = !silentCheck };
        try
        {
            if (!silentCheck && Audio.IsSystemOutput(target))
                throw new InvalidOperationException("Set both Windows audio and communications to your headphones first.");
            using var pad = route.Mode == LiveMode.Controller ? new VirtualPad() : null;
            using var devices = new MMDeviceEnumerator();
            using var speaker = Audio.Open(devices, target);
            using var primary = source == null ? null : Audio.Open(devices, source);
            using var capture = primary?.AudioClient;
            using var output = speaker.AudioClient;
            var wave = WaveFormat.CreateIeeeFloatWaveFormat(output.MixFormat.SampleRate, output.MixFormat.Channels);
            var dsp = new HapticDsp(route.Mode, wave.SampleRate, route.Row, route.Profile.Db);
            output.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.None, 400000, 0, wave, Guid.Empty);
            var render = output.AudioRenderClient;
            int capacity = output.BufferSize;
            if (capacity <= 0 || capacity > wave.SampleRate / 4) throw new InvalidOperationException("Unexpected WASAPI buffer size.");
            var level = speaker.AudioEndpointVolume;
            var mixer = speaker.AudioSessionManager.SimpleAudioVolume ?? throw new InvalidOperationException("Cannot read the Sony app mixer.");
            int app = (int)Math.Round(100 * mixer.Volume);
            if (app == 0 || mixer.Mute || level.Mute)
                throw new InvalidOperationException("Unmute the Sony and DeskHaptics in Windows Volume Mixer.");

            int inputChannels = 0;
            float[] packet = [];
            BassQueue? queue = null;
            AudioCaptureClient? reader = null;
            if (capture != null)
            {
                var format = capture.MixFormat;
                if (format.BitsPerSample != 32 || (format.Encoding != WaveFormatEncoding.IeeeFloat &&
                    !(format is WaveFormatExtensible ext && ext.SubFormat == NAudio.Dmo.AudioMediaSubtypes.MEDIASUBTYPE_IEEE_FLOAT)))
                    throw new InvalidOperationException("Choose a Windows shared audio output with a float mix format.");
                capture.Initialize(AudioClientShareMode.Shared, AudioClientStreamFlags.Loopback, 600000, 0, format, Guid.Empty);
                inputChannels = format.Channels;
                packet = new float[capture.BufferSize * inputChannels];
                queue = new BassQueue(format.SampleRate, wave.SampleRate, prebufferMs: 16);
                reader = capture.AudioCaptureClient;
            }

            var mono = new float[capacity];
            var samples = new float[capacity * wave.Channels];
            int initial = Audio.ReadVolume(target);
            if (initial is 0 or > 95) throw new InvalidOperationException("Set the Sony between 1% and 95% first.");
            using var volume = new Audio.SweepVolume(audio, initial);
            int requested = silentCheck ? initial : route.Row.Volume;
            if (!silentCheck) volume.Set(requested, token);
            token.ThrowIfCancellationRequested();
            long lastReport = Environment.TickCount64 - 100;
            bool capturing = false, rendering = false;
            try
            {
                if (capture != null) { capture.Start(); capturing = true; }
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    long now = Environment.TickCount64;
                    var motors = pad?.Motors ?? default;
                    if (now - lastReport >= 50)
                    {
                        if (speaker.State != DeviceState.Active || (primary != null && primary.State != DeviceState.Active))
                            throw new InvalidOperationException("Playback device lost. Refresh the outputs.");
                        int actual = (int)Math.Round(level.MasterVolumeLevelScalar * 100);
                        if (!Audio.MatchesSweepVolume(requested, actual) || level.Mute || mixer.Mute || (int)Math.Round(mixer.Volume * 100) != app)
                            throw new InvalidOperationException("Sony volume or DeskHaptics mixer changed. Check the levels and restart.");
                        report(new LiveMeters(dsp.InputPeak, dsp.OutputPeak, motors, actual, app));
                        dsp.ResetMeters();
                        lastReport = now;
                    }

                    if (reader != null)
                    {
                        while (reader.GetNextPacketSize() > 0)
                        {
                            token.ThrowIfCancellationRequested();
                            var ptr = reader.GetBuffer(out int frames, out var flags);
                            try
                            {
                                int length = frames * inputChannels;
                                if ((flags & AudioClientBufferFlags.DataDiscontinuity) != 0) queue!.Clear();
                                if ((flags & AudioClientBufferFlags.Silent) != 0) Array.Clear(packet, 0, length);
                                else Marshal.Copy(ptr, packet, 0, length);
                                queue!.Push(packet.AsSpan(0, length), inputChannels);
                            }
                            finally { reader.ReleaseBuffer(frames); }
                        }
                    }

                    int free = capacity - output.CurrentPadding;
                    if (free > 0)
                    {
                        var input = mono.AsSpan(0, free);
                        queue?.Read(input);
                        int length = free * wave.Channels;
                        dsp.Process(input, samples.AsSpan(0, length), wave.Channels, motors,
                            silentCheck ? 0 : settings.Strength, settings.BoostDb, settings.Assist);
                        token.ThrowIfCancellationRequested();
                        var buffer = render.GetBuffer(free);
                        if (!silentCheck) Marshal.Copy(samples, 0, buffer, length);
                        render.ReleaseBuffer(free, silentCheck ? AudioClientBufferFlags.Silent : AudioClientBufferFlags.None);
                        if (!rendering) { output.Start(); rendering = true; }
                    }
                    token.WaitHandle.WaitOne(3);
                }
            }
            finally
            {
                try { if (rendering) output.Stop(); }
                finally { if (capturing) capture!.Stop(); }
            }
        }
        catch (Exception ex) when (audio.Loss != null)
        {
            throw new InvalidOperationException(audio.Loss, ex);
        }
    }
}
