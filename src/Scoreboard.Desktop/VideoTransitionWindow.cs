using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Makes a video hand-over from a clip in the media library. The operator names it, gives it an
/// output source, picks the file, scrubs to the mark in the take should start on, sets the beat the
/// incoming layout cuts in underneath the clip and paints out a chroma backdrop. The finished entry
/// is saved in the show's transition library, so every live surface lists it by name.
///
/// Every surface color comes from the theme brushes, so the window follows the operator theme
/// like the rest of the workspace instead of keeping a navy palette of its own.
/// </summary>
public sealed class VideoTransitionWindow : Window
{
    readonly ScorebugCatalog _catalog;
    readonly VideoTransition _draft;
    readonly bool _isNew;
    readonly bool _animation;
    readonly MediaPlayer _probe = new() { IsMuted = true, ScrubbingEnabled = true };

    readonly TextBox _name = Field();
    readonly ComboBox _tag = new()
    {
        MinHeight = 30, Margin = new Thickness(0, 0, 0, 8), FontSize = 12,
        ToolTip = "The output source this clip belongs to, or the source it is attached to when Attach to is Source. Follows the name when left on Default."
    };
    readonly ComboBox _attachment = new()
    {
        MinHeight = 30, Margin = new Thickness(0, 0, 0, 8), FontSize = 12,
        ToolTip = "Whole frame plays over the whole picture. Specific object plays inside one layout object. Source plays over the video object that listens for that source."
    };
    readonly StackPanel _objectTargetPanel = new() { Margin = new Thickness(0, 0, 0, 4) };
    readonly ComboBox _targetLayout = new()
    {
        MinHeight = 30, Margin = new Thickness(0, 0, 0, 8), FontSize = 12,
        ToolTip = "The layout that holds the object this clip attaches to"
    };
    readonly ComboBox _targetObject = new()
    {
        MinHeight = 30, Margin = new Thickness(0, 0, 0, 8), FontSize = 12,
        ToolTip = "The object in the layout this clip attaches to"
    };
    readonly TextBox _path = Field();
    readonly Slider _markIn = new() { Minimum = 0, Maximum = 60, Value = 0, TickFrequency = 0.5, IsSnapToTickEnabled = false, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _markLabel = new() { FontFamily = new FontFamily("Consolas"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _length = new() { FontSize = 10, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox _cut = Field();
    readonly StackPanel _keys = new();
    double _duration;

    VideoTransitionWindow(ScorebugCatalog catalog, VideoTransition? existing, string? path, bool animation = false)
    {
        _catalog = catalog;
        _isNew = existing is null;
        _animation = animation;
        _draft = existing?.Copy() ?? new VideoTransition();
        if (_isNew && !string.IsNullOrWhiteSpace(path)) _draft.Path = path;
        if (_isNew && !string.IsNullOrWhiteSpace(_draft.Path))
            _draft.Name = Path.GetFileNameWithoutExtension(_draft.Path);
        if (_isNew && string.Equals(_draft.Name, "Video transition", StringComparison.Ordinal))
            _draft.Name = animation ? "Video animation" : "Video transition";

        Title = _animation
            ? (_isNew ? "ScorePlus — New video animation" : "ScorePlus — Video animation")
            : (_isNew ? "ScorePlus — New video transition" : "ScorePlus — Video transition");
        Width = 780;
        Height = 700;
        MinWidth = 660;
        MinHeight = 580;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        // The window follows the theme brushes, so it is not a navy island inside a themed app.
        SetResourceReference(BackgroundProperty, "OperatorPanelBrush");
        SetResourceReference(ForegroundProperty, "OperatorTextBrush");

        var root = new DockPanel { Margin = new Thickness(16) };
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        var save = Action(_animation ? "Save animation" : "Save transition", Save_Click);
        save.IsDefault = true;
        footer.Children.Add(save);
        if (!_isNew) footer.Children.Add(Action("Delete", Delete_Click));
        var cancel = Action("Cancel", (_, _) => Close());
        cancel.IsCancel = true;
        footer.Children.Add(cancel);
        root.Children.Add(footer);

        var body = new StackPanel();
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body });

        body.Children.Add(Heading(_animation ? "VIDEO ANIMATION" : "VIDEO TRANSITION"));
        body.Children.Add(Caption(_animation
            ? "A media clip saved in the Animation Manager. It starts on its mark in, plays over its chosen target, and any keyed color becomes transparent. Attach it to the whole frame, a specific object, or a source."
            : "A clip played as a hand-over. It starts on its mark in, the new layout cuts in underneath at the beat below, and any keyed color becomes transparent. Attach it to the whole frame, a specific object, or a source."));

        body.Children.Add(Label("Name — the label the lists show"));
        _name.Text = _draft.Name;
        _name.ToolTip = _animation
            ? "How this animation is listed in the Animation Manager and live lists"
            : "How this hand-over is listed in Live Switch, Camera Switch and Content Studio";
        body.Children.Add(_name);

        body.Children.Add(Label("Source — attached source or optional output source"));
        body.Children.Add(_tag);

        body.Children.Add(Label("Attach to"));
        SetPickerResources(_attachment);
        body.Children.Add(_attachment);
        _objectTargetPanel.Children.Add(Label("Layout for the object"));
        SetPickerResources(_targetLayout);
        _objectTargetPanel.Children.Add(_targetLayout);
        _objectTargetPanel.Children.Add(Label("Object"));
        SetPickerResources(_targetObject);
        _objectTargetPanel.Children.Add(_targetObject);
        body.Children.Add(_objectTargetPanel);
        _attachment.SelectionChanged += (_, _) => UpdateAttachmentVisibility();
        _targetLayout.SelectionChanged += (_, _) => FillObjectChoices();

        body.Children.Add(Label("Clip"));
        var fileRow = new DockPanel { LastChildFill = true };
        _path.Text = _draft.Path;
        _path.IsReadOnly = true;
        var browse = Action("Browse…", Browse_Click);
        DockPanel.SetDock(browse, Dock.Right);
        browse.Margin = new Thickness(6, 0, 0, 0);
        fileRow.Children.Add(browse);
        fileRow.Children.Add(_path);
        body.Children.Add(fileRow);

        body.Children.Add(Label("Mark in — where the take starts"));
        // The scrubber sits in its own designed rail: a rounded dark lane, an accent fill up to
        // the mark and a round handle, so it reads as one transport control with the rest of the app.
        TransitionScrubberStyle.For(_markIn);
        var markPanel = new Border
        {
            Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 0, 8),
            CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1)
        };
        markPanel.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        markPanel.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        var markRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_markLabel, Dock.Left);
        _markLabel.Text = Stamp(_draft.MarkInSeconds);
        _markLabel.FontWeight = FontWeights.Bold;
        _markLabel.Margin = new Thickness(0, 0, 10, 0);
        _markLabel.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        markRow.Children.Add(_markLabel);
        _length.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        _length.Opacity = 0.7;
        _length.Margin = new Thickness(0, 0, 8, 0);
        markRow.Children.Add(_length);
        markRow.Children.Add(_markIn);
        markPanel.Child = markRow;
        body.Children.Add(markPanel);
        _markIn.ValueChanged += (_, _) => _markLabel.Text = Stamp(_markIn.Value);

        body.Children.Add(Label("Cut the layout in at (seconds after the clip starts)"));
        _cut.Text = _draft.CutSeconds.ToString("0.##", CultureInfo.CurrentCulture);
        body.Children.Add(_cut);

        body.Children.Add(Label("Chroma keys"));
        body.Children.Add(_keys);
        var addKey = Action("+ Add key", (_, _) => AddKeyRow(new ChromaKeySpec { Color = "#00B140", Tolerance = 0.16 }));
        addKey.HorizontalAlignment = HorizontalAlignment.Left;
        addKey.Margin = new Thickness(0, 6, 0, 0);
        body.Children.Add(addKey);

        Content = root;
        Loaded += (_, _) =>
        {
            MediaTagPicker.Fill(_tag, null, "Default · follows the name",
                string.IsNullOrWhiteSpace(_draft.Tag) ? null : _draft.Tag);
            var attachments = AttachmentChoices();
            _attachment.ItemsSource = attachments;
            _attachment.SelectedItem = attachments.FirstOrDefault(choice => choice.Kind == _draft.Attachment)
                ?? attachments[0];
            var layouts = LayoutChoices();
            _targetLayout.ItemsSource = layouts;
            _targetLayout.SelectedItem = layouts.FirstOrDefault(pick =>
                    string.Equals(pick.Id, _draft.TargetLayoutId, StringComparison.OrdinalIgnoreCase))
                ?? layouts.FirstOrDefault(pick => string.Equals(pick.Id, _catalog.Layout.Id, StringComparison.OrdinalIgnoreCase))
                ?? layouts.FirstOrDefault();
            FillObjectChoices(_draft.TargetElementId);
            UpdateAttachmentVisibility();
            LoadDuration(_draft.Path);
            _markIn.Value = Math.Clamp(_draft.MarkInSeconds, 0, Math.Max(1, _duration));
            foreach (var key in _draft.ChromaKeys) AddKeyRow(key);
            if (_draft.ChromaKeys.Count == 0 && ChromaKeySpec.IsUsableColor(_draft.ChromaKeyColor))
                AddKeyRow(new ChromaKeySpec { Color = _draft.ChromaKeyColor, Tolerance = _draft.ChromaKeyTolerance });
            _name.Focus();
            _name.SelectAll();
        };
        Closing += (_, _) => { try { _probe.Close(); } catch { } };
    }

    /// <summary>Opens the maker and saves the entry into the show's video transition library.</summary>
    public static bool Create(Window? owner, ScorebugCatalog catalog, string? path = null, VideoTransition? existing = null)
    {
        var window = new VideoTransitionWindow(catalog, existing, path) { Owner = owner };
        return window.ShowDialog() == true;
    }

    /// <summary>Opens the maker and saves the entry into the show's video animation library.</summary>
    public static bool CreateAnimation(Window? owner, ScorebugCatalog catalog, string? path = null, VideoTransition? existing = null)
    {
        var window = new VideoTransitionWindow(catalog, existing, path, animation: true) { Owner = owner };
        return window.ShowDialog() == true;
    }

    static void SetPickerResources(ComboBox box)
    {
        box.SetResourceReference(BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(BorderBrushProperty, "OperatorBorderBrush");
    }

    static IReadOnlyList<AttachmentPick> AttachmentChoices() =>
    [
        new(VideoAttachmentKind.FullFrame, "Whole frame"),
        new(VideoAttachmentKind.Object, "Specific object"),
        new(VideoAttachmentKind.Tag, "Source")
    ];

    List<LayoutTargetPick> LayoutChoices()
    {
        var choices = new List<LayoutTargetPick>();
        foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
                choices.Add(new LayoutTargetPick(layout.Id, $"{display.Name} · {layout.Name}"));
        return choices;
    }

    void FillObjectChoices(string? keepId = null)
    {
        var layoutId = (_targetLayout.SelectedItem as LayoutTargetPick)?.Id;
        var layout = string.IsNullOrWhiteSpace(layoutId) ? null : _catalog.FindLayout(layoutId);
        var choices = new List<ObjectTargetPick>();
        if (layout is not null)
            foreach (var element in layout.Elements)
                choices.Add(new ObjectTargetPick(element.Id,
                    string.IsNullOrWhiteSpace(element.Name) ? $"(unnamed object · {element.Kind})" : element.Name));
        var previous = keepId ?? (_targetObject.SelectedItem as ObjectTargetPick)?.Id;
        if (!string.IsNullOrWhiteSpace(previous) && choices.All(choice =>
                !string.Equals(choice.Id, previous, StringComparison.OrdinalIgnoreCase)))
            choices.Add(new ObjectTargetPick(previous, $"(remembered object · {previous})"));
        _targetObject.ItemsSource = choices;
        _targetObject.SelectedItem = choices.FirstOrDefault(choice =>
                string.Equals(choice.Id, previous ?? "", StringComparison.OrdinalIgnoreCase))
            ?? choices.FirstOrDefault();
    }

    void UpdateAttachmentVisibility()
    {
        var kind = (_attachment.SelectedItem as AttachmentPick)?.Kind ?? VideoAttachmentKind.FullFrame;
        _objectTargetPanel.Visibility = kind == VideoAttachmentKind.Object
            ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A short description of where a video clip is attached, for the manager lists.</summary>
    public static string AttachmentLabel(VideoTransition entry, ScorebugCatalog? catalog = null)
    {
        if (entry.Attachment == VideoAttachmentKind.Tag)
            return string.IsNullOrWhiteSpace(entry.Tag) ? "Source" : $"Source · {entry.Tag}";
        if (entry.Attachment == VideoAttachmentKind.Object)
        {
            var layout = catalog?.FindLayout(entry.TargetLayoutId);
            var element = layout?.Elements.FirstOrDefault(item =>
                string.Equals(item.Id, entry.TargetElementId, StringComparison.OrdinalIgnoreCase));
            var layoutName = layout?.Name ?? "(removed layout)";
            var elementName = element is null ? "(removed object)" :
                string.IsNullOrWhiteSpace(element.Name) ? "(unnamed object)" : element.Name;
            return $"Object · {layoutName} · {elementName}";
        }
        return "Whole frame";
    }

    void LoadDuration(string path)
    {
        _probe.MediaOpened += (_, _) =>
        {
            var seconds = _probe.NaturalDuration.HasTimeSpan ? _probe.NaturalDuration.TimeSpan.TotalSeconds : 0;
            ApplyDuration(seconds);
        };
        _probe.MediaFailed += (_, _) => ApplyDuration(0);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) { ApplyDuration(0); return; }
        try { _probe.Open(new Uri(path)); } catch { ApplyDuration(0); }
    }

    void ApplyDuration(double seconds)
    {
        _duration = Math.Max(0, seconds);
        _markIn.Maximum = Math.Max(1, _duration > 0 ? _duration : 60);
        _markIn.Value = Math.Clamp(_markIn.Value, 0, _markIn.Maximum);
        _length.Text = _duration > 0 ? $"/ {Stamp(_duration)}" : "length unknown";
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = _animation ? "Choose a clip for the video animation" : "Choose a clip for the video transition",
            Filter = "Video|*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.mkv;*.webm|All files|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;
        _path.Text = dialog.FileName;
        if (string.IsNullOrWhiteSpace(_name.Text) || _name.Text is "Video transition" or "Video animation")
            _name.Text = Path.GetFileNameWithoutExtension(dialog.FileName);
        try { _probe.Close(); } catch { }
        LoadDuration(dialog.FileName);
    }

    void AddKeyRow(ChromaKeySpec key)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var color = Field();
        color.Text = key.Color;
        color.ToolTip = "#RRGGBB of the backdrop to remove";
        Grid.SetColumn(color, 0);
        row.Children.Add(color);
        var tolerance = Field();
        tolerance.Text = key.Tolerance.ToString("0.##", CultureInfo.CurrentCulture);
        tolerance.ToolTip = "0 turns the key off · 1 removes almost every color";
        tolerance.Margin = new Thickness(6, 0, 6, 0);
        Grid.SetColumn(tolerance, 1);
        row.Children.Add(tolerance);
        var remove = Action("×", (_, _) => _keys.Children.Remove(row));
        remove.MinWidth = 30;
        remove.Padding = new Thickness(6, 2, 6, 2);
        Grid.SetColumn(remove, 2);
        row.Children.Add(remove);
        row.Tag = (color, tolerance);
        _keys.Children.Add(row);
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var path = _path.Text.Trim();
        if (path.Length == 0 || !File.Exists(path))
        {
            MessageBox.Show(this, "Choose a clip first.", _animation ? "Video animation" : "Video transition",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var keys = new List<ChromaKeySpec>();
        foreach (var child in _keys.Children.OfType<Grid>())
        {
            if (child.Tag is not ValueTuple<TextBox, TextBox> fields) continue;
            var key = new ChromaKeySpec { Color = fields.Item1.Text.Trim() };
            if (double.TryParse(fields.Item2.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var tolerance))
                key.Tolerance = Math.Clamp(tolerance, 0, 1);
            key.Normalize();
            if (key.IsKeyed) keys.Add(key);
        }
        _draft.Name = string.IsNullOrWhiteSpace(_name.Text) ? Path.GetFileNameWithoutExtension(path) : _name.Text.Trim();
        var attachment = (_attachment.SelectedItem as AttachmentPick)?.Kind ?? VideoAttachmentKind.FullFrame;
        var targetLayoutId = attachment == VideoAttachmentKind.Object
            ? (_targetLayout.SelectedItem as LayoutTargetPick)?.Id ?? "" : "";
        var targetElementId = attachment == VideoAttachmentKind.Object
            ? (_targetObject.SelectedItem as ObjectTargetPick)?.Id ?? "" : "";
        if (attachment == VideoAttachmentKind.Object && (targetLayoutId.Length == 0 || targetElementId.Length == 0))
        {
            MessageBox.Show(this, "Choose the layout and object this clip attaches to.",
                _animation ? "Video animation" : "Video transition", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        // The tag is its own field: a blank choice means the entry follows its name, except when
        // the clip is attached to a tag, where the name itself becomes the tag.
        var tag = _tag.SelectedItem is MediaTagChoice choice && choice.Tag is { Length: > 0 }
            ? MediaLibrary.NormalizeTag(choice.Tag)
            : "";
        if (attachment == VideoAttachmentKind.Tag && tag.Length == 0)
            tag = MediaLibrary.NormalizeTag(_draft.Name);
        _draft.Tag = tag;
        _draft.Attachment = attachment;
        _draft.TargetLayoutId = targetLayoutId;
        _draft.TargetElementId = targetElementId;
        _draft.Path = path;
        _draft.MarkInSeconds = _markIn.Value;
        _draft.CutSeconds = double.TryParse(_cut.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var cut)
            ? Math.Clamp(cut, 0, 30)
            : 0;
        _draft.LengthSeconds = _duration;
        _draft.ChromaKeys = keys;
        _draft.ChromaKeyColor = keys.FirstOrDefault()?.Color ?? "";
        _draft.ChromaKeyTolerance = keys.FirstOrDefault()?.Tolerance ?? 0.16;
        if (_animation) _catalog.SaveVideoAnimation(_draft);
        else _catalog.SaveVideoTransition(_draft);
        DialogResult = true;
        Close();
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_isNew) return;
        var kind = _animation ? "animation" : "transition";
        if (MessageBox.Show(this, $"Delete “{_draft.Name}” from the {kind} library?",
                _animation ? "Video animation" : "Video transition",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        if (_animation) _catalog.RemoveVideoAnimation(_draft.Id);
        else _catalog.RemoveVideoTransition(_draft.Id);
        DialogResult = true;
        Close();
    }

    /// <summary>
    /// The show's saved video hand-overs in one list: use one for a layout, edit it, or delete it.
    /// A custom video transition is removed here, so the transition lists never fill with dead
    /// entries. <paramref name="useForLayout"/> is what "Use for this layout" does; without it the
    /// list only manages the library.
    /// </summary>
    public static void Manage(Window? owner, ScorebugCatalog catalog, System.Action<VideoTransition>? useForLayout = null)
    {
        var window = new Window
        {
            Owner = owner,
            Title = "ScorePlus — Video transitions",
            Width = 780,
            Height = 560,
            MinWidth = 560,
            MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = new FontFamily("Segoe UI")
        };
        window.SetResourceReference(BackgroundProperty, "OperatorPanelBrush");
        window.SetResourceReference(ForegroundProperty, "OperatorTextBrush");

        var root = new DockPanel { Margin = new Thickness(16) };
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var status = new TextBlock { FontSize = 11, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
        status.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        status.Opacity = 0.75;
        DockPanel.SetDock(status, Dock.Top);
        root.Children.Add(status);

        var list = new StackPanel();
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list });

        void Refresh()
        {
            list.Children.Clear();
            var entries = catalog.VideoTransitions.Where(entry => entry is not null).ToArray();
            status.Text = entries.Length == 0
                ? "No video transitions yet. Make one from a clip: it plays as the hand-over, attached to the whole frame, an object, or a source, and the new layout cuts in underneath at the beat you set."
                : $"{entries.Length} saved. Use one for this layout, edit it, or delete it.";
            foreach (var entry in entries) list.Children.Add(Row(entry));
        }

        FrameworkElement Row(VideoTransition entry)
        {
            var row = new Border
            {
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 6)
            };
            row.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
            row.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
            var line = new DockPanel { LastChildFill = true };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(buttons, Dock.Right);
            line.Children.Add(buttons);

            var remove = Action("Delete", (_, _) =>
            {
                if (MessageBox.Show(window, $"Delete “{entry.Name}” from the transition library?", "Video transition",
                        MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
                catalog.RemoveVideoTransition(entry.Id);
                Refresh();
            });
            remove.ToolTip = "Remove this video transition from every list";
            buttons.Children.Add(remove);

            var edit = Action("Edit…", (_, _) =>
            {
                if (Create(window, catalog, null, entry)) Refresh();
            });
            edit.ToolTip = "Change its clip, mark in, cut beat or chroma keys";
            buttons.Children.Add(edit);

            if (useForLayout is not null)
            {
                var use = Action("Use for this layout", (_, _) =>
                {
                    useForLayout(entry);
                    window.Close();
                });
                use.ToolTip = "Make this the hand-over this layout arrives with";
                buttons.Children.Add(use);
            }

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = entry.Name, FontSize = 12, FontWeight = FontWeights.SemiBold };
            name.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
            text.Children.Add(name);
            var detail = new TextBlock
            {
                Text = $"{entry.FileLabel} · starts {entry.MarkInSeconds:0.##}s · cuts in {entry.CutSeconds:0.##}s"
                    + $" · {AttachmentLabel(entry, catalog)}"
                    + (string.IsNullOrWhiteSpace(entry.Tag) || entry.Attachment == VideoAttachmentKind.Tag
                        ? "" : $" · source {entry.Tag}"),
                FontSize = 10, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis
            };
            detail.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
            text.Children.Add(detail);
            line.Children.Add(text);
            row.Child = line;
            return row;
        }

        var create = Action("New video transition…", (_, _) =>
        {
            if (Create(window, catalog)) Refresh();
        });
        create.ToolTip = "Make a hand-over from a clip in the media library";
        footer.Children.Add(create);
        var close = Action("Close", (_, _) => window.Close());
        close.IsCancel = true;
        footer.Children.Add(close);

        window.Content = root;
        Refresh();
        App.ShowQuiet(window);
    }

    sealed record AttachmentPick(VideoAttachmentKind Kind, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record LayoutTargetPick(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record ObjectTargetPick(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    static string Stamp(double seconds) =>
        $"{(int)seconds / 60:0}:{(int)Math.Abs(seconds) % 60:00}.{(int)(Math.Abs(seconds) * 10) % 10}";

    static TextBox Field()
    {
        var box = new TextBox
        {
            MinHeight = 30, Padding = new Thickness(7, 4, 7, 4), Margin = new Thickness(0, 0, 0, 8), FontSize = 12
        };
        box.SetResourceReference(BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(BorderBrushProperty, "OperatorBorderBrush");
        box.SetResourceReference(TextBoxBase.CaretBrushProperty, "OperatorTextBrush");
        return box;
    }

    static TextBlock Heading(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 4) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        return block;
    }

    static TextBlock Caption(string text)
    {
        var block = new TextBlock
        {
            Text = text, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        block.Opacity = 0.75;
        return block;
    }

    static TextBlock Label(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 10, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 6, 0, 2) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        block.Opacity = 0.85;
        return block;
    }

    static Button Action(string text, RoutedEventHandler click)
    {
        var button = new Button
        {
            Content = text, MinHeight = 32, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(6, 0, 0, 0),
            FontSize = 11, FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand
        };
        button.SetResourceReference(BackgroundProperty, "OperatorSurfaceBrush");
        button.SetResourceReference(ForegroundProperty, "OperatorTextBrush");
        button.SetResourceReference(BorderBrushProperty, "OperatorBorderBrush");
        button.Click += click;
        return button;
    }
}

/// <summary>
/// The shared designed look for the Mark In scrubber: a rounded track in the theme border brush,
/// an accent fill behind the mark and a crisp round handle that follows the operator theme.
/// </summary>
internal static class TransitionScrubberStyle
{
    static Style? _style;
    static bool _tried;

    public static Style? For(Slider slider)
    {
        if (!_tried)
        {
            _tried = true;
            const string xaml = """
                <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                       xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Slider">
                  <Setter Property="Height" Value="26"/>
                  <Setter Property="IsMoveToPointEnabled" Value="True"/>
                  <Setter Property="Template">
                    <Setter.Value>
                      <ControlTemplate TargetType="Slider">
                        <Grid VerticalAlignment="Center" Height="22" Margin="2,0">
                          <Border Height="8" CornerRadius="4" Background="{DynamicResource OperatorBorderBrush}"/>
                          <Track x:Name="PART_Track" Orientation="Horizontal" Height="22" VerticalAlignment="Center">
                            <Track.DecreaseRepeatButton>
                              <RepeatButton Command="{x:Static Slider.DecreaseLarge}" Focusable="False">
                                <RepeatButton.Template>
                                  <ControlTemplate TargetType="RepeatButton">
                                    <Border Height="8" CornerRadius="4" Background="{DynamicResource Accent}"/>
                                  </ControlTemplate>
                                </RepeatButton.Template>
                              </RepeatButton>
                            </Track.DecreaseRepeatButton>
                            <Track.IncreaseRepeatButton>
                              <RepeatButton Command="{x:Static Slider.IncreaseLarge}" Focusable="False">
                                <RepeatButton.Template><ControlTemplate TargetType="RepeatButton"><Border Background="Transparent"/></ControlTemplate></RepeatButton.Template>
                              </RepeatButton>
                            </Track.IncreaseRepeatButton>
                            <Track.Thumb>
                              <Thumb Width="16" Height="16" Cursor="Hand">
                                <Thumb.Template>
                                  <ControlTemplate TargetType="Thumb">
                                    <Ellipse Width="16" Height="16" Fill="{DynamicResource OperatorTextBrush}" Stroke="{DynamicResource Accent}" StrokeThickness="2"/>
                                  </ControlTemplate>
                                </Thumb.Template>
                              </Thumb>
                            </Track.Thumb>
                          </Track>
                        </Grid>
                      </ControlTemplate>
                    </Setter.Value>
                  </Setter>
                </Style>
                """;
            try { _style = XamlReader.Parse(xaml) as Style; }
            catch { _style = null; }
        }
        if (_style is not null) slider.Style = _style;
        return _style;
    }
}
