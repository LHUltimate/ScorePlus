using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Scoreboard.Desktop;

/// <summary>
/// One metering snapshot: both channels' fast peak, RMS, slow peak hold and a clip latch.
/// Levels are linear 0–1; <see cref="SoundLevelMeter.Decibels"/> turns them into dBFS.
/// </summary>
public readonly record struct SoundMeterReading(
    double PeakLeft,
    double PeakRight,
    double RmsLeft,
    double RmsRight,
    double HoldLeft,
    double HoldRight,
    bool ClipLeft,
    bool ClipRight)
{
    public static SoundMeterReading Silent => new(0, 0, 0, 0, 0, 0, false, false);

    /// <summary>The louder of the two channels, for callers that still want a single number.</summary>
    public double LoudestPeak => Math.Max(PeakLeft, PeakRight);

    public double LoudestRms => Math.Max(RmsLeft, RmsRight);

    public double MaxDecibels => SoundLevelMeter.Decibels(LoudestPeak);

    public bool Clipped => ClipLeft || ClipRight;

    public static SoundMeterReading Combine(SoundMeterReading a, SoundMeterReading b) => new(
        Math.Max(a.PeakLeft, b.PeakLeft),
        Math.Max(a.PeakRight, b.PeakRight),
        Math.Max(a.RmsLeft, b.RmsLeft),
        Math.Max(a.RmsRight, b.RmsRight),
        Math.Max(a.HoldLeft, b.HoldLeft),
        Math.Max(a.HoldRight, b.HoldRight),
        a.ClipLeft || b.ClipLeft,
        a.ClipRight || b.ClipRight);
}

/// <summary>
/// A peak, RMS and hold meter for what this machine is actually sending to its speakers. It listens
/// to the default output with WASAPI loopback rather than to any one clip, so it reads a live camera
/// mix, a replay or a routed ad exactly as the room hears them, and it keeps reading while nothing
/// plays — silence is information too. One capture is shared by every window, since the machine has
/// one output.
/// </summary>
public static class SoundLevelMeter
{
    static readonly object Gate = new();
    static readonly SoundMeterBuffer DefaultMeter = new();
    static WasapiLoopbackCapture? _capture;
    static bool _floats = true;
    static int _channels = 2;

    static SoundLevelMeter()
    {
        try
        {
            _capture = new WasapiLoopbackCapture();
            _floats = _capture.WaveFormat.BitsPerSample == 32;
            _channels = Math.Max(1, _capture.WaveFormat.Channels);
            _capture.DataAvailable += OnData;
            _capture.StartRecording();
            Available = true;
        }
        catch
        {
            // No sound card, a busy device, an unusual service account: the meter simply reads zero.
            try { _capture?.Dispose(); } catch { }
            _capture = null;
            Available = false;
        }
    }

    /// <summary>False when the machine has no output to listen to; the meter then stays dark.</summary>
    public static bool Available { get; }

    /// <summary>
    /// Answers "is any of this show's audio actually on air?". The show installs it once, and it is
    /// asked on every read, so a speaker switched off silences the bar immediately instead of leaving
    /// it dancing to whatever else the machine happens to be playing. Null keeps the old behaviour.
    /// </summary>
    public static Func<bool>? AudibleGate { get; set; }

    /// <summary>True while the gate says nothing the show plays is reaching a speaker.</summary>
    public static bool Suppressed => AudibleGate?.Invoke() == false;

    static void OnData(object? sender, WaveInEventArgs e)
        => DefaultMeter.Add(e.Buffer, e.BytesRecorded, _floats, _channels);

    /// <summary>
    /// The single loudest peak, 0–1, for older callers. Keeps the fast-rise slow-fall shape so the
    /// bar is readable instead of strobing.
    /// </summary>
    public static double Read() => ReadMetering().LoudestPeak;

    /// <summary>The full stereo peak, RMS, hold and clip reading for the default output.</summary>
    public static SoundMeterReading ReadMetering() => DefaultMeter.Read(Suppressed);

    /// <summary>The level in dBFS, which is what an operator reads: 0 dB is full scale.</summary>
    public static double Decibels(double level) => level <= 0 ? double.NegativeInfinity : 20 * Math.Log10(level);

    /// <summary>Formats a linear level as a short dBFS label, using −∞ below the noise floor.</summary>
    public static string FormatDecibels(double level, int decimals = 1)
    {
        if (level <= 0.0005) return "−∞";
        var db = Decibels(level);
        return db.ToString(decimals <= 0 ? "0" : "0." + new string('0', decimals), System.Globalization.CultureInfo.InvariantCulture);
    }

    // Every speaker bus on a second sound card has its own level, so the dock can show a bar beside
    // each one instead of one blurry number for the whole machine. Captures are made on demand and
    // kept, because opening a loopback stream is far too slow to do per frame.
    static readonly Dictionary<string, DeviceMeter> DeviceMeters = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The level coming out of one named speaker. A device that refuses a loopback capture reads
    /// zero rather than falling back to the machine's default mix: the fallback made every bus show
    /// the same level, so speakers that were switched off appeared to be playing.
    /// </summary>
    public static double ReadDevice(string? deviceId) => ReadDeviceMetering(deviceId).LoudestPeak;

    /// <summary>The stereo reading coming out of one named speaker, or the default output when blank.</summary>
    public static SoundMeterReading ReadDeviceMetering(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return ReadMetering();
        DeviceMeter? meter;
        lock (Gate)
        {
            if (!DeviceMeters.TryGetValue(deviceId, out meter))
            {
                meter = new DeviceMeter(deviceId);
                DeviceMeters[deviceId] = meter;
            }
        }
        return meter.Available ? meter.ReadMetering() : SoundMeterReading.Silent;
    }

    /// <summary>
    /// The devices the show is using. The media session installs this once, so the meter above the
    /// program preview can read every speaker bus as one master mix without a window passing the
    /// list in by hand.
    /// </summary>
    public static Func<IEnumerable<string?>>? MasterDevices { get; set; }

    /// <summary>The master mix: the loudest of the machine's output and every bus the show names.</summary>
    public static double ReadMaster() => ReadMaster(MasterDevices?.Invoke() ?? []);

    /// <summary>The master level as one number.</summary>
    public static double ReadMaster(IEnumerable<string?> deviceIds) => ReadMasterMetering(deviceIds).LoudestPeak;

    /// <summary>
    /// The full master mix: the loudest peak, RMS, hold and clip per channel across the machine's
    /// own output and every speaker bus the show names.
    /// </summary>
    public static SoundMeterReading ReadMasterMetering() => ReadMasterMetering(MasterDevices?.Invoke() ?? []);

    public static SoundMeterReading ReadMasterMetering(IEnumerable<string?> deviceIds)
    {
        var combined = ReadMetering();
        foreach (var id in (deviceIds ?? []).Where(id => !string.IsNullOrWhiteSpace(id))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
            combined = SoundMeterReading.Combine(combined, ReadDeviceMetering(id));
        return combined;
    }

    /// <summary>One speaker's own loopback meter, with the same stereo peak/RMS/hold shape.</summary>
    sealed class DeviceMeter
    {
        readonly SoundMeterBuffer _meter = new();
        readonly bool _floats = true;
        readonly int _channels = 2;
        WasapiLoopbackCapture? _capture;

        public DeviceMeter(string deviceId)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                var device = enumerator.GetDevice(deviceId);
                if (device is null) return;
                _capture = new WasapiLoopbackCapture(device);
                _floats = _capture.WaveFormat.BitsPerSample == 32;
                _channels = Math.Max(1, _capture.WaveFormat.Channels);
                _capture.DataAvailable += OnData;
                _capture.StartRecording();
                Available = true;
            }
            catch
            {
                try { _capture?.Dispose(); } catch { }
                _capture = null;
                Available = false;
            }
        }

        public bool Available { get; }

        void OnData(object? sender, WaveInEventArgs e)
            => _meter.Add(e.Buffer, e.BytesRecorded, _floats, _channels);

        public SoundMeterReading ReadMetering() => _meter.Read(Suppressed);
    }
}

/// <summary>
/// Thread-safe sample accumulator shared by the output loopbacks and the microphone feeds. It keeps
/// per-channel raw peaks and sum-of-squares since the last read, then applies a fast rise and slow
/// fall to peak and RMS, a slower peak hold and a short clip latch on read.
/// </summary>
internal sealed class SoundMeterBuffer
{
    readonly object _gate = new();
    float _rawPeakLeft, _rawPeakRight;
    double _sumSquaresLeft, _sumSquaresRight;
    long _frames;
    double _peakLeft, _peakRight, _rmsLeft, _rmsRight, _holdLeft, _holdRight;
    DateTime _last = DateTime.UtcNow;
    DateTime _clipLeftUntil = DateTime.MinValue, _clipRightUntil = DateTime.MinValue;

    public void Add(byte[] buffer, int bytes, bool floats, int channels)
    {
        if (buffer is null || bytes <= 0) return;
        channels = Math.Max(1, channels);
        var sampleBytes = floats ? 4 : 2;
        var frameBytes = sampleBytes * channels;
        if (bytes < frameBytes) return;
        var peakLeft = 0f;
        var peakRight = 0f;
        double sumLeft = 0, sumRight = 0;
        long frames = 0;
        for (var offset = 0; offset + frameBytes <= bytes; offset += frameBytes)
        {
            var left = ReadSample(buffer, offset, floats);
            var right = channels > 1 ? ReadSample(buffer, offset + sampleBytes, floats) : left;
            if (!float.IsFinite(left)) left = 0;
            if (!float.IsFinite(right)) right = 0;
            left = Math.Clamp(left, -1f, 1f);
            right = Math.Clamp(right, -1f, 1f);
            var absLeft = Math.Abs(left);
            var absRight = Math.Abs(right);
            if (absLeft > peakLeft) peakLeft = absLeft;
            if (absRight > peakRight) peakRight = absRight;
            sumLeft += left * (double)left;
            sumRight += right * (double)right;
            frames++;
        }
        if (frames == 0) return;
        var now = DateTime.UtcNow;
        lock (_gate)
        {
            if (peakLeft > _rawPeakLeft) _rawPeakLeft = peakLeft;
            if (peakRight > _rawPeakRight) _rawPeakRight = peakRight;
            _sumSquaresLeft += sumLeft;
            _sumSquaresRight += sumRight;
            _frames += frames;
            if (peakLeft >= 0.999f) _clipLeftUntil = now.AddSeconds(1.5);
            if (peakRight >= 0.999f) _clipRightUntil = now.AddSeconds(1.5);
        }
    }

    static float ReadSample(byte[] buffer, int offset, bool floats) => floats
        ? BitConverter.ToSingle(buffer, offset)
        : BitConverter.ToInt16(buffer, offset) / 32768f;

    public SoundMeterReading Read(bool suppressed, double peakDecaySeconds = 0.55,
        double rmsDecaySeconds = 0.65, double holdDecaySeconds = 1.6)
    {
        lock (_gate)
        {
            if (suppressed)
            {
                ResetLocked();
                return SoundMeterReading.Silent;
            }
            var now = DateTime.UtcNow;
            var seconds = Math.Clamp((now - _last).TotalSeconds, 0, 1);
            _last = now;
            var peakDecay = Math.Pow(0.10, seconds / Math.Max(0.05, peakDecaySeconds));
            var rmsDecay = Math.Pow(0.10, seconds / Math.Max(0.05, rmsDecaySeconds));
            var holdDecay = Math.Pow(0.10, seconds / Math.Max(0.05, holdDecaySeconds));

            var peakLeft = Math.Min(1, Math.Max(_rawPeakLeft, _peakLeft * peakDecay));
            var peakRight = Math.Min(1, Math.Max(_rawPeakRight, _peakRight * peakDecay));
            var heldRmsLeft = _frames > 0 ? Math.Sqrt(_sumSquaresLeft / _frames) : 0;
            var heldRmsRight = _frames > 0 ? Math.Sqrt(_sumSquaresRight / _frames) : 0;
            var rmsLeft = Math.Min(1, Math.Max(heldRmsLeft, _rmsLeft * rmsDecay));
            var rmsRight = Math.Min(1, Math.Max(heldRmsRight, _rmsRight * rmsDecay));
            _rawPeakLeft = _rawPeakRight = 0;
            _sumSquaresLeft = _sumSquaresRight = 0;
            _frames = 0;
            if (peakLeft < 0.002) peakLeft = 0;
            if (peakRight < 0.002) peakRight = 0;
            if (rmsLeft < 0.0005) rmsLeft = 0;
            if (rmsRight < 0.0005) rmsRight = 0;
            _peakLeft = peakLeft;
            _peakRight = peakRight;
            _rmsLeft = rmsLeft;
            _rmsRight = rmsRight;
            _holdLeft = Math.Max(peakLeft, _holdLeft * holdDecay);
            _holdRight = Math.Max(peakRight, _holdRight * holdDecay);
            if (_holdLeft < 0.002) _holdLeft = 0;
            if (_holdRight < 0.002) _holdRight = 0;

            var clipLeft = now < _clipLeftUntil;
            var clipRight = now < _clipRightUntil;
            if (!clipLeft) _clipLeftUntil = DateTime.MinValue;
            if (!clipRight) _clipRightUntil = DateTime.MinValue;
            return new SoundMeterReading(peakLeft, peakRight, rmsLeft, rmsRight,
                _holdLeft, _holdRight, clipLeft, clipRight);
        }
    }

    public void Reset()
    {
        lock (_gate) ResetLocked();
    }

    void ResetLocked()
    {
        _rawPeakLeft = _rawPeakRight = 0;
        _sumSquaresLeft = _sumSquaresRight = 0;
        _frames = 0;
        _peakLeft = _peakRight = _rmsLeft = _rmsRight = _holdLeft = _holdRight = 0;
        _clipLeftUntil = _clipRightUntil = DateTime.MinValue;
        _last = DateTime.UtcNow;
    }
}
