using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Scoreboard.Desktop;

/// <summary>
/// Decodes and plays animated GIF files for scorebug images, logos and custom icons. WPF's
/// GifBitmapDecoder exposes raw frame patches and their disposal metadata, so each full-canvas
/// frame is composed here (including transparency and restore/dispose rules) before it reaches an
/// Image. A single-frame GIF becomes one static frozen frame. Timer callbacks hold only a weak
/// reference to the Image, so detaching or closing a view can collect it without leaking frames.
/// </summary>
internal static class AnimatedGif
{
    static readonly ConditionalWeakTable<Image, GifController> Controllers = new();

    sealed record DecodedGif(IReadOnlyList<BitmapSource> Frames, IReadOnlyList<int> DelaysMs);

    /// <summary>
    /// Puts <paramref name="path"/> on <paramref name="image"/>. GIF files play their frames; every
    /// other image (and a GIF that cannot be decoded) uses the normal cached still loader.
    /// Returns true when a picture was loaded.
    /// </summary>
    internal static bool Apply(Image image, string? path)
    {
        Clear(image);
        var clean = (path ?? "").Trim();
        if (clean.Length == 0 || !File.Exists(clean))
        {
            image.Source = null;
            return false;
        }
        if (clean.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var decoded = Decode(clean);
                if (decoded.Frames.Count > 0)
                {
                    var controller = new GifController(image, decoded.Frames, decoded.DelaysMs);
                    Controllers.Add(image, controller);
                    image.Source = decoded.Frames[0];
                    controller.Start();
                    return true;
                }
            }
            catch
            {
                // A damaged or unusual GIF falls through to WPF's still-image loader below.
            }
        }
        try
        {
            image.Source = ScorebugRender.LoadLogo(clean);
            return image.Source is not null;
        }
        catch
        {
            image.Source = null;
            return false;
        }
    }

    /// <summary>Stops any animation attached to this Image and forgets its controller.</summary>
    internal static void Clear(Image image)
    {
        if (!Controllers.TryGetValue(image, out var controller)) return;
        Controllers.Remove(image);
        controller.Dispose();
    }

    static DecodedGif Decode(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var raws = decoder.Frames;
        if (raws.Count == 0) return new DecodedGif([], []);

        var descriptor = decoder.Metadata as BitmapMetadata;
        var meta = new List<FrameMeta>(raws.Count);
        var canvasWidth = MetaInt(descriptor, "/logscrdesc/Width", 0);
        var canvasHeight = MetaInt(descriptor, "/logscrdesc/Height", 0);
        foreach (var raw in raws)
        {
            var frameMeta = Describe(raw);
            meta.Add(frameMeta);
            canvasWidth = Math.Max(canvasWidth, frameMeta.Left + frameMeta.Width);
            canvasHeight = Math.Max(canvasHeight, frameMeta.Top + frameMeta.Height);
        }
        if (canvasWidth <= 0) canvasWidth = Math.Max(1, raws[0].PixelWidth);
        if (canvasHeight <= 0) canvasHeight = Math.Max(1, raws[0].PixelHeight);

        var stride = canvasWidth * 4;
        var canvas = new byte[stride * canvasHeight];
        byte[]? restoreCanvas = null;
        var previousDisposal = 0;
        var previousRect = new RectInt(0, 0, 0, 0);
        var frames = new List<BitmapSource>(raws.Count);
        var delays = new List<int>(raws.Count);

        for (var index = 0; index < raws.Count; index++)
        {
            if (index > 0)
            {
                if (previousDisposal == 2)
                {
                    ClearRect(canvas, canvasWidth, canvasHeight, previousRect);
                }
                else if (previousDisposal == 3 && restoreCanvas is not null)
                {
                    canvas = restoreCanvas;
                }
            }

            var info = meta[index];
            restoreCanvas = info.Disposal == 3 ? (byte[])canvas.Clone() : null;
            var pixels = ToBgra32(raws[index]);
            // Some WIC installs hand back a full logical-screen frame even though the GIF
            // descriptor names a smaller patch. Only offset a frame that is still patch-sized.
            var left = raws[index].PixelWidth > info.Width ? 0 : info.Left;
            var top = raws[index].PixelHeight > info.Height ? 0 : info.Top;
            DrawPatch(canvas, canvasWidth, canvasHeight, pixels, raws[index].PixelWidth,
                raws[index].PixelHeight, left, top);

            var composed = BitmapSource.Create(canvasWidth, canvasHeight, 96, 96,
                PixelFormats.Bgra32, null, canvas, stride);
            composed.Freeze();
            frames.Add(composed);
            delays.Add(DelayMs(info.Delay));
            previousDisposal = info.Disposal;
            previousRect = new RectInt(left, top, raws[index].PixelWidth, raws[index].PixelHeight);
        }
        return new DecodedGif(frames, delays);
    }

    readonly record struct RectInt(int Left, int Top, int Width, int Height);
    readonly record struct FrameMeta(int Left, int Top, int Width, int Height, int Delay, int Disposal);

    static FrameMeta Describe(BitmapFrame frame)
    {
        var metadata = frame.Metadata as BitmapMetadata;
        var width = MetaInt(metadata, "/imgdesc/Width", frame.PixelWidth);
        var height = MetaInt(metadata, "/imgdesc/Height", frame.PixelHeight);
        var delay = MetaInt(metadata, "/grctlext/Delay", 10);
        var disposal = MetaInt(metadata, "/grctlext/Disposal", 0);
        return new FrameMeta(
            MetaInt(metadata, "/imgdesc/Left", 0),
            MetaInt(metadata, "/imgdesc/Top", 0),
            Math.Max(1, width),
            Math.Max(1, height),
            delay,
            disposal);
    }

    static int MetaInt(BitmapMetadata? metadata, string query, int fallback)
    {
        if (metadata is null) return fallback;
        try
        {
            if (!metadata.ContainsQuery(query)) return fallback;
            var value = metadata.GetQuery(query);
            return value is null ? fallback : Math.Max(0, Convert.ToInt32(value, CultureInfo.InvariantCulture));
        }
        catch
        {
            return fallback;
        }
    }

    static int DelayMs(int hundredths)
    {
        // Browsers treat 0 and 1 hundredth as 100 ms, and many exported GIFs rely on that.
        var delay = hundredths <= 1 ? 10 : hundredths;
        return Math.Clamp(delay * 10, 20, 60_000);
    }

    static byte[] ToBgra32(BitmapSource source)
    {
        BitmapSource converted = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    static void DrawPatch(byte[] canvas, int canvasWidth, int canvasHeight, byte[] pixels,
        int patchWidth, int patchHeight, int left, int top)
    {
        for (var y = 0; y < patchHeight; y++)
        {
            var destY = top + y;
            if (destY < 0 || destY >= canvasHeight) continue;
            for (var x = 0; x < patchWidth; x++)
            {
                var destX = left + x;
                if (destX < 0 || destX >= canvasWidth) continue;
                var source = (y * patchWidth + x) * 4;
                var alpha = pixels[source + 3];
                if (alpha == 0) continue;
                var target = (destY * canvasWidth + destX) * 4;
                if (alpha == 255)
                {
                    canvas[target] = pixels[source];
                    canvas[target + 1] = pixels[source + 1];
                    canvas[target + 2] = pixels[source + 2];
                    canvas[target + 3] = 255;
                    continue;
                }
                // Source-over composition in straight (non-premultiplied) BGRA.
                var sa = alpha / 255.0;
                var da = canvas[target + 3] / 255.0;
                var outA = sa + da * (1 - sa);
                if (outA <= 0) continue;
                canvas[target] = (byte)Math.Clamp((pixels[source] * sa + canvas[target] * da * (1 - sa)) / outA, 0, 255);
                canvas[target + 1] = (byte)Math.Clamp((pixels[source + 1] * sa + canvas[target + 1] * da * (1 - sa)) / outA, 0, 255);
                canvas[target + 2] = (byte)Math.Clamp((pixels[source + 2] * sa + canvas[target + 2] * da * (1 - sa)) / outA, 0, 255);
                canvas[target + 3] = (byte)Math.Clamp(outA * 255, 0, 255);
            }
        }
    }

    static void ClearRect(byte[] canvas, int canvasWidth, int canvasHeight, RectInt rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        var left = Math.Clamp(rect.Left, 0, canvasWidth);
        var top = Math.Clamp(rect.Top, 0, canvasHeight);
        var right = Math.Clamp(rect.Left + rect.Width, left, canvasWidth);
        var bottom = Math.Clamp(rect.Top + rect.Height, top, canvasHeight);
        for (var y = top; y < bottom; y++)
        {
            var start = (y * canvasWidth + left) * 4;
            var length = (right - left) * 4;
            Array.Clear(canvas, start, length);
        }
    }

    sealed class GifController : IDisposable
    {
        readonly WeakReference<Image> _target;
        readonly IReadOnlyList<BitmapSource> _frames;
        readonly IReadOnlyList<int> _delaysMs;
        readonly DispatcherTimer _timer;
        int _index;
        bool _disposed;

        public GifController(Image image, IReadOnlyList<BitmapSource> frames, IReadOnlyList<int> delaysMs)
        {
            _target = new WeakReference<Image>(image);
            _frames = frames;
            _delaysMs = delaysMs;
            _timer = new DispatcherTimer(DispatcherPriority.Render);
            _timer.Tick += OnTick;
            image.Loaded += OnLoaded;
            image.Unloaded += OnUnloaded;
        }

        public void Start()
        {
            if (_disposed || _frames.Count < 2) return;
            if (!_target.TryGetTarget(out var image))
            {
                Stop();
                return;
            }
            image.Source = _frames[_index];
            _timer.Interval = TimeSpan.FromMilliseconds(_delaysMs[_index]);
            if (!_timer.IsEnabled) _timer.Start();
        }

        void Stop()
        {
            _timer.Stop();
        }

        void OnLoaded(object sender, RoutedEventArgs e) => Start();

        void OnUnloaded(object sender, RoutedEventArgs e) => Stop();

        void OnTick(object? sender, EventArgs e)
        {
            if (_disposed)
            {
                Stop();
                return;
            }
            if (!_target.TryGetTarget(out var image))
            {
                _disposed = true;
                Stop();
                return;
            }
            _index = (_index + 1) % _frames.Count;
            image.Source = _frames[_index];
            _timer.Interval = TimeSpan.FromMilliseconds(_delaysMs[_index]);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            _timer.Tick -= OnTick;
            if (_target.TryGetTarget(out var image))
            {
                image.Loaded -= OnLoaded;
                image.Unloaded -= OnUnloaded;
            }
        }
    }
}
