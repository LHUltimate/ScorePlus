using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>One rendered broadcast frame: programme JPEG plus the alpha-aware fill and key PNGs.</summary>
public sealed record BroadcastRenderResult(
    byte[] Jpeg,
    byte[] FillPng,
    byte[] KeyPng,
    int Width,
    int Height,
    double Milliseconds);

/// <summary>
/// The one alpha-aware render path for Stage 6. It uses the same <see cref="ScorebugCanvasView"/>
/// as the audience output, so a router fill/key, a stream overlay and a venue screen cannot drift
/// into three different graphics. The overlay is rendered with a transparent backdrop, the matte is
/// lifted from its alpha channel, and the fill is un-premultiplied for an external keyer.
///
/// The render surface is reused across frames. Building a fresh WPF visual tree, re-encoding the
/// two PNG planes and the programme JPEG for every frame cost far more than the frame budget and
/// made Graphics Output drop frames. The surface now repaints into the same bitmap, and the PNG and
/// JPEG encoders only run when the picture actually changed.
/// </summary>
public static class BroadcastRenderer
{
    sealed class Surface
    {
        public string Key = "";
        public ScorebugCatalog? Catalog;
        public GameEngine? Engine;
        public MediaPlayback? Playback;
        public ScorebugLayout? Layout;
        public int LayoutSerial;
        public int Width;
        public int Height;
        public bool IncludeScorebug;
        public ScorebugCanvasView? View;
        public RenderTargetBitmap? OverlayBitmap;
        public RenderTargetBitmap? ProgrammeBitmap;
        public byte[] OverlayPixels = [];
        public byte[] PreviousOverlayPixels = [];
        public bool HasOverlayPixels;
        public BitmapSource? OverlaySnapshot;
        public byte[] ProgrammePixels = [];
        public byte[] PreviousProgrammePixels = [];
        public bool HasProgrammePixels;
        public byte[] FillPng = [];
        public byte[] KeyPng = [];
        public byte[] Jpeg = [];
        public bool RebuildPending;
        public Action? CatalogHandler;
        public bool Disposed;
    }

    static readonly object Gate = new();
    static readonly List<Surface> Surfaces = [];
    const int MaxSurfaces = 4;

    public static BroadcastRenderResult Render(
        ScorebugCatalog catalog,
        GameEngine engine,
        MediaPlayback? playback,
        ScorebugLayout layout,
        int width,
        int height,
        ImageSource? background = null,
        bool includeScorebug = true)
    {
        if (Application.Current is not null && !Application.Current.Dispatcher.CheckAccess())
            throw new InvalidOperationException("Broadcast rendering must run on the UI thread.");
        width = Math.Clamp(width, 320, 3840);
        height = Math.Clamp(height, 180, 2160);
        var clock = Stopwatch.StartNew();

        var key = $"{RuntimeHelpers.GetHashCode(catalog)}|{RuntimeHelpers.GetHashCode(engine)}|"
            + $"{(playback is null ? 0 : RuntimeHelpers.GetHashCode(playback))}|{layout.Id}|{width}x{height}|"
            + $"{(includeScorebug ? 1 : 0)}|{(background is null ? 0 : RuntimeHelpers.GetHashCode(background))}";
        var surface = AcquireSurface(key, catalog, engine, playback, layout, width, height, includeScorebug);

        // The layout object may have been replaced or republished since the last frame. The view
        // captured the old layout object, so a changed layout always gets a fresh view.
        var view = EnsureView(surface, catalog, engine, playback, layout, width, height, includeScorebug);

        RenderTargetBitmap? overlayBitmap = null;
        if (view is not null)
        {
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            view.UpdateLayout();
            surface.OverlayBitmap ??= new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            overlayBitmap = surface.OverlayBitmap;
            overlayBitmap.Clear();
            overlayBitmap.Render(view);
            var pixelCount = width * height * 4;
            if (surface.OverlayPixels.Length != pixelCount)
            {
                surface.OverlayPixels = new byte[pixelCount];
                surface.PreviousOverlayPixels = new byte[pixelCount];
                surface.HasOverlayPixels = false;
            }
            overlayBitmap.CopyPixels(surface.OverlayPixels, width * 4, 0);
            var changed = !surface.HasOverlayPixels
                || !surface.OverlayPixels.AsSpan().SequenceEqual(surface.PreviousOverlayPixels);
            if (changed)
            {
                (surface.FillPng, surface.KeyPng) = LiftAlpha(overlayBitmap);
                (surface.OverlayPixels, surface.PreviousOverlayPixels) =
                    (surface.PreviousOverlayPixels, surface.OverlayPixels);
                surface.HasOverlayPixels = true;
            }
        }
        else
        {
            if (surface.FillPng.Length == 0)
            {
                surface.FillPng = TransparentPng(width, height);
                surface.KeyPng = BlackKeyPng(width, height);
            }
        }

        // The programme frame is the overlay composited onto the background (black by default).
        // It is compared pixel for pixel too, so an idle picture does not re-encode a JPEG at all.
        surface.ProgrammeBitmap ??= new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var programme = surface.ProgrammeBitmap;
        programme.Clear();
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            if (background is not null)
                context.DrawImage(background, new Rect(0, 0, width, height));
            else
                context.DrawRectangle(Brushes.Black, null, new Rect(0, 0, width, height));
            if (overlayBitmap is not null)
                context.DrawImage(overlayBitmap, new Rect(0, 0, width, height));
        }
        programme.Render(visual);
        var programmePixels = width * height * 4;
        if (surface.ProgrammePixels.Length != programmePixels)
        {
            surface.ProgrammePixels = new byte[programmePixels];
            surface.PreviousProgrammePixels = new byte[programmePixels];
            surface.HasProgrammePixels = false;
        }
        programme.CopyPixels(surface.ProgrammePixels, width * 4, 0);
        var programmeChanged = !surface.HasProgrammePixels
            || !surface.ProgrammePixels.AsSpan().SequenceEqual(surface.PreviousProgrammePixels);
        if (programmeChanged)
        {
            surface.Jpeg = EncodeJpeg(programme);
            (surface.ProgrammePixels, surface.PreviousProgrammePixels) =
                (surface.PreviousProgrammePixels, surface.ProgrammePixels);
            surface.HasProgrammePixels = true;
        }

        return new BroadcastRenderResult(surface.Jpeg, surface.FillPng, surface.KeyPng, width, height,
            clock.Elapsed.TotalMilliseconds);
    }

    /// <summary>A frame at the standard requested by the owning display's broadcast channel.</summary>
    public static BroadcastRenderResult Render(
        ScorebugCatalog catalog,
        GameEngine engine,
        MediaPlayback? playback,
        ScorebugLayout layout,
        ImageSource? background = null,
        bool includeScorebug = true)
    {
        var display = catalog.FindDisplayOfLayout(layout.Id);
        var profile = display?.Broadcast ?? new BroadcastProfile();
        // Follow the layout's actual canvas size so changing the display size changes the real
        // rendered pixels for graphics output too, both larger and smaller.
        var (width, height) = BroadcastStandards.FrameSize(profile, layout);
        return Render(catalog, engine, playback, layout, width, height, background, includeScorebug);
    }

    /// <summary>Drops every cached render surface (used when the output windows close or a show
    /// is replaced). The next frame builds a fresh one.</summary>
    public static void ReleaseCachedSurfaces()
    {
        lock (Gate)
        {
            foreach (var surface in Surfaces) DisposeSurface(surface);
            Surfaces.Clear();
        }
    }

    static Surface AcquireSurface(string key, ScorebugCatalog catalog, GameEngine engine,
        MediaPlayback? playback, ScorebugLayout layout, int width, int height, bool includeScorebug)
    {
        lock (Gate)
        {
            var existing = Surfaces.FirstOrDefault(item => item.Key == key && !item.Disposed);
            if (existing is null)
            {
                while (Surfaces.Count >= MaxSurfaces)
                {
                    var oldest = Surfaces[0];
                    Surfaces.RemoveAt(0);
                    DisposeSurface(oldest);
                }
                existing = new Surface
                {
                    Key = key, Catalog = catalog, Engine = engine, Playback = playback,
                    Width = width, Height = height, IncludeScorebug = includeScorebug
                };
                existing.CatalogHandler = () => existing.RebuildPending = true;
                catalog.Changed += existing.CatalogHandler;
                Surfaces.Add(existing);
            }
            return existing;
        }
    }

    static ScorebugCanvasView? EnsureView(Surface surface, ScorebugCatalog catalog, GameEngine engine,
        MediaPlayback? playback, ScorebugLayout layout, int width, int height, bool includeScorebug)
    {
        var stale = surface.RebuildPending
            || !ReferenceEquals(surface.Layout, layout)
            || surface.LayoutSerial != layout.PublishSerial
            || !ReferenceEquals(surface.Engine, engine);
        if (!includeScorebug)
        {
            if (surface.View is not null)
            {
                surface.View.Dispose();
                surface.View = null;
            }
            surface.RebuildPending = false;
            surface.Layout = layout;
            surface.LayoutSerial = layout.PublishSerial;
            surface.Engine = engine;
            return null;
        }
        if (!stale && surface.View is not null) return surface.View;
        if (surface.View is not null)
        {
            surface.View.Dispose();
            surface.View = null;
        }
        surface.RebuildPending = false;
        surface.Layout = layout;
        surface.LayoutSerial = layout.PublishSerial;
        surface.Engine = engine;
        surface.HasOverlayPixels = false;
        surface.HasProgrammePixels = false;
        var view = new ScorebugCanvasView(catalog, engine,
            stateProvider: () => engine.State,
            playback: playback,
            layoutProvider: () => layout,
            liveValues: true,
            fillBox: true,
            transparentBackdrop: true)
        {
            Width = width,
            Height = height
        };
        // Fill/key are final frames, never a transition half-way through: suppress timeline
        // visibility so every layer of the design is drawn at once.
        view.ShowAllLayers();
        surface.View = view;
        return view;
    }

    static void DisposeSurface(Surface surface)
    {
        if (surface.Disposed) return;
        surface.Disposed = true;
        try
        {
            if (surface.Catalog is not null && surface.CatalogHandler is not null)
                surface.Catalog.Changed -= surface.CatalogHandler;
        }
        catch { }
        try { surface.View?.Dispose(); } catch { }
        surface.View = null;
        surface.OverlayBitmap = null;
        surface.ProgrammeBitmap = null;
        surface.OverlayPixels = [];
        surface.PreviousOverlayPixels = [];
        surface.ProgrammePixels = [];
        surface.PreviousProgrammePixels = [];
        surface.FillPng = [];
        surface.KeyPng = [];
        surface.Jpeg = [];
    }

    /// <summary>
    /// Produces external fill and key planes. The key is white where the graphic is opaque and black
    /// where it is transparent; the fill uses straight (not premultiplied) color so a keyer can
    /// multiply it by the matte without making semi-transparent edges too dark.
    /// </summary>
    static (byte[] Fill, byte[] Key) LiftAlpha(BitmapSource source)
    {
        var width = source.PixelWidth;
        var height = source.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        source.CopyPixels(pixels, stride, 0);
        var fill = new byte[pixels.Length];
        var key = new byte[pixels.Length];
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            var alpha = pixels[offset + 3];
            var blue = pixels[offset];
            var green = pixels[offset + 1];
            var red = pixels[offset + 2];
            if (alpha > 0)
            {
                // Pbgra32 is premultiplied; 255/alpha turns it back into a straight fill color.
                if (alpha < 255)
                {
                    blue = (byte)Math.Min(255, blue * 255 / alpha);
                    green = (byte)Math.Min(255, green * 255 / alpha);
                    red = (byte)Math.Min(255, red * 255 / alpha);
                }
            }
            fill[offset] = blue;
            fill[offset + 1] = green;
            fill[offset + 2] = red;
            fill[offset + 3] = 255;

            key[offset] = alpha;
            key[offset + 1] = alpha;
            key[offset + 2] = alpha;
            key[offset + 3] = 255;
        }
        return (EncodePng(fill, width, height), EncodePng(key, width, height));
    }

    static byte[] TransparentPng(int width, int height) =>
        EncodePng(new byte[width * height * 4], width, height);

    static byte[] BlackKeyPng(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var offset = 3; offset < pixels.Length; offset += 4) pixels[offset] = 255;
        return EncodePng(pixels, width, height);
    }

    static byte[] EncodePng(byte[] pixels, int width, int height)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    static byte[] EncodeJpeg(BitmapSource source)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}
