using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Stage 2 Venue Canvas desk: arbitrary LED and ribbon outputs with mapping, rotation, pixel
/// aspect correction and tiled 4K/8K surfaces, built on the venue channel and display model.
/// Built in code with the operator theme brushes.
/// </summary>
public sealed class VenueCanvasWindow : Window
{
    sealed class CanvasChoice
    {
        public VenueCanvas Canvas { get; }
        public CanvasChoice(VenueCanvas canvas) => Canvas = canvas;
        public override string ToString()
        {
            var geometry = VenueCanvasRules.Geometry(Canvas);
            var kind = geometry.Is8K ? "8K" : geometry.Is4K ? "4K" : geometry.IsRibbon ? "Ribbon" : "LED";
            return $"{Canvas.Name} · {geometry.Width}×{geometry.Height} · {kind}{(Canvas.Enabled ? "" : " · off")}";
        }
    }

    sealed class ChannelChoice
    {
        public VenueChannel? Channel { get; }
        public ChannelChoice(VenueChannel? channel) => Channel = channel;
        public override string ToString() => Channel is null ? "— no channel —" : Channel.Name;
    }

    sealed class DisplayChoice
    {
        public ScorebugDisplay? Display { get; }
        public DisplayChoice(ScorebugDisplay? display) => Display = display;
        public override string ToString() => Display is null ? "— no display —" : Display.Name;
    }

    sealed class LayoutChoice
    {
        public ScorebugLayout? Layout { get; }
        public LayoutChoice(ScorebugLayout? layout) => Layout = layout;
        public override string ToString() => Layout is null ? "— keep on-air layout —" : Layout.Name;
    }

    readonly VenueStore _store;
    readonly ScorebugCatalog _catalog;
    readonly string _theme;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1500) };

    readonly ListBox _canvasList = new() { MinHeight = 120, MaxHeight = 170, Margin = new Thickness(0, 0, 0, 8) };
    readonly TextBlock _status = new();
    readonly TextBlock _summary = new();
    readonly Border _editorHost = new();
    readonly Canvas _preview = new() { ClipToBounds = true, MinHeight = 220, Background = Brushes.Transparent };

    readonly TextBox _nameBox = new();
    readonly ComboBox _channelPicker = new();
    readonly ComboBox _displayPicker = new();
    readonly ComboBox _layoutPicker = new();
    readonly TextBox _widthBox = new();
    readonly TextBox _heightBox = new();
    readonly ComboBox _rotationPicker = new();
    readonly TextBox _aspectBox = new();
    readonly TextBox _tilesXBox = new();
    readonly TextBox _tilesYBox = new();
    readonly ComboBox _mappingPicker = new();
    readonly CheckBox _enabledCheck = new() { Content = "Enabled" };
    readonly Button _applyToChannel;

    bool _syncing;
    bool _saving;
    bool _closed;
    int _selectedIndex = -1;
    int _lastSignature;

    public VenueCanvasWindow(VenueStore store, ScorebugCatalog catalog, string theme = "Dark")
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _theme = theme;

        Title = "ScorePlus — Venue Canvas";
        Width = 1060;
        Height = 820;
        MinWidth = 880;
        MinHeight = 640;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        SetResourceReference(BackgroundProperty, "OperatorPanelBrush");
        SetResourceReference(ForegroundProperty, "OperatorTextBrush");

        _applyToChannel = ActionButton("APPLY TO CHANNEL", ApplyToChannel_Click, primary: true);

        Content = BuildRoot();
        ThemeManager.Apply(this, theme);

        _store.Saved += OnStoreSaved;
        _catalog.Changed += OnExternalChanged;
        _timer.Tick += (_, _) => RefreshIfChanged();
        _timer.Start();

        RefreshAll(selectIndex: 0);
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
            _store.Saved -= OnStoreSaved;
            _catalog.Changed -= OnExternalChanged;
        };
    }

    // ---------- helpers ----------

    static TextBlock Text(string text, double size = 11, bool bold = false, bool muted = false, bool wrap = true)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Margin = new Thickness(0, 2, 0, 2)
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        if (muted) block.Opacity = 0.76;
        return block;
    }

    static TextBlock Caption(string text)
    {
        var block = Text(text, 10, bold: true, muted: true);
        block.Margin = new Thickness(0, 8, 0, 3);
        return block;
    }

    static TextBox InputBox(string tooltip, double width = 0)
    {
        var box = new TextBox
        {
            MinHeight = 28,
            ToolTip = tooltip,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        if (width > 0) box.Width = width;
        box.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        return box;
    }

    static ComboBox ThemedCombo(string tooltip)
    {
        var box = new ComboBox
        {
            MinHeight = 28,
            ToolTip = tooltip,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        box.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        return box;
    }

    static Button ActionButton(string text, RoutedEventHandler click, bool primary = false)
    {
        var button = new Button
        {
            Content = text,
            MinHeight = 28,
            Padding = new Thickness(10, 3, 10, 3),
            Margin = new Thickness(0, 0, 6, 0),
            FontSize = 11,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal
        };
        button.Click += click;
        return button;
    }

    static Border Card(string title, string caption, UIElement content)
    {
        var stack = new StackPanel();
        stack.Children.Add(Text(title, 13, bold: true));
        if (caption.Length > 0)
        {
            var hint = Text(caption, 10, muted: true);
            hint.Margin = new Thickness(0, 0, 0, 6);
            stack.Children.Add(hint);
        }
        stack.Children.Add(content);
        var border = new Border
        {
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 10),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = stack
        };
        border.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        return border;
    }

    static FrameworkElement FieldRow(string label, UIElement field)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var caption = Text(label, 10, bold: true, muted: true);
        caption.VerticalAlignment = VerticalAlignment.Center;
        caption.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(caption);
        if (field is FrameworkElement element) element.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(field, 1);
        row.Children.Add(field);
        return row;
    }

    UIElement BuildRoot()
    {
        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 10) };
        var refresh = ActionButton("REFRESH", (_, _) => RefreshAll(_selectedIndex), primary: false);
        refresh.ToolTip = "Read the venue canvases and show displays again";
        DockPanel.SetDock(refresh, Dock.Right);
        header.Children.Add(refresh);
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "VENUE CANVAS", FontSize = 20, FontWeight = FontWeights.Bold });
        titles.Children.Add(Text("LED boards, ribbons and tiled 4K/8K surfaces: mapping, rotation, pixel aspect correction and the venue channel each canvas drives.", 11, muted: true));
        header.Children.Add(titles);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var body = new StackPanel();
        body.Children.Add(BuildListSection());
        body.Children.Add(BuildEditorSection());
        body.Children.Add(BuildPreviewSection());
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 0),
            Content = body
        };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        var footer = new Border
        {
            Padding = new Thickness(11, 7, 11, 7),
            Margin = new Thickness(0, 8, 0, 0),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7)
        };
        footer.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        var footerPanel = new DockPanel { LastChildFill = true };
        var footerNote = Text("Stage 2 venue canvas · saved in venue.json", 10, muted: true);
        DockPanel.SetDock(footerNote, Dock.Right);
        footerPanel.Children.Add(footerNote);
        _status.Text = "VENUE CANVAS READY";
        _status.FontSize = 10;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        footerPanel.Children.Add(_status);
        footer.Child = footerPanel;
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        return root;
    }

    UIElement BuildListSection()
    {
        var content = new StackPanel();
        _canvasList.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        _canvasList.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _canvasList.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        _canvasList.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            var index = _canvasList.SelectedIndex;
            if (index == _selectedIndex) return;
            _selectedIndex = index;
            RefreshEditor();
            RenderPreview();
            UpdateSummary();
        };
        content.Children.Add(_canvasList);
        var buttons = new WrapPanel();
        buttons.Children.Add(ActionButton("NEW", New_Click, primary: true));
        buttons.Children.Add(ActionButton("DUPLICATE", Duplicate_Click));
        buttons.Children.Add(ActionButton("DELETE", Delete_Click));
        content.Children.Add(buttons);
        return Card("CANVASES", "Each canvas is one LED or ribbon output. Pick one to edit it below.", content);
    }

    UIElement BuildEditorSection()
    {
        var content = new StackPanel();

        _nameBox.ToolTip = "Board name shown in the canvas list";
        ThemeBox(_nameBox);
        _nameBox.LostFocus += (_, _) => CommitFromFields();
        content.Children.Add(FieldRow("NAME", _nameBox));

        ThemeCombo(_channelPicker, "Venue channel this canvas drives");
        _channelPicker.SelectionChanged += (_, _) => { if (!_syncing) CommitFromFields(); };
        content.Children.Add(FieldRow("VENUE CHANNEL", _channelPicker));

        ThemeCombo(_displayPicker, "Show display that supplies the artwork");
        _displayPicker.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            CommitFromFields();
            RebuildLayoutPicker();
        };
        content.Children.Add(FieldRow("DISPLAY", _displayPicker));

        ThemeCombo(_layoutPicker, "Layout shown on this canvas; empty keeps the display's on-air layout");
        _layoutPicker.SelectionChanged += (_, _) => { if (!_syncing) CommitFromFields(); };
        content.Children.Add(FieldRow("LAYOUT", _layoutPicker));

        var sizeRow = new StackPanel { Orientation = Orientation.Horizontal };
        _widthBox.Width = 84;
        _widthBox.ToolTip = "Canvas width in physical LED pixels (64–16384)";
        ThemeBox(_widthBox);
        _widthBox.LostFocus += (_, _) => CommitFromFields();
        sizeRow.Children.Add(_widthBox);
        var times = Text(" × ", 12, bold: true);
        times.Margin = new Thickness(4, 4, 4, 2);
        sizeRow.Children.Add(times);
        _heightBox.Width = 84;
        _heightBox.ToolTip = "Canvas height in physical LED pixels (64–16384)";
        ThemeBox(_heightBox);
        _heightBox.LostFocus += (_, _) => CommitFromFields();
        sizeRow.Children.Add(_heightBox);
        var sizeHint = Text(" px · 3840+ is 4K, 7680+ is 8K", 10, muted: true);
        sizeHint.VerticalAlignment = VerticalAlignment.Center;
        sizeRow.Children.Add(sizeHint);
        content.Children.Add(FieldRow("SIZE", sizeRow));

        _rotationPicker.ItemsSource = new[] { 0, 90, 180, 270 };
        ThemeCombo(_rotationPicker, "Rotation of the picture on the board");
        _rotationPicker.SelectionChanged += (_, _) => { if (!_syncing) CommitFromFields(); };
        content.Children.Add(FieldRow("ROTATION", _rotationPicker));

        _aspectBox.Width = 84;
        _aspectBox.ToolTip = "Width of one pixel relative to its height (1 = square, 2 = wide ribbon pixels)";
        ThemeBox(_aspectBox);
        _aspectBox.LostFocus += (_, _) => CommitFromFields();
        var aspectRow = new StackPanel { Orientation = Orientation.Horizontal };
        aspectRow.Children.Add(_aspectBox);
        var aspectHint = Text(" pixel aspect · wide pixels widen the source raster", 10, muted: true);
        aspectHint.VerticalAlignment = VerticalAlignment.Center;
        aspectRow.Children.Add(aspectHint);
        content.Children.Add(FieldRow("PIXEL ASPECT", aspectRow));

        var tilesRow = new StackPanel { Orientation = Orientation.Horizontal };
        _tilesXBox.Width = 64;
        _tilesXBox.ToolTip = "Number of tile columns (1–32)";
        ThemeBox(_tilesXBox);
        _tilesXBox.LostFocus += (_, _) => CommitFromFields();
        tilesRow.Children.Add(_tilesXBox);
        var tileTimes = Text(" × ", 12, bold: true);
        tileTimes.Margin = new Thickness(4, 4, 4, 2);
        tilesRow.Children.Add(tileTimes);
        _tilesYBox.Width = 64;
        _tilesYBox.ToolTip = "Number of tile rows (1–32)";
        ThemeBox(_tilesYBox);
        _tilesYBox.LostFocus += (_, _) => CommitFromFields();
        tilesRow.Children.Add(_tilesYBox);
        var tileHint = Text(" tiles (columns × rows)", 10, muted: true);
        tileHint.VerticalAlignment = VerticalAlignment.Center;
        tilesRow.Children.Add(tileHint);
        content.Children.Add(FieldRow("TILED SURFACE", tilesRow));

        _mappingPicker.ItemsSource = Enum.GetValues<VenueCanvasMapping>();
        ThemeCombo(_mappingPicker, "How the source picture maps onto the board: Fill, Fit, Tile or Crop");
        _mappingPicker.SelectionChanged += (_, _) => { if (!_syncing) CommitFromFields(); };
        content.Children.Add(FieldRow("MAPPING", _mappingPicker));

        _enabledCheck.VerticalAlignment = VerticalAlignment.Center;
        _enabledCheck.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        _enabledCheck.Click += (_, _) => { if (!_syncing) CommitFromFields(); };
        content.Children.Add(FieldRow("", _enabledCheck));

        var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        actions.Children.Add(_applyToChannel);
        _applyToChannel.ToolTip = "Write this canvas's display and layout onto its venue channel";
        content.Children.Add(actions);

        _editorHost.Child = content;
        return Card("CANVAS EDITOR", "Changes save to venue.json as you edit.", _editorHost);
    }

    UIElement BuildPreviewSection()
    {
        var content = new StackPanel();
        var frame = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(0)
        };
        frame.SetResourceReference(Border.BackgroundProperty, "OperatorInputBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        _preview.SizeChanged += (_, _) => RenderPreview();
        frame.Child = _preview;
        content.Children.Add(frame);
        _summary.FontFamily = new FontFamily("Consolas");
        _summary.FontSize = 11;
        _summary.TextWrapping = TextWrapping.Wrap;
        _summary.Margin = new Thickness(0, 8, 0, 0);
        _summary.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        content.Children.Add(_summary);
        return Card("PIXEL PREVIEW",
            "The rotated output frame, tile grid and aspect-corrected source raster (dashed).", content);
    }

    static void ThemeBox(TextBox box)
    {
        box.MinHeight = 28;
        box.VerticalContentAlignment = VerticalAlignment.Center;
        box.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
    }

    static void ThemeCombo(ComboBox box, string tooltip)
    {
        box.MinHeight = 28;
        box.ToolTip = tooltip;
        box.VerticalContentAlignment = VerticalAlignment.Center;
        box.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
    }

    // ---------- selection and persistence ----------

    VenueCanvas? SelectedCanvas
    {
        get
        {
            var canvases = _store.State.Canvases ?? [];
            return _selectedIndex >= 0 && _selectedIndex < canvases.Count ? canvases[_selectedIndex] : null;
        }
    }

    void SaveStore()
    {
        _saving = true;
        try { _store.Save(); }
        finally { _saving = false; }
    }

    void OnStoreSaved()
    {
        if (_closed || _saving) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => OnStoreSaved())); return; }
        RefreshAll(_selectedIndex);
    }

    void OnExternalChanged()
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnExternalChanged)); return; }
        RefreshIfChanged();
    }

    void RefreshIfChanged()
    {
        if (_closed) return;
        var canvases = _store.State.Canvases ?? [];
        var signature = Signature(canvases);
        if (signature != _lastSignature)
        {
            _lastSignature = signature;
            RefreshAll(_selectedIndex);
        }
        else
        {
            UpdateSummary();
        }
    }

    void RefreshAll(int selectIndex)
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => RefreshAll(selectIndex))); return; }
        try
        {
            var canvases = _store.State.Canvases ?? [];
            _syncing = true;
            try
            {
                _canvasList.Items.Clear();
                foreach (var canvas in canvases) _canvasList.Items.Add(new CanvasChoice(canvas));
                if (canvases.Count == 0) _selectedIndex = -1;
                else _selectedIndex = Math.Clamp(selectIndex, 0, canvases.Count - 1);
                _canvasList.SelectedIndex = _selectedIndex;
            }
            finally { _syncing = false; }
            _editorHost.IsEnabled = SelectedCanvas is not null;
            _applyToChannel.IsEnabled = SelectedCanvas is not null;
            RefreshEditor();
            RenderPreview();
            UpdateSummary();
            _lastSignature = Signature(canvases);
        }
        catch (Exception ex)
        {
            SetStatus("VENUE CANVAS · refresh failed · " + ex.Message);
        }
    }

    static int Signature(IReadOnlyList<VenueCanvas> canvases)
    {
        var hash = new HashCode();
        hash.Add(canvases.Count);
        foreach (var canvas in canvases)
        {
            hash.Add(canvas.Id, StringComparer.OrdinalIgnoreCase);
            hash.Add(canvas.Name, StringComparer.OrdinalIgnoreCase);
            hash.Add(canvas.WidthPx);
            hash.Add(canvas.HeightPx);
            hash.Add(canvas.Rotation);
            hash.Add(canvas.TilesX);
            hash.Add(canvas.TilesY);
            hash.Add((int)canvas.Mapping);
            hash.Add(canvas.Enabled);
            hash.Add(canvas.PixelAspect);
            hash.Add(canvas.DisplayId, StringComparer.OrdinalIgnoreCase);
            hash.Add(canvas.LayoutId, StringComparer.OrdinalIgnoreCase);
            hash.Add(canvas.ChannelId, StringComparer.OrdinalIgnoreCase);
        }
        return hash.ToHashCode();
    }

    void RefreshEditor()
    {
        var canvas = SelectedCanvas;
        _syncing = true;
        try
        {
            RebuildPicklists(canvas);
            if (canvas is null)
            {
                _nameBox.Text = "";
                _widthBox.Text = "";
                _heightBox.Text = "";
                _aspectBox.Text = "";
                _tilesXBox.Text = "";
                _tilesYBox.Text = "";
                _rotationPicker.SelectedIndex = 0;
                _mappingPicker.SelectedIndex = 0;
                _enabledCheck.IsChecked = false;
                return;
            }
            _nameBox.Text = canvas.Name;
            _widthBox.Text = canvas.WidthPx.ToString(CultureInfo.InvariantCulture);
            _heightBox.Text = canvas.HeightPx.ToString(CultureInfo.InvariantCulture);
            _rotationPicker.SelectedItem = canvas.Rotation is 0 or 90 or 180 or 270 ? canvas.Rotation : 0;
            _aspectBox.Text = canvas.PixelAspect.ToString("0.##", CultureInfo.InvariantCulture);
            _tilesXBox.Text = canvas.TilesX.ToString(CultureInfo.InvariantCulture);
            _tilesYBox.Text = canvas.TilesY.ToString(CultureInfo.InvariantCulture);
            _mappingPicker.SelectedItem = canvas.Mapping;
            _enabledCheck.IsChecked = canvas.Enabled;
        }
        finally { _syncing = false; }
    }

    void RebuildPicklists(VenueCanvas? canvas)
    {
        // Channel choices: a blank option plus every venue channel.
        _channelPicker.Items.Clear();
        _channelPicker.Items.Add(new ChannelChoice(null));
        var selectedChannel = 0;
        var channels = _store.State.Channels ?? [];
        for (var index = 0; index < channels.Count; index++)
        {
            _channelPicker.Items.Add(new ChannelChoice(channels[index]));
            if (canvas is not null && canvas.ChannelId.Length > 0
                && string.Equals(channels[index].Id, canvas.ChannelId, StringComparison.OrdinalIgnoreCase))
                selectedChannel = index + 1;
        }
        if (canvas is not null && canvas.ChannelId.Length == 0 && canvas.DisplayId.Length > 0)
        {
            for (var index = 0; index < channels.Count; index++)
                if (string.Equals(channels[index].DisplayId, canvas.DisplayId, StringComparison.OrdinalIgnoreCase))
                {
                    selectedChannel = index + 1;
                    break;
                }
        }
        _channelPicker.SelectedIndex = selectedChannel;

        // Display choices.
        _displayPicker.Items.Clear();
        var displays = _catalog.Displays ?? [];
        var selectedDisplay = 0;
        for (var index = 0; index < displays.Count; index++)
        {
            _displayPicker.Items.Add(new DisplayChoice(displays[index]));
            if (canvas is not null && canvas.DisplayId.Length > 0
                && string.Equals(displays[index].Id, canvas.DisplayId, StringComparison.OrdinalIgnoreCase))
                selectedDisplay = index + 1;
        }
        _displayPicker.SelectedIndex = selectedDisplay;

        RebuildLayoutPicker();
    }

    void RebuildLayoutPicker()
    {
        var canvas = SelectedCanvas;
        var saved = _syncing;
        _syncing = true;
        try
        {
            var display = _displayPicker.SelectedItem is DisplayChoice { Display: { } chosen } ? chosen : null;
            _layoutPicker.Items.Clear();
            _layoutPicker.Items.Add(new LayoutChoice(null));
            var selected = 0;
            var layouts = display?.Layouts ?? [];
            if (display is not null && layouts.Count > 0)
            {
                for (var index = 0; index < layouts.Count; index++)
                {
                    _layoutPicker.Items.Add(new LayoutChoice(layouts[index]));
                    if (canvas is not null && canvas.LayoutId.Length > 0
                        && string.Equals(layouts[index].Id, canvas.LayoutId, StringComparison.OrdinalIgnoreCase))
                        selected = index + 1;
                }
            }
            else if (canvas is not null && canvas.LayoutId.Length > 0)
            {
                // Layout whose display is missing in the show still shows by name so the operator
                // can see it is no longer present in the chosen display.
                var layout = _catalog.FindLayout(canvas.LayoutId);
                if (layout is not null)
                {
                    _layoutPicker.Items.Add(new LayoutChoice(layout));
                    selected = 1;
                }
            }
            _layoutPicker.SelectedIndex = selected;
            _layoutPicker.IsEnabled = display is not null && layouts.Count > 0;
        }
        finally { _syncing = saved; }
    }

    void CommitFromFields()
    {
        if (_syncing) return;
        var canvas = SelectedCanvas;
        if (canvas is null) return;
        var before = SignatureOf(canvas);
        var name = (_nameBox.Text ?? "").Trim();
        canvas.Name = name.Length == 0 ? "LED board" : name;
        canvas.ChannelId = (_channelPicker.SelectedItem as ChannelChoice)?.Channel?.Id ?? "";
        canvas.DisplayId = (_displayPicker.SelectedItem as DisplayChoice)?.Display?.Id ?? "";
        canvas.LayoutId = (_layoutPicker.SelectedItem as LayoutChoice)?.Layout?.Id ?? "";

        if (TryInt(_widthBox.Text, out var width)) canvas.WidthPx = width;
        if (TryInt(_heightBox.Text, out var height)) canvas.HeightPx = height;
        if (_rotationPicker.SelectedItem is int rotation) canvas.Rotation = rotation;
        if (TryDouble(_aspectBox.Text, out var aspect)) canvas.PixelAspect = aspect;
        if (TryInt(_tilesXBox.Text, out var tilesX)) canvas.TilesX = tilesX;
        if (TryInt(_tilesYBox.Text, out var tilesY)) canvas.TilesY = tilesY;
        if (_mappingPicker.SelectedItem is VenueCanvasMapping mapping) canvas.Mapping = mapping;
        canvas.Enabled = _enabledCheck.IsChecked == true;
        canvas.Normalize();

        if (SignatureOf(canvas) == before) return;
        SaveStore();
        RefreshListLabel(_selectedIndex);
        RenderPreview();
        UpdateSummary();
        SetStatus($"SAVED · {canvas.Name} · {VenueCanvasRules.Geometry(canvas).Summary}");
    }

    static int SignatureOf(VenueCanvas canvas)
    {
        var hash = new HashCode();
        hash.Add(canvas.Name, StringComparer.OrdinalIgnoreCase);
        hash.Add(canvas.ChannelId, StringComparer.OrdinalIgnoreCase);
        hash.Add(canvas.DisplayId, StringComparer.OrdinalIgnoreCase);
        hash.Add(canvas.LayoutId, StringComparer.OrdinalIgnoreCase);
        hash.Add(canvas.WidthPx);
        hash.Add(canvas.HeightPx);
        hash.Add(canvas.Rotation);
        hash.Add(canvas.PixelAspect);
        hash.Add(canvas.TilesX);
        hash.Add(canvas.TilesY);
        hash.Add((int)canvas.Mapping);
        hash.Add(canvas.Enabled);
        return hash.ToHashCode();
    }

    void RefreshListLabel(int index)
    {
        var canvases = _store.State.Canvases ?? [];
        if (index < 0 || index >= canvases.Count || index >= _canvasList.Items.Count) return;
        var saved = _syncing;
        _syncing = true;
        try
        {
            var choice = new CanvasChoice(canvases[index]);
            _canvasList.Items[index] = choice;
            _canvasList.SelectedIndex = index;
        }
        finally { _syncing = saved; }
    }

    static bool TryInt(string? text, out int value) =>
        int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    static bool TryDouble(string? text, out double value)
    {
        var clean = (text ?? "").Trim();
        if (double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            || double.TryParse(clean, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            return double.IsFinite(value);
        value = 0;
        return false;
    }

    // ---------- buttons ----------

    void New_Click(object sender, RoutedEventArgs e)
    {
        var canvases = _store.State.Canvases ?? [];
        _store.State.Canvases = canvases;
        var canvas = new VenueCanvas { Name = $"LED board {canvases.Count + 1}" };
        if (_store.State.Channels.Count > 0 && string.IsNullOrWhiteSpace(canvas.ChannelId))
        {
            // Start on the first channel so a new canvas is immediately tied to a real output.
            canvas.ChannelId = _store.State.Channels[0].Id;
            canvas.DisplayId = _store.State.Channels[0].DisplayId;
            canvas.LayoutId = _store.State.Channels[0].LayoutId;
        }
        else if (_store.State.Channels.Count == 0 && _catalog.Displays.Count > 0)
        {
            canvas.DisplayId = _catalog.Displays[0].Id;
            canvas.LayoutId = _catalog.Displays[0].Layouts.FirstOrDefault()?.Id ?? "";
        }
        canvas.Normalize();
        canvases.Add(canvas);
        _selectedIndex = canvases.Count - 1;
        SaveStore();
        RefreshAll(_selectedIndex);
        SetStatus($"NEW · {canvas.Name} · {VenueCanvasRules.Geometry(canvas).Summary}");
    }

    void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        var source = SelectedCanvas;
        if (source is null) { SetStatus("DUPLICATE · select a canvas first"); return; }
        var canvases = _store.State.Canvases ?? [];
        var copy = source.Copy();
        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = source.Name.Length > 70 ? source.Name[..70] + " copy" : source.Name + " copy";
        copy.Normalize();
        canvases.Add(copy);
        _selectedIndex = canvases.Count - 1;
        SaveStore();
        RefreshAll(_selectedIndex);
        SetStatus($"DUPLICATED · {source.Name} → {copy.Name}");
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        var canvas = SelectedCanvas;
        if (canvas is null) { SetStatus("DELETE · select a canvas first"); return; }
        var canvases = _store.State.Canvases ?? [];
        var name = canvas.Name;
        canvases.RemoveAt(_selectedIndex);
        _selectedIndex = Math.Clamp(_selectedIndex, 0, Math.Max(0, canvases.Count - 1));
        if (canvases.Count == 0) _selectedIndex = -1;
        SaveStore();
        RefreshAll(_selectedIndex);
        SetStatus($"DELETED · {name}");
    }

    void ApplyToChannel_Click(object sender, RoutedEventArgs e)
    {
        CommitFromFields();
        var canvas = SelectedCanvas;
        if (canvas is null) { SetStatus("APPLY TO CHANNEL · select a canvas first"); return; }
        if (VenueCanvasRules.ApplyToChannel(_store.State, canvas))
        {
            SaveStore();
            RefreshAll(_selectedIndex);
            var channel = _store.State.Channels.FirstOrDefault(item =>
                string.Equals(item.Id, canvas.ChannelId, StringComparison.OrdinalIgnoreCase));
            SetStatus($"APPLIED · {canvas.Name} → channel {channel?.Name ?? canvas.ChannelId}");
        }
        else
        {
            SetStatus($"APPLY TO CHANNEL · {canvas.Name} has no matching venue channel — pick a channel");
        }
    }

    // ---------- preview ----------

    void UpdateSummary()
    {
        var canvas = SelectedCanvas;
        if (canvas is null)
        {
            _summary.Text = "No canvas selected. Press NEW to add an LED board or ribbon.";
            return;
        }
        var geometry = VenueCanvasRules.Geometry(canvas);
        var channel = canvas.ChannelId.Length > 0
            ? _store.State.Channels.FirstOrDefault(item => string.Equals(item.Id, canvas.ChannelId, StringComparison.OrdinalIgnoreCase))
            : null;
        var display = canvas.DisplayId.Length > 0 ? _catalog.FindDisplay(canvas.DisplayId) : null;
        var layout = canvas.LayoutId.Length > 0
            ? (display?.Layouts.FirstOrDefault(item => string.Equals(item.Id, canvas.LayoutId, StringComparison.OrdinalIgnoreCase))
                ?? _catalog.FindLayout(canvas.LayoutId))
            : null;
        var parts = new List<string> { geometry.Summary };
        parts.Add(channel is null ? "no channel bound" : $"channel {channel.Name}");
        parts.Add(display is null ? "no display" : $"display {display.Name}");
        parts.Add(layout is null ? "on-air layout" : $"layout {layout.Name}");
        if (!canvas.Enabled) parts.Add("disabled");
        _summary.Text = string.Join(" · ", parts);
    }

    void RenderPreview()
    {
        var canvas = SelectedCanvas;
        if (canvas is null)
        {
            _preview.Children.Clear();
            if (_preview.ActualWidth > 0 && _preview.ActualHeight > 0)
            {
                var empty = Text("No canvas selected", 12, muted: true);
                empty.Opacity = 0.7;
                Canvas.SetLeft(empty, 16);
                Canvas.SetTop(empty, 16);
                _preview.Children.Add(empty);
            }
            return;
        }
        var geometry = VenueCanvasRules.Geometry(canvas);
        var width = _preview.ActualWidth;
        var height = _preview.ActualHeight;
        if (width < 8 || height < 8) return;
        _preview.Children.Clear();

        const double padding = 16;
        var usableWidth = Math.Max(1, width - padding * 2);
        var usableHeight = Math.Max(1, height - padding * 2);
        var scale = Math.Min(usableWidth / Math.Max(1, geometry.Width), usableHeight / Math.Max(1, geometry.Height));
        var drawWidth = Math.Max(1, geometry.Width * scale);
        var drawHeight = Math.Max(1, geometry.Height * scale);
        var offsetX = (width - drawWidth) / 2;
        var offsetY = (height - drawHeight) / 2;

        var accent = TryFindResource("Accent") as Brush ?? TryFindResource("OperatorTextBrush") as Brush ?? Brushes.Gray;
        var textBrush = TryFindResource("OperatorTextBrush") as Brush ?? Brushes.White;
        var accentColor = (accent as SolidColorBrush)?.Color ?? Colors.SteelBlue;

        // Rotated output frame: one rectangle per tile, with the tile label inside.
        var tileFill = new SolidColorBrush(Color.FromArgb(32, accentColor.R, accentColor.G, accentColor.B));
        var tileStroke = new SolidColorBrush(Color.FromArgb(190, accentColor.R, accentColor.G, accentColor.B));
        foreach (var tile in geometry.Tiles)
        {
            var x = offsetX + tile.X * scale;
            var y = offsetY + tile.Y * scale;
            var w = Math.Max(1, tile.Width * scale);
            var h = Math.Max(1, tile.Height * scale);
            var rect = new Rectangle
            {
                Width = w,
                Height = h,
                Fill = tileFill,
                Stroke = tileStroke,
                StrokeThickness = geometry.Tiles.Count > 1 ? 1.2 : 1.8
            };
            Canvas.SetLeft(rect, x);
            Canvas.SetTop(rect, y);
            _preview.Children.Add(rect);

            if (geometry.Tiles.Count > 1 && w > 30 && h > 16)
            {
                var label = new TextBlock
                {
                    Text = tile.Label,
                    FontSize = Math.Min(11, Math.Max(8, h / 4)),
                    Foreground = textBrush,
                    Opacity = 0.85
                };
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(label, x + Math.Max(2, (w - label.DesiredSize.Width) / 2));
                Canvas.SetTop(label, y + Math.Max(1, (h - label.DesiredSize.Height) / 2));
                _preview.Children.Add(label);
            }
        }

        // Aspect-corrected source raster inside the output: dashed, fit inside so wide pixels or a
        // quarter-turn visibly change the picture shape.
        var sourceAspect = geometry.SourceWidth / (double)Math.Max(1, geometry.SourceHeight);
        var outputAspect = geometry.Width / (double)Math.Max(1, geometry.Height);
        double innerWidth, innerHeight;
        if (sourceAspect >= outputAspect)
        {
            innerWidth = drawWidth;
            innerHeight = drawWidth / Math.Max(0.0001, sourceAspect);
        }
        else
        {
            innerHeight = drawHeight;
            innerWidth = drawHeight * sourceAspect;
        }
        var inner = new Rectangle
        {
            Width = Math.Max(1, innerWidth),
            Height = Math.Max(1, innerHeight),
            Stroke = textBrush,
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            Opacity = 0.55
        };
        Canvas.SetLeft(inner, offsetX + (drawWidth - innerWidth) / 2);
        Canvas.SetTop(inner, offsetY + (drawHeight - innerHeight) / 2);
        _preview.Children.Add(inner);

        // Frame caption in the corner: kind and mapping.
        var kind = geometry.Is8K ? "8K" : geometry.Is4K ? "4K" : geometry.IsRibbon ? "RIBBON" : "LED";
        var caption = new TextBlock
        {
            Text = $"{kind} · {geometry.Width}×{geometry.Height} · ROT {geometry.Rotation}° · {geometry.Mapping.ToUpperInvariant()}",
            FontFamily = new FontFamily("Consolas"),
            FontSize = 10,
            Foreground = textBrush,
            Opacity = 0.85,
            Background = TryFindResource("OperatorInputBrush") as Brush
        };
        Canvas.SetLeft(caption, offsetX + 6);
        Canvas.SetTop(caption, offsetY + 6);
        _preview.Children.Add(caption);
    }

    void SetStatus(string message)
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => SetStatus(message))); return; }
        _status.Text = message;
    }

    /// <summary>Compact summary for the Control Room card.</summary>
    public static string ControlRoomStatus(VenueStore store)
    {
        var canvases = store?.State?.Canvases ?? [];
        if (canvases.Count == 0) return "no canvases";
        var enabled = canvases.Where(canvas => canvas.Enabled).ToList();
        var ribbons = enabled.Count(canvas => VenueCanvasRules.Geometry(canvas).IsRibbon);
        var fourK = enabled.Count(canvas => VenueCanvasRules.Geometry(canvas).Is4K);
        var eightK = enabled.Count(canvas => VenueCanvasRules.Geometry(canvas).Is8K);
        var parts = new List<string> { $"{enabled.Count} canvas{(enabled.Count == 1 ? "" : "es")}" };
        if (ribbons > 0) parts.Add($"{ribbons} ribbon{(ribbons == 1 ? "" : "s")}");
        if (fourK > 0) parts.Add($"{fourK} 4K");
        if (eightK > 0) parts.Add($"{eightK} 8K");
        if (enabled.Count < canvases.Count) parts.Add($"{canvases.Count - enabled.Count} off");
        return string.Join(" · ", parts);
    }
}
