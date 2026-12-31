using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The Stage 3 review library: the tagged play log, saved filters, cutups, publishing and analyst
/// reports. It shares the live game state through <see cref="ReviewHub"/>, so a play logged here,
/// in the Replay Booth, from the live shortcut or from the phone remote is the same record.
/// </summary>
public sealed class CutupsWindow : Window
{
    readonly ReviewHub _hub;
    readonly string _theme;
    PlayFilter _filter = new();
    List<PlayRecord> _visible = [];
    string _lastResultNote = "";
    bool _loading;
    bool _refreshing;
    bool _publishing;
    string _reportHtml = "";
    string _reportTitle = "Analyst report";
    Cutup? _currentCutup;
    PlayRecord? _selectedPlay;
    bool _cutupLoading;

    readonly ListBox _playList = new();
    readonly TextBlock _playCount = new();
    readonly TextBlock _playFilterNote = new();
    readonly TextBlock _status = new();
    readonly TextBox _searchBox = new();
    readonly ComboBox _savedViewBox = new() { MinWidth = 170 };
    readonly TextBox _savedViewName = new() { Width = 130, ToolTip = "Name for the saved view" };
    readonly Dictionary<string, Control> _filterControls = new();

    readonly TextBox _team = new(), _opponent = new(), _player = new(), _result = new();
    readonly ComboBox _playType = new() { MinWidth = 110 };
    readonly TextBox _fieldZone = new(), _hash = new(), _period = new(), _tag = new();
    readonly ComboBox _scoreSituation = new() { MinWidth = 130 };
    readonly TextBox _down = new() { Width = 46 }, _minDistance = new() { Width = 52 }, _maxDistance = new() { Width = 52 };
    readonly ComboBox _minRating = new() { Width = 72 };
    readonly TextBox _fromDate = new() { Width = 90 }, _toDate = new() { Width = 90 };
    readonly CheckBox _matchAny = new() { Content = "Match any", VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox _hasClip = new() { Content = "Has clip", VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox _hasDrawing = new() { Content = "Has drawing", VerticalAlignment = VerticalAlignment.Center };

    // Editor controls
    readonly TextBox _editResult = new(), _editYards = new(), _editTeam = new(), _editOpponent = new(), _editPlayer = new();
    readonly TextBox _editTeammates = new(), _editFormation = new(), _editPressure = new(), _editHash = new(), _editDirection = new();
    readonly TextBox _editFieldZone = new(), _editNotes = new(), _editTags = new(), _editClipPath = new(), _editAnnotationSet = new();
    readonly TextBox _editMarkIn = new(), _editMarkOut = new(), _editCamera = new(), _editDown = new(), _editDistance = new();
    readonly TextBox _editGameClock = new(), _editPeriodLabel = new();
    readonly ComboBox _editPlayType = new(), _editRating = new(), _editScoreSituation = new();
    readonly CheckBox _editSuccess = new() { Content = "Successful play" };
    readonly Button _updatePlayButton = new(), _deletePlayButton = new(), _logButton = new();
    readonly TextBlock _editorHeading = new() { FontWeight = FontWeights.Bold, FontSize = 12, Margin = new Thickness(0, 0, 0, 6) };

    // Cutup controls
    readonly ComboBox _cutupBox = new() { MinWidth = 190 };
    readonly ListBox _cutupEntries = new();
    readonly TextBox _cutupName = new() { Width = 180 };
    readonly TextBox _cutupTitle = new(), _cutupBody = new(), _trimStart = new() { Width = 58 }, _trimEnd = new() { Width = 58 };
    readonly ComboBox _transitionBox = new() { Width = 92 };
    readonly TextBox _transitionSeconds = new() { Width = 48 };
    readonly CheckBox _useRecipe = new() { Content = "Recipe-driven (rebuild adds new matching plays)" };
    readonly TextBlock _cutupSummary = new() { Margin = new Thickness(0, 4, 0, 4), TextWrapping = TextWrapping.Wrap };
    readonly Button _publishVideo = new(), _publishAnnotated = new(), _publishPack = new();
    readonly Button _reexportVideo = new(), _reexportPack = new();
    readonly ComboBox _archiveBox = new() { MinWidth = 190 };
    readonly TextBlock _cutupStatus = new() { TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _archiveStatus = new() { TextWrapping = TextWrapping.Wrap };
    bool _archiveLoading;

    // Report controls
    readonly TextBox _reportOpponent = new() { Width = 150 };
    readonly WebBrowser _reportBrowser = new() { Visibility = Visibility.Collapsed };
    readonly Border _reportPlaceholder = new();
    readonly ListBox _publishHistory = new();
    readonly TextBlock _reportStatus = new() { TextWrapping = TextWrapping.Wrap };
    readonly TabControl _tabs = new();
    readonly Style? _tabStyle;

    public CutupsWindow(ReviewHub hub, string theme = "Dark")
    {
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _theme = theme ?? "Dark";
        Title = "ScorePlus — Review Library";
        Width = 1360;
        Height = 860;
        MinWidth = 1040;
        MinHeight = 700;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        Background = Brush("OperatorPanelBrush", Color.FromRgb(14, 18, 24));
        Foreground = Brush("OperatorTextBrush", Color.FromRgb(223, 231, 240));
        // The stock tab chips are light plates with the theme's light label, and a TabItem carries
        // SkipTheme so the theme pass never descends into its content. Use the same themed chips,
        // list and picker brushes as the venue and operations desks so no white plate remains.
        var listStyle = new Style(typeof(ListBox));
        listStyle.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("OperatorInputBrush")));
        listStyle.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("OperatorTextBrush")));
        listStyle.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("OperatorBorderBrush")));
        listStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4)));
        Resources[typeof(ListBox)] = listStyle;
        _tabStyle = Application.Current?.TryFindResource("VenueTabItem") as Style;
        Content = BuildRoot();
        ThemeManager.Apply(this, _theme);
        _hub.Changed += HubChanged;
        WindowKeybinds.Attach(this, WindowKeys.Cutups, RunShortcut);
        Closed += (_, _) =>
        {
            _hub.Changed -= HubChanged;
            try { _hub.Save(); } catch { }
        };
        Loaded += (_, _) => RefreshAll(selectPlayId: null);
    }

    // ---------- chrome ----------

    UIElement BuildRoot()
    {
        var root = new DockPanel();
        var header = new DockPanel { Margin = new Thickness(14, 10, 14, 6), LastChildFill = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        _logButton.Content = "● Log current play (F9)";
        _logButton.MinHeight = 34;
        _logButton.Padding = new Thickness(14, 6, 14, 6);
        _logButton.FontWeight = FontWeights.Bold;
        _logButton.ToolTip = "Capture the live game state, selected player and marked replay range as the next play";
        _logButton.Click += (_, _) => LogCurrentPlay();
        buttons.Children.Add(_logButton);
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        header.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = "REVIEW LIBRARY", FontSize = 16, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = "  ·  plays, filters, cutups, publish and reports", Foreground = Brush("OperatorTextBrush", Color.FromRgb(147, 160, 178)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), FontSize = 11 }
            }
        });
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var bar = new Border
        {
            Padding = new Thickness(14, 0, 14, 8),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = Brush("OperatorBorderBrush", Color.FromRgb(45, 57, 72))
        };
        var statusDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(bar, Dock.Top);
        _status.Text = "Ready";
        _status.FontSize = 11;
        _status.Margin = new Thickness(2, 0, 0, 0);
        var sharedNote = new TextBlock
        {
            Text = "Shared live log · b1.3",
            FontSize = 10,
            Foreground = Brush("OperatorTextBrush", Color.FromRgb(147, 160, 178)),
            Margin = new Thickness(12, 0, 0, 0)
        };
        DockPanel.SetDock(sharedNote, Dock.Right);
        statusDock.Children.Add(sharedNote);
        statusDock.Children.Add(_status);
        bar.Child = statusDock;
        root.Children.Add(bar);

        _tabs.Margin = new Thickness(10, 6, 10, 4);
        _tabs.Background = Brushes.Transparent;
        _tabs.BorderThickness = new Thickness(0);
        _tabs.Items.Add(Tab("PLAYS", BuildPlaysTab()));
        _tabs.Items.Add(Tab("CUTUPS", BuildCutupsTab()));
        _tabs.Items.Add(Tab("REPORTS", BuildReportsTab()));
        root.Children.Add(_tabs);

        var footer = new TextBlock
        {
            Text = "Every correction replaces the play by id: its clip, drawings and place in each cutup stay. Logging a play fills it from the live game and the Replay Booth marks.",
            FontSize = 10,
            Foreground = Brush("OperatorTextBrush", Color.FromRgb(147, 160, 178)),
            Margin = new Thickness(14, 2, 14, 8),
            TextWrapping = TextWrapping.Wrap
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        return root;
    }

    TabItem Tab(string header, UIElement content)
    {
        var tab = new TabItem { Header = header, Content = content, Style = _tabStyle };
        ThemeManager.SetSkipTheme(tab, true);
        return tab;
    }

    /// <summary>Selects a Review Library tab: 0 Plays, 1 Cutups, 2 Reports.</summary>
    public void SelectTab(int index)
    {
        _tabs.SelectedIndex = Math.Clamp(index, 0, Math.Max(0, _tabs.Items.Count - 1));
    }

    /// <summary>The Review Library tabs, exposed for layout checks.</summary>
    public TabControl Pages => _tabs;

    // ---------- plays tab ----------

    UIElement BuildPlaysTab()
    {
        var grid = new Grid { Margin = new Thickness(10) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Search and saved views
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6), LastChildFill = true };
        var saved = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(saved, Dock.Right);
        saved.Children.Add(Label("VIEW"));
        saved.Children.Add(_savedViewBox);
        _savedViewBox.SelectionChanged += (_, _) =>
        {
            if (_loading || _savedViewBox.SelectedItem is not SavedPlayFilter view) return;
            _filter = view.Filter?.Copy() ?? new PlayFilter();
            LoadFilterControls();
            ApplyFilter();
        };
        _savedViewBox.DisplayMemberPath = "Name";
        saved.Children.Add(_savedViewName);
        AddButton(saved, "Save view", (_, _) => SaveCurrentView());
        AddButton(saved, "Delete view", (_, _) => DeleteCurrentView());
        top.Children.Add(saved);
        var searchHost = new DockPanel { LastChildFill = true };
        searchHost.Children.Add(Label("SEARCH"));
        _searchBox.ToolTip = "Search thumbnails, play data, notes and drawing names";
        _searchBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { ApplyFilter(); e.Handled = true; } };
        _searchBox.TextChanged += (_, _) => { if (!_loading) ApplyFilter(); };
        searchHost.Children.Add(_searchBox);
        top.Children.Add(searchHost);
        Grid.SetRow(top, 0);
        grid.Children.Add(top);

        // Filter row
        var filterPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        var filterWrap = new WrapPanel();
        _playType.ItemsSource = new[] { "Any", "Other", "Run", "Pass", "Kick", "Penalty", "Turnover", "Timeout", "Review" };
        _playType.SelectedIndex = 0;
        _scoreSituation.ItemsSource = new[] { "Any", "Tied", "Close", "Home Leading", "Visitors Leading" };
        _scoreSituation.SelectedIndex = 0;
        _minRating.ItemsSource = new[] { "Any", "★1+", "★2+", "★3+", "★4+", "★5" };
        _minRating.SelectedIndex = 0;
        AddFilter(filterWrap, "TEAM", _team, "team");
        AddFilter(filterWrap, "OPPONENT", _opponent, "opponent");
        AddFilter(filterWrap, "PLAYER", _player, "player");
        AddFilter(filterWrap, "TYPE", _playType, "playtype");
        AddFilter(filterWrap, "RESULT", _result, "result");
        AddFilter(filterWrap, "DOWN", _down, "down");
        AddFilter(filterWrap, "MIN DIST", _minDistance, "mindist");
        AddFilter(filterWrap, "MAX DIST", _maxDistance, "maxdist");
        AddFilter(filterWrap, "ZONE", _fieldZone, "fieldzone");
        AddFilter(filterWrap, "HASH", _hash, "hash");
        AddFilter(filterWrap, "PERIOD", _period, "period");
        AddFilter(filterWrap, "SCORE", _scoreSituation, "score");
        AddFilter(filterWrap, "RATING", _minRating, "rating");
        AddFilter(filterWrap, "SOURCE", _tag, "tag");
        AddFilter(filterWrap, "FROM", _fromDate, "from");
        AddFilter(filterWrap, "TO", _toDate, "to");
        var toggles = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
        toggles.Children.Add(_matchAny);
        toggles.Children.Add(_hasClip);
        toggles.Children.Add(_hasDrawing);
        filterWrap.Children.Add(toggles);
        filterPanel.Children.Add(filterWrap);
        var filterButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        AddButton(filterButtons, "Apply filters", (_, _) => ApplyFilter());
        AddButton(filterButtons, "Clear filters", (_, _) => ClearFilters());
        _playFilterNote.FontSize = 10;
        _playFilterNote.Margin = new Thickness(10, 0, 0, 0);
        _playFilterNote.VerticalAlignment = VerticalAlignment.Center;
        _playFilterNote.Foreground = Brush("OperatorTextBrush", Color.FromRgb(160, 174, 190));
        filterButtons.Children.Add(_playFilterNote);
        filterPanel.Children.Add(filterButtons);
        Grid.SetRow(filterPanel, 1);
        grid.Children.Add(filterPanel);

        _playCount.FontSize = 11;
        _playCount.FontWeight = FontWeights.Bold;
        _playCount.Margin = new Thickness(2, 0, 0, 4);
        Grid.SetRow(_playCount, 2);
        grid.Children.Add(_playCount);

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(390) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _playList.DisplayMemberPath = "Summary";
        _playList.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            if (_playList.SelectedItem is PlayRecord play) LoadEditor(play);
        };
        var listBorder = new Border { Child = _playList, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(3) };
        listBorder.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        split.Children.Add(listBorder);
        split.Children.Add(new GridSplitter { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch, Width = 6, Background = Brush("OperatorBorderBrush", Color.FromRgb(45, 57, 72)) });
        Grid.SetColumn((UIElement)split.Children[1], 1);
        var editorScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(8, 0, 0, 0) };
        editorScroll.Content = BuildEditor();
        Grid.SetColumn(editorScroll, 2);
        split.Children.Add(editorScroll);
        Grid.SetRow(split, 3);
        grid.Children.Add(split);
        return grid;
    }

    UIElement BuildEditor()
    {
        var panel = new StackPanel();
        _editorHeading.Text = "Select a play, or press Log current play.";
        panel.Children.Add(_editorHeading);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var right = new StackPanel();
        _editPlayType.ItemsSource = Enum.GetNames<PlayType>();
        _editRating.ItemsSource = new[] { "★", "★★", "★★★", "★★★★", "★★★★★" };
        _editScoreSituation.ItemsSource = new[] { "", "Tied", "Close", "Home Leading", "Visitors Leading" };
        left.Children.Add(Field("Play type", _editPlayType));
        left.Children.Add(Field("Result", _editResult));
        left.Children.Add(Field("Yards", _editYards));
        left.Children.Add(_editSuccess);
        left.Children.Add(Field("Team", _editTeam));
        left.Children.Add(Field("Opponent", _editOpponent));
        left.Children.Add(Field("Player", _editPlayer));
        left.Children.Add(Field("Teammates (comma separated)", _editTeammates));
        left.Children.Add(Field("Formation / set", _editFormation));
        left.Children.Add(Field("Pressure", _editPressure));
        left.Children.Add(Field("Hash", _editHash));
        left.Children.Add(Field("Direction", _editDirection));
        left.Children.Add(Field("Field zone", _editFieldZone));
        left.Children.Add(Field("Score situation", _editScoreSituation));
        left.Children.Add(Field("Rating", _editRating));
        left.Children.Add(Field("Tags (comma separated)", _editTags));
        right.Children.Add(Field("Notes", _editNotes));
        _editNotes.AcceptsReturn = true;
        _editNotes.TextWrapping = TextWrapping.Wrap;
        _editNotes.Height = 70;
        right.Children.Add(Field("Clip path", _editClipPath));
        AddButton(right, "Browse clip…", (_, _) => BrowseClip());
        right.Children.Add(Field("Annotation set id", _editAnnotationSet));
        right.Children.Add(Field("Mark in (seconds back)", _editMarkIn));
        right.Children.Add(Field("Mark out (seconds back)", _editMarkOut));
        right.Children.Add(Field("Camera index", _editCamera));
        right.Children.Add(Field("Down", _editDown));
        right.Children.Add(Field("Distance", _editDistance));
        right.Children.Add(Field("Game clock (captured)", _editGameClock));
        right.Children.Add(Field("Period (captured)", _editPeriodLabel));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        _updatePlayButton.Content = "Update play";
        _updatePlayButton.MinHeight = 32;
        _updatePlayButton.Click += (_, _) => UpdateSelectedPlay();
        _deletePlayButton.Content = "Delete play";
        _deletePlayButton.MinHeight = 32;
        _deletePlayButton.Click += (_, _) => DeleteSelectedPlay();
        actions.Children.Add(_updatePlayButton);
        actions.Children.Add(_deletePlayButton);
        right.Children.Add(actions);
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        panel.Children.Add(grid);
        SetEditorEnabled(false);
        return panel;
    }

    void AddFilter(WrapPanel wrap, string label, Control control, string key)
    {
        wrap.Children.Add(Label(label));
        wrap.Children.Add(control);
        _filterControls[key] = control;
    }

    void LoadFilterControls()
    {
        _loading = true;
        try
        {
            _searchBox.Text = _filter.Text;
            _team.Text = _filter.Team;
            _opponent.Text = _filter.Opponent;
            _player.Text = _filter.Player;
            _playType.SelectedItem = string.IsNullOrWhiteSpace(_filter.PlayType) ? "Any" : Enum.TryParse<PlayType>(_filter.PlayType, true, out var kind) ? kind.ToString() : "Any";
            _result.Text = _filter.Result;
            _down.Text = _filter.Down > 0 ? _filter.Down.ToString(CultureInfo.InvariantCulture) : "";
            _minDistance.Text = _filter.MinDistance > 0 ? _filter.MinDistance.ToString(CultureInfo.InvariantCulture) : "";
            _maxDistance.Text = _filter.MaxDistance > 0 ? _filter.MaxDistance.ToString(CultureInfo.InvariantCulture) : "";
            _fieldZone.Text = _filter.FieldZone;
            _hash.Text = _filter.Hash;
            _period.Text = _filter.Period;
            _scoreSituation.SelectedItem = string.IsNullOrWhiteSpace(_filter.ScoreSituation) ? "Any" : _filter.ScoreSituation;
            _minRating.SelectedIndex = Math.Clamp(_filter.MinRating, 0, 5);
            _tag.Text = _filter.Tag;
            _fromDate.Text = _filter.FromDate;
            _toDate.Text = _filter.ToDate;
            _matchAny.IsChecked = _filter.MatchAny;
            _hasClip.IsChecked = _filter.HasClip;
            _hasDrawing.IsChecked = _filter.HasDrawing;
        }
        finally { _loading = false; }
    }

    PlayFilter ReadFilterControls()
    {
        return new PlayFilter
        {
            Text = _searchBox.Text.Trim(),
            Team = _team.Text.Trim(),
            Opponent = _opponent.Text.Trim(),
            Player = _player.Text.Trim(),
            PlayType = _playType.SelectedIndex > 0 ? _playType.SelectedItem as string ?? "" : "",
            Result = _result.Text.Trim(),
            Down = int.TryParse(_down.Text, out var down) ? down : 0,
            MinDistance = int.TryParse(_minDistance.Text, out var minDistance) ? minDistance : 0,
            MaxDistance = int.TryParse(_maxDistance.Text, out var maxDistance) ? maxDistance : 0,
            FieldZone = _fieldZone.Text.Trim(),
            Hash = _hash.Text.Trim(),
            Period = _period.Text.Trim(),
            ScoreSituation = _scoreSituation.SelectedIndex > 0 ? _scoreSituation.SelectedItem as string ?? "" : "",
            MinRating = _minRating.SelectedIndex,
            Tag = _tag.Text.Trim(),
            FromDate = _fromDate.Text.Trim(),
            ToDate = _toDate.Text.Trim(),
            MatchAny = _matchAny.IsChecked == true,
            HasClip = _hasClip.IsChecked == true,
            HasDrawing = _hasDrawing.IsChecked == true
        };
    }

    void ClearFilters()
    {
        _loading = true;
        try
        {
            _searchBox.Text = ""; _team.Text = ""; _opponent.Text = ""; _player.Text = ""; _playType.SelectedIndex = 0;
            _result.Text = ""; _down.Text = ""; _minDistance.Text = ""; _maxDistance.Text = ""; _fieldZone.Text = "";
            _hash.Text = ""; _period.Text = ""; _scoreSituation.SelectedIndex = 0; _minRating.SelectedIndex = 0;
            _tag.Text = ""; _fromDate.Text = ""; _toDate.Text = ""; _matchAny.IsChecked = false; _hasClip.IsChecked = false; _hasDrawing.IsChecked = false;
            _savedViewBox.SelectedItem = null;
        }
        finally { _loading = false; }
        _filter = new PlayFilter();
        _visible = [];
        ApplyFilter();
    }

    void ApplyFilter()
    {
        if (_refreshing) return;
        var previousSelection = (_playList.SelectedItem as PlayRecord)?.Id;
        _filter = ReadFilterControls();
        _filter.Normalize();
        var document = _hub.Document;
        var matches = document.Filter(_filter);
        if (matches.Count == 0 && _visible.Count > 0 && !_filter.IsEmpty)
        {
            // A filter that matches nothing keeps the previous result visible instead of reading as data loss.
            _playFilterNote.Text = $"No plays match {_filter.Describe()}. Showing the previous result.";
            _playCount.Text = $"{_visible.Count} play{(_visible.Count == 1 ? "" : "s")} shown · no match for the current filter";
            return;
        }
        _visible = matches;
        _lastResultNote = _filter.IsEmpty ? "All plays" : _filter.Describe();
        _playFilterNote.Text = _lastResultNote;
        _playCount.Text = $"{_visible.Count} play{(_visible.Count == 1 ? "" : "s")} · {_lastResultNote}";
        FillPlayList(previousSelection);
    }

    void FillPlayList(string? selectId = null)
    {
        _loading = true;
        try
        {
            _playList.Items.Clear();
            foreach (var play in _visible)
                _playList.Items.Add(play.Copy());
            if (selectId is not null)
            {
                var index = _playList.Items.Cast<PlayRecord>().ToList().FindIndex(play => string.Equals(play.Id, selectId, StringComparison.OrdinalIgnoreCase));
                if (index >= 0) _playList.SelectedIndex = index;
            }
        }
        finally { _loading = false; }
        if (_playList.SelectedItem is PlayRecord selected) LoadEditor(selected);
        else if (_visible.Count > 0) LoadEditor(_visible[0]);
        else ClearEditor();
    }

    void ClearEditor()
    {
        _selectedPlay = null;
        _editorHeading.Text = _visible.Count == 0 ? "No plays yet. Press Log current play (F9) or use the Replay Switch's Log Play button." : "Select a play.";
        SetEditorEnabled(false);
    }

    void LoadEditor(PlayRecord play)
    {
        _selectedPlay = play.Copy();
        _loading = true;
        try
        {
            _editorHeading.Text = $"{play.Label} · {play.TitleLine}" + (play.CreatedAt == default ? "" : $" · logged {play.CreatedAt.LocalDateTime:HH:mm:ss}");
            _editPlayType.SelectedItem = play.PlayType.ToString();
            _editResult.Text = play.Result;
            _editYards.Text = play.Yards.ToString(CultureInfo.InvariantCulture);
            _editSuccess.IsChecked = play.Success;
            _editTeam.Text = play.Team;
            _editOpponent.Text = play.Opponent;
            _editPlayer.Text = play.PlayerName;
            _editTeammates.Text = string.Join(", ", play.Teammates);
            _editFormation.Text = play.Formation;
            _editPressure.Text = play.Pressure;
            _editHash.Text = play.Hash;
            _editDirection.Text = play.Direction;
            _editFieldZone.Text = play.FieldZone;
            _editScoreSituation.Text = play.ScoreSituation;
            _editScoreSituation.SelectedItem = play.ScoreSituation;
            _editRating.SelectedIndex = Math.Clamp(play.Rating, 1, 5) - 1;
            _editTags.Text = string.Join(", ", play.Tags);
            _editNotes.Text = play.Notes;
            _editClipPath.Text = play.ClipPath;
            _editAnnotationSet.Text = play.AnnotationSetId;
            _editMarkIn.Text = play.MarkInBack.ToString("0.##", CultureInfo.InvariantCulture);
            _editMarkOut.Text = play.MarkOutBack.ToString("0.##", CultureInfo.InvariantCulture);
            _editCamera.Text = play.CameraIndex >= 0 ? play.CameraIndex.ToString(CultureInfo.InvariantCulture) : "";
            _editDown.Text = play.Down > 0 ? play.Down.ToString(CultureInfo.InvariantCulture) : "";
            _editDistance.Text = play.Distance > 0 ? play.Distance.ToString(CultureInfo.InvariantCulture) : "";
            _editGameClock.Text = play.GameClock;
            _editPeriodLabel.Text = play.PeriodLabel;
        }
        finally { _loading = false; }
        SetEditorEnabled(true);
    }

    void SetEditorEnabled(bool enabled)
    {
        foreach (var control in new Control[] { _editPlayType, _editResult, _editYards, _editSuccess, _editTeam, _editOpponent,
            _editPlayer, _editTeammates, _editFormation, _editPressure, _editHash, _editDirection, _editFieldZone,
            _editScoreSituation, _editRating, _editTags, _editNotes, _editClipPath, _editAnnotationSet, _editMarkIn,
            _editMarkOut, _editCamera, _editDown, _editDistance })
            control.IsEnabled = enabled;
        _updatePlayButton.IsEnabled = enabled;
        _deletePlayButton.IsEnabled = enabled;
    }

    void BrowseClip()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose the play's clip",
            Filter = "Video or audio (*.mp4;*.avi;*.mov;*.mkv;*.wmv;*.mp3;*.wav)|*.mp4;*.avi;*.mov;*.mkv;*.wmv;*.mp3;*.wav|All files (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) == true) _editClipPath.Text = dialog.FileName;
    }

    void LogCurrentPlay()
    {
        try
        {
            var play = _hub.LogCurrent();
            SetStatus($"PLAY LOGGED · {play.Label} · {play.TitleLine}");
            _visible = _hub.Document.Filter(_filter);
            FillPlayList(play.Id);
            _playCount.Text = $"{_visible.Count} play{(_visible.Count == 1 ? "" : "s")} · {_lastResultNote}";
        }
        catch (Exception ex)
        {
            SetStatus("PLAY NOT LOGGED · " + ex.Message);
        }
    }

    void UpdateSelectedPlay()
    {
        if (_selectedPlay is null) return;
        try
        {
            var copy = _selectedPlay.Copy();
            copy.PlayType = Enum.TryParse<PlayType>(_editPlayType.SelectedItem as string, true, out var kind) ? kind : copy.PlayType;
            copy.Result = _editResult.Text.Trim();
            copy.Yards = int.TryParse(_editYards.Text, out var yards) ? yards : 0;
            copy.Success = _editSuccess.IsChecked == true;
            copy.Team = _editTeam.Text.Trim();
            copy.Opponent = _editOpponent.Text.Trim();
            copy.PlayerName = _editPlayer.Text.Trim();
            copy.Teammates = _editTeammates.Text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            copy.Formation = _editFormation.Text.Trim();
            copy.Pressure = _editPressure.Text.Trim();
            copy.Hash = _editHash.Text.Trim();
            copy.Direction = _editDirection.Text.Trim();
            copy.FieldZone = _editFieldZone.Text.Trim();
            copy.ScoreSituation = _editScoreSituation.Text.Trim();
            copy.Rating = Math.Clamp(_editRating.SelectedIndex + 1, 1, 5);
            copy.Tags = _editTags.Text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            copy.Notes = _editNotes.Text.Trim();
            copy.ClipPath = _editClipPath.Text.Trim();
            copy.AnnotationSetId = _editAnnotationSet.Text.Trim();
            copy.MarkInBack = double.TryParse(_editMarkIn.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var markIn) ? markIn : copy.MarkInBack;
            copy.MarkOutBack = double.TryParse(_editMarkOut.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var markOut) ? markOut : copy.MarkOutBack;
            copy.CameraIndex = int.TryParse(_editCamera.Text, out var camera) ? camera : -1;
            copy.Down = int.TryParse(_editDown.Text, out var down) ? down : 0;
            copy.Distance = int.TryParse(_editDistance.Text, out var distance) ? distance : 0;
            var updated = _hub.UpdatePlay(copy);
            if (updated is null)
            {
                SetStatus("PLAY NOT UPDATED · it is no longer in the log.");
                RefreshAll(null);
                return;
            }
            _selectedPlay = updated;
            SetStatus($"PLAY UPDATED · {updated.Label} · clip, drawings and cutup place kept");
            RefreshAfterPlayChange(updated.Id);
        }
        catch (Exception ex) { SetStatus("PLAY NOT UPDATED · " + ex.Message); }
    }

    void DeleteSelectedPlay()
    {
        if (_selectedPlay is null) return;
        var answer = MessageBox.Show(this,
            $"Delete play {_selectedPlay.Label} ({_selectedPlay.TitleLine}) from the log and from every cutup?\n\nThe clip in the media library and its drawing stay on disk.",
            "Delete play", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;
        var id = _selectedPlay.Id;
        var label = _selectedPlay.Label;
        if (_hub.DeletePlay(id))
        {
            _selectedPlay = null;
            SetStatus($"PLAY DELETED · {label} · shared clip kept");
            RefreshAfterPlayChange(null);
        }
    }

    void RefreshAfterPlayChange(string? selectId)
    {
        var matches = _hub.Document.Filter(_filter);
        if (matches.Count == 0 && _visible.Count > 0 && !_filter.IsEmpty)
        {
            _playFilterNote.Text = $"No plays match {_filter.Describe()}. Showing the previous result.";
            RefreshViewsAndCutups();
            return;
        }
        _visible = matches;
        _lastResultNote = _filter.IsEmpty ? "All plays" : _filter.Describe();
        _playCount.Text = $"{_visible.Count} play{(_visible.Count == 1 ? "" : "s")} · {_lastResultNote}";
        FillPlayList(selectId);
        RefreshViewsAndCutups();
    }

    void SaveCurrentView()
    {
        var name = _savedViewName.Text.Trim();
        if (name.Length == 0)
        {
            SetStatus("VIEW NOT SAVED · type a name for the saved view first.");
            return;
        }
        _filter = ReadFilterControls();
        _filter.Normalize();
        var view = _hub.Document.Views.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? new SavedPlayFilter();
        view.Name = name;
        view.Filter = _filter.Copy();
        view.CreatedBy = Environment.UserName;
        _hub.Document.SaveView(view);
        _hub.Save();
        ReviewAuditWiring.AuditAction("Saved view saved", $"{name} · {_filter.Describe()}");
        _savedViewName.Text = "";
        RefreshSavedViews(view.Id);
        SetStatus($"VIEW SAVED · {name} · {_filter.Describe()}");
    }

    void DeleteCurrentView()
    {
        if (_savedViewBox.SelectedItem is not SavedPlayFilter view)
        {
            SetStatus("No saved view chosen to delete.");
            return;
        }
        _hub.Document.DeleteView(view.Id);
        _hub.Save();
        ReviewAuditWiring.AuditDelete($"Saved view {view.Name}");
        RefreshSavedViews(null);
        SetStatus($"VIEW DELETED · {view.Name}");
    }

    void RefreshSavedViews(string? selectId)
    {
        _loading = true;
        try
        {
            var views = _hub.Document.Views.Select(view => view.Copy()).ToList();
            _savedViewBox.ItemsSource = views;
            _savedViewBox.SelectedItem = selectId is null ? null : views.FirstOrDefault(view => view.Id == selectId);
        }
        finally { _loading = false; }
    }

    // ---------- cutups tab ----------

    UIElement BuildCutupsTab()
    {
        var grid = new Grid { Margin = new Thickness(10) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new WrapPanel();
        top.Children.Add(Label("CUTUP"));
        _cutupBox.ItemsSource = new List<Cutup>();
        _cutupBox.DisplayMemberPath = "Name";
        _cutupBox.SelectionChanged += (_, _) =>
        {
            if (_cutupLoading || _cutupBox.SelectedItem is not Cutup cutup) return;
            _currentCutup = cutup.Copy();
            LoadCutup();
        };
        top.Children.Add(_cutupBox);
        AddButton(top, "New cutup", (_, _) => NewCutup());
        top.Children.Add(Label("NAME"));
        top.Children.Add(_cutupName);
        AddButton(top, "Save name", (_, _) => RenameCutup());
        AddButton(top, "Delete cutup", (_, _) => DeleteCutup());
        Grid.SetRow(top, 0);
        grid.Children.Add(top);

        var recipeRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        recipeRow.Children.Add(_useRecipe);
        AddButton(recipeRow, "Copy current filter to recipe", (_, _) => CopyFilterToRecipe());
        AddButton(recipeRow, "Rebuild from recipe", (_, _) => RebuildCutup());
        recipeRow.Children.Add(Label("TRANSITION"));
        _transitionBox.ItemsSource = new[] { "Cut", "Fade", "Slide", "Zoom" };
        recipeRow.Children.Add(_transitionBox);
        recipeRow.Children.Add(Label("SECONDS"));
        recipeRow.Children.Add(_transitionSeconds);
        AddButton(recipeRow, "Apply transition", (_, _) => ApplyCutupTransition());
        Grid.SetRow(recipeRow, 1);
        grid.Children.Add(recipeRow);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(420) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _cutupEntries.SelectionChanged += (_, _) =>
        {
            if (_cutupLoading || _currentCutup is null) return;
            var index = _cutupEntries.SelectedIndex;
            if (index < 0 || index >= _currentCutup.Entries.Count) return;
            var entry = _currentCutup.Entries[index];
            _trimStart.Text = entry.Kind == CutupItemKind.Play
                ? entry.TrimStartSeconds.ToString("0.##", CultureInfo.InvariantCulture) : "";
            _trimEnd.Text = entry.Kind == CutupItemKind.Play
                ? entry.TrimEndSeconds.ToString("0.##", CultureInfo.InvariantCulture) : "";
        };
        var entriesBorder = new Border { Child = _cutupEntries, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(3) };
        entriesBorder.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        body.Children.Add(entriesBorder);
        body.Children.Add(new GridSplitter { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch, Width = 6, Background = Brush("OperatorBorderBrush", Color.FromRgb(45, 57, 72)) });
        Grid.SetColumn((UIElement)body.Children[1], 1);
        var side = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(8, 0, 0, 0) };
        var sidePanel = new StackPanel();
        sidePanel.Children.Add(_cutupSummary);
        var entryButtons = new WrapPanel();
        AddButton(entryButtons, "Add selected play", (_, _) => AddSelectedPlayToCutup());
        AddButton(entryButtons, "Add filtered plays", (_, _) => AddFilteredPlaysToCutup());
        AddButton(entryButtons, "Add title card", (_, _) => AddCutupCard(false));
        AddButton(entryButtons, "Add section break", (_, _) => AddCutupCard(true));
        AddButton(entryButtons, "↑ Move up", (_, _) => MoveCutupEntry(-1));
        AddButton(entryButtons, "↓ Move down", (_, _) => MoveCutupEntry(1));
        AddButton(entryButtons, "Remove entry", (_, _) => RemoveCutupEntry());
        sidePanel.Children.Add(entryButtons);
        sidePanel.Children.Add(Field("Title card title", _cutupTitle));
        sidePanel.Children.Add(Field("Title card body / section break text", _cutupBody));
        var trimRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        trimRow.Children.Add(Label("TRIM START"));
        trimRow.Children.Add(_trimStart);
        trimRow.Children.Add(Label("TRIM END"));
        trimRow.Children.Add(_trimEnd);
        AddButton(trimRow, "Apply trim to selected", (_, _) => ApplyTrim());
        sidePanel.Children.Add(trimRow);
        var publishRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        StyleButton(_publishVideo, "Publish video…");
        StyleButton(_publishAnnotated, "Publish annotated video…");
        StyleButton(_publishPack, "Publish review pack…");
        _publishVideo.Click += (_, _) => PublishCutup(PublishKind.Video);
        _publishAnnotated.Click += (_, _) => PublishCutup(PublishKind.AnnotatedVideo);
        _publishPack.Click += (_, _) => PublishCutup(PublishKind.ReviewPack);
        publishRow.Children.Add(_publishVideo);
        publishRow.Children.Add(_publishAnnotated);
        publishRow.Children.Add(_publishPack);
        sidePanel.Children.Add(publishRow);
        sidePanel.Children.Add(_cutupStatus);
        var archiveRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 4) };
        archiveRow.Children.Add(Label("PUBLISHED ARCHIVE"));
        _archiveBox.DisplayMemberPath = "Label";
        _archiveBox.ToolTip = "Pick a published cutup whose recipe and clips were saved for re-export";
        archiveRow.Children.Add(_archiveBox);
        StyleButton(_reexportVideo, "Re-export video…");
        StyleButton(_reexportPack, "Re-export pack…");
        _reexportVideo.Click += (_, _) => ReexportArchived(PublishKind.Video);
        _reexportPack.Click += (_, _) => ReexportArchived(PublishKind.ReviewPack);
        archiveRow.Children.Add(_reexportVideo);
        archiveRow.Children.Add(_reexportPack);
        sidePanel.Children.Add(archiveRow);
        sidePanel.Children.Add(_archiveStatus);
        sidePanel.Children.Add(new TextBlock
        {
            Text = "Publishing checks every play's clip first. A missing clip or an empty trim refuses and names the play, so no short file is written. A published cutup is archived with its recipe so it can be re-exported later even after the source game is archived.",
            FontSize = 10,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush("OperatorTextBrush", Color.FromRgb(147, 160, 178)),
            Margin = new Thickness(0, 6, 0, 0)
        });
        side.Content = sidePanel;
        Grid.SetColumn(side, 2);
        body.Children.Add(side);
        Grid.SetRow(body, 2);
        grid.Children.Add(body);

        var timing = new TextBlock
        {
            FontSize = 10,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush("OperatorTextBrush", Color.FromRgb(147, 160, 178))
        };
        Grid.SetRow(timing, 3);
        grid.Children.Add(timing);
        return grid;
    }

    void RefreshCutups(string? selectId = null)
    {
        RefreshArchive();
        _cutupLoading = true;
        try
        {
            var cutups = _hub.Document.Cutups.Select(cutup => cutup.Copy()).ToList();
            _cutupBox.ItemsSource = cutups;
            var chosen = selectId is null ? _currentCutup?.Id : selectId;
            _cutupBox.SelectedItem = cutups.FirstOrDefault(cutup => string.Equals(cutup.Id, chosen, StringComparison.OrdinalIgnoreCase))
                ?? cutups.FirstOrDefault();
            _currentCutup = (_cutupBox.SelectedItem as Cutup)?.Copy();
            LoadCutup();
        }
        finally { _cutupLoading = false; }
    }

    void RefreshArchive(string? selectId = null)
    {
        if (_archiveLoading) return;
        _archiveLoading = true;
        try
        {
            var previous = selectId ?? (_archiveBox.SelectedItem as ArchiveChoice)?.Archived.CutupId;
            var archived = ReviewAuditWiring.ArchivedCutups()
                .Where(cutup => !string.IsNullOrWhiteSpace(cutup.RecipeJson))
                .Select(cutup => new ArchiveChoice(cutup))
                .ToList();
            _archiveBox.ItemsSource = archived;
            _archiveBox.SelectedItem = archived.FirstOrDefault(choice =>
                string.Equals(choice.Archived.CutupId, previous, StringComparison.OrdinalIgnoreCase))
                ?? archived.FirstOrDefault();
            _archiveStatus.Text = archived.Count == 0
                ? "No published cutups are archived yet. Publishing a cutup saves its recipe and clip list for later re-export."
                : "Re-export uses the saved recipe and archived clips, even when the source game is closed or archived.";
        }
        finally { _archiveLoading = false; }
    }

    async void ReexportArchived(PublishKind kind)
    {
        if (_publishing) return;
        if (_archiveBox.SelectedItem is not ArchiveChoice choice)
        {
            _archiveStatus.Text = "Choose an archived cutup first. Publish a cutup once to archive its recipe.";
            SetStatus("RE-EXPORT · no archived cutup chosen");
            return;
        }
        var archived = choice.Archived;
        if (!CutupPublisher.CanReexport(archived, out var reason))
        {
            _archiveStatus.Text = reason;
            SetStatus("RE-EXPORT REFUSED · " + reason);
            return;
        }
        var pack = kind == PublishKind.ReviewPack;
        var dialog = new SaveFileDialog
        {
            Title = pack ? "Re-export archived review pack" : "Re-export archived cutup video",
            Filter = pack ? "Review pack (*.zip)|*.zip" : "Video (*.mp4)|*.mp4",
            DefaultExt = pack ? ".zip" : ".mp4",
            FileName = SafeName(archived.Name) + (pack ? "-review-pack.zip" : ".mp4")
        };
        if (dialog.ShowDialog(this) != true) return;
        _publishing = true;
        SetPublishEnabled(false);
        _cutupStatus.Text = "Re-exporting " + archived.Name + "…";
        _archiveStatus.Text = "Re-exporting " + archived.Name + "…";
        SetStatus("RE-EXPORTING · " + archived.Name);
        try
        {
            var outcome = await CutupPublisher.ReexportAsync(archived, kind, dialog.FileName,
                message => Dispatcher.BeginInvoke(new Action(() =>
                {
                    _archiveStatus.Text = message;
                    _cutupStatus.Text = message;
                })), Environment.UserName);
            _archiveStatus.Text = outcome.Message;
            _cutupStatus.Text = outcome.Message;
            SetStatus(outcome.Message);
            if (outcome.Success)
            {
                RefreshReports();
                RefreshArchive(archived.CutupId);
            }
        }
        catch (Exception ex)
        {
            var message = "Re-export failed: " + ex.Message;
            _archiveStatus.Text = message;
            _cutupStatus.Text = message;
            SetStatus("RE-EXPORT FAILED · " + ex.Message);
        }
        finally
        {
            _publishing = false;
            SetPublishEnabled(_currentCutup is { PlayCount: > 0 });
        }
    }

    void LoadCutup()
    {
        _cutupLoading = true;
        try
        {
            _cutupEntries.Items.Clear();
            if (_currentCutup is null)
            {
                _cutupName.Text = "";
                _useRecipe.IsChecked = false;
                _cutupSummary.Text = "No cutups yet. Press New cutup, then add plays or a filter recipe.";
                SetPublishEnabled(false);
                return;
            }
            _cutupName.Text = _currentCutup.Name;
            _useRecipe.IsChecked = _currentCutup.UseRecipe;
            _transitionBox.SelectedItem = _currentCutup.Transition;
            if (_transitionBox.SelectedIndex < 0) _transitionBox.SelectedIndex = 0;
            _transitionSeconds.Text = _currentCutup.TransitionSeconds.ToString("0.##", CultureInfo.InvariantCulture);
            RepairCutupEntries();
            foreach (var entry in _currentCutup.Entries)
                _cutupEntries.Items.Add(DescribeEntry(entry));
            UpdateCutupSummary();
            SetPublishEnabled(_currentCutup.PlayCount > 0 && !_publishing);
        }
        finally { _cutupLoading = false; }
    }

    void RepairCutupEntries()
    {
        if (_currentCutup is null) return;
        _currentCutup.Normalize();
    }

    string DescribeEntry(CutupEntry entry)
    {
        if (entry.Kind == CutupItemKind.TitleCard)
            return $"TITLE CARD · {(entry.Title.Length == 0 ? "(no title)" : entry.Title)}" + (entry.Body.Length == 0 ? "" : $" · {entry.Body}");
        if (entry.Kind == CutupItemKind.SectionBreak)
            return $"— SECTION BREAK — {(entry.Body.Length == 0 ? entry.Title : entry.Body)}";
        var play = _hub.Document.FindPlay(entry.PlayId);
        if (play is null) return $"MISSING PLAY · {entry.PlayId}";
        var trim = entry.TrimStartSeconds > 0 || entry.TrimEndSeconds > 0
            ? $" · trim {entry.TrimStartSeconds:0.##}s / -{entry.TrimEndSeconds:0.##}s" : "";
        return $"{play.Label} · {play.TitleLine}{trim}" + (play.HasClip ? "" : " · NO CLIP");
    }

    void UpdateCutupSummary()
    {
        if (_currentCutup is null)
        {
            _cutupSummary.Text = "";
            return;
        }
        var document = _hub.Document;
        var resolved = document.ResolveCutup(_currentCutup, out var missing);
        double length = 0;
        foreach (var entry in _currentCutup.Entries)
        {
            if (entry.Kind == CutupItemKind.TitleCard) length += 2.5;
            else if (entry.Kind == CutupItemKind.SectionBreak) length += 1.2;
            else if (entry.PlayId.Length > 0)
            {
                var play = document.FindPlay(entry.PlayId);
                if (play is null) continue;
                var own = play.Duration > 0 ? play.Duration : 0;
                if (play.HasRange) length += Math.Max(0, own - entry.TrimStartSeconds - entry.TrimEndSeconds);
            }
        }
        var angles = resolved.Select(play => play.CameraIndex).Where(index => index >= 0).Distinct().OrderBy(index => index)
            .Select(index => $"Camera {index + 1}").ToList();
        var count = _currentCutup.PlayCount;
        _cutupSummary.Text = $"{_currentCutup.ItemCount} item{(_currentCutup.ItemCount == 1 ? "" : "s")} · {count} play{(count == 1 ? "" : "s")} · about {length:0.0}s"
            + (angles.Count > 0 ? $" · angles: {string.Join(", ", angles)}" : " · angles: set on each play")
            + (missing.Count > 0 ? $" · MISSING {missing.Count} play(s): {string.Join(", ", missing)}" : "")
            + (_currentCutup.UseRecipe ? $" · recipe: {_currentCutup.Recipe.Describe()}" : " · manual cutup");
    }

    void SaveCurrentCutup()
    {
        if (_currentCutup is null) return;
        _currentCutup.Name = string.IsNullOrWhiteSpace(_cutupName.Text) ? "Cutup" : _cutupName.Text.Trim();
        _currentCutup.Transition = _transitionBox.SelectedItem as string ?? "Cut";
        _currentCutup.TransitionSeconds = double.TryParse(_transitionSeconds.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var seconds)
            ? Math.Clamp(seconds, 0, 5) : _currentCutup.TransitionSeconds;
        _currentCutup.UseRecipe = _useRecipe.IsChecked == true;
        _hub.Document.SaveCutup(_currentCutup.Copy());
        _hub.Save();
        RefreshCutups(_currentCutup.Id);
    }

    void NewCutup()
    {
        var cutup = new Cutup
        {
            Name = $"Cutup {_hub.Document.Cutups.Count + 1}",
            Transition = "Cut",
            TransitionSeconds = 0.45
        };
        _hub.Document.SaveCutup(cutup);
        _hub.Save();
        _currentCutup = cutup.Copy();
        RefreshCutups(cutup.Id);
        SetStatus($"CUTUP CREATED · {cutup.Name}");
    }

    void RenameCutup()
    {
        if (_currentCutup is null) { SetStatus("No cutup selected."); return; }
        SaveCurrentCutup();
        SetStatus($"CUTUP SAVED · {_currentCutup.Name}");
    }

    void DeleteCutup()
    {
        if (_currentCutup is null) { SetStatus("No cutup selected."); return; }
        var answer = MessageBox.Show(this, $"Delete cutup \"{_currentCutup.Name}\"?\n\nPlays, clips and publish history are kept.",
            "Delete cutup", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;
        var name = _currentCutup.Name;
        _hub.Document.DeleteCutup(_currentCutup.Id);
        _hub.Save();
        ReviewAuditWiring.AuditDelete($"Cutup {name}");
        _currentCutup = null;
        RefreshCutups();
        SetStatus($"CUTUP DELETED · {name}");
    }

    void CopyFilterToRecipe()
    {
        if (_currentCutup is null) { SetStatus("Create or choose a cutup first."); return; }
        _filter = ReadFilterControls();
        _filter.Normalize();
        _currentCutup.Recipe = _filter.Copy();
        _currentCutup.UseRecipe = true;
        _useRecipe.IsChecked = true;
        SaveCurrentCutup();
        _cutupStatus.Text = $"Recipe saved: {_filter.Describe()}";
        SetStatus($"CUTUP RECIPE · {_filter.Describe()}");
    }

    void RebuildCutup()
    {
        if (_currentCutup is null) { SetStatus("Create or choose a cutup first."); return; }
        SaveCurrentCutup();
        var live = _hub.Document.Cutups.FirstOrDefault(cutup => cutup.Id == _currentCutup.Id);
        if (live is null) return;
        live.UseRecipe = _useRecipe.IsChecked == true;
        live.Recipe = _currentCutup.Recipe.Copy();
        _hub.Document.RebuildCutup(live);
        _hub.Save();
        _currentCutup = live.Copy();
        RefreshCutups(live.Id);
        var missing = _hub.Document.ResolveCutup(live, out var gone).Count;
        _cutupStatus.Text = live.UseRecipe
            ? $"Rebuilt from recipe · {live.PlayCount} play{(live.PlayCount == 1 ? "" : "s")} match" + (gone.Count > 0 ? $" · {gone.Count} missing" : "")
            : "Recipe mode is off. Tick Recipe-driven first.";
        SetStatus("CUTUP REBUILT · " + live.Name);
    }

    void ApplyCutupTransition()
    {
        if (_currentCutup is null) return;
        SaveCurrentCutup();
        SetStatus("CUTUP TRANSITION · saved");
    }

    void AddSelectedPlayToCutup()
    {
        if (_currentCutup is null) { SetStatus("Create or choose a cutup first."); return; }
        var play = (_playList.SelectedItem as PlayRecord) ?? _selectedPlay;
        if (play is null) { SetStatus("Select a play on the Plays tab first."); return; }
        _currentCutup.Entries.Add(new CutupEntry { Kind = CutupItemKind.Play, PlayId = play.Id });
        SaveCurrentCutup();
        SetStatus($"CUTUP · added {play.Label}");
    }

    void AddFilteredPlaysToCutup()
    {
        if (_currentCutup is null) { SetStatus("Create or choose a cutup first."); return; }
        _filter = ReadFilterControls();
        _filter.Normalize();
        var matches = _hub.Document.Filter(_filter);
        if (matches.Count == 0) { SetStatus("CUTUP · no plays match the current filter."); return; }
        var added = 0;
        foreach (var play in matches)
        {
            if (_currentCutup.Entries.Any(entry => entry.Kind == CutupItemKind.Play && string.Equals(entry.PlayId, play.Id, StringComparison.OrdinalIgnoreCase)))
                continue;
            _currentCutup.Entries.Add(new CutupEntry { Kind = CutupItemKind.Play, PlayId = play.Id });
            added++;
        }
        SaveCurrentCutup();
        SetStatus($"CUTUP · added {added} filtered play{(added == 1 ? "" : "s")}");
    }

    void AddCutupCard(bool section)
    {
        if (_currentCutup is null) { SetStatus("Create or choose a cutup first."); return; }
        var title = _cutupTitle.Text.Trim();
        var body = _cutupBody.Text.Trim();
        if (title.Length == 0 && body.Length == 0)
        {
            _cutupStatus.Text = section ? "Type the section break text first." : "Type the title card title first.";
            return;
        }
        _currentCutup.Entries.Add(new CutupEntry
        {
            Kind = section ? CutupItemKind.SectionBreak : CutupItemKind.TitleCard,
            Title = title,
            Body = body
        });
        SaveCurrentCutup();
        _cutupTitle.Text = "";
        _cutupBody.Text = "";
        SetStatus(section ? "CUTUP · section break added" : "CUTUP · title card added");
    }

    void MoveCutupEntry(int delta)
    {
        if (_currentCutup is null || _cutupEntries.SelectedIndex < 0) return;
        var index = _cutupEntries.SelectedIndex;
        var next = index + delta;
        if (next < 0 || next >= _currentCutup.Entries.Count) return;
        (_currentCutup.Entries[index], _currentCutup.Entries[next]) = (_currentCutup.Entries[next], _currentCutup.Entries[index]);
        SaveCurrentCutup();
        _cutupEntries.SelectedIndex = next;
        SetStatus("CUTUP · order updated");
    }

    void RemoveCutupEntry()
    {
        if (_currentCutup is null || _cutupEntries.SelectedIndex < 0) return;
        var index = _cutupEntries.SelectedIndex;
        var removed = _currentCutup.Entries[index];
        _currentCutup.Entries.RemoveAt(index);
        SaveCurrentCutup();
        ReviewAuditWiring.AuditAction("Cutup entry removed", $"{_currentCutup.Name} · {DescribeEntry(removed)}");
        if (_cutupEntries.Items.Count > 0) _cutupEntries.SelectedIndex = Math.Min(index, _cutupEntries.Items.Count - 1);
        SetStatus("CUTUP · entry removed");
    }

    void ApplyTrim()
    {
        if (_currentCutup is null || _cutupEntries.SelectedIndex < 0) { SetStatus("Select a cutup entry to trim."); return; }
        var entry = _currentCutup.Entries[_cutupEntries.SelectedIndex];
        if (entry.Kind != CutupItemKind.Play) { SetStatus("Trim applies to play entries only."); return; }
        entry.TrimStartSeconds = double.TryParse(_trimStart.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var start) ? Math.Max(0, start) : 0;
        entry.TrimEndSeconds = double.TryParse(_trimEnd.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var end) ? Math.Max(0, end) : 0;
        SaveCurrentCutup();
        SetStatus($"CUTUP · trim {entry.TrimStartSeconds:0.##}s / -{entry.TrimEndSeconds:0.##}s");
    }

    void SetPublishEnabled(bool enabled)
    {
        _publishVideo.IsEnabled = enabled;
        _publishAnnotated.IsEnabled = enabled;
        _publishPack.IsEnabled = enabled;
    }

    async void PublishCutup(PublishKind kind)
    {
        if (_publishing) return;
        if (_currentCutup is null) { SetStatus("Create or choose a cutup first."); return; }
        SaveCurrentCutup();
        var live = _hub.Document.Cutups.FirstOrDefault(cutup => cutup.Id == _currentCutup.Id)?.Copy();
        if (live is null) return;
        var dialog = new SaveFileDialog
        {
            Title = kind switch
            {
                PublishKind.ReviewPack => "Publish review pack",
                PublishKind.AnnotatedVideo => "Publish annotated cutup video",
                _ => "Publish cutup video"
            },
            Filter = kind == PublishKind.ReviewPack ? "Review pack (*.zip)|*.zip" : "Video (*.mp4)|*.mp4",
            DefaultExt = kind == PublishKind.ReviewPack ? ".zip" : ".mp4",
            FileName = SafeName(live.Name) + (kind == PublishKind.ReviewPack ? "-review-pack.zip" : kind == PublishKind.AnnotatedVideo ? "-annotated.mp4" : ".mp4")
        };
        if (dialog.ShowDialog(this) != true) return;
        _publishing = true;
        SetPublishEnabled(false);
        _cutupStatus.Text = "Publishing…";
        SetStatus("PUBLISHING · " + live.Name);
        try
        {
            var outcome = await CutupPublisher.PublishAsync(_hub.Document, live, kind, dialog.FileName,
                Environment.UserName, message => Dispatcher.BeginInvoke(new Action(() => _cutupStatus.Text = message)));
            _cutupStatus.Text = outcome.Message;
            SetStatus(outcome.Message);
            if (outcome.Success)
            {
                RefreshReports();
                RefreshCutups(live.Id);
            }
        }
        catch (Exception ex)
        {
            _cutupStatus.Text = "Publish failed: " + ex.Message;
            SetStatus("PUBLISH FAILED · " + ex.Message);
        }
        finally
        {
            _publishing = false;
            SetPublishEnabled(_currentCutup is { PlayCount: > 0 });
        }
    }

    // ---------- reports tab ----------

    UIElement BuildReportsTab()
    {
        var grid = new Grid { Margin = new Thickness(10) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var actions = new WrapPanel();
        AddButton(actions, "Analyst report (current filter)", (_, _) => BuildAnalystReport());
        AddButton(actions, "Game report", (_, _) => BuildGameReport());
        actions.Children.Add(Label("OPPONENT"));
        actions.Children.Add(_reportOpponent);
        AddButton(actions, "Pre-game sheet", (_, _) => BuildPreGameSheet());
        AddButton(actions, "Save HTML…", (_, _) => SaveReport());
        AddButton(actions, "Open in browser", (_, _) => OpenReport());
        Grid.SetRow(actions, 0);
        grid.Children.Add(actions);

        _reportBrowser.Margin = new Thickness(0, 6, 0, 6);
        Grid.SetRow(_reportBrowser, 1);
        grid.Children.Add(_reportBrowser);
        _reportPlaceholder.Margin = new Thickness(0, 6, 0, 6);
        _reportPlaceholder.CornerRadius = new CornerRadius(6);
        _reportPlaceholder.BorderThickness = new Thickness(1);
        _reportPlaceholder.SetResourceReference(Border.BackgroundProperty, "OperatorInputBrush");
        _reportPlaceholder.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        var placeholderText = new TextBlock
        {
            Text = "Build a game report, an analyst report (current filter) or a pre-game sheet to preview it here.",
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(20)
        };
        placeholderText.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        _reportPlaceholder.Child = placeholderText;
        Grid.SetRow(_reportPlaceholder, 1);
        grid.Children.Add(_reportPlaceholder);

        var historyPanel = new StackPanel();
        historyPanel.Children.Add(new TextBlock { Text = "PUBLISH HISTORY", FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 4, 0, 3) });
        _publishHistory.Height = 130;
        historyPanel.Children.Add(_publishHistory);
        historyPanel.Children.Add(_reportStatus);
        Grid.SetRow(historyPanel, 2);
        grid.Children.Add(historyPanel);
        return grid;
    }

    void BuildAnalystReport()
    {
        _filter = ReadFilterControls();
        _filter.Normalize();
        _reportHtml = AnalystReport.Build(_hub.Document, _filter);
        _reportTitle = "Analyst report";
        ShowReportPreview();
        _reportStatus.Text = $"Analyst report built · filter: {_filter.Describe()}";
        SetStatus("REPORT BUILT · Analyst report");
    }

    /// <summary>Builds the full game report for the live game, including calculated stats,
    /// drives, scoring, play-by-play and roster calculations.</summary>
    void BuildGameReport()
    {
        var state = _hub.Engine.State;
        IReadOnlyList<Roster> rosters;
        try { rosters = RosterStore.Book.Rosters; }
        catch { rosters = []; }
        _reportHtml = GameReport.Build(state, rosters);
        _reportTitle = "Game report";
        ShowReportPreview();
        _reportStatus.Text = $"Game report built · {state.HomeTeam} {state.HomeScore} — {state.AwayScore} {state.AwayTeam}";
        SetStatus("REPORT BUILT · Game report");
    }

    void BuildPreGameSheet()
    {
        var opponent = _reportOpponent.Text.Trim();
        if (opponent.Length == 0)
        {
            _reportStatus.Text = "Type the opponent name first.";
            return;
        }
        _filter = ReadFilterControls();
        _filter.Normalize();
        _reportHtml = AnalystReport.BuildPreGameSheet(opponent, _hub.Document.Plays, _filter);
        _reportTitle = $"Pre-game sheet vs {opponent}";
        ShowReportPreview();
        _reportStatus.Text = $"Pre-game sheet built for {opponent}.";
        SetStatus("REPORT BUILT · " + _reportTitle);
    }

    void ShowReportPreview()
    {
        _reportPlaceholder.Visibility = Visibility.Collapsed;
        _reportBrowser.Visibility = Visibility.Visible;
        _reportBrowser.NavigateToString(PreviewReportHtml());
    }

    /// <summary>The saved/opened report stays print-friendly white; the in-window preview follows a dark theme.</summary>
    string PreviewReportHtml()
    {
        if (string.Equals(ThemeManager.Resolve(_theme), "Light", StringComparison.OrdinalIgnoreCase)) return _reportHtml;
        const string style = "<style>"
            + ":root{--ink:#DFE7F0;--muted:#93A0B2;--line:#2D3948;--soft:#1B2430;--accent:#38D7A3}"
            + "html{background:#0E1218}body{background:#0E1218!important;color:#DFE7F0!important}"
            + "h2{color:#93A0B2!important;border-bottom-color:#2D3948!important}"
            + "th{color:#B7C3D2!important;background:#1B2430!important}"
            + "th,td{border-bottom-color:#2D3948!important}"
            + ".muted{color:#93A0B2!important}.filters{background:#1B2430!important}"
            + "</style>";
        var index = _reportHtml.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        return index >= 0 ? _reportHtml.Insert(index, style) : style + _reportHtml;
    }

    void SaveReport()
    {
        if (_reportHtml.Length == 0)
        {
            _reportStatus.Text = "Build a report or pre-game sheet first.";
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = "Save report",
            Filter = "HTML report (*.html)|*.html",
            DefaultExt = ".html",
            FileName = SafeName(_reportTitle) + ".html"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, _reportHtml);
            _reportStatus.Text = "Report saved · " + dialog.FileName;
            SetStatus("REPORT SAVED · " + dialog.FileName);
        }
        catch (Exception ex) { _reportStatus.Text = "Report not saved: " + ex.Message; }
    }

    void OpenReport()
    {
        if (_reportHtml.Length == 0)
        {
            _reportStatus.Text = "Build a report or pre-game sheet first.";
            return;
        }
        try
        {
            var path = Path.Combine(Path.GetTempPath(), $"scoreplus-{SafeName(_reportTitle)}-{DateTime.Now:yyyyMMdd-HHmmss}.html");
            File.WriteAllText(path, _reportHtml);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            _reportStatus.Text = "Report opened in the default browser.";
        }
        catch (Exception ex) { _reportStatus.Text = "Report could not open: " + ex.Message; }
    }

    void RefreshReports()
    {
        _publishHistory.Items.Clear();
        foreach (var publish in _hub.Document.Publishes)
        {
            var outputs = publish.Outputs.Count == 0 ? "" : " · " + string.Join(", ", publish.Outputs.Select(Path.GetFileName));
            _publishHistory.Items.Add($"{publish.At.LocalDateTime:yyyy-MM-dd HH:mm} · {publish.Kind} · {publish.CutupName} · {publish.By} · {publish.PlayIds.Count} play{(publish.PlayIds.Count == 1 ? "" : "s")} · {publish.FilterDescription}{outputs}");
        }
    }

    // ---------- refresh ----------

    void HubChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(HubChanged)); return; }
        RefreshAll(selectPlayId: null, external: true);
    }

    void RefreshAll(string? selectPlayId = null, bool external = false)
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var document = _hub.Document;
            RefreshSavedViews(null);
            _visible = document.Filter(_filter);
            if (_visible.Count == 0 && !_filter.IsEmpty && _visible.Count == 0)
            {
                _playFilterNote.Text = $"No plays match {_filter.Describe()}.";
            }
            else
            {
                _lastResultNote = _filter.IsEmpty ? "All plays" : _filter.Describe();
                _playFilterNote.Text = _lastResultNote;
            }
            _playCount.Text = $"{_visible.Count} play{(_visible.Count == 1 ? "" : "s")} · {(_lastResultNote.Length > 0 ? _lastResultNote : "no match")}";
            _loading = true;
            _playList.Items.Clear();
            foreach (var play in _visible) _playList.Items.Add(play.Copy());
            if (selectPlayId is not null)
            {
                var index = _playList.Items.Cast<PlayRecord>().ToList().FindIndex(play => string.Equals(play.Id, selectPlayId, StringComparison.OrdinalIgnoreCase));
                if (index >= 0) _playList.SelectedIndex = index;
            }
            _loading = false;
            if (_playList.SelectedItem is PlayRecord chosen) LoadEditor(chosen);
            else if (_visible.Count > 0) LoadEditor(_visible[0]);
            else ClearEditor();
            RefreshViewsCutups();
            RefreshReports();
            if (external) SetStatus("UPDATED · play log changed on another surface");
        }
        finally { _refreshing = false; }
    }

    void RefreshViewsAndCutups()
    {
        RefreshSavedViews((_savedViewBox.SelectedItem as SavedPlayFilter)?.Id);
        RefreshViewsCutups();
        RefreshReports();
    }

    void RefreshViewsCutups()
    {
        var cutupId = _currentCutup?.Id;
        // Refresh the entry labels and summary without losing the selected cutup.
        if (_currentCutup is not null)
        {
            var live = _hub.Document.Cutups.FirstOrDefault(cutup => string.Equals(cutup.Id, _currentCutup.Id, StringComparison.OrdinalIgnoreCase));
            if (live is not null)
            {
                _currentCutup = live.Copy();
                var selected = _cutupEntries.SelectedIndex;
                _cutupLoading = true;
                try
                {
                    _cutupEntries.Items.Clear();
                    foreach (var entry in _currentCutup.Entries) _cutupEntries.Items.Add(DescribeEntry(entry));
                    _cutupEntries.SelectedIndex = selected >= 0 && selected < _cutupEntries.Items.Count ? selected : -1;
                }
                finally { _cutupLoading = false; }
                UpdateCutupSummary();
                SetPublishEnabled(_currentCutup.PlayCount > 0 && !_publishing);
            }
        }
        // The cutup picker also needs newly created/deleted cutups from another surface.
        _cutupLoading = true;
        try
        {
            var cutups = _hub.Document.Cutups.Select(cutup => cutup.Copy()).ToList();
            var currentId = _currentCutup?.Id;
            _cutupBox.ItemsSource = cutups;
            _cutupBox.SelectedItem = cutups.FirstOrDefault(cutup => string.Equals(cutup.Id, currentId, StringComparison.OrdinalIgnoreCase)) ?? cutups.FirstOrDefault();
            if (_currentCutup is null && _cutupBox.SelectedItem is Cutup first)
            {
                _currentCutup = first.Copy();
                LoadCutup();
            }
        }
        finally { _cutupLoading = false; }
    }

    // ---------- helpers ----------

    bool RunShortcut(string action)
    {
        switch (action)
        {
            case "review.log": LogCurrentPlay(); return true;
            case "review.update": UpdateSelectedPlay(); return true;
            case "review.delete": DeleteSelectedPlay(); return true;
            case "review.report": BuildAnalystReport(); return true;
            case "review.pregame": BuildPreGameSheet(); return true;
            case "review.publish": PublishCutup(PublishKind.ReviewPack); return true;
            default: return false;
        }
    }

    Brush Brush(string key, Color fallback)
    {
        if (Application.Current?.TryFindResource(key) is Brush brush) return brush;
        return new SolidColorBrush(fallback);
    }

    static void AddButton(Panel panel, string text, RoutedEventHandler handler)
    {
        var button = new Button
        {
            Content = text,
            MinHeight = 30,
            Padding = new Thickness(11, 4, 11, 4),
            Margin = new Thickness(0, 0, 6, 6),
            FontSize = 11
        };
        button.Click += handler;
        panel.Children.Add(button);
    }

    void StyleButton(Button button, string text)
    {
        button.Content = text;
        button.MinHeight = 32;
        button.Padding = new Thickness(12, 5, 12, 5);
        button.Margin = new Thickness(0, 0, 6, 6);
        button.FontWeight = FontWeights.SemiBold;
    }

    TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = 9,
        FontWeight = FontWeights.Bold,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(8, 0, 4, 0),
        Foreground = Brush("OperatorTextBrush", Color.FromRgb(147, 160, 178))
    };

    StackPanel Field(string label, Control control)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 5) };
        panel.Children.Add(new TextBlock
        {
            Text = label.ToUpperInvariant(),
            FontSize = 9,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(1, 0, 0, 2),
            Foreground = Brush("OperatorTextBrush", Color.FromRgb(147, 160, 178))
        });
        control.MinHeight = 28;
        if (control is TextBox box) box.Padding = new Thickness(6, 3, 6, 3);
        panel.Children.Add(control);
        return panel;
    }

    void SetStatus(string message)
    {
        _status.Text = message;
    }

    static string SafeName(string? name)
    {
        var clean = new string((name ?? "report").Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character).ToArray()).Trim();
        return clean.Length == 0 ? "report" : clean;
    }

    sealed class ArchiveChoice
    {
        public ArchiveChoice(ArchivedCutup archived) => Archived = archived;
        public ArchivedCutup Archived { get; }
        public string Label => $"{Archived.Name}{(Archived.GameName.Length == 0 ? "" : " · " + Archived.GameName)} · {Archived.ArchivedClips.Count} archived clip{(Archived.ArchivedClips.Count == 1 ? "" : "s")}";
        public override string ToString() => Label;
    }
}
