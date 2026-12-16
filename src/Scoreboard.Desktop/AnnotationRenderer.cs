using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Draws telestration marks as vectors in picture coordinates. Every mark is normalised to 0..1,
/// so the same drawing lands on the right picture in a preview, on a 4K output and in a burn-in.
/// The pen carries a black offset shadow so it reads like a broadcast pen over any picture.
/// </summary>
public static class AnnotationRenderer
{
    const double ReferenceWidth = 1280.0;

    public static Color ParseColor(string? hex, Color fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex)
                && ColorConverter.ConvertFromString(hex.Trim()) is Color color)
                return color;
        }
        catch { }
        return fallback;
    }

    public static void Draw(DrawingContext dc, AnnotationDocument? document, int frame, int cameraIndex,
        double width, double height, bool includeShadow = true, string? setId = null,
        BitmapSource? backdrop = null)
    {
        if (dc is null || document is null || width <= 0 || height <= 0) return;
        document.Normalize();
        var marks = document.MarksAt(frame, cameraIndex, setId).ToList();
        DrawMarks(dc, marks, width, height, includeShadow, backdrop);
    }

    public static void DrawMarks(DrawingContext dc, IEnumerable<AnnotationMark>? marks, double width,
        double height, bool includeShadow = true, BitmapSource? backdrop = null)
    {
        if (dc is null || marks is null || width <= 0 || height <= 0) return;
        foreach (var mark in marks)
        {
            if (mark is null) continue;
            DrawMark(dc, mark, width, height, includeShadow, backdrop);
        }
    }

    public static void DrawMark(DrawingContext dc, AnnotationMark mark, double width, double height,
        bool includeShadow = true, BitmapSource? backdrop = null)
    {
        if (dc is null || mark is null || width <= 0 || height <= 0) return;
        var points = (mark.Points ?? []).Select(point => new Point(point.X * width, point.Y * height)).ToList();
        if (points.Count == 0) return;
        var scale = Math.Clamp(width / ReferenceWidth, 0.25, 8.0);
        var thickness = Math.Max(1.0, mark.Width * scale);
        var color = ParseColor(mark.Color, Color.FromRgb(0xFF, 0xD4, 0x00));

        var previousSurface = CurrentSurface.Value;
        CurrentSurface.Value = new Size(width, height);
        try
        {
        switch (mark.Tool)
        {
            case AnnotationTool.Pen:
                DrawStroke(dc, points, color, thickness, includeShadow, arrowStart: mark.ArrowStart, arrowEnd: mark.ArrowEnd, allowArrow: true);
                break;
            case AnnotationTool.Highlighter:
                DrawStroke(dc, points, Color.FromArgb((byte)Math.Clamp(color.A * 0.5, 20, 180), color.R, color.G, color.B),
                    Math.Max(thickness, thickness * 2.4), includeShadow, arrowStart: false, arrowEnd: mark.ArrowEnd, allowArrow: true, shadowOpacity: 0.25);
                break;
            case AnnotationTool.Line:
                DrawStroke(dc, points, color, thickness, includeShadow, mark.ArrowStart, mark.ArrowEnd, allowArrow: false);
                break;
            case AnnotationTool.Arrow:
                DrawStroke(dc, points, color, thickness, includeShadow, mark.ArrowStart, true, allowArrow: false);
                break;
            case AnnotationTool.DoubleArrow:
                DrawStroke(dc, points, color, thickness, includeShadow, true, true, allowArrow: false);
                break;
            case AnnotationTool.Rectangle:
                DrawRectangle(dc, points, color, thickness, includeShadow);
                break;
            case AnnotationTool.Ellipse:
                DrawEllipse(dc, points, color, thickness, includeShadow);
                break;
            case AnnotationTool.Diamond:
                DrawDiamond(dc, points, color, thickness, includeShadow);
                break;
            case AnnotationTool.Wedge:
                DrawWedge(dc, points, color, thickness, scale, includeShadow);
                break;
            case AnnotationTool.Spot:
                DrawSpot(dc, points, color, thickness, scale, includeShadow);
                break;
            case AnnotationTool.Spotlight:
                DrawSpotlight(dc, points, color, thickness, includeShadow);
                break;
            case AnnotationTool.Magnifier:
                DrawMagnifier(dc, points, color, thickness, width, height, scale, includeShadow, backdrop);
                break;
            case AnnotationTool.Label:
                DrawLabel(dc, points, mark.Text, color, thickness, scale, includeShadow);
                break;
            case AnnotationTool.Arc:
                DrawArc(dc, points, color, thickness, scale, includeShadow);
                break;
            case AnnotationTool.Number:
                DrawNumber(dc, points, mark.Number, color, thickness, scale, includeShadow);
                break;
            case AnnotationTool.Hash:
                DrawHash(dc, points, mark.Number, color, thickness, scale, includeShadow);
                break;
            case AnnotationTool.LineOfScrimmage:
                DrawFieldLine(dc, points, mark.Text, color, thickness, scale, includeShadow, dashed: false);
                break;
            case AnnotationTool.LineToGain:
                DrawFieldLine(dc, points, mark.Text, color, thickness, scale, includeShadow, dashed: true);
                break;
            default:
                DrawStroke(dc, points, color, thickness, includeShadow, mark.ArrowStart, mark.ArrowEnd, allowArrow: true);
                break;
        }
        }
        finally { CurrentSurface.Value = previousSurface; }
    }

    public static RenderTargetBitmap RenderBitmap(AnnotationDocument? document, int frame, int cameraIndex,
        int pixelWidth, int pixelHeight, bool includeShadow = true, BitmapSource? backdrop = null,
        string? setId = null)
    {
        pixelWidth = Math.Max(1, pixelWidth);
        pixelHeight = Math.Max(1, pixelHeight);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (backdrop is not null) dc.DrawImage(backdrop, new Rect(0, 0, pixelWidth, pixelHeight));
            Draw(dc, document, frame, cameraIndex, pixelWidth, pixelHeight, includeShadow, setId, backdrop);
        }
        var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Draws the marks over an existing frame and returns the combined picture.</summary>
    public static BitmapSource Composite(BitmapSource source, AnnotationDocument? document, int frame,
        int cameraIndex, bool includeShadow = true, string? setId = null)
    {
        if (document is null || !document.MarksAt(frame, cameraIndex, setId).Any()) return source;
        return RenderBitmap(document, frame, cameraIndex, source.PixelWidth, source.PixelHeight,
            includeShadow, source, setId);
    }

    // ---------- strokes, fills and tools ----------

    static void DrawStroke(DrawingContext dc, IReadOnlyList<Point> points, Color color, double thickness,
        bool includeShadow, bool arrowStart, bool arrowEnd, bool allowArrow, double shadowOpacity = 0.65)
    {
        if (points.Count == 0) return;
        var shapes = new GeometryGroup { FillRule = FillRule.Nonzero };
        if (points.Count == 1)
        {
            var dot = new EllipseGeometry(points[0], Math.Max(1, thickness / 2), Math.Max(1, thickness / 2));
            shapes.Children.Add(dot);
        }
        else
        {
            shapes.Children.Add(LineGeometry(points));
            if ((allowArrow && arrowEnd) || arrowEnd)
                AddHead(shapes, points[^1], PreviousDistinct(points, points.Count - 1), thickness);
            if ((allowArrow && arrowStart) || arrowStart)
                AddHead(shapes, points[0], PreviousDistinct(points, 0), thickness);
        }
        var pen = MakePen(color, thickness, round: true);
        // The shadow is a solid, full-opacity copy behind the mark, in the shared shadow color.
        var shadow = includeShadow ? ShadowPen(thickness) : null;
        DrawGeometryWithShadow(dc, shapes, null, pen, shadow, thickness);
    }

    static void DrawRectangle(DrawingContext dc, IReadOnlyList<Point> points, Color color, double thickness, bool includeShadow)
    {
        if (points.Count < 2) return;
        var x0 = Math.Min(points[0].X, points[^1].X);
        var x1 = Math.Max(points[0].X, points[^1].X);
        var y0 = Math.Min(points[0].Y, points[^1].Y);
        var y1 = Math.Max(points[0].Y, points[^1].Y);
        if (x1 - x0 < 1 && y1 - y0 < 1) return;
        var geometry = new RectangleGeometry(new Rect(new Point(x0, y0), new Point(x1, y1)));
        DrawGeometryWithShadow(dc, geometry, null, MakePen(color, thickness, round: true),
            includeShadow ? ShadowPen(thickness) : null, thickness);
    }

    static void DrawEllipse(DrawingContext dc, IReadOnlyList<Point> points, Color color, double thickness, bool includeShadow)
    {
        if (points.Count < 2) return;
        var x0 = Math.Min(points[0].X, points[^1].X);
        var x1 = Math.Max(points[0].X, points[^1].X);
        var y0 = Math.Min(points[0].Y, points[^1].Y);
        var y1 = Math.Max(points[0].Y, points[^1].Y);
        if (x1 - x0 < 1 && y1 - y0 < 1) return;
        var geometry = new EllipseGeometry(new Point((x0 + x1) / 2, (y0 + y1) / 2),
            Math.Max(1, (x1 - x0) / 2), Math.Max(1, (y1 - y0) / 2));
        DrawGeometryWithShadow(dc, geometry, null, MakePen(color, thickness, round: true),
            includeShadow ? ShadowPen(thickness) : null, thickness);
    }

    static void DrawDiamond(DrawingContext dc, IReadOnlyList<Point> points, Color color, double thickness, bool includeShadow)
    {
        if (points.Count < 2) return;
        var x0 = Math.Min(points[0].X, points[^1].X);
        var x1 = Math.Max(points[0].X, points[^1].X);
        var y0 = Math.Min(points[0].Y, points[^1].Y);
        var y1 = Math.Max(points[0].Y, points[^1].Y);
        if (x1 - x0 < 1 && y1 - y0 < 1) return;
        var midX = (x0 + x1) / 2;
        var midY = (y0 + y1) / 2;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(midX, y0), false, true);
            ctx.LineTo(new Point(x1, midY), true, true);
            ctx.LineTo(new Point(midX, y1), true, true);
            ctx.LineTo(new Point(x0, midY), true, true);
        }
        geometry.Freeze();
        DrawGeometryWithShadow(dc, geometry, null, MakePen(color, thickness, round: true),
            includeShadow ? ShadowPen(thickness) : null, thickness);
    }

    static void DrawWedge(DrawingContext dc, IReadOnlyList<Point> points, Color color, double thickness,
        double scale, bool includeShadow)
    {
        if (points.Count < 2) return;
        var start = points[0];
        var end = points[^1];
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1) return;
        var ux = dx / length;
        var uy = dy / length;
        var half = length * 0.45;
        var full = Color.FromArgb((byte)Math.Round(color.A * 0.85), color.R, color.G, color.B);
        var tint = Color.FromArgb((byte)Math.Round(color.A * 0.22), color.R, color.G, color.B);
        var brush = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = start, EndPoint = end };
        brush.GradientStops.Add(new GradientStop(full, 0));
        brush.GradientStops.Add(new GradientStop(tint, 0.5));
        brush.GradientStops.Add(new GradientStop(full, 1));
        brush.Freeze();
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(start, true, true);
            ctx.LineTo(new Point(end.X - uy * half, end.Y + ux * half), true, true);
            ctx.LineTo(new Point(end.X + uy * half, end.Y - ux * half), true, true);
        }
        geometry.Freeze();
        DrawGeometryWithShadow(dc, geometry, brush, MakePen(full, Math.Max(1, thickness), round: true),
            includeShadow ? ShadowPen(thickness, 0.4) : null, thickness);
    }

    static void DrawSpot(DrawingContext dc, IReadOnlyList<Point> points, Color color, double thickness,
        double scale, bool includeShadow)
    {
        if (points.Count < 2) return;
        var centre = points[0];
        var radius = Math.Max(1, (points[^1] - points[0]).Length);
        var full = Color.FromArgb((byte)Math.Round(color.A * 0.85), color.R, color.G, color.B);
        var tint = Color.FromArgb((byte)Math.Round(color.A * 0.22), color.R, color.G, color.B);
        var ring = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute, Center = centre, GradientOrigin = centre,
            RadiusX = radius, RadiusY = radius
        };
        ring.GradientStops.Add(new GradientStop(tint, 0));
        ring.GradientStops.Add(new GradientStop(full, 1));
        ring.Freeze();
        var geometry = new EllipseGeometry(centre, radius, radius);
        DrawGeometryWithShadow(dc, geometry, ring, MakePen(full, Math.Max(1, thickness), round: true),
            includeShadow ? ShadowPen(thickness, 0.4) : null, thickness);
    }

    static void DrawSpotlight(DrawingContext dc, IReadOnlyList<Point> points, Color color, double thickness, bool includeShadow)
    {
        Rect box;
        double radius;
        Point centre;
        if (points.Count >= 2)
        {
            var x0 = Math.Min(points[0].X, points[^1].X);
            var x1 = Math.Max(points[0].X, points[^1].X);
            var y0 = Math.Min(points[0].Y, points[^1].Y);
            var y1 = Math.Max(points[0].Y, points[^1].Y);
            box = new Rect(new Point(x0, y0), new Point(x1, y1));
            centre = new Point((x0 + x1) / 2, (y0 + y1) / 2);
            radius = Math.Max(1, Math.Min(Math.Max(1, (x1 - x0) / 2), Math.Max(1, (y1 - y0) / 2)));
            if (box.Width < 1 && box.Height < 1) return;
        }
        else
        {
            centre = points[0];
            radius = Math.Max(12, Math.Min(dcPushWidth(), 0) + 36);
            box = new Rect(centre.X - radius, centre.Y - radius, radius * 2, radius * 2);
        }
        var bounds = new RectangleGeometry(new Rect(-4, -4, dcPushWidth() + 8, dcPushHeight() + 8));
        var hole = new EllipseGeometry(centre, Math.Max(1, box.Width / 2), Math.Max(1, box.Height / 2));
        var dim = new GeometryGroup { FillRule = FillRule.EvenOdd };
        dim.Children.Add(bounds);
        dim.Children.Add(hole);
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), null, dim);
        var ring = new EllipseGeometry(centre, Math.Max(1, box.Width / 2), Math.Max(1, box.Height / 2));
        DrawGeometryWithShadow(dc, ring, null, MakePen(color, thickness, round: true),
            includeShadow ? ShadowPen(thickness) : null, thickness);
    }

    // The spotlight dims the whole picture; the renderer receives the surface size through a small
    // ambient scope set by DrawMark. This keeps the public DrawMark signature simple.
    static readonly ThreadLocal<Size> CurrentSurface = new();

    static double dcPushWidth() => CurrentSurface.Value.Width > 0 ? CurrentSurface.Value.Width : 1280;
    static double dcPushHeight() => CurrentSurface.Value.Height > 0 ? CurrentSurface.Value.Height : 720;

    static void DrawMagnifier(DrawingContext dc, IReadOnlyList<Point> points, Color color, double thickness,
        double width, double height, double scale, bool includeShadow, BitmapSource? backdrop)
    {
        var centre = points[0];
        var radius = points.Count > 1 ? Math.Max(1, (points[^1] - points[0]).Length) : Math.Max(24 * scale, 48);
        var ring = new EllipseGeometry(centre, radius, radius);
        if (backdrop is not null)
        {
            dc.PushClip(ring);
            var transform = new TransformGroup();
            transform.Children.Add(new ScaleTransform(2.25, 2.25, centre.X, centre.Y));
            dc.PushTransform(transform);
            dc.DrawImage(backdrop, new Rect(0, 0, width, height));
            dc.Pop();
            dc.Pop();
        }
        else
        {
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0xCC, 8, 12, 18)), null, ring);
            // Crosshair inside the lens when no backdrop is available.
            var cross = new GeometryGroup();
            cross.Children.Add(new LineGeometry(new Point(centre.X - radius * 0.6, centre.Y), new Point(centre.X + radius * 0.6, centre.Y)));
            cross.Children.Add(new LineGeometry(new Point(centre.X, centre.Y - radius * 0.6), new Point(centre.X, centre.Y + radius * 0.6)));
            dc.DrawGeometry(null, MakePen(Color.FromArgb(0xB0, color.R, color.G, color.B), Math.Max(1, thickness * 0.6), round: true), cross);
        }
        DrawGeometryWithShadow(dc, ring, null, MakePen(color, thick: Math.Max(2, thickness * 1.4), round: true),
            includeShadow ? ShadowPen(thickness, 0.55) : null, thickness);
        if (points.Count > 1)
        {
            var direction = points[^1] - centre;
            if (direction.Length > radius)
            {
                var ux = direction.X / direction.Length;
                var uy = direction.Y / direction.Length;
                var handle = new LineGeometry(new Point(centre.X + ux * radius, centre.Y + uy * radius), points[^1]);
                dc.DrawGeometry(null, MakePen(color, Math.Max(1, thickness), round: true), handle);
            }
        }
        DrawBadgeText(dc, "2.2×", new Point(centre.X, centre.Y + radius * 0.72), color, scale * 0.8, includeShadow);
    }

    static void DrawLabel(DrawingContext dc, IReadOnlyList<Point> points, string? text, Color color,
        double thickness, double scale, bool includeShadow)
    {
        if (points.Count == 0) return;
        var anchor = points[0];
        var labelPoint = points.Count > 1 ? points[^1] : new Point(anchor.X + 90 * scale, anchor.Y - 50 * scale);
        var labelText = string.IsNullOrWhiteSpace(text) ? "(note)" : text.Trim();
        var fontSize = Math.Clamp(18 * scale, 11, 34);
        var formatted = MakeText(labelText, fontSize, Brushes.White, FontWeights.SemiBold);
        var padding = 7 * scale + 3;
        var boxWidth = formatted.Width + padding * 2;
        var boxHeight = formatted.Height + padding * 1.2;
        var box = new Rect(labelPoint.X, labelPoint.Y - boxHeight / 2, boxWidth, boxHeight);
        // Keep the label inside the picture if it was dragged near the edge.
        var surface = CurrentSurface.Value;
        if (surface.Width > 0 && box.Right > surface.Width - 4) box.X = Math.Max(4, surface.Width - 4 - box.Width);
        if (surface.Height > 0 && box.Bottom > surface.Height - 4) box.Y = Math.Max(4, surface.Height - 4 - box.Height);
        if (box.X < 4) box.X = 4;
        if (box.Y < 4) box.Y = 4;
        var attach = new Point(box.X < labelPoint.X ? box.Right : box.X, labelPoint.Y);
        var leader = new LineGeometry(anchor, attach);
        DrawGeometryWithShadow(dc, leader, null, MakePen(color, Math.Max(1.2, thickness * 0.75), round: true),
            includeShadow ? ShadowPen(thickness, 0.55) : null, thickness);
        dc.DrawEllipse(new SolidColorBrush(color), null, anchor, Math.Max(2, thickness * 0.7), Math.Max(2, thickness * 0.7));
        var boxGeometry = new RectangleGeometry(box, 4, 4);
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0xD8, 8, 12, 18)),
            MakePen(color, Math.Max(1, thickness * 0.8), round: true), boxGeometry);
        dc.DrawText(formatted, new Point(box.X + padding, box.Y + (box.Height - formatted.Height) / 2));
    }

    static void DrawArc(DrawingContext dc, IReadOnlyList<Point> points, Color color, double thickness, double scale, bool includeShadow)
    {
        var geometry = new GeometryGroup();
        if (points.Count >= 3)
        {
            var vertex = points[0];
            var armA = points[1];
            var armB = points[^1];
            var lenA = (armA - vertex).Length;
            var lenB = (armB - vertex).Length;
            if (lenA < 1 || lenB < 1) return;
            geometry.Children.Add(new LineGeometry(vertex, armA));
            geometry.Children.Add(new LineGeometry(vertex, armB));
            var radius = Math.Max(8 * scale, Math.Min(lenA, lenB) * 0.55);
            var a0 = Math.Atan2(armA.Y - vertex.Y, armA.X - vertex.X);
            var a1 = Math.Atan2(armB.Y - vertex.Y, armB.X - vertex.X);
            var delta = a1 - a0;
            while (delta > Math.PI) delta -= Math.PI * 2;
            while (delta < -Math.PI) delta += Math.PI * 2;
            var start = new Point(vertex.X + Math.Cos(a0) * radius, vertex.Y + Math.Sin(a0) * radius);
            var end = new Point(vertex.X + Math.Cos(a0 + delta) * radius, vertex.Y + Math.Sin(a0 + delta) * radius);
            var arc = new StreamGeometry();
            using (var ctx = arc.Open())
            {
                ctx.BeginFigure(start, false, false);
                ctx.ArcTo(end, new Size(radius, radius), 0, Math.Abs(delta) > Math.PI * 0.75,
                    delta >= 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true, true);
            }
            arc.Freeze();
            geometry.Children.Add(arc);
            var degrees = Math.Abs(delta) * 180 / Math.PI;
            var labelPoint = new Point(vertex.X + Math.Cos(a0 + delta / 2) * (radius + 18 * scale),
                vertex.Y + Math.Sin(a0 + delta / 2) * (radius + 18 * scale));
            DrawBadgeText(dc, $"{degrees:0}°", labelPoint, color, scale * 0.85, includeShadow);
        }
        else if (points.Count >= 2)
        {
            var start = points[0];
            var end = points[^1];
            var distance = (end - start).Length;
            if (distance < 1) return;
            var radius = distance / 2;
            var arc = new StreamGeometry();
            using (var ctx = arc.Open())
            {
                ctx.BeginFigure(start, false, false);
                ctx.ArcTo(end, new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, true);
            }
            arc.Freeze();
            geometry.Children.Add(arc);
        }
        else return;
        DrawGeometryWithShadow(dc, geometry, null, MakePen(color, thickness, round: true),
            includeShadow ? ShadowPen(thickness) : null, thickness);
    }

    static void DrawNumber(DrawingContext dc, IReadOnlyList<Point> points, int number, Color color,
        double thickness, double scale, bool includeShadow)
    {
        var centre = points[0];
        var radius = Math.Max(11 * scale, 10 + thickness);
        var value = number > 0 ? number : 1;
        var circle = new EllipseGeometry(centre, radius, radius);
        DrawGeometryWithShadow(dc, circle, new SolidColorBrush(color),
            MakePen(Color.FromArgb(0xFF, 8, 10, 12), Math.Max(1, thickness * 0.35), round: true),
            includeShadow ? ShadowPen(thickness, 0.65) : null, thickness);
        DrawCenteredText(dc, value.ToString(CultureInfo.InvariantCulture), centre, ContrastText(color),
            Math.Max(10, radius * 1.05), FontWeights.Bold);
    }

    static void DrawHash(DrawingContext dc, IReadOnlyList<Point> points, int count, Color color,
        double thickness, double scale, bool includeShadow)
    {
        if (points.Count < 2) return;
        var start = points[0];
        var end = points[^1];
        var direction = end - start;
        var length = direction.Length;
        if (length < 1) return;
        var ux = direction.X / length;
        var uy = direction.Y / length;
        var nx = -uy;
        var ny = ux;
        var geometry = new GeometryGroup();
        geometry.Children.Add(new LineGeometry(start, end));
        var ticks = count > 0 ? Math.Clamp(count, 1, 24) : Math.Clamp((int)Math.Round(length / Math.Max(12 * scale, thickness * 3.5)), 3, 14);
        var half = Math.Max(6 * scale, thickness * 2.2);
        for (var i = 1; i <= ticks; i++)
        {
            var t = (double)i / (ticks + 1);
            var centre = new Point(start.X + direction.X * t, start.Y + direction.Y * t);
            geometry.Children.Add(new LineGeometry(
                new Point(centre.X - nx * half, centre.Y - ny * half),
                new Point(centre.X + nx * half, centre.Y + ny * half)));
        }
        DrawGeometryWithShadow(dc, geometry, null, MakePen(color, thickness, round: true),
            includeShadow ? ShadowPen(thickness) : null, thickness);
    }

    static void DrawFieldLine(DrawingContext dc, IReadOnlyList<Point> points, string? text, Color color,
        double thickness, double scale, bool includeShadow, bool dashed)
    {
        if (points.Count < 2) return;
        var start = points[0];
        var end = points[^1];
        if ((end - start).Length < 1) return;
        var geometry = new LineGeometry(start, end);
        var pen = MakePen(color, thickness, round: true, dashed: dashed);
        DrawGeometryWithShadow(dc, geometry, null, pen, includeShadow ? ShadowPen(thickness) : null, thickness);
        if (!string.IsNullOrWhiteSpace(text))
        {
            var mid = new Point((start.X + end.X) / 2, (start.Y + end.Y) / 2);
            DrawBadgeText(dc, text.Trim(), mid, color, scale * 0.85, includeShadow);
        }
    }

    // ---------- primitives ----------

    static void DrawGeometryWithShadow(DrawingContext dc, Geometry geometry, Brush? fill, Pen pen,
        Pen? shadow, double thickness)
    {
        if (shadow is not null && PenShadowSettings.Enabled && PenShadowSettings.Size > 0)
        {
            var surfaceWidth = CurrentSurface.Value.Width > 0 ? CurrentSurface.Value.Width : ReferenceWidth;
            var scale = Math.Clamp(surfaceWidth / ReferenceWidth, 0.25, 8.0);
            var offset = Math.Max(0.9, PenShadowSettings.Size * scale);
            dc.PushTransform(new TranslateTransform(offset, offset));
            dc.DrawGeometry(fill, shadow, geometry);
            dc.Pop();
        }
        dc.DrawGeometry(fill, pen, geometry);
    }

    static Pen MakePen(Color color, double thick, bool round, bool dashed = false)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, Math.Max(0.5, thick))
        {
            StartLineCap = round ? PenLineCap.Round : PenLineCap.Flat,
            EndLineCap = round ? PenLineCap.Round : PenLineCap.Flat,
            LineJoin = round ? PenLineJoin.Round : PenLineJoin.Miter
        };
        if (dashed) pen.DashStyle = new DashStyle([4, 2.5], 0);
        pen.Freeze();
        return pen;
    }

    static Pen? ShadowPen(double thickness, double opacity = 1.0)
    {
        if (!PenShadowSettings.Enabled || PenShadowSettings.Size <= 0) return null;
        var color = PenShadowSettings.Color;
        // Every tool's shadow is fully opaque so it reads as a solid broadcast offset, not a fade.
        return MakePen(Color.FromArgb(255, color.R, color.G, color.B), Math.Max(1, thickness * 1.08), round: true);
    }

    static StreamGeometry LineGeometry(IReadOnlyList<Point> points)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(points[0], false, false);
            if (points.Count > 2) ctx.PolyLineTo(points.Skip(1).ToList(), true, true);
            else if (points.Count == 2) ctx.LineTo(points[1], true, true);
        }
        geometry.Freeze();
        return geometry;
    }

    static Point PreviousDistinct(IReadOnlyList<Point> points, int index)
    {
        var tip = points[index];
        for (var i = index - 1; i >= 0; i--)
            if ((tip - points[i]).Length >= 4) return points[i];
        for (var i = index + 1; i < points.Count; i++)
            if ((points[i] - tip).Length >= 4) return points[i];
        return index == 0 ? points[^1] : points[0];
    }

    static void AddHead(GeometryGroup group, Point tip, Point from, double thickness)
    {
        var dx = tip.X - from.X;
        var dy = tip.Y - from.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1) return;
        var ux = dx / length;
        var uy = dy / length;
        var head = Math.Clamp(thickness * 4.5, 10, 52);
        head = Math.Min(head, length * 0.75);
        var baseX = tip.X - ux * head;
        var baseY = tip.Y - uy * head;
        var half = head * 0.42;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(tip, false, false);
            ctx.LineTo(new Point(baseX - uy * half, baseY + ux * half), true, true);
            ctx.LineTo(new Point(baseX + uy * half, baseY - ux * half), true, true);
            ctx.LineTo(tip, true, true);
        }
        geometry.Freeze();
        group.Children.Add(geometry);
    }

    static FormattedText MakeText(string text, double fontSize, Brush brush, FontWeight weight)
    {
        return new FormattedText(text ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal),
            fontSize, brush, 1.0);
    }

    static void DrawCenteredText(DrawingContext dc, string text, Point centre, Brush brush, double fontSize, FontWeight weight)
    {
        var formatted = MakeText(text, fontSize, brush, weight);
        dc.DrawText(formatted, new Point(centre.X - formatted.Width / 2, centre.Y - formatted.Height / 2));
    }

    static Brush ContrastText(Color background)
    {
        var luminance = (0.299 * background.R + 0.587 * background.G + 0.114 * background.B) / 255.0;
        return luminance > 0.58 ? Brushes.Black : Brushes.White;
    }

    static void DrawBadgeText(DrawingContext dc, string text, Point centre, Color color, double scale, bool includeShadow)
    {
        var fontSize = Math.Clamp(15 * scale, 10, 26);
        var formatted = MakeText(text, fontSize, Brushes.White, FontWeights.SemiBold);
        var width = formatted.Width + 12;
        var height = formatted.Height + 6;
        var box = new Rect(centre.X - width / 2, centre.Y - height / 2, width, height);
        var geometry = new RectangleGeometry(box, 4, 4);
        if (includeShadow && PenShadowSettings.Enabled && PenShadowSettings.Size > 0)
        {
            var surfaceWidth = CurrentSurface.Value.Width > 0 ? CurrentSurface.Value.Width : ReferenceWidth;
            var shadowOffset = Math.Max(0.9, PenShadowSettings.Size * Math.Clamp(surfaceWidth / ReferenceWidth, 0.25, 8.0));
            var shadowColor = PenShadowSettings.Color;
            dc.PushTransform(new TranslateTransform(shadowOffset, shadowOffset));
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(
                (byte)Math.Round(shadowColor.A * 0.7), shadowColor.R, shadowColor.G, shadowColor.B)), null, geometry);
            dc.Pop();
        }
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0xD0, 8, 12, 18)),
            MakePen(color, 1.2, round: true), geometry);
        dc.DrawText(formatted, new Point(box.X + 6, box.Y + 3));
    }
}
