using System.Globalization;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length != 3)
{
    Console.Error.WriteLine("Usage: Analyze <acceleration.csv> <run.json> <phone seconds at first trial start>");
    return 1;
}

try
{
    var samples = Read(args[0]);
    double offset = Number(args[2]);
    using var log = JsonDocument.Parse(File.ReadAllText(args[1]));
    var run = log.RootElement;
    if (run.GetProperty("Schema").GetInt32() != 1) throw new InvalidDataException("Unknown log version.");
    var entries = run.GetProperty("Entries").EnumerateArray().ToArray();
    long start = entries.First().GetProperty("StartTicks").GetInt64();
    double clock = run.GetProperty("TickRate").GetDouble();
    if (clock <= 0) throw new InvalidDataException("Invalid clock rate.");

    var intervals = samples.Zip(samples.Skip(1), (a, b) => b.Time - a.Time).Order().ToArray();
    double median = intervals[intervals.Length / 2];
    double rate = 1 / median;
    double p95 = intervals[(int)(intervals.Length * 0.95)];
    bool spectral = rate > 200.000001 && intervals[0] >= median * 0.8 && intervals[^1] <= median * 1.2;
    Console.Error.WriteLine($"{samples.Count} samples, {rate:F2} Hz, interval median {median:F6} s, p95 {p95:F6} s, max {intervals[^1]:F6} s");
    Console.Error.WriteLine(spectral ? "Timing gate passed. Sensor bandwidth still requires verification." :
        "Spectra withheld. Low rate or irregular timing may also bias RMS.");
    Console.WriteLine("trial_id,kind,hz,dbfs,center_s,count,rms_x,rms_y,rms_z,rms_combined,peak_combined,baseline_rms,tone_x,tone_y,tone_z,windows_pct,app_pct,above_baseline_rms");
    double? noise = null;
    long previousEnd = start;
    foreach (var item in entries)
    {
        string id = item.GetProperty("Id").GetString()!;
        if (item.GetProperty("Status").GetString() != "Completed")
        {
            Console.Error.WriteLine($"Skipping incomplete trial {id}");
            continue;
        }
        long begin = item.GetProperty("StartTicks").GetInt64();
        long end = item.GetProperty("EndTicks").GetInt64();
        var trial = item.GetProperty("Trial");
        bool baseline = trial.GetProperty("Baseline").GetBoolean();
        int hz = trial.GetProperty("Hz").GetInt32();
        int db = trial.GetProperty("Db").GetInt32();
        if (begin < previousEnd || end <= begin || hz is < 50 or > 100 || db is < -60 or > -6)
            throw new InvalidDataException("Overlapping or invalid trial.");
        previousEnd = end;
        if (trial.TryGetProperty("Preview", out var preview) && preview.GetBoolean())
        {
            Console.Error.WriteLine($"Skipping short listening test {id}. Use a full sequence for measurements.");
            continue;
        }
        double time = offset + (begin - start) / clock;
        bool sweep = trial.TryGetProperty("SweepVolume", out var v) && v.ValueKind == JsonValueKind.Number;
        double center = time + (baseline ? 5 : sweep ? 1.5 : 2);
        double radius = baseline ? 3 : sweep ? 0.5 : 1;
        if (time < samples[0].Time || center + radius > samples[^1].Time || (end - begin) / clock < radius * 2)
        {
            Console.Error.WriteLine($"Skipping incomplete window {id}");
            continue;
        }
        var window = samples.Where(s => s.Time >= center - radius && s.Time < center + radius).ToArray();
        if (window.Length < 10 || window.Length < 1.8 * radius * rate)
        {
            Console.Error.WriteLine($"Skipping sparse window {id}");
            continue;
        }
        var means = Enumerable.Range(0, 3).Select(axis => window.Average(s => s.Axes[axis])).ToArray();
        var power = new double[3];
        var real = new double[3];
        var imaginary = new double[3];
        double peak = 0, weightSum = 0;
        foreach (var s in window)
        {
            double weight = 0.5 + 0.5 * Math.Cos(Math.PI * (s.Time - center) / radius);
            double phase = Math.Tau * hz * (s.Time - center);
            weightSum += weight;
            double magnitude = 0;
            for (int axis = 0; axis < 3; axis++)
            {
                double value = s.Axes[axis] - means[axis];
                power[axis] += value * value;
                magnitude += value * value;
                real[axis] += weight * value * Math.Cos(phase);
                imaginary[axis] += weight * value * Math.Sin(phase);
            }
            peak = Math.Max(peak, Math.Sqrt(magnitude));
        }
        double rms = Math.Sqrt(power.Sum() / window.Length);
        if (baseline) noise = rms;
        var axes = power.Select(p => Math.Sqrt(p / window.Length));
        var tone = real.Zip(imaginary, (x, y) => Math.Sqrt(2) * double.Hypot(x, y) / weightSum);
        string bands = spectral && !baseline ? string.Join(',', tone) : ",,";
        int? windows = item.TryGetProperty("WindowsVolume", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetInt32() : null;
        int? app = item.TryGetProperty("AppVolume", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt32() : null;
        double? adjusted = !baseline && noise.HasValue ? Math.Sqrt(Math.Max(0, rms * rms - noise.Value * noise.Value)) : null;
        Console.WriteLine($"{id},{(baseline ? "baseline" : "tone")},{(baseline ? null : hz)},{(baseline ? null : db)},{center},{window.Length},{string.Join(',', axes)},{rms},{peak},{noise},{bands},{windows},{app},{adjusted}");
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static double Number(string value)
{
    double number = double.Parse(value.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);
    return double.IsFinite(number) ? number : throw new InvalidDataException("Nonfinite value.");
}

static List<Sample> Read(string path)
{
    using var reader = new StreamReader(path);
    string header = reader.ReadLine() ?? throw new InvalidDataException("Missing header.");
    string delimiter = header.Contains(';') ? ";" : header.Contains('\t') ? "\t" : ",";
    using var parser = new TextFieldParser(path);
    parser.SetDelimiters(delimiter);
    var columns = parser.ReadFields()!.Select(h => h.Trim().ToLowerInvariant().Replace("²", "^2")).ToArray();
    int time = Array.FindIndex(columns, h => h.StartsWith("time") && (h.Contains("(s)") || h.Contains("(ms)")));
    if (time < 0) throw new InvalidDataException("Expected Time (s) or Time (ms).");
    double scale = columns[time].Contains("(ms)") ? 0.001 : 1;
    var axes = "xyz".Select(axis => Array.FindIndex(columns, h =>
        h.Contains($" {axis} ") && h.Contains("m/s^2"))).ToArray();
    if (axes.Contains(-1)) throw new InvalidDataException("Expected x/y/z acceleration in m/s².");
    var samples = new List<Sample>();
    while (!parser.EndOfData)
    {
        var row = parser.ReadFields()!;
        if (row.Length != columns.Length) throw new InvalidDataException($"Malformed row {samples.Count + 2}.");
        double t = Number(row[time]) * scale;
        if (samples.Count > 0 && t <= samples[^1].Time) throw new InvalidDataException("Time must increase strictly.");
        samples.Add(new(t, axes.Select(i => Number(row[i])).ToArray()));
    }
    if (samples.Count < 2) throw new InvalidDataException("Too few samples.");
    return samples;
}

record Sample(double Time, double[] Axes);
