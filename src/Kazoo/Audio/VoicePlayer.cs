namespace Kazoo.Audio;

/// <summary>What to play and how. Start and End are frames in the clip.</summary>
public sealed record PlaySpec(Clip Clip, int Start, int End, float Gain, double Speed, double FadeIn, double FadeOut, bool Loop);

/// <summary>
/// Plays one sound into one output. Each output has its own player because two sound cards never run at exactly the same
/// speed. Twists are applied here, live, so switching one on changes what is already playing.
/// </summary>
public sealed class VoicePlayer
{
    public static readonly string[] Twists = { "chipmunk", "slowed", "reverse", "underwater", "cave", "phone", "fried" };
    private const int ShortFade = 480; // 10 ms, enough to never click

    private readonly PlaySpec _spec;
    private readonly int _length;
    private readonly Biquad _low = new(), _low2 = new(), _high = new();
    private double _pos; // frames from the start of the trimmed part
    private int _delay, _age, _release = -1, _releaseLength = 1;
    private int _tail = -1; // frames left for the echo once the sound itself is over
    private string _twist = "";
    private Reverb? _reverb;
    private float _heldLeft, _heldRight;
    private int _heldFor;
    private double _wobble;

    public bool Finished { get; private set; }
    /// <summary>Keeps running without being heard, so it can be switched back on halfway through.</summary>
    public bool Muted { get; set; }
    public float Level { get; private set; }
    public double Progress => Math.Clamp(_pos / _length, 0, 1);
    /// <summary>How fast the sound runs right now, 1 = as recorded.</summary>
    public double Rate { get; private set; } = 1;

    public VoicePlayer(PlaySpec spec, string twist, int delayFrames)
    {
        _spec = spec;
        _length = Math.Max(1, spec.End - spec.Start);
        _delay = delayFrames;
        Rate = spec.Speed;
        SetTwist(twist);
    }

    public void SetTwist(string twist)
    {
        if (twist == _twist) return;
        _twist = twist;
        Rate = _spec.Speed * twist switch { "chipmunk" => 1.5, "slowed" => 0.78, _ => 1 };
        _low.Reset();
        _low2.Reset();
        _high.Reset();
        if (twist == "underwater")
        {
            _low.LowPass(520, 1.1);
            _low2.LowPass(700, 0.7);
        }
        else if (twist == "phone")
        {
            _high.HighPass(420, 0.9);
            _low.LowPass(2900, 0.9);
        }
        _reverb = twist switch { "cave" => new Reverb(0.86f, 0.55f), "slowed" => new Reverb(0.78f, 0.35f), _ => null };
    }

    /// <param name="seconds">Length of the fade out. 0 is the shortest one that doesn't click.</param>
    public void Stop(double seconds = 0)
    {
        if (_release >= 0) return;
        _release = _releaseLength = Math.Max(ShortFade, (int)(seconds * Clip.Rate));
        if (_delay > 0) Finished = true; // never got to be heard
    }

    /// <summary>Adds this sound to the buffer (interleaved stereo).</summary>
    public void Mix(float[] buffer, int offset, int frames)
    {
        if (Finished) return;
        double fadeIn = _spec.FadeIn * Clip.Rate, fadeOut = Math.Max(ShortFade / 4, _spec.FadeOut * Clip.Rate);
        float peak = 0;
        for (int i = 0; i < frames; i++)
        {
            if (_delay > 0)
            {
                _delay--;
                continue;
            }
            if (_tail < 0 && _pos >= _length)
            {
                if (_spec.Loop && _release < 0) _pos -= _length;
                else if (_reverb != null) _tail = Clip.Rate * 2;
                else
                {
                    Finished = true;
                    break;
                }
            }

            float l = 0, r = 0;
            if (_tail < 0)
            {
                double at = _twist == "reverse" ? _length - 1 - _pos : _pos;
                if (_twist == "underwater")
                {
                    _wobble += 2 * Math.PI * 3.1 / Clip.Rate;
                    at += Math.Sin(_wobble) * 26;
                }
                Sample(at, out l, out r);
                double gain = _spec.Gain, left = (_length - _pos) / Rate;
                if (_age < fadeIn) gain *= _age / fadeIn;
                if (left < fadeOut && !_spec.Loop) gain *= left / fadeOut;
                l *= (float)gain;
                r *= (float)gain;
                _pos += Rate;
                _age++;
            }
            else if (--_tail <= 0)
            {
                Finished = true;
                break;
            }

            Color(ref l, ref r);
            if (_release >= 0)
            {
                if (_release-- == 0)
                {
                    Finished = true;
                    break;
                }
                float fade = (_release + 1) / (float)_releaseLength;
                l *= fade;
                r *= fade;
            }
            if (!Muted)
            {
                buffer[offset + i * 2] += l;
                buffer[offset + i * 2 + 1] += r;
            }
            peak = Math.Max(peak, Math.Max(Math.Abs(l), Math.Abs(r)));
        }
        Level = Finished ? 0 : Math.Max(peak, Level * 0.8f);
    }

    private void Sample(double at, out float l, out float r)
    {
        var data = _spec.Clip.Data;
        at = Math.Clamp(at, 0, _length - 1);
        int i = (int)at, start = _spec.Start;
        float t = (float)(at - i);
        int b = (start + i) * 2;
        if (t == 0)
        {
            l = data[b] / 32768f;
            r = data[b + 1] / 32768f;
            return;
        }
        int a = (start + Math.Max(0, i - 1)) * 2, c = (start + Math.Min(_length - 1, i + 1)) * 2, d = (start + Math.Min(_length - 1, i + 2)) * 2;
        l = Cubic(data[a], data[b], data[c], data[d], t) / 32768f;
        r = Cubic(data[a + 1], data[b + 1], data[c + 1], data[d + 1], t) / 32768f;
    }

    internal static float Cubic(float a, float b, float c, float d, float t) =>
        b + 0.5f * t * (c - a + t * (2 * a - 5 * b + 4 * c - d + t * (3 * (b - c) + d - a)));

    private void Color(ref float l, ref float r)
    {
        switch (_twist)
        {
            case "underwater":
                _low.Run(ref l, ref r);
                _low2.Run(ref l, ref r);
                l *= 1.5f;
                r *= 1.5f;
                break;
            case "phone":
                _high.Run(ref l, ref r);
                _low.Run(ref l, ref r);
                l = MathF.Tanh(l * 3.2f) * 0.55f;
                r = MathF.Tanh(r * 3.2f) * 0.55f;
                break;
            case "fried":
                if (_heldFor-- <= 0) // fewer samples per second, fewer steps, far too much gain
                {
                    _heldFor = 5;
                    _heldLeft = l;
                    _heldRight = r;
                }
                l = MathF.Round(MathF.Tanh(_heldLeft * 14f) * 24f) / 24f * 0.5f;
                r = MathF.Round(MathF.Tanh(_heldRight * 14f) * 24f) / 24f * 0.5f;
                break;
            case "cave" or "slowed":
                _reverb?.Run(ref l, ref r);
                break;
        }
    }
}

/// <summary>Second order filter, stereo.</summary>
internal sealed class Biquad
{
    private float _b0 = 1, _b1, _b2, _a1, _a2, _l1, _l2, _r1, _r2;

    public void LowPass(double hz, double q) => Set(hz, q, false);
    public void HighPass(double hz, double q) => Set(hz, q, true);
    public void Reset() => _l1 = _l2 = _r1 = _r2 = 0;

    private void Set(double hz, double q, bool high)
    {
        double w = 2 * Math.PI * hz / Clip.Rate, cos = Math.Cos(w), alpha = Math.Sin(w) / (2 * q), a0 = 1 + alpha;
        double b0 = high ? (1 + cos) / 2 : (1 - cos) / 2, b1 = high ? -(1 + cos) : 1 - cos;
        _b0 = _b2 = (float)(b0 / a0);
        _b1 = (float)(b1 / a0);
        _a1 = (float)(-2 * cos / a0);
        _a2 = (float)((1 - alpha) / a0);
    }

    public void Run(ref float l, ref float r)
    {
        float x = l, y = _b0 * x + _l1;
        _l1 = _b1 * x - _a1 * y + _l2;
        _l2 = _b2 * x - _a2 * y;
        l = y;
        x = r;
        y = _b0 * x + _r1;
        _r1 = _b1 * x - _a1 * y + _r2;
        _r2 = _b2 * x - _a2 * y;
        r = y;
    }
}

/// <summary>A room: eight damped combs and four all-passes per side, after Schroeder and Moorer.</summary>
internal sealed class Reverb
{
    private static readonly int[] Combs = { 1215, 1293, 1390, 1476, 1548, 1623, 1695, 1760 }, Passes = { 605, 480, 371, 245 };
    private readonly float[][] _comb = new float[16][], _pass = new float[8][];
    private readonly int[] _combAt = new int[16], _passAt = new int[8];
    private readonly float[] _damp = new float[16];
    private readonly float _feedback, _wet;

    public Reverb(float feedback, float wet)
    {
        _feedback = feedback;
        _wet = wet;
        for (int i = 0; i < 16; i++) _comb[i] = new float[Combs[i % 8] + i / 8 * 25];
        for (int i = 0; i < 8; i++) _pass[i] = new float[Passes[i % 4] + i / 4 * 25];
    }

    public void Run(ref float l, ref float r)
    {
        float input = (l + r) * 0.06f;
        l = l * (1 - _wet * 0.5f) + Side(input, 0) * _wet;
        r = r * (1 - _wet * 0.5f) + Side(input, 1) * _wet;
    }

    private float Side(float input, int side)
    {
        float sum = 0;
        for (int i = side * 8; i < side * 8 + 8; i++)
        {
            var line = _comb[i];
            float y = line[_combAt[i]];
            _damp[i] = y * 0.75f + _damp[i] * 0.25f;
            line[_combAt[i]] = input + _damp[i] * _feedback;
            if (++_combAt[i] >= line.Length) _combAt[i] = 0;
            sum += y;
        }
        for (int i = side * 4; i < side * 4 + 4; i++)
        {
            var line = _pass[i];
            float y = line[_passAt[i]];
            line[_passAt[i]] = sum + y * 0.5f;
            if (++_passAt[i] >= line.Length) _passAt[i] = 0;
            sum = y - sum;
        }
        return sum;
    }
}

/// <summary>Keeps the mix below full scale however many sounds pile up. Turns down at once and comes back slowly.</summary>
internal sealed class Limiter
{
    private const float Ceiling = 0.96f;
    private float _gain = 1;

    public void Run(float[] buffer, int offset, int count)
    {
        for (int i = offset; i < offset + count; i += 2)
        {
            float peak = Math.Max(Math.Abs(buffer[i]), Math.Abs(buffer[i + 1]));
            float need = peak > Ceiling ? Ceiling / peak : 1;
            _gain = need < _gain ? need : _gain + (need - _gain) * 0.0002f;
            buffer[i] *= _gain;
            buffer[i + 1] *= _gain;
        }
    }
}
