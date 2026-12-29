using System.IO;
using System.Text.Json;

namespace DeskHaptics;

public sealed class CalibrationGrid(Endpoint target, int db)
{
    public const int Total = 408;
    public Endpoint Target { get; } = target;
    public int Db { get; } = db;
    public Dictionary<(int Volume, int Hz), double> Results { get; } = [];
    public int Count => Results.Count;
    public int NextVolume => 60 + 5 * (Count / 51);
    public string? SummaryPath { get; private set; }

    public static CalibrationGrid Restore(string path, Endpoint target, int db)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement;
        if (root.GetProperty("Schema").GetInt32() != 1 || root.GetProperty("target").GetProperty("Id").GetString() != target.Id)
            throw new InvalidDataException("This sweep belongs to a different device or format.");
        var grid = new CalibrationGrid(target, db);
        foreach (var item in root.GetProperty("Entries").EnumerateArray())
        {
            if (item.GetProperty("Status").GetString() != "Completed") continue;
            var trial = item.GetProperty("Trial").Deserialize<Trial>()!;
            if (trial.Baseline || trial.SweepVolume is not int percent) continue;
            trial.Validate();
            if (trial.Db != db) throw new InvalidDataException("Digital level differs from saved sweep.");
            grid.Results[(percent, trial.Hz)] = item.GetProperty("AdjustedRms").GetDouble();
        }
        grid.SummaryPath = Path.Combine(Path.GetDirectoryName(path)!, $"{root.GetProperty("Id")}-grid.csv");
        if (!File.Exists(grid.SummaryPath) || File.ReadLines(grid.SummaryPath).Count() != grid.Count + 1)
            throw new InvalidDataException("The saved grid and log do not match.");
        return grid;
    }

    public Trial[] Plan()
    {
        if (Count >= Total) return [];
        var trials = new List<Trial>();
        for (int volume = NextVolume; volume <= 95; volume += 5)
        {
            trials.Add(new Trial(50, Db, Baseline: true, SweepVolume: volume));
            for (int hz = 50; hz <= 100; hz++)
                if (!Results.ContainsKey((volume, hz)))
                    trials.Add(new Trial(hz, Db, SweepVolume: volume));
        }
        return trials.ToArray();
    }

    public void Add(Run run, Run.Entry entry, Reading baseline)
    {
        var trial = entry.Trial;
        var reading = entry.Acceleration!;
        double score = Math.Sqrt(Math.Max(0, reading.Rms * reading.Rms - baseline.Rms * baseline.Rms));
        entry.AdjustedRms = score;
        SummaryPath ??= Path.Combine(run.Folder, $"{run.Id}-grid.csv");
        if (!File.Exists(SummaryPath))
            File.WriteAllText(SummaryPath, "windows_pct,hz,dbfs,app_pct,rms_m_s2,peak_m_s2,baseline_rms_m_s2,adjusted_rms_m_s2,samples_per_s,trial_id,run_id\n");
        File.AppendAllText(SummaryPath, FormattableString.Invariant(
            $"{entry.WindowsVolume},{trial.Hz},{trial.Db},{entry.AppVolume},{reading.Rms:R},{reading.Peak:R},{baseline.Rms:R},{score:R},{reading.Rate:R},{entry.Id},{run.Id}\n"));
        Results[(trial.SweepVolume!.Value, trial.Hz)] = score;
    }

    public string Best()
    {
        if (Count == 0) return "No completed points yet.";
        var best = Results.MaxBy(pair => pair.Value);
        return best.Value > 0
            ? $"Strongest so far · {best.Key.Hz} Hz at {best.Key.Volume}% · {best.Value:F4} m/s² above baseline"
            : "No response above baseline yet.";
    }
}
