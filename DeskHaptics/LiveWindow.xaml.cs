using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace DeskHaptics;

public partial class LiveWindow : Window
{
    const int Hotkey = 3731;
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    readonly LiveControls controls = new();
    CancellationTokenSource? active;
    bool closing, initialized, refreshing, hotkey, defaultOutput;
    readonly OutputPicker outputs;
    Endpoint? Target => outputs.Selected;
    DeskProfile? Profile => outputs.Profile;
    LiveMode Mode => Sound.IsChecked == true ? LiveMode.Sound : LiveMode.Controller;
    ResponseRow? Row => RowChoice.SelectedItem as ResponseRow;
    IntPtr Handle => new WindowInteropHelper(this).Handle;

    public LiveWindow() : this(new OutputPicker(Run.DefaultFolder)) { }

    public LiveWindow(OutputPicker picker)
    {
        outputs = picker;
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 12);
        initialized = true;
        SourceInitialized += (_, _) => HwndSource.FromHwnd(Handle)?.AddHook(WindowMessage);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) active?.Cancel(); };
        Closing += (_, e) =>
        {
            if (active == null) return;
            e.Cancel = closing = true;
            active.Cancel();
        };
        SystemEvents.PowerModeChanged += PowerChanged;
        Closed += (_, _) => SystemEvents.PowerModeChanged -= PowerChanged;
        Activated += (_, _) =>
        {
            if (active == null && Target != null)
            {
                try
                {
                    bool current = Audio.IsSystemOutput(Target);
                    if (current != defaultOutput || Mode == LiveMode.Controller) RefreshOutputs();
                }
                catch (Exception ex) { StatusLine.Text = ex.Message; }
            }
        };
        RefreshOutputs();
    }

    void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.StatusChange) Dispatcher.BeginInvoke(() => active?.Cancel());
    }

    IntPtr WindowMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0312 && (int)wParam == Hotkey)
        {
            active?.Cancel();
            handled = true;
        }
        return IntPtr.Zero;
    }

    void RefreshClicked(object sender, RoutedEventArgs e) => RefreshOutputs();

    void RefreshOutputs() => UpdateRouting(() => outputs.Refresh(Audio.List()));

    void OutputChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initialized && !refreshing && active == null && OutputChoice.SelectedItem is Endpoint output)
            UpdateRouting(() => outputs.Choose(output));
    }

    void UpdateRouting(Action change)
    {
        if (active != null || refreshing) return;
        refreshing = true;
        var previousId = Target?.Id;
        int previousVolume = Row?.Volume ?? 85;
        string? selected = (Source.SelectedItem as Endpoint)?.Id;
        string? error = null;
        try
        {
            change();
            OutputChoice.ItemsSource = outputs.Devices;
            OutputChoice.SelectedItem = Target;
            OutputPrompt.Visibility = Target == null ? Visibility.Visible : Visibility.Collapsed;
            var choices = outputs.Devices.Where(d => d.Id != Target?.Id).ToArray();
            string? system = Audio.DefaultOutput();
            Source.ItemsSource = choices;
            Source.SelectedItem = choices.FirstOrDefault(d => d.Id == selected)
                ?? choices.FirstOrDefault(d => d.Id == system);
            defaultOutput = Target != null && Audio.IsSystemOutput(Target);
            RowChoice.ItemsSource = Profile?.Rows;
            // Do not carry high settings from a different speaker to a new one.
            if (previousId != Target?.Id)
            {
                if (previousId != null || Profile == null) Strength.Value = Math.Min(Strength.Value, 35);
                if (previousId != null) previousVolume = 60;
            }
            RowChoice.SelectedItem = Profile?.Rows.MinBy(r => Math.Abs(r.Volume - previousVolume));
        }
        catch (Exception ex) { error = ex.Message; }
        finally { refreshing = false; }
        UpdatePage();
        if (error != null)
        {
            RunButton.IsEnabled = false;
            StatusLine.Text = error + " Refresh to retry.";
        }
    }

    void ModeChanged(object sender, RoutedEventArgs e) => UpdatePage();
    void RouteChanged(object sender, SelectionChangedEventArgs e) => UpdatePage();

    void UpdatePage()
    {
        if (!initialized || refreshing || active != null) return;
        bool sound = Mode == LiveMode.Sound;
        SourceGroup.Visibility = BoostGroup.Visibility = AssistGroup.Visibility = sound ? Visibility.Visible : Visibility.Collapsed;
        PadGroup.Visibility = LargeGroup.Visibility = SmallGroup.Visibility = DriverButton.Visibility =
            sound ? Visibility.Collapsed : Visibility.Visible;
        RouteHint.Text = sound ? "Choose where you hear the game. System audio stays on that device."
            : VirtualPad.Installed ? "Start before launching the game. Enable controller vibration."
            : "Controller mode needs ViGEmBus. Its developer retired the driver.";
        ModeHint.Text = sound ? "Bass from 24–110 Hz. Set resonance mix to 0% for filtered audio alone."
            : "Games must send rumble to the virtual Xbox pad. Some games disable it during keyboard play.";
        StateLabel.Text = "Idle";
        SafetyNote.Text = outputs.Notice ?? "Use a dedicated speaker or shaker. Never select headphones you are wearing.";
        RunButton.IsEnabled = false;
        PlotCurve();
        bool measured = Profile != null && Row != null;
        RowChoice.Visibility = CurvePanel.Visibility = measured ? Visibility.Visible : Visibility.Collapsed;
        FixedVolume.Visibility = BasicPanel.Visibility = measured ? Visibility.Collapsed : Visibility.Visible;
        if (Profile is { } profile && Row is ResponseRow row)
        {
            ProfileTitle.Text = "Desk response";
            ProfileInfo.Text = $"{profile.Rows.Length * 51} points   /   {profile.Db} dBFS   /   50–100 Hz";
            PeakLabel.Text = $"{row.BestHz} Hz peak";
            PeakReading.Text = $"{row.Peak:F4} m/s² above baseline at {row.Volume}%";
            TuningLabel.Text = sound ? $"Resonance assist   ·   {row.BodyHz} Hz"
                : $"Large   {row.BodyHz} Hz      Small   {row.DetailHz} Hz";
        }
        else
        {
            ProfileTitle.Text = Target == null ? "Set up your outputs" : "Basic mode";
            ProfileInfo.Text = Target == null ? "No device selected" : $"Uncalibrated   /   {LiveRoute.BasicDb} dBFS";
            BasicTitle.Text = Target == null ? "Choose a haptic output" : "Ready without a phone";
            BasicHelp.Text = Target == null
                ? "Keep your main audio on your usual device. Choose a separate speaker or shaker for vibration."
                : "This output has no matching measurements. Use the preset or open Calibration to measure your desk.";
            PeakLabel.Text = Target == null ? "Two devices" : $"{LiveRoute.BasicBodyHz} Hz  /  {LiveRoute.BasicDetailHz} Hz";
            PeakReading.Text = Target == null ? "Game audio and vibration stay separate." : "Preset frequencies";
            TuningLabel.Text = Target == null ? "Calibration is optional." :
                sound ? $"Resonance assist   ·   {LiveRoute.BasicBodyHz} Hz" : "Large motor  /  Small motor";
        }
        if (Target == null)
            StatusLine.Text = outputs.Missing ? "Saved output disconnected. Reconnect and refresh, or choose another output."
                : outputs.Devices.Length < 2 ? "Connect a separate playback device and click Refresh."
                : "Select your speaker or shaker under Haptic output.";
        else if (defaultOutput)
            StatusLine.Text = "Choose a separate haptic output, or move Windows playback and communications to your main device.";
        else if (!sound && !VirtualPad.Installed)
            StatusLine.Text = "Install ViGEmBus for controller mode, then refresh.";
        else if (sound && Source.SelectedItem == null)
            StatusLine.Text = "Select the device playing the game audio.";
        else
        {
            RunButton.IsEnabled = true;
            StatusLine.Text = Row is { } selected
                ? $"Start sets the haptic output to {selected.Volume}%. Stop restores its previous level if unchanged."
                : "Start keeps the current Windows volume. Set it low before playing.";
            if (Row?.Volume == 95) SafetyNote.Text = "Highest tested volume. Secure the speaker and keep it in sight.";
        }
    }

    void PlotResized(object sender, SizeChangedEventArgs e) => PlotCurve();
    void PlotCurve()
    {
        if (!initialized) return;
        Plot.Children.Clear();
        if (Row is not ResponseRow row || Plot.ActualWidth < 20) return;
        double w = Plot.ActualWidth - 10, h = Plot.Height - 12;
        var ink = new SolidColorBrush(Color.FromRgb(104, 231, 197));
        var grid = new SolidColorBrush(Color.FromRgb(45, 77, 91));
        for (int i = 0; i <= 3; i++)
            Plot.Children.Add(new Line { X1 = 5, X2 = w + 5, Y1 = 6 + h * i / 3, Y2 = 6 + h * i / 3, Stroke = grid });
        var line = new Polyline { Stroke = ink, StrokeThickness = 2.4, StrokeLineJoin = PenLineJoin.Round };
        var area = new Polygon { Fill = new LinearGradientBrush(Color.FromArgb(85, 104, 231, 197), Color.FromArgb(3, 104, 231, 197), 90) };
        area.Points.Add(new Point(5, h + 6));
        for (int i = 0; i <= 50; i++)
        {
            var point = new Point(5 + i * w / 50, 6 + h * (1 - row.Response[i] / row.Peak));
            line.Points.Add(point);
            area.Points.Add(point);
        }
        area.Points.Add(new Point(w + 5, h + 6));
        Plot.Children.Add(area);
        Plot.Children.Add(line);
        for (int i = 0; i <= 50; i++)
        {
            var p = line.Points[i];
            if (i + 50 == row.BodyHz || i + 50 == row.DetailHz)
            {
                var dot = new Ellipse { Width = 9, Height = 9, Fill = Brushes.White, Stroke = ink, StrokeThickness = 2 };
                Canvas.SetLeft(dot, p.X - 4.5);
                Canvas.SetTop(dot, p.Y - 4.5);
                Plot.Children.Add(dot);
            }
            var hit = new Rectangle { Width = w / 50 + 1, Height = Plot.Height, Fill = Brushes.Transparent,
                ToolTip = $"{50 + i} Hz · {row.Response[i]:F4} m/s² above baseline" };
            Canvas.SetLeft(hit, p.X - w / 100);
            Plot.Children.Add(hit);
        }
    }

    void SettingsChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!initialized) return;
        controls.Strength = (int)Strength.Value;
        controls.BoostDb = (int)Boost.Value;
        controls.Assist = (int)Assist.Value;
    }

    void LoadProfile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { InitialDirectory = Run.DefaultFolder, Title = "Choose a measured profile",
            Filter = "Calibration grid or run|*-grid.csv;*.json" };
        if (dialog.ShowDialog(this) != true) return;
        try { outputs.Import(dialog.FileName); }
        catch (Exception ex) { StatusLine.Text = ex.Message; return; }
        UpdateRouting(() => { });
    }

    void OpenCalibration(object sender, RoutedEventArgs e)
    {
        if (active != null) return;
        var calibration = new MainWindow { Owner = this };
        calibration.SelectDevices(Target, Source.SelectedItem as Endpoint);
        calibration.ShowDialog();
        UpdateRouting(() =>
        {
            outputs.Refresh(Audio.List());
            if (calibration.ChosenOutput is Endpoint chosen && outputs.Devices.Any(d => d.Id == chosen.Id))
                outputs.Choose(chosen, recalibrated: true);
        });
    }

    void OpenSound(object sender, RoutedEventArgs e)
    {
        // Open the Windows playback list, where both default roles are available.
        try { Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "control.exe"),
            "mmsys.cpl,,0") { UseShellExecute = true }); }
        catch { OpenLink("ms-settings:sound"); }
    }
    void OpenDriver(object sender, RoutedEventArgs e)
    {
        const string filename = "ViGEmBus_1.22.0_x64_x86_arm64.exe";
        const string expected = "89220A7865076B342892F98865F3499FB7C4CFD673159E89D352C360FD014C6A";
        var installer = System.IO.Path.Combine(AppContext.BaseDirectory, "Drivers", filename);
        if (VirtualPad.Installed || !File.Exists(installer)) { OpenLink(VirtualPad.DriverUrl); return; }
        if (MessageBox.Show(this, "Open the ViGEmBus 1.22 installer? This retired system driver is only needed for controller mode. Windows may ask for administrator approval. Click Refresh when installation finishes.",
            "Virtual controller setup", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try
        {
            using var stream = File.OpenRead(installer);
            if (Convert.ToHexString(SHA256.HashData(stream)) != expected)
                throw new InvalidDataException("Installer verification failed. Get the original file from the ViGEmBus release.");
            Process.Start(new ProcessStartInfo(installer) { UseShellExecute = true });
        }
        catch (Exception ex) { StatusLine.Text = ex.Message; }
    }
    void OpenLink(string link)
    {
        try { Process.Start(new ProcessStartInfo(link) { UseShellExecute = true }); }
        catch (Exception ex) { StatusLine.Text = ex.Message; }
    }

    void Meters(LiveMeters m)
    {
        InputMeter.Value = m.Input;
        OutputMeter.Value = m.Output;
        InputValue.Text = $"{m.Input * 100:F0}%";
        OutputValue.Text = $"{m.Output * 100:F0}%";
        LargeMeter.Value = m.Motors.Large;
        SmallMeter.Value = m.Motors.Small;
    }

    async void ToggleRun(object sender, RoutedEventArgs e)
    {
        if (active != null) { active.Cancel(); return; }
        if (Target == null || !RunButton.IsEnabled) return;
        var route = new LiveRoute(Mode, Mode == LiveMode.Sound ? Source.SelectedItem as Endpoint : null, Target, Profile, Row);
        if (route.Row?.Volume == 95 && MessageBox.Show(this,
            $"This is the highest calibrated level. Is {route.Output.Name} secure and within sight?",
            "Start at 95%?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        using var cancel = new CancellationTokenSource();
        active = cancel;
        Modes.IsEnabled = Routing.IsEnabled = LoadButton.IsEnabled = CalibrationButton.IsEnabled = false;
        hotkey = RegisterHotKey(Handle, Hotkey, 0x4006, 0x79); // Ctrl+Shift+F10
        RunButton.Content = "Stop haptics";
        RunButton.Background = new SolidColorBrush(Color.FromRgb(180, 51, 61));
        StateLabel.Text = "Starting";
        StatusLine.Text = $"Opening {route.Output.Name}…";
        SafetyNote.Text = hotkey ? "Stop from any app with Ctrl + Shift + F10, or press Esc here."
            : "Global shortcut unavailable. Press Esc in this window to stop.";
        string? error = null;
        var progress = new Progress<LiveMeters>(meters =>
        {
            if (active != cancel || cancel.IsCancellationRequested) return;
            StateLabel.Text = "Live";
            Meters(meters);
            string source = route.Mode == LiveMode.Sound ? route.Source!.Name : "Virtual Xbox 360";
            StatusLine.Text = $"{source}   →   {route.Output.Name} {meters.Volume}%   ·   App mixer {meters.Mixer}%   ·   Limit {route.Db} dBFS";
        });
        try
        {
            await Task.Factory.StartNew(() => LiveEngine.Run(route, controls, cancel, ((IProgress<LiveMeters>)progress).Report),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex) { error = ex.Message; }
        finally
        {
            if (hotkey) UnregisterHotKey(Handle, Hotkey);
            active = null;
            Modes.IsEnabled = Routing.IsEnabled = LoadButton.IsEnabled = CalibrationButton.IsEnabled = true;
            RunButton.Content = "Start haptics";
            RunButton.Background = new SolidColorBrush(Color.FromRgb(0, 111, 98));
            Meters(new(0, 0, default, 0, 0));
            RefreshOutputs();
            if (error != null) StatusLine.Text = error;
            if (closing) Close();
        }
    }
}
