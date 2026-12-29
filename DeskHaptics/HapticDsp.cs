using NAudio.Dsp;

namespace DeskHaptics;

public enum LiveMode { Sound, Controller }

public readonly record struct MotorLevels(float Large, float Small);

// Each instance belongs to the audio worker. Input, filters and oscillator phases
// advance continuously across WASAPI packets, including gaps and silent buffers.
public sealed class HapticDsp
{
    readonly LiveMode mode;
    readonly BiQuadFilter highPass, lowPass1, lowPass2;
    readonly double step1, step2, response1, response2, ceiling;
    readonly double attack, release, smooth, dutyRate;
    double phase1, phase2, body, detail, strength, gain, blend, duty, bassPeak;
    public double InputPeak { get; private set; }
    public double OutputPeak { get; private set; }
    public double Ceiling => ceiling;

    public HapticDsp(LiveMode mode, int rate, ResponseRow? row, int db)
    {
        if (rate is < 8000 or > 384000 || db is < -60 or > Trial.DefaultDb || row?.Peak <= 0 ||
            (row == null && db > LiveRoute.BasicDb))
            throw new ArgumentOutOfRangeException(nameof(rate));
        this.mode = mode;
        ceiling = Math.Pow(10, db / 20d);
        highPass = BiQuadFilter.HighPassFilter(rate, 24, 0.7071f);
        lowPass1 = BiQuadFilter.LowPassFilter(rate, 110, 0.5412f);
        lowPass2 = BiQuadFilter.LowPassFilter(rate, 110, 1.3066f);
        step1 = Math.Tau * (row?.BodyHz ?? LiveRoute.BasicBodyHz) / rate;
        step2 = Math.Tau * (row?.DetailHz ?? LiveRoute.BasicDetailHz) / rate;
        // Attenuate the stronger motor to balance the measured response.
        double bodyResponse = row?.At(row.BodyHz) ?? 1;
        double detailResponse = row?.At(row.DetailHz) ?? 1;
        double weaker = Math.Min(bodyResponse, detailResponse);
        response1 = weaker > 0 ? weaker / bodyResponse : 1;
        response2 = weaker > 0 ? weaker / detailResponse : 1;
        attack = 1 - Math.Exp(-1.0 / (0.006 * rate));
        release = 1 - Math.Exp(-1.0 / ((mode == LiveMode.Sound ? 0.070 : 0.021) * rate));
        smooth = 1 - Math.Exp(-1.0 / (0.015 * rate));
        dutyRate = 1 - Math.Exp(-1.0 / (2 * rate));
    }

    public void ResetMeters() => InputPeak = OutputPeak = 0;

    public void Process(ReadOnlySpan<float> input, Span<float> output, int channels, MotorLevels motors,
        int intensity, int boostDb, int assist)
    {
        if (channels < 1 || input.Length * channels != output.Length) throw new ArgumentException("Invalid audio block.");
        // Gain refers to the incoming waveform before the calibrated peak limiter.
        double targetGain = Math.Pow(10, Math.Clamp(boostDb, 0, 30) / 20d) / ceiling;
        double targetStrength = Math.Clamp(intensity, 0, 100) / 100d;
        double targetBlend = Math.Clamp(assist, 0, 100) / 100d;
        double large = Math.Clamp(motors.Large, 0, 1), small = Math.Clamp(motors.Small, 0, 1);
        for (int i = 0; i < input.Length; i++)
        {
            gain += smooth * (targetGain - gain);
            strength += smooth * (targetStrength - strength);
            blend += smooth * (targetBlend - blend);
            double raw = 0;
            if (mode == LiveMode.Sound)
            {
                float mono = float.IsFinite(input[i]) ? Math.Clamp(input[i], -1, 1) : 0;
                double bass = lowPass2.Transform(lowPass1.Transform(highPass.Transform(mono)));
                // Follow the peak rather than clipping every cycle of a bass note.
                double envelope = Math.Abs(bass);
                bassPeak = Math.Max(envelope, bassPeak * (1 - release));
                double gate = Math.Clamp((bassPeak - 0.0004) / 0.0016, 0, 1);
                raw = bass * gain * gate / Math.Max(1, bassPeak * gain);
                large = Math.Abs(raw);
                small = 0;
            }
            InputPeak = Math.Max(InputPeak, Math.Max(large, small));
            body += (large > body ? attack : release) * (large - body);
            detail += (small > detail ? attack : release) * (small - detail);
            if (body < 1e-6) body = 0;
            if (detail < 1e-6) detail = 0;
            double carrier = Math.Sin(phase1) * body;
            double value = mode == LiveMode.Sound
                ? raw * (1 - blend) + carrier * blend
                : (carrier * response1 + Math.Sin(phase2) * detail * response2) / Math.Max(1, body + detail);
            phase1 += step1;
            phase2 += step2;
            if (phase1 >= Math.Tau) phase1 -= Math.Tau;
            if (phase2 >= Math.Tau) phase2 -= Math.Tau;
            value *= strength;
            duty += dutyRate * (value * value - duty);
            // Ease back on sustained strong output. Short impacts keep their headroom.
            double trim = duty > 0.18 ? Math.Sqrt(0.18 / duty) : 1;
            float sample = targetStrength == 0 ? 0 : (float)(ceiling * Math.Clamp(trim * value, -1, 1));
            OutputPeak = Math.Max(OutputPeak, Math.Abs(sample) / ceiling);
            output.Slice(i * channels, channels).Fill(sample);
        }
    }
}

// Bounded mono queue. Drop the oldest samples on source/output clock drift.
// Empty input means silence, never repeat a stale capture buffer.
public sealed class BassQueue(int inputRate, int outputRate, int prebufferMs = 0)
{
    readonly float[] queue = new float[inputRate / 18];
    readonly double ratio = (double)inputRate / outputRate;
    readonly int threshold = inputRate * prebufferMs / 1000;
    int head, count, waiting;
    bool primed;
    double offset;
    public void Clear() { head = count = waiting = 0; offset = 0; primed = false; }

    public void Push(ReadOnlySpan<float> interleaved, int channels)
    {
        for (int i = 0; i < interleaved.Length; i += channels)
        {
            float sum = 0;
            for (int channel = 0; channel < channels; channel++) sum += interleaved[i + channel];
            queue[(head + count) % queue.Length] = sum / channels;
            if (count < queue.Length) count++;
            else head = (head + 1) % queue.Length;
        }
    }

    public void Read(Span<float> mono)
    {
        // Capture and render have independent packet boundaries. Hold a short
        // reserve on startup to avoid inserting silence between incoming packets.
        if (!primed && count < threshold && waiting < threshold)
        {
            if (count > 0) waiting += (int)Math.Ceiling(mono.Length * ratio);
            mono.Clear();
            return;
        }
        primed = true;
        for (int i = 0; i < mono.Length; i++)
        {
            if (count == 0) { mono[i..].Clear(); Clear(); break; }
            float a = queue[head], b = count > 1 ? queue[(head + 1) % queue.Length] : a;
            mono[i] = a + (b - a) * (float)offset;
            offset += ratio;
            int advance = Math.Min(count, (int)offset);
            head = (head + advance) % queue.Length;
            count -= advance;
            offset -= advance;
        }
    }
}
