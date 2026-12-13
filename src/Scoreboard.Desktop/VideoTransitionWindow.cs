using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Makes a video hand-over from a clip in the media library. The operator names it, gives it an
/// output tag, picks the file, scrubs to the mark in the take should start on, sets the beat the
/// incoming layout cuts in underneath the clip and paints out a chroma backdrop. The finished entry
/// is saved in the show's transition library, so every live surface lists it by name.
///
/// Every surface colour comes from the theme brushes, so the window follows the operator theme
/// like the rest of the workspace instead of keeping a navy palette of its own.
/// </summary>
public sealed class VideoTransitionWindow : Window
{
    readonly ScorebugCatalog _catalog;
    readonly VideoTransition _draft;
    readonly bool _isNew;
    readonly MediaPlayer _probe = new() { IsMuted = true, ScrubbingEnabled = true };

    readonly TextBox _name = Field();
    readonly ComboBox _tag = new()
    {
        MinHeight = 30, Margin = new Thickness(0, 0, 0, 8), FontSize = 12,
        ToolTip = "The output tag this hand-over belongs to. Follows the name when left on Default."
    };
    readonly TextBox _path = Field();
    readonly Slider _markIn = new() { Minimum = 0, Maximum = 60, Value = 0, TickFrequency = 0.5, IsSnapToTickEnabled = false, Margin = new Thickness(0, 4, 0, 0) };
    readonly TextBlock _markLabel = new() { FontFamily = new FontFamily("Consolas"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _length = new() { FontSize = 10, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox _cut = Field();
    readonly StackPanel _keys = new();
    double _duration;

    VideoTransitionWindow(ScorebugCatalog catalog, VideoTransition? existing, string? path)
    {
        _catalog = catalog;
        _isNew = existing is null;
        _draft = existing?.Copy() ?? new VideoTransition();
        if (_isNew && !string.IsNullOrWhiteSpace(path)) _draft.Path = path;
        if (_isNew && !string.IsNullOrWhiteSpace(_draft.Path))
            _draft.Name = Path.GetFileNameWithoutExtension(_draft.Path);

        Title = _isNew ? "ScorePlus — New video transition" : "ScorePlus — Video transition";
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
        var save = Action("Save transition", Save_Click);
        save.IsDefault = true;
        footer.Children.Add(save);
        if (!_isNew) footer.Children.Add(Action("Delete", Delete_Click));
        var cancel = Action("Cancel", (_, _) => Close());
        cancel.IsCancel = true;
        footer.Children.Add(cancel);
        root.Children.Add(footer);

        var body = new StackPanel();
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body });

        body.Children.Add(Heading("VIDEO TRANSITION"));
        body.Children.Add(Caption("A clip played full-frame as a hand-over. It starts on its mark in, the new layout cuts in underneath at the beat below, and any keyed colour becomes transparent. Saving adds it to every transition list."));

        body.Children.Add(Label("Name — the label the lists show"));
        _name.Text = _draft.Name;
        _name.ToolTip = "How this hand-over is listed in Live Switch, Camera Switch and Content Studio";
        body.Children.Add(_name);

        body.Children.Add(Label("Tag — the output it belongs to"));
        body.Children.Add(_tag);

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
        var markRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_markLabel, Dock.Left);
        _markLabel.Text = Stamp(_draft.MarkInSeconds);
        _markLabel.Margin = new Thickness(0, 0, 10, 0);
        _markLabel.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        markRow.Children.Add(_markLabel);
        _length.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        _length.Opacity = 0.7;
        markRow.Children.Add(_length);
        markRow.Children.Add(_markIn);
        body.Children.Add(markRow);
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

    /// <summary>Opens the maker and saves the entry into the show's library.</summary>
    public static bool Create(Window? owner, ScorebugCatalog catalog, string? path = null, VideoTransition? existing = null)
    {
        var window = new VideoTransitionWindow(catalog, existing, path) { Owner = owner };
        return window.ShowDialog() == true;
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
            Title = "Choose a clip for the video transition",
            Filter = "Video|*.mp4;*.m4v;*.mov;*.wmv;*.avi;*.mkv;*.webm|All files|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;
        _path.Text = dialog.FileName;
        if (string.IsNullOrWhiteSpace(_name.Text) || _name.Text == "Video transition")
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
        tolerance.ToolTip = "0 turns the key off · 1 removes almost every colour";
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
            MessageBox.Show(this, "Choose a clip first.", "Video transition", MessageBoxButton.OK, MessageBoxImage.Information);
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
        // The tag is its own field: a blank choice means the entry follows its name.
        _draft.Tag = _tag.SelectedItem is MediaTagChoice choice && choice.Tag is { Length: > 0 }
            ? MediaLibrary.NormalizeTag(choice.Tag)
            : "";
        _draft.Path = path;
        _draft.MarkInSeconds = _markIn.Value;
        _draft.CutSeconds = double.TryParse(_cut.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var cut)
            ? Math.Clamp(cut, 0, 30)
            : 0;
        _draft.LengthSeconds = _duration;
        _draft.ChromaKeys = keys;
        _draft.ChromaKeyColor = keys.FirstOrDefault()?.Color ?? "";
        _draft.ChromaKeyTolerance = keys.FirstOrDefault()?.Tolerance ?? 0.16;
        _catalog.SaveVideoTransition(_draft);
        DialogResult = true;
        Close();
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_isNew) return;
        if (MessageBox.Show(this, $"Delete “{_draft.Name}” from the transition library?", "Video transition",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        _catalog.RemoveVideoTransition(_draft.Id);
        DialogResult = true;
        Close();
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
