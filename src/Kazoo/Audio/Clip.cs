using Concentus;
using Kazoo.Core;
using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Kazoo.Audio;

/// <summary>A decoded sound: 48 kHz stereo, 16 bit, interleaved. Kept in memory so a press is heard right away.</summary>
public sealed class Clip
{
    public const int Rate = 48000;
    public const int MaxSeconds = 600;
    public required short[] Data { get; init; }
    public int Frames => Data.Length / 2;
}

public static class Decoder
{
    private const string TooLong = "Sounds can be up to 10 minutes long";

    public static Clip Decode(string path)
    {
        try
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".ogg" or ".oga" or ".opus") return IsOpus(path) ? DecodeOpus(path) : DecodeWith(() => new VorbisWaveReader(path));
            if (ext == ".wav")
            {
                // Windows' own decoder takes over for WAVs with something unusual inside
                try { return DecodeWith(() => new WaveFileReader(path)); }
                catch (Exception ex) when (ex is not InvalidOperationException { Message: TooLong }) { }
            }
            return DecodeWith(() => new MediaFoundationReader(path));
        }
        catch (Exception ex) when (ex is not InvalidOperationException { Message: TooLong })
        {
            throw new InvalidOperationException("That file can't be read. It may be damaged or have no sound in it.", ex);
        }
    }

    private static Clip DecodeWith(Func<WaveStream> open)
    {
        using var reader = open();
        return ReadAll(reader.ToSampleProvider());
    }

    private static Clip ReadAll(ISampleProvider source)
    {
        int channels = source.WaveFormat.Channels;
        if (source.WaveFormat.SampleRate != Clip.Rate) source = new WdlResamplingSampleProvider(source, Clip.Rate);
        var buffer = new float[Clip.Rate / 4 * channels];
        var data = new short[Clip.Rate * 2 * 4];
        int length = 0, n;
        while ((n = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            int frames = n / channels;
            if (length + frames * 2 > Clip.Rate * 2 * Clip.MaxSeconds) throw new InvalidOperationException(TooLong);
            if (length + frames * 2 > data.Length) Array.Resize(ref data, data.Length * 2);
            for (int i = 0; i < frames; i++)
            {
                float l = buffer[i * channels], r = channels > 1 ? buffer[i * channels + 1] : l;
                for (int c = 2; c < channels; c++) // surround: fold the remaining channels into both sides
                {
                    float x = buffer[i * channels + c] * 0.5f;
                    l += x;
                    r += x;
                }
                data[length++] = ToShort(l);
                data[length++] = ToShort(r);
            }
        }
        Array.Resize(ref data, length);
        return new Clip { Data = data };
    }

    public static short ToShort(float v) => (short)(Math.Clamp(v, -1f, 1f) * 32767f);

    private static bool IsOpus(string path)
    {
        using var file = File.OpenRead(path);
        var head = new byte[64];
        int n = file.Read(head, 0, head.Length);
        return System.Text.Encoding.ASCII.GetString(head, 0, n).Contains("OpusHead");
    }

    private static Clip DecodeOpus(string path)
    {
        var decoder = OpusCodecFactory.CreateDecoder(Clip.Rate, 2);
        var data = new List<short>(Clip.Rate * 8);
        var frame = new short[5760 * 2]; // 120 ms, the longest packet there is
        int skip = 0;
        foreach (var packet in OggPackets(path))
        {
            if (packet.AsSpan().StartsWith("OpusHead"u8))
            {
                if (packet.Length >= 12) skip = BitConverter.ToUInt16(packet, 10) * 2; // the encoder's run-up
                continue;
            }
            if (packet.Length == 0 || packet.AsSpan().StartsWith("OpusTags"u8)) continue;
            int samples = decoder.Decode(packet, frame, 5760, false) * 2;
            int drop = Math.Min(skip, samples);
            skip -= drop;
            data.AddRange(new ArraySegment<short>(frame, drop, samples - drop));
            if (data.Count > Clip.Rate * 2 * Clip.MaxSeconds) throw new InvalidOperationException(TooLong);
        }
        if (data.Count == 0) throw new InvalidDataException("No sound in this file");
        return new Clip { Data = data.ToArray() };
    }

    /// <summary>Ogg cuts packets into pieces of up to 255 bytes and packs those into pages. This puts them together again.</summary>
    private static IEnumerable<byte[]> OggPackets(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        var packet = new MemoryStream();
        while (true)
        {
            var header = reader.ReadBytes(27);
            if (header.Length < 27 || !header.AsSpan().StartsWith("OggS"u8)) yield break;
            foreach (byte size in reader.ReadBytes(header[26]))
            {
                packet.Write(reader.ReadBytes(size));
                if (size == 255) continue; // goes on in the next piece
                yield return packet.ToArray();
                packet.SetLength(0);
            }
        }
    }

    public static void SaveWav(string path, short[] data)
    {
        using var writer = new WaveFileWriter(path, new WaveFormat(Clip.Rate, 16, 2));
        writer.WriteSamples(data, 0, data.Length);
    }
}

/// <summary>Keeps decoded sounds in memory. The ones unused for longest go first once they take more than 400 MB.</summary>
public static class ClipCache
{
    private const long MaxBytes = 400L * 1024 * 1024;
    private static readonly Dictionary<string, (Lazy<Clip> Clip, long Used)> Clips = new(StringComparer.OrdinalIgnoreCase);
    private static long _tick;

    public static Clip Get(string file)
    {
        Lazy<Clip> lazy;
        lock (Clips)
        {
            lazy = Clips.TryGetValue(file, out var entry)
                ? entry.Clip
                : new Lazy<Clip>(() => Decoder.Decode(Path.Combine(AppPaths.SoundsDir, Path.GetFileName(file))));
            Clips[file] = (lazy, ++_tick);
        }
        try
        {
            bool fresh = !lazy.IsValueCreated;
            var clip = lazy.Value;
            if (fresh) Trim(file);
            return clip;
        }
        catch
        {
            lock (Clips) Clips.Remove(file); // the next try reads the file again
            throw;
        }
    }

    private static void Trim(string keep)
    {
        lock (Clips)
        {
            var loaded = Clips.Where(c => c.Value.Clip.IsValueCreated).OrderBy(c => c.Value.Used).ToList();
            long total = loaded.Sum(c => c.Value.Clip.Value.Data.Length * 2L);
            foreach (var (file, entry) in loaded)
            {
                if (total <= MaxBytes) return;
                if (file == keep) continue;
                total -= entry.Clip.Value.Data.Length * 2L;
                Clips.Remove(file);
            }
        }
    }

    /// <summary>Decodes sounds in the background until the memory is well used, so the order matters.</summary>
    public static Task Preload(IEnumerable<(string File, double Duration)> files) => Task.Run(() =>
    {
        double seconds = 0;
        foreach (var (file, duration) in files)
        {
            if ((seconds += duration) > MaxBytes / (Clip.Rate * 4.0) * 0.8) return;
            try { Get(file); } catch { }
        }
    });
}
