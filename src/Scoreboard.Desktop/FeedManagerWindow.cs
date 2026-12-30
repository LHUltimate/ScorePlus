using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Control Room card window for feeds, sources and PGM buses. Feeds and sources are the former
/// routing tags: a video box listens for a source, and the PGM bus switches to any source or feed.
/// The window is built in code with the operator theme brushes so it follows every theme.
/// </summary>
public sealed class FeedManagerWindow : Window
{
    sealed record FeedRow(MediaFeed Feed)
    {
        public override string ToString() => Feed.ToString();
    }

    sealed record SourceRow(string Name, int Count)
    {
        public override string ToString() => Count > 0 ? $"{Name} · {Count} item{(Count == 1 ? "" : "s")}" : Name;
    }

    sealed record MediaRow(MediaEntry Entry)
    {
        public override string ToString()
        {
            var source = MediaLibrary.NormalizeTag(Entry.Tag);
            return $"{Entry.KindLabel} · {Entry.Label} · source {source}";
        }
    }

    sealed record FeedKindChoice(MediaFeedKind Kind, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record SourceChoice(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    static readonly FeedKindChoice[] FeedKindChoices =
    [
        new(MediaFeedKind.Master, "Master feed (full screen)"),
        new(MediaFeedKind.Regular, "Regular feed (named source)"),
        new(MediaFeedKind.Program, "PGM bus (program)")
    ];

    readonly ScorebugCatalog _catalog;
    readonly MediaSession? _session;
    readonly string _theme;
    readonly FeedManagerStore _store;
    readonly FeedManagerController _controller;

    readonly ListBox _feedsList = new();
    readonly ListBox _sourcesList = new();
    readonly ListBox _mediaList = new();
    readonly TextBox _feedName = new();
    readonly ComboBox _feedKind = new();
    readonly ComboBox _sourcePicker = new();
    readonly ComboBox _masterChannel = new();
    readonly TextBox _sourceName = new();
    readonly ComboBox _assignSource = new();
    readonly Button _sendFeedButton = new();
    readonly TextBlock _feedDetailHint = new();
    readonly TextBlock _programStatus = new();
    readonly TextBlock _status = new();
    bool _refreshing;
    bool _syncingDetail;

    MediaFeed? SelectedFeed => (_feedsList.SelectedItem as FeedRow)?.Feed;
    string? SelectedSource => (_sourcesList.SelectedItem as SourceRow)?.Name;
    MediaRow? SelectedMedia => _mediaList.SelectedItem as MediaRow;

    public FeedManagerWindow(ScorebugCatalog catalog, MediaSession? session, string theme = "Dark")
    {
        _catalog = catalog;
        _session = session;
        _theme = theme;
        _store = FeedManagerStore.Load();
        _controller = new FeedManagerController(catalog, session, _store);

        Title = "ScorePlus — Feed Manager";
        Width = 1220;
        Height = 780;
        MinWidth = 980;
        MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        SetResourceReference(BackgroundProperty, "OperatorPanelBrush");
        SetResourceReference(ForegroundProperty, "OperatorTextBrush");

        Content = BuildRoot();
        RefreshAll();
        ThemeManager.Apply(this, theme);
    }

    TextBlock Label(string text, bool caption = false)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = caption ? 10 : 11,
            FontWeight = caption ? FontWeights.Normal : FontWeights.Bold,
            Opacity = caption ? 0.72 : 1,
            TextWrapping = TextWrapping.Wrap,
            Margin = caption ? new Thickness(0, 0, 0, 6) : new Thickness(0, 4, 0, 2)
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        return block;
    }

    static Button ActionButton(string text, RoutedEventHandler click, bool primary = false)
    {
        var button = new Button
        {
            Content = text,
            MinHeight = 30,
            Padding = new Thickness(11, 4, 11, 4),
            Margin = new Thickness(0, 0, 6, 5),
            FontSize = 11,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal
        };
        button.Click += click;
        return button;
    }

    static TextBox InputBox(string tooltip)
    {
        var box = new TextBox { MinHeight = 28, Margin = new Thickness(0, 0, 0, 5), ToolTip = tooltip };
        box.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        return box;
    }

    static void ThemeCombo(ComboBox box)
    {
        box.MinHeight = 28;
        box.Margin = new Thickness(0, 0, 0, 5);
        box.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
    }

    static void ThemeList(ListBox list)
    {
        list.MinHeight = 110;
        list.BorderThickness = new Thickness(1);
        list.Margin = new Thickness(0, 2, 0, 6);
        list.SetResourceReference(Control.BackgroundProperty, "OperatorSurfaceBrush");
        list.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        list.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
    }

    Border Column(string title, string caption, UIElement content)
    {
        var panel = new DockPanel { LastChildFill = true };
        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        heading.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.Bold });
        heading.Children.Add(Label(caption, caption: true));
        DockPanel.SetDock(heading, Dock.Top);
        panel.Children.Add(heading);
        panel.Children.Add(content);

        var host = new Border
        {
            Padding = new Thickness(11),
            Margin = new Thickness(0, 0, 8, 0),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = panel
        };
        host.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        host.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        return host;
    }

    UIElement BuildRoot()
    {
        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---- header ----
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 10) };
        var programmeBox = new Border
        {
            Padding = new Thickness(12, 6, 12, 6), CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center
        };
        programmeBox.SetResourceReference(Border.BackgroundProperty, "OperatorInputBrush");
        programmeBox.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        _programStatus.FontFamily = new FontFamily("Consolas");
        _programStatus.FontSize = 13;
        _programStatus.FontWeight = FontWeights.Bold;
        _programStatus.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        _programStatus.ToolTip = "The source currently on the programme (PGM) bus";
        programmeBox.Child = _programStatus;
        DockPanel.SetDock(programmeBox, Dock.Right);
        header.Children.Add(programmeBox);

        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "FEED MANAGER", FontSize = 20, FontWeight = FontWeights.Bold });
        titles.Children.Add(Label("Create named feeds and sources, manage what each source carries, and send PGM buses, master feeds or regular feeds to air. Sources replace legacy tags and can be switched to from the PGM bus.", caption: true));
        header.Children.Add(titles);
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        // ---- three columns ----
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var feeds = BuildFeedsColumn();
        Grid.SetColumn(feeds, 0);
        body.Children.Add(feeds);
        var sources = BuildSourcesColumn();
        Grid.SetColumn(sources, 1);
        body.Children.Add(sources);
        var library = BuildLibraryColumn();
        Grid.SetColumn(library, 2);
        body.Children.Add(library);
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        // ---- footer ----
        var footer = new Border
        {
            Padding = new Thickness(11, 6, 11, 6), Margin = new Thickness(0, 8, 0, 0),
            CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1)
        };
        footer.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        _status.Text = "FEED MANAGER READY · sources are the routing names the PGM switches between";
        _status.FontSize = 11;
        _status.TextWrapping = TextWrapping.Wrap;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        footer.Child = _status;
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        return root;
    }

    Border BuildFeedsColumn()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new StackPanel();
        top.Children.Add(Label("NEW FEED"));
        _feedName.ToolTip = "Name for the new feed, or the new name when renaming the selected feed";
        top.Children.Add(_feedName);
        _feedKind.ItemsSource = FeedKindChoices;
        _feedKind.SelectedIndex = 1;
        _feedKind.ToolTip = "Master: full-screen feed (drives MASTER A/B). Regular: named video source. PGM: program bus that sends its loaded source.";
        ThemeCombo(_feedKind);
        top.Children.Add(_feedKind);
        var feedActions = new WrapPanel { Orientation = Orientation.Horizontal };
        feedActions.Children.Add(ActionButton("New feed", NewFeed_Click));
        feedActions.Children.Add(ActionButton("Rename feed", RenameFeed_Click));
        feedActions.Children.Add(ActionButton("Delete feed", DeleteFeed_Click));
        top.Children.Add(feedActions);
        Grid.SetRow(top, 0);
        grid.Children.Add(top);

        ThemeList(_feedsList);
        _feedsList.SelectionChanged += FeedSelected;
        _feedsList.ToolTip = "Every feed and PGM bus. Built-in MASTER A, MASTER B and PGM 1 cannot be deleted.";
        Grid.SetRow(_feedsList, 1);
        grid.Children.Add(_feedsList);

        var detail = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        detail.Children.Add(Label("FEED INPUT SOURCE"));
        ThemeCombo(_sourcePicker);
        _sourcePicker.SelectionChanged += FeedSourceChanged;
        _sourcePicker.ToolTip = "The source this feed carries, or the source loaded on a PGM bus";
        detail.Children.Add(_sourcePicker);
        detail.Children.Add(Label("MASTER OUTPUT CHANNEL"));
        _masterChannel.ItemsSource = new[] { MediaLibrary.MasterATag, MediaLibrary.MasterBTag };
        _masterChannel.SelectionChanged += MasterChannelChanged;
        _masterChannel.ToolTip = "A master feed drives MASTER A or MASTER B, so custom master feed names still fill the screen";
        ThemeCombo(_masterChannel);
        detail.Children.Add(_masterChannel);
        _feedDetailHint.FontSize = 10;
        _feedDetailHint.Opacity = 0.72;
        _feedDetailHint.TextWrapping = TextWrapping.Wrap;
        _feedDetailHint.Margin = new Thickness(0, 0, 0, 6);
        _feedDetailHint.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        detail.Children.Add(_feedDetailHint);
        _sendFeedButton.Content = "SEND TO PROGRAM (PGM)";
        _sendFeedButton.MinHeight = 36;
        _sendFeedButton.FontWeight = FontWeights.SemiBold;
        _sendFeedButton.Click += SendFeed_Click;
        _sendFeedButton.ToolTip = "Send the selected feed or PGM source to the programme bus";
        _sendFeedButton.Margin = new Thickness(0, 0, 0, 2);
        detail.Children.Add(_sendFeedButton);
        Grid.SetRow(detail, 2);
        grid.Children.Add(detail);

        return Column("FEEDS & PGM BUSES", "Master feeds fill the screen, regular feeds are named video sources, and PGM buses switch a loaded source onto the programme.", grid);
    }

    Border BuildSourcesColumn()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var top = new StackPanel();
        top.Children.Add(Label("NEW SOURCE OR NEW NAME"));
        _sourceName.ToolTip = "Name for the new source, or the new name when renaming the selected source";
        top.Children.Add(_sourceName);
        var sourceActions = new WrapPanel { Orientation = Orientation.Horizontal };
        sourceActions.Children.Add(ActionButton("New source", NewSource_Click));
        sourceActions.Children.Add(ActionButton("Rename source", RenameSource_Click));
        sourceActions.Children.Add(ActionButton("Delete source", DeleteSource_Click));
        top.Children.Add(sourceActions);
        Grid.SetRow(top, 0);
        grid.Children.Add(top);

        ThemeList(_sourcesList);
        _sourcesList.SelectionChanged += SourceSelected;
        _sourcesList.ToolTip = "Every named source from built-ins, feeds, custom sources, the library and layout video boxes";
        Grid.SetRow(_sourcesList, 1);
        grid.Children.Add(_sourcesList);
        return Column("SOURCES", "Every source the PGM can switch to. Renaming a source updates the media library, layout video boxes and saved routing.", grid);
    }

    Border BuildLibraryColumn()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new StackPanel();
        top.Children.Add(Label("TARGET SOURCE"));
        ThemeCombo(_assignSource);
        _assignSource.ToolTip = "The source that receives the selected media item or imported clip";
        top.Children.Add(_assignSource);
        Grid.SetRow(top, 0);
        grid.Children.Add(top);

        ThemeList(_mediaList);
        _mediaList.ToolTip = "Library clips, cameras and screens. Select one, choose a target source, then assign it.";
        Grid.SetRow(_mediaList, 1);
        grid.Children.Add(_mediaList);

        var actions = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        actions.Children.Add(ActionButton("Assign media", AssignMedia_Click, primary: true));
        actions.Children.Add(ActionButton("Import clip…", ImportClip_Click));
        actions.Children.Add(ActionButton("Refresh", (_, _) => RefreshAll()));
        Grid.SetRow(actions, 2);
        grid.Children.Add(actions);
        return Column("SOURCES IN THE LIBRARY", "Assign a clip, camera or screen to a source. A source is what video boxes and PGM buses switch to.", grid);
    }

    void RefreshAll(string? feedId = null, string? sourceName = null, string? mediaPath = null)
    {
        feedId ??= SelectedFeed?.Id;
        sourceName ??= SelectedSource;
        mediaPath ??= SelectedMedia?.Entry.Path;
        _refreshing = true;
        try
        {
            _store.Normalize();
            var preferences = PreferencesStore.Load();
            var sourceNames = _store.AllSourceNames(_session, preferences, _catalog).ToList();

            var feedRows = _store.Feeds
                .OrderByDescending(feed => feed.BuiltIn)
                .ThenBy(feed => feed.Kind)
                .ThenBy(feed => feed.Name, StringComparer.OrdinalIgnoreCase)
                .Select(feed => new FeedRow(feed)).ToList();
            _feedsList.ItemsSource = feedRows;
            _feedsList.SelectedItem = feedRows.FirstOrDefault(row => string.Equals(row.Feed.Id, feedId, StringComparison.OrdinalIgnoreCase))
                ?? feedRows.FirstOrDefault();

            var sourceRows = sourceNames.Select(name => new SourceRow(name, CountSourceItems(name))).ToList();
            _sourcesList.ItemsSource = sourceRows;
            _sourcesList.SelectedItem = sourceRows.FirstOrDefault(row => string.Equals(row.Name, sourceName, StringComparison.OrdinalIgnoreCase))
                ?? sourceRows.FirstOrDefault();

            _sourcePicker.ItemsSource = new[] { new SourceChoice("", "(use the feed's own name)") }
                .Concat(sourceNames.Select(name => new SourceChoice(name, name))).ToList();
            _assignSource.ItemsSource = sourceNames;

            var mediaRows = new List<MediaRow>();
            if (_session is not null)
                mediaRows = _session.Library.Where(entry => !entry.IsMicrophone && !entry.IsSpeaker)
                    .Select(entry => new MediaRow(entry)).ToList();
            _mediaList.ItemsSource = mediaRows;
            _mediaList.SelectedItem = mediaRows.FirstOrDefault(row => string.Equals(row.Entry.Path, mediaPath, StringComparison.OrdinalIgnoreCase))
                ?? mediaRows.FirstOrDefault();
        }
        finally { _refreshing = false; }
        SyncFeedDetail();
        UpdateProgramStatus();
    }

    int CountSourceItems(string source)
    {
        var wanted = MediaLibrary.NormalizeSource(source);
        var count = _session?.Library.Count(entry => entry.TagList.Any(sourceName =>
            string.Equals(MediaLibrary.NormalizeSource(sourceName), wanted, StringComparison.OrdinalIgnoreCase))) ?? 0;
        return count;
    }

    void SyncFeedDetail()
    {
        _syncingDetail = true;
        try
        {
            var feed = SelectedFeed;
            if (feed is null)
            {
                _feedDetailHint.Text = "Create a feed or pick one from the list.";
                _sourcePicker.IsEnabled = false;
                _masterChannel.IsEnabled = false;
                _sendFeedButton.IsEnabled = false;
                _sourcePicker.SelectedIndex = -1;
                _masterChannel.SelectedIndex = -1;
                return;
            }
            if (!_feedName.IsKeyboardFocusWithin) _feedName.Text = feed.Name;
            var choices = _sourcePicker.ItemsSource as IEnumerable<SourceChoice> ?? Enumerable.Empty<SourceChoice>();
            _sourcePicker.SelectedItem = choices.FirstOrDefault(choice =>
                    string.Equals(choice.Value, feed.Source, StringComparison.OrdinalIgnoreCase))
                ?? choices.FirstOrDefault(choice => choice.Value.Length == 0);
            var isMaster = feed.Kind == MediaFeedKind.Master;
            _masterChannel.IsEnabled = isMaster;
            _masterChannel.SelectedItem = isMaster
                ? (string.Equals(MediaLibrary.CanonicalMasterTag(feed.Channel), MediaLibrary.MasterBTag, StringComparison.OrdinalIgnoreCase)
                    ? MediaLibrary.MasterBTag : MediaLibrary.MasterATag)
                : null;
            _sourcePicker.IsEnabled = true;
            _sendFeedButton.IsEnabled = true;
            _feedDetailHint.Text = feed.Kind switch
            {
                MediaFeedKind.Master => $"Master feed · {feed.Name} drives {(string.IsNullOrWhiteSpace(feed.Channel) ? MediaLibrary.MasterATag : feed.Channel)} and fills the screen without a layout box.",
                MediaFeedKind.Program => $"PGM bus · {feed.Name} sends its loaded source to the programme bus.",
                _ => $"Regular feed · {feed.Name} plays into scorebug video sources set to {feed.Name}."
            } + (feed.BuiltIn ? " Built-in." : "");
        }
        finally { _syncingDetail = false; }
    }

    void UpdateProgramStatus()
    {
        var program = _store.EnsureProgramFeed();
        _programStatus.Text = _store.ProgramOnAir && _store.ActiveProgramSource.Length > 0
            ? $"PGM ON AIR · {_store.ActiveProgramSource}"
            : $"PGM {program.Name} · OFF";
    }

    void FeedSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || _syncingDetail) return;
        SyncFeedDetail();
        if (SelectedFeed is { } feed) _status.Text = $"FEED · {feed.Name} · {feed.Kind}";
    }

    void SourceSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        if (SelectedSource is { Length: > 0 } name)
        {
            _assignSource.SelectedItem = name;
            var count = CountSourceItems(name);
            _status.Text = $"SOURCE · {name} · {count} library item{(count == 1 ? "" : "s")}";
        }
    }

    void NewFeed_Click(object sender, RoutedEventArgs e)
    {
        var kind = (_feedKind.SelectedItem as FeedKindChoice)?.Kind ?? MediaFeedKind.Regular;
        var name = FeedManagerStore.CleanName(_feedName.Text);
        if (name.Length == 0) { _status.Text = "FEED · type a name for the new feed first"; return; }
        var feed = _store.AddFeed(kind, name);
        if (feed is null) { _status.Text = $"FEED · {name} already exists"; return; }
        _store.Save();
        RefreshAll(feedId: feed.Id);
        _status.Text = $"FEED CREATED · {feed.Name} · {feed.Kind}";
    }

    void RenameFeed_Click(object sender, RoutedEventArgs e)
    {
        var feed = SelectedFeed;
        if (feed is null) { _status.Text = "FEED · choose a feed first"; return; }
        if (feed.BuiltIn) { _status.Text = $"FEED · {feed.Name} is built in; create a custom feed to name it"; return; }
        var name = FeedManagerStore.CleanName(_feedName.Text);
        if (!_store.RenameFeed(feed, name)) { _status.Text = $"FEED · cannot rename {feed.Name} to {name}"; return; }
        _store.Save();
        RefreshAll(feedId: feed.Id);
        _status.Text = $"FEED RENAMED · {name}";
    }

    void DeleteFeed_Click(object sender, RoutedEventArgs e)
    {
        var feed = SelectedFeed;
        if (feed is null) { _status.Text = "FEED · choose a feed first"; return; }
        if (!_store.RemoveFeed(feed)) { _status.Text = $"FEED · {feed.Name} is built in and cannot be deleted"; return; }
        _store.Save();
        RefreshAll(feedId: "pgm-1");
        _status.Text = $"FEED DELETED · {feed.Name}";
    }

    void FeedSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || _syncingDetail) return;
        var feed = SelectedFeed;
        if (feed is null || _sourcePicker.SelectedItem is not SourceChoice choice) return;
        if (string.Equals(feed.Source, choice.Value, StringComparison.OrdinalIgnoreCase)) return;
        feed.Source = choice.Value;
        _store.Save();
        _status.Text = choice.Value.Length == 0
            ? $"FEED · {feed.Name} follows its own name"
            : $"FEED · {feed.Name} input source set to {choice.Value}";
        SyncFeedDetail();
    }

    void MasterChannelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || _syncingDetail) return;
        var feed = SelectedFeed;
        if (feed is null || feed.Kind != MediaFeedKind.Master || _masterChannel.SelectedItem is not string channel) return;
        feed.Channel = MediaLibrary.CanonicalMasterTag(channel) is { Length: > 0 } master ? master : MediaLibrary.MasterATag;
        _store.Save();
        _status.Text = $"FEED · {feed.Name} drives {feed.Channel}";
    }

    void SendFeed_Click(object sender, RoutedEventArgs e)
    {
        var feed = SelectedFeed;
        if (!_controller.Send(feed, out var message)) { _status.Text = message; return; }
        _status.Text = message;
        RefreshAll(feedId: feed?.Id);
    }

    void NewSource_Click(object sender, RoutedEventArgs e)
    {
        var name = FeedManagerStore.CleanName(_sourceName.Text);
        if (name.Length == 0) { _status.Text = "SOURCE · type a name for the new source first"; return; }
        var all = _store.AllSourceNames(_session, PreferencesStore.Load(), _catalog);
        if (all.Any(existing => string.Equals(existing, name, StringComparison.OrdinalIgnoreCase)))
        {
            _status.Text = $"SOURCE · {name} already exists";
            return;
        }
        var added = _store.AddSource(name);
        _store.Save();
        _sourceName.Text = "";
        RefreshAll(sourceName: added?.Name);
        _status.Text = $"SOURCE CREATED · {name}";
    }

    void RenameSource_Click(object sender, RoutedEventArgs e)
    {
        var oldName = SelectedSource;
        if (oldName is null) { _status.Text = "SOURCE · choose a source first"; return; }
        var newName = FeedManagerStore.CleanName(_sourceName.Text);
        if (!_controller.RenameSource(oldName, newName, out var message)) { _status.Text = message; return; }
        _sourceName.Text = "";
        _status.Text = message;
        RefreshAll(sourceName: newName);
    }

    void DeleteSource_Click(object sender, RoutedEventArgs e)
    {
        var name = SelectedSource;
        if (name is null) { _status.Text = "SOURCE · choose a source first"; return; }
        if (_store.IsBuiltInSource(name)) { _status.Text = $"SOURCE · {name} is built in and cannot be deleted"; return; }
        var wanted = MediaLibrary.NormalizeSource(name);
        var inLibrary = _session?.Library.Any(entry => entry.TagList.Any(source =>
            string.Equals(MediaLibrary.NormalizeSource(source), wanted, StringComparison.OrdinalIgnoreCase))) == true;
        var inLayouts = _catalog.Displays.SelectMany(display => display.Layouts)
            .SelectMany(layout => layout.Elements)
            .Any(element => !string.IsNullOrWhiteSpace(element.MediaTag)
                && string.Equals(MediaLibrary.NormalizeSource(element.MediaTag), wanted, StringComparison.OrdinalIgnoreCase));
        var inFeeds = _store.Feeds.Any(feed => !feed.BuiltIn
            && (string.Equals(feed.Name, name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(feed.Source, name, StringComparison.OrdinalIgnoreCase)));
        if (inLibrary || inLayouts || inFeeds)
        {
            _status.Text = $"SOURCE · {name} is still in use by media, a video box or a feed; move it to another source first";
            return;
        }
        if (!_store.RemoveSource(name)) { _status.Text = $"SOURCE · {name} is not a custom source"; return; }
        _store.Save();
        RefreshAll();
        _status.Text = $"SOURCE DELETED · {name}";
    }

    void AssignMedia_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) { _status.Text = "SOURCE · no media session is attached"; return; }
        var row = SelectedMedia;
        if (row is null) { _status.Text = "SOURCE · select a library item first"; return; }
        if (_assignSource.SelectedItem is not string source || source.Length == 0)
        {
            _status.Text = "SOURCE · choose a target source first";
            return;
        }
        _session.Retag(row.Entry, source);
        if (!_store.IsBuiltInSource(source)) _store.AddSource(source);
        _store.Save();
        RefreshAll(sourceName: source, mediaPath: row.Entry.Path);
        _status.Text = $"SOURCE · {row.Entry.Label} assigned to {source}";
    }

    void ImportClip_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) { _status.Text = "SOURCE · no media session is attached"; return; }
        var dialog = new OpenFileDialog
        {
            Title = "Import media into a source",
            Multiselect = true,
            Filter = "Media clips|*.mp4;*.mov;*.mkv;*.webm;*.avi;*.m4v;*.wav;*.mp3;*.m4a|All files|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;
        var source = _assignSource.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(source)) source = MediaLibrary.DefaultTag;
        _session.Import(dialog.FileNames, source);
        if (!_store.IsBuiltInSource(source)) _store.AddSource(source);
        _store.Save();
        RefreshAll(sourceName: source);
        _status.Text = $"SOURCE · imported {dialog.FileNames.Length} file{(dialog.FileNames.Length == 1 ? "" : "s")} into {source}";
    }
}
