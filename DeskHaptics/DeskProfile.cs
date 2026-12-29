using System.IO;
using System.Text.Json;

namespace DeskHaptics;

public sealed record ResponseRow(int Volume, double[] Response)
{
    // Use two separated peaks so that each motor has its own pitch.
    public int BestHz { get; } = Pick(Response, 50, 100);
    public int BodyHz { get; } = Pick(Response, 50, 92);
    public int DetailHz { get; } = Pick(Response, 95, 100);
    static int Pick(double[] values, int first, int last) =>
        Enumerable.Range(first, last - first + 1).MaxBy(hz => values[hz - 50]);
    public double At(int hz) => Response[hz - 50];
    public double Peak => Response.Max();
}

public sealed record DeskProfile(Endpoint Speaker, int Db, ResponseRow[] Rows)
{
    record Log(int Schema, Endpoint target, Entry[] Entries);
    record Entry(Trial Trial, string Status, int? WindowsVolume, int? AppVolume, double? AdjustedRms, Reading? Acceleration);

    public static DeskProfile Load(string path, Endpoint[] devices)
    {
        if (path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
        {
            var grid = CalibrationGrid.Restore(path, devices);
            return FromPoints(grid.Target, grid.Db, grid.Results);
        }
        var run = JsonSerializer.Deserialize<Log>(File.ReadAllText(path));
        if (run is not { Schema: 1, target: not null, Entries: not null })
            throw new InvalidDataException("Choose a calibration log or grid.");
        var speaker = devices.SingleOrDefault(d => d.Id == run.target.Id)
            ?? throw new InvalidDataException("Select the original haptic output for this profile.");
        var points = new Dictionary<(int, int), double>();
        int? db = null;
        foreach (var e in run.Entries)
        {
            if (e.Status != "Completed" || e.Trial is not { SweepVolume: int percent, Baseline: false, Preview: false }) continue;
            e.Trial.Validate();
            db ??= e.Trial.Db;
            if (e.Trial.Db != db || e.WindowsVolume is not int actual || !Audio.MatchesSweepVolume(percent, actual) ||
                e.AppVolume != 100 || e.Acceleration is not { Rate: > 200 } || e.AdjustedRms is not double score ||
                score < 0 || !points.TryAdd((percent, e.Trial.Hz), score))
                throw new InvalidDataException("Check the volume, sample rate and completed points in this calibration.");
        }
        return FromPoints(speaker, db ?? Trial.DefaultDb, points);
    }

    public static DeskProfile FromPoints(Endpoint target, int db, Dictionary<(int Volume, int Hz), double> points)
    {
        if (string.IsNullOrWhiteSpace(target.Id) || db is < -60 or > Trial.DefaultDb)
            throw new InvalidDataException("Use a sweep for this device at −18 dBFS or below.");
        var rows = new List<ResponseRow>();
        for (int volume = 60; volume <= 95; volume += 5)
        {
            double[] rms = Enumerable.Range(50, 51).Select(hz => points.GetValueOrDefault((volume, hz), -1)).ToArray();
            if (rms.All(x => x >= 0 && double.IsFinite(x)) && rms.Max() > 0) rows.Add(new(volume, rms));
        }
        if (rows.Count == 0) throw new InvalidDataException("Finish at least one full volume row in Calibration.");
        return new(target, db, rows.ToArray());
    }

    public static DeskProfile Discover(Endpoint[] devices, string? folder = null) =>
        Find(devices, folder) ?? throw new InvalidDataException("No matching calibration. Connect the original output or load a sweep log.");

    public static DeskProfile? Find(Endpoint[] devices, string? folder = null)
    {
        var dir = new DirectoryInfo(folder ?? Run.DefaultFolder);
        if (dir.Exists)
        {
            foreach (var file in dir.EnumerateFiles("*-grid.csv").OrderByDescending(f => f.LastWriteTimeUtc))
            {
                try { return Load(file.FullName, devices); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or ArgumentException or UnauthorizedAccessException) { }
            }
        }
        return null;
    }
}
