using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DeskHaptics;

public partial class MainWindow : Window
{
    bool armed;
    bool paused;
    bool closing;
    bool edited;
    CancellationTokenSource? stop;
    Run? log;
    string reason = "";
    Phyphox? phone;
    CancellationTokenSource? connection;
    readonly Dictionary<(string Device, int Volume, int Hz, int Db), Reading> measurements = [];
    int? volume;
    int? armedVolume;
    readonly DispatcherTimer volumeTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Dictionary<(string Device, int Volume, int Hz, int Db), List<Run.Entry>> responses = [];
    static readonly int[] frequencies = [65, 70, 74, 76, 78, 80, 82, 85];

    public MainWindow()
    {
        InitializeComponent();
        Db.Maximum = Trial.Limit;
        Db.Value = Trial.DefaultDb;
        Queue.Items.Add(Tone() with { Baseline = true });
        Queue.Items.Add(Tone());
        Hz.ValueChanged += (_, _) => UpdateTone();
        Db.ValueChanged += (_, _) => UpdateTone();
        UpdateTone();
        Refresh(this, new RoutedEventArgs());
        Target.SelectionChanged += (_, _) =>
        {
            volume = null;
            ReadVolume();
            DrawMap();
        };
        volumeTimer.Tick += (_, _) => ReadVolume();
        volumeTimer.Start();
        Closed += (_, _) => volumeTimer.Stop();
        Closed += (_, _) => connection?.Cancel();
        if (Environment.GetCommandLineArgs() is [_, "--phone", var address])
        {
            Address.Text = address;
            Loaded += (_, e) => TogglePhone(this, e);
        }
        SystemEvents.PowerModeChanged += PowerChanged;
        Closed += (_, _) => SystemEvents.PowerModeChanged -= PowerChanged;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Halt("Stopped");
        };
        Closing += (_, e) =>
        {
            if (stop == null) return;
            e.Cancel = true;
            closing = true;
            Halt("Window closed");
        };
    }

    void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.StatusChange) return;
        stop?.Cancel();
        Dispatcher.BeginInvoke(() => Halt("Power state changed"));
    }

    void Refresh(object sender, RoutedEventArgs e)
    {
        Ready.IsChecked = false;
        Target.ItemsSource = Primary.ItemsSource = null;
        try
        {
            var devices = Audio.List();
            Target.ItemsSource = Primary.ItemsSource = devices;
            Current.Text = $"{devices.Length} active playback devices. Choose the Sony by name and ID.";
        }
        catch (Exception ex) { Current.Text = ex.Message; }
    }

    void Controls()
    {
        bool running = stop != null;
        Setup.IsEnabled = !armed && !running;
        Connect.IsEnabled = !armed && !running;
        Address.IsEnabled = Connect.IsEnabled && connection == null;
        Editor.IsEnabled = Hz.IsEnabled = Db.IsEnabled = !running;
        Arm.Content = armed ? "Disarm" : "Arm";
        Arm.IsEnabled = !running;
        RouteCheck.IsEnabled = Single.IsEnabled = Start.IsEnabled = armed && !running;
        Emergency.IsEnabled = armed || running;
        Pause.IsEnabled = running && log?.Entries.LastOrDefault()?.Trial.Preview == false;
        Cancel.IsEnabled = running;
        SwitchView.IsEnabled = !running && !armed;
        Ratings.IsEnabled = !running && !armed && log?.Target == Target.SelectedItem as Endpoint &&
            log?.Entries.LastOrDefault() is
            { Trial.Preview: true, WindowsVolume: not null };
        Export.IsEnabled = !running && log != null;
        Status.Text = running ? "Calibrating" : armed ? "Armed" : "Disarmed";
        if (!armed) Ready.IsChecked = false;
    }

    void ToggleArm(object sender, RoutedEventArgs e)
    {
        if (armed)
        {
            Halt("Disarmed");
            return;
        }
        if (Target.SelectedItem is not Endpoint target || target == Primary.SelectedItem as Endpoint || Ready.IsChecked != true)
        {
            Current.Text = "Select a separate Sony output and confirm the physical setup.";
            return;
        }
        if (connection != null && phone?.Ready != true)
        {
            Current.Text = "Wait for live phone samples before arming.";
            return;
        }
        ReadVolume();
        if (volume is null or > 90 or 0)
        {
            Current.Text = "Set the Sony volume in Windows to 1–90% before arming. Start around 60%.";
            return;
        }
        armedVolume = volume;
        armed = true;
        Controls();
        Current.Text = $"{target.Name} · Windows {volume}% · {Tone().Label}";
    }

    async void TogglePhone(object sender, RoutedEventArgs e)
    {
        if (connection != null)
        {
            connection.Cancel();
            return;
        }
        using var cancel = new CancellationTokenSource();
        connection = cancel;
        Connect.Content = "Disconnect";
        Controls();
        PhoneStatus.Text = "Connecting to phyphox…";
        try
        {
            using var client = new Phyphox(Address.Text);
            phone = client;
            while (!cancel.IsCancellationRequested)
            {
                await client.Poll(cancel.Token);
                var reading = client.Live;
                if (reading == null)
                {
                    if (armed) Halt("Phone data interrupted. Check phyphox and rearm.");
                    LiveMeter.Text = "";
                    PhoneStatus.Text = client.Measuring ?
                        "Waiting for fresh samples. If paused or reset, reconnect." :
                        "Connected. Press ▶ in phyphox to start recording.";
                }
                else
                {
                    PhoneStatus.Text = reading.TimingOk ? "Connected · live acceleration" :
                        "Connected · low or irregular sampling. Treat RMS as provisional.";
                    LiveMeter.Text = $"Desk · {reading.Rms:F4} m/s² RMS   ·   {reading.Peak:F4} m/s² peak   ·   {reading.Rate:F0} samples/s";
                }
                await Task.Delay(100, cancel.Token);
            }
        }
        catch (Exception ex)
        {
            PhoneStatus.Text = cancel.IsCancellationRequested ? "Disconnected." :
                ex is OperationCanceledException ? "Phone timed out. Check Wi-Fi and remote access." :
                ex is KeyNotFoundException ? "Open Acceleration with g in phyphox and reconnect." : ex.Message;
        }
        finally
        {
            if (armed) Halt("Phone disconnected. Reconnect and rearm.");
            LiveMeter.Text = "";
            phone = null;
            connection = null;
            Connect.Content = "Connect";
            Controls();
        }
    }

    void ReadVolume()
    {
        int? current = null;
        try
        {
            if (Target.SelectedItem is Endpoint target) current = Audio.ReadVolume(target);
        }
        catch (Exception ex) { Current.Text = ex.Message; }
        if (current == volume) return;
        volume = current;
        if (armed) Halt("Output or volume changed. Check the setup and rearm.");
        DrawMap();
    }

    void ToggleView(object sender, RoutedEventArgs e)
    {
        bool showMap = Map.Visibility != Visibility.Visible;
        Map.Visibility = showMap ? Visibility.Visible : Visibility.Collapsed;
        Editor.Visibility = showMap ? Visibility.Collapsed : Visibility.Visible;
        SwitchView.Content = showMap ? "Sequence editor" : "Response map";
    }

    void DrawMap()
    {
        VolumeLabel.Text = volume switch
        {
            null => "Choose the Sony to read its Windows volume.",
            > 90 => $"Windows {volume}% · Lower to 90% or less before arming.",
            _ => $"Windows {volume}% · digital peak {Db.Value:0} dBFS"
        };
        GridCells.Children.Clear();
        GridCells.Children.Add(new TextBlock { Text = "Windows" });
        foreach (int hz in frequencies)
            GridCells.Children.Add(new TextBlock { Text = $"{hz} Hz", TextAlignment = TextAlignment.Center });
        var rows = new SortedSet<int> { 50, 60, 65, 70, 75, 80, 85, 90 };
        string device = (Target.SelectedItem as Endpoint)?.Id ?? "";
        foreach (var point in responses.Keys)
            if (point.Device == device) rows.Add(point.Volume);
        if (volume is > 0 and <= 90) rows.Add(volume.Value);
        foreach (int row in rows)
        {
            bool active = row == volume;
            GridCells.Children.Add(new TextBlock
            {
                Text = $"{row}%", VerticalAlignment = VerticalAlignment.Center,
                FontWeight = active ? FontWeights.Bold : FontWeights.Normal
            });
            foreach (int hz in frequencies)
            {
                responses.TryGetValue((device, row, hz, (int)Db.Value), out var entries);
                var response = entries?.LastOrDefault()?.Response;
                measurements.TryGetValue((device, row, hz, (int)Db.Value), out var reading);
                bool unsafePoint = entries?.Any(x => x.Response == "Movement / distortion") == true;
                string text = unsafePoint ? "Stop" : reading != null ? $"{(reading.TimingOk ? "" : "~")}{reading.Rms:F3}" : response ?? "·";
                if (entries?.Count > 1) text += $" ×{entries.Count}";
                var cell = new Button
                {
                    Content = text, Margin = new Thickness(2), Padding = new Thickness(2, 5, 2, 5),
                    IsEnabled = active && !unsafePoint && stop == null,
                    Background = unsafePoint ? Brushes.LightPink : reading != null || response != null ? Brushes.PaleTurquoise :
                        active ? Brushes.LightBlue : Brushes.White,
                    BorderThickness = new Thickness(active && Hz.Value == hz ? 2 : 0),
                    BorderBrush = Brushes.Teal, ToolTip = $"{row}% · {hz} Hz · {Db.Value} dBFS · {response} · {reading?.Rms:F4} m/s²"
                };
                cell.Click += (_, _) => Hz.Value = hz;
                GridCells.Children.Add(cell);
            }
        }
    }

    void Rate(object sender, RoutedEventArgs e)
    {
        if (log?.Entries.LastOrDefault() is not { WindowsVolume: int percent } entry) return;
        entry.Response = (string)((Button)sender).Content;
        var key = (log.Target.Id, percent, entry.Trial.Hz, entry.Trial.Db);
        if (!responses.TryGetValue(key, out var entries)) responses[key] = entries = [];
        if (!entries.Contains(entry)) entries.Add(entry);
        RatingLabel.Text = $"{percent}% · {entry.Trial.Hz} Hz · {entry.Trial.Db} dBFS · {entry.Response}";
        try { log.Save(); }
        catch (Exception ex) { Current.Text = ex.Message; }
        DrawMap();
    }

    Trial Tone() => new((int)Hz.Value, (int)Db.Value);
    void UpdateTone()
    {
        var tone = Tone();
        Level.Text = $"{tone.Db} dBFS · {tone.Peak:P1} peak";
        if (!edited) Queue.Items[1] = tone;
        DrawMap();
    }

    void Add(object sender, RoutedEventArgs e)
    {
        edited = true;
        Queue.Items.Add(Tone());
    }

    void AddBaseline(object sender, RoutedEventArgs e)
    {
        edited = true;
        Queue.Items.Add(Tone() with { Baseline = true });
    }

    void Remove(object sender, RoutedEventArgs e)
    {
        edited = true;
        Queue.Items.Remove(Queue.SelectedItem);
    }
    void Sweep(object sender, RoutedEventArgs e)
    {
        if (Target.SelectedItem is not Endpoint target || volume is not int percent) return;
        var checkedHz = frequencies.Where(hz =>
            responses.TryGetValue((target.Id, percent, hz, (int)Db.Value), out var entries) &&
            entries.All(x => x.Status == "Completed" && x.Response is "None" or "Weak" or "Clear" or "Strong")).ToArray();
        if (checkedHz.Length == 0)
        {
            Current.Text = "Rate a single test at this volume and digital peak before loading a sweep.";
            return;
        }
        Queue.Items.Clear();
        AddBaseline(sender, e);
        foreach (int hz in checkedHz.Append(checkedHz[0]))
            Queue.Items.Add(Tone() with { Hz = hz });
        Current.Text = $"Loaded {checkedHz.Length} checked frequencies at Windows {percent}% · {Db.Value} dBFS.";
    }

    void Stop(object sender, RoutedEventArgs e) => Halt("Stopped by user");
    void PauseRun(object sender, RoutedEventArgs e)
    {
        paused = true;
        Halt("Paused");
    }

    void Halt(string message)
    {
        reason = message;
        armed = false;
        stop?.Cancel();
        Controls();
        Status.Text = stop == null ? "Disarmed" : "Stopping";
        Current.Text = message;
    }

    async void CheckSound(object sender, RoutedEventArgs e)
    {
        if (!armed || stop != null || Target.SelectedItem is not Endpoint target) return;
        using var cancellation = new CancellationTokenSource();
        stop = cancellation;
        reason = "";
        Controls();
        Status.Text = "Checking sound";
        var progress = new Progress<string>(stage =>
        {
            if (stop == cancellation && !cancellation.IsCancellationRequested)
                Current.Text = $"{target.Name} · {stage}";
        });
        try
        {
            using var audio = new Audio(target, Primary.SelectedItem as Endpoint, cancellation);
            await Task.Run(() => audio.Play(null, _ => { }, ((IProgress<string>)progress).Report, expectedVolume: armedVolume));
            cancellation.Token.ThrowIfCancellationRequested();
            reason = "Check finished. Which tones did you hear on the speaker? 440 Hz, 81 Hz, 65 Hz.";
        }
        catch (Exception ex)
        {
            if (reason.Length == 0) reason = ex.Message;
        }
        finally
        {
            stop = null;
            Halt(reason);
            if (closing) Close();
        }
    }

    void Test(object sender, RoutedEventArgs e) => Begin([Tone() with { Preview = true }]);
    void Sequence(object sender, RoutedEventArgs e) => Begin(Queue.Items.Cast<Trial>().ToArray());

    async void Begin(Trial[] trials)
    {
        if (!armed || stop != null || Target.SelectedItem is not Endpoint target) return;
        if (trials.Length == 0)
        {
            Current.Text = "Add a trial first.";
            return;
        }
        var primary = Primary.SelectedItem as Endpoint;
        if (trials.Any(t => !t.Baseline && responses.TryGetValue((target.Id, armedVolume!.Value, t.Hz, t.Db), out var list)
            && list.Any(x => x.Response == "Movement / distortion")))
        {
            Halt("This setting caused movement or distortion. Choose a lower volume.");
            return;
        }
        if (trials.Length > 1 && MessageBox.Show(
            $"Run {trials.Length} trials on {target.Name} at Windows {armedVolume}%? Confirm every tone level has been checked and phyphox is recording.",
            "Confirm sequence", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        if (!armed) return;
        using var cancellation = new CancellationTokenSource();
        stop = cancellation;
        paused = false;
        reason = "";
        log = new Run(target, primary, Notes.Text);
        Controls();
        int index = 0;
        try
        {
            using var audio = new Audio(target, primary, cancellation);
            foreach (var trial in trials)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                Observation.Clear();
                var entry = new Run.Entry(trial);
                log.Entries.Add(entry);
                Controls();
                Current.Text = $"{index + 1}/{trials.Length} · {entry.Id} · {trial.Label} · {trial.Duration} s";
                log.Save();
                try
                {
                    long started = 0;
                    await Task.Run(() => audio.Play(trial, format => entry.Format = format,
                        levels: (windows, app) => { entry.WindowsVolume = windows; entry.AppVolume = app; },
                        expectedVolume: armedVolume, startedAt: tick => started = tick));
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (phone != null)
                    {
                        entry.PhoneStartSeconds = phone.TimeAt(started);
                        if (entry.PhoneStartSeconds is double time)
                            entry.Acceleration = phone.TrialReading(trial, time);
                        if (entry.Acceleration == null)
                            throw new InvalidOperationException("Incomplete phone data. Check phyphox and repeat the trial.");
                        if (!trial.Baseline)
                            measurements[(target.Id, armedVolume!.Value, trial.Hz, trial.Db)] = entry.Acceleration;
                        DrawMap();
                    }
                    entry.Status = "Completed";
                    index++;
                }
                catch (Exception ex)
                {
                    entry.Status = audio.Loss ?? (cancellation.IsCancellationRequested ? reason : ex.Message);
                    throw;
                }
                finally
                {
                    entry.EndUtc = DateTimeOffset.UtcNow;
                    entry.EndTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                    log.Save();
                }
            }
            reason = trials[0].Preview ? "Single test finished. Rate the desk response below." : "Completed";
            if (log.Entries.Last().Acceleration is { } result)
                reason += $" · {result.Rms:F4} m/s² RMS · {result.Rate:F0} samples/s";
        }
        catch (Exception ex)
        {
            reason = cancellation.IsCancellationRequested && reason.Length > 0 ? reason : log.Entries.LastOrDefault()?.Status ?? ex.Message;
            if (reason is "Completed" or "Started") reason = ex.Message;
        }
        finally
        {
            stop = null;
            if (trials[0].Preview && log.Entries.LastOrDefault() is { } last)
                RatingLabel.Text = $"{last.WindowsVolume}% · {last.Trial.Hz} Hz · {last.Trial.Db} dBFS · Rate this test";
            if (paused && !trials[0].Preview)
            {
                edited = true;
                Queue.Items.Clear();
                foreach (var trial in trials.Skip(index)) Queue.Items.Add(trial);
                reason += " · Rearm and start sequence to retry remaining trials.";
            }
            Halt(reason);
            if (closing) Close();
        }
    }

    void Observe(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (log?.Entries.LastOrDefault() is not { } entry) return;
        entry.Observation = Observation.Text;
        if (stop != null) return;
        try { log.Save(); }
        catch (Exception ex) { Current.Text = ex.Message; }
    }

    void ExportLog(object sender, RoutedEventArgs e)
    {
        if (log == null) return;
        var dialog = new SaveFileDialog { Filter = "JSON|*.json", FileName = $"{log.Id}.json" };
        if (dialog.ShowDialog() != true) return;
        try { File.Copy(log.Pathname, dialog.FileName, true); }
        catch (Exception ex) { Current.Text = ex.Message; }
    }
}
