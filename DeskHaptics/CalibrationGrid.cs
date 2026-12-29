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
    public int NextVolume => Plan().FirstOrDefault()?.SweepVolume ?? 0;
    public string? SummaryPath { get; private set; }
    const string Header = "windows_pct,hz,dbfs,app_pct,rms_m_s2,peak_m_s2,baseline_rms_m_s2,adjusted_rms_m_s2,samples_per_s,trial_id,run_id";
    readonly List<string> rows = [Header];
    public Dictionary<(int Volume, int Hz), Reading> Readings { get; } = [];
    record SavedEntry(Guid Id, Trial Trial, string Status, double? AdjustedRms, Reading? Acceleration, int? WindowsVolume);
    record SavedRun(int Schema, Guid Id, Endpoint target, SavedEntry[] Entries);

    public static CalibrationGrid Restore(string path, IEnumerable<Endpoint> devices)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string summary = Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(path)}-grid.csv") : path;
        var lines = File.ReadAllLines(summary);
        if (lines.Length < 2 || lines[0] != Header)
            throw new InvalidDataException("Select a DeskHaptics grid CSV with completed measurements.");

        // A resumed sweep has one summary but a separate JSON log per run.
        // Recover the requested row from the log even if Windows rounded the volume.
        CalibrationGrid? grid = null;
        var logs = new Dictionary<Guid, Dictionary<Guid, SavedEntry>>();
        foreach (var line in lines.Skip(1))
        {
            var fields = line.Split(',');
            if (fields.Length != 11 || !Guid.TryParse(fields[9], out var trialId) || !Guid.TryParse(fields[10], out var runId))
                throw new InvalidDataException("Damaged grid entry. Check the original grid CSV.");
            if (!logs.TryGetValue(runId, out var entries))
            {
                var json = File.ReadAllText(Path.Combine(folder, $"{runId}.json"));
                var run = JsonSerializer.Deserialize<SavedRun>(json);
                if (run is not { Schema: 1, target: not null, Entries: not null } || run.Id != runId)
                    throw new InvalidDataException("Grid references an invalid run.");
                var target = devices.SingleOrDefault(e => e.Id == run.target.Id)
                    ?? throw new InvalidDataException("Reconnect the original speaker and refresh devices.");
                if (grid != null && target.Id != grid.Target.Id)
                    throw new InvalidDataException("This grid mixes different audio devices.");
                entries = run.Entries.ToDictionary(e => e.Id);
                logs.Add(runId, entries);
                if (grid == null && entries.TryGetValue(trialId, out var first))
                    grid = new CalibrationGrid(target, first.Trial.Db) { SummaryPath = summary };
            }
            if (grid == null || !entries.TryGetValue(trialId, out var item) || item.Status != "Completed" ||
                item.Trial is not { Baseline: false, Preview: false, SweepVolume: int percent } ||
                item.Trial.Db != grid.Db || item.AdjustedRms is not double score || score < 0 ||
                item.Acceleration == null || item.WindowsVolume is not int actual || !Audio.MatchesSweepVolume(percent, actual) ||
                fields[0] != $"{actual}" || fields[1] != $"{item.Trial.Hz}" ||
                fields[2] != FormattableString.Invariant($"{item.Trial.Db}") ||
                !grid.Results.TryAdd((percent, item.Trial.Hz), score))
                throw new InvalidDataException("Grid contains an invalid, duplicate or incomplete point.");
            item.Trial.Validate();
            grid.Readings[(actual, item.Trial.Hz)] = item.Acceleration;
            grid.rows.Add(line);
        }
        return grid ?? throw new InvalidDataException("No measurements found.");
    }

    public Trial[] Plan()
    {
        if (Count >= Total) return [];
        var trials = new List<Trial>();
        for (int volume = 60; volume <= 95; volume += 5)
        {
            var missing = Enumerable.Range(50, 51).Where(hz => !Results.ContainsKey((volume, hz))).ToArray();
            if (missing.Length == 0) continue;
            trials.Add(new Trial(50, Db, Baseline: true, SweepVolume: volume));
            foreach (int hz in missing) trials.Add(new Trial(hz, Db, SweepVolume: volume));
        }
        return trials.ToArray();
    }

    public void Add(Run run, Run.Entry entry, Reading baseline)
    {
        var trial = entry.Trial;
        var reading = entry.Acceleration!;
        double score = entry.AdjustedRms!.Value;
        string summary = SummaryPath ?? Path.Combine(run.Folder, $"{run.Id}-grid.csv");
        if (SummaryPath != null && !File.ReadLines(summary).SequenceEqual(rows))
            throw new InvalidDataException("Saved sweep changed on disk. Load it again before resuming.");
        string row = FormattableString.Invariant(
            $"{entry.WindowsVolume},{trial.Hz},{trial.Db},{entry.AppVolume},{reading.Rms:R},{reading.Peak:R},{baseline.Rms:R},{score:R},{reading.Rate:R},{entry.Id},{run.Id}");
        File.WriteAllLines(summary + ".tmp", rows.Append(row));
        File.Move(summary + ".tmp", summary, true);
        SummaryPath = summary;
        rows.Add(row);
        Results[(trial.SweepVolume!.Value, trial.Hz)] = score;
        Readings[(entry.WindowsVolume!.Value, trial.Hz)] = reading;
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
