using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace DeskHaptics;

public readonly record struct Acceleration(double Time, double X, double Y, double Z);

public record Reading(double Rms, double Peak, double Rate, int Count, bool TimingOk)
{
    public static Reading? Measure(IEnumerable<Acceleration> samples, double from, double until)
    {
        var window = samples.Where(s => s.Time >= from && s.Time < until).ToArray();
        if (window.Length < 10 || window[0].Time > from + 0.1 || window[^1].Time < until - 0.1)
            return null;
        double x = window.Average(s => s.X);
        double y = window.Average(s => s.Y);
        double z = window.Average(s => s.Z);
        double sum = 0, peak = 0;
        foreach (var s in window)
        {
            double power = Math.Pow(s.X - x, 2) + Math.Pow(s.Y - y, 2) + Math.Pow(s.Z - z, 2);
            sum += power;
            peak = Math.Max(peak, power);
        }
        var intervals = window.Zip(window.Skip(1), (a, b) => b.Time - a.Time).Order().ToArray();
        double median = intervals[intervals.Length / 2];
        if (median <= 0 || intervals[0] <= 0) return null;
        bool timingOk = median < 1 / 200.0 && intervals[0] >= 0.8 * median && intervals[^1] <= 1.2 * median;
        return new(Math.Sqrt(sum / window.Length), Math.Sqrt(peak), 1 / median, window.Length, timingOk);
    }
}

public sealed class Phyphox : IDisposable
{
    public sealed class ExperimentChangedException() : IOException("Experiment changed. Reconnect phyphox.");

    readonly HttpClient http;
    readonly Queue<Acceleration> samples = new();
    string? session;
    double? lastTime;
    long lastTick;
    public bool Measuring { get; private set; }
    public bool Ready => Live != null;
    public Reading? Live => Measuring && lastTime is double time && Stopwatch.GetElapsedTime(lastTick).TotalSeconds < 1
        ? Reading.Measure(samples, time - 0.75, time) : null;

    public Phyphox(string address)
    {
        address = address.Trim();
        if (!address.Contains("://")) address = "http://" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "http" ||
            uri.UserInfo.Length != 0 || uri.PathAndQuery != "/" || uri.Fragment.Length != 0 ||
            !IPAddress.TryParse(uri.Host, out var ip) || ip.GetAddressBytes() is not [var a, var b, _, _] ||
            !(a == 10 || a == 172 && b is >= 16 and <= 31 || a == 192 && b == 168))
            throw new ArgumentException("Enter the local IPv4 address shown by phyphox, including its port.");
        http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            BaseAddress = uri, Timeout = TimeSpan.FromSeconds(2), MaxResponseContentBufferSize = 1024 * 1024
        };
    }

    public void Dispose() => http.Dispose();

    public void Reset()
    {
        samples.Clear();
        lastTime = null;
        session = null;
        Measuring = false;
    }

    public async Task Poll(CancellationToken token)
    {
        string request = "get?acc_time";
        if (lastTime is double time)
        {
            string t = time.ToString("R", CultureInfo.InvariantCulture);
            request += $"={t}&accX={t}%7Cacc_time&accY={t}%7Cacc_time&accZ={t}%7Cacc_time";
        }
        long begin = Stopwatch.GetTimestamp();
        using var response = await http.GetAsync(request, token);
        response.EnsureSuccessStatusCode();
        long end = Stopwatch.GetTimestamp();
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        Accept(json.RootElement, begin + (end - begin) / 2);
    }

    public void Accept(JsonElement root, long tick)
    {
        var status = root.GetProperty("status");
        var id = status.GetProperty("session").GetString();
        if (session != null && id != session) throw new ExperimentChangedException();
        session = id;
        Measuring = status.GetProperty("measuring").GetBoolean();
        if (!Measuring)
        {
            samples.Clear();
            lastTime = null;
            return;
        }
        var data = root.GetProperty("buffer");
        if (!data.TryGetProperty("acc_time", out var axis))
            throw new InvalidDataException("Open Acceleration with g in phyphox, then reconnect.");
        var times = axis.GetProperty("buffer");
        if (times.GetArrayLength() == 0 || times[0].ValueKind == JsonValueKind.Null) return;
        if (lastTime == null)
        {
            lastTime = times[times.GetArrayLength() - 1].GetDouble();
            lastTick = tick;
            return;
        }
        var x = data.GetProperty("accX").GetProperty("buffer");
        var y = data.GetProperty("accY").GetProperty("buffer");
        var z = data.GetProperty("accZ").GetProperty("buffer");
        int count = times.GetArrayLength();
        if (x.GetArrayLength() != count || y.GetArrayLength() != count || z.GetArrayLength() != count)
            throw new InvalidDataException("Phone axes are out of sync. Reconnect phyphox.");
        for (int i = 0; i < count; i++)
        {
            double t = times[i].GetDouble();
            if (t < lastTime) throw new InvalidDataException("Phone timestamps went backwards. Reconnect phyphox.");
            if (t == lastTime) continue;
            var sample = new Acceleration(t, x[i].GetDouble(), y[i].GetDouble(), z[i].GetDouble());
            if (!double.IsFinite(t) || !double.IsFinite(sample.X) || !double.IsFinite(sample.Y) || !double.IsFinite(sample.Z))
                throw new InvalidDataException("Invalid phone sample.");
            samples.Enqueue(sample);
            lastTime = t;
            lastTick = tick;
        }
        while (samples.Count > 12000 || samples.TryPeek(out var old) && old.Time < lastTime - 15)
            samples.Dequeue();
    }

    public double? TimeAt(long tick) => lastTime + (tick - lastTick) / (double)Stopwatch.Frequency;

    public Reading? TrialReading(Trial trial, double start)
    {
        double from = trial.Baseline ? 2 : trial.Preview ? 0.7 : 1;
        double until = trial.Baseline ? 8 : trial.Preview ? 1.3 : trial.SweepVolume != null ? 2 : 3;
        return Reading.Measure(samples, start + from, start + until);
    }

    public void SaveSamples(string path, double start, double duration)
    {
        var points = samples.Where(s => s.Time >= start && s.Time < start + duration);
        File.WriteAllLines(path, points.Select(s =>
            FormattableString.Invariant($"{s.Time:R},{s.X:R},{s.Y:R},{s.Z:R}"))
            .Prepend("Time (s),Acceleration x (m/s^2),Acceleration y (m/s^2),Acceleration z (m/s^2)"));
    }
}
