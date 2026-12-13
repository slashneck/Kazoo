namespace Kazoo.Audio;

/// <summary>Measures how loud a sound really is (ITU-R BS.1770, the LUFS scale) so every pad lands at the same level.</summary>
public static class Loudness
{
    public const double Target = -16;

    /// <summary>The gain in dB that brings this part of the clip to the target, kept within reason for very quiet files.</summary>
    public static double LevelingGain(Clip clip, int start, int end)
    {
        double lufs = Measure(clip, start, end);
        return double.IsFinite(lufs) ? Math.Round(Math.Clamp(Target - lufs, -24, 18), 1) : 0;
    }

    public static double Measure(Clip clip, int start, int end)
    {
        const int hop = Clip.Rate / 10, window = 4; // 400 ms blocks, 75 % overlap
        int frames = end - start;
        if (frames <= 0) return double.NegativeInfinity;
        var steps = new double[(frames + hop - 1) / hop];
        for (int ch = 0; ch < 2; ch++)
        {
            // K-weighting at 48 kHz: a high shelf, then a high pass
            double a1 = 0, a2 = 0, b1 = 0, b2 = 0;
            for (int i = 0; i < frames; i++)
            {
                double x = clip.Data[(start + i) * 2 + ch] / 32768.0;
                double w = x + 1.69065929318241 * a1 - 0.73248077421585 * a2;
                double y = 1.53512485958697 * w - 2.69169618940638 * a1 + 1.19839281085285 * a2;
                a2 = a1;
                a1 = w;
                double v = y + 1.99004745483398 * b1 - 0.99007225036621 * b2;
                double z = v - 2 * b1 + b2;
                b2 = b1;
                b1 = v;
                steps[i / hop] += z * z;
            }
        }
        // A sound shorter than one block is averaged over the time it lasts
        var blocks = new List<double>();
        for (int i = 0; i == 0 || i + window <= steps.Length; i++)
        {
            int n = Math.Min(window, steps.Length - i);
            double sum = 0;
            for (int k = 0; k < n; k++) sum += steps[i + k];
            blocks.Add(sum / Math.Min(n * hop, frames - i * hop));
        }
        static double Db(double power) => power <= 0 ? double.NegativeInfinity : -0.691 + 10 * Math.Log10(power);
        var loud = blocks.Where(b => Db(b) > -70).ToList();
        if (loud.Count == 0) return double.NegativeInfinity;
        double gate = Db(loud.Average()) - 10;
        return Db(loud.Where(b => Db(b) > gate).Average());
    }

    /// <summary>Where the sound starts and ends, without the silence many files have around them.</summary>
    public static (int Start, int End) FindSound(Clip clip)
    {
        const int threshold = 120; // about -49 dB
        bool Quiet(int f) => Math.Abs((int)clip.Data[f * 2]) < threshold && Math.Abs((int)clip.Data[f * 2 + 1]) < threshold;
        int first = 0, last = clip.Frames - 1;
        while (first < clip.Frames && Quiet(first)) first++;
        if (first >= clip.Frames) return (0, clip.Frames);
        while (last > first && Quiet(last)) last--;
        int start = Math.Max(0, first - Clip.Rate / 200), end = Math.Min(clip.Frames, last + Clip.Rate / 10);
        return end - start < 960 ? (0, clip.Frames) : (start, end);
    }

    /// <summary>The waveform as bars from 0 to 100, scaled so the loudest one is full height.</summary>
    public static int[] Peaks(Clip clip, int start, int end, int count)
    {
        var bars = new double[count];
        int frames = Math.Max(1, end - start);
        for (int b = 0; b < count; b++)
        {
            int from = start + (int)((long)frames * b / count), to = Math.Max(from + 1, start + (int)((long)frames * (b + 1) / count));
            double sum = 0, peak = 0;
            int n = 0;
            for (int i = from; i < to && i < clip.Frames; i++, n++)
            {
                double v = Math.Max(Math.Abs((int)clip.Data[i * 2]), Math.Abs((int)clip.Data[i * 2 + 1]));
                sum += v * v;
                peak = Math.Max(peak, v);
            }
            bars[b] = n == 0 ? 0 : Math.Sqrt(sum / n) * 0.7 + peak * 0.3;
        }
        double max = Math.Max(1, bars.Max());
        return bars.Select(b => (int)Math.Round(Math.Pow(b / max, 0.8) * 100)).ToArray();
    }
}
