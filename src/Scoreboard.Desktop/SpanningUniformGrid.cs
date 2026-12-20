using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Scoreboard.Desktop;

/// <summary>
/// A UniformGrid that honours a per-child span. The wall needs a quarter-screen tile beside a
/// quarter-of-a-quarter tile, which a plain UniformGrid cannot express because every cell is the
/// same size. Children still report Columns and Rows like a UniformGrid, so the rest of the wall
/// (including the size picker) keeps working.
/// </summary>
public sealed class SpanningUniformGrid : UniformGrid
{
    public static readonly DependencyProperty SpanProperty = DependencyProperty.RegisterAttached(
        "Span", typeof(int), typeof(SpanningUniformGrid),
        new FrameworkPropertyMetadata(1,
            FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static int GetSpan(DependencyObject element) => (int)element.GetValue(SpanProperty);

    public static void SetSpan(DependencyObject element, int value) =>
        element.SetValue(SpanProperty, Math.Clamp(value, 1, 4));

    static int SpanOf(UIElement child) => Math.Clamp(GetSpan(child), 1, 4);

    /// <summary>
    /// Places every child in the first free rectangular block of cells. Rows are unbounded here:
    /// the wall can always grow a row instead of stacking a tile over its neighbours. The result
    /// is the exact block (row, column, span) each child occupies.
    /// </summary>
    List<(UIElement Child, int Row, int Column, int Span)> Place(int columns)
    {
        var placed = new List<(UIElement, int, int, int)>();
        var occupied = new HashSet<(int Row, int Column)>();
        columns = Math.Max(1, columns);
        foreach (UIElement child in InternalChildren)
        {
            var span = Math.Min(SpanOf(child), columns);
            var found = false;
            for (var row = 0; !found; row++)
            {
                for (var column = 0; column + span <= columns; column++)
                {
                    var cells = (from r in Enumerable.Range(row, span)
                                 from c in Enumerable.Range(column, span)
                                 select (r, c)).ToArray();
                    if (cells.Any(cell => occupied.Contains(cell))) continue;
                    foreach (var cell in cells) occupied.Add(cell);
                    placed.Add((child, row, column, span));
                    found = true;
                    break;
                }
            }
        }
        return placed;
    }

    /// <summary>The number of rows needed to place these spans in the given number of columns.</summary>
    public static int RequiredRows(int columns, IEnumerable<int> spans, int minimumRows = 0)
    {
        columns = Math.Max(1, columns);
        var occupied = new HashSet<(int Row, int Column)>();
        var rows = Math.Max(0, minimumRows);
        foreach (var raw in spans ?? [])
        {
            var span = Math.Min(Math.Clamp(raw, 1, 4), columns);
            for (var row = 0; ; row++)
            {
                var placed = false;
                for (var column = 0; column + span <= columns; column++)
                {
                    var cells = (from r in Enumerable.Range(row, span)
                                 from c in Enumerable.Range(column, span)
                                 select (r, c)).ToArray();
                    if (cells.Any(cell => occupied.Contains(cell))) continue;
                    foreach (var cell in cells) occupied.Add(cell);
                    rows = Math.Max(rows, row + span);
                    placed = true;
                    break;
                }
                if (placed) break;
            }
        }
        return rows;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = InternalChildren.Count;
        if (count == 0) return default;
        var columns = Math.Max(1, Columns > 0 ? Columns : (int)Math.Ceiling(Math.Sqrt(count)));
        var placement = Place(columns);
        var neededRows = placement.Count == 0 ? 1 : placement.Max(item => item.Row + item.Span);
        var rows = Math.Max(1, Math.Max(Rows > 0 ? Rows : 0, neededRows));
        var width = double.IsInfinity(availableSize.Width) ? 640 : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? width * rows / columns : availableSize.Height;
        var cellWidth = width / columns;
        var cellHeight = height / rows;
        foreach (var (child, _, _, span) in placement)
            child.Measure(new Size(cellWidth * span, cellHeight * span));
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var count = InternalChildren.Count;
        if (count == 0) return finalSize;
        var columns = Math.Max(1, Columns > 0 ? Columns : (int)Math.Ceiling(Math.Sqrt(count)));
        var placement = Place(columns);
        var neededRows = placement.Count == 0 ? 1 : placement.Max(item => item.Row + item.Span);
        // A fixed Rows value is a minimum shape for the wall. If the tiles do not fit, grow rows
        // inside the same window instead of arranging over another tile.
        var rows = Math.Max(1, Math.Max(Rows > 0 ? Rows : 0, neededRows));
        var cellWidth = finalSize.Width / columns;
        var cellHeight = finalSize.Height / rows;
        foreach (var (child, row, column, span) in placement)
        {
            var rect = new Rect(column * cellWidth, row * cellHeight, cellWidth * span, cellHeight * span);
            child.Arrange(rect);
        }
        return finalSize;
    }
}
