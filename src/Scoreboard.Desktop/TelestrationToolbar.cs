using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// One compact row of labelled 32 px telestration buttons. It binds to a
/// <see cref="TelestrationLayer"/>: tools, color and width presets, undo/redo, sets, presenter
/// name, note text and the field-line calibration controls.
/// </summary>
public sealed class TelestrationToolbar : Border
{
    public sealed record ColorPreset(string Name, string Short, string Hex);

    public static readonly IReadOnlyList<ColorPreset> ColorPresets =
    [
        new("Yellow", "Yel", "#FFFFD400"),
        new("Red", "Red", "#FFFF4D4F"),
        new("Cyan", "Cyan", "#FF22D3EE"),
        new("Green", "Grn", "#FF38D7A3"),
        new("Orange", "Org", "#FFFF9F1C")
    ];

    /// <summary>The high-contrast pair for a bright stadium board.</summary>
    public static readonly IReadOnlyList<ColorPreset> HighContrastPresets =
    [
        new("High-contrast white", "Wht", "#FFFFFFFF"),
        new("High-contrast black", "Blk", "#FF101010")
    ];

    public static readonly IReadOnlyList<double> WidthPresets = [2, 4, 7];

    readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly Dictionary<AnnotationTool, Button> _toolButtons = [];
    readonly List<(string Hex, Button Button)> _colorButtons = [];
    readonly List<(double Width, Button Button)> _widthButtons = [];
    readonly Border _swatch = new() { Width = 18, Height = 18, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Margin = new Thickness(4, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly ComboBox _setBox = new() { Width = 156, Height = 32, MinHeight = 32, FontSize = 11, Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox _setName = new() { Width = 92, Height = 32, MinHeight = 32, FontSize = 11, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Name for a new annotation set" };
    readonly CheckBox _sharedSet = new() { Content = "Shared", IsChecked = true, FontSize = 10, Margin = new Thickness(4, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Share this set across every camera angle; off saves it for the current angle" };
    readonly TextBox _presenterBox = new() { Width = 92, Height = 32, MinHeight = 32, FontSize = 11, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Presenter name written on every new mark" };
    readonly TextBox _noteBox = new() { Width = 104, Height = 32, MinHeight = 32, FontSize = 11, Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Text for the Label tool" };
    readonly Button _eraserButton;
    readonly Button _arrowStartButton;
    readonly Button _arrowEndButton;
    readonly Button _undoButton;
    readonly Button _redoButton;
    readonly Button _repeatButton;
    readonly Button _clearButton;
    readonly Button _calLosButton;
    readonly Button _calLtgButton;
    TelestrationLayer? _layer;
    bool _syncing;

    public event Action<string>? Status;

    public TelestrationLayer? Layer => _layer;

    public TelestrationToolbar() : this(null)
    {
    }

    public TelestrationToolbar(TelestrationLayer? layer)
    {
        Background = TryFindBrush("OperatorPanelBrush");
        BorderBrush = TryFindBrush("OperatorBorderBrush");
        BorderThickness = new Thickness(0, 1, 0, 1);
        Padding = new Thickness(6, 4, 6, 4);
        SetResourceReference(BackgroundProperty, "OperatorPanelBrush");
        SetResourceReference(BorderBrushProperty, "OperatorBorderBrush");
        ThemeManager.SetSkipTheme(_swatch, true);
        _swatch.SetResourceReference(BorderBrushProperty, "OperatorBorderBrush");
        _swatch.Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xD4, 0x00));

        AddCaption("DRAW");
        AddTool(AnnotationTool.Pen, "Pen", "1");
        AddTool(AnnotationTool.Highlighter, "Highlighter", "2");
        AddTool(AnnotationTool.Line, "Line", "3");
        AddTool(AnnotationTool.Arrow, "Arrow", "4");
        AddTool(AnnotationTool.Rectangle, "Box", "5");
        AddTool(AnnotationTool.Ellipse, "Ellipse", "6");
        AddTool(AnnotationTool.Spotlight, "Spotlight", "7");
        AddTool(AnnotationTool.Label, "Label", "8");
        _eraserButton = AddButton("Eraser", "Erase one mark by clicking it (9)", () => { if (_layer is not null) _layer.Eraser = true; });
        AddTool(AnnotationTool.Diamond, "Diamond", "Shift+1");
        AddTool(AnnotationTool.Wedge, "Zone", "Shift+2");
        AddTool(AnnotationTool.Spot, "Spot", "Shift+3");
        AddTool(AnnotationTool.Magnifier, "Magnifier", "Shift+4");
        AddTool(AnnotationTool.Arc, "Arc", "Shift+5");
        AddTool(AnnotationTool.DoubleArrow, "2-Arrow", "Shift+6");
        AddTool(AnnotationTool.Number, "Number", "Shift+7");
        AddTool(AnnotationTool.Hash, "Hash", "Shift+8");
        AddTool(AnnotationTool.LineOfScrimmage, "LOS", "Shift+9");
        AddTool(AnnotationTool.LineToGain, "LTG", "Shift+0");

        AddSeparator();
        AddCaption("COLOR");
        _row.Children.Add(_swatch);
        foreach (var preset in ColorPresets.Concat(HighContrastPresets))
        {
            var captured = preset;
            var button = AddButton(captured.Short, $"{captured.Name} · {captured.Hex}", () => { if (_layer is not null) _layer.ColorHex = captured.Hex; });
            _colorButtons.Add((captured.Hex, button));
        }
        AddSeparator();
        AddCaption("WIDTH");
        foreach (var width in WidthPresets)
        {
            var captured = width;
            var button = AddButton(captured.ToString("0.#", CultureInfo.InvariantCulture),
                $"Pen width {captured:0.#}", () => { if (_layer is not null) _layer.Width = captured; });
            _widthButtons.Add((captured, button));
        }
        AddSeparator();
        _arrowStartButton = AddButton("Head Start", "Add an arrowhead to the start of each stroke", ToggleArrowStart);
        _arrowEndButton = AddButton("Head End", "Add an arrowhead to the end of each stroke", ToggleArrowEnd);
        AddSeparator();
        _undoButton = AddButton("Undo", "Undo the last mark (Ctrl+Z)", () => _layer?.Undo());
        _redoButton = AddButton("Redo", "Redo the last undone mark (Ctrl+Y)", () => _layer?.Redo());
        _repeatButton = AddButton("Repeat", "Repeat the last stroke on this frame (Ctrl+R)", () => _layer?.RepeatLast());
        _clearButton = AddButton("Clear", "Clear all marks in the active set (Delete; asks first)", () => _layer?.ClearCurrentSet());
        AddSeparator();

        AddCaption("SET");
        _setBox.SelectionChanged += (_, _) =>
        {
            if (_syncing || _layer is null || _setBox.SelectedItem is not SetChoice choice) return;
            _layer.SelectSet(choice.Id);
        };
        _row.Children.Add(_setBox);
        _row.Children.Add(_setName);
        _row.Children.Add(_sharedSet);
        AddButton("Add Set", "Create a new set from the name box", AddSet);
        AddButton("Copy", "Duplicate the active set", DuplicateSet);
        AddButton("Up", "Move the active set earlier in the list", () => MoveSet(-1));
        AddButton("Down", "Move the active set later in the list", () => MoveSet(1));
        AddButton("Delete", "Delete the active set (asks first)", DeleteSet);
        AddSeparator();

        AddCaption("PRESENTER");
        _presenterBox.TextChanged += (_, _) => { if (!_syncing && _layer is not null) _layer.Presenter = _presenterBox.Text; };
        _row.Children.Add(_presenterBox);
        AddCaption("NOTE");
        _noteBox.TextChanged += (_, _) => { if (!_syncing && _layer is not null) _layer.LabelText = _noteBox.Text; };
        _row.Children.Add(_noteBox);
        AddSeparator();

        AddCaption("FIELD");
        _calLosButton = AddButton("Calibrate LOS", "Set the line of scrimmage once for this camera", () =>
        {
            if (_layer is null) return;
            if (_layer.CalibratingField && _layer.CalibrationKind == "LineOfScrimmage") _layer.CancelFieldCalibration();
            else _layer.BeginFieldCalibration("LineOfScrimmage");
        });
        _calLtgButton = AddButton("Calibrate LTG", "Set the line to gain once for this camera", () =>
        {
            if (_layer is null) return;
            if (_layer.CalibratingField && _layer.CalibrationKind == "LineToGain") _layer.CancelFieldCalibration();
            else _layer.BeginFieldCalibration("LineToGain");
        });
        AddButton("LOS / LTG", "Place the calibrated line of scrimmage and line to gain on this frame", () => _layer?.ApplyFieldPreset());

        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _row,
            CanContentScroll = false
        };
        Child = scroller;
        Attach(layer);
    }

    static Brush? TryFindBrush(string key) => Application.Current?.TryFindResource(key) as Brush;

    void AddCaption(string text)
    {
        var caption = new TextBlock
        {
            Text = text,
            FontSize = 9,
            FontWeight = FontWeights.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 3, 0)
        };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        caption.Opacity = 0.72;
        _row.Children.Add(caption);
    }

    void AddSeparator()
    {
        var separator = new Border
        {
            Width = 1,
            Height = 22,
            Margin = new Thickness(7, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        separator.SetResourceReference(Border.BackgroundProperty, "OperatorBorderBrush");
        ThemeManager.SetSkipTheme(separator, true);
        _row.Children.Add(separator);
    }

    Button AddButton(string label, string tip, Action click)
    {
        var button = new Button
        {
            Content = label,
            Height = 32,
            MinHeight = 32,
            MinWidth = 34,
            Padding = new Thickness(8, 0, 8, 0),
            Margin = new Thickness(2, 0, 2, 0),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            ToolTip = tip,
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        ThemeButton(button, false);
        button.Click += (_, _) => click();
        _row.Children.Add(button);
        return button;
    }

    void AddTool(AnnotationTool tool, string label, string key)
    {
        var button = AddButton(label, $"{label} tool ({key})", () => _layer?.SetTool(tool));
        _toolButtons[tool] = button;
    }

    static void ThemeButton(Button button, bool selected)
    {
        button.SetResourceReference(Control.BackgroundProperty, selected ? "OperatorInputBrush" : "OperatorSurfaceBrush");
        button.SetResourceReference(Control.BorderBrushProperty, selected ? "Accent" : "OperatorBorderBrush");
        button.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        button.BorderThickness = new Thickness(selected ? 2 : 1);
    }

    public void Attach(TelestrationLayer? layer)
    {
        if (_layer is not null)
        {
            _layer.Changed -= RefreshSelection;
            _layer.StateChanged -= RefreshSelection;
            _layer.Status -= OnLayerStatus;
        }
        _layer = layer;
        if (_layer is not null)
        {
            _layer.Changed += RefreshSelection;
            _layer.StateChanged += RefreshSelection;
            _layer.Status += OnLayerStatus;
        }
        RefreshSelection();
    }

    public void Detach()
    {
        if (_layer is not null)
        {
            _layer.Changed -= RefreshSelection;
            _layer.StateChanged -= RefreshSelection;
            _layer.Status -= OnLayerStatus;
        }
        _layer = null;
    }

    void OnLayerStatus(string message) => Status?.Invoke(message);

    void ToggleArrowStart()
    {
        if (_layer is null) return;
        _layer.ArrowStart = !_layer.ArrowStart;
    }

    void ToggleArrowEnd()
    {
        if (_layer is null) return;
        _layer.ArrowEnd = !_layer.ArrowEnd;
    }

    void AddSet()
    {
        if (_layer is null) return;
        var name = string.IsNullOrWhiteSpace(_setName.Text) ? null : _setName.Text.Trim();
        _layer.AddSet(name, _sharedSet.IsChecked == true);
        _setName.Text = "";
    }

    void DuplicateSet() => _layer?.DuplicateCurrentSet();

    void MoveSet(int delta) => _layer?.MoveCurrentSet(delta);

    void DeleteSet() => _layer?.DeleteCurrentSet();

    void RefreshSelection()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(RefreshSelection)); return; }
        if (_layer is null)
        {
            foreach (var button in _toolButtons.Values) ThemeButton(button, false);
            ThemeButton(_eraserButton, false);
            return;
        }
        _syncing = true;
        try
        {
            var layer = _layer;
            foreach (var (tool, button) in _toolButtons)
                ThemeButton(button, !layer.Eraser && layer.Tool == tool);
            ThemeButton(_eraserButton, layer.Eraser);
            ThemeButton(_arrowStartButton, layer.ArrowStart);
            ThemeButton(_arrowEndButton, layer.ArrowEnd);
            _undoButton.IsEnabled = layer.UndoCount > 0;
            _redoButton.IsEnabled = layer.RedoCount > 0;
            _repeatButton.IsEnabled = layer.LastStroke is not null;
            _clearButton.IsEnabled = layer.Document.Sets.Any(set => set.Marks.Count > 0);
            ThemeButton(_calLosButton, layer.CalibratingField && layer.CalibrationKind == "LineOfScrimmage");
            ThemeButton(_calLtgButton, layer.CalibratingField && layer.CalibrationKind == "LineToGain");

            var color = AnnotationRenderer.ParseColor(layer.ColorHex, Color.FromRgb(0xFF, 0xD4, 0x00));
            _swatch.Background = new SolidColorBrush(color);
            foreach (var (hex, button) in _colorButtons)
                ThemeButton(button, string.Equals(hex, layer.ColorHex, StringComparison.OrdinalIgnoreCase));
            foreach (var (width, button) in _widthButtons)
                ThemeButton(button, Math.Abs(width - layer.Width) < 0.05);

            layer.Document.Normalize();
            if (string.IsNullOrWhiteSpace(layer.ActiveSetId)) layer.ActiveSetId = layer.Document.ActiveSetId;
            var choices = layer.Document.Sets.Select(set =>
            {
                var scope = set.SharedAcrossAngles ? "shared" : $"cam {set.CameraIndex + 1}";
                var active = string.Equals(set.Id, layer.ActiveSet?.Id, StringComparison.OrdinalIgnoreCase) ? "● " : "";
                return new SetChoice(set.Id, $"{active}{set.Name} · {scope}");
            }).ToList();
            var selectedId = layer.ActiveSet?.Id ?? layer.ActiveSetId;
            if (_setBox.ItemsSource is not IEnumerable<SetChoice> existing
                || !existing.Select(item => $"{item.Id}|{item.Label}").SequenceEqual(choices.Select(item => $"{item.Id}|{item.Label}")))
            {
                _setBox.ItemsSource = choices;
                _setBox.SelectedItem = choices.FirstOrDefault(choice => choice.Id == selectedId);
            }
            else if (_setBox.SelectedItem is SetChoice current && current.Id != selectedId)
                _setBox.SelectedItem = choices.FirstOrDefault(choice => choice.Id == selectedId);

            if (!_presenterBox.IsKeyboardFocused) _presenterBox.Text = layer.Presenter;
            if (!_noteBox.IsKeyboardFocused) _noteBox.Text = layer.LabelText;
        }
        finally { _syncing = false; }
    }

    sealed record SetChoice(string Id, string Label)
    {
        public override string ToString() => Label;
    }
}
