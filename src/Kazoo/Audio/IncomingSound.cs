using Kazoo.Core;
using NAudio.FileFormats.Mp3;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Kazoo.Audio;

/// <summary>
/// An MP3 that is still on its way. It is decoded while it downloads, straight into a clip that can already play, so
/// listening starts after the first moment instead of after the whole file. The file is kept on disk as well.
/// </summary>
public sealed class IncomingSound
{
    private const int StartAfter = Clip.Rate * 3 / 2;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stop = new();
    private readonly string _path;
    private readonly Action<double> _progress;
    private int _filled;

    public Clip Clip { get; }
    /// <summary>Done once there is enough to start playing.</summary>
    public Task Ready => _ready.Task;
    /// <summary>The whole file, once it is complete.</summary>
    public Task<string> File { get; }
    /// <summary>Somebody wants the whole file, so it isn't given up when the listening stops.</summary>
    public bool Keep { get; set; }

    public IncomingSound(double seconds, string path, Func<CancellationToken, Task<HttpResponseMessage>> open, Action<double> progress)
    {
        Clip = new Clip { Data = new short[(int)((seconds + 0.5) * Clip.Rate) * 2] };
        _path = path;
        _progress = progress;
        File = Task.Run(() => Run(open));
        _ = File.ContinueWith(t =>
        {
            if (t.IsFaulted) _ready.TrySetException(t.Exception!.InnerExceptions);
            else if (t.IsCanceled) _ready.TrySetCanceled();
            else _ready.TrySetResult();
        }, TaskScheduler.Default);
    }

    public void Cancel() => _stop.Cancel();

    /// <summary>Where the sound begins and how loud it is, judged by what has arrived so far.</summary>
    public (int Start, double LevelDb) Opening()
    {
        int filled = Volatile.Read(ref _filled), start = 0;
        while (start < filled && Math.Abs((int)Clip.Data[start * 2]) < 120 && Math.Abs((int)Clip.Data[start * 2 + 1]) < 120) start++;
        return start >= filled ? (0, 0) : (start, Loudness.LevelingGain(Clip, start, filled));
    }

    private async Task<string> Run(Func<CancellationToken, Task<HttpResponseMessage>> open)
    {
        using var answer = await open(_stop.Token);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        bool decoded = false;
        try
        {
            using var body = await answer.Content.ReadAsStreamAsync(_stop.Token);
            using var file = System.IO.File.Create(_path);
            var source = new Incoming(body, file, answer.Content.Headers.ContentLength ?? 0, _progress, _stop.Token);
            try
            {
                Decode(source);
                decoded = true;
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or IOException or HttpRequestException or InvalidOperationException { Source: Incoming.TooBig }))
            {
                Log.Warn($"Playing while downloading didn't work: {ex.Message}");
            }
            source.Drain();
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            _stop.Token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("The download stopped halfway. Try again.", ex);
        }
        if (!decoded || _filled == 0)
        {
            var whole = Decoder.Decode(_path).Data;
            Array.Copy(whole, Clip.Data, Math.Min(whole.Length, Clip.Data.Length));
            Volatile.Write(ref _filled, Math.Min(whole.Length, Clip.Data.Length) / 2);
        }
        return _path;
    }

    private void Decode(Incoming source)
    {
        source.SkipTag();
        using var mp3 = new Mp3Source(source);
        ISampleProvider samples = mp3.ToSampleProvider();
        if (samples.WaveFormat.SampleRate != Clip.Rate) samples = new WdlResamplingSampleProvider(samples, Clip.Rate);
        int channels = samples.WaveFormat.Channels, at = 0, n;
        var buffer = new float[Clip.Rate / 10 * channels];
        while (at < Clip.Data.Length && (n = samples.Read(buffer, 0, buffer.Length)) > 0)
        {
            for (int i = 0; i + channels <= n && at < Clip.Data.Length; i += channels)
            {
                Clip.Data[at++] = Decoder.ToShort(buffer[i]);
                Clip.Data[at++] = Decoder.ToShort(buffer[i + channels - 1]);
            }
            Volatile.Write(ref _filled, at / 2);
            if (at / 2 >= StartAfter) _ready.TrySetResult();
        }
    }

    /// <summary>Turns MP3 frames into samples, one by one as they arrive.</summary>
    private sealed class Mp3Source : IWaveProvider, IDisposable
    {
        private readonly Stream _stream;
        private readonly DmoMp3FrameDecompressor _decoder;
        private readonly byte[] _samples = new byte[1 << 16];
        private Mp3Frame? _next;
        private int _from, _left;

        public Mp3Source(Stream stream)
        {
            _stream = stream;
            _next = Mp3Frame.LoadFromStream(stream) ?? throw new InvalidDataException("No MP3 in there");
            _decoder = new DmoMp3FrameDecompressor(new Mp3WaveFormat(_next.SampleRate, _next.ChannelMode == ChannelMode.Mono ? 1 : 2, _next.FrameLength, _next.BitRate));
        }

        public WaveFormat WaveFormat => _decoder.OutputFormat;

        public int Read(byte[] buffer, int offset, int count)
        {
            int done = 0;
            while (done < count)
            {
                if (_left == 0)
                {
                    if (_next == null) break;
                    _left = _decoder.DecompressFrame(_next, _samples, 0);
                    _from = 0;
                    _next = Mp3Frame.LoadFromStream(_stream);
                    continue;
                }
                int n = Math.Min(_left, count - done);
                Buffer.BlockCopy(_samples, _from, buffer, offset + done, n);
                _from += n;
                _left -= n;
                done += n;
            }
            return done;
        }

        public void Dispose() => _decoder.Dispose();
    }

    /// <summary>Reads from the network, writes everything to the file on the way and only ever returns less than asked for at the end.</summary>
    private sealed class Incoming : Stream
    {
        public const string TooBig = "TooBig";
        private const long MaxFile = 60L * 1024 * 1024;
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
        private readonly Stream _body, _file;
        private readonly long _length;
        private readonly Action<double> _progress;
        private readonly CancellationToken _stop;
        private readonly byte[] _buffer = new byte[1 << 14];
        private int _from, _left;
        private long _read, _given;
        private double _told;

        public Incoming(Stream body, Stream file, long length, Action<double> progress, CancellationToken stop)
        {
            (_body, _file, _length, _progress, _stop) = (body, file, length, progress, stop);
        }

        private bool Fill()
        {
            if (_left > 0) return true;
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(_stop);
            patience.CancelAfter(Patience);
            try { _left = _body.ReadAsync(_buffer, patience.Token).AsTask().GetAwaiter().GetResult(); }
            catch (OperationCanceledException) when (!_stop.IsCancellationRequested) { throw new IOException("Nothing came for a while"); }
            _from = 0;
            if (_left == 0) return false;
            _file.Write(_buffer, 0, _left);
            if ((_read += _left) > MaxFile) throw new InvalidOperationException("That file is far too big for a sound") { Source = TooBig };
            double p = _length > 0 ? Math.Min(1, (double)_read / _length) : 0;
            if (p - _told >= 0.01 || p >= 1) _progress(_told = p);
            return true;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int done = 0;
            while (done < count && Fill())
            {
                int n = Math.Min(_left, count - done);
                Buffer.BlockCopy(_buffer, _from, buffer, offset + done, n);
                _from += n;
                _left -= n;
                done += n;
            }
            _given += done;
            return done;
        }

        /// <summary>Titles and cover pictures come first in many files.</summary>
        public void SkipTag()
        {
            if (!Fill() || _left < 10 || !_buffer.AsSpan(_from).StartsWith("ID3"u8)) return;
            int size = 10 + ((_buffer[6] & 127) << 21 | (_buffer[7] & 127) << 14 | (_buffer[8] & 127) << 7 | _buffer[9] & 127);
            var skipped = new byte[4096];
            while (size > 0 && Read(skipped, 0, Math.Min(size, skipped.Length)) is > 0 and var n) size -= n;
        }

        public void Drain()
        {
            while (Fill()) _left = 0;
        }

        public override long Position { get => _given; set => throw new NotSupportedException(); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
