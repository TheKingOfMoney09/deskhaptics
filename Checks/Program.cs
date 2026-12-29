using DeskHaptics;
using NAudio.CoreAudioApi;

if (args.Contains("--window"))
{
    var thread = new Thread(() =>
    {
        var app = new App();
        var window = new MainWindow();
        window.Show();
        window.UpdateLayout();
        window.Close();
        app.Shutdown();
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join();
    Console.WriteLine("Window opened and closed.");
    return;
}

if (args.Contains("--devices"))
{
    foreach (var endpoint in Audio.List()) Console.WriteLine(endpoint.Name);
    return;
}

static void Check(bool ok, string description)
{
    if (!ok) throw new Exception(description);
}

foreach (int rate in new[] { 44100, 48000, 96000 })
foreach (int channels in new[] { 1, 2, 6 })
{
    var trial = new Trial(65, -36);
    var signal = new Signal(trial, rate, channels);
    var block = new float[317 * channels];
    int frame = 0;
    while (true)
    {
        int count = signal.Fill(block);
        if (count == 0) break;
        for (int i = 0; i < count; i++, frame++)
        {
            int edge = Math.Min(frame, 4 * rate - frame - 1);
            double gain = edge < 0 ? 0 : edge >= rate / 2 ? 1 : (1 - Math.Cos(Math.Tau * edge / rate)) / 2;
            double expected = trial.Peak * gain * Math.Sin(Math.Tau * 65 * frame / rate);
            for (int ch = 0; ch < channels; ch++)
                Check(Math.Abs(block[i * channels + ch] - expected) < 1e-8, "Sine, ramp, channels or silence");
        }
    }
    Check(frame == 8 * rate, "Duration");
}
var silence = new Signal(new Trial(60, -36, true), 48000, 1);
var baseline = new float[480000];
Check(silence.Fill(baseline) == baseline.Length && baseline.All(x => x == 0), "Baseline");
foreach (var invalid in new[] { new Trial(59, -36), new Trial(82, -36), new Trial(60, -29), new Trial(60, -61) })
{
    try { invalid.Validate(); throw new Exception("Invalid settings accepted"); }
    catch (ArgumentOutOfRangeException) { }
}
Console.WriteLine("Signal checks passed.");
using var stop = new CancellationTokenSource();
var target = new Endpoint("target", "Same label");
var primary = new Endpoint("primary", "Same label");
try
{
    using var invalid = new Audio(target, target, stop);
    throw new Exception("Identical endpoints accepted");
}
catch (ArgumentException) { }
using var audio = new Audio(target, primary, stop);
audio.OnDefaultDeviceChanged(DataFlow.Render, Role.Multimedia, primary.Id);
audio.OnDeviceRemoved("another");
Check(!stop.IsCancellationRequested, "Unrelated endpoint");
audio.OnDeviceStateChanged(target.Id, DeviceState.Unplugged);
audio.OnDeviceStateChanged(target.Id, DeviceState.Active);
Check(stop.IsCancellationRequested, "Disconnect must latch");
try
{
    audio.Play(new Trial(65, -36), _ => { });
    throw new Exception("Playback after device loss");
}
catch (OperationCanceledException) { }
Console.WriteLine("Endpoint checks passed.");
