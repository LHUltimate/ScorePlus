using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

public enum MultiviewSourceKind { ProgramPreview, AudienceOutput, Camera, Replay, Text, Blank, ClipFillA, ClipFillB, ReplayPreviewA, ReplayPreviewB, ClipFill, ReplayPreviewFill, CameraSwitchFill }

/// <summary>A flattened tile for the browser multiview. It carries the saved source, not the
/// desktop window's live controls, so a browser page can render the same wall without one open.</summary>
/// <summary>One wall as text, for a second window or a second machine.</summary>
public sealed class MultiviewWallMessage
{
    public int Columns { get; set; }
    /// <summary>Border gap between tiles in pixels; 0 removes the gap.</summary>
    public int BorderThickness { get; set; } = 4;
    /// <summary>Colour behind the tiles that shows through the gaps; empty uses the theme border colour.</summary>
    public string BorderColor { get; set; } = "";
    /// <summary>Optional photo behind the tiles that shows through the gaps; empty is a flat colour.</summary>
    public string BorderImagePath { get; set; } = "";
    /// <summary>Font family source for the tile name labels; empty uses Segoe UI.</summary>
    public string LabelFont { get; set; } = "";
    /// <summary>Size in pixels of the tile name labels (8–72). Zero or less means the default.</summary>
    public double LabelSize { get; set; } = MultiviewWindow.DefaultLabelSize;
    /// <summary>Where every tile's name sits, inside or outside the tile (TopLeft..OutsideBottomRight).</summary>
    public string LabelPosition { get; set; } = MultiviewWindow.DefaultLabelPosition;
    public List<MultiviewTileBinding> Tiles { get; set; } = [];
}

public sealed record MultiviewBrowserTile(
    string Kind, string Label, string DisplayId, string LayoutId, int CameraIndex,
    string Text = "", string TextColor = "", double TextSize = 0, bool TextBold = false,
    string TextBackground = "", string TextFont = "", bool TextBottom = false,
    bool TextTimecode = false, string TextTimecodeFormat = "", bool ShowTimecode = false,
    int TextReplayFill = -1, string Name = "", string FillColor = "", string FillImage = "");

/// <summary>One saved multiview tile. The source name is a string so old preference files stay readable.</summary>
public sealed class MultiviewTileBinding
{
    public string Source { get; set; } = "preview";
    /// <summary>Custom name shown on this tile's name plate; empty uses the source's own label.</summary>
    public string Name { get; set; } = "";
    public string DisplayId { get; set; } = "";
    public int CameraIndex { get; set; } = -1;
    /// <summary>A specific layout to show, even when it is not the one staged or on air. Empty follows the desk.</summary>
    public string LayoutId { get; set; } = "";
    /// <summary>How many base cells this one tile spans: 0 follows the wall's size, 1 is one cell,
    /// 2 makes this tile a 2×2 block. Tile size belongs to the tile, not only to the wall.</summary>
    public int Size { get; set; }
    /// <summary>Custom text shown by a Text tile.</summary>
    public string Text { get; set; } = "";
    /// <summary>Text colour as #RRGGBB or #AARRGGBB; empty uses the default light text.</summary>
    public string TextColor { get; set; } = "";
    /// <summary>Text size in pixels; 0 scales the text to fill the tile.</summary>
    public double TextSize { get; set; }
    public bool TextBold { get; set; }
    /// <summary>Background colour behind custom text as #RRGGBB or #AARRGGBB; empty keeps solid black.</summary>
    public string TextBackground { get; set; } = "";
    /// <summary>Font family for custom text; empty uses Segoe UI.</summary>
    public string TextFont { get; set; } = "";
    /// <summary>Show this text as a full-width banner along the bottom of the multiview instead of a tile cell.</summary>
    public bool TextBottom { get; set; }
    /// <summary>A Text tile shows the live time of day instead of its custom text.</summary>
    public bool TextTimecode { get; set; }
    /// <summary>Timecode format for a text timecode or a replay fill timecode tile: empty/Full, Seconds, Minutes, Twelve, TwelveSeconds or TwelveMinutes.</summary>
    public string TextTimecodeFormat { get; set; } = "";
    /// <summary>A Replay Switch fill tile shows the replay timecode on a corner plate.</summary>
    public bool ShowTimecode { get; set; }
    /// <summary>A Text tile timecode follows this Replay Switch fill (0..11 = A..L); -1 uses the
    /// live time of day.</summary>
    public int TextReplayFill { get; set; } = -1;
    /// <summary>Background colour for a blank/spacer tile or an empty fill tile.</summary>
    public string FillColor { get; set; } = "";
    /// <summary>Background image path for a blank/spacer tile or an empty fill tile.</summary>
    public string FillImage { get; set; } = "";

    public MultiviewTileBinding Copy() => new()
    {
        Source = Source,
        Name = Name ?? "",
        DisplayId = DisplayId ?? "",
        CameraIndex = CameraIndex,
        LayoutId = LayoutId ?? "",
        Size = Size,
        Text = Text ?? "",
        TextColor = TextColor ?? "",
        TextSize = TextSize,
        TextBold = TextBold,
        TextBackground = TextBackground ?? "",
        TextFont = TextFont ?? "",
        TextBottom = TextBottom,
        TextTimecode = TextTimecode,
        TextTimecodeFormat = TextTimecodeFormat ?? "",
        ShowTimecode = ShowTimecode,
        TextReplayFill = TextReplayFill,
        FillColor = FillColor ?? "",
        FillImage = FillImage ?? ""
    };
}

/// <summary>
/// A custom multiview wall. Every tile chooses its own source: a staged program preview for any
/// display, that display's published audience picture, any live camera, the replay monitor, or a
/// blank placeholder. The tile list belongs to the operator's preferences, so a show can leave a
/// preview beside the program and still see every camera.
/// </summary>
public sealed class MultiviewWindow : Window
{
    /// <summary>The last wall opened, used to make an identical second or third one.</summary>
    static Func<MultiviewWindow>? _factory;

    /// <summary>Every open wall, so a wall sent from another machine reaches all of them.</summary>
    static readonly List<MultiviewWindow> OpenWalls = [];

    /// <summary>Raised with the wall as text after any change, for a sync transport to pass on.
    /// Nothing in this file sends it; the node service can subscribe when it is available.</summary>
    public static event Action<string>? WallChanged;

    /// <summary>Opens another multiview beside the ones already open. A new wall starts from the
    /// saved preference wall, then keeps its own tiles and column choice: edits, imports and
    /// exports in one window never reach the others.</summary>
    public static MultiviewWindow? OpenAnother()
    {
        if (_factory is null) return null;
        var window = _factory();
        window.Show();
        return window;
    }

    sealed class TileConfig
    {
        public MultiviewSourceKind Kind { get; set; }
        /// <summary>Custom name shown on this tile's name plate; empty uses the source's own label.</summary>
        public string Name { get; set; } = "";
        /// <summary>Zero-based fill for a Live Clips, Replay Switch or Camera Switch fill source (A=0..L=11).</summary>
        public int FillIndex { get; set; } = -1;
        public string DisplayId { get; set; } = "";
        public int CameraIndex { get; set; } = -1;
        public string LayoutId { get; set; } = "";
        public int Size { get; set; }
        public string Text { get; set; } = "";
        public string TextColor { get; set; } = "";
        public double TextSize { get; set; }
        public bool TextBold { get; set; }
        public string TextBackground { get; set; } = "";
        public string TextFont { get; set; } = "";
        public bool TextBottom { get; set; }
        public bool TextTimecode { get; set; }
        public string TextTimecodeFormat { get; set; } = "";
        public bool ShowTimecode { get; set; }
        public int TextReplayFill { get; set; } = -1;
        public string FillColor { get; set; } = "";
        public string FillImage { get; set; } = "";
    }

    sealed record TileSizeChoice(int Span, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record TimecodeFormatChoice(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    static readonly TimecodeFormatChoice[] TimecodeFormatChoices =
    [
        new("", "Full · HH:MM:SS:TT"),
        new("Seconds", "HH:MM:SS"),
        new("Minutes", "HH:MM"),
        new("Twelve", "12-hour · HH:MM:SS:TT AM/PM"),
        new("TwelveSeconds", "12-hour · HH:MM:SS AM/PM"),
        new("TwelveMinutes", "12-hour · HH:MM AM/PM")
    ];

    sealed record SourceChoice(MultiviewSourceKind Kind, string DisplayId, int CameraIndex, string Label, string LayoutId = "", int FillIndex = -1)
    {
        public override string ToString() => Label;
    }

    sealed record ReplayFillChoice(int Fill, string Label)
    {
        public override string ToString() => Label;
    }

    static readonly ReplayFillChoice[] TextReplayFillChoices =
    [
        new(-1, "Live clock (time of day)"),
        ..Enumerable.Range(0, MaxFills).Select(fill => new ReplayFillChoice(fill, $"Replay Switch · Fill {FillLetter(fill)}"))
    ];

    static int NormalizeTextReplayFill(int fill) => fill is >= 0 and < MaxFills ? fill : -1;

    const int MaxFills = 12;

    static string FillLetter(int fill) => ((char)('A' + Math.Clamp(fill, 0, MaxFills - 1))).ToString();

    static bool IsFillKind(MultiviewSourceKind kind) =>
        kind is MultiviewSourceKind.ClipFillA or MultiviewSourceKind.ClipFillB
            or MultiviewSourceKind.ReplayPreviewA or MultiviewSourceKind.ReplayPreviewB
            or MultiviewSourceKind.ClipFill or MultiviewSourceKind.ReplayPreviewFill
            or MultiviewSourceKind.CameraSwitchFill;

    static int EffectiveFill(MultiviewSourceKind kind, int fillIndex) => kind switch
    {
        MultiviewSourceKind.ClipFillA or MultiviewSourceKind.ReplayPreviewA => 0,
        MultiviewSourceKind.ClipFillB or MultiviewSourceKind.ReplayPreviewB => 1,
        MultiviewSourceKind.ClipFill or MultiviewSourceKind.ReplayPreviewFill or MultiviewSourceKind.CameraSwitchFill
            => Math.Clamp(fillIndex, 0, MaxFills - 1),
        _ => -1
    };

    static bool TryParseFill(string text, string prefix, out int fill)
    {
        fill = -1;
        if (!text.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var tail = text[prefix.Length..];
        if (tail.Length != 1) return false;
        var index = char.ToLowerInvariant(tail[0]) - 'a';
        if (index < 0 || index >= MaxFills) return false;
        fill = index;
        return true;
    }

    static string SourceName(MultiviewSourceKind kind, int fillIndex = -1) => kind switch
    {
        MultiviewSourceKind.ProgramPreview => "preview",
        MultiviewSourceKind.AudienceOutput => "audience",
        MultiviewSourceKind.Camera => "camera",
        MultiviewSourceKind.Replay => "replay",
        MultiviewSourceKind.ClipFillA => "clips-a",
        MultiviewSourceKind.ClipFillB => "clips-b",
        MultiviewSourceKind.ReplayPreviewA => "replay-a",
        MultiviewSourceKind.ReplayPreviewB => "replay-b",
        MultiviewSourceKind.ClipFill => "clips-" + FillLetter(fillIndex).ToLowerInvariant(),
        MultiviewSourceKind.ReplayPreviewFill => "replay-" + FillLetter(fillIndex).ToLowerInvariant(),
        MultiviewSourceKind.CameraSwitchFill => "camera-" + FillLetter(fillIndex).ToLowerInvariant(),
        MultiviewSourceKind.Text => "text",
        _ => "blank"
    };

    static MultiviewSourceKind ParseSource(string? source, out int fillIndex)
    {
        fillIndex = -1;
        var text = (source ?? "").Trim().ToLowerInvariant();
        if (TryParseFill(text, "clips-", out fillIndex) || TryParseFill(text, "clip-fill-", out fillIndex)
            || TryParseFill(text, "clipsfill-", out fillIndex))
            return fillIndex switch
            {
                0 => MultiviewSourceKind.ClipFillA,
                1 => MultiviewSourceKind.ClipFillB,
                _ => MultiviewSourceKind.ClipFill
            };
        if (TryParseFill(text, "replay-", out fillIndex) || TryParseFill(text, "replay-preview-", out fillIndex)
            || TryParseFill(text, "replaypreview-", out fillIndex))
            return fillIndex switch
            {
                0 => MultiviewSourceKind.ReplayPreviewA,
                1 => MultiviewSourceKind.ReplayPreviewB,
                _ => MultiviewSourceKind.ReplayPreviewFill
            };
        if (TryParseFill(text, "camera-", out fillIndex) || TryParseFill(text, "camera-switch-", out fillIndex)
            || TryParseFill(text, "cameraswitch-", out fillIndex))
            return MultiviewSourceKind.CameraSwitchFill;
        return text switch
        {
            "preview" or "program" => MultiviewSourceKind.ProgramPreview,
            "audience" or "output" => MultiviewSourceKind.AudienceOutput,
            "camera" => MultiviewSourceKind.Camera,
            "replay" => MultiviewSourceKind.Replay,
            "text" or "title" or "caption" => MultiviewSourceKind.Text,
            _ => MultiviewSourceKind.Blank
        };
    }

    static MultiviewSourceKind ParseSource(string? source) => ParseSource(source, out _);

    static string FillSourceLabel(MultiviewSourceKind kind, int fillIndex)
    {
        var letter = FillLetter(fillIndex);
        return kind switch
        {
            MultiviewSourceKind.ClipFillA or MultiviewSourceKind.ClipFillB => $"CLIPS · FILL {letter}",
            MultiviewSourceKind.ClipFill => $"LIVE CLIPS · FILL {letter}",
            MultiviewSourceKind.ReplayPreviewA or MultiviewSourceKind.ReplayPreviewB => $"REPLAY PREVIEW · FILL {letter}",
            MultiviewSourceKind.ReplayPreviewFill => $"REPLAY SWITCH · FILL {letter}",
            MultiviewSourceKind.CameraSwitchFill => $"CAMERA SWITCH · FILL {letter}",
            _ => ""
        };
    }

    readonly MediaSession _session;
    readonly UserPreferences _preferences;
    readonly ScorebugCatalog _catalog;
    readonly GameEngine _engine;
    readonly GameEngine _publishedEngine;
    readonly ProgramSelection _program;
    readonly AutomationRuntime _automation;
    readonly MediaPlayback _playback;

    readonly WrapPanel _panel = new() { Margin = new Thickness(8) };
    // The wall itself: one UniformGrid stretching every camera to fill the window with no chrome.
    readonly Grid _wall = new() { Background = Brushes.Black, ClipToBounds = true };
    readonly SpanningUniformGrid _wallTiles = new();
    // Text tiles marked bottom dock here as a strip along the bottom edge of the wall, above the
    // tiles, instead of taking a cell in the grid. Several bottom tiles sit side by side and wrap
    // onto the next line when the wall has fewer columns.
    readonly Grid _bottomBanner = new()
    {
        VerticalAlignment = VerticalAlignment.Bottom,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Visibility = Visibility.Collapsed
    };
    readonly DockPanel _editorChrome = new() { Visibility = Visibility.Collapsed };
    readonly Button _editButton = new()
    {
        Content = "✎",
        Width = 38,
        Height = 34,
        Padding = new Thickness(0),
        FontSize = 16,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(8),
        ToolTip = "Edit multiview tiles"
    };
    bool _editing;
    readonly TextBlock _title = new()
    {
        Text = "MULTIVIEW",
        FontSize = 15,
        FontWeight = FontWeights.Bold,
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly TextBlock _status = new()
    {
        FontSize = 11,
        Margin = new Thickness(14, 2, 14, 8),
        TextWrapping = TextWrapping.Wrap,
        Text = "Choose a source in each tile. Add or remove tiles to build the wall you need."
    };
    readonly CheckBox _labelsToggle = new()
    {
        Content = "Show source names on tiles",
        Foreground = Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 10, 0)
    };
    readonly ComboBox _sizeBox = new()
    {
        Width = 196,
        MinHeight = 30,
        Margin = new Thickness(0, 0, 8, 0),
        ToolTip = "How much of the screen one source uses"
    };
    readonly TextBlock _borderLabel = new() { Text = "TILE BORDERS", FontSize = 9, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0) };
    readonly TextBox _borderThicknessBox = new() { Width = 44, MinHeight = 28, FontSize = 11, TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Thickness of the border gap between tiles, in pixels (0–64)" };
    Button? _doneEditButton;
    bool _committingBorderThickness;
    readonly TextBlock _borderPxLabel = new() { Text = "px", FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
    readonly Border _borderColorChip = new() { Width = 16, Height = 16, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0), IsHitTestVisible = false };
    readonly TextBlock _borderColorText = new() { FontSize = 10, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _borderPhotoClear = new() { Content = "Remove photo", MinHeight = 28, Padding = new Thickness(9, 0, 9, 0), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Remove the photo behind the tiles and use the border colour again" };
    readonly TextBlock _borderPhotoText = new() { FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    readonly CheckBox _soundToggle = new()
    {
        Content = "Sound bars on cameras with a microphone",
        Foreground = Brushes.White,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 10, 0),
        ToolTip = "Draw a live level bar beside a camera tile whose camera names a microphone in the media dock"
    };
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(400) };
    // Timecode changes faster than the wall tick. This timer updates only the registered timecode
    // text blocks (live text tiles and replay fill plates), so the rest of the wall is not touched.
    readonly DispatcherTimer _timecodeTick = new() { Interval = TimeSpan.FromMilliseconds(50) };
    readonly List<(TextBlock Block, Func<string> Text)> _timecodeUpdaters = [];
    readonly List<(TextBlock Block, Func<string> Text)> _bannerTimecodeUpdaters = [];
    // The wall repaints two and a half times a second, which is plenty for pictures and far too
    // coarse for a level meter: the bars get their own faster clock so they track a voice.
    readonly DispatcherTimer _meterTick = new() { Interval = TimeSpan.FromMilliseconds(50) };
    // Five still seconds hide the pencil, as on a television overlay.
    readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromSeconds(5) };
    readonly List<TileConfig> _tiles = [];
    readonly List<ScorebugCanvasView> _canvasViews = [];
    // Program preview tiles draw the working (preview) game and staged layout, so they refresh
    // when the working engine or an automation rule changes instead of waiting for a program take.
    readonly List<ScorebugCanvasView> _programPreviewViews = [];
    // Updaters for the shared feed tiles (Live Clips fills and Replay Switch previews). They stay
    // subscribed to the buses through the buses' Changed events and are rebuilt with the wall.
    readonly List<Action> _feedUpdaters = [];
    bool _programRefreshQueued;
    readonly List<(CameraFeed Feed, Action<BitmapSource> Handler)> _cameraHandlers = [];
    string _signature = "";
        bool _rendering;
    const string TileDragFormat = "ScorePlus.Multiview.TileIndex";
    Border? _dropBorder;
    Brush? _dropOriginalBorder;
    Brush? _dropOriginalBackground;
    bool _showLabels;
    int _focusedIndex;
    // This window's own DEFAULT CELL column choice (0 automatic, 2 or 4 fixed columns). A second
    // or third wall keeps its own choice instead of following the first window.
    int _columns;
    // This window's own tile border look: gap thickness, colour behind the tiles, and an optional
    // photo behind the tiles. Only the first open wall writes these to preferences and wall files.
    int _borderThickness = 4;
    string _borderColor = "";
    string _borderImagePath = "";
    // Guards the size picker while its selection is set from code (import, shared wall, inbox).
    // Name-plate look for the whole wall: chosen font family and size. The defaults are larger
    // than the old 11 px plate so source names read from across a control room.
    public const double DefaultLabelSize = 22;
    public const double MinLabelSize = 8;
    public const double MaxLabelSize = 72;
    public const string DefaultLabelPosition = "BottomLeft";
    string _labelFont = "";
    double _labelSize = DefaultLabelSize;
    string _labelPosition = DefaultLabelPosition;

    sealed record LabelPositionChoice(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    static readonly LabelPositionChoice[] LabelPositionChoices =
    [
        new("TopLeft", "Top left · inside"),
        new("TopCenter", "Top center · inside"),
        new("TopRight", "Top right · inside"),
        new("BottomLeft", "Bottom left · inside"),
        new("BottomCenter", "Bottom center · inside"),
        new("BottomRight", "Bottom right · inside"),
        new("OutsideTopLeft", "Top left · outside"),
        new("OutsideTopCenter", "Top center · outside"),
        new("OutsideTopRight", "Top right · outside"),
        new("OutsideBottomLeft", "Bottom left · outside"),
        new("OutsideBottomCenter", "Bottom center · outside"),
        new("OutsideBottomRight", "Bottom right · outside")
    ];
    readonly ComboBox _labelPositionBox = new()
    {
        FontSize = 11,
        MinHeight = 28,
        Width = 180,
        Margin = new Thickness(0, 0, 0, 0),
        VerticalContentAlignment = VerticalAlignment.Center,
        ItemsSource = LabelPositionChoices,
        DisplayMemberPath = nameof(LabelPositionChoice.Label),
        ToolTip = "Where each tile's name sits. Outside placements keep the name off the picture."
    };
    bool _labelPositionBoxLoading;
    readonly ComboBox _labelFontBox = new()
    {
        IsEditable = true,
        FontSize = 11,
        MinHeight = 28,
        Width = 190,
        Margin = new Thickness(0, 0, 6, 0),
        VerticalContentAlignment = VerticalAlignment.Center,
        ItemsSource = FontCatalog.All,
        ToolTip = "Font family for the tile name labels. Empty uses Segoe UI."
    };
    readonly TextBox _labelSizeBox = new()
    {
        Width = 44,
        MinHeight = 28,
        FontSize = 11,
        TextAlignment = TextAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 4, 0),
        ToolTip = $"Name-label size in pixels ({MinLabelSize:0}–{MaxLabelSize:0})"
    };
    bool _sizeBoxLoading;
    bool _maximized;
    /// <summary>Off after Escape, so the wall is a clean picture with no green outline on it.</summary>
    bool _showSelection = true;
    // Sound meters beside camera tiles. Each entry is a camera item and its stereo meter.
    readonly List<(MediaEntry Camera, TileSoundMeter Meter)> _meters = [];

    // Replay is a single view that can be moved between tiles; recreating it mid-replay dropped
    // the decoded frame and made the preview go black.
    readonly TextBlock _replayTitle = new()
    {
        Text = "REPLAY",
        FontSize = 9,
        FontWeight = FontWeights.Bold,
        Margin = new Thickness(6, 3, 6, 3)
    };
    readonly Image _replayMirror = new() { Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
    readonly Image _replayPicture = new() { Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
    readonly TextBlock _replayHint = new()
    {
        Text = "Press Replay in the media dock to review a camera.",
        FontSize = 11,
        TextWrapping = TextWrapping.Wrap,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(12)
    };
    readonly Grid _replayBody = new();
    int _mirrorIndex = -1;
    CameraFeed? _mirrorFeed;
    Action<BitmapSource>? _mirrorHandler;
    ReplayFeed? _replayFeed;

    Brush _windowBrush = Brushes.Black;
    Brush _surfaceBrush = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14));
    Brush _borderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0x38, 0x38));
    static readonly Brush _accentBrush = Solid("#38D7A3");
    Brush _textBrush = Brushes.White;
    Brush _mutedBrush = new SolidColorBrush(Color.FromRgb(0xB0, 0xB0, 0xB0));

    public MultiviewWindow(MediaSession session, UserPreferences preferences, ScorebugCatalog catalog,
        GameEngine engine, GameEngine publishedEngine, ProgramSelection program,
        AutomationRuntime automation, MediaPlayback playback)
    {
        _session = session;
        _preferences = preferences;
        _catalog = catalog;
        _engine = engine;
        _publishedEngine = publishedEngine;
        _program = program;
        _automation = automation;
        _playback = playback;
        _columns = preferences.MultiviewColumns is 2 or 4 ? preferences.MultiviewColumns : 0;
        _labelFont = NormalizeFontName(preferences.MultiviewLabelFont);
        _labelSize = NormalizeLabelSize(preferences.MultiviewLabelSize);
        _labelPosition = NormalizeLabelPosition(preferences.MultiviewLabelPosition);
        _borderThickness = NormalizeBorderThickness(preferences.MultiviewBorderThickness);
        _borderColor = NormalizeBorderColor(preferences.MultiviewBorderColor);
        _borderImagePath = NormalizeBorderImagePath(preferences.MultiviewBorderImagePath);
        // This is the recipe for an identical wall: another window needs no extra arguments.
        _factory = () => new MultiviewWindow(session, preferences, catalog, engine, publishedEngine, program, automation, playback);
        OpenWalls.Add(this);
        Closed += (_, _) => OpenWalls.Remove(this);

        Title = "ScorePlus — Multiview";
        Width = 1320;
        Height = 820;
        Focusable = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _showLabels = preferences.MultiviewShowLabels;
        _labelsToggle.IsChecked = _showLabels;
        _labelsToggle.Checked += (_, _) => SetLabels(true);
        _labelsToggle.Unchecked += (_, _) => SetLabels(false);
        _soundToggle.IsChecked = preferences.MultiviewCameraSoundBars;
        _soundToggle.Checked += (_, _) => SetSoundBars(true);
        _soundToggle.Unchecked += (_, _) => SetSoundBars(false);
        Content = BuildChrome();
        WindowOwnerGuard.Attach(this);
        _wall.SizeChanged += (_, _) => UpdateWallColumns();
        ApplyPalette(preferences.Theme);
        BuildReplayBody();
        LoadTiles();
        _signature = BuildSignature();

        SyncReplayFeed();
        _program.Changed += ProgramChanged;
        _engine.Changed += WorkingEngineChanged;
        _automation.Changed += WorkingEngineChanged;
        LiveClipsBus.Shared.Changed += FeedsChanged;
        LiveClipsBus.Shared.PictureChanged += FeedsChanged;
        ReplaySwitchBus.Shared.Changed += FeedsChanged;
        CameraSwitchBus.Shared.Changed += FeedsChanged;
        CameraSwitchBus.Shared.PictureChanged += FeedsChanged;
        RenderTiles();
        _tick.Tick += (_, _) => Refresh();
        _tick.Start();
        _timecodeTick.Tick += (_, _) => UpdateTimecodes();
        _timecodeTick.Start();
        _meterTick.Tick += (_, _) => UpdateMeters();
        _meterTick.Start();
        _idle.Tick += (_, _) => HideEditButton();
        PreviewMouseMove += (_, _) => ShowEditButton();
        ShowEditButton();
        Closed += (_, _) => Shutdown();
        ThemeManager.Apply(this, preferences.Theme);
        ApplyPalette(preferences.Theme);
        // The window-wide theme pass runs on Loaded and paints every TextBlock; re-apply the few
        // bespoke pieces afterwards so the title and hint never wash out into the black wall.
        // Only the first open wall follows the shared inbox; a second window keeps its own wall.
        Loaded += (_, _) => { ApplyPalette(preferences.Theme); Focus(); if (IsPrimary) ApplyWallInbox(); };
    }

    UIElement BuildChrome()
    {
        var root = new Grid();
        // The bottom banner is its own row, so a docked text strip makes room for itself instead
        // of covering the bottom of the tiles.
        _wall.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _wall.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_wallTiles, 0);
        Grid.SetRow(_bottomBanner, 1);
        _wall.Children.Add(_wallTiles);
        _wall.Children.Add(_bottomBanner);
        root.Children.Add(_wall);
        var header = new DockPanel { Margin = new Thickness(14, 11, 14, 0), LastChildFill = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var done = new Button
        {
            Content = "✓ Done",
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Close the edit menu and show the camera wall"
        };
        done.Click += (_, _) => ToggleEditing();
        _doneEditButton = done;
        var add = new Button
        {
            Content = "+ Add tile",
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Add another preview, audience, camera or replay tile"
        };
        add.Click += (_, _) => AddTile();
        var reset = new Button
        {
            Content = "Reset wall",
            Padding = new Thickness(12, 6, 12, 6),
            ToolTip = "Restore the default preview, audience, replay and camera tiles"
        };
        reset.Click += (_, _) => ResetTiles();
        var addText = new Button
        {
            Content = "+ Text tile",
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Add a tile that shows custom text"
        };
        addText.Click += (_, _) => AddTextTile();
        actions.Children.Add(done);
        actions.Children.Add(add);
        actions.Children.Add(addText);
        actions.Children.Add(reset);
        actions.Children.Add(_labelsToggle);
        actions.Children.Add(_soundToggle);
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        header.Children.Add(_title);

        // Layout files get their own row. Keeping them beside Add/Reset was what clipped the
        // save control into the reset button on a narrow or scaled window.
        var layoutActions = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(14, 0, 14, 8),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        var saveLayout = new Button
        {
            Content = "Save .spml",
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Save every tile, display and camera choice as a ScorePlus Multiview Layout"
        };
        saveLayout.Click += (_, _) => SaveLayoutFile();
        var importLayout = new Button
        {
            Content = "Import .spml",
            Padding = new Thickness(12, 6, 12, 6),
            ToolTip = "Replace this wall with a saved ScorePlus Multiview Layout"
        };
        importLayout.Click += (_, _) => ImportLayoutFile();
        var another = new Button
        {
            Content = "New window",
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Open another multiview beside this one. The new window starts from the saved wall and then keeps its own tiles."
        };
        another.Click += (_, _) => OpenAnother();
        layoutActions.Children.Add(saveLayout);
        layoutActions.Children.Add(importLayout);
        layoutActions.Children.Add(another);
        var sizeLabel = new TextBlock
        {
            Text = "DEFAULT CELL", FontSize = 9, FontWeight = FontWeights.Bold,
            Foreground = _mutedBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0)
        };
        layoutActions.Children.Add(sizeLabel);
        _sizeBox.ItemsSource = new[]
        {
            new SizeChoice(0, "Automatic · fill the window"),
            new SizeChoice(2, "Quarter screen · 2 × 2"),
            new SizeChoice(4, "Quarter of a quarter · 4 × 4")
        };
        SelectSizeChoice(_columns);
        _sizeBox.SelectionChanged += (_, _) =>
        {
            if (_sizeBoxLoading) return;
            if (_sizeBox.SelectedItem is not SizeChoice choice) return;
            if (choice.Columns == _columns) return;
            _columns = choice.Columns;
            if (IsPrimary)
            {
                _preferences.MultiviewColumns = choice.Columns;
                PreferencesStore.Save(_preferences);
            }
            UpdateWallColumns();
            BuildBottomBanner();
        };
        layoutActions.Children.Add(_sizeBox);

        var borderActions = BuildBorderControls();
        var labelActions = BuildLabelControls();
        var top = new StackPanel();
        top.Children.Add(header);
        top.Children.Add(layoutActions);
        top.Children.Add(borderActions);
        top.Children.Add(labelActions);
        DockPanel.SetDock(top, Dock.Top);
        _editorChrome.Children.Add(top);

        DockPanel.SetDock(_status, Dock.Top);
        _editorChrome.Children.Add(_status);
        _editorChrome.Children.Add(new ScrollViewer
        {
            Content = _panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        root.Children.Add(_editorChrome);
        _editButton.Click += (_, _) => ToggleEditing();
        Panel.SetZIndex(_editButton, 20);
        root.Children.Add(_editButton);
        return root;
    }

    /// <summary>The wall border controls: gap thickness, colour behind the tiles, and a photo
    /// behind the tiles that shows through the gaps. Sits under the default-cell row in the
    /// edit menu; the wall itself updates when Done shows it again.</summary>
    UIElement BuildBorderControls()
    {
        _borderThicknessBox.Text = _borderThickness.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _borderThicknessBox.LostKeyboardFocus += (_, _) => CommitBorderThickness();
        _borderThicknessBox.GotKeyboardFocus += (_, _) => _borderThicknessBox.SelectAll();
        ThemeManager.SetSkipTheme(_borderColorChip, true);
        var colorPick = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _borderColorChip, _borderColorText }
            },
            MinHeight = 28,
            Padding = new Thickness(7, 0, 9, 0),
            Margin = new Thickness(6, 0, 0, 0),
            ToolTip = "Choose the color shown between the tiles"
        };
        colorPick.Click += (_, _) =>
        {
            var initial = _borderColor.Length > 0 ? _borderColor : "#383838";
            if (ColorPickerWindow.Pick(this, initial) is not string picked) return;
            SetBorderColor(picked);
        };
        var themeColor = new Button
        {
            Content = "Theme color",
            MinHeight = 28,
            Padding = new Thickness(9, 0, 9, 0),
            Margin = new Thickness(6, 0, 0, 0),
            ToolTip = "Use the selected theme's border color between the tiles"
        };
        themeColor.Click += (_, _) => SetBorderColor("");
        var photoPick = new Button
        {
            Content = "Choose photo…",
            MinHeight = 28,
            Padding = new Thickness(9, 0, 9, 0),
            Margin = new Thickness(10, 0, 0, 0),
            ToolTip = "Choose a photo to sit behind all tiles; the border gaps show part of it"
        };
        photoPick.Click += (_, _) => PickBorderPhoto();
        _borderPhotoClear.Click += (_, _) => SetBorderPhoto("");
        var panel = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(14, 0, 14, 8),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        panel.Children.Add(_borderLabel);
        panel.Children.Add(_borderThicknessBox);
        panel.Children.Add(_borderPxLabel);
        panel.Children.Add(colorPick);
        panel.Children.Add(themeColor);
        panel.Children.Add(photoPick);
        panel.Children.Add(_borderPhotoClear);
        panel.Children.Add(_borderPhotoText);
        RefreshBorderChrome();
        return panel;
    }

    /// <summary>The name-label controls: chosen font family and size for every tile's name plate.
    /// Sits under the border controls in the edit menu; changes save at once and repaint the wall.</summary>
    UIElement BuildLabelControls()
    {
        _labelFontBox.SelectionChanged += (_, _) => ApplyLabelFont();
        _labelFontBox.LostFocus += (_, _) => ApplyLabelFont();
        _labelFontBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { ApplyLabelFont(); e.Handled = true; } };
        _labelPositionBox.SelectionChanged += (_, _) =>
        {
            if (_rendering || _labelPositionBoxLoading) return;
            if (_labelPositionBox.SelectedItem is not LabelPositionChoice choice) return;
            var next = NormalizeLabelPosition(choice.Value);
            if (string.Equals(next, _labelPosition, StringComparison.Ordinal)) return;
            _labelPosition = next;
            SaveTiles();
            // Let the drop-down close before the wall is rebuilt underneath it.
            Dispatcher.BeginInvoke(new Action(RenderTiles));
        };
        _labelSizeBox.LostKeyboardFocus += (_, _) => ApplyLabelSize();
        _labelSizeBox.GotKeyboardFocus += (_, _) => _labelSizeBox.SelectAll();
        _labelSizeBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                ApplyLabelSize();
                e.Handled = true;
                Keyboard.ClearFocus();
            }
            else if (e.Key == Key.Escape)
            {
                _labelSizeBox.Text = _labelSize.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                e.Handled = true;
                Keyboard.ClearFocus();
            }
        };
        RefreshLabelControls();
        var panel = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(14, 0, 14, 8),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        panel.Children.Add(new TextBlock
        {
            Text = "LABELS", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = _mutedBrush,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
        });
        panel.Children.Add(_labelFontBox);
        panel.Children.Add(new TextBlock
        {
            Text = "SIZE", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = _mutedBrush,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0)
        });
        panel.Children.Add(_labelSizeBox);
        panel.Children.Add(new TextBlock
        {
            Text = "px", FontSize = 10, Foreground = _mutedBrush, VerticalAlignment = VerticalAlignment.Center
        });
        panel.Children.Add(new TextBlock
        {
            Text = "POSITION", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = _mutedBrush,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0)
        });
        panel.Children.Add(_labelPositionBox);
        return panel;
    }

    void RefreshLabelControls()
    {
        if (!_labelFontBox.IsKeyboardFocusWithin)
            _labelFontBox.Text = _labelFont.Length > 0 ? FontCatalog.ChoiceFor(_labelFont).Label : "";
        if (!_labelSizeBox.IsKeyboardFocusWithin)
            _labelSizeBox.Text = _labelSize.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        _labelPositionBoxLoading = true;
        try
        {
            _labelPositionBox.SelectedItem = LabelPositionChoices.FirstOrDefault(choice =>
                string.Equals(choice.Value, _labelPosition, StringComparison.Ordinal));
        }
        finally { _labelPositionBoxLoading = false; }
    }

    void ApplyLabelFont()
    {
        if (_rendering) return;
        var typedText = _labelFontBox.Text ?? "";
        var value = _labelFontBox.SelectedItem is FontChoice selected
            && (typedText.Trim().Length == 0 || string.Equals(typedText.Trim(), selected.ToString(), StringComparison.OrdinalIgnoreCase))
            ? selected.Source
            : ResolveTypedFont(typedText);
        value = NormalizeFontName(value);
        if (string.Equals(value, _labelFont, StringComparison.Ordinal)) return;
        _labelFont = value;
        SaveTiles();
        // Let the font drop-down close before the wall is rebuilt underneath it.
        Dispatcher.BeginInvoke(new Action(RenderTiles));
    }

    void ApplyLabelSize()
    {
        if (_rendering) return;
        var parsed = double.TryParse(_labelSizeBox.Text.Trim(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : _labelSize;
        var next = NormalizeLabelSize(parsed);
        _labelSizeBox.Text = next.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        if (Math.Abs(next - _labelSize) < 0.001) return;
        _labelSize = next;
        SaveTiles();
        RenderTiles();
    }

    public static double NormalizeLabelSize(double value) =>
        double.IsFinite(value) && value > 0 ? Math.Clamp(value, MinLabelSize, MaxLabelSize) : DefaultLabelSize;

    /// <summary>Canonical wall label position: inside or outside at top/bottom left/center/right.</summary>
    public static string NormalizeLabelPosition(string? value)
    {
        var compact = (value ?? "").Trim().Replace(" ", "").Replace("-", "").Replace("_", "").ToLowerInvariant();
        return compact switch
        {
            "topleft" => "TopLeft",
            "topcenter" or "topmiddle" => "TopCenter",
            "topright" => "TopRight",
            "bottomleft" => "BottomLeft",
            "bottomcenter" or "bottommiddle" => "BottomCenter",
            "bottomright" => "BottomRight",
            "outsidetopleft" => "OutsideTopLeft",
            "outsidetopcenter" or "outsidetopmiddle" => "OutsideTopCenter",
            "outsidetopright" => "OutsideTopRight",
            "outsidebottomleft" => "OutsideBottomLeft",
            "outsidebottomcenter" or "outsidebottommiddle" => "OutsideBottomCenter",
            "outsidebottomright" => "OutsideBottomRight",
            _ => DefaultLabelPosition
        };
    }

    static string NormalizeTileName(string? name)
    {
        var clean = (name ?? "").Trim();
        if (clean.Length == 0) return "";
        clean = new string(clean.Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        return clean.Length > 80 ? clean[..80] : clean;
    }

    void ToggleEditing()
    {
        _editing = !_editing;
        _editorChrome.Visibility = _editing ? Visibility.Visible : Visibility.Collapsed;
        _wall.Visibility = _editing ? Visibility.Collapsed : Visibility.Visible;
        // The edit menu has its own Done button. Leaving the floating checkmark over Reset while
        // editing made the two controls collide on a narrow window.
        _editButton.Visibility = _editing ? Visibility.Collapsed : Visibility.Visible;
        _editButton.Content = "✎";
        _editButton.ToolTip = "Edit multiview tiles";
        if (!_editing) ShowEditButton();
        RenderTiles();
    }

    /// <summary>
    /// The pencil fades out after five still seconds so the wall reads as a clean picture, and any
    /// mouse move brings it back. A hidden button ignores clicks, so it cannot be hit unseen.
    /// </summary>
    void ShowEditButton()
    {
        _idle.Stop();
        _idle.Start();
        if (_editButton.Opacity >= 0.99) return;
        _editButton.IsHitTestVisible = true;
        _editButton.BeginAnimation(OpacityProperty, null);
        _editButton.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(140)) { FillBehavior = FillBehavior.HoldEnd });
    }

    void HideEditButton()
    {
        _idle.Stop();
        if (_editing || _editButton.Opacity <= 0.01) return;
        _editButton.IsHitTestVisible = false;
        _editButton.BeginAnimation(OpacityProperty, null);
        _editButton.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, TimeSpan.FromMilliseconds(600)) { FillBehavior = FillBehavior.HoldEnd });
    }

    void SetSoundBars(bool show)
    {
        _preferences.MultiviewCameraSoundBars = show;
        // Remember that the choice was the operator's, so the migration in PreferencesStore leaves
        // it alone the next time the show is opened.
        _preferences.MultiviewSoundBarsChosen = true;
        PreferencesStore.Save(_preferences);
        RenderTiles();
    }

    void SetLabels(bool show)
    {
        if (_showLabels == show) return;
        _showLabels = show;
        _preferences.MultiviewShowLabels = show;
        PreferencesStore.Save(_preferences);
        RenderTiles();
    }

    sealed record SizeChoice(int Columns, string Label)
    {
        public override string ToString() => Label;
    }

    /// <summary>True for the first open wall. It owns the saved preference wall, the shared inbox,
    /// the browser/node wall and Work Together's shared wall; a second or third wall stays local.
    /// </summary>
    bool IsPrimary => ReferenceEquals(OpenWalls.FirstOrDefault(), this);

    /// <summary>Shows a DEFAULT CELL choice in the picker without running its change handler.</summary>
    void SelectSizeChoice(int columns)
    {
        _sizeBoxLoading = true;
        try
        {
            _sizeBox.SelectedItem = (_sizeBox.ItemsSource as IEnumerable<SizeChoice>)?
                .FirstOrDefault(choice => choice.Columns == columns);
            if (_sizeBox.SelectedItem is null) _sizeBox.SelectedIndex = 0;
        }
        finally { _sizeBoxLoading = false; }
    }

    void UpdateWallColumns()
    {
        if (_maximized)
        {
            _wallTiles.Columns = 1;
            _wallTiles.Rows = 1;
            ApplyTileSpans();
            BuildBottomBanner();
            return;
        }
        // A wall fixed to two or four columns shows one source per cell when every tile is small,
        // and a large tile gets a 2 × 2 block in a wall of four or more columns. Rows are left to
        // fit the tiles and their spans, so a large tile adds a row instead of being squashed back
        // to one cell.
        if (_columns is 2 or 4)
        {
            var columns = _columns;
            var spans = WallTiles().Select(tile => AllowedSpanFor(tile, columns)).ToList();
            // Keep the square wall shape for the presets. Packing is computed from the real spans
            // and grows a row when the tiles need it; it never falls back to overlapping cells.
            var rows = Math.Max(columns, SpanningUniformGrid.RequiredRows(columns, spans, columns));
            _wallTiles.Columns = columns;
            _wallTiles.Rows = rows;
            ApplyTileSpans();
            BuildBottomBanner();
            return;
        }
        var hasLarge = WallTiles().Any(tile => tile.Size >= 2);
        if (hasLarge)
        {
            // Automatic mode with a large tile uses a 4 × 4 base grid so the 2 × 2 large tile is
            // exactly one quarter of the wall (half width × half height). Extra tiles grow rows.
            const int columns = 4;
            var spans = WallTiles().Select(tile => AllowedSpanFor(tile, columns)).ToList();
            _wallTiles.Columns = columns;
            _wallTiles.Rows = Math.Max(4, SpanningUniformGrid.RequiredRows(columns, spans, 4));
            ApplyTileSpans();
            BuildBottomBanner();
            return;
        }
        var count = Math.Max(1, WallTiles().Count);
        var width = Math.Max(1, _wall.ActualWidth);
        var height = Math.Max(1, _wall.ActualHeight);
        // Pick the grid with the largest usable cell, preferring the screen's shape. This is what
        // turns the wall into as many tiles as the window can physically show.
        var bestColumns = 1;
        var bestArea = -1d;
        for (var columns = 1; columns <= count; columns++)
        {
            var rows = (int)Math.Ceiling(count / (double)columns);
            var cellWidth = width / columns;
            var cellHeight = height / rows;
            if (cellWidth < 24 || cellHeight < 24) continue;
            var area = Math.Min(cellWidth / 16d, cellHeight / 9d);
            if (area <= bestArea) continue;
            bestArea = area;
            bestColumns = columns;
        }
        _wallTiles.Columns = bestColumns;
        _wallTiles.Rows = 0;
        ApplyTileSpans();
        BuildBottomBanner();
    }

    void ApplyPalette(string theme)
    {
        var light = ThemeManager.Resolve(theme) == "Light";
        _windowBrush = Solid(light ? "#F3F5F8" : "#0B0B0B");
        _surfaceBrush = Solid(light ? "#FFFFFF" : "#141414");
        _borderBrush = Solid(light ? "#C9D2DC" : "#383838");
        _textBrush = Solid(light ? "#18202B" : "#F4F7FB");
        _mutedBrush = Solid(light ? "#586576" : "#B0B0B0");
        Background = _windowBrush;
        Foreground = _textBrush;
        _editorChrome.Background = _windowBrush;
        _title.Foreground = _textBrush;
        _status.Foreground = _mutedBrush;
        _labelsToggle.Foreground = _textBrush;
        _replayTitle.Foreground = _mutedBrush;
        _replayHint.Foreground = _mutedBrush;
        _borderLabel.Foreground = _mutedBrush;
        _borderPxLabel.Foreground = _mutedBrush;
        _borderPhotoText.Foreground = _mutedBrush;
        _borderColorChip.BorderBrush = _borderBrush;
        ApplyWallAppearance();
        RefreshBorderChrome();
    }

    /// <summary>Reads the border-thickness box and applies a clamped whole number of pixels.</summary>
    void CommitBorderThickness()
    {
        if (_committingBorderThickness) return;
        _committingBorderThickness = true;
        try
        {
            var parsed = int.TryParse(_borderThicknessBox.Text.Trim(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : _borderThickness;
            var next = NormalizeBorderThickness(parsed);
            _borderThicknessBox.Text = next.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (next == _borderThickness) return;
            _borderThickness = next;
            ApplyBorderSettings();
        }
        finally { _committingBorderThickness = false; }
    }

    /// <summary>Moves keyboard focus out of the border px box so typing keys no longer stay trapped
    /// in the field after Enter/Escape.</summary>
    void LeaveBorderThicknessBox()
    {
        if (_doneEditButton is { IsVisible: true } done)
        {
            done.Focus();
            if (!_borderThicknessBox.IsKeyboardFocusWithin) return;
        }
        _borderThicknessBox.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        if (_borderThicknessBox.IsKeyboardFocusWithin)
        {
            Keyboard.ClearFocus();
            Focus();
        }
    }

    void SetBorderColor(string color)
    {
        var next = NormalizeBorderColor(color);
        if (string.Equals(next, _borderColor, StringComparison.OrdinalIgnoreCase)) return;
        _borderColor = next;
        ApplyBorderSettings();
    }

    void PickBorderPhoto()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a photo behind the multiview tiles",
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (_borderImagePath.Length > 0)
        {
            try
            {
                var folder = Path.GetDirectoryName(_borderImagePath);
                if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder)) dialog.InitialDirectory = folder;
            }
            catch { }
        }
        if (dialog.ShowDialog(this) != true) return;
        SetBorderPhoto(dialog.FileName);
    }

    void SetBorderPhoto(string path)
    {
        var next = NormalizeBorderImagePath(path);
        if (string.Equals(next, _borderImagePath, StringComparison.OrdinalIgnoreCase)) return;
        _borderImagePath = next;
        ApplyBorderSettings();
    }

    void ApplyBorderSettings()
    {
        ApplyWallAppearance();
        ApplyTileGaps();
        RefreshBorderChrome();
        SaveTiles();
    }

    /// <summary>Paints the surface behind all tiles: the photo when one is chosen and readable,
    /// otherwise the chosen border colour, otherwise the theme border colour. Tiles leave a gap
    /// around their edges so this surface shows as the border between them.</summary>
    void ApplyWallAppearance()
    {
        if (_borderImagePath.Length > 0 && LoadWallImageBrush(_borderImagePath) is { } photo)
        {
            _wall.Background = photo;
            return;
        }
        if (_borderColor.Length > 0 && TrySolidColor(_borderColor, out var color))
        {
            _wall.Background = new SolidColorBrush(color);
            return;
        }
        _wall.Background = _borderBrush;
    }

    /// <summary>Applies the border gap to the live wall tiles without rebuilding them.</summary>
    void ApplyTileGaps()
    {
        foreach (var border in _wallTiles.Children.OfType<Border>())
        {
            if (border.Tag is not TileConfig) continue;
            border.Margin = _editing ? new Thickness(6)
                : _maximized ? new Thickness(0) : new Thickness(_borderThickness / 2.0);
        }
    }

    void RefreshBorderChrome()
    {
        if (!_borderThicknessBox.IsKeyboardFocusWithin)
            _borderThicknessBox.Text = _borderThickness.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (_borderColor.Length > 0 && TrySolidColor(_borderColor, out var color))
        {
            _borderColorChip.Background = new SolidColorBrush(color);
            _borderColorText.Text = _borderColor;
        }
        else
        {
            _borderColorChip.Background = _borderBrush;
            _borderColorText.Text = "Theme color";
        }
        _borderPhotoText.Text = _borderImagePath.Length == 0 ? "No photo"
            : File.Exists(_borderImagePath) ? Path.GetFileName(_borderImagePath) : $"Missing: {Path.GetFileName(_borderImagePath)}";
        _borderPhotoClear.IsEnabled = _borderImagePath.Length > 0;
    }

    static ImageBrush? LoadWallImageBrush(string? path) => LoadImageBrush(path, Stretch.UniformToFill);

    /// <summary>A spacer/fill image fits whole inside the tile instead of zooming to cover it.</summary>
    static ImageBrush? LoadFillImageBrush(string? path) => LoadImageBrush(path, Stretch.Uniform);

    static ImageBrush? LoadImageBrush(string? path, Stretch stretch)
    {
        try
        {
            var clean = NormalizeBorderImagePath(path);
            if (clean.Length == 0 || !File.Exists(clean) || !MediaLibrary.IsImageFile(clean)) return null;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(clean, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            var brush = new ImageBrush(bitmap)
            {
                Stretch = stretch,
                AlignmentX = AlignmentX.Center,
                AlignmentY = AlignmentY.Center
            };
            brush.Freeze();
            return brush;
        }
        catch { return null; }
    }

    public const int MaxBorderThickness = 64;

    public static int NormalizeBorderThickness(int value) => Math.Clamp(value, 0, MaxBorderThickness);

    public static string NormalizeBorderColor(string? value) => NormalizeTextColor(value);

    public static string NormalizeFillColor(string? value) => NormalizeTextColor(value);

    public static string NormalizeFillImage(string? value) => NormalizeBorderImagePath(value);

    /// <summary>The fill image for the browser wall as a cached JPEG data URL.</summary>
    public static string FillImageDataUrl(string? path) => BorderPhotoDataUrl(NormalizeFillImage(path));

    public static string NormalizeBorderImagePath(string? value)
    {
        var clean = (value ?? "").Trim();
        if (clean.Length == 0 || clean.Length > 1024 || clean.Any(char.IsControl)) return "";
        try { return Path.GetFullPath(clean); }
        catch { return clean; }
    }

    static readonly Dictionary<string, (string Key, string Data)> BorderPhotoDataCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The chosen multiview border photo as a data URL for the browser wall. The image is
    /// scaled to a sensible size and cached until the file changes, so the 600 ms state poll does
    /// not decode the photo every time. Returns empty when there is no readable image.</summary>
    public static string BorderPhotoDataUrl(string? path)
    {
        var clean = NormalizeBorderImagePath(path);
        if (clean.Length == 0 || !File.Exists(clean)) return "";
        try
        {
            var info = new FileInfo(clean);
            var key = $"{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            lock (BorderPhotoDataCache)
                if (BorderPhotoDataCache.TryGetValue(clean, out var cached) && cached.Key == key)
                    return cached.Data;
            string data = "";
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(clean, UriKind.Absolute);
                bitmap.EndInit();
                bitmap.Freeze();
                BitmapSource frame = bitmap;
                var longest = Math.Max(bitmap.PixelWidth, bitmap.PixelHeight);
                if (longest > 1600)
                {
                    var scale = 1600.0 / longest;
                    var resized = new TransformedBitmap(bitmap, new ScaleTransform(scale, scale));
                    resized.Freeze();
                    frame = resized;
                }
                var encoder = new JpegBitmapEncoder { QualityLevel = 80 };
                encoder.Frames.Add(BitmapFrame.Create(frame));
                using var stream = new MemoryStream();
                encoder.Save(stream);
                data = "data:image/jpeg;base64," + Convert.ToBase64String(stream.ToArray());
            }
            catch
            {
                // An image WPF cannot decode may still work in the browser when it is small.
                var bytes = File.ReadAllBytes(clean);
                if (bytes.Length <= 3 * 1024 * 1024)
                {
                    var mime = Path.GetExtension(clean).ToLowerInvariant() switch
                    {
                        ".png" => "image/png", ".gif" => "image/gif", ".bmp" => "image/bmp",
                        ".webp" => "image/webp", _ => "image/jpeg"
                    };
                    data = $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
                }
            }
            lock (BorderPhotoDataCache) BorderPhotoDataCache[clean] = (key, data);
            return data;
        }
        catch { return ""; }
    }

    static Brush Solid(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    void LoadTiles() => SetTilesFrom(_preferences.MultiviewTiles ?? []);

    /// <summary>
    /// Applies the wall a controller published to this machine (the node agent writes it from the
    /// state message). A wall that is already showing is left alone, so opening a second window
    /// does not fight the first one.
    /// </summary>
    void ApplyWallInbox()
    {
        try
        {
            var path = AppPaths.Combine("multiview-wall.json");
            if (!File.Exists(path)) return;
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (!document.RootElement.TryGetProperty("wall", out var wall)
                || wall.GetString() is not { Length: > 0 } text) return;
            if (string.Equals(text, WallJson(), StringComparison.Ordinal)) return;
            ApplyWall(text);
        }
        catch { /* a damaged inbox file must not stop the wall from opening. */ }
    }

    /// <summary>
    /// The wall this machine should share: the open wall when there is one, otherwise the last
    /// wall written by the node or by Work Together. Used by the shared window state section.
    /// </summary>
    public static string CaptureSharedJson()
    {
        try
        {
            var open = OpenWalls.FirstOrDefault(window => window.IsLoaded) ?? OpenWalls.FirstOrDefault();
            if (open is not null) return open.WallJson();
            var path = AppPaths.Combine("multiview-wall.json");
            if (!File.Exists(path)) return "";
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.TryGetProperty("wall", out var wall)
                && wall.GetString() is { Length: > 0 } text ? text : "";
        }
        catch { return ""; }
    }

    /// <summary>The window that represents the wall to the outside world: the first loaded wall,
    /// else the first open one. A second or third window is never overwritten by an outside wall.</summary>
    static MultiviewWindow? SharedWallOwner() =>
        OpenWalls.FirstOrDefault(window => window.IsLoaded) ?? OpenWalls.FirstOrDefault();

    /// <summary>
    /// Applies a peer's shared wall to the first open wall only and saves it as the inbox wall for
    /// the next one. It never raises <see cref="WallChanged"/>, so a peer's wall is not echoed
    /// back out, and other open windows keep their own walls.
    /// </summary>
    public static bool ApplySharedJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        var window = SharedWallOwner();
        var applied = window is not null && window.ApplyWall(json);
        return WriteSharedInbox(json) || applied;
    }

    static bool WriteSharedInbox(string json)
    {
        try
        {
            // Reject text that is not a wall before it replaces the last good inbox.
            var message = JsonSerializer.Deserialize<MultiviewWallMessage>(json);
            if (message?.Tiles is not { Count: > 0 }) return false;
            var path = AppPaths.Combine("multiview-wall.json");
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new
            {
                sentAt = DateTimeOffset.UtcNow, from = "work-together", wall = json,
                columns = message.Columns, borderThickness = message.BorderThickness,
                borderColor = message.BorderColor, borderImagePath = message.BorderImagePath,
                labelPosition = message.LabelPosition, tiles = message.Tiles
            }));
            File.Move(temp, path, true);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Rebuilds the wall from saved bindings. Used by the preference file and by a wall
    /// sent from another machine, so both paths produce the same tiles.</summary>
    void SetTilesFrom(IReadOnlyList<MultiviewTileBinding> saved)
    {
        _tiles.Clear();
        var hasReplay = false;
        foreach (var binding in saved)
        {
            var kind = ParseSource(binding.Source, out var fillIndex);
            if (kind == MultiviewSourceKind.Replay && hasReplay) kind = MultiviewSourceKind.Blank;
            if (kind == MultiviewSourceKind.Replay) hasReplay = true;
            var display = ResolveDisplay(binding.DisplayId);
            var camera = ResolveCamera(binding.CameraIndex);
            if (kind == MultiviewSourceKind.Camera && camera is null) kind = MultiviewSourceKind.Blank;
            if ((kind is MultiviewSourceKind.ProgramPreview or MultiviewSourceKind.AudienceOutput) && display is null)
                kind = MultiviewSourceKind.Blank;
            var supportsFill = kind == MultiviewSourceKind.Blank || IsFillKind(kind);
            _tiles.Add(new TileConfig
            {
                Kind = kind,
                Name = NormalizeTileName(binding.Name),
                FillIndex = IsFillKind(kind) ? EffectiveFill(kind, fillIndex) : -1,
                DisplayId = kind is MultiviewSourceKind.ProgramPreview or MultiviewSourceKind.AudienceOutput
                    ? display?.Id ?? ""
                    : "",
                CameraIndex = kind == MultiviewSourceKind.Camera ? camera!.Value : -1,
                LayoutId = kind == MultiviewSourceKind.ProgramPreview ? binding.LayoutId ?? "" : "",
                Size = Math.Clamp(binding.Size, 0, 2),
                Text = kind == MultiviewSourceKind.Text ? binding.Text ?? "" : "",
                TextColor = kind == MultiviewSourceKind.Text ? binding.TextColor ?? "" : "",
                TextSize = kind == MultiviewSourceKind.Text && double.IsFinite(binding.TextSize)
                    ? Math.Clamp(binding.TextSize, 0, 400) : 0,
                TextBold = kind == MultiviewSourceKind.Text && binding.TextBold,
                TextBackground = kind == MultiviewSourceKind.Text ? NormalizeTextColor(binding.TextBackground) : "",
                TextFont = kind == MultiviewSourceKind.Text ? NormalizeFontName(binding.TextFont) : "",
                TextBottom = kind == MultiviewSourceKind.Text && binding.TextBottom,
                TextTimecode = kind == MultiviewSourceKind.Text && binding.TextTimecode,
                TextTimecodeFormat = kind == MultiviewSourceKind.Text || IsReplayFillKind(kind)
                    ? ScoreboardTemplates.NormalizeTimecodeFormat(binding.TextTimecodeFormat) : "",
                ShowTimecode = IsReplayFillKind(kind) && binding.ShowTimecode,
                TextReplayFill = kind == MultiviewSourceKind.Text
                    ? NormalizeTextReplayFill(binding.TextReplayFill) : -1,
                FillColor = supportsFill ? NormalizeFillColor(binding.FillColor) : "",
                FillImage = supportsFill ? NormalizeFillImage(binding.FillImage) : ""
            });
        }
        if (_tiles.Count == 0) DefaultTiles();
    }

    void DefaultTiles()
    {
        _tiles.Clear();
        var display = ResolveDisplay(_program.DisplayId) ?? _catalog.Displays.FirstOrDefault();
        if (display is not null)
        {
            _tiles.Add(new TileConfig { Kind = MultiviewSourceKind.ProgramPreview, DisplayId = display.Id });
            _tiles.Add(new TileConfig { Kind = MultiviewSourceKind.AudienceOutput, DisplayId = display.Id });
        }
        _tiles.Add(new TileConfig { Kind = MultiviewSourceKind.Replay });
        // Cameras come from the capture devices themselves. A camera plugged in after the library
        // was built still needs a tile, without first being imported or put on air.
        var cameraIndexes = _session.CameraDevices().Select(device => device.Index)
            .Concat(_session.Library.Where(entry => entry.IsCamera).Select(entry => entry.CameraIndex))
            .Distinct();
        foreach (var index in cameraIndexes)
            if (_tiles.All(tile => tile.Kind != MultiviewSourceKind.Camera || tile.CameraIndex != index))
                _tiles.Add(new TileConfig { Kind = MultiviewSourceKind.Camera, CameraIndex = index });
        if (_tiles.Count == 0) _tiles.Add(new TileConfig { Kind = MultiviewSourceKind.Blank });
    }

    void AddTile()
    {
        var display = ResolveDisplay(_program.DisplayId);
        _tiles.Add(new TileConfig
        {
            Kind = display is null ? MultiviewSourceKind.Blank : MultiviewSourceKind.ProgramPreview,
            DisplayId = display?.Id ?? ""
        });
        SaveTiles();
        RenderTiles();
    }

    void AddTextTile()
    {
        _tiles.Add(new TileConfig { Kind = MultiviewSourceKind.Text, Text = "TEXT" });
        SaveTiles();
        RenderTiles();
    }

    void ResetTiles()
    {
        DefaultTiles();
        SaveTiles();
        RenderTiles();
    }

    /// <summary>The saved wall as data for the browser: layout tiles, audience outputs, cameras,
    /// the replay monitor and blanks. No desktop window has to be open.</summary>
    public static IReadOnlyList<MultiviewBrowserTile> BrowserTiles(UserPreferences preferences,
        ScorebugCatalog catalog, MediaSession session, ProgramSelection program)
    {
        var fallbackDisplay = catalog.FindDisplay(program.DisplayId) ?? catalog.Displays.FirstOrDefault();
        ScorebugDisplay? DisplayFor(string? id) => !string.IsNullOrWhiteSpace(id)
            ? catalog.FindDisplay(id!) ?? fallbackDisplay : fallbackDisplay;
        bool CameraExists(int index) => session.Library.Any(entry => entry.IsCamera && entry.CameraIndex == index);
        var tiles = new List<MultiviewBrowserTile>();
        var hasReplay = false;
        foreach (var binding in preferences.MultiviewTiles ?? [])
        {
            var kind = ParseSource(binding.Source, out var fillIndex);
            if (kind == MultiviewSourceKind.Replay && hasReplay) kind = MultiviewSourceKind.Blank;
            if (kind == MultiviewSourceKind.Replay) hasReplay = true;
            if (kind is MultiviewSourceKind.Camera && !CameraExists(binding.CameraIndex)) kind = MultiviewSourceKind.Blank;
            var display = kind is MultiviewSourceKind.ProgramPreview or MultiviewSourceKind.AudienceOutput
                ? DisplayFor(binding.DisplayId) : null;
            if (kind is MultiviewSourceKind.ProgramPreview or MultiviewSourceKind.AudienceOutput && display is null)
                kind = MultiviewSourceKind.Blank;
            var supportsFill = kind == MultiviewSourceKind.Blank || IsFillKind(kind);
            var layoutId = kind == MultiviewSourceKind.ProgramPreview ? binding.LayoutId ?? "" : "";
            var layout = !string.IsNullOrWhiteSpace(layoutId) ? catalog.FindLayout(layoutId) : null;
            var camera = kind == MultiviewSourceKind.Camera
                ? session.Library.FirstOrDefault(entry => entry.IsCamera && entry.CameraIndex == binding.CameraIndex)
                : null;
            var label = kind switch
            {
                MultiviewSourceKind.ProgramPreview => layout is not null
                    ? $"PROGRAM · {layout.Name}" : $"PROGRAM · {display?.Name ?? "preview"}",
                MultiviewSourceKind.AudienceOutput => $"AUDIENCE · {display?.Name ?? "output"}",
                MultiviewSourceKind.Camera => camera?.Label ?? CameraFeed.CameraName(binding.CameraIndex),
                MultiviewSourceKind.Replay => "REPLAY · live / recorded preview",
                MultiviewSourceKind.ClipFillA or MultiviewSourceKind.ClipFillB
                    or MultiviewSourceKind.ClipFill or MultiviewSourceKind.ReplayPreviewA
                    or MultiviewSourceKind.ReplayPreviewB or MultiviewSourceKind.ReplayPreviewFill
                    or MultiviewSourceKind.CameraSwitchFill => FillSourceLabel(kind, EffectiveFill(kind, fillIndex)),
                MultiviewSourceKind.Text => binding.TextTimecode
                    ? (NormalizeTextReplayFill(binding.TextReplayFill) is >= 0 and < MaxFills)
                        ? $"TIMECODE · FILL {FillLetter(NormalizeTextReplayFill(binding.TextReplayFill))}"
                        : "TIMECODE"
                    : FirstLine(binding.Text),
                _ => ""
            };
            tiles.Add(new MultiviewBrowserTile(SourceName(kind, IsFillKind(kind) ? EffectiveFill(kind, fillIndex) : -1), label,
                kind is MultiviewSourceKind.ProgramPreview or MultiviewSourceKind.AudienceOutput ? display?.Id ?? "" : "",
                layoutId, kind == MultiviewSourceKind.Camera ? binding.CameraIndex : -1,
                kind == MultiviewSourceKind.Text ? binding.Text ?? "" : "",
                kind == MultiviewSourceKind.Text ? binding.TextColor ?? "" : "",
                kind == MultiviewSourceKind.Text && double.IsFinite(binding.TextSize)
                    ? Math.Clamp(binding.TextSize, 0, 400) : 0,
                kind == MultiviewSourceKind.Text && binding.TextBold,
                kind == MultiviewSourceKind.Text ? NormalizeTextColor(binding.TextBackground) : "",
                // The browser wall can only name an installed family, never a local font file URI.
                kind == MultiviewSourceKind.Text ? NormalizeFontName(FontCatalog.FamilyName(binding.TextFont)) : "",
                kind == MultiviewSourceKind.Text && binding.TextBottom,
                kind == MultiviewSourceKind.Text && binding.TextTimecode,
                kind == MultiviewSourceKind.Text || IsReplayFillKind(kind)
                    ? ScoreboardTemplates.NormalizeTimecodeFormat(binding.TextTimecodeFormat) : "",
                IsReplayFillKind(kind) && binding.ShowTimecode,
                kind == MultiviewSourceKind.Text ? NormalizeTextReplayFill(binding.TextReplayFill) : -1,
                NormalizeTileName(binding.Name),
                supportsFill ? NormalizeFillColor(binding.FillColor) : "",
                supportsFill ? NormalizeFillImage(binding.FillImage) : ""));
        }
        if (tiles.Count == 0)
        {
            if (fallbackDisplay is not null)
            {
                tiles.Add(new MultiviewBrowserTile("preview", $"PROGRAM · {fallbackDisplay.Name}", fallbackDisplay.Id, "", -1));
                tiles.Add(new MultiviewBrowserTile("audience", $"AUDIENCE · {fallbackDisplay.Name}", fallbackDisplay.Id, "", -1));
            }
            tiles.Add(new MultiviewBrowserTile("replay", "REPLAY · live / recorded preview", "", "", -1));
            foreach (var entry in session.Library.Where(entry => entry.IsCamera).GroupBy(entry => entry.CameraIndex).Select(group => group.First()))
                tiles.Add(new MultiviewBrowserTile("camera", entry.Label, "", "", entry.CameraIndex));
            if (tiles.Count == 0) tiles.Add(new MultiviewBrowserTile("blank", "", "", "", -1));
        }
        return tiles;
    }

    /// <summary>Writes the wall's tile order, displays, layouts and cameras to a .spml file.</summary>
    void SaveLayoutFile()
    {
        if (!_editing) return;
        var dialog = new SaveFileDialog
        {
            Title = "Save multiview layout",
            Filter = MultiviewLayoutFiles.Filter,
            DefaultExt = "spml",
            AddExtension = true,
            FileName = $"multiview-{DateTime.Now:yyyyMMdd-HHmm}"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var document = new MultiviewLayoutDocument
            {
                Name = Path.GetFileNameWithoutExtension(dialog.FileName),
                Columns = _columns is 2 or 4 ? _columns : 0,
                BorderThickness = _borderThickness,
                BorderColor = _borderColor,
                BorderImagePath = _borderImagePath,
                LabelFont = _labelFont,
                LabelSize = _labelSize,
                LabelPosition = _labelPosition,
                Tiles = _tiles.Select(tile =>
                {
                    var display = tile.Kind is MultiviewSourceKind.ProgramPreview or MultiviewSourceKind.AudienceOutput
                        ? ResolveDisplay(tile.DisplayId)
                        : null;
                    var layout = tile.Kind == MultiviewSourceKind.ProgramPreview && !string.IsNullOrWhiteSpace(tile.LayoutId)
                        ? _catalog.FindLayout(tile.LayoutId)
                        : null;
                    var camera = tile.Kind == MultiviewSourceKind.Camera
                        ? _session.Library.FirstOrDefault(entry => entry.IsCamera && entry.CameraIndex == tile.CameraIndex)
                        : null;
                    return new MultiviewLayoutTile
                    {
                        Source = SourceName(tile.Kind, tile.FillIndex),
                        Name = tile.Name,
                        DisplayId = display?.Id ?? "",
                        DisplayName = display?.Name ?? "",
                        LayoutId = layout?.Id ?? "",
                        LayoutName = layout?.Name ?? "",
                        CameraIndex = camera?.CameraIndex ?? -1,
                        CameraName = camera?.Label ?? (tile.Kind == MultiviewSourceKind.Camera ? CameraFeed.CameraName(tile.CameraIndex) : ""),
                        Size = tile.Size,
                        Text = tile.Kind == MultiviewSourceKind.Text ? tile.Text : "",
                        TextColor = tile.Kind == MultiviewSourceKind.Text ? tile.TextColor : "",
                        TextSize = tile.Kind == MultiviewSourceKind.Text ? tile.TextSize : 0,
                        TextBold = tile.Kind == MultiviewSourceKind.Text && tile.TextBold,
                        TextBackground = tile.Kind == MultiviewSourceKind.Text ? NormalizeTextColor(tile.TextBackground) : "",
                        TextFont = tile.Kind == MultiviewSourceKind.Text ? NormalizeFontName(tile.TextFont) : "",
                        TextBottom = tile.Kind == MultiviewSourceKind.Text && tile.TextBottom,
                        TextTimecode = tile.Kind == MultiviewSourceKind.Text && tile.TextTimecode,
                        TextTimecodeFormat = tile.Kind == MultiviewSourceKind.Text || IsReplayFillKind(tile.Kind)
                            ? ScoreboardTemplates.NormalizeTimecodeFormat(tile.TextTimecodeFormat) : "",
                        ShowTimecode = IsReplayFillKind(tile.Kind) && tile.ShowTimecode,
                        TextReplayFill = tile.Kind == MultiviewSourceKind.Text
                            ? NormalizeTextReplayFill(tile.TextReplayFill) : -1,
                        FillColor = tile.Kind == MultiviewSourceKind.Blank || IsFillKind(tile.Kind)
                            ? NormalizeFillColor(tile.FillColor) : "",
                        FillImage = tile.Kind == MultiviewSourceKind.Blank || IsFillKind(tile.Kind)
                            ? NormalizeFillImage(tile.FillImage) : ""
                    };
                }).ToList()
            };
            MultiviewLayoutFiles.Save(dialog.FileName, document);
            _status.Text = $"LAYOUT SAVED · {Path.GetFileName(dialog.FileName)} · {_tiles.Count} tiles";
        }
        catch (Exception ex)
        {
            _status.Text = $"COULD NOT SAVE LAYOUT · {ex.Message}";
        }
    }

    /// <summary>Replaces the wall with a .spml file, matching displays and cameras by id then name.</summary>
    void ImportLayoutFile()
    {
        if (!_editing) return;
        var dialog = new OpenFileDialog
        {
            Title = "Import multiview layout",
            Filter = MultiviewLayoutFiles.Filter,
            DefaultExt = "spml",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;
        var document = MultiviewLayoutFiles.Load(dialog.FileName);
        if (document is null)
        {
            _status.Text = "COULD NOT IMPORT LAYOUT · not a ScorePlus Multiview Layout";
            return;
        }

        var imported = new List<TileConfig>();
        var hasReplay = false;
        foreach (var source in document.Tiles)
        {
            var kind = ParseSource(source.Source, out var fillIndex);
            if (kind == MultiviewSourceKind.Replay && hasReplay) kind = MultiviewSourceKind.Blank;
            if (kind == MultiviewSourceKind.Replay) hasReplay = true;
            var display = ResolveDisplay(source.DisplayId, source.DisplayName);
            var camera = ResolveCamera(source.CameraIndex, source.CameraName);
            if (kind == MultiviewSourceKind.Camera && camera is null) kind = MultiviewSourceKind.Blank;
            if (kind is MultiviewSourceKind.ProgramPreview or MultiviewSourceKind.AudienceOutput && display is null)
                kind = MultiviewSourceKind.Blank;
            var supportsFill = kind == MultiviewSourceKind.Blank || IsFillKind(kind);
            imported.Add(new TileConfig
            {
                Kind = kind,
                Name = NormalizeTileName(source.Name),
                FillIndex = IsFillKind(kind) ? EffectiveFill(kind, fillIndex) : -1,
                DisplayId = kind is MultiviewSourceKind.ProgramPreview or MultiviewSourceKind.AudienceOutput
                    ? display?.Id ?? ""
                    : "",
                CameraIndex = kind == MultiviewSourceKind.Camera ? camera!.Value : -1,
                LayoutId = kind == MultiviewSourceKind.ProgramPreview
                    ? ResolveLayoutId(display, source.LayoutId, source.LayoutName)
                    : "",
                Size = Math.Clamp(source.Size, 0, 2),
                Text = kind == MultiviewSourceKind.Text ? source.Text ?? "" : "",
                TextColor = kind == MultiviewSourceKind.Text ? source.TextColor ?? "" : "",
                TextSize = kind == MultiviewSourceKind.Text && double.IsFinite(source.TextSize)
                    ? Math.Clamp(source.TextSize, 0, 400) : 0,
                TextBold = kind == MultiviewSourceKind.Text && source.TextBold,
                TextBackground = kind == MultiviewSourceKind.Text ? NormalizeTextColor(source.TextBackground) : "",
                TextFont = kind == MultiviewSourceKind.Text ? NormalizeFontName(source.TextFont) : "",
                TextBottom = kind == MultiviewSourceKind.Text && source.TextBottom,
                TextTimecode = kind == MultiviewSourceKind.Text && source.TextTimecode,
                TextTimecodeFormat = kind == MultiviewSourceKind.Text || IsReplayFillKind(kind)
                    ? ScoreboardTemplates.NormalizeTimecodeFormat(source.TextTimecodeFormat) : "",
                ShowTimecode = IsReplayFillKind(kind) && source.ShowTimecode,
                TextReplayFill = kind == MultiviewSourceKind.Text
                    ? NormalizeTextReplayFill(source.TextReplayFill) : -1,
                FillColor = supportsFill ? NormalizeFillColor(source.FillColor) : "",
                FillImage = supportsFill ? NormalizeFillImage(source.FillImage) : ""
            });
        }
        if (imported.Count == 0) imported.Add(new TileConfig { Kind = MultiviewSourceKind.Blank });
        // The column preset travels in the file when present; only this window changes.
        if (document.Columns is 2 or 4)
        {
            _columns = document.Columns;
            SelectSizeChoice(_columns);
        }
        // Border settings are nullable so an older .spml file leaves the wall's own border alone.
        if (document.BorderThickness is int thickness) _borderThickness = NormalizeBorderThickness(thickness);
        if (document.BorderColor is not null) _borderColor = NormalizeBorderColor(document.BorderColor);
        if (document.BorderImagePath is not null) _borderImagePath = NormalizeBorderImagePath(document.BorderImagePath);
        if (document.LabelFont is not null) _labelFont = NormalizeFontName(document.LabelFont);
        if (document.LabelSize is double labelSize) _labelSize = NormalizeLabelSize(labelSize);
        if (document.LabelPosition is not null) _labelPosition = NormalizeLabelPosition(document.LabelPosition);
        _tiles.Clear();
        _tiles.AddRange(imported);
        SaveTiles();
        ApplyWallAppearance();
        RefreshBorderChrome();
        RefreshLabelControls();
        UpdateWallColumns();
        RenderTiles();
        _status.Text = $"LAYOUT IMPORTED · {Path.GetFileName(dialog.FileName)} · {_tiles.Count} tiles";
    }

    string ResolveLayoutId(ScorebugDisplay? display, string? id, string? name)
    {
        if (display is null) return "";
        if (!string.IsNullOrWhiteSpace(id) && display.Layouts.Any(layout => string.Equals(layout.Id, id, StringComparison.OrdinalIgnoreCase)))
            return id;
        return display.Layouts.FirstOrDefault(layout =>
            string.Equals(layout.Name, name, StringComparison.OrdinalIgnoreCase))?.Id ?? "";
    }

    /// <summary>Moves one tile to a new place in the wall order and saves the new order.</summary>
    void MoveTile(int from, int to)
    {
        if (from < 0 || from >= _tiles.Count) return;
        to = Math.Clamp(to, 0, _tiles.Count - 1);
        if (to == from) return;
        var tile = _tiles[from];
        _tiles.RemoveAt(from);
        _tiles.Insert(to, tile);
        _focusedIndex = to;
        SaveTiles();
        RenderTiles();
        _status.Text = $"TILE REORDERED · position {to + 1} of {_tiles.Count}";
    }

    /// <summary>Completes a drag and drop. before is true when the pointer sat on the leading
    /// half of the tile it was dropped on. One drop moves the tile exactly once.</summary>
    void ReorderFromDrop(int from, int targetIndex, bool before)
    {
        ClearDropHighlight();
        if (from < 0 || from >= _tiles.Count) return;
        if (targetIndex < 0 || targetIndex >= _tiles.Count) return;
        var insert = before ? targetIndex : targetIndex + 1;
        if (insert > from) insert--;
        insert = Math.Clamp(insert, 0, _tiles.Count - 1);
        if (insert == from) return;
        var tile = _tiles[from];
        _tiles.RemoveAt(from);
        _tiles.Insert(insert, tile);
        _focusedIndex = insert;
        SaveTiles();
        RenderTiles();
        _status.Text = $"TILE REORDERED · position {insert + 1} of {_tiles.Count}";
    }

    void ClearDropHighlight()
    {
        if (_dropBorder is null) return;
        if (_dropOriginalBorder is not null) _dropBorder.BorderBrush = _dropOriginalBorder;
        if (_dropOriginalBackground is not null) _dropBorder.Background = _dropOriginalBackground;
        _dropBorder = null;
        _dropOriginalBorder = null;
        _dropOriginalBackground = null;
    }

    void SetDropHighlight(Border border)
    {
        if (ReferenceEquals(_dropBorder, border)) return;
        ClearDropHighlight();
        _dropBorder = border;
        // Remember what the border looked like so the highlight can be removed without shifting
        // layout or leaving a stuck accent colour on the main wall.
        _dropOriginalBorder = border.BorderBrush;
        _dropOriginalBackground = border.Background;
        border.BorderBrush = _accentBrush;
        border.Background = new SolidColorBrush(Color.FromArgb(0x33, 0x38, 0xD7, 0xA3));
    }

    void AttachDropTarget(Border border, Func<int> indexOf)
    {
        border.AllowDrop = true;
        border.DragEnter += (_, e) => DragOverTile(e, border);
        border.DragOver += (_, e) => DragOverTile(e, border);
        border.DragLeave += (_, e) =>
        {
            if (!ReferenceEquals(_dropBorder, border)) return;
            var position = e.GetPosition(border);
            if (position.X < 0 || position.Y < 0 || position.X > border.ActualWidth || position.Y > border.ActualHeight)
                ClearDropHighlight();
        };
        border.Drop += (_, e) =>
        {
            if (e.Data.GetData(TileDragFormat) is not int from) return;
            var target = indexOf();
            var position = e.GetPosition(border);
            var before = position.X < border.ActualWidth / 2;
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
            ReorderFromDrop(from, target, before);
        };
    }

    void DragOverTile(DragEventArgs e, Border border)
    {
        if (!e.Data.GetDataPresent(TileDragFormat))
        {
            e.Effects = DragDropEffects.None;
            return;
        }
        e.Effects = DragDropEffects.Move;
        SetDropHighlight(border);
        e.Handled = true;
    }

    static bool IsBottomText(TileConfig tile) => tile.Kind == MultiviewSourceKind.Text && tile.TextBottom;

    /// <summary>The tiles that fill the grid. A text tile docked to the bottom banner takes no cell.</summary>
    List<TileConfig> WallTiles() => _tiles.Where(tile => !IsBottomText(tile)).ToList();

    void CloseTile(TileConfig tile)
    {
        _tiles.Remove(tile);
        if (_tiles.Count == 0) _tiles.Add(new TileConfig { Kind = MultiviewSourceKind.Blank });
        SaveTiles();
        RenderTiles();
    }

    void SaveTiles()
    {
        // Each window keeps its own wall: nothing here copies it to another open window. Only the
        // first open wall saves the preference, the shared inbox and the browser/node wall; a
        // second or third window saves nothing outside itself so it never changes the others.
        var wall = WallJson();
        if (!IsPrimary) return;
        _preferences.MultiviewTiles = Bindings();
        _preferences.MultiviewColumns = _columns;
        _preferences.MultiviewBorderThickness = _borderThickness;
        _preferences.MultiviewBorderColor = _borderColor;
        _preferences.MultiviewBorderImagePath = _borderImagePath;
        _preferences.MultiviewLabelFont = _labelFont;
        _preferences.MultiviewLabelSize = _labelSize;
        _preferences.MultiviewLabelPosition = _labelPosition;
        PreferencesStore.Save(_preferences);
        // Keep the latest wall in the shared inbox too, so a Work Together capture while no wall
        // window is open still carries the wall the operator last built.
        WriteSharedInbox(wall);
        WallChanged?.Invoke(wall);
    }

    List<MultiviewTileBinding> Bindings() => _tiles.Select(tile => new MultiviewTileBinding
    {
        Source = SourceName(tile.Kind, tile.FillIndex),
        Name = tile.Name,
        DisplayId = tile.DisplayId,
        CameraIndex = tile.CameraIndex,
        LayoutId = tile.LayoutId,
        Size = tile.Size,
        Text = tile.Kind == MultiviewSourceKind.Text ? tile.Text ?? "" : "",
        TextColor = tile.Kind == MultiviewSourceKind.Text ? tile.TextColor ?? "" : "",
        TextSize = tile.Kind == MultiviewSourceKind.Text && double.IsFinite(tile.TextSize) ? tile.TextSize : 0,
        TextBold = tile.Kind == MultiviewSourceKind.Text && tile.TextBold,
        TextBackground = tile.Kind == MultiviewSourceKind.Text ? NormalizeTextColor(tile.TextBackground) : "",
        TextFont = tile.Kind == MultiviewSourceKind.Text ? NormalizeFontName(tile.TextFont) : "",
        TextBottom = tile.Kind == MultiviewSourceKind.Text && tile.TextBottom,
        TextTimecode = tile.Kind == MultiviewSourceKind.Text && tile.TextTimecode,
        TextTimecodeFormat = tile.Kind == MultiviewSourceKind.Text || IsReplayFillKind(tile.Kind)
            ? ScoreboardTemplates.NormalizeTimecodeFormat(tile.TextTimecodeFormat) : "",
        ShowTimecode = IsReplayFillKind(tile.Kind) && tile.ShowTimecode,
        TextReplayFill = tile.Kind == MultiviewSourceKind.Text
            ? NormalizeTextReplayFill(tile.TextReplayFill) : -1,
        FillColor = tile.Kind == MultiviewSourceKind.Blank || IsFillKind(tile.Kind)
            ? NormalizeFillColor(tile.FillColor) : "",
        FillImage = tile.Kind == MultiviewSourceKind.Blank || IsFillKind(tile.Kind)
            ? NormalizeFillImage(tile.FillImage) : ""
    }).ToList();

    /// <summary>This wall as text: the tile order and size of each tile plus the wall's cell size.</summary>
    public string WallJson() => JsonSerializer.Serialize(new MultiviewWallMessage
    {
        Columns = _columns,
        BorderThickness = _borderThickness,
        BorderColor = _borderColor,
        BorderImagePath = _borderImagePath,
        LabelFont = _labelFont,
        LabelSize = _labelSize,
        LabelPosition = _labelPosition,
        Tiles = Bindings()
    });

    /// <summary>Replaces the first open wall with the wall described by the text. Returns false
    /// when the text is not a multiview wall. Other open windows keep their own walls.</summary>
    public static bool ApplyWallJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        var window = SharedWallOwner();
        return window is not null && window.ApplyWall(json);
    }

    bool ApplyWall(string json)
    {
        MultiviewWallMessage? message;
        try { message = JsonSerializer.Deserialize<MultiviewWallMessage>(json); }
        catch { return false; }
        if (message?.Tiles is not { Count: > 0 }) return false;
        if (message.Columns is 0 or 2 or 4 && message.Columns != _columns)
        {
            _columns = message.Columns;
            SelectSizeChoice(_columns);
            UpdateWallColumns();
        }
        _borderThickness = NormalizeBorderThickness(message.BorderThickness);
        _borderColor = NormalizeBorderColor(message.BorderColor);
        _borderImagePath = NormalizeBorderImagePath(message.BorderImagePath);
        _labelFont = NormalizeFontName(message.LabelFont);
        _labelSize = NormalizeLabelSize(message.LabelSize);
        _labelPosition = NormalizeLabelPosition(message.LabelPosition);
        SetTilesFrom(message.Tiles);
        // Keep the wall on this machine's next open, without saving through SaveTiles (which would
        // broadcast it back to peers). The wall is window state, not a personal preference. Only
        // the first open wall persists here so a second window's state never leaks into others.
        if (IsPrimary)
        {
            _preferences.MultiviewColumns = _columns;
            _preferences.MultiviewTiles = Bindings();
            _preferences.MultiviewBorderThickness = _borderThickness;
            _preferences.MultiviewBorderColor = _borderColor;
            _preferences.MultiviewBorderImagePath = _borderImagePath;
            _preferences.MultiviewLabelFont = _labelFont;
            _preferences.MultiviewLabelSize = _labelSize;
            _preferences.MultiviewLabelPosition = _labelPosition;
            try { PreferencesStore.Save(_preferences); } catch { }
        }
        _focusedIndex = Math.Clamp(_focusedIndex, 0, Math.Max(0, _tiles.Count - 1));
        UpdateWallColumns();
        ApplyWallAppearance();
        RefreshBorderChrome();
        RefreshLabelControls();
        RenderTiles();
        return true;
    }

    /// <summary>A tile spans as many cells as it asks for, capped by the wall's width. A 2 × 2
    /// tile on a four-or-more-column wall is one quarter of the wall (half width × half height).
    /// On a two-column wall one cell is already a quarter of the screen, so a large tile stays one
    /// cell instead of swallowing the whole wall. The wall makes room by growing rows instead of
    /// shrinking the tile or overlapping its neighbours.</summary>
    int AllowedSpan(TileConfig tile) => AllowedSpanFor(tile, Math.Max(1, _wallTiles.Columns));

    static int AllowedSpanFor(TileConfig tile, int columns)
    {
        if (tile.Size <= 1) return 1;
        columns = Math.Max(1, columns);
        if (columns <= 2) return 1;
        return Math.Min(tile.Size, columns);
    }

    /// <summary>Re-applies each tile's span after the wall changes its column count, so a large
    /// tile is laid out as a quarter-screen block in every wall mode and never as a stale size.</summary>
    void ApplyTileSpans()
    {
        if (_wallTiles is null) return;
        foreach (var border in _wallTiles.Children.OfType<Border>())
        {
            if (border.Tag is not TileConfig tile) continue;
            SpanningUniformGrid.SetSpan(border, AllowedSpan(tile));
            Panel.SetZIndex(border, tile.Size >= 2 ? 2 : 1);
        }
    }

    ScorebugDisplay? ResolveDisplay(string? id, string? name = null)
    {
        var byId = _catalog.FindDisplay(id);
        if (byId is not null) return byId;
        if (!string.IsNullOrWhiteSpace(name))
        {
            var byName = _catalog.Displays.FirstOrDefault(display =>
                string.Equals(display.Name, name, StringComparison.OrdinalIgnoreCase));
            if (byName is not null) return byName;
        }
        return _catalog.Displays.FirstOrDefault();
    }

    int? ResolveCamera(int index, string? name = null)
    {
        if (_session.CameraDevices().Any(device => device.Index == index)) return index;
        if (_session.Library.Any(entry => entry.IsCamera && entry.CameraIndex == index)) return index;
        if (!string.IsNullOrWhiteSpace(name))
        {
            var byName = _session.Library.FirstOrDefault(entry => entry.IsCamera
                && string.Equals(entry.Label, name, StringComparison.OrdinalIgnoreCase));
            if (byName is not null) return byName.CameraIndex;
        }
        return null;
    }

    string BuildSignature()
    {
        var displays = string.Join("|", _catalog.Displays.Select(display =>
            $"{display.Id}:{display.Name}:" + string.Join(",", display.Layouts.Select(layout => $"{layout.Id}={layout.Name}"))));
        var devices = _session.CameraDevices();
        var cameras = string.Join("|", devices.OrderBy(device => device.Index)
            .Select(device => $"{device.Index}:{device.Label}")
            .Concat(_session.Library.Where(entry => entry.IsCamera)
                .Select(entry => $"L{entry.CameraIndex}:{entry.Label}")));
        // A microphone added to the library has to reach the tile's picker, so the wall is rebuilt
        // when the microphones change too. The link itself is left out: choosing one rebuilds
        // nothing, which is what keeps the picker from closing under the operator's cursor.
        var microphones = string.Join("|", _session.Library.Where(entry => entry.IsMicrophone)
            .Select(entry => entry.Path));
        return displays + "||" + cameras + "||" + microphones;
    }

    void Refresh()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(Refresh); return; }
        var signature = BuildSignature();
        if (!string.Equals(signature, _signature, StringComparison.Ordinal))
        {
            _signature = signature;
            RenderTiles();
        }
        SyncReplay();
    }

    void ProgramChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(ProgramChanged); return; }
        foreach (var view in _canvasViews) view.Rebuild();
    }

    /// <summary>
    /// The working game or an automation rule moved: repaint the program preview tiles at once so
    /// a staged macro change (for example +4 on the Visitors score) shows on the wall even while
    /// the audience output still holds the published game. Coalesced on the background dispatcher
    /// because a burst of score and clock edits raises several events in one turn.
    /// </summary>
    void WorkingEngineChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(WorkingEngineChanged); return; }
        if (_programRefreshQueued) return;
        _programRefreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _programRefreshQueued = false;
            foreach (var view in _programPreviewViews) view.Refresh();
        }));
    }

    /// <summary>A clip or replay fill preview changed on its shared bus: repaint the feed tiles.</summary>
    void FeedsChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(FeedsChanged); return; }
        foreach (var update in _feedUpdaters.ToArray()) update();
    }

    /// <summary>Rebuilds the wall's chrome. Canvas views are disposed, camera listeners removed first.</summary>
    void RenderTiles()
    {
        if (_rendering) return;
        _rendering = true;
        try
        {
            foreach (var (feed, handler) in _cameraHandlers) feed.FrameReady -= handler;
            _cameraHandlers.Clear();
            foreach (var view in _canvasViews) view.Dispose();
            _canvasViews.Clear();
            _programPreviewViews.Clear();
            _feedUpdaters.Clear();
            _timecodeUpdaters.Clear();
            // The replay view is moved from one tile to the next. Clear its old parent before the
            // tile is rebuilt or WPF refuses to add it to the new one.
            DetachFromParent(_replayBody);
            _meters.Clear();
            _panel.Children.Clear();
            _wallTiles.Children.Clear();

            if (_editing)
            {
                for (var index = 0; index < _tiles.Count; index++)
                    _panel.Children.Add(BuildTile(_tiles[index], editing: true, editorIndex: index));
                _status.Text = $"{_tiles.Count} tile{(_tiles.Count == 1 ? "" : "s")} · "
                    + "choose a source in each tile, or remove it with ×.";
            }
            else
            {
                if (_tiles.Count == 0) _tiles.Add(new TileConfig { Kind = MultiviewSourceKind.Blank });
                _focusedIndex = Math.Clamp(_focusedIndex, 0, _tiles.Count - 1);
                // A text tile docked to the bottom is drawn by the banner, not by the grid.
                var wallTiles = WallTiles();
                if (wallTiles.Count == 0)
                {
                    var spacer = new TileConfig { Kind = MultiviewSourceKind.Blank };
                    wallTiles.Add(spacer);
                    _focusedIndex = 0;
                }
                // Choose the wall's columns and spans before building, so a large tile is created
                // with the quarter-screen span for this wall and not the previous one.
                UpdateWallColumns();
                IEnumerable<TileConfig> visible = _maximized
                    ? [IsBottomText(_tiles[_focusedIndex]) ? new TileConfig { Kind = MultiviewSourceKind.Blank } : _tiles[_focusedIndex]]
                    : wallTiles;
                foreach (var tile in visible.ToList()) _wallTiles.Children.Add(BuildTile(tile, editing: false));
                UpdateWallColumns();
                _status.Text = _maximized
                    ? $"{TileLabel(_tiles[_focusedIndex])} · arrows change the camera · Enter or Esc returns to the wall"
                    : "ARROWS SELECT · ENTER ENLARGE · EDIT FOR SOURCE NAMES";
            }
        }
        finally { _rendering = false; }
        BuildBottomBanner();
        SyncReplay();
    }

    Border BuildTile(TileConfig tile, bool editing, int editorIndex = -1)
    {
        var source = new ComboBox
        {
            FontSize = 11,
            MinHeight = 26,
            Margin = new Thickness(0, 0, 5, 0),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        var choices = SourceChoices(tile);
        source.ItemsSource = choices;
        var selected = choices.FindIndex(choice => Matches(choice, tile));
        source.SelectedIndex = selected >= 0 ? selected : 0;
        source.SelectionChanged += (_, _) =>
        {
            if (_rendering || source.SelectedItem is not SourceChoice choice) return;
            ApplyChoice(tile, choice);
            SaveTiles();
            // Let the ComboBox close its drop-down before the wall is rebuilt underneath it.
            Dispatcher.BeginInvoke(new Action(RenderTiles));
        };

        var close = new Button
        {
            Content = "×",
            Width = 26,
            Height = 26,
            MinHeight = 26,
            Padding = new Thickness(0),
            FontSize = 15,
            ToolTip = "Remove this tile"
        };
        close.Click += (_, _) => CloseTile(tile);
        DockPanel.SetDock(close, Dock.Right);

        var head = new DockPanel { Margin = new Thickness(7, 5, 5, 3) };
        head.Children.Add(close);
        if (editing && editorIndex >= 0)
        {
            var up = new Button
            {
                Content = "↑", Width = 24, Height = 26, MinHeight = 26, Padding = new Thickness(0),
                FontSize = 12, Margin = new Thickness(0, 0, 3, 0), ToolTip = "Move this tile earlier"
            };
            DockPanel.SetDock(up, Dock.Right);
            up.Click += (_, _) => MoveTile(editorIndex, editorIndex - 1);
            head.Children.Add(up);
            var down = new Button
            {
                Content = "↓", Width = 24, Height = 26, MinHeight = 26, Padding = new Thickness(0),
                FontSize = 12, Margin = new Thickness(0, 0, 3, 0), ToolTip = "Move this tile later"
            };
            DockPanel.SetDock(down, Dock.Right);
            down.Click += (_, _) => MoveTile(editorIndex, editorIndex + 1);
            head.Children.Add(down);
            // Dedicated drag grip: inner text boxes and drop-downs keep their normal mouse behaviour.
            var grip = new Border
            {
                Width = 26, Height = 26, Margin = new Thickness(0, 0, 3, 0), CornerRadius = new CornerRadius(4),
                Background = _surfaceBrush, BorderBrush = _borderBrush, BorderThickness = new Thickness(1),
                Cursor = Cursors.SizeAll, AllowDrop = false,
                ToolTip = "Drag to reorder this tile",
                Child = new TextBlock
                {
                    Text = "≡", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = _textBrush,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
            ThemeManager.SetSkipTheme(grip, true);
            Point dragStart = default;
            var pressed = false;
            grip.PreviewMouseLeftButtonDown += (_, e) =>
            {
                dragStart = e.GetPosition(this);
                pressed = true;
                try { grip.CaptureMouse(); } catch { }
            };
            grip.PreviewMouseMove += (_, e) =>
            {
                if (!pressed || e.LeftButton != MouseButtonState.Pressed) return;
                var now = e.GetPosition(this);
                // A small movement stays a click on the grip; only a real drag starts a drop.
                if (Math.Abs(now.X - dragStart.X) < 6 && Math.Abs(now.Y - dragStart.Y) < 6) return;
                pressed = false;
                e.Handled = true;
                if (grip.IsMouseCaptured) grip.ReleaseMouseCapture();
                var data = new DataObject();
                data.SetData(TileDragFormat, editorIndex);
                try { DragDrop.DoDragDrop(grip, data, DragDropEffects.Move); }
                finally { ClearDropHighlight(); }
            };
            grip.PreviewMouseLeftButtonUp += (_, _) =>
            {
                pressed = false;
                if (grip.IsMouseCaptured) grip.ReleaseMouseCapture();
            };
            DockPanel.SetDock(grip, Dock.Right);
            head.Children.Add(grip);
        }
        head.Children.Add(source);

        var body = BuildBody(tile);
        var bodyContent = new Grid();
        // A layout tile is measured at the design size and scaled whole into the cell. Without
        // this the picture took the cell width, grew taller than the cell and lost its bottom
        // half to the clip. Uniform keeps every edge of the design inside the tile.
        if (tile.Kind is MultiviewSourceKind.ProgramPreview or MultiviewSourceKind.AudienceOutput)
        {
            bodyContent.Children.Add(new Viewbox
            {
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.Both,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = body
            });
        }
        else
        {
            bodyContent.Children.Add(body);
        }
        // The name belongs to the picture, not the editor chrome: a director can hide it while
        // editing and still see which camera or layout is under the cursor. While editing, the
        // plate is always built (hidden when empty) so typing a custom name updates it in place.
        // Inside placements overlay the picture; outside placements get their own row above or
        // below the picture, so the name never covers the picture and is not clipped by it.
        Border? labelPlate = null;
        TextBlock? labelText = null;
        var labelPosition = NormalizeLabelPosition(_labelPosition);
        var labelOutside = labelPosition.StartsWith("Outside", StringComparison.Ordinal);
        var labelTop = labelPosition.Contains("Top", StringComparison.Ordinal);
        if (_showLabels && (editing || !string.IsNullOrWhiteSpace(TileLabel(tile))))
        {
            labelPlate = LabelPlate(TileLabel(tile), labelPosition, out labelText);
            labelPlate.Visibility = string.IsNullOrWhiteSpace(TileLabel(tile)) ? Visibility.Collapsed : Visibility.Visible;
            if (!labelOutside) bodyContent.Children.Add(labelPlate);
        }
        var bodyBorder = new Border
        {
            Height = editing && !labelOutside ? 230 : double.NaN,
            Background = Solid("#000000"),
            BorderBrush = _borderBrush,
            BorderThickness = editing ? new Thickness(0, 1, 0, 0) : new Thickness(0),
            Child = bodyContent,
            ClipToBounds = true
        };
        UIElement visualRoot = bodyBorder;
        if (labelPlate is not null && labelOutside)
        {
            var outsideGrid = new Grid { Height = editing ? 230 : double.NaN };
            if (labelTop)
            {
                outsideGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                outsideGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                Grid.SetRow(labelPlate, 0);
                Grid.SetRow(bodyBorder, 1);
            }
            else
            {
                outsideGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                outsideGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(bodyBorder, 0);
                Grid.SetRow(labelPlate, 1);
            }
            outsideGrid.Children.Add(labelPlate);
            outsideGrid.Children.Add(bodyBorder);
            visualRoot = outsideGrid;
        }
        var stack = new DockPanel();
        if (editing)
        {
            DockPanel.SetDock(head, Dock.Top);
            stack.Children.Add(head);
            // Tile size belongs to this tile. The wall's default still works, but one source can
            // be a quarter of the wall while its neighbours stay small.
            var sizeRow = new DockPanel { Margin = new Thickness(7, 0, 5, 4) };
            sizeRow.Children.Add(new TextBlock
            {
                Text = "SIZE", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = _mutedBrush,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
            });
            var sizePicker = new ComboBox
            {
                FontSize = 11, MinHeight = 26, VerticalContentAlignment = VerticalAlignment.Center,
                ItemsSource = new[]
                {
                    new TileSizeChoice(0, "Wall default"),
                    new TileSizeChoice(1, "Small · one cell"),
                    new TileSizeChoice(2, "Large · 1/4 screen")
                },
                SelectedIndex = Math.Clamp(tile.Size, 0, 2),
                ToolTip = "How much of the wall this one tile uses. Large is one quarter of the wall; other tiles keep their own size."
            };
            sizePicker.SelectionChanged += (_, _) =>
            {
                if (_rendering || sizePicker.SelectedItem is not TileSizeChoice choice) return;
                if (tile.Size == choice.Span) return;
                tile.Size = choice.Span;
                SaveTiles();
                // Close the drop-down before the wall is rebuilt underneath it.
                Dispatcher.BeginInvoke(new Action(RenderTiles));
            };
            sizeRow.Children.Add(sizePicker);
            DockPanel.SetDock(sizeRow, Dock.Top);
            stack.Children.Add(sizeRow);
            if (NameRow(tile, labelPlate, labelText) is { } nameRow)
            {
                DockPanel.SetDock(nameRow, Dock.Top);
                stack.Children.Add(nameRow);
            }
            // A camera carries no sound of its own, so its tile is where the director says which
            // microphone that picture listens to — the same link the wall's sound bar reads.
            if (MicrophoneRow(tile) is { } microphoneRow)
            {
                DockPanel.SetDock(microphoneRow, Dock.Top);
                stack.Children.Add(microphoneRow);
            }
            if (FillEditorRow(tile) is { } fillRow)
            {
                DockPanel.SetDock(fillRow, Dock.Top);
                stack.Children.Add(fillRow);
            }
            if (TextEditorRow(tile, bodyContent) is { } textRow)
            {
                DockPanel.SetDock(textRow, Dock.Top);
                stack.Children.Add(textRow);
            }
            if (ReplayTimecodeRow(tile) is { } replayTimecodeRow)
            {
                DockPanel.SetDock(replayTimecodeRow, Dock.Top);
                stack.Children.Add(replayTimecodeRow);
            }
        }
        stack.Children.Add(visualRoot);
        var gap = _maximized ? 0 : _borderThickness;
        var border = new Border
        {
            Width = editing ? 420 : double.NaN,
            // The tile keeps half the border gap on each side, so two neighbours leave the full
            // thickness between them and the chosen colour or photo behind shows as the border.
            // In the edit menu the cards keep their own margin; maximized, the picture fills all.
            Margin = editing ? new Thickness(6) : new Thickness(gap / 2.0),
            Background = editing ? _surfaceBrush : Brushes.Black,
            BorderBrush = editing ? _borderBrush : IsFocused(tile) ? Solid("#38D7A3") : Brushes.Transparent,
            // Keep the border thickness constant. Toggling it on selection shifted the picture by
            // two pixels and forced WPF to lay the whole tile out again.
            BorderThickness = editing ? new Thickness(1) : new Thickness(2),
            CornerRadius = editing ? new CornerRadius(8) : new CornerRadius(0),
            Child = stack,
            Tag = tile
        };
        // A large tile spans two cells each way; the wall has already made room in its rows.
        SpanningUniformGrid.SetSpan(border, AllowedSpan(tile));
        // Keep a large tile above its neighbours even if a future layout pass changes the wall.
        Panel.SetZIndex(border, tile.Size >= 2 ? 2 : 1);
        if (!editing)
        {
            border.MouseRightButtonDown += (_, _) => SelectTile(tile, maximize: true);
            // On the wall itself a press that travels becomes a tile drag; a press that stays put
            // is still a click that focuses the tile. Drop onto another tile to reorder the wall.
            Point wallStart = default;
            var wallPressed = false;
            border.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (_maximized)
                {
                    SelectTile(tile, maximize: false);
                    return;
                }
                wallStart = e.GetPosition(this);
                wallPressed = true;
            };
            border.PreviewMouseMove += (_, e) =>
            {
                if (!wallPressed || _maximized || e.LeftButton != MouseButtonState.Pressed) return;
                var now = e.GetPosition(this);
                if (Math.Abs(now.X - wallStart.X) < 12 && Math.Abs(now.Y - wallStart.Y) < 12) return;
                wallPressed = false;
                e.Handled = true;
                var from = _tiles.IndexOf(tile);
                if (from < 0) return;
                var data = new DataObject();
                data.SetData(TileDragFormat, from);
                try { DragDrop.DoDragDrop(border, data, DragDropEffects.Move); }
                finally { ClearDropHighlight(); }
            };
            border.PreviewMouseLeftButtonUp += (_, _) =>
            {
                if (!wallPressed) return;
                wallPressed = false;
                SelectTile(tile, maximize: false);
            };
            if (!_maximized)
            {
                AttachDropTarget(border, () => _tiles.IndexOf(tile));
                border.ToolTip = "Click to focus · right-click to enlarge · drag onto another tile to reorder";
            }
        }
        else if (editorIndex >= 0)
        {
            // Drop target for the drag grip: highlight the card while a tile hovers over it and
            // insert the dragged tile before or after it, depending on which half was dropped on.
            AttachDropTarget(border, () => editorIndex);
        }
        return border;
    }

    /// <summary>Editor row for a tile's custom name plate. Empty keeps the source's own label;
    /// typing updates the card preview in place instead of rebuilding the wall under the field.</summary>
    FrameworkElement? NameRow(TileConfig tile, Border? labelPlate, TextBlock? labelText)
    {
        var box = new TextBox
        {
            Text = tile.Name ?? "",
            FontSize = 11,
            MinHeight = 26,
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "Custom name shown on this tile's name plate. Empty shows the source's own label."
        };
        box.TextChanged += (_, _) =>
        {
            if (_rendering) return;
            tile.Name = NormalizeTileName(box.Text);
            if (labelPlate is not null && labelText is not null)
            {
                var label = TileLabel(tile);
                labelText.Text = label;
                labelPlate.Visibility = string.IsNullOrWhiteSpace(label) ? Visibility.Collapsed : Visibility.Visible;
            }
            SaveTiles();
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Keyboard.ClearFocus();
        };
        var row = new DockPanel { Margin = new Thickness(7, 0, 5, 4) };
        row.Children.Add(new TextBlock
        {
            Text = "NAME", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = _mutedBrush,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
        });
        row.Children.Add(box);
        return row;
    }

    /// <summary>
    /// The microphone picker for one camera tile: every microphone in the library, plus the choice
    /// to leave the camera silent. It writes the camera's microphone link, so the tile's bar and the
    /// dock's camera picker always agree. Null for tiles that are not a known camera.
    /// </summary>
    FrameworkElement? MicrophoneRow(TileConfig tile)
    {
        if (tile.Kind != MultiviewSourceKind.Camera) return null;
        var camera = _session.Library.FirstOrDefault(entry => entry.IsCamera && entry.CameraIndex == tile.CameraIndex);
        if (camera is null) return null;
        var microphones = _session.Library.Where(entry => entry.IsMicrophone).ToArray();
        var picker = new ComboBox
        {
            FontSize = 11,
            MinHeight = 26,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        picker.ItemsSource = new[] { "no microphone" }.Concat(microphones.Select(mic => mic.Label)).ToArray();
        var linked = Array.FindIndex(microphones, mic =>
            string.Equals(mic.Path, camera.MicrophoneLink, StringComparison.OrdinalIgnoreCase));
        picker.SelectedIndex = linked < 0 ? 0 : linked + 1;
        picker.ToolTip = $"Which microphone {camera.Label} listens to. Its sound bar in the wall reads this microphone";
        picker.SelectionChanged += (_, _) =>
        {
            if (_rendering) return;
            var index = picker.SelectedIndex - 1;
            var path = index >= 0 && index < microphones.Length ? microphones[index].Path : null;
            if (string.Equals(path ?? "", camera.MicrophoneLink ?? "", StringComparison.OrdinalIgnoreCase)) return;
            _session.SetCameraMicrophone(camera, path);
        };
        var label = new TextBlock
        {
            Text = "MIC",
            FontSize = 9,
            FontWeight = FontWeights.Bold,
            Foreground = _mutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };
        var row = new DockPanel { Margin = new Thickness(7, 0, 5, 4) };
        row.Children.Add(label);
        row.Children.Add(picker);
        return row;
    }

    /// <summary>Short single-line label for a text tile's browser name plate.</summary>
    static string FirstLine(string? text)
    {
        var line = (text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
        if (line.Length == 0) return "TEXT";
        return line.Length > 28 ? line[..28] : line;
    }

    static bool TrySolidColor(string? hex, out Color color)
    {
        color = Colors.White;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        try
        {
            if (ColorConverter.ConvertFromString(hex.Trim()) is Color parsed)
            {
                color = parsed;
                return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>A saved colour as #RRGGBB or #AARRGGBB, or empty when the value is blank or invalid.</summary>
    static string NormalizeTextColor(string? text)
    {
        var clean = (text ?? "").Trim();
        if (clean.Length == 0) return "";
        if (!TrySolidColor(clean, out var color)) return "";
        return color.A == 255
            ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
            : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    /// <summary>A saved font source, trimmed: a family name or a file-backed font URI (longer than a
    /// plain name). Quotes and control characters are refused so a value can travel safely into the
    /// browser wall's stylesheet.</summary>
    public static string NormalizeFontName(string? text)
    {
        var clean = (text ?? "").Trim();
        if (clean.Length == 0 || clean.Length > 512) return "";
        if (clean.Any(c => char.IsControl(c) || c is ';' or '"' or '\\' or '<' or '>')) return "";
        return clean;
    }

    /// <summary>Resolves a typed font name or picker label to a stored font source.</summary>
    static string ResolveTypedFont(string? typed)
    {
        var clean = (typed ?? "").Trim();
        if (clean.Length == 0) return "";
        var byDisplay = FontCatalog.All.FirstOrDefault(choice =>
            string.Equals(choice.ToString(), clean, StringComparison.OrdinalIgnoreCase)
            || string.Equals(choice.Label, clean, StringComparison.OrdinalIgnoreCase));
        if (byDisplay is not null) return byDisplay.Source;
        var family = FontCatalog.FamilyName(clean);
        var imported = FontCatalog.All.FirstOrDefault(choice => choice.Imported
            && string.Equals(choice.Label, family, StringComparison.OrdinalIgnoreCase));
        if (imported is not null) return imported.Source;
        return NormalizeFontName(clean);
    }

    /// <summary>A text tile sits on its chosen background, or solid black when none is set, so it
    /// blends with the wall instead of a navy panel.</summary>
    static Brush TextBackdrop(TileConfig tile)
    {
        var custom = NormalizeTextColor(tile.TextBackground);
        return custom.Length > 0 ? Solid(custom) : Solid("#000000");
    }

    /// <summary>The shared look of text on the wall: chosen colour, family, size and weight.</summary>
    static TextBlock StyledText(TileConfig tile)
    {
        var text = new TextBlock
        {
            Text = LiveText(tile),
            Foreground = TrySolidColor(tile.TextColor, out var color) ? new SolidColorBrush(color) : Solid("#F4F7FB"),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            FontFamily = FontCatalog.Resolve(tile.TextFont),
            FontWeight = tile.TextBold ? FontWeights.Bold : FontWeights.Normal
        };
        ThemeManager.SetSkipTheme(text, true);
        return text;
    }

    /// <summary>A custom text tile: centred wrapped text on a readable panel. Size 0 scales the
    /// lettering to fill the tile; a set size draws it at that pixel size.</summary>
    UIElement TextTile(TileConfig tile)
    {
        var grid = new Grid
        {
            Background = TextBackdrop(tile),
            ClipToBounds = true
        };
        // The wall is its own surface, not theme chrome: keep the chosen lettering colour in both themes.
        ThemeManager.SetSkipTheme(grid, true);
        var text = StyledText(tile);
        text.Margin = new Thickness(10);
        if (IsTimecodeText(tile)) RegisterTimecode(text, () => LiveText(tile));
        if (tile.TextSize > 0)
        {
            text.FontSize = Math.Clamp(tile.TextSize, 4, 400);
            text.HorizontalAlignment = HorizontalAlignment.Center;
            text.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(text);
        }
        else
        {
            // Lay the text out in a fixed 640-pixel block at a large size, then scale the block
            // uniformly into the tile so long and short messages both fit without clipping.
            text.FontSize = 64;
            text.Width = 640;
            grid.Children.Add(new Viewbox
            {
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.Both,
                Margin = new Thickness(8),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Child = text
            });
        }
        return grid;
    }

    void RefreshTextBody(Grid bodyContent, TileConfig tile)
    {
        if (bodyContent is null) return;
        bodyContent.Children.Clear();
        bodyContent.Children.Add(TextTile(tile));
    }

    static bool IsReplayFillKind(MultiviewSourceKind kind) =>
        kind is MultiviewSourceKind.ReplayPreviewA or MultiviewSourceKind.ReplayPreviewB or MultiviewSourceKind.ReplayPreviewFill;

    static bool IsTimecodeText(TileConfig tile) =>
        tile.TextTimecode || (tile.Text ?? "").Contains("{{TIMECODE}}", StringComparison.Ordinal);

    /// <summary>The words a text tile shows now: the live time of day for a timecode tile, or the
    /// replay timecode of the chosen Replay Switch fill, or the custom text with every {{TIMECODE}}
    /// token replaced by that timecode.</summary>
    static string LiveText(TileConfig tile)
    {
        var timecode = TextTimecodeFor(tile);
        if (tile.TextTimecode) return timecode;
        var raw = tile.Text ?? "";
        if (raw.Contains("{{TIMECODE}}", StringComparison.Ordinal))
            raw = raw.Replace("{{TIMECODE}}", timecode, StringComparison.Ordinal);
        return string.IsNullOrWhiteSpace(raw) ? "TEXT" : raw;
    }

    /// <summary>The timecode a Text tile shows: a chosen Replay Switch fill's recorded moment, or
    /// the live local time of day when no fill is chosen.</summary>
    static string TextTimecodeFor(TileConfig tile)
    {
        var fill = NormalizeTextReplayFill(tile.TextReplayFill);
        return fill >= 0
            ? ReplayFillTimecode(tile, fill)
            : ScoreboardTemplates.TimecodeNow(ScoreboardTemplates.NormalizeTimecodeFormat(tile.TextTimecodeFormat));
    }

    /// <summary>Adds one timecode text block to the fast timer. Only that text is touched, and only
    /// when it changed, so the rest of the wall is not repainted fifty times a second.</summary>
    void RegisterTimecode(TextBlock block, Func<string> text, bool banner = false)
    {
        var entry = (Block: block, Text: text);
        var list = banner ? _bannerTimecodeUpdaters : _timecodeUpdaters;
        if (!list.Contains(entry)) list.Add(entry);
        UpdateTimecode(entry);
    }

    static void UpdateTimecode((TextBlock Block, Func<string> Text) entry)
    {
        var next = entry.Text();
        if (!string.Equals(entry.Block.Text, next, StringComparison.Ordinal)) entry.Block.Text = next;
    }

    void UpdateTimecodes()
    {
        UpdateTimecodeList(_timecodeUpdaters);
        UpdateTimecodeList(_bannerTimecodeUpdaters);
    }

    /// <summary>Updates the live timecode blocks and drops the ones a rebuild has detached, so
    /// editing text does not leave dead blocks on the fast timer.</summary>
    static void UpdateTimecodeList(List<(TextBlock Block, Func<string> Text)> list)
    {
        for (var index = list.Count - 1; index >= 0; index--)
        {
            var entry = list[index];
            if (entry.Block.Parent is null)
            {
                list.RemoveAt(index);
                continue;
            }
            UpdateTimecode(entry);
        }
    }

    static string TimecodePlaceholder(string? format)
    {
        var normalized = ScoreboardTemplates.NormalizeTimecodeFormat(format);
        return normalized switch
        {
            "Seconds" => "--:--:--",
            "Minutes" => "--:--",
            "Twelve" => "--:--:--:-- --",
            "TwelveSeconds" => "--:--:-- --",
            "TwelveMinutes" => "--:-- --",
            _ => "--:--:--:--"
        };
    }

    /// <summary>The replay timecode of one fill: the real recording time of the moment the fill has
    /// backed up to. Every camera records the same clock, so the same moment shows the same
    /// timecode on every angle.</summary>
    static string ReplayFillTimecode(TileConfig tile, int fill)
    {
        var format = ScoreboardTemplates.NormalizeTimecodeFormat(tile.TextTimecodeFormat);
        if (ReplaySwitchBus.Shared.MomentFor(fill) is not { } moment) return TimecodePlaceholder(format);
        // Replay timecode uses the recorded clip's frame rate, so the last field is the real
        // frame number (60 fps: 00..59) rather than hundredths. The venue clock still supplies
        // the hour, minute and second.
        var fps = ReplaySwitchBus.Shared.FrameRateFor(fill);
        return VenueControlRuntime.TimecodeFor(moment, fps > 1 ? fps : (double?)null, format);
    }

    static string ReplayTimecodeText(TileConfig tile, int fill) => ReplayFillTimecode(tile, fill);

    /// <summary>A replay timecode plate pinned to the top-left corner of a fill tile, clear of the
    /// bottom-left tile name plate.</summary>
    Border ReplayTimecodePlate(TileConfig tile, int fill)
    {
        var text = new TextBlock
        {
            Text = TimecodePlaceholder(tile.TextTimecodeFormat),
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            FontFamily = new FontFamily("Consolas, Segoe UI"),
            Foreground = Brushes.White
        };
        var plate = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0, 0, 0)),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(8),
            Child = text,
            ToolTip = "Replay timecode: the real clock time of the moment this fill has backed up to. The same moment shows the same timecode on every camera angle."
        };
        // The plate sits on the black picture, not on the operator theme, so keep it white in both
        // themes like the tile name plate.
        ThemeManager.SetSkipTheme(plate, true);
        RegisterTimecode(text, () => ReplayTimecodeText(tile, fill));
        return plate;
    }

    static int TimecodeFormatIndex(string? value)
    {
        var normalized = ScoreboardTemplates.NormalizeTimecodeFormat(value);
        for (var index = 0; index < TimecodeFormatChoices.Length; index++)
            if (string.Equals(TimecodeFormatChoices[index].Value, normalized, StringComparison.Ordinal))
                return index;
        return 0;
    }

    ComboBox TimecodeFormatBox(TileConfig tile, Action changed)
    {
        var box = new ComboBox
        {
            FontSize = 11,
            MinHeight = 26,
            MinWidth = 200,
            VerticalContentAlignment = VerticalAlignment.Center,
            ItemsSource = TimecodeFormatChoices,
            SelectedIndex = TimecodeFormatIndex(tile.TextTimecodeFormat),
            ToolTip = "Timecode format: Full shows hours, minutes, seconds and two finer digits; a shorter or 12-hour clock is offered too."
        };
        box.SelectionChanged += (_, _) =>
        {
            if (_rendering || box.SelectedItem is not TimecodeFormatChoice choice) return;
            var value = ScoreboardTemplates.NormalizeTimecodeFormat(choice.Value);
            if (string.Equals(NormalizeTimecodeFormat(tile.TextTimecodeFormat), value, StringComparison.Ordinal)) return;
            tile.TextTimecodeFormat = value;
            changed();
            SaveTiles();
        };
        return box;
    }

    static string NormalizeTimecodeFormat(string? value) => ScoreboardTemplates.NormalizeTimecodeFormat(value);

    /// <summary>Editor row for a Replay Switch fill tile: show the replay timecode plate on the
    /// tile and pick its format.</summary>
    FrameworkElement? ReplayTimecodeRow(TileConfig tile)
    {
        if (!IsReplayFillKind(tile.Kind)) return null;
        var show = new CheckBox
        {
            Content = "Show replay timecode",
            IsChecked = tile.ShowTimecode,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 8, 4),
            ToolTip = "Show the replay timecode on this fill tile: the real clock time of the moment the fill has backed up to. All camera angles record the same clock, so the same moment shows the same timecode."
        };
        void Apply(bool on)
        {
            if (_rendering) return;
            tile.ShowTimecode = on;
            SaveTiles();
            Dispatcher.BeginInvoke(new Action(RenderTiles));
        }
        show.Checked += (_, _) => Apply(true);
        show.Unchecked += (_, _) => Apply(false);
        var format = TimecodeFormatBox(tile, () => Dispatcher.BeginInvoke(new Action(RenderTiles)));
        var row = new DockPanel();
        row.Children.Add(show);
        row.Children.Add(new TextBlock
        {
            Text = "FORMAT", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = _mutedBrush,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4)
        });
        row.Children.Add(format);
        return row;
    }

    /// <summary>Editor fields for a spacer tile or a fill tile shown with no picture: the tile's
    /// background colour and/or image. The tile stays blank with no text when neither is set.</summary>
    FrameworkElement? FillEditorRow(TileConfig tile)
    {
        if (tile.Kind != MultiviewSourceKind.Blank && !IsFillKind(tile.Kind)) return null;
        void Apply()
        {
            SaveTiles();
            Dispatcher.BeginInvoke(new Action(RenderTiles));
        }

        var chip = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(3),
            BorderBrush = _borderBrush,
            BorderThickness = new Thickness(1),
            Background = Solid("#000000")
        };
        ThemeManager.SetSkipTheme(chip, true);
        var caption = new TextBlock
        {
            Text = "Default",
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(5, 0, 0, 0)
        };
        void RefreshSwatch()
        {
            var custom = NormalizeFillColor(tile.FillColor);
            chip.Background = custom.Length > 0 ? Solid(custom) : Solid("#000000");
            caption.Text = custom.Length > 0 ? "Color" : "Default";
        }
        void SetColor(string color)
        {
            var next = NormalizeFillColor(color);
            if (string.Equals(next, tile.FillColor, StringComparison.OrdinalIgnoreCase)) return;
            tile.FillColor = next;
            Apply();
        }
        RefreshSwatch();
        var pick = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { chip, caption }
            },
            MinHeight = 26,
            MinWidth = 66,
            Padding = new Thickness(6, 0, 8, 0),
            FontSize = 10,
            Margin = new Thickness(0, 0, 4, 0),
            ToolTip = "Choose color… opens the color chooser for this tile's background when it has no picture"
        };
        pick.Click += (_, _) =>
        {
            var initial = NormalizeFillColor(tile.FillColor);
            if (ColorPickerWindow.Pick(this, initial.Length > 0 ? initial : "#000000") is not string picked) return;
            SetColor(picked);
        };
        var colorRow = new DockPanel { Margin = new Thickness(7, 0, 5, 4) };
        colorRow.Children.Add(new TextBlock
        {
            Text = "FILL", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = _mutedBrush,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
        });
        colorRow.Children.Add(pick);
        var swatches = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var swatch in new[] { "", "#000000", "#101820", "#1D3C50", "#17634D", "#7A1E1E", "#FFD166" })
        {
            var color = swatch;
            var dot = new Button
            {
                Width = 20,
                Height = 20,
                MinHeight = 20,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 3, 0),
                Background = color.Length == 0 ? Solid("#000000") : Solid(color),
                BorderBrush = _borderBrush,
                BorderThickness = new Thickness(1),
                ToolTip = color.Length == 0 ? "Solid black (default)" : color,
                Content = color.Length == 0 ? "×" : ""
            };
            ThemeManager.SetSkipTheme(dot, true);
            if (color.Length == 0) dot.Foreground = Brushes.White;
            dot.Click += (_, _) => SetColor(color);
            swatches.Children.Add(dot);
        }
        colorRow.Children.Add(swatches);

        var imageName = new TextBlock
        {
            Text = tile.FillImage.Length == 0 ? "No image"
                : File.Exists(tile.FillImage) ? Path.GetFileName(tile.FillImage) : $"Missing: {Path.GetFileName(tile.FillImage)}",
            FontSize = 10,
            Foreground = _mutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 150
        };
        var choose = new Button
        {
            Content = "Choose image…",
            MinHeight = 26,
            FontSize = 10,
            Padding = new Thickness(8, 0, 8, 0),
            ToolTip = "Choose an image to show on this tile when it has no picture"
        };
        choose.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog
            {
                Title = "Choose an image for this multiview tile",
                Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files (*.*)|*.*",
                CheckFileExists = true
            };
            if (tile.FillImage.Length > 0)
            {
                try
                {
                    var folder = Path.GetDirectoryName(tile.FillImage);
                    if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder)) dialog.InitialDirectory = folder;
                }
                catch { }
            }
            if (dialog.ShowDialog(this) != true) return;
            var next = NormalizeFillImage(dialog.FileName);
            if (string.Equals(next, tile.FillImage, StringComparison.OrdinalIgnoreCase)) return;
            tile.FillImage = next;
            Apply();
        };
        var clear = new Button
        {
            Content = "Remove image",
            MinHeight = 26,
            FontSize = 10,
            Padding = new Thickness(8, 0, 8, 0),
            Margin = new Thickness(4, 0, 0, 0),
            IsEnabled = tile.FillImage.Length > 0,
            ToolTip = "Remove this tile's background image"
        };
        clear.Click += (_, _) =>
        {
            if (tile.FillImage.Length == 0) return;
            tile.FillImage = "";
            Apply();
        };
        var imageRow = new WrapPanel { Margin = new Thickness(7, 0, 5, 4) };
        imageRow.Children.Add(new TextBlock
        {
            Text = "IMAGE", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = _mutedBrush,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
        });
        imageRow.Children.Add(choose);
        imageRow.Children.Add(imageName);
        imageRow.Children.Add(clear);

        var panel = new StackPanel();
        panel.Children.Add(colorRow);
        panel.Children.Add(imageRow);
        return panel;
    }

    /// <summary>Editor fields for a text tile: the words, colour, size (0 fits the tile) and bold.</summary>
    FrameworkElement? TextEditorRow(TileConfig tile, Grid bodyContent)
    {
        if (tile.Kind != MultiviewSourceKind.Text) return null;
        var words = new TextBox
        {
            Text = tile.Text ?? "",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 52,
            MaxHeight = 90,
            FontSize = 11,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(7, 0, 5, 4),
            ToolTip = "Text shown on this tile. Enter starts a new line."
        };
        words.TextChanged += (_, _) =>
        {
            if (_rendering) return;
            tile.Text = words.Text;
            RefreshTextBody(bodyContent, tile);
            SaveTiles();
        };
        // Timecode: the tile can show the live time of day instead of custom words, or the words
        // can carry the timecode through the {{TIMECODE}} token. The format serves both.
        var timecodeCheck = new CheckBox
        {
            Content = "Show timecode",
            IsChecked = tile.TextTimecode,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 8, 4),
            ToolTip = "Show a timecode on this tile instead of the text. TIMECODE FROM picks the live time of day or a Replay Switch fill (A–L). You can also type {{TIMECODE}} in the text to place the timecode inside your own words."
        };
        timecodeCheck.Checked += (_, _) =>
        {
            if (_rendering) return;
            tile.TextTimecode = true;
            RefreshTextBody(bodyContent, tile);
            BuildBottomBanner();
            SaveTiles();
        };
        timecodeCheck.Unchecked += (_, _) =>
        {
            if (_rendering) return;
            tile.TextTimecode = false;
            RefreshTextBody(bodyContent, tile);
            BuildBottomBanner();
            SaveTiles();
        };
        var timecodeFormat = TimecodeFormatBox(tile, () =>
        {
            RefreshTextBody(bodyContent, tile);
            BuildBottomBanner();
        });
        var timecodeRow = new DockPanel();
        timecodeRow.Children.Add(timecodeCheck);
        timecodeRow.Children.Add(new TextBlock
        {
            Text = "FORMAT", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = _mutedBrush,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4)
        });
        timecodeRow.Children.Add(timecodeFormat);
        // Which clock the timecode follows: live time of day, or the recorded moment a chosen
        // Replay Switch fill has rewound to (so the text tile shows where that replay is playing).
        var replayFillBox = new ComboBox
        {
            FontSize = 11,
            MinHeight = 26,
            MinWidth = 200,
            VerticalContentAlignment = VerticalAlignment.Center,
            ItemsSource = TextReplayFillChoices,
            SelectedIndex = NormalizeTextReplayFill(tile.TextReplayFill) + 1,
            ToolTip = "Live clock uses the time of day. A Replay Switch fill (A–L) shows the recorded replay timecode of the moment that fill has backed up to."
        };
        replayFillBox.SelectionChanged += (_, _) =>
        {
            if (_rendering || replayFillBox.SelectedItem is not ReplayFillChoice choice) return;
            var next = NormalizeTextReplayFill(choice.Fill);
            if (tile.TextReplayFill == next) return;
            tile.TextReplayFill = next;
            if (next >= 0) tile.TextTimecode = true;
            if (timecodeCheck.IsChecked != tile.TextTimecode) timecodeCheck.IsChecked = tile.TextTimecode;
            RefreshTextBody(bodyContent, tile);
            BuildBottomBanner();
            SaveTiles();
        };
        var replayFillRow = new DockPanel { Margin = new Thickness(7, 0, 5, 4) };
        replayFillRow.Children.Add(new TextBlock
        {
            Text = "TIMECODE FROM", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = _mutedBrush,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
        });
        replayFillRow.Children.Add(replayFillBox);
        // Text colour: a colour chooser button with a live swatch (no hex box). Empty means the
        // default light text; the quick swatches and the 'A' reset dot change it at once.
        var textChip = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(3),
            BorderBrush = _borderBrush,
            BorderThickness = new Thickness(1),
            Background = Solid("#808080")
        };
        ThemeManager.SetSkipTheme(textChip, true);
        var textCaption = new TextBlock
        {
            Text = "Auto",
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(5, 0, 0, 0)
        };
        void RefreshTextSwatch()
        {
            var hasColor = TrySolidColor(tile.TextColor, out var preview);
            textChip.Background = hasColor ? new SolidColorBrush(preview) : Solid("#808080");
            textCaption.Text = hasColor ? "Color" : "Auto";
        }
        void SetTextColor(string color)
        {
            tile.TextColor = color;
            RefreshTextSwatch();
            RefreshTextBody(bodyContent, tile);
            BuildBottomBanner();
            SaveTiles();
        }
        RefreshTextSwatch();
        var textPick = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { textChip, textCaption }
            },
            MinHeight = 26,
            MinWidth = 66,
            Padding = new Thickness(6, 0, 8, 0),
            FontSize = 10,
            Margin = new Thickness(0, 0, 4, 0),
            ToolTip = "Choose color… opens the color chooser for the text"
        };
        textPick.Click += (_, _) =>
        {
            var initial = NormalizeTextColor(tile.TextColor);
            if (ColorPickerWindow.Pick(this, initial.Length > 0 ? initial : "#F4F7FB") is not string picked) return;
            SetTextColor(NormalizeTextColor(picked));
        };
        var sizeBox = new TextBox
        {
            Width = 48,
            FontSize = 11,
            MinHeight = 26,
            Text = tile.TextSize > 0 ? tile.TextSize.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) : "0",
            TextAlignment = TextAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "Text size in pixels. 0 fits the text to the tile."
        };
        sizeBox.TextChanged += (_, _) =>
        {
            if (_rendering) return;
            if (double.TryParse(sizeBox.Text.Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var size) && size >= 0)
                tile.TextSize = Math.Clamp(size, 0, 400);
            else if (string.IsNullOrWhiteSpace(sizeBox.Text))
                tile.TextSize = 0;
            RefreshTextBody(bodyContent, tile);
            SaveTiles();
        };
        var bold = new CheckBox
        {
            Content = "Bold",
            IsChecked = tile.TextBold,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };
        bold.Checked += (_, _) => { tile.TextBold = true; RefreshTextBody(bodyContent, tile); SaveTiles(); };
        bold.Unchecked += (_, _) => { tile.TextBold = false; RefreshTextBody(bodyContent, tile); SaveTiles(); };
        var swatches = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        foreach (var swatch in new[] { "", "#FFFFFF", "#FFD166", "#38D7A3", "#FF6B6B", "#62A8FF", "#101820" })
        {
            var color = swatch;
            var dot = new Button
            {
                Width = 20,
                Height = 20,
                MinHeight = 20,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 3, 0),
                Background = color.Length == 0 ? Solid("#808080") : Solid(color),
                BorderBrush = _borderBrush,
                BorderThickness = new Thickness(1),
                ToolTip = color.Length == 0 ? "Default light text" : color,
                Content = color.Length == 0 ? "A" : ""
            };
            ThemeManager.SetSkipTheme(dot, true);
            if (color.Length == 0) dot.Foreground = Brushes.White;
            dot.Click += (_, _) => SetTextColor(NormalizeTextColor(color));
            swatches.Children.Add(dot);
        }
        var colorRow = new DockPanel { Margin = new Thickness(7, 0, 5, 4) };
        colorRow.Children.Add(new TextBlock
        {
            Text = "COLOR", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = _mutedBrush,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
        });
        colorRow.Children.Add(textPick);
        colorRow.Children.Add(swatches);
        colorRow.Children.Add(bold);
        var sizeRow = new DockPanel { Margin = new Thickness(7, 0, 5, 4) };
        sizeRow.Children.Add(new TextBlock
        {
            Text = "SIZE", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = _mutedBrush,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
        });
        sizeRow.Children.Add(sizeBox);
        sizeRow.Children.Add(new TextBlock
        {
            Text = "px · 0 fits the tile", FontSize = 10, Foreground = _mutedBrush,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0)
        });
        // Background colour: empty is solid black, like the original text tile. A colour chooser
        // button with a live swatch (no hex box) opens the app colour dialog; the quick swatches
        // change the tile at once.
        var bgChip = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(3),
            BorderBrush = _borderBrush,
            BorderThickness = new Thickness(1),
            Background = Solid("#000000")
        };
        ThemeManager.SetSkipTheme(bgChip, true);
        var bgCaption = new TextBlock
        {
            Text = "Default",
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(5, 0, 0, 0)
        };
        void RefreshBgSwatch()
        {
            var custom = NormalizeTextColor(tile.TextBackground);
            bgChip.Background = custom.Length > 0 ? Solid(custom) : Solid("#000000");
            bgCaption.Text = custom.Length > 0 ? "Color" : "Default";
        }
        void SetBgColor(string color)
        {
            tile.TextBackground = NormalizeTextColor(color);
            RefreshBgSwatch();
            RefreshTextBody(bodyContent, tile);
            BuildBottomBanner();
            SaveTiles();
        }
        RefreshBgSwatch();
        var bgPick = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { bgChip, bgCaption }
            },
            MinHeight = 26,
            MinWidth = 66,
            Padding = new Thickness(6, 0, 8, 0),
            FontSize = 10,
            Margin = new Thickness(0, 0, 4, 0),
            ToolTip = "Choose color… opens the color chooser for the background behind this text"
        };
        bgPick.Click += (_, _) =>
        {
            var initial = NormalizeTextColor(tile.TextBackground);
            if (ColorPickerWindow.Pick(this, initial.Length > 0 ? initial : "#000000") is not string picked) return;
            SetBgColor(picked);
        };
        var bgSwatches = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
        foreach (var swatch in new[] { "", "#000000", "#101820", "#1D3C50", "#17634D", "#7A1E1E", "#FFD166" })
        {
            var color = swatch;
            var dot = new Button
            {
                Width = 20,
                Height = 20,
                MinHeight = 20,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 3, 0),
                Background = color.Length == 0 ? Solid("#000000") : Solid(color),
                BorderBrush = _borderBrush,
                BorderThickness = new Thickness(1),
                ToolTip = color.Length == 0 ? "Solid black (default)" : color,
                Content = color.Length == 0 ? "×" : ""
            };
            ThemeManager.SetSkipTheme(dot, true);
            if (color.Length == 0) dot.Foreground = Brushes.White;
            dot.Click += (_, _) => SetBgColor(color);
            bgSwatches.Children.Add(dot);
        }
        var bgRow = new DockPanel { Margin = new Thickness(7, 0, 5, 4) };
        bgRow.Children.Add(new TextBlock
        {
            Text = "BG", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = _mutedBrush,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
        });
        bgRow.Children.Add(bgPick);
        bgRow.Children.Add(bgSwatches);

        // Font family: an editable list of installed and imported fonts, shown by NAME only (an
        // imported font's file URI is never printed in the box). Choosing a row stores the choice's
        // source (family name or file-backed URI); typing a name resolves to the same source.
        var savedFont = NormalizeFontName(tile.TextFont);
        var fontBox = new ComboBox
        {
            IsEditable = true,
            FontSize = 11,
            MinHeight = 26,
            VerticalContentAlignment = VerticalAlignment.Center,
            ItemsSource = FontCatalog.All,
            Text = savedFont.Length > 0 ? FontCatalog.ChoiceFor(savedFont).Label : "",
            ToolTip = "Font family for this text. Empty uses Segoe UI."
        };
        void ApplyFont()
        {
            if (_rendering) return;
            var typedText = fontBox.Text ?? "";
            var value = fontBox.SelectedItem is FontChoice selected
                && (typedText.Trim().Length == 0 || string.Equals(typedText.Trim(), selected.ToString(), StringComparison.OrdinalIgnoreCase))
                ? selected.Source
                : ResolveTypedFont(typedText);
            value = NormalizeFontName(value);
            if (string.Equals(value, NormalizeFontName(tile.TextFont), StringComparison.Ordinal)) return;
            tile.TextFont = value;
            RefreshTextBody(bodyContent, tile);
            BuildBottomBanner();
            SaveTiles();
        }
        fontBox.SelectionChanged += (_, _) => ApplyFont();
        fontBox.LostFocus += (_, _) => ApplyFont();
        fontBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { ApplyFont(); e.Handled = true; } };
        var fontRow = new DockPanel { Margin = new Thickness(7, 0, 5, 4) };
        fontRow.Children.Add(new TextBlock
        {
            Text = "FONT", FontSize = 9, FontWeight = FontWeights.Bold, Foreground = _mutedBrush,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
        });
        fontRow.Children.Add(fontBox);

        // Bottom banner: the text leaves the grid and spans the full wall width at the bottom edge.
        var bottom = new CheckBox
        {
            Content = "Show as a banner at the bottom of the multiview",
            IsChecked = tile.TextBottom,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 5, 4),
            ToolTip = "Draw this text as a strip along the bottom of the wall instead of a tile cell. Bottom texts sit side by side and wrap below when the wall has fewer columns."
        };
        bottom.Checked += (_, _) =>
        {
            if (_rendering) return;
            tile.TextBottom = true;
            SaveTiles();
            BuildBottomBanner();
        };
        bottom.Unchecked += (_, _) =>
        {
            if (_rendering) return;
            tile.TextBottom = false;
            SaveTiles();
            BuildBottomBanner();
        };
        var panel = new StackPanel();
        panel.Children.Add(words);
        panel.Children.Add(timecodeRow);
        panel.Children.Add(replayFillRow);
        panel.Children.Add(colorRow);
        panel.Children.Add(sizeRow);
        panel.Children.Add(bgRow);
        panel.Children.Add(fontRow);
        panel.Children.Add(bottom);
        return panel;
    }

    /// <summary>Rebuilds the bottom banner from the text tiles that are docked to the bottom edge.
    /// The higher a bottom tile sits in the tile list, the higher its priority: it comes first
    /// (leftmost). Several bottom tiles sit side by side and wrap below the previous ones when the
    /// wall has fewer columns than bottom text tiles.</summary>
    void BuildBottomBanner()
    {
        _bottomBanner.Children.Clear();
        _bottomBanner.ColumnDefinitions.Clear();
        _bottomBanner.RowDefinitions.Clear();
        _bannerTimecodeUpdaters.Clear();
        var banners = _tiles.Where(IsBottomText).ToList();
        if (_editing || _maximized || banners.Count == 0)
        {
            _bottomBanner.Visibility = Visibility.Collapsed;
            return;
        }
        var wallColumns = Math.Max(1, _wallTiles.Columns);
        // Up to the wall's column count share one row (a single text stays full width); the rest
        // start a new line below the previous ones.
        var columns = Math.Min(wallColumns, banners.Count);
        var rows = (int)Math.Ceiling(banners.Count / (double)columns);
        for (var column = 0; column < columns; column++)
            _bottomBanner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var row = 0; row < rows; row++)
            _bottomBanner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var index = 0; index < banners.Count; index++)
        {
            var strip = BottomBannerStrip(banners[index]);
            Grid.SetColumn(strip, index % columns);
            Grid.SetRow(strip, index / columns);
            _bottomBanner.Children.Add(strip);
        }
        _bottomBanner.Visibility = Visibility.Visible;
    }

    /// <summary>One full-width text strip for the bottom banner: same text, colour, background, font,
    /// size and weight as a text tile, docked to the bottom edge of the wall.</summary>
    UIElement BottomBannerStrip(TileConfig tile)
    {
        var text = StyledText(tile);
        if (IsTimecodeText(tile)) RegisterTimecode(text, () => LiveText(tile), banner: true);
        text.VerticalAlignment = VerticalAlignment.Center;
        UIElement content;
        if (tile.TextSize > 0)
        {
            text.FontSize = Math.Clamp(tile.TextSize, 4, 400);
            text.Margin = new Thickness(18, 6, 18, 6);
            content = text;
        }
        else
        {
            text.FontSize = 64;
            text.Width = 1400;
            content = new Viewbox
            {
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                Height = 58,
                Margin = new Thickness(18, 5, 18, 5),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                Child = text
            };
        }
        var strip = new Border
        {
            Background = TextBackdrop(tile),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ClipToBounds = true,
            Child = content
        };
        ThemeManager.SetSkipTheme(strip, true);
        return strip;
    }

    Border LabelPlate(string text, string position, out TextBlock labelText)
    {
        var outside = position.StartsWith("Outside", StringComparison.Ordinal);
        var top = position.Contains("Top", StringComparison.Ordinal);
        var center = position.Contains("Center", StringComparison.Ordinal);
        var right = position.EndsWith("Right", StringComparison.Ordinal);
        labelText = new TextBlock
        {
            Text = text,
            FontFamily = FontCatalog.Resolve(_labelFont),
            FontSize = _labelSize,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 520
        };
        ThemeManager.SetSkipTheme(labelText, true);
        var plate = new Border
        {
            HorizontalAlignment = right ? HorizontalAlignment.Right
                : center ? HorizontalAlignment.Center : HorizontalAlignment.Left,
            VerticalAlignment = outside ? VerticalAlignment.Center
                : top ? VerticalAlignment.Top : VerticalAlignment.Bottom,
            Background = new SolidColorBrush(Color.FromArgb(0xD8, 0, 0, 0)),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(Math.Round(_labelSize * 0.45), Math.Round(_labelSize * 0.2),
                Math.Round(_labelSize * 0.45), Math.Round(_labelSize * 0.2)),
            Margin = outside ? (top ? new Thickness(6, 2, 6, 4) : new Thickness(6, 4, 6, 2)) : new Thickness(8),
            Child = labelText
        };
        // The name sits on the black picture, not on the operator theme, so keep it white in both
        // themes instead of letting the window-wide theme pass repaint it dark.
        ThemeManager.SetSkipTheme(plate, true);
        return plate;
    }

    string TileLabel(TileConfig tile)
    {
        if (!string.IsNullOrWhiteSpace(tile.Name)) return tile.Name.Trim();
        switch (tile.Kind)
        {
            case MultiviewSourceKind.ProgramPreview:
                var display = ResolveDisplay(tile.DisplayId);
                var layout = !string.IsNullOrWhiteSpace(tile.LayoutId) ? _catalog.FindLayout(tile.LayoutId) : null;
                return layout is not null ? $"PROGRAM · {layout.Name}" : $"PROGRAM · {display?.Name ?? "preview"}";
            case MultiviewSourceKind.AudienceOutput:
                return $"AUDIENCE · {ResolveDisplay(tile.DisplayId)?.Name ?? "output"}";
            case MultiviewSourceKind.Camera:
                return _session.Library.FirstOrDefault(entry => entry.IsCamera && entry.CameraIndex == tile.CameraIndex)?.Label
                    ?? CameraFeed.CameraName(tile.CameraIndex);
            case MultiviewSourceKind.Replay:
                return "REPLAY · live / recorded preview";
            case MultiviewSourceKind.ClipFillA:
            case MultiviewSourceKind.ClipFillB:
            case MultiviewSourceKind.ClipFill:
            case MultiviewSourceKind.ReplayPreviewA:
            case MultiviewSourceKind.ReplayPreviewB:
            case MultiviewSourceKind.ReplayPreviewFill:
            case MultiviewSourceKind.CameraSwitchFill:
                return FillSourceLabel(tile.Kind, EffectiveFill(tile.Kind, tile.FillIndex));
            case MultiviewSourceKind.Text:
                return "";
            default:
                return "";
        }
    }

    bool IsFocused(TileConfig tile) =>
        _showSelection && _tiles.Count > 0
        && ReferenceEquals(tile, _tiles[Math.Clamp(_focusedIndex, 0, _tiles.Count - 1)]);

    /// <summary>Escape clears the green outline: the wall then reads as a clean picture.</summary>
    void ClearSelection()
    {
        _showSelection = false;
        UpdateSelectionBorders();
        Focus();
    }

    void UpdateSelectionBorders()
    {
        if (_editing) return;
        foreach (var border in _wallTiles.Children.OfType<Border>())
            if (border.Tag is TileConfig tile)
                border.BorderBrush = IsFocused(tile) ? Solid("#38D7A3") : Brushes.Transparent;
    }

    void SelectTile(TileConfig tile, bool maximize)
    {
        var index = _tiles.IndexOf(tile);
        if (index < 0) return;
        _focusedIndex = index;
        _showSelection = true;
        if (maximize)
        {
            _maximized = true;
            RenderTiles();
        }
        else UpdateSelectionBorders();
        Focus();
    }

    bool TryCameraAction(string actionId)
    {
        switch (actionId)
        {
            case "camera.left": MoveFocus(-1, 0); return true;
            case "camera.right": MoveFocus(1, 0); return true;
            case "camera.up": MoveFocus(0, -1); return true;
            case "camera.down": MoveFocus(0, 1); return true;
            case "camera.enter":
                if (_tiles[_focusedIndex].Kind == MultiviewSourceKind.Blank) return true;
                _maximized = !_maximized;
                RenderTiles();
                Focus();
                return true;
            case "camera.back":
                if (!_maximized) return false;
                _maximized = false;
                RenderTiles();
                Focus();
                return true;
            default:
                return false;
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // The border px box used to keep keyboard focus after Enter, so keys typed for the wall
        // stayed in the field (and Escape did nothing). Commit and explicitly leave the field.
        if (_editing && _borderThicknessBox.IsKeyboardFocusWithin)
        {
            var borderKey = e.Key == Key.System ? e.SystemKey : e.Key;
            if (borderKey == Key.Enter)
            {
                e.Handled = true;
                CommitBorderThickness();
                LeaveBorderThicknessBox();
                return;
            }
            if (borderKey == Key.Escape)
            {
                e.Handled = true;
                _borderThicknessBox.Text = _borderThickness.ToString(System.Globalization.CultureInfo.InvariantCulture);
                LeaveBorderThicknessBox();
                return;
            }
            if (borderKey == Key.Tab)
            {
                // Commit the value, then let WPF move focus to the next control normally.
                CommitBorderThickness();
            }
            return;
        }
        if (!_editing && _tiles.Count > 0)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            // This wall's own list first, then the console's camera keys, so an existing binding keeps
            // working while a key can also be set for the Multiview alone.
            var settings = KeybindStore.Load();
            var bound = KeybindStore.Match(settings, WindowKeys.Multiview, key, Keyboard.Modifiers)
                ?? KeybindStore.Match(settings, key, Keyboard.Modifiers);
            if (bound is not null && TryCameraAction(bound))
            {
                e.Handled = true;
                return;
            }
            // A bound action that belongs to the console must not make Enter or the arrow keys inert.
            switch (key)
            {
                case Key.Left: MoveFocus(-1, 0); e.Handled = true; return;
                case Key.Right: MoveFocus(1, 0); e.Handled = true; return;
                case Key.Up: MoveFocus(0, -1); e.Handled = true; return;
                case Key.Down: MoveFocus(0, 1); e.Handled = true; return;
                case Key.Enter:
                    if (_tiles[_focusedIndex].Kind != MultiviewSourceKind.Blank)
                    {
                        _maximized = !_maximized;
                        RenderTiles();
                        Focus();
                        e.Handled = true;
                    }
                    return;
                case Key.Escape:
                    if (_maximized)
                    {
                        _maximized = false;
                        RenderTiles();
                        Focus();
                        e.Handled = true;
                    }
                    else if (_showSelection)
                    {
                        // Esc is the wall's "show me the picture" key: the green outline goes.
                        ClearSelection();
                        e.Handled = true;
                    }
                    return;
            }
        }
        base.OnPreviewKeyDown(e);
    }

    /// <summary>Moves through the wall's actual grid. Up and Down change rows; Left and Right
    /// change columns. In the enlarged single-tile view the same arrows step through cameras.</summary>
    void MoveFocus(int dx, int dy)
    {
        if (_tiles.Count == 0) return;
        var index = Math.Clamp(_focusedIndex, 0, _tiles.Count - 1);
        var columns = Math.Max(1, _maximized ? 1 : _wallTiles.Columns);
        if (dy != 0)
        {
            var row = Math.Clamp(index / columns + dy, 0, (_tiles.Count - 1) / columns);
            index = Math.Min(row * columns + index % columns, _tiles.Count - 1);
        }
        if (dx != 0)
        {
            var target = index + dx;
            if (target < 0 || target >= _tiles.Count) return;
            index = target;
        }
        _focusedIndex = index;
        _showSelection = true;
        // Moving the selection is only a border change on the full wall. Rebuilding the tiles made
        // every camera flash black because each Image lost its Source until the next frame arrived.
        if (_maximized) RenderTiles();
        else UpdateSelectionBorders();
        Focus();
    }

    void ApplyChoice(TileConfig tile, SourceChoice choice)
    {
        tile.Kind = choice.Kind;
        tile.FillIndex = IsFillKind(choice.Kind) ? EffectiveFill(choice.Kind, choice.FillIndex) : -1;
        tile.DisplayId = choice.Kind is MultiviewSourceKind.ProgramPreview or MultiviewSourceKind.AudienceOutput
            ? choice.DisplayId : "";
        tile.CameraIndex = choice.Kind == MultiviewSourceKind.Camera ? choice.CameraIndex : -1;
        tile.LayoutId = choice.Kind == MultiviewSourceKind.ProgramPreview ? choice.LayoutId : "";
        if (choice.Kind == MultiviewSourceKind.Text && string.IsNullOrWhiteSpace(tile.Text)) tile.Text = "TEXT";
        if (choice.Kind != MultiviewSourceKind.Text)
        {
            tile.TextTimecode = false;
            tile.TextReplayFill = -1;
        }
        if (!IsReplayFillKind(choice.Kind)) tile.ShowTimecode = false;
        if (choice.Kind != MultiviewSourceKind.Text && !IsReplayFillKind(choice.Kind)) tile.TextTimecodeFormat = "";
    }

    static bool Matches(SourceChoice choice, TileConfig tile) =>
        choice.Kind == tile.Kind
        && (choice.Kind is not (MultiviewSourceKind.ProgramPreview or MultiviewSourceKind.AudienceOutput)
            || string.Equals(choice.DisplayId, tile.DisplayId, StringComparison.OrdinalIgnoreCase))
        && (choice.Kind != MultiviewSourceKind.ProgramPreview
            || string.Equals(choice.LayoutId, tile.LayoutId, StringComparison.OrdinalIgnoreCase))
        && (choice.Kind != MultiviewSourceKind.Camera || choice.CameraIndex == tile.CameraIndex)
        && (!IsFillKind(choice.Kind)
            || EffectiveFill(choice.Kind, choice.FillIndex) == EffectiveFill(tile.Kind, tile.FillIndex));

    List<SourceChoice> SourceChoices(TileConfig tile)
    {
        var choices = new List<SourceChoice>();
        foreach (var display in _catalog.Displays)
            choices.Add(new SourceChoice(MultiviewSourceKind.ProgramPreview, display.Id, -1, $"PROGRAM PREVIEW · {display.Name}"));
        // Any layout, on air or not. This lets a director check a lower third or an alternate look
        // without staging it on the desk and risking it going out by accident.
        foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
                choices.Add(new SourceChoice(MultiviewSourceKind.ProgramPreview, display.Id, -1,
                    $"LAYOUT · {display.Name} / {layout.Name}", layout.Id));
        foreach (var display in _catalog.Displays)
            choices.Add(new SourceChoice(MultiviewSourceKind.AudienceOutput, display.Id, -1, $"AUDIENCE OUTPUT · {display.Name}"));
        if (tile.Kind == MultiviewSourceKind.Replay || !_tiles.Any(other => other.Kind == MultiviewSourceKind.Replay))
            choices.Add(new SourceChoice(MultiviewSourceKind.Replay, "", -1, "REPLAY · live / recorded preview"));
        // Every fill of the clip server, Replay Switch and Camera Switch desks (A..L), so a
        // director can watch any individual fill on the wall beside the programme and cameras.
        for (var fill = 0; fill < MaxFills; fill++)
        {
            var clipKind = fill == 0 ? MultiviewSourceKind.ClipFillA
                : fill == 1 ? MultiviewSourceKind.ClipFillB : MultiviewSourceKind.ClipFill;
            choices.Add(new SourceChoice(clipKind, "", -1, FillSourceLabel(fill < 2 ? clipKind : MultiviewSourceKind.ClipFill, fill), FillIndex: fill));
        }
        for (var fill = 0; fill < MaxFills; fill++)
        {
            var replayKind = fill == 0 ? MultiviewSourceKind.ReplayPreviewA
                : fill == 1 ? MultiviewSourceKind.ReplayPreviewB : MultiviewSourceKind.ReplayPreviewFill;
            choices.Add(new SourceChoice(replayKind, "", -1, FillSourceLabel(fill < 2 ? replayKind : MultiviewSourceKind.ReplayPreviewFill, fill), FillIndex: fill));
        }
        for (var fill = 0; fill < MaxFills; fill++)
            choices.Add(new SourceChoice(MultiviewSourceKind.CameraSwitchFill, "", -1, FillSourceLabel(MultiviewSourceKind.CameraSwitchFill, fill), FillIndex: fill));
        // Every capture device, whether or not it was added to the media library first. A camera
        // plugged in mid-show can be put on the wall immediately.
        foreach (var device in _session.CameraDevices().OrderBy(device => device.Index))
            choices.Add(new SourceChoice(MultiviewSourceKind.Camera, "", device.Index, $"CAMERA · {device.Label}"));
        choices.Add(new SourceChoice(MultiviewSourceKind.Text, "", -1, "TEXT · custom text"));
        choices.Add(new SourceChoice(MultiviewSourceKind.Blank, "", -1, "BLANK · spacer"));
        return choices;
    }

    static void DetachFromParent(FrameworkElement element)
    {
        switch (element.Parent)
        {
            case Panel panel: panel.Children.Remove(element); break;
            case ContentControl content: content.Content = null; break;
            case Decorator decorator: decorator.Child = null; break;
        }
    }

    UIElement BuildBody(TileConfig tile)
    {
        switch (tile.Kind)
        {
            case MultiviewSourceKind.ProgramPreview:
                return ProgramPreview(tile.DisplayId, tile.LayoutId);
            case MultiviewSourceKind.AudienceOutput:
                return AudienceOutput(tile.DisplayId);
            case MultiviewSourceKind.Camera:
                return CameraTile(tile.CameraIndex);
            case MultiviewSourceKind.Replay:
                return _replayBody;
            case MultiviewSourceKind.ClipFillA:
            case MultiviewSourceKind.ClipFillB:
            case MultiviewSourceKind.ClipFill:
            {
                var fill = EffectiveFill(tile.Kind, tile.FillIndex);
                return FeedTile(() => LiveClipsBus.Shared.FillPictureFor(fill), tile);
            }
            case MultiviewSourceKind.ReplayPreviewA:
            case MultiviewSourceKind.ReplayPreviewB:
            case MultiviewSourceKind.ReplayPreviewFill:
            {
                var fill = EffectiveFill(tile.Kind, tile.FillIndex);
                var feed = FeedTile(() => ReplaySwitchBus.Shared.PictureFor(fill), tile);
                if (!tile.ShowTimecode) return feed;
                var host = new Grid();
                host.Children.Add(feed);
                host.Children.Add(ReplayTimecodePlate(tile, fill));
                return host;
            }
            case MultiviewSourceKind.CameraSwitchFill:
            {
                var fill = EffectiveFill(tile.Kind, tile.FillIndex);
                return FeedTile(() => CameraSwitchBus.Shared.PictureFor(fill), tile);
            }
            case MultiviewSourceKind.Text:
                return TextTile(tile);
            default:
                // A spacer is a deliberate hole in the wall: black or its chosen colour/image, no text.
                return FillTile(tile);
        }
    }

    /// <summary>The colour behind a spacer or an empty fill tile; solid black when none is set.</summary>
    static Brush FillColorBackdrop(TileConfig tile)
    {
        var custom = NormalizeFillColor(tile.FillColor);
        return custom.Length > 0 ? Solid(custom) : Solid("#000000");
    }

    /// <summary>Adds the chosen fill image as a fitted, centred layer over the tile colour.</summary>
    static void AddFillImage(Grid host, TileConfig tile)
    {
        if (LoadFillImageBrush(tile.FillImage) is not { } image) return;
        host.Children.Add(new Grid { Background = image, IsHitTestVisible = false });
    }

    /// <summary>A spacer tile: no content, only its background colour and/or fitted image.</summary>
    UIElement FillTile(TileConfig tile)
    {
        var body = new Grid { Background = FillColorBackdrop(tile), ClipToBounds = true };
        ThemeManager.SetSkipTheme(body, true);
        AddFillImage(body, tile);
        return body;
    }

    UIElement ProgramPreview(string displayId, string layoutId)
    {
        var id = ResolveDisplay(displayId)?.Id ?? _program.DisplayId;
        var view = new ScorebugCanvasView(_catalog, _engine,
            stateProvider: () => _engine.State,
            playback: _playback,
            layoutProvider: () => !string.IsNullOrWhiteSpace(layoutId)
                ? _catalog.FindLayout(layoutId) ?? _program.LayoutFor(id) ?? _catalog.PublishedCompositeOf(id)
                : _program.LayoutFor(id) ?? _catalog.PublishedCompositeOf(id),
            displayId: id,
            automation: _automation);
        _canvasViews.Add(view);
        _programPreviewViews.Add(view);
        return view;
    }

    /// <summary>A live feed tile fed by a shared picture source (clips fill, replay preview or
    /// camera fill). With no picture it is blank: its chosen colour/image, and never text.</summary>
    UIElement FeedTile(Func<ImageSource?> picture, TileConfig tile)
    {
        var image = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var host = new Grid { Background = FillColorBackdrop(tile), ClipToBounds = true };
        ThemeManager.SetSkipTheme(host, true);
        AddFillImage(host, tile);
        host.Children.Add(image);
        void Update()
        {
            var source = picture();
            if (!ReferenceEquals(image.Source, source)) image.Source = source;
            image.Visibility = source is null ? Visibility.Collapsed : Visibility.Visible;
        }
        Update();
        _feedUpdaters.Add(Update);
        return host;
    }

    UIElement AudienceOutput(string displayId)
    {
        var id = ResolveDisplay(displayId)?.Id ?? _program.DisplayId;
        var view = new ScorebugCanvasView(_catalog, _publishedEngine,
            playback: _playback,
            muteVideo: true,
            layoutProvider: () => _catalog.PublishedCompositeOf(id),
            onAirVideo: true,
            displayId: id,
            automation: _automation);
        _canvasViews.Add(view);
        return view;
    }

    UIElement CameraTile(int cameraIndex)
    {
        var entry = _session.Library.FirstOrDefault(candidate => candidate.IsCamera && candidate.CameraIndex == cameraIndex);
        // A discovered device without a library entry is still a camera; draw it and let the
        // operator add a tag later instead of showing an empty "not found" card.
        if (entry is null && !_session.CameraDevices().Any(device => device.Index == cameraIndex))
            return Hint("CAMERA NOT FOUND", "Plug the camera in, then choose it again.");
        var picture = new Image { Stretch = Stretch.Uniform };
        // Every camera tile carries a level bar while the setting is on. One that names a
        // microphone reads that microphone; the others read the show's master mix, so the wall
        // always shows where the sound is instead of silently drawing nothing.
        if (_preferences.MultiviewCameraSoundBars && entry is not null)
        {
            var host = new Grid();
            host.Children.Add(picture);
            host.Children.Add(SoundBar(entry));
            RegisterCameraFeed(entry.CameraIndex, picture);
            return host;
        }
        var feed = CameraFeed.Get(cameraIndex);
        var lastShown = DateTime.MinValue;
        // Frames arrive at capture rate; the mosaic only repaints ten times a second.
        Action<BitmapSource> handler = frame =>
        {
            var now = DateTime.UtcNow;
            if ((now - lastShown).TotalMilliseconds < 100) return;
            lastShown = now;
            Dispatcher.BeginInvoke(new Action(() => picture.Source = frame));
        };
        feed.FrameReady += handler;
        feed.Start();
        _cameraHandlers.Add((feed, handler));
        return picture;
    }

    /// <summary>Subscribes a tile's picture to its camera without adding any chrome around it.</summary>
    void RegisterCameraFeed(int cameraIndex, Image picture)
    {
        var feed = CameraFeed.Get(cameraIndex);
        var lastShown = DateTime.MinValue;
        Action<BitmapSource> handler = frame =>
        {
            var now = DateTime.UtcNow;
            if ((now - lastShown).TotalMilliseconds < 100) return;
            lastShown = now;
            Dispatcher.BeginInvoke(new Action(() => picture.Source = frame));
        };
        feed.FrameReady += handler;
        feed.Start();
        _cameraHandlers.Add((feed, handler));
    }

    /// <summary>A compact stereo peak/RMS/hold meter pinned to a camera tile's right edge.</summary>
    Border SoundBar(MediaEntry camera)
    {
        var source = _session.MicrophoneFor(camera) is { } microphone
            ? microphone.Label
            : "no microphone linked · master mix";
        var meter = new TileSoundMeter(camera.Label, source);
        _meters.Add((camera, meter));
        return meter.Visual;
    }

    /// <summary>Moves every camera sound meter to the level of the microphone behind it.</summary>
    void UpdateMeters()
    {
        foreach (var (camera, meter) in _meters)
        {
            var microphone = _session.MicrophoneFor(camera);
            if (microphone is null)
            {
                meter.Update(SoundLevelMeter.ReadMasterMetering());
                continue;
            }
            // The microphone feed measures its own input with the same stereo peak/RMS/hold shape.
            meter.Update(MicrophoneFeed.Get(microphone.MicrophoneIndex).ReadMetering());
        }
    }

    /// <summary>
    /// One camera tile's compact stereo meter: labelled L and R vertical segmented columns with a
    /// thin RMS bar, slow peak-hold markers, a dBFS scale labelled every 10 dB and a red frame plus
    /// hold markers when either channel clips.
    /// </summary>
    sealed class TileSoundMeter
    {
        static readonly Brush Unlit = Solid("#1B2430");
        static readonly Brush Green = Solid("#38D7A3");
        static readonly Brush Amber = Solid("#E8B23A");
        static readonly Brush Red = Solid("#FF6B6B");
        static readonly Brush NormalBorder = new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF));
        readonly MeterChannel _left = new();
        readonly MeterChannel _right = new();
        readonly Border _frame;
        bool _clipped;

        public Border Visual => _frame;

        public TileSoundMeter(string cameraLabel, string source)
        {
            NormalBorder.Freeze();
            var grid = new Grid { ClipToBounds = true };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            foreach (var (text, column) in new[] { ("L", 0), ("R", 2) })
            {
                var channelName = new TextBlock
                {
                    Text = text,
                    FontSize = 7,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    Opacity = 0.85,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                ThemeManager.SetSkipTheme(channelName, true);
                Grid.SetRow(channelName, 0);
                Grid.SetColumn(channelName, column);
                grid.Children.Add(channelName);
            }
            Grid.SetRow(_left.Host, 1);
            Grid.SetColumn(_left.Host, 0);
            grid.Children.Add(_left.Host);
            Grid.SetRow(_right.Host, 1);
            Grid.SetColumn(_right.Host, 2);
            grid.Children.Add(_right.Host);

            var scale = new Canvas { IsHitTestVisible = false };
            Grid.SetRow(scale, 1);
            Grid.SetColumn(scale, 0);
            Grid.SetColumnSpan(scale, 3);
            grid.Children.Add(scale);
            var scaleLabels = new Canvas { IsHitTestVisible = false };
            Grid.SetRow(scaleLabels, 1);
            Grid.SetColumn(scaleLabels, 4);
            grid.Children.Add(scaleLabels);
            scale.SizeChanged += (_, _) => BuildScale(scale, scaleLabels);
            scaleLabels.SizeChanged += (_, _) => BuildScale(scale, scaleLabels);

            _frame = new Border
            {
                Width = 53,
                Margin = new Thickness(4),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Stretch,
                Background = new SolidColorBrush(Color.FromArgb(0xA8, 0, 0, 0)),
                BorderBrush = NormalBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(3),
                Child = grid,
                ToolTip = $"{cameraLabel} · {source} · stereo L/R peak/RMS, peak hold, clip, 10 dB scale"
            };
            ThemeManager.SetSkipTheme(_frame, true);
        }

        public void Update(SoundMeterReading reading)
        {
            _left.Update(reading.PeakLeft, reading.RmsLeft, reading.HoldLeft, reading.ClipLeft);
            _right.Update(reading.PeakRight, reading.RmsRight, reading.HoldRight, reading.ClipRight);
            var clipped = reading.Clipped;
            if (clipped == _clipped) return;
            _clipped = clipped;
            _frame.BorderBrush = clipped ? Red : NormalBorder;
            _frame.BorderThickness = new Thickness(clipped ? 2 : 1);
        }

        void BuildScale(Canvas ticks, Canvas labels)
        {
            ticks.Children.Clear();
            labels.Children.Clear();
            var width = ticks.ActualWidth;
            var height = ticks.ActualHeight;
            if (width < 4 || height < 8) return;
            // Mark every 10 dBFS on the L/R bars and print the value beside the scale.
            foreach (var db in new[] { 0.0, -10.0, -20.0, -30.0, -40.0, -50.0, -60.0 })
            {
                var fraction = (db + 60) / 60;
                var line = new Border
                {
                    Width = width,
                    Height = 1,
                    Background = Brushes.White,
                    Opacity = 0.28,
                    IsHitTestVisible = false
                };
                ThemeManager.SetSkipTheme(line, true);
                Canvas.SetLeft(line, 0);
                Canvas.SetTop(line, Math.Clamp(height * (1 - fraction), 0, Math.Max(0, height - 1)));
                ticks.Children.Add(line);
            }
            var labelHeight = labels.ActualHeight;
            if (labelHeight < 8) return;
            foreach (var db in new[] { 0.0, -10.0, -20.0, -30.0, -40.0, -50.0, -60.0 })
            {
                var fraction = (db + 60) / 60;
                var text = new TextBlock
                {
                    Text = ((int)db).ToString(CultureInfo.InvariantCulture),
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 7,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    Opacity = 0.8,
                    IsHitTestVisible = false
                };
                ThemeManager.SetSkipTheme(text, true);
                Canvas.SetLeft(text, 1);
                Canvas.SetTop(text, Math.Clamp(height * (1 - fraction) - 4.5, 0, Math.Max(0, labelHeight - 9)));
                labels.Children.Add(text);
            }
        }

        internal static double LevelFraction(double level)
        {
            if (level <= 0.0005) return 0;
            return Math.Clamp((SoundLevelMeter.Decibels(level) + 60) / 60, 0, 1);
        }

        sealed class MeterChannel
        {
            const int SegmentCount = 16;
            readonly Border[] _segments = new Border[SegmentCount];
            readonly Border _rms;
            readonly Border _hold;
            int _lit = -1;
            double _rmsHeight = -1;
            double _holdBottom = -1;

            public Grid Host { get; } = new() { ClipToBounds = true };

            public MeterChannel()
            {
                var stack = new UniformGrid
                {
                    Rows = SegmentCount,
                    Columns = 1,
                    VerticalAlignment = VerticalAlignment.Stretch
                };
                for (var index = 0; index < SegmentCount; index++)
                {
                    var fraction = (SegmentCount - index) / (double)SegmentCount;
                    var brush = fraction > 0.95 ? Red : fraction > 0.80 ? Amber : Green;
                    var segment = new Border
                    {
                        Background = Unlit,
                        CornerRadius = new CornerRadius(1),
                        Margin = new Thickness(0, 0, 0, 1),
                        Tag = brush
                    };
                    ThemeManager.SetSkipTheme(segment, true);
                    _segments[index] = segment;
                    stack.Children.Add(segment);
                }
                Host.Children.Add(stack);
                _rms = new Border
                {
                    Width = 2,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Background = Brushes.White,
                    Opacity = 0.85,
                    IsHitTestVisible = false,
                    Visibility = Visibility.Collapsed
                };
                ThemeManager.SetSkipTheme(_rms, true);
                Host.Children.Add(_rms);
                _hold = new Border
                {
                    Height = 2,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Background = Brushes.White,
                    IsHitTestVisible = false,
                    Visibility = Visibility.Collapsed
                };
                ThemeManager.SetSkipTheme(_hold, true);
                Host.Children.Add(_hold);
            }

            public void Update(double peak, double rms, double hold, bool clip)
            {
                var lit = (int)Math.Round(TileSoundMeter.LevelFraction(peak) * SegmentCount);
                if (lit != _lit)
                {
                    _lit = lit;
                    for (var index = 0; index < _segments.Length; index++)
                        _segments[index].Background = index >= SegmentCount - lit ? (Brush)_segments[index].Tag : Unlit;
                }
                var height = Host.ActualHeight;
                if (height <= 4) return;
                var rmsHeight = Math.Round(height * TileSoundMeter.LevelFraction(rms));
                if (Math.Abs(_rmsHeight - rmsHeight) > 0.5)
                {
                    _rmsHeight = rmsHeight;
                    _rms.Height = rmsHeight;
                    _rms.Visibility = rmsHeight > 0 ? Visibility.Visible : Visibility.Collapsed;
                }
                if (hold <= 0)
                {
                    if (_hold.Visibility != Visibility.Collapsed) _hold.Visibility = Visibility.Collapsed;
                }
                else
                {
                    var bottom = Math.Clamp(Math.Round(height * TileSoundMeter.LevelFraction(hold)) - 1, 0, Math.Max(0, height - 2));
                    if (Math.Abs(_holdBottom - bottom) > 0.5 || _hold.Visibility != Visibility.Visible)
                    {
                        _holdBottom = bottom;
                        _hold.Margin = new Thickness(0, 0, 0, bottom);
                        _hold.Visibility = Visibility.Visible;
                    }
                }
                var holdBrush = clip ? Red : Brushes.White;
                if (!ReferenceEquals(_hold.Background, holdBrush)) _hold.Background = holdBrush;
            }
        }
    }

    UIElement Hint(string heading, string detail)
    {
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock
        {
            Text = heading,
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = _mutedBrush,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        panel.Children.Add(new TextBlock
        {
            Text = detail,
            FontSize = 11,
            Foreground = _mutedBrush,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 4, 0, 0)
        });
        return panel;
    }

    void BuildReplayBody()
    {
        _replayBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _replayBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _replayTitle.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetRow(_replayTitle, 0);
        _replayBody.Children.Add(_replayTitle);
        var pictures = new Grid();
        pictures.Children.Add(_replayMirror);
        pictures.Children.Add(_replayPicture);
        pictures.Children.Add(_replayHint);
        Grid.SetRow(pictures, 1);
        _replayBody.Children.Add(pictures);
    }

    /// <summary>Points the replay tile at the replay while one is open, and at the cued camera otherwise.</summary>
    void SyncReplay()
    {
        SyncReplayFeed();
        var frames = _replayFeed;
        // The replay tile follows the decoder the preview is looking at. While a second replay is
        // waiting, that is the new replay, so the operator can verify it before Start replay.
        var replay = _session.Current;
        if (_session.IsReplaying && replay is { IsVideo: true } && frames is not null && frames.Contains(replay.Path))
        {
            var phase = _session.HasReplayPreview ? "PREVIEW · NEXT"
                : _session.ReplayOnAir ? "ON AIR" : "PREVIEW";
            _replayTitle.Text = $"REPLAY · {_session.ReplayCameraEntry?.Label ?? "camera"} · {phase}"
                + (_session.IsPlaying ? " · playing" : " · paused");
            StopMirror();
            if (_replayPicture.Source is null && frames.Frame is { } picture) _replayPicture.Source = picture;
            _replayHint.Visibility = _replayPicture.Source is null ? Visibility.Visible : Visibility.Collapsed;
            _replayPicture.Visibility = Visibility.Visible;
            _replayMirror.Visibility = Visibility.Collapsed;
            return;
        }

        _replayPicture.Visibility = Visibility.Collapsed;
        MirrorCamera();
    }

    void SyncReplayFeed()
    {
        // The tile is a monitor for the operator, so it follows the prepared decoder when one is
        // staged. With nothing staged this is the on-air replay decoder.
        var frames = _session.Playback.ReplayFramesFor(preview: true);
        if (ReferenceEquals(_replayFeed, frames)) return;
        if (_replayFeed is not null) _replayFeed.FrameReady -= OnReplayFrame;
        _replayFeed = frames;
        if (_replayFeed is not null) _replayFeed.FrameReady += OnReplayFrame;
        _replayPicture.Source = null;
    }

    void OnReplayFrame(BitmapSource frame)
    {
        // A prepared replay is paused, so its first frame may be the only one that arrives. Show
        // it even if the tile had not switched to the replay yet; the old guard dropped it and the
        // operator had to scrub before the program preview filled in.
        if (_replayFeed is null) return;
        _replayPicture.Source = frame;
        _replayPicture.Visibility = Visibility.Visible;
        _replayHint.Visibility = Visibility.Collapsed;
        _replayMirror.Visibility = Visibility.Collapsed;
        StopMirror();
    }

    void MirrorCamera()
    {
        var entry = _session.CameraEntry;
        if (entry is null)
        {
            _replayTitle.Text = "REPLAY · nothing cued";
            _replayHint.Text = "Press Replay in the media dock to review a camera.";
            _replayHint.Visibility = Visibility.Visible;
            _replayMirror.Visibility = Visibility.Collapsed;
            StopMirror();
            return;
        }

        if (_mirrorIndex != entry.CameraIndex || _mirrorFeed is null)
        {
            StopMirror();
            var feed = CameraFeed.Get(entry.CameraIndex);
            var lastShown = DateTime.MinValue;
            Action<BitmapSource> handler = frame =>
            {
                var now = DateTime.UtcNow;
                if ((now - lastShown).TotalMilliseconds < 100) return;
                lastShown = now;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_replayMirror.Visibility != Visibility.Visible) return;
                    _replayMirror.Source = frame;
                }));
            };
            feed.FrameReady += handler;
            feed.Start();
            _mirrorFeed = feed;
            _mirrorHandler = handler;
            _mirrorIndex = entry.CameraIndex;
        }

        _replayTitle.Text = $"REPLAY · {entry.Label} · live";
        _replayMirror.Visibility = Visibility.Visible;
        _replayHint.Visibility = _replayMirror.Source is null ? Visibility.Visible : Visibility.Collapsed;
    }

    void StopMirror()
    {
        if (_mirrorFeed is not null && _mirrorHandler is not null) _mirrorFeed.FrameReady -= _mirrorHandler;
        _mirrorFeed = null;
        _mirrorHandler = null;
        _mirrorIndex = -1;
    }

    void Shutdown()
    {
        _tick.Stop();
        _timecodeTick.Stop();
        _meterTick.Stop();
        _idle.Stop();
        _program.Changed -= ProgramChanged;
        _engine.Changed -= WorkingEngineChanged;
        _automation.Changed -= WorkingEngineChanged;
        LiveClipsBus.Shared.Changed -= FeedsChanged;
        LiveClipsBus.Shared.PictureChanged -= FeedsChanged;
        ReplaySwitchBus.Shared.Changed -= FeedsChanged;
        CameraSwitchBus.Shared.Changed -= FeedsChanged;
        CameraSwitchBus.Shared.PictureChanged -= FeedsChanged;
        foreach (var (feed, handler) in _cameraHandlers) feed.FrameReady -= handler;
        _cameraHandlers.Clear();
        StopMirror();
        foreach (var view in _canvasViews) view.Dispose();
        _canvasViews.Clear();
        _programPreviewViews.Clear();
        _feedUpdaters.Clear();
        _timecodeUpdaters.Clear();
        _bannerTimecodeUpdaters.Clear();
        if (_replayFeed is not null) _replayFeed.FrameReady -= OnReplayFrame;
    }
}
