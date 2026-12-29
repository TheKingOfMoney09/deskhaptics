using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace DeskHaptics;

public sealed class Run(Endpoint target, Endpoint? primary, string notes)
{
    public Endpoint Target => target;
    public Guid Id { get; } = Guid.NewGuid();
    public static string DefaultFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskHaptics", "Runs");
    public string Folder { get; init; } = DefaultFolder;
    public string Pathname => Path.Combine(Folder, $"{Id}.json");
    public List<Entry> Entries { get; } = [];
    public string? StopReason { get; set; }

    public sealed class Entry(Trial trial)
    {
        public Guid Id { get; } = Guid.NewGuid();
        public Trial Trial { get; } = trial;
        public string? Format { get; set; }
        public int? WindowsVolume { get; set; }
        public int? AppVolume { get; set; }
        public string? Response { get; set; }
        public double? PhoneStartSeconds { get; set; }
        public Reading? Acceleration { get; set; }
        public double? AdjustedRms { get; set; }
        public string? SensorFile { get; set; }
        public string Observation { get; set; } = "";
        public DateTimeOffset StartUtc { get; } = DateTimeOffset.UtcNow;
        public long StartTicks { get; } = Stopwatch.GetTimestamp();
        public DateTimeOffset? EndUtc { get; set; }
        public long? EndTicks { get; set; }
        public string Status { get; set; } = "Started";
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        var data = new
        {
            Schema = 1, AppVersion = typeof(Run).Assembly.GetName().Version?.ToString(),
            Id, target, primary, notes, TickRate = Stopwatch.Frequency, Entries, StopReason
        };
        File.WriteAllText(Pathname + ".tmp", JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(Pathname + ".tmp", Pathname, true);
    }
}
