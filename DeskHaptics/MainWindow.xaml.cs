using System.IO;
using System.Windows;
using System.Windows.Input;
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
        Editor.IsEnabled = Hz.IsEnabled = Db.IsEnabled = !running;
        Arm.Content = armed ? "Disarm" : "Arm";
        Arm.IsEnabled = !running;
        RouteCheck.IsEnabled = Single.IsEnabled = Start.IsEnabled = armed && !running;
        Emergency.IsEnabled = armed || running;
        Pause.IsEnabled = Cancel.IsEnabled = running;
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
        armed = true;
        Controls();
        Current.Text = target.ToString();
    }

    Trial Tone() => new((int)Hz.Value, (int)Db.Value);
    void UpdateTone()
    {
        var tone = Tone();
        Level.Text = $"{tone.Db} dBFS · {tone.Peak:P1} peak";
        if (!edited) Queue.Items[1] = tone;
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
        Queue.Items.Clear();
        AddBaseline(sender, e);
        foreach (int hz in new[] { 60, 65, 70, 75, 81, 65 })
            Queue.Items.Add(Tone() with { Hz = hz });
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
            await Task.Run(() => audio.Play(null, _ => { }, ((IProgress<string>)progress).Report));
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
        if (trials.Length > 1 && MessageBox.Show(
            $"Run {trials.Length} trials on {target.Name}? Confirm every tone level has been checked and phyphox is recording.",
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
                Current.Text = $"{index + 1}/{trials.Length} · {entry.Id} · {trial.Label} · {trial.Duration} s";
                log.Save();
                try
                {
                    await Task.Run(() => audio.Play(trial, format => entry.Format = format));
                    cancellation.Token.ThrowIfCancellationRequested();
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
            reason = "Completed";
        }
        catch (Exception ex)
        {
            reason = cancellation.IsCancellationRequested && reason.Length > 0 ? reason : log.Entries.LastOrDefault()?.Status ?? ex.Message;
            if (reason is "Completed" or "Started") reason = ex.Message;
        }
        finally
        {
            stop = null;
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
