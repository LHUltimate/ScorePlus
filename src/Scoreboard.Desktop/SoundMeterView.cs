using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Scoreboard.Desktop;

/// <summary>
/// A detailed stereo MASTER SOUND meter: L/R segmented peak bars on a dBFS scale, an inner RMS
/// bar, slow peak-hold markers, a clip latch and numeric peak/RMS readouts. It reads the shared
/// <see cref="SoundLevelMeter"/> master mix, so the main rail and every detached panel agree.
/// </summary>
public sealed class MasterSoundMeter : Grid
{
    const int SegmentCount = 36;
    const double FloorDb = -60;

    static readonly Brush Unlit = Frozen(Color.FromRgb(0x1B, 0x24, 0x30));
    static readonly Brush Green = Frozen(Color.FromRgb(0x38, 0xD7, 0xA3));
    static readonly Brush Amber = Frozen(Color.FromRgb(0xE8, 0xB2, 0x3A));
    static readonly Brush Red = Frozen(Color.FromRgb(0xFF, 0x6B, 0x6B));
    static readonly Brush ClipFill = Frozen(Color.FromRgb(0xB5, 0x2B, 0x32));
    static readonly Brush White = Frozen(Colors.White);

    readonly MeterRow _left = new("L");
    readonly MeterRow _right = new("R");
    readonly TextBlock _readout = new()
    {
        FontFamily = new FontFamily("Consolas"),
        FontSize = 10,
        FontWeight = FontWeights.Bold,
        Margin = new Thickness(0, 2, 0, 0),
        TextTrimming = TextTrimming.CharacterEllipsis,
        ToolTip = "Peak L/R and RMS in dBFS; 0 dBFS is full scale"
    };
    readonly Border _clipBadge;
    readonly TextBlock _clipText;
    readonly Canvas _scale = new() { Height = 12 };
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    bool _clipped;

    public MasterSoundMeter()
    {
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new DockPanel { LastChildFill = true };
        _clipText = new TextBlock { Text = "CLIP", FontSize = 8, FontWeight = FontWeights.Bold };
        _clipBadge = new Border
        {
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4, 1, 4, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Unlit,
            Child = _clipText
        };
        ThemeManager.SetSkipTheme(_clipBadge, true);
        ThemeManager.SetSkipTheme(_clipText, true);
        _clipText.Foreground = Unlit;
        // The clip badge appears only while a channel is clipping; otherwise it is an empty box.
        _clipBadge.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_clipBadge, Dock.Right);
        header.Children.Add(_clipBadge);
        var caption = new TextBlock
        {
            Text = "MASTER SOUND",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center
        };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        header.Children.Add(caption);
        Children.Add(header);

        var bars = new Grid { Margin = new Thickness(0, 5, 0, 0) };
        bars.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bars.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bars.Children.Add(_left.Row);
        Grid.SetRow(_right.Row, 1);
        bars.Children.Add(_right.Row);
        Grid.SetRow(bars, 1);
        Children.Add(bars);

        var scaleHost = new Grid { Margin = new Thickness(14, 1, 0, 0) };
        scaleHost.Children.Add(_scale);
        scaleHost.SizeChanged += (_, _) => BuildScale();
        _scale.SizeChanged += (_, _) => BuildScale();
        Grid.SetRow(scaleHost, 2);
        Children.Add(scaleHost);

        _readout.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        _readout.Opacity = 0.85;
        Grid.SetRow(_readout, 3);
        Children.Add(_readout);

        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { BuildScale(); _timer.Start(); Refresh(); };
        Unloaded += (_, _) => _timer.Stop();
    }

    /// <summary>Reads the master mix now and repaints the meter.</summary>
    public void Refresh()
    {
        if (!IsVisible) return;
        if (SoundLevelMeter.Suppressed)
        {
            _left.Update(0, 0, 0, false, _left.BarWidth);
            _right.Update(0, 0, 0, false, _right.BarWidth);
            _readout.Text = "SPEAKERS OFF";
            SetClip(false);
            return;
        }
        var reading = SoundLevelMeter.ReadMasterMetering();
        _left.Update(reading.PeakLeft, reading.RmsLeft, reading.HoldLeft, reading.ClipLeft, _left.BarWidth);
        _right.Update(reading.PeakRight, reading.RmsRight, reading.HoldRight, reading.ClipRight, _right.BarWidth);
        SetClip(reading.Clipped);
        if (!SoundLevelMeter.Available && reading.LoudestPeak <= 0)
        {
            _readout.Text = "NO OUTPUT";
            return;
        }
        _readout.Text = $"L {SoundLevelMeter.FormatDecibels(reading.PeakLeft)}  R {SoundLevelMeter.FormatDecibels(reading.PeakRight)}  RMS {SoundLevelMeter.FormatDecibels(reading.LoudestRms)} dBFS";
    }

    void SetClip(bool clipped)
    {
        if (clipped == _clipped) return;
        _clipped = clipped;
        _clipBadge.Background = clipped ? ClipFill : Unlit;
        _clipText.Foreground = clipped ? White : Unlit;
        _clipBadge.Visibility = clipped ? Visibility.Visible : Visibility.Collapsed;
    }

    void BuildScale()
    {
        var width = _scale.ActualWidth;
        _scale.Children.Clear();
        if (width < 20) return;
        foreach (var (db, label) in new[] { (0.0, "0"), (-10.0, "-10"), (-20.0, "-20"), (-30.0, "-30"), (-40.0, "-40"), (-50.0, "-50"), (FloorDb, "-60") })
        {
            var fraction = Math.Clamp((db - FloorDb) / -FloorDb, 0, 1);
            var x = fraction * width;
            var tick = new Rectangle { Width = 1, Height = 4, VerticalAlignment = VerticalAlignment.Top };
            tick.SetResourceReference(Shape.FillProperty, "OperatorBorderBrush");
            tick.Opacity = 0.7;
            Canvas.SetLeft(tick, Math.Clamp(x, 0, Math.Max(0, width - 1)));
            Canvas.SetTop(tick, 0);
            _scale.Children.Add(tick);
            var text = new TextBlock { Text = label, FontSize = 8, Opacity = 0.55 };
            text.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
            Canvas.SetLeft(text, Math.Clamp(x - (db == FloorDb ? 0 : db == 0 ? 14 : 8), 0, Math.Max(0, width - 22)));
            Canvas.SetTop(text, 3);
            _scale.Children.Add(text);
        }
    }

    static double LevelFraction(double level)
    {
        if (level <= 0.0005) return 0;
        var db = SoundLevelMeter.Decibels(level);
        return Math.Clamp((db - FloorDb) / -FloorDb, 0, 1);
    }

    static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    sealed class MeterRow
    {
        readonly Border[] _segments = new Border[SegmentCount];
        readonly Border _rms;
        readonly Border _hold;
        readonly TextBlock _label;
        readonly Grid _barHost;
        int _lit = -1;
        double _rmsWidth = -1;
        double _holdLeft = -1;

        public Grid Row { get; }

        public double BarWidth => _barHost.ActualWidth;

        public MeterRow(string label)
        {
            Row = new Grid { Height = 9, Margin = new Thickness(0, 0, 0, 2) };
            Row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            Row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _label = new TextBlock
            {
                Text = label,
                FontSize = 8,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            };
            _label.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
            _label.Opacity = 0.7;
            Row.Children.Add(_label);

            _barHost = new Grid { Height = 9, ClipToBounds = true };
            var segments = new UniformGrid { Columns = SegmentCount, VerticalAlignment = VerticalAlignment.Stretch };
            for (var index = 0; index < SegmentCount; index++)
            {
                var fraction = (index + 1) / (double)SegmentCount;
                var brush = fraction > 0.95 ? Red : fraction > 0.80 ? Amber : Green;
                var segment = new Border
                {
                    Background = Unlit,
                    CornerRadius = new CornerRadius(1),
                    Margin = new Thickness(0, 0, index == SegmentCount - 1 ? 0 : 1, 0),
                    Tag = brush
                };
                ThemeManager.SetSkipTheme(segment, true);
                _segments[index] = segment;
                segments.Children.Add(segment);
            }
            _barHost.Children.Add(segments);

            _rms = new Border
            {
                Height = 2,
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = White,
                Opacity = 0.85,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            ThemeManager.SetSkipTheme(_rms, true);
            _barHost.Children.Add(_rms);

            _hold = new Border
            {
                Width = 2,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = White,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            ThemeManager.SetSkipTheme(_hold, true);
            _barHost.Children.Add(_hold);

            Grid.SetColumn(_barHost, 1);
            Row.Children.Add(_barHost);
        }

        public void Update(double peak, double rms, double hold, bool clip, double width)
        {
            var lit = (int)Math.Round(LevelFraction(peak) * SegmentCount);
            if (lit != _lit)
            {
                _lit = lit;
                for (var index = 0; index < _segments.Length; index++)
                    _segments[index].Background = index < lit ? (Brush)_segments[index].Tag : Unlit;
            }
            if (width > 0)
            {
                var rmsWidth = Math.Round(width * LevelFraction(rms));
                if (Math.Abs(_rmsWidth - rmsWidth) > 0.5)
                {
                    _rmsWidth = rmsWidth;
                    _rms.Width = rmsWidth;
                    _rms.Visibility = rmsWidth > 0 ? Visibility.Visible : Visibility.Collapsed;
                }
                var holdLeft = hold <= 0 ? 0 : Math.Clamp(Math.Round(width * LevelFraction(hold)) - 1, 0, Math.Max(0, width - 2));
                if (hold <= 0)
                {
                    if (_hold.Visibility != Visibility.Collapsed) _hold.Visibility = Visibility.Collapsed;
                }
                else if (Math.Abs(_holdLeft - holdLeft) > 0.5 || _hold.Visibility != Visibility.Visible)
                {
                    _holdLeft = holdLeft;
                    _hold.Margin = new Thickness(holdLeft, 0, 0, 0);
                    _hold.Visibility = Visibility.Visible;
                }
                var holdBrush = clip ? Red : White;
                if (!ReferenceEquals(_hold.Background, holdBrush)) _hold.Background = holdBrush;
            }
        }
    }
}

/// <summary>
/// The master sound meter and show line from the main rail, packaged so a detached control panel can
/// carry the same thing. It reads the shared <see cref="SoundLevelMeter"/>, so every window shows the
/// same level instead of each opening its own capture.
/// </summary>
public sealed class SoundMeterView : Border
{
    readonly TextBlock _status = new()
    {
        Text = "STANDBY",
        FontSize = 10,
        FontWeight = FontWeights.Bold,
        TextTrimming = TextTrimming.CharacterEllipsis
    };
    readonly TextBlock _detail = new()
    {
        Text = "—",
        FontSize = 10,
        Margin = new Thickness(0, 3, 0, 0),
        TextWrapping = TextWrapping.Wrap
    };

    public SoundMeterView()
    {
        SetResourceReference(BackgroundProperty, "OperatorSurfaceBrush");
        SetResourceReference(BorderBrushProperty, "OperatorBorderBrush");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(9);
        Padding = new Thickness(10, 8, 10, 8);
        Margin = new Thickness(0, 0, 0, 9);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var meter = new MasterSoundMeter { VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(meter);

        var show = new StackPanel
        {
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 220
        };
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        _detail.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        _detail.Opacity = 0.7;
        show.Children.Add(_status);
        show.Children.Add(_detail);
        Grid.SetColumn(show, 1);
        grid.Children.Add(show);
        Child = grid;
    }

    /// <summary>What the show line reads: what is on air, and the score the audience is looking at.</summary>
    public void SetStatus(string status, string detail)
    {
        _status.Text = status;
        _detail.Text = detail;
    }
}
