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
    CalibrationGrid? grid;
    bool scanning;
    CancellationTokenSource? playing;
    bool recovering;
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
        Primary.SelectionChanged += (_, _) => Ready.IsChecked = false;
        Target.SelectionChanged += (_, _) =>
        {
            Ready.IsChecked = false;
            volume = null;
            ReadVolume();
            DrawMap();
            UpdateGrid();
        };
        volumeTimer.Tick += (_, _) => ReadVolume();
        volumeTimer.Start();
        Closed += (_, _) => volumeTimer.Stop();
        Closed += (_, _) => connection?.Cancel();
        if (Environment.GetCommandLineArgs() is [_, "--phone", var address, ..])
        {
            Address.Text = address;
            Loaded += (_, e) => TogglePhone(this, e);
        }
        if (Environment.GetCommandLineArgs() is [.., "--resume", var path]) RestoreGrid(path);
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

    public Endpoint? ChosenOutput => Target.SelectedItem as Endpoint;

    public void SelectDevices(Endpoint? output, Endpoint? source)
    {
        var devices = Target.Items.Cast<Endpoint>().ToArray();
        Target.SelectedItem = devices.FirstOrDefault(d => d.Id == output?.Id);
        Primary.SelectedItem = devices.FirstOrDefault(d => d.Id == source?.Id);
        Ready.IsChecked = false;
        if (ChosenOutput is { } selected) Current.Text = $"Haptic output · {selected.Name}";
    }

    void Refresh(object sender, RoutedEventArgs e)
    {
        var output = ChosenOutput;
        var source = Primary.SelectedItem as Endpoint;
        Ready.IsChecked = false;
        Target.ItemsSource = Primary.ItemsSource = null;
        try
        {
            var devices = Audio.List();
            Target.ItemsSource = Primary.ItemsSource = devices;
            Current.Text = $"{devices.Length} active playback devices. Select a dedicated haptic output.";
            string? system = Audio.DefaultOutput();
            SelectDevices(output, source ?? devices.FirstOrDefault(d => d.Id == system));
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
        AutoSweep.IsEnabled = armed && !running && phone?.Ready == true;
        ResultsButton.IsEnabled = !running && grid?.SummaryPath != null;
        RestoreButton.IsEnabled = !running && !armed;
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
        GridCells.IsEnabled = !running;
    }

    void ToggleArm(object sender, RoutedEventArgs e)
    {
        if (armed)
        {
            Halt("Disarmed");
            return;
        }
        if (Target.SelectedItem is not Endpoint target || target.Id == (Primary.SelectedItem as Endpoint)?.Id || Ready.IsChecked != true)
        {
            Current.Text = "Select a separate haptic output and confirm the physical setup.";
            return;
        }
        try
        {
            if (Audio.IsSystemOutput(target))
            {
                Current.Text = "Choose a haptic device separate from Windows playback and communications.";
                return;
            }
        }
        catch (Exception ex) { Current.Text = ex.Message; return; }
        if (connection != null && phone?.Ready != true)
        {
            Current.Text = "Wait for live phone samples before arming.";
            return;
        }
        ReadVolume();
        if (volume is null or > 90 or 0)
        {
            Current.Text = "Set the haptic output to 1–90% in Windows before arming. Start low.";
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
                try
                {
                    await client.Poll(cancel.Token);
                }
                catch (Phyphox.ExperimentChangedException) when (!armed && !scanning)
                {
                    // Idle reconnects can follow a restarted experiment. A running
                    // sweep must never combine data from two different sessions.
                    client.Reset();
                    LiveMeter.Text = "";
                    PhoneStatus.Text = "New experiment · waiting for fresh phone samples.";
                    continue;
                }
                catch (Exception ex) when ((scanning || !armed) && !cancel.IsCancellationRequested &&
                    ex is System.Net.Http.HttpRequestException or OperationCanceledException)
                {
                    recovering = scanning;
                    playing?.Cancel();
                    if (!armed && !scanning) client.Reset();
                    LiveMeter.Text = "";
                    PhoneStatus.Text = "Waiting for phyphox. Check Wi-Fi, remote access and the phone address.";
                    await Task.Delay(scanning ? 500 : 3000, cancel.Token);
                    continue;
                }
                var reading = client.Live;
                if (scanning && reading is { } live && (live.Rms > 0.6 || live.Peak > 1.5))
                    Halt($"Vibration limit reached · {live.Rms:F3} RMS · {live.Peak:F3} peak. Check speaker stability.");
                if (reading == null)
                {
                    if (armed && scanning && client.Measuring)
                    {
                        recovering = true;
                        playing?.Cancel();
                    }
                    else if (armed) Halt("Phone data interrupted. Check phyphox and rearm.");
                    LiveMeter.Text = "";
                    PhoneStatus.Text = client.Measuring ?
                        "Waiting for fresh samples. If paused or reset, reconnect." :
                        "Connected. Press ▶ in phyphox to start recording.";
                }
                else
                {
                    if (reading.Rate > 200) recovering = false;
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
            recovering = false;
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
        if (scanning) return;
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
            null => "Choose a haptic device to read its Windows volume.",
            > 90 when !scanning => $"Windows {volume}% · Lower to 90% or less before arming.",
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
        foreach (var point in measurements.Keys)
            if (point.Device == device) rows.Add(point.Volume);
        if (volume is > 0 and <= 95) rows.Add(volume.Value);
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
                    IsEnabled = active && !unsafePoint,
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
        UpdateGrid();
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

    void UpdateGrid()
    {
        bool matches = grid != null && grid.Target == Target.SelectedItem as Endpoint && grid.Db == (int)Db.Value;
        int count = matches ? grid!.Count : 0;
        GridProgress.Value = count;
        BestPoint.Text = matches ? grid!.Best() : "";
        Heatmap.Visibility = HeatAxis.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (count > 0) DrawHeatmap(grid!);
        var remaining = matches ? grid!.Plan() : [];
        int minutes = matches ? (int)Math.Ceiling(remaining.Sum(t => t.Duration) / 60) : 29;
        GridStatus.Text = count == CalibrationGrid.Total ? "408 / 408 · Complete" :
            $"{count} / 408 · Next point at {(matches ? remaining[1].SweepVolume : 60)}% and {(matches ? remaining[1].Hz : 50)} Hz · about {minutes} min left";
        AutoSweep.Content = count switch
        {
            0 => "Auto sweep · 408",
            408 => "New sweep",
            _ => "Resume sweep"
        };
    }

    void DrawHeatmap(CalibrationGrid result)
    {
        if (HeatCells.Children.Count == 0)
        {
            for (int percent = 60; percent <= 95; percent += 5)
            {
                HeatRows.Children.Add(new TextBlock { Text = $"{percent}%" });
                for (int hz = 50; hz <= 100; hz++)
                    HeatCells.Children.Add(new Border { Margin = new Thickness(1) });
            }
        }
        double maximum = result.Results.Values.Max();
        for (int i = 0; i < CalibrationGrid.Total; i++)
        {
            var cell = (Border)HeatCells.Children[i];
            int percent = 60 + 5 * (i / 51);
            int hz = 50 + i % 51;
            if (result.Results.TryGetValue((percent, hz), out var value))
            {
                double intensity = maximum > 0 ? Math.Sqrt(value / maximum) : 0;
                cell.Background = new SolidColorBrush(Color.FromRgb(
                    (byte)(207 - 207 * intensity), (byte)(238 - 130 * intensity), (byte)(229 - 117 * intensity)));
                cell.ToolTip = $"{hz} Hz · {percent}% · {value:F4} m/s² above baseline";
            }
            else
            {
                cell.Background = Brushes.Gainsboro;
                cell.ToolTip = $"{hz} Hz · {percent}% · Waiting";
            }
        }
    }

    void OpenResults(object sender, RoutedEventArgs e)
    {
        if (grid?.SummaryPath is not string path) return;
        var dialog = new SaveFileDialog { Filter = "CSV|*.csv", FileName = Path.GetFileName(path) };
        if (dialog.ShowDialog() != true) return;
        try { File.Copy(path, dialog.FileName, true); }
        catch (Exception ex) { Current.Text = ex.Message; }
    }

    void LoadSweep(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            InitialDirectory = Run.DefaultFolder,
            Filter = "Saved sweeps|*-grid.csv",
            Title = "Load saved calibration"
        };
        if (dialog.ShowDialog() == true) RestoreGrid(dialog.FileName);
    }

    void RestoreGrid(string path)
    {
        try
        {
            grid = CalibrationGrid.Restore(path, Target.Items.Cast<Endpoint>());
            Target.SelectedItem = grid.Target;
            Db.Value = grid.Db;
            foreach (var (key, reading) in grid.Readings)
                measurements[(grid.Target.Id, key.Volume, key.Hz, grid.Db)] = reading;
            DrawMap();
            UpdateGrid();
            Controls();
            Current.Text = grid.Count == CalibrationGrid.Total ? "Loaded completed sweep." :
                $"Restored {grid.Count} measurements. Resume at {grid.NextVolume}%.";
        }
        catch (Exception ex) { Current.Text = ex.Message; }
    }

    void StartGrid(object sender, RoutedEventArgs e)
    {
        if (!armed || phone?.Live is not { TimingOk: true } || Target.SelectedItem is not Endpoint target)
        {
            Current.Text = "Connect phyphox with steady sampling above 200 samples/s and arm the haptic output.";
            return;
        }
        if (Db.Value > Trial.DefaultDb)
        {
            Current.Text = "Set the digital peak to −18 dBFS or lower for automatic calibration.";
            return;
        }
        if (grid == null || grid.Target != target || grid.Db != (int)Db.Value || grid.Count == CalibrationGrid.Total)
            grid = new CalibrationGrid(target, (int)Db.Value);
        string message = $"Run all remaining points at {grid.NextVolume}–95% on {target.Name}, 50–100 Hz at {grid.Db} dBFS? Secure the speaker against sliding and keep the phone flat. The app restores the starting volume when finished.";
        if (MessageBox.Show(message, "Automatic calibration", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (armed) Begin(grid.Plan(), true);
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
            using var audio = new Audio(target, Primary.SelectedItem as Endpoint, cancellation) { DedicatedOnly = true };
            if (Audio.IsSystemOutput(target)) throw new InvalidOperationException("Choose a dedicated haptic output.");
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

    async Task WaitForPhone(CancellationToken token)
    {
        var until = Environment.TickCount64 + 30000;
        while (recovering || phone?.Live is not { Rate: > 200 })
        {
            if (Environment.TickCount64 >= until)
                throw new InvalidOperationException("Phone feed unavailable for 30 seconds. Reconnect and resume.");
            Current.Text = "Playback paused · waiting for phone data";
            await Task.Delay(200, token);
        }
    }

    async void Begin(Trial[] trials, bool automatic = false)
    {
        if (!armed || stop != null || Target.SelectedItem is not Endpoint target) return;
        if (trials.Length == 0)
        {
            Current.Text = "Add a trial first.";
            return;
        }
        var primary = Primary.SelectedItem as Endpoint;
        if (trials.Any(t => !t.Baseline && responses.TryGetValue((target.Id, t.SweepVolume ?? armedVolume!.Value, t.Hz, t.Db), out var list)
            && list.Any(x => x.Response == "Movement / distortion")))
        {
            Halt("This setting caused movement or distortion. Choose a lower volume.");
            return;
        }
        if (!automatic && trials.Length > 1 && MessageBox.Show(
            $"Run {trials.Length} trials on {target.Name} at Windows {armedVolume}%? Confirm every tone level has been checked and phyphox is recording.",
            "Confirm sequence", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        if (!armed) return;
        using var cancellation = new CancellationTokenSource();
        stop = cancellation;
        scanning = automatic;
        paused = false;
        reason = "";
        log = new Run(target, primary, Notes.Text)
        {
            Folder = automatic && grid?.SummaryPath is string path ? Path.GetDirectoryName(path)! : Run.DefaultFolder
        };
        Controls();
        int index = 0;
        Reading? baseline = null;
        try
        {
            using var audio = new Audio(target, primary, cancellation) { DedicatedOnly = true };
            if (Audio.IsSystemOutput(target)) throw new InvalidOperationException("Choose a dedicated haptic output.");
            using var volumeControl = automatic ? new Audio.SweepVolume(audio, armedVolume!.Value) : null;
            int retries = 0;
            for (int position = 0; position < trials.Length; position++)
            {
                var trial = trials[position];
                cancellation.Token.ThrowIfCancellationRequested();
                if (trial.SweepVolume is int percent)
                {
                    await WaitForPhone(cancellation.Token);
                    if (trial.Baseline)
                    {
                        volume = await Task.Run(() => volumeControl!.Set(percent, cancellation.Token));
                        cancellation.Token.ThrowIfCancellationRequested();
                        DrawMap();
                    }
                    Current.Text = $"{grid!.Count}/408 · {percent}% · {trial.Label}";
                }
                Observation.Clear();
                var entry = new Run.Entry(trial);
                log.Entries.Add(entry);
                Controls();
                if (!automatic) Current.Text = $"{index + 1}/{trials.Length} · {entry.Id} · {trial.Label} · {trial.Duration} s";
                log.Save();
                try
                {
                    using var toneStop = new CancellationTokenSource();
                    playing = toneStop;
                    long started = 0;
                    await Task.Run(() => audio.Play(trial, format => entry.Format = format,
                        levels: (windows, app) => { entry.WindowsVolume = windows; entry.AppVolume = app; },
                        expectedVolume: trial.SweepVolume ?? armedVolume, startedAt: tick => started = tick,
                        trialToken: toneStop.Token));
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (phone != null)
                    {
                        entry.PhoneStartSeconds = phone.TimeAt(started);
                        if (entry.PhoneStartSeconds is double time)
                        {
                            entry.SensorFile = $"{entry.Id}.csv";
                            phone.SaveSamples(Path.Combine(log.Folder, entry.SensorFile), time, trial.Duration);
                            entry.Acceleration = phone.TrialReading(trial, time);
                        }
                        if (entry.Acceleration == null)
                            throw new InvalidOperationException("Incomplete phone data. Check phyphox and repeat the trial.");
                        if (automatic)
                        {
                            if (entry.Acceleration.Rate <= 200) throw new InvalidOperationException("Phone sample rate too low.");
                            if (trial.Baseline) baseline = entry.Acceleration;
                            else entry.AdjustedRms = Math.Sqrt(Math.Max(0,
                                entry.Acceleration.Rms * entry.Acceleration.Rms - baseline!.Rms * baseline.Rms));
                        }
                        if (!trial.Baseline)
                            measurements[(target.Id, entry.WindowsVolume!.Value, trial.Hz, trial.Db)] = entry.Acceleration;
                        if (!automatic || frequencies.Contains(trial.Hz)) DrawMap();
                    }
                    entry.Status = "Completed";
                    index++;
                    retries = 0;
                }
                catch (OperationCanceledException) when (automatic && !cancellation.IsCancellationRequested && retries < 2)
                {
                    entry.Status = "Phone interrupted · retrying";
                    retries++;
                    position--;
                }
                catch (Exception ex)
                {
                    entry.Status = audio.Loss ?? (cancellation.IsCancellationRequested ? reason : ex.Message);
                    throw;
                }
                finally
                {
                    playing = null;
                    entry.EndUtc = DateTimeOffset.UtcNow;
                    entry.EndTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                    log.Save();
                }
                if (automatic && entry.Status == "Completed" && !trial.Baseline)
                {
                    grid!.Add(log, entry, baseline!);
                    UpdateGrid();
                }
            }
            reason = automatic ? "All 408 combinations completed." :
                trials[0].Preview ? "Single test finished. Rate the desk response below." : "Completed";
            if (log.Entries.Last().Acceleration is { } result)
                reason += $" · {result.Rms:F4} m/s² RMS · {result.Rate:F0} samples/s";
        }
        catch (Exception ex)
        {
            reason = cancellation.IsCancellationRequested && reason.Length > 0 ? reason : ex.Message;
            log.StopReason = reason;
            try { log.Save(); }
            catch (Exception saveError) when (saveError is IOException or UnauthorizedAccessException)
            {
                reason += $" · Log save failed. {saveError.Message}";
            }
        }
        finally
        {
            stop = null;
            scanning = false;
            if (automatic)
            {
                armed = false;
                ReadVolume();
                UpdateGrid();
            }
            if (trials[0].Preview && log.Entries.LastOrDefault() is { } last)
                RatingLabel.Text = $"{last.WindowsVolume}% · {last.Trial.Hz} Hz · {last.Trial.Db} dBFS · Rate this test";
            if (paused && !automatic && !trials[0].Preview)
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
