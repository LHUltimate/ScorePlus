using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Scoreboard.Desktop;

/// <summary>
/// Direct USB HID control of an Elgato Stream Deck panel with no vendor SDK or driver. Every
/// connected Stream Deck is found through Windows SetupAPI and opened with CreateFile; key
/// presses come back from HID input reports as learnable controls, and each key's LED label is
/// drawn as text onto the key's LCD image and uploaded through the model's own protocol.
/// <para>
/// Supported models: Original (2017), Original V2 / MK.2, Mini, XL, Plus and Neo. Label upload is
/// 24-bit BMP on the Original and Mini and baseline JPEG on the main-protocol models. Hardware
/// image orientation differs per model and is applied before upload.
/// </para>
/// <para>
/// Stream Deck Plus also reports its four dials and the touch strip: dial turns arrive on input
/// report command 0x03 (subtype 0x01, one signed tick count per dial) and dial presses on subtype
/// 0x00 (0 released, 1 pressed); touch strip taps, long presses and drags arrive on command 0x02
/// with the touch point in the 800x100 strip image. The strip is drawn with output report command
/// 0x0c (16-byte header, 1008-byte chunks), one label per 200 px zone.
/// </para>
/// Never throws out of Discover, SetKeyLabel, SetStripLabels or Dispose; a missing or unplugged
/// panel simply stops working quietly. Stream Deck hardware has not been tested on real devices;
/// the Plus dials, touch strip events and strip drawing are untested as well.
/// </summary>
public sealed class StreamDeckHid : IDisposable
{
    public const ushort VendorId = 0x0FD9;

    // Stream Deck Plus touch strip: 800x100 pixels, drawn as four 200 px zones.
    const int StripWidth = 800;
    const int StripHeight = 100;
    const int StripZones = 4;

    enum DeckFamily
    {
        /// <summary>2017 Original: 8191/8192-byte reports, BMP in two halves, mirrored row keys, 15 keys.</summary>
        Original,
        /// <summary>Mini family: 1024-byte reports, 16-byte header, BMP, key index + 1, 6 keys.</summary>
        Mini,
        /// <summary>V2 / MK.2 / XL / Plus / Neo: 1024-byte reports, 8-byte header, JPEG key image.</summary>
        Main
    }

    enum ImageEncoding { Bmp, Jpeg }

    sealed record ModelInfo(string Name, ushort ProductId, int KeyCount, int Columns, int ImageSize,
        ImageEncoding Image, DeckFamily Family, bool Rotate180, bool Rotate90Clockwise, bool MirrorRows,
        int DialCount, bool HasTouchStrip);

    static readonly ModelInfo[] Models =
    [
        new("Stream Deck Original", 0x0060, 15, 5, 72, ImageEncoding.Bmp, DeckFamily.Original, true, false, true, 0, false),
        new("Stream Deck MK.2", 0x006D, 15, 5, 72, ImageEncoding.Jpeg, DeckFamily.Main, true, false, false, 0, false),
        new("Stream Deck MK.2", 0x0080, 15, 5, 72, ImageEncoding.Jpeg, DeckFamily.Main, true, false, false, 0, false),
        new("Stream Deck MK.2", 0x00A5, 15, 5, 72, ImageEncoding.Jpeg, DeckFamily.Main, true, false, false, 0, false),
        new("Stream Deck MK.2", 0x00B9, 15, 5, 72, ImageEncoding.Jpeg, DeckFamily.Main, true, false, false, 0, false),
        new("Stream Deck Mini", 0x0063, 6, 3, 80, ImageEncoding.Bmp, DeckFamily.Mini, false, true, false, 0, false),
        new("Stream Deck Mini", 0x0090, 6, 3, 80, ImageEncoding.Bmp, DeckFamily.Mini, false, true, false, 0, false),
        new("Stream Deck Mini", 0x00B3, 6, 3, 80, ImageEncoding.Bmp, DeckFamily.Mini, false, true, false, 0, false),
        new("Stream Deck Mini", 0x00B8, 6, 3, 80, ImageEncoding.Bmp, DeckFamily.Mini, false, true, false, 0, false),
        new("Stream Deck XL", 0x006C, 32, 8, 96, ImageEncoding.Jpeg, DeckFamily.Main, true, false, false, 0, false),
        new("Stream Deck XL", 0x008F, 32, 8, 96, ImageEncoding.Jpeg, DeckFamily.Main, true, false, false, 0, false),
        new("Stream Deck XL", 0x00BA, 32, 8, 96, ImageEncoding.Jpeg, DeckFamily.Main, true, false, false, 0, false),
        new("Stream Deck Plus", 0x0084, 8, 4, 120, ImageEncoding.Jpeg, DeckFamily.Main, false, false, false, 4, true),
        new("Stream Deck Neo", 0x009A, 8, 4, 96, ImageEncoding.Jpeg, DeckFamily.Main, true, false, false, 0, false)
    ];

    readonly ModelInfo _model;
    readonly IntPtr _handle;
    readonly int _inputLength;
    readonly int _outputLength;
    readonly object _writeLock = new();
    readonly Dictionary<int, (string Label, byte[] Bytes)> _imageCache = new();
    readonly Dictionary<int, bool> _keyStates = new();
    // Dial press states (Stream Deck Plus), so DialPressed fires only on a change.
    readonly Dictionary<int, bool> _dialStates = new();
    // Last touch strip zone pulsed by a drag, so a drag fires once per zone change.
    int _lastTouchZone = -1;
    string _stripSignature = "\u0000";
    bool _stripUploaded;
    readonly byte[] _previousInput;
    readonly Thread _readThread;
    volatile bool _open;
    volatile bool _disposed;

    StreamDeckHid(ModelInfo model, IntPtr handle, int inputLength, int outputLength)
    {
        _model = model;
        _handle = handle;
        _inputLength = Math.Max(8, inputLength);
        _outputLength = outputLength;
        _previousInput = new byte[_inputLength];
        _open = true;
        _readThread = new Thread(ReadLoop) { IsBackground = true, Name = $"Stream Deck {model.Name} input" };
        _readThread.Start();
    }

    /// <summary>The model name, for example "Stream Deck XL".</summary>
    public string Name => _model.Name;

    /// <summary>The USB product id of the panel.</summary>
    public ushort ProductId => _model.ProductId;

    /// <summary>Logical key count: 15 classic/MK.2, 32 XL, 6 Mini, 8 Plus/Neo.</summary>
    public int KeyCount => _model.KeyCount;

    /// <summary>Number of rotary dials: 4 on the Stream Deck Plus, 0 on every other model.</summary>
    public int DialCount => _model.DialCount;

    /// <summary>True on the Stream Deck Plus, which has an 800x100 touch strip above its dials.</summary>
    public bool HasTouchStrip => _model.HasTouchStrip;

    /// <summary>Number of 0-based touch strip zones (4 on the Stream Deck Plus, 0 elsewhere); each
    /// zone is 200 px wide and zone 0 starts at the left edge of the strip.</summary>
    public int TouchZoneCount => _model.HasTouchStrip ? StripZones : 0;

    /// <summary>True while the panel handle is open and its key reader is running.</summary>
    public bool IsOpen => _open && !_disposed;

    /// <summary>Raised on the key reader thread: logical 0-based key index and whether it is now pressed.</summary>
    public event Action<int, bool>? KeyChanged;

    /// <summary>Raised on the key reader thread when a Stream Deck Plus dial turns: 0-based dial index
    /// (0..3, left to right) and the signed tick delta (positive clockwise, negative counter-clockwise).</summary>
    public event Action<int, int>? DialTurned;

    /// <summary>Raised on the key reader thread when a Stream Deck Plus dial is pushed or let go:
    /// 0-based dial index and true when pressed.</summary>
    public event Action<int, bool>? DialPressed;

    /// <summary>Raised on the key reader thread when the Stream Deck Plus touch strip is tapped,
    /// pressed and held or dragged across: 0-based zone index (0..3) and true for press, false for
    /// release. A tap or hold arrives as one paired press and release.</summary>
    public event Action<int, bool>? TouchChanged;

    /// <summary>
    /// Finds and opens every connected Stream Deck. Each opened panel starts its own key reader.
    /// A panel that fails to open is skipped; never throws. Caller owns the returned devices and
    /// must dispose them.
    /// </summary>
    public static IReadOnlyList<StreamDeckHid> Discover()
    {
        var found = new List<StreamDeckHid>();
        var paths = EnumerateHidPaths();
        foreach (var path in paths)
        {
            IntPtr handle = IntPtr.Zero;
            try
            {
                handle = OpenDevice(path);
                if (handle == IntPtr.Zero) continue;
                var attributes = new HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                if (!HidD_GetAttributes(handle, ref attributes) || attributes.VendorID != VendorId)
                {
                    CloseHandle(handle);
                    continue;
                }
                var model = Models.FirstOrDefault(candidate => candidate.ProductId == attributes.ProductID);
                if (model is null)
                {
                    CloseHandle(handle);
                    continue;
                }
                if (!TryGetReportLengths(handle, out var inputLength, out var outputLength))
                {
                    CloseHandle(handle);
                    continue;
                }
                // A Stream Deck's vendor HID collection has large output reports (1024 or more bytes).
                // Skip small keyboard/mouse collections that share the vendor id.
                if (outputLength == 0) outputLength = model.Family == DeckFamily.Original ? 8191 : 1024;
                else if (outputLength < 64)
                {
                    CloseHandle(handle);
                    continue;
                }
                var fallbackOutput = model.Family == DeckFamily.Original ? 8191 : 1024;
                if (outputLength < fallbackOutput) outputLength = fallbackOutput;
                var opened = new StreamDeckHid(model, handle, inputLength, outputLength);
                found.Add(opened);
                handle = IntPtr.Zero;
            }
            catch
            {
                if (handle != IntPtr.Zero) CloseHandle(handle);
            }
        }
        return found;
    }

    /// <summary>
    /// Draws the label text on the key's LCD image and uploads it. Safe from any thread; never
    /// throws. Returns false when the panel is closed or the key index is out of range.
    /// </summary>
    public bool SetKeyLabel(int key, string label)
    {
        if (_disposed || !_open || key < 0 || key >= _model.KeyCount) return false;
        var text = TextForDeck(label);
        lock (_imageCache)
        {
            if (_imageCache.TryGetValue(key, out var cached) && cached.Label == text)
                return true;
        }
        try
        {
            var bytes = RenderKeyImage(text, _model);
            if (bytes is null || bytes.Length == 0) return false;
            lock (_writeLock)
            {
                if (_disposed || !_open) return false;
                if (!UploadKey(key, bytes)) return false;
            }
            lock (_imageCache) _imageCache[key] = (text, bytes);
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Draws zone labels on the Stream Deck Plus touch strip: up to four entries, entry 0 at the
    /// left edge, each drawn bold white on a dark background in its 200x100 zone with the text
    /// shrunk to fit. The strip image is rendered on a background STA thread and uploaded as JPEG
    /// with output report command 0x0c. Returns false on panels without a touch strip, when the
    /// panel is closed, or when the upload fails; never throws. Identical labels are not re-uploaded.
    /// </summary>
    public bool SetStripLabels(IReadOnlyList<string>? labels)
    {
        if (_disposed || !_open || !_model.HasTouchStrip) return false;
        var texts = new List<string>(StripZones);
        for (var zone = 0; zone < StripZones; zone++)
            texts.Add(TextForDeck(labels is not null && zone < labels.Count ? labels[zone] : ""));
        var signature = string.Join("\u0001", texts);
        lock (_imageCache)
        {
            if (_stripUploaded && _stripSignature == signature) return true;
        }
        try
        {
            var bytes = RenderStripImage(texts);
            if (bytes is null || bytes.Length == 0) return false;
            lock (_writeLock)
            {
                if (_disposed || !_open) return false;
                if (!UploadStrip(bytes)) return false;
            }
            lock (_imageCache)
            {
                _stripSignature = signature;
                _stripUploaded = true;
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>Closes the panel handle and stops its key reader. Safe to call more than once.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _open = false;
        try { CancelIoEx(_handle, IntPtr.Zero); } catch { }
        try { CloseHandle(_handle); } catch { }
    }

    // ---------------------------------------------------------------------------------------------
    // Protocol
    // ---------------------------------------------------------------------------------------------

    bool UploadKey(int logicalKey, byte[] image)
    {
        switch (_model.Family)
        {
            case DeckFamily.Main:
                return UploadMain(logicalKey, image);
            case DeckFamily.Mini:
                return UploadMini(logicalKey, image);
            case DeckFamily.Original:
                return UploadOriginal(logicalKey, image);
            default:
                return false;
        }
    }

    /// <summary>Main protocol (V2/MK.2/XL/Plus/Neo): 1024-byte reports, 8-byte header, JPEG payload.</summary>
    bool UploadMain(int key, byte[] image)
    {
        const int headerSize = 8;
        const int chunkSize = 1016;
        var length = Math.Max(1024, _outputLength);
        var chunks = (image.Length + chunkSize - 1) / chunkSize;
        for (var page = 0; page < chunks; page++)
        {
            var offset = page * chunkSize;
            var count = Math.Min(chunkSize, image.Length - offset);
            var report = new byte[length];
            report[0] = 0x02; // output report id
            report[1] = 0x07; // update key image
            report[2] = (byte)key;
            report[3] = (byte)(page == chunks - 1 ? 1 : 0); // transfer done on the last chunk
            report[4] = (byte)(count & 0xFF);
            report[5] = (byte)(count >> 8);
            report[6] = (byte)(page & 0xFF);
            report[7] = (byte)(page >> 8);
            Buffer.BlockCopy(image, offset, report, headerSize, count);
            if (!WriteReport(report)) return false;
        }
        return true;
    }

    /// <summary>Stream Deck Plus touch strip: output report 0x02, command 0x0c (update partial
    /// window image), 16-byte header, 1008-byte chunks.</summary>
    bool UploadStrip(byte[] image)
    {
        const int headerSize = 16;
        const int chunkSize = 1008;
        var length = Math.Max(1024, _outputLength);
        var chunks = Math.Max(1, (image.Length + chunkSize - 1) / chunkSize);
        for (var page = 0; page < chunks; page++)
        {
            var offset = page * chunkSize;
            var count = Math.Min(chunkSize, Math.Max(0, image.Length - offset));
            var report = new byte[length];
            report[0] = 0x02; // output report id
            report[1] = 0x0C; // update partial window image (touch strip)
            // x = 0 and y = 0 at [2..5]
            report[6] = (byte)(StripWidth & 0xFF);
            report[7] = (byte)(StripWidth >> 8);
            report[8] = (byte)(StripHeight & 0xFF);
            report[9] = (byte)(StripHeight >> 8);
            report[10] = (byte)(page == chunks - 1 ? 1 : 0); // transfer done on the last chunk
            report[11] = (byte)(page & 0xFF);
            report[12] = (byte)(page >> 8);
            report[13] = (byte)(count & 0xFF);
            report[14] = (byte)(count >> 8);
            report[15] = 0;
            Buffer.BlockCopy(image, offset, report, headerSize, count);
            if (!WriteReport(report)) return false;
        }
        return true;
    }

    /// <summary>Mini protocol: 1024-byte reports, 16-byte header, BMP payload, key index + 1.</summary>
    bool UploadMini(int key, byte[] image)
    {
        const int headerSize = 16;
        const int chunkSize = 1008;
        var length = Math.Max(1024, _outputLength);
        var chunks = (image.Length + chunkSize - 1) / chunkSize;
        for (var page = 0; page < chunks; page++)
        {
            var offset = page * chunkSize;
            var count = Math.Min(chunkSize, image.Length - offset);
            var report = new byte[length];
            report[0] = 0x02; // output report id
            report[1] = 0x01; // upload image data
            report[2] = (byte)(page & 0xFF); // page index starts at 0
            report[3] = 0x00;
            report[4] = (byte)(page == chunks - 1 ? 1 : 0); // show the image on the last chunk
            report[5] = (byte)(key + 1); // Mini keys are 1-based in the header
            Buffer.BlockCopy(image, offset, report, headerSize, count);
            if (!WriteReport(report)) return false;
        }
        return true;
    }

    /// <summary>2017 Original protocol: two 16-byte-header reports carry the two halves of the BMP.</summary>
    bool UploadOriginal(int logicalKey, byte[] image)
    {
        const int headerSize = 16;
        var length = Math.Max(8191, _outputLength);
        var deviceKey = DeviceKey(logicalKey);
        var half = image.Length / 2;
        var second = image.Length - half;
        var first = new byte[length];
        first[0] = 0x02;
        first[1] = 0x01;
        first[2] = 1; // first half
        first[3] = 0x00;
        first[4] = 0; // not the final page
        first[5] = (byte)(deviceKey + 1);
        Buffer.BlockCopy(image, 0, first, headerSize, Math.Min(half, length - headerSize));
        if (!WriteReport(first)) return false;
        var last = new byte[length];
        last[0] = 0x02;
        last[1] = 0x01;
        last[2] = 2; // second half
        last[3] = 0x00;
        last[4] = 1; // final page
        last[5] = (byte)(deviceKey + 1);
        Buffer.BlockCopy(image, half, last, headerSize, Math.Min(second, length - headerSize));
        return WriteReport(last);
    }

    /// <summary>The 2017 Original mirrors each 5-key row: logical top-left key 0 is device key 4.</summary>
    int DeviceKey(int logicalKey)
    {
        if (!_model.MirrorRows) return logicalKey;
        var row = logicalKey / _model.Columns;
        var column = logicalKey % _model.Columns;
        return row * _model.Columns + (_model.Columns - 1 - column);
    }

    int LogicalKey(int deviceKey)
    {
        if (!_model.MirrorRows) return deviceKey;
        var row = deviceKey / _model.Columns;
        var column = deviceKey % _model.Columns;
        return row * _model.Columns + (_model.Columns - 1 - column);
    }

    bool WriteReport(byte[] report)
    {
        try
        {
            if (!WriteFile(_handle, report, report.Length, out var written, IntPtr.Zero)) return false;
            return written == report.Length;
        }
        catch { return false; }
    }

    // ---------------------------------------------------------------------------------------------
    // Key input
    // ---------------------------------------------------------------------------------------------

    void ReadLoop()
    {
        var buffer = new byte[_inputLength];
        while (!_disposed && _open)
        {
            int read;
            try
            {
                if (!ReadFile(_handle, buffer, buffer.Length, out read, IntPtr.Zero)) break;
            }
            catch { break; }
            if (read <= 0) break;
            try { ParseInput(buffer, read); } catch { }
        }
        _open = false;
    }

    void ParseInput(byte[] report, int length)
    {
        // Every family starts with Report ID 0x01; older models use the first key byte after it.
        if (length < 2 || report[0] != 0x01) return;
        switch (_model.Family)
        {
            case DeckFamily.Main:
                // [0]=0x01, [1]=command: 0x00 key states, 0x02 touch strip, 0x03 dials.
                if (report[1] == 0x00)
                {
                    // [2..3]=payload length LE, [4..]=key states.
                    for (var key = 0; key < _model.KeyCount; key++)
                    {
                        var index = 4 + key;
                        if (index >= length) break;
                        NotifyKey(key, report[index] != 0);
                    }
                }
                else if (report[1] == 0x02)
                {
                    ParseTouchStrip(report, length);
                }
                else if (report[1] == 0x03)
                {
                    ParseDials(report, length);
                }
                break;
            case DeckFamily.Mini:
                // Fixed 65-byte report: [0]=0x01, [1..6]=key states.
                for (var key = 0; key < _model.KeyCount; key++)
                {
                    var index = 1 + key;
                    if (index >= length) break;
                    NotifyKey(key, report[index] != 0);
                }
                break;
            case DeckFamily.Original:
                // [0]=0x01, [1..15]=key states in device row-mirrored order.
                for (var deviceKey = 0; deviceKey < _model.KeyCount; deviceKey++)
                {
                    var index = 1 + deviceKey;
                    if (index >= length) break;
                    NotifyKey(LogicalKey(deviceKey), report[index] != 0);
                }
                break;
        }
    }

    void NotifyKey(int logicalKey, bool pressed)
    {
        if (_disposed || !_open) return;
        if (_keyStates.TryGetValue(logicalKey, out var previous) && previous == pressed) return;
        _keyStates[logicalKey] = pressed;
        try { KeyChanged?.Invoke(logicalKey, pressed); } catch { }
    }

    /// <summary>
    /// Stream Deck Plus dial report: [0]=0x01, [1]=0x03, [2]=payload length, [3]=reserved,
    /// [4]=subtype (0x01 turn, 0x00 push), [5..]=one byte per dial (raw tick delta for a turn,
    /// 0 released / 1 pressed for a push).
    /// </summary>
    void ParseDials(byte[] report, int length)
    {
        var dials = _model.DialCount;
        if (dials <= 0 || length < 5 + dials) return;
        var subtype = report[4];
        if (subtype == 0x01)
        {
            for (var dial = 0; dial < dials; dial++)
            {
                var raw = report[5 + dial];
                if (raw == 0) continue;
                var delta = raw >= 0x80 ? raw - 256 : raw;
                if (delta == 0) continue;
                if (_disposed || !_open) return;
                try { DialTurned?.Invoke(dial, delta); } catch { }
            }
        }
        else if (subtype == 0x00)
        {
            for (var dial = 0; dial < dials; dial++)
            {
                var pressed = report[5 + dial] != 0;
                if (_dialStates.TryGetValue(dial, out var previous) && previous == pressed) continue;
                _dialStates[dial] = pressed;
                if (_disposed || !_open) return;
                try { DialPressed?.Invoke(dial, pressed); } catch { }
            }
        }
    }

    /// <summary>
    /// Stream Deck Plus touch strip report: [0]=0x01, [1]=0x02, [2]=payload length, [3]=reserved,
    /// [4]=subtype (1 tap, 2 long press, 3 drag), [5]=finger flag, [6..7]=x LE, [8..9]=y LE.
    /// A tap, hold or drag zone change arrives as one paired press and release.
    /// </summary>
    void ParseTouchStrip(byte[] report, int length)
    {
        if (!_model.HasTouchStrip || length < 10) return;
        var subtype = report[4];
        if (subtype != 1 && subtype != 2 && subtype != 3) return;
        var x = report[6] | (report[7] << 8);
        var zone = Math.Clamp(x * StripZones / StripWidth, 0, StripZones - 1);
        if (subtype == 3)
        {
            // A drag reports the fingers moving across the strip: fire the new zone once.
            if (zone == _lastTouchZone) return;
            _lastTouchZone = zone;
        }
        else
        {
            _lastTouchZone = -1;
        }
        if (_disposed || !_open) return;
        try { TouchChanged?.Invoke(zone, true); } catch { }
        try { TouchChanged?.Invoke(zone, false); } catch { }
    }

    // ---------------------------------------------------------------------------------------------
    // Key image rendering
    // ---------------------------------------------------------------------------------------------

    static string TextForDeck(string? label)
    {
        var text = string.Join(" ", (label ?? "").Replace('\r', ' ').Replace('\n', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim();
        return text.Length <= 24 ? text : text[..24];
    }

    /// <summary>Renders label text into the encoded key image (BMP or JPEG, already rotated for the model).</summary>
    static byte[]? RenderKeyImage(string label, ModelInfo model)
    {
        return OnSta(() =>
        {
            var size = model.ImageSize;
            const byte backgroundRed = 17, backgroundGreen = 19, backgroundBlue = 23;
            var background = Color.FromRgb(backgroundRed, backgroundGreen, backgroundBlue);
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawRectangle(new SolidColorBrush(background), null, new Rect(0, 0, size, size));
                if (label.Length > 0)
                {
                    var typeface = new Typeface(new FontFamily("Segoe UI, Arial"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
                    var maxWidth = size * 0.86;
                    var maxHeight = size * 0.86;
                    FormattedText? fitted = null;
                    for (var point = Math.Max(9, size * 0.30); point >= 6; point -= 0.75)
                    {
                        var candidate = new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture,
                            FlowDirection.LeftToRight, typeface, point, Brushes.White, 1.0)
                        {
                            MaxTextWidth = maxWidth,
                            TextAlignment = TextAlignment.Center,
                            Trimming = TextTrimming.CharacterEllipsis
                        };
                        fitted = candidate;
                        if (candidate.Height <= maxHeight && candidate.Width <= maxWidth + 0.5) break;
                    }
                    if (fitted is not null)
                    {
                        var x = (size - Math.Min(fitted.Width, maxWidth)) / 2;
                        var y = Math.Max(2, (size - fitted.Height) / 2);
                        context.DrawText(fitted, new Point(x, y));
                    }
                }
            }
            var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var stride = size * 4;
            var pixels = new byte[stride * size];
            bitmap.CopyPixels(pixels, stride, 0);
            var oriented = OrientPixels(pixels, size, model);
            return model.Image == ImageEncoding.Jpeg ? EncodeJpeg(oriented, size) : EncodeBmp(oriented, size);
        });
    }

    /// <summary>Renders the four touch strip zone labels into an 800x100 JPEG for the Stream Deck Plus.</summary>
    static byte[]? RenderStripImage(IReadOnlyList<string> labels)
    {
        return OnSta(() =>
        {
            const int width = StripWidth;
            const int height = StripHeight;
            const int cell = width / StripZones;
            var background = Color.FromRgb(17, 19, 23);
            var separator = Color.FromRgb(51, 51, 51);
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawRectangle(new SolidColorBrush(background), null, new Rect(0, 0, width, height));
                var typeface = new Typeface(new FontFamily("Segoe UI, Arial"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
                for (var zone = 0; zone < StripZones; zone++)
                {
                    var left = zone * cell;
                    if (zone > 0)
                        context.DrawRectangle(new SolidColorBrush(separator), null, new Rect(left, 8, 1, height - 16));
                    var label = zone < labels.Count ? labels[zone] ?? "" : "";
                    if (label.Length == 0) continue;
                    var maxWidth = cell * 0.86;
                    var maxHeight = height * 0.8;
                    FormattedText? fitted = null;
                    for (var point = 30.0; point >= 6.0; point -= 0.75)
                    {
                        var candidate = new FormattedText(label, System.Globalization.CultureInfo.InvariantCulture,
                            FlowDirection.LeftToRight, typeface, point, Brushes.White, 1.0)
                        {
                            MaxTextWidth = maxWidth,
                            TextAlignment = TextAlignment.Center,
                            Trimming = TextTrimming.CharacterEllipsis
                        };
                        fitted = candidate;
                        if (candidate.Height <= maxHeight && candidate.Width <= maxWidth + 0.5) break;
                    }
                    if (fitted is not null)
                    {
                        var x = left + (cell - Math.Min(fitted.Width, maxWidth)) / 2;
                        var y = Math.Max(2, (height - fitted.Height) / 2);
                        context.DrawText(fitted, new Point(x, y));
                    }
                }
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var stride = width * 4;
            var pixels = new byte[stride * height];
            bitmap.CopyPixels(pixels, stride, 0);
            return EncodeJpeg(pixels, width, height);
        });
    }

    static T OnSta<T>(Func<T> work)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) return work();
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { result = work(); }
            catch (Exception ex) { error = ex; }
        })
        {
            IsBackground = true,
            Name = "Stream Deck key render"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new InvalidOperationException("Stream Deck key render failed.", error);
        return result;
    }

    /// <summary>Applies the model's upload orientation to top-down BGRA pixels.</summary>
    static byte[] OrientPixels(byte[] source, int size, ModelInfo model)
    {
        if (!model.Rotate180 && !model.Rotate90Clockwise) return source;
        var target = new byte[source.Length];
        var stride = size * 4;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                int sx, sy;
                if (model.Rotate90Clockwise)
                {
                    // Rotate 90 degrees clockwise: the bottom-left pixel moves to the top-left.
                    sx = y;
                    sy = size - 1 - x;
                }
                else
                {
                    // Rotate 180 degrees (horizontal and vertical flip).
                    sx = size - 1 - x;
                    sy = size - 1 - y;
                }
                var sourceIndex = sy * stride + sx * 4;
                var targetIndex = y * stride + x * 4;
                target[targetIndex] = source[sourceIndex];
                target[targetIndex + 1] = source[sourceIndex + 1];
                target[targetIndex + 2] = source[sourceIndex + 2];
                target[targetIndex + 3] = source[sourceIndex + 3];
            }
        }
        return target;
    }

    /// <summary>Baseline JPEG for the main-protocol models.</summary>
    static byte[] EncodeJpeg(byte[] bgra, int size) => EncodeJpeg(bgra, size, size);

    /// <summary>Baseline JPEG of any size from top-down BGRA pixels (the touch strip is 800x100).</summary>
    static byte[] EncodeJpeg(byte[] bgra, int width, int height)
    {
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4);
        source.Freeze();
        var encoder = new JpegBitmapEncoder { QualityLevel = 92 };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>Standard 24-bit uncompressed BMP file (54-byte header, BGR rows bottom-up).</summary>
    static byte[] EncodeBmp(byte[] bgra, int size)
    {
        var stride = size * 4;
        var rowBytes = size * 3;
        var paddedRow = (rowBytes + 3) & ~3;
        var pixelBytes = paddedRow * size;
        var file = new byte[54 + pixelBytes];
        // BITMAPFILEHEADER
        file[0] = (byte)'B';
        file[1] = (byte)'M';
        WriteInt32(file, 2, file.Length);
        WriteInt32(file, 10, 54); // pixel data offset
        // BITMAPINFOHEADER
        WriteInt32(file, 14, 40);
        WriteInt32(file, 18, size);
        WriteInt32(file, 22, size); // positive height = bottom-up rows
        WriteUInt16(file, 26, 1);
        WriteUInt16(file, 28, 24);
        WriteInt32(file, 30, 0);
        WriteInt32(file, 34, pixelBytes);
        WriteInt32(file, 38, 3780);
        WriteInt32(file, 42, 3780);
        for (var y = 0; y < size; y++)
        {
            var sourceRow = y * stride;
            var destinationRow = 54 + (size - 1 - y) * paddedRow;
            for (var x = 0; x < size; x++)
            {
                var sourceIndex = sourceRow + x * 4;
                var destinationIndex = destinationRow + x * 3;
                file[destinationIndex] = bgra[sourceIndex];         // blue
                file[destinationIndex + 1] = bgra[sourceIndex + 1]; // green
                file[destinationIndex + 2] = bgra[sourceIndex + 2]; // red
            }
        }
        return file;
    }

    static void WriteInt32(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }

    static void WriteUInt16(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
    }

    // ---------------------------------------------------------------------------------------------
    // Windows HID (SetupAPI / hid.dll / kernel32)
    // ---------------------------------------------------------------------------------------------

    static List<string> EnumerateHidPaths()
    {
        var paths = new List<string>();
        IntPtr deviceInfo = IntPtr.Zero;
        try
        {
            HidD_GetHidGuid(out var hidGuid);
            deviceInfo = SetupDiGetClassDevsW(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (deviceInfo == IntPtr.Zero || deviceInfo == new IntPtr(-1)) return paths;
            var interfaceData = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint index = 0; SetupDiEnumDeviceInterfaces(deviceInfo, IntPtr.Zero, ref hidGuid, index, ref interfaceData); index++)
            {
                SetupDiGetDeviceInterfaceDetailW(deviceInfo, ref interfaceData, IntPtr.Zero, 0, out var required, IntPtr.Zero);
                if (required == 0) continue;
                var detail = Marshal.AllocHGlobal((int)required);
                try
                {
                    // cbSize is 8 on 64-bit Windows (uint cbSize + padding + IntPtr path); the path
                    // string starts right after the pointer-sized field.
                    Marshal.WriteInt32(detail, 0, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetailW(deviceInfo, ref interfaceData, detail, required, out _, IntPtr.Zero)) continue;
                    var path = Marshal.PtrToStringUni(IntPtr.Add(detail, IntPtr.Size == 8 ? 8 : 4));
                    if (!string.IsNullOrWhiteSpace(path)) paths.Add(path);
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        catch { }
        finally
        {
            if (deviceInfo != IntPtr.Zero && deviceInfo != new IntPtr(-1)) SetupDiDestroyDeviceInfoList(deviceInfo);
        }
        return paths;
    }

    static IntPtr OpenDevice(string path)
    {
        try
        {
            var handle = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            return handle == new IntPtr(-1) ? IntPtr.Zero : handle;
        }
        catch { return IntPtr.Zero; }
    }

    static bool TryGetReportLengths(IntPtr handle, out int inputLength, out int outputLength)
    {
        inputLength = 0;
        outputLength = 0;
        IntPtr preparsed = IntPtr.Zero;
        try
        {
            if (!HidD_GetPreparsedData(handle, out preparsed) || preparsed == IntPtr.Zero) return false;
            var result = HidP_GetCaps(preparsed, out var caps);
            if (result != 0) return false;
            inputLength = caps.InputReportByteLength;
            outputLength = caps.OutputReportByteLength;
            return true;
        }
        catch { return false; }
        finally
        {
            if (preparsed != IntPtr.Zero) try { HidD_FreePreparsedData(preparsed); } catch { }
        }
    }

    const uint DIGCF_PRESENT = 0x00000002;
    const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    const uint GENERIC_READ = 0x80000000;
    const uint GENERIC_WRITE = 0x40000000;
    const uint FILE_SHARE_READ = 0x00000001;
    const uint FILE_SHARE_WRITE = 0x00000002;
    const uint OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDD_ATTRIBUTES
    {
        public uint Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")]
    static extern void HidD_GetHidGuid(out Guid hidGuid);
    [DllImport("hid.dll")]
    static extern bool HidD_GetAttributes(IntPtr device, ref HIDD_ATTRIBUTES attributes);
    [DllImport("hid.dll")]
    static extern bool HidD_GetPreparsedData(IntPtr device, out IntPtr preparsedData);
    [DllImport("hid.dll")]
    static extern bool HidD_FreePreparsedData(IntPtr preparsedData);
    [DllImport("hid.dll")]
    static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfo, IntPtr deviceInfoData, ref Guid interfaceClassGuid,
        uint interfaceIndex, ref SP_DEVICE_INTERFACE_DATA interfaceData);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr deviceInfo, ref SP_DEVICE_INTERFACE_DATA interfaceData,
        IntPtr detailData, uint detailDataSize, out uint requiredSize, IntPtr deviceInfoData);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfo);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint creation,
        uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WriteFile(IntPtr handle, byte[] buffer, int bytesToWrite, out int bytesWritten, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(IntPtr handle, byte[] buffer, int bytesToRead, out int bytesRead, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CancelIoEx(IntPtr handle, IntPtr overlapped);
}
