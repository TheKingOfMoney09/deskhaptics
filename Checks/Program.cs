using DeskHaptics;
using NAudio.CoreAudioApi;
using System.Text.Json;
using System.Diagnostics;

if (args is ["--live-window" or "--fresh-window", var folderPath])
{
    var thread = new Thread(() =>
    {
        var empty = args[0] == "--fresh-window" ? Directory.CreateTempSubdirectory("DeskHapticsFresh-") : null;
        var app = new App();
        var picker = new OutputPicker(empty?.FullName ?? Run.DefaultFolder);
        var window = new LiveWindow(picker) { ShowInTaskbar = false, ShowActivated = false, Left = -3000,
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual };
        window.Show();
        var view = (System.Windows.FrameworkElement)window.Content;
        if (empty != null)
        {
            var outputs = (System.Windows.Controls.ComboBox)window.FindName("OutputChoice");
            var sources = (System.Windows.Controls.ComboBox)window.FindName("Source");
            var start = (System.Windows.Controls.Button)window.FindName("RunButton");
            Check(outputs.Items.Count > 1 && outputs.SelectedItem == null && !start.IsEnabled, "First run waits for a haptic device");
            outputs.SelectedItem = picker.Devices.First(d => d.Id == Audio.DefaultOutput());
            Check(!start.IsEnabled, "Block the Windows default");
            var alternate = picker.Devices.First(d => !Audio.IsSystemOutput(d) && !d.Name.Contains("SRS-XB12"));
            outputs.SelectedItem = alternate;
            Check(start.IsEnabled && picker.Selected == alternate && picker.Profile == null, "Basic ready on another device");
            Check(!sources.Items.Contains(alternate) && sources.SelectedItem != null, "Source excludes target");
            var calibration = new MainWindow();
            calibration.SelectDevices(alternate, sources.SelectedItem as Endpoint);
            Check(calibration.ChosenOutput == alternate, "Pass selection to calibration");
            calibration.Close();
            var reopened = new OutputPicker(empty.FullName);
            reopened.Refresh(Audio.List());
            Check(reopened.Selected == alternate, "Remember device on relaunch");
            Console.WriteLine($"First-run selection passed on {alternate.Name}. No playback started.");
        }
        foreach (var mode in new[] { "Sound", "Controller" })
        {
            ((System.Windows.Controls.RadioButton)window.FindName(mode)).IsChecked = true;
            window.UpdateLayout();
            var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight,
                96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            image.Render(view);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            if (empty != null) Check(picker.Selected != null && picker.Profile == null, "Mode switch retains basic output");
            using var file = File.Create(Path.Combine(folderPath, (empty == null ? "" : "Basic") + mode + ".png"));
            png.Save(file);
        }
        window.Close();
        app.Shutdown();
        if (empty != null)
        {
            foreach (var file in empty.EnumerateFiles()) file.Delete();
            empty.Delete();
        }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join();
    return;
}

if (args is ["--basic-silent", var deviceName])
{
    var devices = Audio.List();
    var device = devices.Single(d => d.Name == deviceName || d.Id == deviceName);
    Check(!Audio.IsSystemOutput(device), "Use a dedicated non-default device");
    var source = devices.Single(d => d.Id == Audio.DefaultOutput());
    var before = Audio.ReadVolume(device);
    var route = new LiveRoute(LiveMode.Sound, source, device);
    using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(4));
    int reports = 0;
    try
    {
        LiveEngine.Run(route, new LiveControls(), cancel, meters =>
        {
            Check(meters.Output == 0 && meters.Volume == before, "Basic output silent and Windows level unchanged");
            reports++;
        }, silentCheck: true);
    }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    Check(reports > 20 && Audio.ReadVolume(device) == before, "Uncalibrated output test");
    Console.WriteLine($"{source.Name} to {device.Name} · silent basic playback passed · {reports} reports · unchanged {before}%");
    return;
}

if (args is ["--live-silent", var logPath])
{
    var devices = Audio.List();
    var profile = DeskProfile.Discover(devices);
    var imported = DeskProfile.Load(logPath, devices);
    foreach (var row in imported.Rows)
        Check(row.Response.SequenceEqual(profile.Rows.Single(r => r.Volume == row.Volume).Response), "Supplied log matches grid");
    Console.WriteLine($"{profile.Rows.Length * 51} measured points, {imported.Rows.Length * 51} from export.");
    foreach (var row in profile.Rows)
        Console.WriteLine($"{row.Volume}% · body {row.BodyHz} Hz · detail {row.DetailHz} Hz · peak {row.Peak:F4}");
    var headphones = devices.Single(d => d.Id == Audio.DefaultOutput() && d.Id != profile.Speaker.Id);
    int before = Audio.ReadVolume(profile.Speaker);
    var route = new LiveRoute(LiveMode.Sound, headphones, profile.Speaker, profile, profile.Rows.First());
    using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(4));
    int reports = 0;
    try
    {
        LiveEngine.Run(route, new LiveControls(), cancel, meters =>
        {
            Check(meters.Output == 0 && meters.Volume == before, "No speaker signal or Windows volume change");
            reports++;
        }, silentCheck: true);
    }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    Check(reports > 20 && Audio.ReadVolume(profile.Speaker) == before, "Live silent hardware check");
    Console.WriteLine($"Loopback and silent playback on {profile.Speaker.Name} OK · {reports} meter updates · volume unchanged at {before}%.");
    return;
}

if (args is ["--pad"])
{
    PadCheck.Run();
    return;
}

if (args is ["--phone", var address])
{
    using var phone = new Phyphox(address);
    for (int i = 0; i < 15; i++)
    {
        await phone.Poll(CancellationToken.None);
        await Task.Delay(100);
    }
    Console.WriteLine(phone.Ready ? phone.Live : phone.Measuring ? "Waiting for samples" : "Press play in phyphox");
    return;
}

if (args is ["--verify-grid", var path])
{
    var saved = CalibrationGrid.Restore(path, Audio.List());
    var remaining = saved.Plan();
    Console.WriteLine($"{saved.Count} saved, {remaining.Count(t => !t.Baseline)} outstanding. {saved.Best()}");
    if (remaining.Length > 0) Console.WriteLine($"Resume at {saved.NextVolume}% and {remaining[1].Hz} Hz.");
    return;
}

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

if (args is ["--verify-transition"])
{
    // Exercise the same WPF dispatcher -> worker boundary as the real sweep.
    var thread = new Thread(() =>
    {
        var app = new App();
        app.Startup += async (_, _) =>
        {
            try
            {
                var sony = Audio.List().Single(e => e.Name.Contains("SRS-XB12"));
                using var cancellation = new CancellationTokenSource();
                using var output = new Audio(sony, null, cancellation);
                using (var volume = new Audio.SweepVolume(output, 65))
                {
                    int actual = await Task.Run(() => volume.Set(70, cancellation.Token));
                    Console.WriteLine($"Requested 70%, reported {actual}%.");
                    await Task.Delay(1200);
                    Check(Audio.MatchesSweepVolume(70, Audio.ReadVolume(sony)), "Settled volume");
                    var silence = new Trial(50, -18, Baseline: true, SweepVolume: 70);
                    await Task.Run(() => output.Play(silence, Console.WriteLine, expectedVolume: 70));
                    Console.WriteLine("Silent 70% baseline completed.");
                }
                Check(Audio.ReadVolume(sony) == 65, "Restore 65%");
                Console.WriteLine("Restored 65%.");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Environment.ExitCode = 1;
            }
            finally { app.Shutdown(); }
        };
        app.Run();
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join();
    return;
}

if (args.Contains("--devices"))
{
    using var devices = new MMDeviceEnumerator();
    foreach (var endpoint in Audio.List())
    {
        Console.WriteLine(endpoint.Name);
        if (!endpoint.Name.Contains("SRS-XB12")) continue;
        using var device = devices.GetDevice(endpoint.Id);
        var volume = device.AudioEndpointVolume;
        Console.WriteLine($"{endpoint.Name} · {volume.MasterVolumeLevelScalar:P0} · muted: {volume.Mute}");
        Check(Audio.ReadVolume(endpoint) == (int)Math.Round(volume.MasterVolumeLevelScalar * 100), "Endpoint volume");
    }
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
foreach (var invalid in new[] { new Trial(49, -36), new Trial(101, -36), new Trial(60, -5), new Trial(60, -61) })
{
    try { invalid.Validate(); throw new Exception("Invalid settings accepted"); }
    catch (ArgumentOutOfRangeException) { }
}
Console.WriteLine("Signal checks passed.");
foreach (int db in new[] { -18, -12, -6 })
{
    var trial = new Trial(65, db, Preview: true);
    var preview = new Signal(trial, 48000, 2);
    var output = new float[preview.Frames * 2];
    Check(preview.Fill(output) == 144000, "Preview duration");
    Check(Math.Abs(output.Max() - Math.Pow(10, db / 20.0)) < 1e-6, "Preview peak");
    Check(output.Skip(192000).All(x => x == 0), "Preview rest");
}
var check = new Signal(null, 48000, 2);
var samples = new float[check.Frames * 2];
Check(check.Fill(samples) == 9 * 48000, "Check duration");
int[] frequencies = [440, 81, 65];
for (int i = 0; i < frequencies.Length; i++)
{
    int start = i * 3 * 48000;
    int crossings = 0;
    for (int j = 0; j < 3 * 48000; j++)
    {
        int sample = (start + j) * 2;
        Check(samples[sample] == samples[sample + 1], "Check stereo");
        Check(Math.Abs(samples[sample]) <= 0.01585, "Check peak");
        if (j >= 96000) Check(samples[sample] == 0, "Check gap");
        if (j >= 24000 && j < 72000 && samples[sample] > 0 && samples[sample - 2] <= 0) crossings++;
    }
    Check(crossings == frequencies[i], "Check frequency");
}
Console.WriteLine("Sound check passed.");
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
Check(Audio.MatchesSweepVolume(65, 65) && Audio.MatchesSweepVolume(65, 66), "Bluetooth rounding");
Check(!Audio.MatchesSweepVolume(65, 70) && !Audio.MatchesSweepVolume(95, 96), "Unrequested volume and ceiling");
using var sensor = new Phyphox("192.168.1.20:8080");
var initial = JsonSerializer.SerializeToElement(new
{
    status = new { session = "test", measuring = true },
    buffer = new { acc_time = new { buffer = new[] { 0.0 } } }
});
sensor.Accept(initial, Stopwatch.GetTimestamp());
var times = Enumerable.Range(1, 1000).Select(i => i / 250.0).ToArray();
var data = JsonSerializer.SerializeToElement(new
{
    status = new { session = "test", measuring = true },
    buffer = new
    {
        acc_time = new { buffer = times },
        accX = new { buffer = times.Select(t => 0.2 * Math.Sin(Math.Tau * 65 * t)) },
        accY = new { buffer = times.Select(t => 0.0) },
        accZ = new { buffer = times.Select(t => 9.81) }
    }
});
sensor.Accept(data, Stopwatch.GetTimestamp());
Check(sensor.Ready && sensor.Live?.TimingOk == true, "Live phone stream");
var result = sensor.TrialReading(new Trial(65, -18), 0);
Check(result != null && Math.Abs(result.Rms - 0.2 / Math.Sqrt(2)) < 0.00001, "Phone RMS and gravity removal");
Check(sensor.TrialReading(new Trial(65, -18), 3) == null, "Incomplete phone data");
sensor.Accept(JsonSerializer.SerializeToElement(new { status = new { session = "test", measuring = false } }), Stopwatch.GetTimestamp());
Check(!sensor.Ready && sensor.Live == null, "Phone paused");
sensor.Accept(initial, Stopwatch.GetTimestamp());
Check(!sensor.Ready, "Pre-pause samples are discarded");
sensor.Accept(data, Stopwatch.GetTimestamp());
Check(sensor.Live is { TimingOk: true }, "Fresh samples after phone resume");
var restarted = JsonSerializer.SerializeToElement(new
{
    status = new { session = "restarted", measuring = true },
    buffer = new { acc_time = new { buffer = new[] { 0.0 } } }
});
try
{
    sensor.Accept(restarted, Stopwatch.GetTimestamp());
    throw new Exception("Mixed two phone experiments");
}
catch (Phyphox.ExperimentChangedException) { }
sensor.Reset();
sensor.Accept(restarted, Stopwatch.GetTimestamp());
Check(!sensor.Ready && sensor.TrialReading(new Trial(65, -18), 0) == null, "Idle reconnect clears old data");
sensor.Reset();
sensor.Accept(initial, Stopwatch.GetTimestamp());
sensor.Accept(data, Stopwatch.GetTimestamp() - Stopwatch.Frequency * 2);
Check(!sensor.Ready, "Stale phone data cannot enable playback");
Console.WriteLine("Phone checks passed.");
LiveChecks.Run();
var grid = new CalibrationGrid(target, -18);
var firstPass = grid.Plan();
Check(firstPass.Length == 8 * 52, "Eight rows plus baselines");
foreach (var trial in firstPass)
{
    trial.Validate();
    if (trial.Baseline) continue;
    Check(trial.Duration == 4 && trial.SweepVolume is >= 60 and <= 95, "Sweep limits");
    grid.Results.Add((trial.SweepVolume!.Value, trial.Hz), 0);
}
Check(grid.Count == 408, "Unique first pass points");
grid.Results.Remove((95, 100));
Check(grid.Plan().Length == 2 && grid.Plan()[1].Hz == 100, "Resume remaining point with new baseline");
grid.Results.Add((95, 100), 0);
Check(grid.Count == 408 && grid.Plan().Length == 0, "Complete grid");
grid.Results[(75, 78)] = 0.25;
Check(grid.Best().Contains("78 Hz at 75%"), "Best combination");
Console.WriteLine("Grid checks passed.");

var folder = Directory.CreateTempSubdirectory("DeskHapticsChecks-");
try
{
    // Interrupt twice, including one run with a rounded Windows volume.
    var saved = new CalibrationGrid(target, -18);
    var noise = new Reading(0.01, 0.02, 475, 2800, true);
    foreach (int count in new[] { 102, 17, 289 })
    {
        var run = new Run(target, null, "") { Folder = folder.FullName };
        var points = saved.Plan().Where(t => !t.Baseline).Take(count);
        foreach (var trial in points)
        {
            run.Entries.Add(new Run.Entry(trial)
            {
                Status = "Completed", AdjustedRms = 0.02,
                WindowsVolume = trial.SweepVolume == 70 ? 69 : trial.SweepVolume,
                AppVolume = 100, Acceleration = new Reading(0.02236, 0.04, 475, 475, true)
            });
        }
        run.Save();
        foreach (var entry in run.Entries) saved.Add(run, entry, noise);
        var restored = CalibrationGrid.Restore(saved.SummaryPath!, [target]);
        Check(restored.Count == saved.Count && restored.Plan().SequenceEqual(saved.Plan()), "Multi-run grid restore");
        if (count == 102)
        {
            Check(restored.NextVolume == 70 && restored.Plan()[1].Hz == 50, "Resume after 65%");
            Check(restored.Plan().Count(t => !t.Baseline) == 306, "306 outstanding tones");
        }
        if (count == 17)
        {
            Check(restored.Results.ContainsKey((70, 50)) && restored.Readings.ContainsKey((69, 50)),
                "Keep requested row and actual Windows volume");
            Check(restored.Plan()[0].Baseline && restored.Plan()[1].Hz == 67, "Mid-row resume with baseline");
        }
        saved = restored;
    }
    Check(saved.Count == 408 && saved.Plan().Length == 0, "Restored full grid");
    var picker = new OutputPicker(folder.FullName);
    picker.Refresh([primary, target]);
    Check(picker.Selected == target && picker.Profile?.Rows.Length == 8, "Adopt existing calibration on upgrade");
    picker.Choose(primary);
    Check(picker.Selected == primary && picker.Profile == null, "Changing output clears the previous profile");
    try
    {
        picker.Import(saved.SummaryPath!);
        throw new Exception("Used a different output's profile");
    }
    catch (InvalidDataException) { }
    picker = new OutputPicker(folder.FullName);
    picker.Refresh([target]);
    Check(picker.Missing && picker.Selected == null && picker.Profile == null, "No fallback after disconnect");
    picker.Refresh([target, primary]);
    Check(picker.Selected == primary && picker.Profile == null, "Remember output ID after reconnect");
    picker.Choose(target);
    Check(picker.Profile?.Rows.Length == 8, "Reopen matching calibration after switching back");
    Console.WriteLine("Output selection, profile isolation, persistence and reconnect checks passed.");
    try
    {
        CalibrationGrid.Restore(saved.SummaryPath!, [primary]);
        throw new Exception("Restored a grid to a same-name device");
    }
    catch (InvalidDataException) { }
    var changed = File.ReadAllLines(saved.SummaryPath!);
    changed[1] = changed[1].Replace("60,50,-18,", "60,51,-18,");
    File.WriteAllLines(saved.SummaryPath!, changed);
    try
    {
        CalibrationGrid.Restore(saved.SummaryPath!, [target]);
        throw new Exception("Accepted a grid row inconsistent with its run");
    }
    catch (InvalidDataException) { }
    Console.WriteLine("Repeated sweep recovery checks passed.");
}
finally
{
    foreach (var file in folder.EnumerateFiles()) file.Delete();
    folder.Delete();
}
