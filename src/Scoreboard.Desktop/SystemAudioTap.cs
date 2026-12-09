using System.Collections.Concurrent;
using System.IO;
using NAudio.Wave;

namespace Scoreboard.Desktop;

/// <summary>
/// Captures the Windows output mix once for the local channel headend and hands out 16-bit PCM.
/// A browser or VLC opens /audio/{id}.wav and hears what the operator's machine is playing, which
/// is the programme mix (clips, cameras and the venue's own sound). If no render device can be
/// opened, the feed stays a valid silent WAV instead of failing the video stream.
/// </summary>
public sealed class SystemAudioTap : IDisposable
{
    readonly ConcurrentQueue<byte[]> _chunks = new();
    readonly object _gate = new();
    WasapiLoopbackCapture? _capture;
    WaveFormat _format = new(48000, 16, 2);
    bool _convert;
    bool _running;
    int _clients;

    /// <summary>1 is the normal programme mix, 0 is talkback silence. Set by the talkback window.</summary>
    public static volatile float Duck = 1f;

    /// <summary>Scales the 16-bit samples in place, so the mix fades rather than clicking.</summary>
    static void DuckSamples(byte[] data)
    {
        var amount = Math.Clamp(Duck, 0f, 1f);
        for (var offset = 0; offset + 2 <= data.Length; offset += 2)
        {
            var sample = (short)(data[offset] | (data[offset + 1] << 8));
            var scaled = (short)(sample * amount);
            data[offset] = (byte)(scaled & 0xFF);
            data[offset + 1] = (byte)((scaled >> 8) & 0xFF);
        }
    }

    public int SampleRate => _format.SampleRate;
    public int Channels => _format.Channels;
    public int Clients => Volatile.Read(ref _clients);

    public void AddClient()
    {
        if (Interlocked.Increment(ref _clients) == 1) Start();
    }

    public void RemoveClient()
    {
        if (Interlocked.Decrement(ref _clients) <= 0)
        {
            Interlocked.Exchange(ref _clients, 0);
            Stop();
        }
    }

    void Start()
    {
        lock (_gate)
        {
            if (_running) return;
            _running = true;
            try
            {
                _capture = new WasapiLoopbackCapture();
                _format = _capture.WaveFormat;
                _convert = _format.Encoding == WaveFormatEncoding.IeeeFloat && _format.BitsPerSample == 32;
                _capture.DataAvailable += OnData;
                _capture.StartRecording();
            }
            catch
            {
                // No output device, or it is held exclusively. The WAV endpoint remains valid and
                // silent, so a player still gets a complete audio track beside the picture.
                _capture = null;
                _format = new WaveFormat(48000, 16, 2);
                _convert = false;
            }
        }
    }

    void OnData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0) return;
        byte[] data;
        if (_convert)
        {
            var samples = e.BytesRecorded / 4;
            data = new byte[samples * 2];
            for (var index = 0; index < samples; index++)
            {
                var value = Math.Clamp(BitConverter.ToSingle(e.Buffer, index * 4), -1f, 1f);
                var sample = (short)Math.Round(value * short.MaxValue);
                data[index * 2] = (byte)(sample & 0xFF);
                data[index * 2 + 1] = (byte)((sample >> 8) & 0xFF);
            }
        }
        else
        {
            // A 16-bit capture can be queued as-is. Other depths are rare for WASAPI loopback;
            // treat them as silence rather than sending malformed samples.
            if (_format.BitsPerSample != 16) return;
            data = new byte[e.BytesRecorded];
            Array.Copy(e.Buffer, data, e.BytesRecorded);
        }
        // Talkback bypasses the programme mix: while the operator holds the button the room
        // hears the microphone and the on-air mix is silent, and it is back the instant it ends.
        if (Duck < 0.999f) DuckSamples(data);
        _chunks.Enqueue(data);
        // Keep under a second of lead, so a clip that has already stopped cannot play on for long.
        while (_chunks.Count > 40) _chunks.TryDequeue(out _);
    }

    /// <summary>
    /// Hands the WAV client about 100 ms of sound at a time. A loopback device delivers 10 ms
    /// buffers, and writing each one on its own made a browser drop and repeat samples, which is
    /// heard as choppy sound. One hundred milliseconds of lead is enough to hide a late packet
    /// and far too small to be noticed against the picture.
    /// </summary>
    public async Task<byte[]> ReadAsync(CancellationToken token)
    {
        // Forty milliseconds is enough to stop the choppy gaps and short enough that the sound
        // stays in step with the picture.
        var wanted = Math.Max(2, SampleRate / 25 * Math.Max(1, Channels) * 2);
        var parts = new List<byte[]>();
        var total = 0;
        void Drain()
        {
            while (total < wanted && _chunks.TryDequeue(out var next))
            {
                if (next.Length == 0) continue;
                parts.Add(next);
                total += next.Length;
            }
        }
        Drain();
        for (var attempt = 0; attempt < 10 && total < wanted; attempt++)
        {
            await Task.Delay(10, token).ConfigureAwait(false);
            Drain();
        }
        if (total == 0) return new byte[wanted];
        if (parts.Count == 1) return parts[0];
        var buffer = new byte[total];
        var offset = 0;
        foreach (var part in parts)
        {
            Buffer.BlockCopy(part, 0, buffer, offset, part.Length);
            offset += part.Length;
        }
        return buffer;
    }

    public byte[] WavHeader()
    {
        var channels = Math.Max(1, Channels);
        var rate = Math.Max(8000, SampleRate);
        var blockAlign = channels * 2;
        using var memory = new MemoryStream(44);
        using var writer = new BinaryWriter(memory);
        writer.Write("RIFF"u8.ToArray());
        writer.Write(0x7FFFFFFF);
        writer.Write("WAVE"u8.ToArray());
        writer.Write("fmt "u8.ToArray());
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)channels);
        writer.Write(rate);
        writer.Write(rate * blockAlign);
        writer.Write((short)blockAlign);
        writer.Write((short)16);
        writer.Write("data"u8.ToArray());
        writer.Write(0x7FFFFFFF);
        return memory.ToArray();
    }

    void Stop()
    {
        lock (_gate)
        {
            _running = false;
            if (_capture is not null)
            {
                _capture.DataAvailable -= OnData;
                try { _capture.StopRecording(); } catch { }
                try { _capture.Dispose(); } catch { }
                _capture = null;
            }
            while (_chunks.TryDequeue(out _)) { }
        }
    }

    public void Dispose()
    {
        lock (_gate) { _running = false; }
        Stop();
    }
}
