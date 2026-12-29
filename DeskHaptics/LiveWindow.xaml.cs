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
    bool closing, initialized, refreshing, hotkey, defaultSony;
    DeskProfile? profile;
    string? customPath;
    LiveMode Mode => Sound.IsChecked == true ? LiveMode.Sound : LiveMode.Controller;
    ResponseRow? Row => RowChoice.SelectedItem as ResponseRow;
    IntPtr Handle => new WindowInteropHelper(this).Handle;

    public LiveWindow()
    {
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
            if (active == null && profile != null)
            {
                try
                {
                    bool current = Audio.IsSystemOutput(profile.Speaker);
                    if (current != defaultSony || Mode == LiveMode.Controller) RefreshOutputs();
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

    void RefreshOutputs()
    {
        if (active != null || refreshing) return;
        refreshing = true;
        int previousVolume = Row?.Volume ?? 85;
        string? selected = (Source.SelectedItem as Endpoint)?.Id;
        try
        {
            var devices = Audio.List();
            var loaded = customPath == null ? DeskProfile.Discover(devices) : DeskProfile.Load(customPath, devices);
            var choices = devices.Where(d => d.Id != loaded.Speaker.Id).ToArray();
            string? system = Audio.DefaultOutput();
            profile = loaded;
            Source.ItemsSource = choices;
            Source.SelectedItem = choices.FirstOrDefault(d => d.Id == selected)
                ?? choices.FirstOrDefault(d => d.Id == system)
                ?? choices.FirstOrDefault(d => d.Name.StartsWith("Headphone", StringComparison.OrdinalIgnoreCase));
            defaultSony = Audio.IsSystemOutput(loaded.Speaker);
            OutputName.Text = loaded.Speaker.Name;
            OutputName.ToolTip = loaded.Speaker.Id;
            RowChoice.ItemsSource = loaded.Rows;
            RowChoice.SelectedItem = loaded.Rows.MinBy(r => Math.Abs(r.Volume - previousVolume));
            ProfileInfo.Text = $"{loaded.Rows.Length * 51} points   /   {loaded.Db} dBFS   /   50–100 Hz";
        }
        catch (Exception ex)
        {
            profile = null;
            Source.ItemsSource = RowChoice.ItemsSource = null;
            OutputName.Text = "No matching speaker";
            StatusLine.Text = ex.Message;
            ProfileInfo.Text = "Waiting for calibration";
            if (customPath != null) customPath = null;
        }
        finally { refreshing = false; }
        UpdatePage();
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
        SafetyNote.Text = "Secure the Sony away from edges. Stop if it moves or distorts.";
        RunButton.IsEnabled = false;
        PlotCurve();
        if (profile == null || Row is not ResponseRow row)
        {
            PeakLabel.Text = "No profile";
            PeakReading.Text = TuningLabel.Text = "";
            return;
        }
        PeakLabel.Text = $"{row.BestHz} Hz peak";
        PeakReading.Text = $"{row.Peak:F4} m/s² above baseline at {row.Volume}%";
        TuningLabel.Text = sound ? $"Resonance assist   ·   {row.BodyHz} Hz"
            : $"Large   {row.BodyHz} Hz      Small   {row.DetailHz} Hz";
        if (!sound && !VirtualPad.Installed)
            StatusLine.Text = "Install ViGEmBus for controller mode, then refresh.";
        else if (defaultSony)
            StatusLine.Text = "In Windows sound, set playback and communications to your headphones. Then refresh.";
        else if (sound && Source.SelectedItem == null)
            StatusLine.Text = "Select the device playing the game audio.";
        else
        {
            RunButton.IsEnabled = true;
            StatusLine.Text = $"Start sets only the Sony to {row.Volume}%. Stop restores its previous level if unchanged.";
            if (row.Volume == 95) SafetyNote.Text = "Highest tested volume. Secure the speaker and keep it in sight.";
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
        customPath = dialog.FileName;
        RefreshOutputs();
    }

    void OpenCalibration(object sender, RoutedEventArgs e)
    {
        if (active != null) return;
        new MainWindow { Owner = this }.ShowDialog();
        customPath = null;
        RefreshOutputs();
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
        if (profile == null || Row == null) return;
        var route = new LiveRoute(Mode, Source.SelectedItem as Endpoint, profile, Row);
        if (route.Row.Volume == 95 && MessageBox.Show(this,
            "This is the highest calibrated level. Is the Sony secure and within sight?",
            "Start at 95%?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        using var cancel = new CancellationTokenSource();
        active = cancel;
        Modes.IsEnabled = Routing.IsEnabled = LoadButton.IsEnabled = CalibrationButton.IsEnabled = false;
        hotkey = RegisterHotKey(Handle, Hotkey, 0x4006, 0x79); // Ctrl+Shift+F10
        RunButton.Content = "Stop haptics";
        RunButton.Background = new SolidColorBrush(Color.FromRgb(180, 51, 61));
        StateLabel.Text = "Starting";
        StatusLine.Text = "Opening the dedicated Sony output…";
        SafetyNote.Text = hotkey ? "Stop from any app with Ctrl + Shift + F10, or press Esc here."
            : "Global shortcut unavailable. Press Esc in this window to stop.";
        string? error = null;
        var progress = new Progress<LiveMeters>(meters =>
        {
            if (active != cancel || cancel.IsCancellationRequested) return;
            StateLabel.Text = "Live";
            Meters(meters);
            string source = route.Mode == LiveMode.Sound ? route.Source!.Name : "Virtual Xbox 360";
            StatusLine.Text = $"{source}   →   Sony {meters.Volume}%   ·   App mixer {meters.Mixer}%   ·   Limit {route.Profile.Db} dBFS";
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
