using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Shows a live layout through a venue canvas: size, rotation, pixel aspect, tiles and mapping
/// are applied to the picture the operator sends to the board. With no canvas set the source
/// fills the presenter exactly as it did before this control existed. The source visual stays in
/// the tree and keeps animating; the presenter captures it at a bounded rate and paints the
/// transformed frame on top.
/// </summary>
public sealed class VenueCanvasPresenter : Grid, IDisposable
{
    const int MaxCaptureWidth = 1920;
    const int MaxCaptureHeight = 1080;

    readonly FrameworkElement _source;
    readonly Func<Size> _sourceSize;
    readonly Grid _sourceHost = new() { ClipToBounds = true };
    readonly Image _frame = new()
    {
        Stretch = Stretch.Fill,
        IsHitTestVisible = false
    };
    // A Viewbox keeps the canvas output raster's own shape in any container (letterboxed, never
    // stretched), matching how the old ScorebugCanvasView fitted the layout into its window.
    readonly Viewbox _frameHost = new()
    {
        Stretch = Stretch.Uniform,
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false
    };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    readonly double _originalWidth;
    readonly double _originalHeight;
    readonly HorizontalAlignment _originalHorizontal;
    readonly VerticalAlignment _originalVertical;
    VenueCanvasGeometry? _geometry;
    bool _disposed;
    bool _refreshing;

    public VenueCanvasPresenter(FrameworkElement source, Func<Size> sourceSize, VenueCanvasGeometry? geometry = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _sourceSize = sourceSize ?? throw new ArgumentNullException(nameof(sourceSize));
        _geometry = geometry;
        _originalWidth = source.Width;
        _originalHeight = source.Height;
        _originalHorizontal = source.HorizontalAlignment;
        _originalVertical = source.VerticalAlignment;

        ClipToBounds = true;
        Background = Brushes.Black;
        RenderOptions.SetBitmapScalingMode(_frame, BitmapScalingMode.HighQuality);
        _sourceHost.Children.Add(_source);
        Children.Add(_sourceHost);
        _frameHost.Child = _frame;
        Panel.SetZIndex(_frameHost, 10);
        Children.Add(_frameHost);

        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => UpdateTimer();
        Unloaded += (_, _) => _timer.Stop();
        SizeChanged += (_, _) => { if (_geometry is not null) Refresh(); };
        ApplyGeometry();
    }

    /// <summary>The live element being shown (normally a ScorebugCanvasView).</summary>
    public FrameworkElement Source => _source;

    public VenueCanvasGeometry? Geometry => _geometry;

    public bool HasCanvas => _geometry is not null;

    /// <summary>Output raster width in pixels while a canvas is active; 0 otherwise.</summary>
    public int OutputPixelWidth => _geometry is null ? 0 : Math.Max(1, _geometry.Width);

    /// <summary>Output raster height in pixels while a canvas is active; 0 otherwise.</summary>
    public int OutputPixelHeight => _geometry is null ? 0 : Math.Max(1, _geometry.Height);

    /// <summary>Sets or clears the canvas geometry. Null returns to plain pass-through.</summary>
    public void SetGeometry(VenueCanvasGeometry? geometry)
    {
        if (_disposed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => SetGeometry(geometry))); return; }
        var changed = !SameGeometry(_geometry, geometry);
        _geometry = geometry;
        if (changed) ApplyGeometry();
        else if (geometry is not null) Refresh();
    }

    static bool SameGeometry(VenueCanvasGeometry? left, VenueCanvasGeometry? right)
    {
        if (left is null || right is null) return left is null && right is null;
        return left.CanvasId == right.CanvasId && left.Width == right.Width && left.Height == right.Height
            && left.SourceWidth == right.SourceWidth && left.SourceHeight == right.SourceHeight
            && left.Rotation == right.Rotation && Math.Abs(left.PixelAspect - right.PixelAspect) < 0.0001
            && left.TilesX == right.TilesX && left.TilesY == right.TilesY
            && string.Equals(left.Mapping, right.Mapping, StringComparison.OrdinalIgnoreCase);
    }

    void ApplyGeometry()
    {
        if (_disposed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(ApplyGeometry)); return; }
        var active = _geometry is not null;
        _frameHost.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (!active)
        {
            _frame.Source = null;
            _timer.Stop();
            RestoreSourceLayout();
            return;
        }
        UpdateTimer();
        Refresh();
    }

    void RestoreSourceLayout()
    {
        _source.Width = _originalWidth;
        _source.Height = _originalHeight;
        _source.HorizontalAlignment = _originalHorizontal;
        _source.VerticalAlignment = _originalVertical;
    }

    void UpdateTimer()
    {
        if (_disposed || _geometry is null || !IsLoaded) { _timer.Stop(); return; }
        if (!_timer.IsEnabled) _timer.Start();
    }

    Size DesignSize()
    {
        try
        {
            var size = _sourceSize();
            if (double.IsFinite(size.Width) && double.IsFinite(size.Height)
                && size.Width > 0.001 && size.Height > 0.001) return size;
        }
        catch { }
        var fallbackWidth = _source.ActualWidth > 1 ? _source.ActualWidth : 1920;
        var fallbackHeight = _source.ActualHeight > 1 ? _source.ActualHeight : 1080;
        return new Size(fallbackWidth, fallbackHeight);
    }

    /// <summary>
    /// In canvas mode the source is laid out at the layout's design proportions instead of
    /// stretching to the board shape, so the captured picture keeps the layout aspect. The
    /// output frame covers it completely, so the source itself is never seen.
    /// </summary>
    void SizeSourceForCapture(Size design)
    {
        var scale = Math.Min(MaxCaptureWidth / Math.Max(1, design.Width), MaxCaptureHeight / Math.Max(1, design.Height));
        if (!double.IsFinite(scale) || scale <= 0) scale = 1;
        scale = Math.Min(scale, 4);
        var width = Math.Max(1, Math.Round(design.Width * scale));
        var height = Math.Max(1, Math.Round(design.Height * scale));
        if (Math.Abs(_source.Width - width) > 0.5) _source.Width = width;
        if (Math.Abs(_source.Height - height) > 0.5) _source.Height = height;
        if (_source.HorizontalAlignment != HorizontalAlignment.Left) _source.HorizontalAlignment = HorizontalAlignment.Left;
        if (_source.VerticalAlignment != VerticalAlignment.Top) _source.VerticalAlignment = VerticalAlignment.Top;
    }

    /// <summary>
    /// Captures the live source and repaints the mapped frame now. Safe to call right before a
    /// RenderTargetBitmap captures this presenter (stream surfaces do exactly that).
    /// </summary>
    public void Refresh()
    {
        if (_disposed || _geometry is null || _refreshing) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(Refresh)); return; }
        _refreshing = true;
        try
        {
            var geometry = _geometry;
            if (geometry is null) return;
            var design = DesignSize();
            SizeSourceForCapture(design);
            var captureWidth = _source.Width > 1 ? _source.Width : _source.ActualWidth;
            var captureHeight = _source.Height > 1 ? _source.Height : _source.ActualHeight;
            if (!(captureWidth >= 1) || !(captureHeight >= 1)) return;
            var width = Math.Max(1, (int)Math.Round(captureWidth));
            var height = Math.Max(1, (int)Math.Round(captureHeight));
            // A child clipped by the host still lays out at its own size; render it offscreen
            // only via RenderTargetBitmap, never touching its live animations.
            if (Math.Abs(_source.ActualWidth - width) > 0.5 || Math.Abs(_source.ActualHeight - height) > 0.5)
            {
                _source.Measure(new Size(width, height));
                _source.Arrange(new Rect(0, 0, width, height));
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(_source);
            bitmap.Freeze();

            var mapping = VenueCanvasRules.Map(geometry, design.Width, design.Height);
            // Give the frame its output raster size so the Viewbox fits it without distortion.
            _frame.Width = Math.Max(1, mapping.OutputWidth);
            _frame.Height = Math.Max(1, mapping.OutputHeight);
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
            {
                dc.DrawRectangle(Brushes.Black, null,
                    new Rect(0, 0, Math.Max(1, mapping.OutputWidth), Math.Max(1, mapping.OutputHeight)));
                dc.PushTransform(new MatrixTransform(FrameMatrix(mapping)));
                foreach (var placement in mapping.Placements)
                {
                    if (placement.Width <= 0 || placement.Height <= 0) continue;
                    var destination = new Rect(placement.X, placement.Y, placement.Width, placement.Height);
                    var sourceX = Math.Clamp(placement.SourceX, 0, 1) * width;
                    var sourceY = Math.Clamp(placement.SourceY, 0, 1) * height;
                    var sourceWidth = Math.Max(1, Math.Clamp(placement.SourceWidth, 0, 1) * width);
                    var sourceHeight = Math.Max(1, Math.Clamp(placement.SourceHeight, 0, 1) * height);
                    if (sourceX + sourceWidth > width) sourceWidth = Math.Max(1, width - sourceX);
                    if (sourceY + sourceHeight > height) sourceHeight = Math.Max(1, height - sourceY);
                    var full = sourceX < 0.5 && sourceY < 0.5
                        && sourceWidth >= width - 0.5 && sourceHeight >= height - 0.5;
                    if (full)
                    {
                        dc.DrawImage(bitmap, destination);
                    }
                    else
                    {
                        var brush = new ImageBrush(bitmap)
                        {
                            ViewboxUnits = BrushMappingMode.Absolute,
                            Viewbox = new Rect(sourceX, sourceY, sourceWidth, sourceHeight),
                            Stretch = Stretch.Fill
                        };
                        dc.DrawRectangle(brush, null, destination);
                    }
                }
                dc.Pop();
            }
            _frame.Source = new DrawingImage(drawing);
        }
        catch
        {
            // A transient render failure keeps the previous frame; the next tick tries again.
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>
    /// The matrix from the corrected unrotated board to the final output raster: rotate about
    /// the board centre, move the rotated frame to the origin, then apply the output squeeze.
    /// </summary>
    public static Matrix FrameMatrix(VenueCanvasMap mapping)
    {
        var rotated = mapping.Rotation is 90 or 270;
        var boardWidth = Math.Max(1, mapping.CorrectedWidth);
        var boardHeight = Math.Max(1, mapping.CorrectedHeight);
        var frameWidth = rotated ? boardHeight : boardWidth;
        var frameHeight = rotated ? boardWidth : boardHeight;
        var matrix = new Matrix();
        matrix.RotateAt(mapping.Rotation, boardWidth / 2, boardHeight / 2);
        matrix.Translate(frameWidth / 2 - boardWidth / 2, frameHeight / 2 - boardHeight / 2);
        matrix.Scale(mapping.OutputScaleX, mapping.OutputScaleY);
        return matrix;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _frame.Source = null;
    }
}
