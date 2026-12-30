using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The Animation Manager: every value animation in the show in one window. Score animations are
/// saved per layout and signed score change, saved animations from the Animation Maker are listed
/// and edited here, and the built-in value templates (Shrink wheel, Spin, Flip, Spin flip and the
/// rest) open straight in the maker. Saved animations also feed the studio's Value change picker
/// and the score animation picker, so one library serves every value behaviour.
/// </summary>
public sealed class AnimationManagerWindow : Window
{
    readonly ScorebugCatalog _catalog;
    readonly GameEngine _engine;
    readonly string _theme;

    // ---------- score animation editor ----------
    readonly ComboBox _scoreLayout = Combo();
    readonly TextBox _scoreAmount = Field("+3");
    readonly ComboBox _scoreAnimation = Combo();
    readonly ComboBox _scoreTarget = Combo();
    readonly TextBox _scoreSeconds = Field("Auto");
    readonly Button _scoreSave;
    readonly Button _scoreCancel;
    readonly StackPanel _scoreRows = new();
    readonly StackPanel _defaultRows = new();
    bool _scoreEditing;
    string _scoreEditLayout = "";
    int _scoreEditAmount;

    // ---------- value templates ----------
    readonly ComboBox _templatePicker = Combo();
    readonly TextBlock _templateHint = new();

    // ---------- saved animations ----------
    readonly StackPanel _libraryRows = new();
    readonly StackPanel _videoRows = new();
    readonly StackPanel _usageRows = new();

    readonly TextBlock _status = new() { FontSize = 11, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
    string _layoutSignature = "";
    string _animationSignature = "";

    public AnimationManagerWindow(ScorebugCatalog catalog, GameEngine engine, string theme)
    {
        _catalog = catalog;
        _engine = engine;
        _theme = theme;

        Title = "ScorePlus — Animation Manager";
        Width = 980;
        Height = 840;
        MinWidth = 760;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        SetResourceReference(BackgroundProperty, "OperatorPanelBrush");
        SetResourceReference(ForegroundProperty, "OperatorTextBrush");

        var root = new DockPanel { Margin = new Thickness(16) };

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        var close = ButtonAction("Close", (_, _) => Close());
        close.IsCancel = true;
        footer.Children.Add(close);
        root.Children.Add(footer);
        _status.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        _status.Opacity = 0.75;
        DockPanel.SetDock(_status, Dock.Top);
        root.Children.Add(_status);

        var body = new StackPanel();
        root.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = body
        });

        body.Children.Add(Heading("ANIMATION MANAGER"));
        body.Children.Add(Caption("Every value animation in one place: score animations for each layout and signed score change, the value-animation templates, and every animation saved from the Animation Maker. Edits save at once and travel with the show."));

        // ---------- score animations by layout ----------
        body.Children.Add(Section("SCORE ANIMATIONS — VALUE CHANGES BY LAYOUT"));
        body.Children.Add(Caption("A score animation saved for a signed score change plays when either team adds or removes those points. It wins over the layout's Default score animation in Layout Settings."));
        var scoreEditor = new Border { Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8) };
        scoreEditor.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        scoreEditor.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        scoreEditor.BorderThickness = new Thickness(1);
        scoreEditor.CornerRadius = new CornerRadius(6);
        var scoreGrid = new Grid();
        scoreGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        scoreGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
        scoreGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.5, GridUnitType.Star) });
        scoreGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
        scoreGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
        scoreGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        scoreGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _scoreLayout.Margin = new Thickness(0, 0, 4, 0);
        _scoreAmount.Margin = new Thickness(0, 0, 4, 0);
        _scoreAnimation.Margin = new Thickness(0, 0, 4, 0);
        _scoreTarget.Margin = new Thickness(0, 0, 4, 0);
        _scoreLayout.ToolTip = "The layout whose score animations are being edited";
        _scoreAmount.ToolTip = "A signed score change, for example +3, +6 or -3";
        _scoreAnimation.ToolTip = "The motion this score change plays: a built-in value animation or a saved animation";
        _scoreTarget.ToolTip = "The layer this motion moves. Whole frame keeps the automatic choice.";
        _scoreSeconds.ToolTip = "Seconds this motion runs, or Auto for the clip's own length";
        AddCell(scoreGrid, Muted("LAYOUT"), 0, 0);
        AddCell(scoreGrid, Muted("CHANGE"), 1, 0);
        AddCell(scoreGrid, Muted("ANIMATION"), 2, 0);
        AddCell(scoreGrid, Muted("AFFECTS"), 3, 0);
        AddCell(scoreGrid, Muted("SECONDS"), 4, 0);
        AddCell(scoreGrid, _scoreLayout, 0, 1);
        AddCell(scoreGrid, _scoreAmount, 1, 1);
        AddCell(scoreGrid, _scoreAnimation, 2, 1);
        AddCell(scoreGrid, _scoreTarget, 3, 1);
        AddCell(scoreGrid, _scoreSeconds, 4, 1);
        scoreEditor.Child = scoreGrid;
        var scoreButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        _scoreSave = ButtonAction("Create score animation", SaveScore_Click);
        _scoreSave.IsDefault = false;
        _scoreCancel = ButtonAction("Cancel", (_, _) => CancelScoreEdit());
        _scoreCancel.Visibility = Visibility.Collapsed;
        scoreButtons.Children.Add(_scoreSave);
        scoreButtons.Children.Add(_scoreCancel);
        var scoreEditorHost = new StackPanel();
        scoreEditorHost.Children.Add(scoreEditor);
        scoreEditorHost.Children.Add(scoreButtons);
        body.Children.Add(scoreEditorHost);
        body.Children.Add(_scoreRows);
        body.Children.Add(Muted("Layout defaults (the Default score animation in Layout Settings):"));
        var defaultsHost = new Border { Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 4, 0, 12) };
        defaultsHost.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        defaultsHost.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        defaultsHost.BorderThickness = new Thickness(1);
        defaultsHost.CornerRadius = new CornerRadius(6);
        defaultsHost.Child = _defaultRows;
        body.Children.Add(defaultsHost);

        // ---------- value templates ----------
        body.Children.Add(Section("VALUE ANIMATION TEMPLATES — SHRINK WHEEL, SPIN, FLIP…"));
        body.Children.Add(Caption("These are the ready-made value motions offered in Layout Settings and in the Animation Maker. Open one in the maker to tune it and save it under your own name; saved animations then appear in Value change and score animation pickers."));
        var templateHost = new Border { Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 12) };
        templateHost.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        templateHost.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        templateHost.BorderThickness = new Thickness(1);
        templateHost.CornerRadius = new CornerRadius(6);
        var templatePanel = new StackPanel();
        _templatePicker.SelectionChanged += (_, _) => SyncTemplateHint();
        templatePanel.Children.Add(_templatePicker);
        _templateHint.FontSize = 10;
        _templateHint.Opacity = 0.72;
        _templateHint.TextWrapping = TextWrapping.Wrap;
        _templateHint.Margin = new Thickness(2, 6, 2, 2);
        _templateHint.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        templatePanel.Children.Add(_templateHint);
        var templateButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        templateButtons.Children.Add(ButtonAction("Open template in Animation Maker…", (_, _) => OpenTemplateInMaker()));
        templatePanel.Children.Add(templateButtons);
        templateHost.Child = templatePanel;
        body.Children.Add(templateHost);

        // ---------- saved animation library ----------
        body.Children.Add(Section("SAVED ANIMATIONS — VALUE CHANGE AND SCORE MOTIONS"));
        body.Children.Add(Caption("Every animation saved from the Animation Maker. A saved value animation is offered beside the built-in crossings in the studio's Behaviour · Value change picker and beside the score motions in Layout Settings."));
        var libraryButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        libraryButtons.Children.Add(ButtonAction("New animation…", (_, _) => OpenAnimationInMaker(null, _catalog.Layout.Id)));
        body.Children.Add(libraryButtons);
        body.Children.Add(_libraryRows);

        // ---------- video animations ----------
        body.Children.Add(Section("VIDEO ANIMATIONS — WHOLE FRAME, OBJECT OR SOURCE"));
        body.Children.Add(Caption("Video animations are media clips like video transitions: name it, set its mark in, cut beat and chroma keys, and choose what it attaches to — the whole frame, one specific object in a layout, or an output source. Saved entries travel with the show and are listed on the live switchers."));
        var videoButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        videoButtons.Children.Add(ButtonAction("New video animation…", (_, _) =>
        {
            if (VideoTransitionWindow.CreateAnimation(this, _catalog)) RefreshRows();
        }));
        body.Children.Add(videoButtons);
        body.Children.Add(_videoRows);

        // ---------- value-change animations in use ----------
        body.Children.Add(Section("ELEMENT VALUE-CHANGE ANIMATIONS — SAVED CLIPS IN USE"));
        body.Children.Add(Caption("Elements that use a saved animation from the Animation Maker when their value changes. Edit the animation itself in the library above; every element using it keeps its own copy."));
        var usageHost = new Border { Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 4) };
        usageHost.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        usageHost.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        usageHost.BorderThickness = new Thickness(1);
        usageHost.CornerRadius = new CornerRadius(6);
        usageHost.Child = _usageRows;
        body.Children.Add(usageHost);

        Content = root;

        _scoreLayout.SelectionChanged += (_, _) => FillScoreTargets();
        _templatePicker.ItemsSource = MotionClip.ScoreAnimationPresets;
        _templatePicker.SelectedIndex = 0;
        SyncTemplateHint();

        _catalog.Changed += OnCatalogChanged;
        Closed += (_, _) => _catalog.Changed -= OnCatalogChanged;
        RefreshChoiceLists(force: true);
        RefreshRows();
    }

    void OnCatalogChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(RefreshRows); return; }
        if (!IsLoaded) return;
        RefreshChoiceLists(force: false);
        RefreshRows();
    }

    // ---------- pickers ----------

    List<LayoutPick> LayoutPicks()
    {
        var picks = new List<LayoutPick>();
        foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
                picks.Add(new LayoutPick(layout.Id, $"{display.Name} · {layout.Name}"));
        return picks;
    }

    void RefreshChoiceLists(bool force)
    {
        var layouts = LayoutPicks();
        var layoutSignature = string.Join("|", layouts.Select(pick => $"{pick.Id}:{pick.Label}"));
        if (force || !string.Equals(layoutSignature, _layoutSignature))
        {
            _layoutSignature = layoutSignature;
            var selected = (_scoreLayout.SelectedItem as LayoutPick)?.Id;
            _scoreLayout.ItemsSource = layouts;
            _scoreLayout.SelectedItem = layouts.FirstOrDefault(pick => string.Equals(pick.Id, selected, StringComparison.OrdinalIgnoreCase))
                ?? layouts.FirstOrDefault();
            FillScoreTargets();
        }

        var animationChoices = ScoreAnimationChoices();
        var animationSignature = string.Join("|", animationChoices.Select(pick => $"{pick.Label}:{pick.Clip?.Id}"));
        if (force || !string.Equals(animationSignature, _animationSignature))
        {
            _animationSignature = animationSignature;
            var selected = _scoreAnimation.SelectedItem as AnimationPick;
            _scoreAnimation.ItemsSource = animationChoices;
            _scoreAnimation.SelectedItem = animationChoices.FirstOrDefault(pick =>
                    string.Equals(pick.Label, selected?.Label, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(pick.Clip?.Id, selected?.Clip?.Id, StringComparison.OrdinalIgnoreCase))
                ?? animationChoices.FirstOrDefault();
        }
    }

    List<AnimationPick> ScoreAnimationChoices()
    {
        var choices = new List<AnimationPick>();
        foreach (var name in MotionClip.ScoreAnimationPresets)
            choices.Add(new AnimationPick($"Score · {name}", MotionClip.ScoreAnimationPreset(name)));
        foreach (var clip in _catalog.Animations)
            if (clip is { IsEmpty: false })
                choices.Add(new AnimationPick($"Saved · {clip.Name}", clip.Snapshot()));
        return choices;
    }

    void FillScoreTargets(string? keepId = null)
    {
        var layout = FindLayout((_scoreLayout.SelectedItem as LayoutPick)?.Id);
        var picks = new List<LayerPick> { new("", "Whole frame (automatic)") };
        if (layout is not null)
            foreach (var element in layout.Elements)
                picks.Add(new LayerPick(element.Id, string.IsNullOrWhiteSpace(element.Name) ? "(unnamed item)" : element.Name));
        var previous = keepId ?? (_scoreTarget.SelectedItem as LayerPick)?.Id;
        _scoreTarget.ItemsSource = picks;
        _scoreTarget.SelectedItem = picks.FirstOrDefault(pick =>
                string.Equals(pick.Id, previous ?? "", StringComparison.OrdinalIgnoreCase))
            ?? picks[0];
    }

    void SyncTemplateHint()
    {
        var name = _templatePicker.SelectedItem as string;
        _templateHint.Text = name is null ? "" : TemplateDescription(name);
    }

    static string TemplateDescription(string name) => name switch
    {
        "Wheel up" => "The old value rolls upward into the new one while fading in.",
        "Wheel down" => "The old value rolls downward into the new one while fading in.",
        "Fade" => "A soft fade and tiny scale settle.",
        "Pop" => "A quick pop that overshoots and settles on the new value.",
        "Slide left" => "The new value slides in from the right.",
        "Slide right" => "The new value slides in from the left.",
        "Zoom in" => "The new value grows up from a smaller size.",
        "Zoom out" => "The new value shrinks down from a larger size.",
        "Shrink wheel" => "Shrinks the value, then grows it back into place like a wheel resetting.",
        "Spin" => "A full 360° turn as the value changes.",
        "Flip" => "Flips the value over on its vertical axis as it changes.",
        "Spin flip" => "Jumps up, spins through a full turn and lands on the new value.",
        "Bounce" => "The value hops twice and settles.",
        "Flash" => "A quick bright pulse and scale nudge.",
        _ => "A ready-made value animation."
    };

    ScorebugLayout? FindLayout(string? id) => string.IsNullOrWhiteSpace(id)
        ? null
        : _catalog.Displays.SelectMany(display => display.Layouts)
            .FirstOrDefault(layout => string.Equals(layout.Id, id, StringComparison.OrdinalIgnoreCase));

    string LayoutName(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "(removed layout)";
        foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
                if (string.Equals(layout.Id, id, StringComparison.OrdinalIgnoreCase))
                    return $"{display.Name} · {layout.Name}";
        return "(removed layout)";
    }

    // ---------- score animation editor ----------

    void SaveScore_Click(object sender, RoutedEventArgs e)
    {
        if (_scoreLayout.SelectedItem is not LayoutPick layoutPick || FindLayout(layoutPick.Id) is not { } layout)
        {
            _status.Text = "Choose a layout first.";
            return;
        }
        var amountText = (_scoreAmount.Text ?? "").Trim();
        if (!int.TryParse(amountText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var amount) || amount == 0)
        {
            _status.Text = "Enter a whole score change such as +3, +6 or -3.";
            return;
        }
        amount = Math.Clamp(amount, -999, 999);
        if (_scoreAnimation.SelectedItem is not AnimationPick pick || pick.Clip is null)
        {
            _status.Text = "Choose an animation for this score change.";
            return;
        }
        var targetId = (_scoreTarget.SelectedItem as LayerPick)?.Id ?? "";
        var secondsText = (_scoreSeconds.Text ?? "").Trim();
        double? seconds = null;
        if (secondsText.Length > 0 && !string.Equals(secondsText, "Auto", StringComparison.OrdinalIgnoreCase))
        {
            if (!double.TryParse(secondsText, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                || !double.IsFinite(parsed) || parsed <= 0)
            {
                _status.Text = "Seconds must be a positive number, or Auto for the clip's own length.";
                return;
            }
            seconds = Math.Clamp(parsed, 0.05, 30);
        }

        if (_scoreEditing && (!string.Equals(_scoreEditLayout, layout.Id, StringComparison.OrdinalIgnoreCase)
            || _scoreEditAmount != amount))
            _catalog.UpdateLayout(_scoreEditLayout, target => target.SetScoreAnimation(_scoreEditAmount, null));

        var clip = pick.Clip.Snapshot();
        _catalog.UpdateLayout(layout.Id, target =>
        {
            target.SetScoreAnimation(amount, clip);
            target.SetScoreAnimationTarget(amount, targetId);
            target.SetScoreAnimationSeconds(amount, seconds);
        });
        _status.Text = $"Saved {LayoutName(layout.Id)} · {FormatAmount(amount)} · {clip.Name}.";
        ResetScoreEdit();
        RefreshRows();
    }

    void CancelScoreEdit() => ResetScoreEdit();

    void ResetScoreEdit()
    {
        _scoreEditing = false;
        _scoreEditLayout = "";
        _scoreEditAmount = 0;
        _scoreSave.Content = "Create score animation";
        _scoreCancel.Visibility = Visibility.Collapsed;
    }

    void EditScore(ScorebugLayout layout, ScoreAnimationRule rule)
    {
        _scoreEditing = true;
        _scoreEditLayout = layout.Id;
        _scoreEditAmount = rule.Amount;
        _scoreLayout.SelectedItem = _scoreLayout.Items.OfType<LayoutPick>()
            .FirstOrDefault(pick => string.Equals(pick.Id, layout.Id, StringComparison.OrdinalIgnoreCase));
        FillScoreTargets(rule.TargetId);
        _scoreAmount.Text = FormatAmount(rule.Amount);
        _scoreSeconds.Text = rule.Seconds?.ToString("0.##", CultureInfo.InvariantCulture) ?? "Auto";
        SelectScoreAnimation(rule.Clip);
        _scoreSave.Content = "Save score animation";
        _scoreCancel.Visibility = Visibility.Visible;
        _status.Text = $"Editing {LayoutName(layout.Id)} · {FormatAmount(rule.Amount)}.";
    }

    void SelectScoreAnimation(MotionClip? clip)
    {
        if (clip is null) return;
        var choices = (_scoreAnimation.ItemsSource as IEnumerable<AnimationPick>)?.ToList() ?? ScoreAnimationChoices();
        var match = choices.FirstOrDefault(pick => pick.Clip is not null
                && string.Equals(pick.Clip.Id, clip.Id, StringComparison.OrdinalIgnoreCase))
            ?? choices.FirstOrDefault(pick => pick.Clip is not null
                && string.Equals(pick.Clip.Name, clip.Name, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            match = new AnimationPick($"Current · {clip.Name}", clip.Snapshot());
            choices.Add(match);
            _scoreAnimation.ItemsSource = null;
            _scoreAnimation.ItemsSource = choices;
        }
        _scoreAnimation.SelectedItem = match;
    }

    void RefreshRows()
    {
        RefreshScoreRows();
        RefreshDefaultRows();
        RefreshLibraryRows();
        RefreshVideoRows();
        RefreshUsageRows();
    }

    void RefreshScoreRows()
    {
        if (_scoreRows is null) return;
        _scoreRows.Children.Clear();
        var found = 0;
        foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
                foreach (var rule in layout.ScoreAnimations ?? [])
                {
                    if (rule is null || rule.IsEmpty) continue;
                    found++;
                    var layoutCaptured = layout;
                    var ruleCaptured = rule;
                    var target = layout.Elements.FirstOrDefault(element =>
                        string.Equals(element.Id, rule.TargetId, StringComparison.OrdinalIgnoreCase));
                    var targetLabel = string.IsNullOrWhiteSpace(rule.TargetId)
                        ? "Whole frame"
                        : target is null ? "(removed layer)" : string.IsNullOrWhiteSpace(target.Name) ? "(unnamed item)" : target.Name;
                    var secondsLabel = rule.Seconds is { } timed ? $"{timed:0.##}s" : "Auto";
                    _scoreRows.Children.Add(Row(
                        $"{display.Name} · {layout.Name}  ·  {FormatAmount(rule.Amount)}",
                        $"{rule.Clip!.Name} · {targetLabel} · {secondsLabel}",
                        ("Edit…", () => EditScore(layoutCaptured, ruleCaptured)),
                        ("Delete", () =>
                        {
                            _catalog.UpdateLayout(layoutCaptured.Id, item => item.SetScoreAnimation(ruleCaptured.Amount, null));
                            _status.Text = $"Removed {layoutCaptured.Name} · {FormatAmount(ruleCaptured.Amount)}.";
                        })));
                }
        if (found == 0)
            _scoreRows.Children.Add(Muted("No score animations yet. Pick a layout, score change and animation above, then Create score animation."));
    }

    void RefreshDefaultRows()
    {
        if (_defaultRows is null) return;
        _defaultRows.Children.Clear();
        foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
            {
                var clip = layout.DefaultScoreAnimation;
                var label = clip is { IsEmpty: false } ? $"plays {clip.Name} · {clip.TotalSeconds:0.##}s" : "plays no motion";
                _defaultRows.Children.Add(PlainLine($"{display.Name} · {layout.Name}  →  {label}"));
            }
    }

    // ---------- templates and saved library ----------

    void OpenTemplateInMaker()
    {
        if (_templatePicker.SelectedItem is not string name) return;
        // A template opened in the maker gets its own id, so saving it adds a named library
        // animation instead of replacing the built-in score preset.
        var start = MotionClip.ScoreAnimationPreset(name).Copy(name);
        OpenAnimationInMaker(start, _catalog.Layout.Id);
    }

    void OpenAnimationInMaker(MotionClip? start, string? layoutId = null)
    {
        var maker = new MotionMakerWindow(MotionKind.Animation, _catalog, _engine, _theme, start?.Snapshot(), layoutId)
        {
            Owner = this
        };
        maker.ShowDialog();
        RefreshRows();
    }

    void RefreshLibraryRows()
    {
        if (_libraryRows is null) return;
        _libraryRows.Children.Clear();
        var clips = _catalog.Animations.Where(clip => clip is not null).ToArray();
        if (clips.Length == 0)
        {
            _libraryRows.Children.Add(Muted("No saved animations yet. Open a value template or press New animation…, then Save clip in the Animation Maker."));
            return;
        }
        foreach (var clip in clips)
        {
            var captured = clip;
            var behaviour = clip.UseOnValueChange
                ? "Plays on value change"
                : clip.Loop ? "Loops while the graphic is up" : "Plays once";
            _libraryRows.Children.Add(Row(
                captured.Name,
                $"{captured.Summary} · {behaviour}",
                ("Edit…", () => OpenAnimationInMaker(captured)),
                ("Delete", () =>
                {
                    var answer = MessageBox.Show(this,
                        $"Delete “{captured.Name}” from the animation library? Layouts already using it keep their copy.",
                        "Animation", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
                    if (answer != MessageBoxResult.OK) return;
                    _catalog.RemoveAnimation(captured.Id);
                    _status.Text = $"Removed “{captured.Name}” from the animation library.";
                    RefreshRows();
                })));
        }
    }

    void RefreshVideoRows()
    {
        if (_videoRows is null) return;
        _videoRows.Children.Clear();
        var entries = _catalog.VideoAnimations.Where(video => video is not null).ToArray();
        if (entries.Length == 0)
        {
            _videoRows.Children.Add(Muted("No video animations yet. Press New video animation…, then pick a clip, its mark in, cut beat, chroma keys and attachment."));
            return;
        }
        foreach (var entry in entries)
        {
            var captured = entry;
            _videoRows.Children.Add(Row(
                captured.Name,
                $"{captured.FileLabel} · starts {captured.MarkInSeconds:0.##}s · cuts in {captured.CutSeconds:0.##}s · {VideoTransitionWindow.AttachmentLabel(captured, _catalog)}",
                ("Edit…", () =>
                {
                    if (VideoTransitionWindow.CreateAnimation(this, _catalog, null, captured)) RefreshRows();
                }),
                ("Delete", () =>
                {
                    var answer = MessageBox.Show(this,
                        $"Delete “{captured.Name}” from the animation library?",
                        "Video animation", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
                    if (answer != MessageBoxResult.OK) return;
                    _catalog.RemoveVideoAnimation(captured.Id);
                    _status.Text = $"Removed “{captured.Name}” from the animation library.";
                    RefreshRows();
                })));
        }
    }

    void RefreshUsageRows()
    {
        if (_usageRows is null) return;
        _usageRows.Children.Clear();
        var found = 0;
        foreach (var display in _catalog.Displays)
            foreach (var layout in display.Layouts)
                foreach (var element in layout.Elements)
                {
                    var elementName = string.IsNullOrWhiteSpace(element.Name) ? "(unnamed item)" : element.Name;
                    if (element.MotionTransition is { IsEmpty: false } transition)
                    {
                        found++;
                        _usageRows.Children.Add(PlainLine($"{display.Name} · {layout.Name} · {elementName}  →  Value change · {transition.Name}"));
                    }
                    if (element.MotionAnimation is { IsEmpty: false, UseOnValueChange: true } animation)
                    {
                        found++;
                        _usageRows.Children.Add(PlainLine($"{display.Name} · {layout.Name} · {elementName}  →  Value change animation · {animation.Name}"));
                    }
                }
        if (found == 0)
            _usageRows.Children.Add(Muted("No element uses a saved value-change animation yet. Pick an animation in Display Studio under Behaviour · Value change."));
    }

    static string FormatAmount(int amount) => amount > 0 ? $"+{amount}" : amount.ToString(CultureInfo.InvariantCulture);

    // ---------- small UI builders ----------

    FrameworkElement Row(string title, string detail, params (string Label, Action Click)[] actions)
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
        foreach (var (label, click) in actions)
        {
            var button = ButtonAction(label, (_, _) => click());
            buttons.Children.Add(button);
        }
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold };
        name.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        text.Children.Add(name);
        var info = new TextBlock { Text = detail, FontSize = 10, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };
        info.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        text.Children.Add(info);
        line.Children.Add(text);
        row.Child = line;
        return row;
    }

    static TextBlock PlainLine(string text)
    {
        var block = new TextBlock
        {
            Text = text, FontSize = 11, Margin = new Thickness(0, 2, 0, 2), TextWrapping = TextWrapping.Wrap
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        block.Opacity = 0.85;
        return block;
    }

    static TextBlock Heading(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 18, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 4) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        return block;
    }

    static TextBlock Section(string text)
    {
        var block = new TextBlock
        {
            Text = text, FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 4)
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        return block;
    }

    static TextBlock Caption(string text)
    {
        var block = new TextBlock
        {
            Text = text, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8)
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        block.Opacity = 0.75;
        return block;
    }

    static TextBlock Muted(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 10, Opacity = 0.7, Margin = new Thickness(0, 2, 0, 2) };
        block.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        return block;
    }

    static ComboBox Combo()
    {
        var box = new ComboBox { MinHeight = 28, FontSize = 11, Margin = new Thickness(0, 0, 0, 0) };
        box.SetResourceReference(BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(BorderBrushProperty, "OperatorBorderBrush");
        return box;
    }

    static TextBox Field(string text)
    {
        var box = new TextBox
        {
            Text = text, MinHeight = 28, Padding = new Thickness(6, 3, 6, 3), FontSize = 11
        };
        box.SetResourceReference(BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(BorderBrushProperty, "OperatorBorderBrush");
        box.SetResourceReference(TextBoxBase.CaretBrushProperty, "OperatorTextBrush");
        return box;
    }

    static Button ButtonAction(string text, RoutedEventHandler click)
    {
        var button = new Button
        {
            Content = text, MinHeight = 28, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(6, 0, 0, 0),
            FontSize = 11, FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand
        };
        button.SetResourceReference(BackgroundProperty, "OperatorSurfaceBrush");
        button.SetResourceReference(ForegroundProperty, "OperatorTextBrush");
        button.SetResourceReference(BorderBrushProperty, "OperatorBorderBrush");
        button.Click += click;
        return button;
    }

    static void AddCell(Grid grid, FrameworkElement element, int column, int row, int span = 1)
    {
        Grid.SetColumn(element, column);
        Grid.SetRow(element, row);
        if (span > 1) Grid.SetColumnSpan(element, span);
        grid.Children.Add(element);
    }

    // ---------- picker records ----------

    sealed record LayoutPick(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record LayerPick(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record AnimationPick(string Label, MotionClip? Clip)
    {
        public override string ToString() => Label;
    }
}
