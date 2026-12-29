namespace DeskHaptics;

public record Trial(int Hz, int Db, bool Baseline = false)
{
    public const int Limit = -30;
    public double Peak => Baseline ? 0 : Math.Pow(10, Db / 20.0);
    public double Ramp => Baseline ? 0 : 0.5;
    public double Steady => Baseline ? 10 : 3;
    public double Rest => Baseline ? 0 : 4;
    public double Duration => Steady + 2 * Ramp + Rest;
    public string Label => Baseline ? "Baseline · 10 s silence" : $"{Hz} Hz    {Db} dBFS    4 s tone + 4 s rest";

    public void Validate()
    {
        if (Hz is < 60 or > 81 || Db is < -60 or > Limit)
            throw new ArgumentOutOfRangeException(nameof(Trial), "Use 60–81 Hz and −60 to −30 dBFS.");
    }
}

public sealed class Signal
{
    readonly Trial trial;
    readonly int channels;
    readonly double step;
    readonly int ramp;
    readonly int tone;
    double phase;
    int position;
    public int Frames { get; }

    public Signal(Trial trial, int rate, int channels)
    {
        trial.Validate();
        if (rate is < 8000 or > 384000 || channels is < 1 or > 32)
            throw new ArgumentException("Unsupported output format.");
        this.trial = trial;
        this.channels = channels;
        step = Math.Tau * trial.Hz / rate;
        ramp = rate / 2;
        tone = trial.Baseline ? 0 : 4 * rate;
        Frames = (int)(trial.Duration * rate);
    }

    public int Fill(Span<float> samples)
    {
        int count = Math.Min(samples.Length / channels, Frames - position);
        for (int i = 0; i < count; i++, position++)
        {
            float value = 0;
            if (position < tone)
            {
                int edge = Math.Min(position, tone - 1 - position);
                double gain = edge >= ramp ? 1 : 0.5 - 0.5 * Math.Cos(Math.PI * edge / ramp);
                value = (float)(trial.Peak * gain * Math.Sin(phase));
                phase += step;
                if (phase >= Math.Tau) phase -= Math.Tau;
            }
            samples.Slice(i * channels, channels).Fill(value);
        }
        return count;
    }
}
