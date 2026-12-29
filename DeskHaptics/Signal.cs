namespace DeskHaptics;

public record Trial(int Hz, int Db, bool Baseline = false, bool Preview = false, int? SweepVolume = null)
{
    public const int Limit = -6;
    public const int DefaultDb = -18;
    public double Peak => Baseline ? 0 : Math.Pow(10, Db / 20.0);
    public double Ramp => Baseline ? 0 : 0.5;
    public double Steady => Baseline ? 10 : Preview ? 1 : SweepVolume != null ? 2 : 3;
    public double Rest => Baseline ? 0 : Preview || SweepVolume != null ? 1 : 4;
    public double Duration => Steady + 2 * Ramp + Rest;
    public string Label => Baseline ? "Baseline · 10 s silence" : $"{Hz} Hz    {Db} dBFS    {Duration - Rest} s tone + {Rest} s rest";

    public void Validate()
    {
        if (Hz is < 50 or > 100 || Db is < -60 or > Limit)
            throw new ArgumentOutOfRangeException(nameof(Trial), "Use 50–100 Hz and −60 to −6 dBFS.");
        if (SweepVolume is int percent && (percent is < 60 or > 95 || percent % 5 != 0 || Db > DefaultDb))
            throw new ArgumentException("Sweep requires 60–95% in steps of five and a digital peak of −18 dBFS or lower.");
    }
}

public sealed class Signal
{
    readonly Trial? trial;
    readonly int channels;
    readonly int rate;
    readonly double peak;
    double step;
    readonly int ramp;
    readonly int tone;
    double phase;
    int position;
    public int Frames { get; }
    public int Position => position;
    public const int CheckDb = -36;
    static readonly int[] CheckFrequencies = [440, 81, 65];

    public Signal(Trial? trial, int rate, int channels)
    {
        trial?.Validate();
        if (rate is < 8000 or > 384000 || channels is < 1 or > 32)
            throw new ArgumentException("Unsupported output format.");
        this.trial = trial;
        this.channels = channels;
        this.rate = rate;
        peak = trial?.Peak ?? Math.Pow(10, CheckDb / 20.0);
        step = Math.Tau * (trial?.Hz ?? CheckFrequencies[0]) / rate;
        ramp = trial == null ? rate / 4 : rate / 2;
        tone = trial == null ? 2 * rate : trial.Baseline ? 0 : (int)((trial.Duration - trial.Rest) * rate);
        Frames = trial == null ? CheckFrequencies.Length * 3 * rate : (int)(trial.Duration * rate);
    }

    public string Stage(int playedFrames)
    {
        int seconds = playedFrames / rate;
        if (trial != null) return playedFrames < tone || trial.Baseline ? trial.Label : "Silent rest";
        if (seconds % 3 == 2 || seconds >= 9) return "Silent gap";
        return $"{CheckFrequencies[seconds / 3]} Hz · {CheckDb} dBFS";
    }

    public int Fill(Span<float> samples)
    {
        int count = Math.Min(samples.Length / channels, Frames - position);
        for (int i = 0; i < count; i++, position++)
        {
            float value = 0;
            int local = trial == null ? position % (3 * rate) : position;
            if (trial == null && local == 0)
                step = Math.Tau * CheckFrequencies[position / (3 * rate)] / rate;
            if (local < tone)
            {
                int edge = Math.Min(local, tone - 1 - local);
                double gain = edge >= ramp ? 1 : 0.5 - 0.5 * Math.Cos(Math.PI * edge / ramp);
                value = (float)(peak * gain * Math.Sin(phase));
                phase += step;
                if (phase >= Math.Tau) phase -= Math.Tau;
            }
            samples.Slice(i * channels, channels).Fill(value);
        }
        return count;
    }
}
