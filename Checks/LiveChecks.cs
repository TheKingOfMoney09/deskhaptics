using DeskHaptics;

static class LiveChecks
{
    static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
    }

    public static void Run()
    {
        var target = new Endpoint("virtual-test-id", "USB bass shaker");
        var points = Enumerable.Range(50, 51).ToDictionary(hz => (85, hz), hz => hz == 89 ? .122 : hz == 100 ? .128 : .01);
        var profile = DeskProfile.FromPoints(target, -18, points);
        var row = profile.Rows.Single();
        Check(row.Volume == 85 && row.BodyHz == 89 && row.DetailHz == 100, "Calibrated carriers");
        try
        {
            new LiveRoute(LiveMode.Sound, target, target, profile, row).Validate();
            throw new Exception("Allowed capture feedback loop");
        }
        catch (InvalidOperationException) { }
        new LiveRoute(LiveMode.Controller, null, target, profile, row).Validate();
        var other = new Endpoint("second-test-id", target.Name);
        var basic = new LiveRoute(LiveMode.Sound, other, target);
        basic.Validate();
        Check(basic.Db == -24 && basic.Row == null, "Basic mode keeps output volume");
        new LiveRoute(LiveMode.Controller, null, other).Validate();
        foreach (var invalid in new[] {
            new LiveRoute(LiveMode.Sound, target, target),
            new LiveRoute(LiveMode.Controller, null, other, profile, row),
            new LiveRoute(LiveMode.Sound, other, target, profile),
            new LiveRoute(LiveMode.Sound, other, target, null, row)
        })
        {
            try { invalid.Validate(); throw new Exception("Allowed an ambiguous route or mismatched measurement"); }
            catch (InvalidOperationException) { }
        }
        var feed = new MotorFeed();
        feed.Update(255, 128, 200);
        Check(feed.Read(202) is { Large: 1, Small: > .5f and < .51f }, "Two motor decoding");
        Check(feed.Read(3200) == default, "Stale rumble expires");
        feed.Update(0, 0, 3300);
        Check(feed.Read(3301) == default, "Game sent stop");
        const int rate = 48000;
        float[] silence = new float[rate];
        float[] Wave(int hz) => Enumerable.Range(0, rate).Select(i => (float)(.025 * Math.Sin(Math.Tau * hz * i / rate))).ToArray();
        double Rms(float[] a) => Math.Sqrt(a.Skip(rate / 2).Average(x => x * x));
        double Amplitude(float[] a, int hz)
        {
            double u = 0, v = 0;
            for (int i = rate / 2; i < rate; i++)
            {
                double angle = Math.Tau * hz * i / rate;
                u += a[i] * Math.Sin(angle);
                v += a[i] * Math.Cos(angle);
            }
            return 4 * Math.Sqrt(u * u + v * v) / rate;
        }
        float[] Render(LiveMode mode, float[] input, MotorLevels levels, int boost = 15, int mix = 0)
        {
            var dsp = new HapticDsp(mode, rate, row, -18);
            float[] output = new float[rate];
            dsp.Process(input, output, 1, levels, 100, boost, mix);
            Check(output.All(x => float.IsFinite(x) && Math.Abs(x) <= dsp.Ceiling + 1e-7), "Measured peak limit");
            float[] tail = new float[rate];
            dsp.Process(silence, tail, 1, default, 100, boost, mix);
            Check(Math.Abs(tail[^1]) < 0.00001, "Release to silence");
            return output;
        }
        double bass = Rms(Render(LiveMode.Sound, Wave(65), default));
        foreach (var mode in new[] { LiveMode.Sound, LiveMode.Controller })
        {
            var dsp = new HapticDsp(mode, rate, null, LiveRoute.BasicDb);
            float[] output = new float[rate];
            dsp.Process(Wave(65), output, 1, new MotorLevels(1, 0), 100, 25, 100);
            Check(Amplitude(output, LiveRoute.BasicBodyHz) > .01, $"Basic preset drives {mode}");
            Check(output.Max(x => Math.Abs(x)) <= Math.Pow(10, -24 / 20d) + 1e-7, "Basic level cap");
        }
        double voice = Rms(Render(LiveMode.Sound, Wave(1000), default));
        Check(bass > voice * 100 && bass > 2 * Rms(Wave(65)), "Reject midrange and amplify bass");
        Check(bass > 4 * Rms(Render(LiveMode.Sound, Wave(65), default, 0)), "Bass gain control");
        Check(Amplitude(Render(LiveMode.Sound, Wave(60), default, 25, 100), 89) > .02, "Resonance mix");
        float[] large = Render(LiveMode.Controller, silence, new(1, 0));
        float[] small = Render(LiveMode.Controller, silence, new(0, 1));
        Check(Amplitude(large, 89) > .1 && Amplitude(large, 100) < .01, "Large motor pitch");
        Check(Amplitude(small, 100) > .1 && Amplitude(small, 89) < .01, "Small motor pitch");
        Check(Rms(large) > 2 * Rms(Render(LiveMode.Controller, silence, new(.3f, 0))), "Motor intensity tracking");
        Check(Rms(Render(LiveMode.Controller, Wave(80), default)) == 0, "Controller ignores desktop sound");
        Render(LiveMode.Controller, silence, new(1, 1));
        var queue = new BassQueue(44100, rate);
        queue.Push(Enumerable.Repeat(.25f, 441 * 2).ToArray(), 2);
        var resampled = new float[960];
        queue.Read(resampled);
        Check(resampled.Take(479).All(x => x == .25f) && resampled.Skip(481).All(x => x == 0), "Resample and silence underruns");
        var buffered = new BassQueue(rate, rate, prebufferMs: 16);
        float[] packet = Enumerable.Repeat(0.3f, 480).ToArray();
        float[] outputBlock = new float[480];
        buffered.Push(packet, 1);
        buffered.Read(outputBlock);
        Check(outputBlock.All(x => x == 0), "Wait for capture packets");
        buffered.Push(packet, 1);
        buffered.Read(outputBlock);
        Check(outputBlock.SequenceEqual(packet), "Release queued waveform");
        buffered.Clear();
        buffered.Read(outputBlock);
        Check(outputBlock.All(x => x == 0), "Drop stale data on capture discontinuity");
        Console.WriteLine("Live DSP, routing, peak, watchdog and motor checks passed.");
    }
}
