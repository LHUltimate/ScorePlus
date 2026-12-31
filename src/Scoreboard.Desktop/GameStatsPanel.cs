using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The Game section of the Stats desk: drive, plays, time of possession, scoring timeline and
/// calculated team stats. Every value lives in GameEngine.State.Analytics, so it saves with the
/// game and undo/redo follows the engine's own snapshots.
/// </summary>
public sealed class GameStatsPanel : UserControl
{
    GameEngine? _engine;
    string _theme = "Dark";

    readonly TextBlock _headline = new();
    readonly TextBlock _subline = new();
    readonly Button _autoButton = new();
    readonly Button _addPlayButton = new();
    readonly Button _editStatsButton = new();
    readonly Button _addDriveButton = new();
    readonly WrapPanel _summaryHost = new();
    readonly WrapPanel _statsHost = new();
    readonly StackPanel _playsHost = new();
    readonly StackPanel _drivesHost = new();
    readonly StackPanel _timelineHost = new();

    public GameStatsPanel()
    {
        Focusable = false;
        RosterPalette.Apply(_theme, Resources);
        Background = ResourceBrush("RosterPanelBrush");
        BuildLayout();
        Loaded += (_, _) => Refresh(force: true);
    }

    /// <summary>Points the panel at the live game; one engine is shared by every Stats desk.</summary>
    public void Attach(GameEngine engine)
    {
        if (_engine is not null) _engine.Changed -= EngineChanged;
        _engine = engine;
        _engine.Changed += EngineChanged;
        Refresh(force: true);
    }

    /// <summary>Matches the panel to the operator theme (black page in Dark, light page in Light).</summary>
    public void ApplyTheme(string theme)
    {
        _theme = ThemeManager.Resolve(theme);
        RosterPalette.Apply(_theme, Resources);
        Background = ResourceBrush("RosterPanelBrush");
        Refresh(force: true);
    }

    /// <summary>Rebuilds the panel when the Stats tab shows the Game section.</summary>
    public void RefreshView() => Refresh(force: true);

    void EngineChanged() => Refresh();

    void BuildLayout()
    {
        var root = new DockPanel { LastChildFill = true };

        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };

        var action = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _headline.Text = "GAME STATS";
        _headline.FontSize = 13;
        _headline.FontWeight = FontWeights.Bold;
        _headline.SetResourceReference(TextBlock.ForegroundProperty, "RosterTextBrush");
        _subline.FontSize = 11;
        _subline.Margin = new Thickness(0, 2, 0, 0);
        _subline.SetResourceReference(TextBlock.ForegroundProperty, "RosterMutedBrush");
        titleStack.Children.Add(_headline);
        titleStack.Children.Add(_subline);
        DockPanel.SetDock(titleStack, Dock.Left);
        action.Children.Add(titleStack);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        StyleButton(_autoButton);
        _autoButton.Click += (_, _) =>
        {
            if (_engine is null) return;
            _engine.SetGameStatsAuto(!_engine.Analytics.AutoEnabled);
        };
        StyleButton(_editStatsButton);
        _editStatsButton.Content = "Edit Stats";
        _editStatsButton.Margin = new Thickness(6, 0, 0, 0);
        _editStatsButton.Click += (_, _) => ShowTeamStatsDialog();
        _editStatsButton.ToolTip = "Edit team totals by hand: yards, turnovers, drives, plays and time of possession.";
        StyleButton(_addDriveButton);
        _addDriveButton.Content = "＋ Add Drive";
        _addDriveButton.Margin = new Thickness(6, 0, 0, 0);
        _addDriveButton.Click += (_, _) => ShowDriveDialog();
        _addDriveButton.ToolTip = "Record or adjust a drive by hand: team, periods, clocks, plays, yards, possession time and result.";
        StyleButton(_addPlayButton);
        _addPlayButton.Content = "＋ Add Play";
        _addPlayButton.Margin = new Thickness(6, 0, 0, 0);
        _addPlayButton.Click += (_, _) => ShowPlayDialog();
        actions.Children.Add(_autoButton);
        actions.Children.Add(_editStatsButton);
        actions.Children.Add(_addDriveButton);
        actions.Children.Add(_addPlayButton);
        DockPanel.SetDock(actions, Dock.Right);
        action.Children.Add(actions);
        top.Children.Add(action);

        top.Children.Add(_summaryHost);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var playsCard = BuildListCard("PLAYS", _playsHost);
        Grid.SetColumn(playsCard, 0);
        content.Children.Add(playsCard);

        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var statsCard = BuildListCard("CALCULATED TEAM STATS", _statsHost);
        statsCard.MaxHeight = 230;
        Grid.SetRow(statsCard, 0);
        right.Children.Add(statsCard);

        var drivesCard = BuildListCard("DRIVES", _drivesHost);
        drivesCard.MaxHeight = 190;
        Grid.SetRow(drivesCard, 2);
        right.Children.Add(drivesCard);

        var timelineCard = BuildListCard("SCORING TIMELINE", _timelineHost);
        Grid.SetRow(timelineCard, 4);
        right.Children.Add(timelineCard);

        Grid.SetColumn(right, 2);
        content.Children.Add(right);

        root.Children.Add(content);
        Content = root;
    }

    Border BuildListCard(string title, Panel host)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            Background = ResourceBrush("RosterSurfaceBrush"),
            BorderBrush = ResourceBrush("RosterBorderBrush")
        };
        border.SetResourceReference(Border.BackgroundProperty, "RosterSurfaceBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "RosterBorderBrush");

        var dock = new DockPanel { LastChildFill = true };
        var header = new TextBlock
        {
            Text = title,
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 8)
        };
        header.SetResourceReference(TextBlock.ForegroundProperty, "RosterMutedBrush");
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false
        };
        scroll.Content = host;
        dock.Children.Add(scroll);
        border.Child = dock;
        return border;
    }

    void Refresh(bool force = false)
    {
        if (_engine is null) return;
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => Refresh(force))); return; }
        if (!force && !IsVisible) return;

        var state = _engine.State;
        var analytics = _engine.Analytics;
        var auto = analytics.AutoEnabled;

        _subline.Text = $"{PeriodText(state)} · {FormatClock(state.ClockSeconds)} · {HomeTeam()} {state.HomeScore} – {state.AwayScore} {AwayTeam()}";
        _autoButton.Content = auto ? "Auto: ON" : "Auto: OFF";
        _autoButton.SetResourceReference(Control.BackgroundProperty, auto ? "RosterAccentBrush" : "RosterSurfaceAltBrush");
        _autoButton.SetResourceReference(Control.ForegroundProperty, auto ? "RosterAccentTextBrush" : "RosterTextBrush");
        _autoButton.ToolTip = auto
            ? "Auto tracking is on: the game controls update drives, plays, time of possession and the scoring timeline by themselves. Add Play still works while Auto is on. Press to turn auto tracking off."
            : "Auto tracking is off: game controls no longer add plays by themselves. Use Add Play to record or edit each play, or press to turn auto tracking back on.";
        _editStatsButton.IsEnabled = true;
        _addDriveButton.IsEnabled = true;
        _addPlayButton.IsEnabled = true;
        _addPlayButton.ToolTip = "Add or edit a play by hand: yards gained, passer, receiver, yards after catch, scoring and more. Works whether Auto is on or off.";

        BuildSummary(state, analytics, auto);
        BuildTeamStats();
        BuildPlays();
        BuildDrives();
        BuildTimeline();
    }

    void BuildSummary(GameState state, GameAnalytics analytics, bool auto)
    {
        _summaryHost.Children.Clear();
        var offense = TeamFor(state.HomePossession);
        AddSummaryCard("CURRENT DRIVE",
            analytics.CurrentDrive > 0 ? $"Drive {analytics.CurrentDrive}" : "Drive —",
            $"{offense} ball · {analytics.HomeDrives} {HomeTeam()} / {analytics.AwayDrives} {AwayTeam()}");
        AddSummaryCard("PLAYS",
            analytics.TotalPlays.ToString(),
            $"{HomeTeam()} {analytics.HomePlays} · {AwayTeam()} {analytics.AwayPlays}");
        AddSummaryCard("TIME OF POSSESSION",
            $"{HomeTeam()} {GameStatCalculator.FormatPossession(analytics.HomePossessionSeconds)}",
            $"{AwayTeam()} {GameStatCalculator.FormatPossession(analytics.AwayPossessionSeconds)} · drive {GameStatCalculator.FormatPossession(analytics.CurrentDrivePossessionSeconds)}");
        AddSummaryCard("SCORE",
            $"{HomeTeam()} {state.HomeScore} – {state.AwayScore} {AwayTeam()}",
            $"{PeriodText(state)} · {FormatClock(state.ClockSeconds)} · Auto {(auto ? "ON" : "OFF")}");
    }

    void AddSummaryCard(string label, string value, string detail)
    {
        var stack = new StackPanel();
        var labelBlock = new TextBlock { Text = label, FontSize = 10, FontWeight = FontWeights.Bold };
        labelBlock.SetResourceReference(TextBlock.ForegroundProperty, "RosterMutedBrush");
        var valueBlock = new TextBlock { Text = value, FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 2, 0, 1), TextWrapping = TextWrapping.Wrap };
        valueBlock.SetResourceReference(TextBlock.ForegroundProperty, "RosterTextBrush");
        var detailBlock = new TextBlock { Text = detail, FontSize = 10, TextWrapping = TextWrapping.Wrap };
        detailBlock.SetResourceReference(TextBlock.ForegroundProperty, "RosterMutedBrush");
        stack.Children.Add(labelBlock);
        stack.Children.Add(valueBlock);
        stack.Children.Add(detailBlock);

        var border = new Border
        {
            Width = 205,
            MinHeight = 62,
            Margin = new Thickness(0, 0, 8, 8),
            Padding = new Thickness(10, 7, 10, 7),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1)
        };
        border.SetResourceReference(Border.BackgroundProperty, "RosterSurfaceAltBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "RosterBorderBrush");
        border.Child = stack;
        _summaryHost.Children.Add(border);
    }

    void BuildTeamStats()
    {
        _statsHost.Children.Clear();
        IReadOnlyList<CalculatedStat> stats;
        try { stats = GameStatCalculator.Team(_engine!.State); }
        catch { stats = []; }
        if (stats.Count == 0)
        {
            AddEmpty(_statsHost, "Calculated team stats appear as plays and scores are recorded.");
            return;
        }
        foreach (var stat in stats)
        {
            var stack = new StackPanel();
            var line = new Grid();
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new TextBlock { Text = stat.Label, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            label.SetResourceReference(TextBlock.ForegroundProperty, "RosterMutedBrush");
            var value = new TextBlock { Text = stat.Value, FontSize = 12, FontWeight = FontWeights.Bold, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            value.SetResourceReference(TextBlock.ForegroundProperty, "RosterTextBrush");
            line.Children.Add(label);
            Grid.SetColumn(value, 1);
            line.Children.Add(value);
            stack.Children.Add(line);
            if (!string.IsNullOrWhiteSpace(stat.Detail))
            {
                var detail = new TextBlock { Text = stat.Detail, FontSize = 10, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) };
                detail.SetResourceReference(TextBlock.ForegroundProperty, "RosterMutedBrush");
                stack.Children.Add(detail);
            }
            var border = new Border
            {
                Width = 225,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(8, 5, 8, 5),
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1)
            };
            border.SetResourceReference(Border.BackgroundProperty, "RosterSurfaceAltBrush");
            border.SetResourceReference(Border.BorderBrushProperty, "RosterBorderBrush");
            border.Child = stack;
            _statsHost.Children.Add(border);
        }
        BuildPlayerPlaySummaries();
    }

    /// <summary>Player lines worked out from recorded plays: completions, yards after catch, rushing averages.</summary>
    void BuildPlayerPlaySummaries()
    {
        IReadOnlyList<PlayerPlaySummary> players;
        try { players = GameStatCalculator.PlayerPlaySummaries(_engine!.State); }
        catch { players = []; }
        if (players.Count == 0) return;
        var heading = new TextBlock
        {
            Text = "PLAYER TOTALS FROM PLAYS",
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(2, 6, 0, 5)
        };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "RosterMutedBrush");
        _statsHost.Children.Add(heading);
        foreach (var player in players)
        {
            var name = string.IsNullOrWhiteSpace(player.PlayerName) ? "Player" : player.PlayerName;
            var label = $"{TeamFor(player.Home)} · {name}";
            var parts = new List<string>();
            var details = new List<string>();
            if (player.PassAttempts > 0)
            {
                parts.Add($"{player.Completions}/{player.PassAttempts} ({player.CompletionPercent:0.0}%) · {player.PassingYards} pass yds");
                details.Add($"{player.YardsPerAttempt:0.0} yds/att · {player.YardsPerCatch:0.0} yds/catch");
            }
            if (player.Receptions > 0)
            {
                parts.Add($"{player.Receptions} rec · {player.ReceivingYards} yds");
                details.Add($"{player.AverageYardsAfterCatch:0.0} avg YAC");
            }
            if (player.Carries > 0)
            {
                parts.Add($"{player.Carries} car · {player.RushingYards} yds");
                details.Add($"{player.YardsPerCarry:0.0} yds/carry");
            }
            if (player.Touchdowns > 0) details.Add($"{player.Touchdowns} TD");
            var card = new Border
            {
                Width = 225,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(8, 5, 8, 5),
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1)
            };
            card.SetResourceReference(Border.BackgroundProperty, "RosterSurfaceAltBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "RosterBorderBrush");
            var stack = new StackPanel();
            var labelBlock = new TextBlock { Text = label, FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis };
            labelBlock.SetResourceReference(TextBlock.ForegroundProperty, "RosterMutedBrush");
            var valueBlock = new TextBlock { Text = string.Join(" · ", parts), FontSize = 11.5, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) };
            valueBlock.SetResourceReference(TextBlock.ForegroundProperty, "RosterTextBrush");
            stack.Children.Add(labelBlock);
            stack.Children.Add(valueBlock);
            if (details.Count > 0)
            {
                var detailBlock = new TextBlock { Text = string.Join(" · ", details), FontSize = 10, TextWrapping = TextWrapping.Wrap };
                detailBlock.SetResourceReference(TextBlock.ForegroundProperty, "RosterMutedBrush");
                stack.Children.Add(detailBlock);
            }
            card.Child = stack;
            _statsHost.Children.Add(card);
        }
    }

    void BuildPlays()
    {
        _playsHost.Children.Clear();
        var plays = _engine!.Analytics.Plays;
        if (plays.Count == 0)
        {
            AddEmpty(_playsHost, "No plays recorded yet. Turn Auto on to track them from the game controls, or press ＋ Add Play to record one by hand. Add Play works whether Auto is on or off.");
            return;
        }
        for (var i = plays.Count - 1; i >= 0; i--) AddPlayRow(plays[i]);
    }

    void AddPlayRow(GamePlayRecord play)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var stack = new StackPanel();
        var heading = new TextBlock
        {
            Text = $"#{play.Sequence} · {TeamFor(play.HomeHasBall)} · {PeriodText(_engine!.State, play.Period)} {FormatClock(play.ClockSeconds)}"
                + (play.Down > 0 ? $" · {DownText(play.Down)} & {play.Distance}" : ""),
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap
        };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "RosterTextBrush");
        stack.Children.Add(heading);

        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(play.PlayType)) details.Add(play.PlayType);
        details.Add(YardsText(play.YardsGained, play.YardsAtLeast));
        if (play.AirYards != 0 || play.YardsAfterCatch != 0)
            details.Add($"air {play.AirYards:+#;-#;0}, YAC {play.YardsAfterCatch:+#;-#;0}");
        var passer = FirstNonEmpty(play.PasserName, play.ReceiverName);
        if (passer.Length > 0)
            details.Add(!string.IsNullOrWhiteSpace(play.PasserName) && !string.IsNullOrWhiteSpace(play.ReceiverName)
                ? $"{play.PasserName} → {play.ReceiverName}"
                : passer);
        if (!string.IsNullOrWhiteSpace(play.RusherName)) details.Add(play.RusherName);
        if (play.IsScoring || play.Points != 0)
            details.Add($"{play.Points} pts{(string.IsNullOrWhiteSpace(play.ScoreType) ? "" : " · " + play.ScoreType)}");
        if (!string.IsNullOrWhiteSpace(play.Description)) details.Add(play.Description);
        var detail = new TextBlock { Text = string.Join(" · ", details), FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "RosterMutedBrush");
        stack.Children.Add(detail);
        row.Children.Add(stack);

        var rowActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        var edit = MakeEditButton("Edit this play (auto and manual plays can both be edited)");
        edit.Click += (_, _) => ShowPlayDialog(play);
        rowActions.Children.Add(edit);
        var remove = MakeRemoveButton("Remove this play (and its score, if it scored)");
        remove.Click += (_, _) =>
        {
            if (_engine is not null) _engine.RemoveGamePlay(play.Id);
        };
        rowActions.Children.Add(remove);
        Grid.SetColumn(rowActions, 1);
        row.Children.Add(rowActions);

        var border = new Border
        {
            Margin = new Thickness(0, 0, 0, 6),
            Padding = new Thickness(8, 5, 6, 5),
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1)
        };
        border.SetResourceReference(Border.BackgroundProperty, "RosterSurfaceAltBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "RosterBorderBrush");
        border.Child = row;
        _playsHost.Children.Add(border);
    }

    void BuildDrives()
    {
        _drivesHost.Children.Clear();
        var drives = _engine!.Analytics.Drives.OrderByDescending(drive => drive.Sequence).ToList();
        if (drives.Count == 0)
        {
            AddEmpty(_drivesHost, "No drives recorded yet. Drives fill in from plays and possession, or press ＋ Add Drive to record or adjust one by hand.");
            return;
        }
        foreach (var drive in drives) AddDriveRow(drive);
    }

    void AddDriveRow(GameDriveRecord drive)
    {
        var state = _engine!.State;
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var stack = new StackPanel();
        var heading = new TextBlock
        {
            Text = $"Drive {drive.Sequence} · {TeamFor(drive.HomeHasBall)}"
                + (string.IsNullOrWhiteSpace(drive.Result) ? "" : $" · {drive.Result}")
                + (drive.ManualEdited ? " · edited" : ""),
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap
        };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "RosterTextBrush");
        stack.Children.Add(heading);

        var details = new List<string>
        {
            $"{drive.Plays} play{(drive.Plays == 1 ? "" : "s")}",
            $"{drive.Yards} yds (pass {drive.PassingYards} · rush {drive.RushingYards})",
            $"TOP {GameStatCalculator.FormatPossession(drive.PossessionSeconds)}",
            $"{PeriodText(state, drive.StartPeriod)} {FormatClock(drive.StartClockSeconds)} → {PeriodText(state, drive.EndPeriod)} {FormatClock(drive.EndClockSeconds)}"
        };
        if (!string.IsNullOrWhiteSpace(drive.Notes)) details.Add(drive.Notes);
        var detail = new TextBlock { Text = string.Join(" · ", details), FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "RosterMutedBrush");
        stack.Children.Add(detail);
        row.Children.Add(stack);

        var rowActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        var edit = MakeEditButton("Edit this drive: team, periods, clocks, plays, yards, possession time and result");
        edit.Click += (_, _) => ShowDriveDialog(drive);
        rowActions.Children.Add(edit);
        var remove = MakeRemoveButton("Remove this drive record");
        remove.Click += (_, _) =>
        {
            if (_engine is not null) _engine.RemoveDrive(drive.Id);
        };
        rowActions.Children.Add(remove);
        Grid.SetColumn(rowActions, 1);
        row.Children.Add(rowActions);

        var border = new Border
        {
            Margin = new Thickness(0, 0, 0, 6),
            Padding = new Thickness(8, 5, 6, 5),
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1)
        };
        border.SetResourceReference(Border.BackgroundProperty, "RosterSurfaceAltBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "RosterBorderBrush");
        border.Child = row;
        _drivesHost.Children.Add(border);
    }

    void BuildTimeline()
    {
        _timelineHost.Children.Clear();
        var events = _engine!.Analytics.ScoreEvents;
        if (events.Count == 0)
        {
            AddEmpty(_timelineHost, "No scoring yet. Scores made in the game controls or in a manual play are listed here with the time they happened.");
            return;
        }
        for (var i = events.Count - 1; i >= 0; i--) AddTimelineRow(events[i]);
    }

    void AddTimelineRow(GameScoreEvent score)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var stack = new StackPanel();
        var heading = new TextBlock
        {
            Text = $"{TeamFor(score.HomeScoring)} · {(string.IsNullOrWhiteSpace(score.ScoreType) ? "Score" : score.ScoreType)} +{score.Points}",
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap
        };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "RosterTextBrush");
        stack.Children.Add(heading);

        var detailText = $"{PeriodText(_engine!.State, score.Period)} {FormatClock(score.ClockSeconds)} · Score {score.HomeScoreAfter}–{score.AwayScoreAfter}";
        if (!string.IsNullOrWhiteSpace(score.Description)) detailText += " · " + score.Description;
        var detail = new TextBlock { Text = detailText, FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "RosterMutedBrush");
        stack.Children.Add(detail);
        row.Children.Add(stack);

        var remove = MakeRemoveButton("Remove this score (the score goes back and the possession clock keeps running)");
        remove.Click += (_, _) =>
        {
            if (_engine is not null) _engine.RemoveScoreEvent(score.Id);
        };
        Grid.SetColumn(remove, 1);
        row.Children.Add(remove);

        var border = new Border
        {
            Margin = new Thickness(0, 0, 0, 6),
            Padding = new Thickness(8, 5, 6, 5),
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1)
        };
        border.SetResourceReference(Border.BackgroundProperty, "RosterSurfaceAltBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "RosterBorderBrush");
        border.Child = row;
        _timelineHost.Children.Add(border);
    }

    void AddEmpty(Panel host, string message)
    {
        var text = new TextBlock { Text = message, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 4, 2, 4) };
        text.SetResourceReference(TextBlock.ForegroundProperty, "RosterMutedBrush");
        host.Children.Add(text);
    }

    void StyleButton(Button button)
    {
        button.MinHeight = 30;
        button.Padding = new Thickness(12, 5, 12, 5);
        button.FontSize = 12;
        button.FontWeight = FontWeights.SemiBold;
        button.BorderThickness = new Thickness(1);
        button.Cursor = System.Windows.Input.Cursors.Hand;
        button.SetResourceReference(Control.BackgroundProperty, "RosterSurfaceAltBrush");
        button.SetResourceReference(Control.ForegroundProperty, "RosterTextBrush");
        button.SetResourceReference(Control.BorderBrushProperty, "RosterBorderBrush");
    }

    Button MakeEditButton(string toolTip)
    {
        var button = new Button
        {
            Content = "EDIT",
            MinHeight = 22,
            Padding = new Thickness(8, 1, 8, 1),
            Margin = new Thickness(6, 0, 0, 0),
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Top,
            ToolTip = toolTip
        };
        button.SetResourceReference(Control.BackgroundProperty, "RosterSurfaceBrush");
        button.SetResourceReference(Control.ForegroundProperty, "RosterTextBrush");
        button.SetResourceReference(Control.BorderBrushProperty, "RosterBorderBrush");
        return button;
    }

    Button MakeRemoveButton(string toolTip)
    {
        var button = new Button
        {
            Content = "×",
            Width = 22,
            Height = 22,
            Padding = new Thickness(0),
            Margin = new Thickness(6, 0, 0, 0),
            FontSize = 12,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Top,
            ToolTip = toolTip
        };
        button.SetResourceReference(Control.ForegroundProperty, "RosterDangerBrush");
        return button;
    }

    // ---------- manual play dialog ----------

    sealed class TeamChoice(bool home, string label)
    {
        public bool Home { get; } = home;
        public override string ToString() => label;
    }

    sealed class PlayerChoice(RosterPlayer? player)
    {
        public RosterPlayer? Player { get; } = player;
        public override string ToString() => Player is null
            ? "(none)"
            : Player.Record + (string.IsNullOrWhiteSpace(Player.Position) ? "" : $" · {Player.Position}");
    }

    sealed class ScoreChoice(ScoreOption option)
    {
        public ScoreOption Option { get; } = option;
        public override string ToString() => $"{Option.Label} · {Option.Points} pts";
    }

    void ShowPlayDialog(GamePlayRecord? existing = null)
    {
        if (_engine is null) return;
        var state = _engine.State;
        var window = new Window
        {
            Title = existing is not null ? "Edit Play" : "Add Play",
            Width = 650,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 12
        };
        RosterPalette.Apply(_theme, window.Resources);
        var panelBrush = window.Resources["RosterPanelBrush"] as Brush ?? Brushes.Black;
        var surfaceBrush = window.Resources["RosterSurfaceBrush"] as Brush ?? Brushes.Black;
        var altBrush = window.Resources["RosterSurfaceAltBrush"] as Brush ?? Brushes.Black;
        var inputBrush = window.Resources["RosterInputBrush"] as Brush ?? Brushes.Black;
        var borderBrush = window.Resources["RosterBorderBrush"] as Brush ?? Brushes.Gray;
        var textBrush = window.Resources["RosterTextBrush"] as Brush ?? Brushes.White;
        var mutedBrush = window.Resources["RosterMutedBrush"] as Brush ?? Brushes.Gray;
        var accentBrush = window.Resources["RosterAccentBrush"] as Brush ?? Brushes.LimeGreen;
        var accentText = window.Resources["RosterAccentTextBrush"] as Brush ?? Brushes.Black;
        var dangerBrush = window.Resources["RosterDangerBrush"] as Brush ?? Brushes.OrangeRed;
        window.Background = panelBrush;
        window.Foreground = textBrush;

        var root = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        root.Children.Add(new TextBlock
        {
            Text = existing is not null ? "Edit play" : "Record a play",
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Foreground = textBrush,
            Margin = new Thickness(0, 0, 0, 2)
        });
        root.Children.Add(new TextBlock
        {
            Text = "Add or edit a play with yards gained, passing and rushing names from the selected team's roster. Add Play works whether Auto is on or off; Auto keeps tracking plays from the game controls too. Air yards plus yards after catch make up the play's yards when Yards gained is left blank. The clock is MM:SS.",
            FontSize = 11,
            Foreground = mutedBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });

        var form = new Grid();
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        TextBox MakeBox(string text, int maxLength = 100)
        {
            var box = new TextBox
            {
                Text = text,
                MinHeight = 28,
                Padding = new Thickness(6, 3, 6, 3),
                Background = inputBrush,
                Foreground = textBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CaretBrush = textBrush,
                MaxLength = maxLength
            };
            return box;
        }

        ComboBox MakeCombo()
        {
            var combo = new ComboBox
            {
                MinHeight = 28,
                Padding = new Thickness(6, 2, 6, 2),
                Background = inputBrush,
                Foreground = textBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1)
            };
            var itemStyle = new Style(typeof(ComboBoxItem));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, textBrush));
            itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, surfaceBrush));
            itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 4, 8, 4)));
            combo.ItemContainerStyle = itemStyle;
            return combo;
        }

        TextBlock MakeLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                Foreground = mutedBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 8)
            };
        }

        void AddPair(int rowIndex, string label1, FrameworkElement field1, string? label2, FrameworkElement? field2)
        {
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l1 = MakeLabel(label1);
            Grid.SetRow(l1, rowIndex);
            Grid.SetColumn(l1, 0);
            form.Children.Add(l1);
            Grid.SetRow(field1, rowIndex);
            Grid.SetColumn(field1, 1);
            field1.Margin = new Thickness(0, 0, 12, 8);
            form.Children.Add(field1);
            if (label2 is not null && field2 is not null)
            {
                var l2 = MakeLabel(label2);
                Grid.SetRow(l2, rowIndex);
                Grid.SetColumn(l2, 2);
                form.Children.Add(l2);
                Grid.SetRow(field2, rowIndex);
                Grid.SetColumn(field2, 3);
                field2.Margin = new Thickness(0, 0, 0, 8);
                form.Children.Add(field2);
            }
        }

        var teamBox = MakeCombo();
        var teamChoices = new[]
        {
            new TeamChoice(true, $"Home · {TeamName(state, true)}"),
            new TeamChoice(false, $"Visitors · {TeamName(state, false)}")
        };
        var existingHome = existing is not null ? existing.HomeHasBall : state.HomePossession;
        teamBox.ItemsSource = teamChoices;
        teamBox.SelectedIndex = existingHome ? 0 : 1;

        var playTypeBox = MakeCombo();
        var playTypes = PlayTypes(state.SportId).ToList();
        if (existing is not null && !string.IsNullOrWhiteSpace(existing.PlayType)
            && !playTypes.Any(type => string.Equals(type, existing.PlayType, StringComparison.OrdinalIgnoreCase)))
            playTypes.Add(existing.PlayType);
        playTypeBox.ItemsSource = playTypes;
        playTypeBox.SelectedIndex = existing is not null && !string.IsNullOrWhiteSpace(existing.PlayType)
            ? Math.Max(0, playTypes.FindIndex(type => string.Equals(type, existing.PlayType, StringComparison.OrdinalIgnoreCase)))
            : 0;

        var periodBox = MakeBox(Math.Max(1, existing is not null && existing.Period > 0 ? existing.Period : state.Period).ToString(), 3);
        var clockBox = MakeBox(FormatClock(existing is not null ? existing.ClockSeconds : Math.Max(0, state.ClockSeconds)), 5);
        var downBox = MakeBox(Math.Clamp(existing is not null ? existing.Down : state.Down, 0, 4).ToString(), 2);
        var distanceBox = MakeBox(Math.Max(0, existing is not null ? existing.Distance : state.YardsToGo).ToString(), 3);
        var yardsBox = MakeBox(existing is not null ? existing.YardsGained.ToString() : "", 4);
        var airBox = MakeBox((existing?.AirYards ?? 0).ToString(), 4);
        var yacBox = MakeBox((existing?.YardsAfterCatch ?? 0).ToString(), 4);

        var passerBox = MakeCombo();
        var receiverBox = MakeCombo();
        var rusherBox = MakeCombo();

        var scoringBox = new CheckBox
        {
            Content = "Scoring play",
            Foreground = textBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8)
        };
        var existingScoring = existing is not null && (existing.IsScoring || existing.Points > 0);
        scoringBox.IsChecked = existingScoring;
        var pointsBox = MakeBox(existing is not null && existing.Points > 0 ? existing.Points.ToString() : "0", 3);
        var scoreTeamBox = MakeCombo();
        scoreTeamBox.ItemsSource = teamChoices;
        scoreTeamBox.SelectedIndex = existing is not null ? (existing.ScoringHome ? 0 : 1) : teamBox.SelectedIndex;
        var scoreTypeBox = MakeCombo();
        var options = GameStatCalculator.ScoreOptions(state.SportId).ToList();
        if (options.Count == 0) options.Add(new ScoreOption("Score", 0, "Score"));
        if (existing is not null && !string.IsNullOrWhiteSpace(existing.ScoreType)
            && !options.Any(option => string.Equals(option.Type, existing.ScoreType, StringComparison.OrdinalIgnoreCase)))
            options.Add(new ScoreOption(existing.ScoreType, Math.Max(1, existing.Points), existing.ScoreType));
        var scoreChoices = options.Select(option => new ScoreChoice(option)).ToList();
        scoreTypeBox.ItemsSource = scoreChoices;
        scoreTypeBox.SelectedIndex = existing is not null && !string.IsNullOrWhiteSpace(existing.ScoreType)
            ? Math.Max(0, scoreChoices.FindIndex(choice => string.Equals(choice.Option.Type, existing.ScoreType, StringComparison.OrdinalIgnoreCase)))
            : 0;
        var descriptionBox = MakeBox(existing?.Description ?? "", 140);

        // Roster players are listed for the chosen team. An edited play whose player is no longer on
        // the roster keeps a choice of its own, so saving an unrelated edit never drops the name.
        void LoadPlayers(string? keepPasserId, string? keepPasserName, string? keepReceiverId, string? keepReceiverName,
            string? keepRusherId, string? keepRusherName)
        {
            var home = teamBox.SelectedItem is TeamChoice { Home: true };
            var roster = RosterStore.Book.Find(home ? state.HomeRosterId : state.AwayRosterId);
            var choices = new List<PlayerChoice> { new(null) };
            if (roster is not null)
                foreach (var player in roster.Players) choices.Add(new PlayerChoice(player));
            void AddMissing(string? id, string? name)
            {
                if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(name)) return;
                if (choices.Any(choice => choice.Player is not null
                    && ((!string.IsNullOrWhiteSpace(id) && string.Equals(choice.Player.Id, id, StringComparison.OrdinalIgnoreCase))
                        || (!string.IsNullOrWhiteSpace(name) && string.Equals(choice.Player.Name, name, StringComparison.OrdinalIgnoreCase))))) return;
                choices.Add(new PlayerChoice(new RosterPlayer { Id = (id ?? "").Trim(), Name = (name ?? "").Trim() }));
            }
            if (existing is not null && existing.HomeHasBall == home)
            {
                AddMissing(existing.PasserId, existing.PasserName);
                AddMissing(existing.ReceiverId, existing.ReceiverName);
                AddMissing(existing.RusherId, existing.RusherName);
            }
            void Select(ComboBox box, string? id, string? name)
            {
                box.ItemsSource = choices;
                box.SelectedItem = choices.FirstOrDefault(choice => choice.Player is not null
                    && ((!string.IsNullOrWhiteSpace(id) && string.Equals(choice.Player.Id, id, StringComparison.OrdinalIgnoreCase))
                        || (!string.IsNullOrWhiteSpace(name) && string.Equals(choice.Player.Name, name, StringComparison.OrdinalIgnoreCase))))
                    ?? choices[0];
            }
            Select(passerBox, keepPasserId, keepPasserName);
            Select(receiverBox, keepReceiverId, keepReceiverName);
            Select(rusherBox, keepRusherId, keepRusherName);
        }
        LoadPlayers(existing?.PasserId, existing?.PasserName, existing?.ReceiverId, existing?.ReceiverName,
            existing?.RusherId, existing?.RusherName);

        teamBox.SelectionChanged += (_, _) =>
        {
            string? SelectedId(ComboBox box) => (box.SelectedItem as PlayerChoice)?.Player?.Id;
            string? SelectedName(ComboBox box) => (box.SelectedItem as PlayerChoice)?.Player?.Name;
            LoadPlayers(SelectedId(passerBox), SelectedName(passerBox), SelectedId(receiverBox), SelectedName(receiverBox),
                SelectedId(rusherBox), SelectedName(rusherBox));
            scoreTeamBox.SelectedIndex = teamBox.SelectedIndex;
        };
        scoringBox.Checked += (_, _) =>
        {
            if (int.TryParse(pointsBox.Text.Trim(), out var points) && points <= 0 && scoreTypeBox.SelectedItem is ScoreChoice choice)
                pointsBox.Text = choice.Option.Points.ToString();
        };
        scoreTypeBox.SelectionChanged += (_, _) =>
        {
            if (scoringBox.IsChecked == true && scoreTypeBox.SelectedItem is ScoreChoice choice)
                pointsBox.Text = choice.Option.Points.ToString();
        };

        AddPair(0, "Team", teamBox, "Play type", playTypeBox);
        AddPair(1, "Period", periodBox, "Clock (MM:SS)", clockBox);
        AddPair(2, "Down", downBox, "Distance", distanceBox);
        AddPair(3, "Yards gained", yardsBox, "Air/pass yards", airBox);
        AddPair(4, "Yards after catch", yacBox, "Rusher", rusherBox);
        AddPair(5, "Passer", passerBox, "Receiver", receiverBox);
        AddPair(6, "", scoringBox, "Points", pointsBox);
        AddPair(7, "Scoring team", scoreTeamBox, "Score type", scoreTypeBox);

        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var descLabel = MakeLabel("Description");
        Grid.SetRow(descLabel, 8);
        Grid.SetColumn(descLabel, 0);
        form.Children.Add(descLabel);
        Grid.SetRow(descriptionBox, 8);
        Grid.SetColumn(descriptionBox, 1);
        Grid.SetColumnSpan(descriptionBox, 3);
        descriptionBox.Margin = new Thickness(0, 0, 0, 6);
        form.Children.Add(descriptionBox);

        var error = new TextBlock
        {
            Foreground = dangerBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
            Visibility = Visibility.Collapsed
        };
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(error, 9);
        Grid.SetColumn(error, 0);
        Grid.SetColumnSpan(error, 4);
        form.Children.Add(error);
        root.Children.Add(form);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        Button DialogButton(string text, bool primary, bool isDefault = false, bool isCancel = false)
        {
            var button = new Button
            {
                Content = text,
                MinHeight = 32,
                Padding = new Thickness(14, 5, 14, 5),
                Margin = new Thickness(6, 0, 0, 0),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                BorderThickness = new Thickness(1),
                Background = primary ? accentBrush : altBrush,
                Foreground = primary ? accentText : textBrush,
                BorderBrush = borderBrush,
                Cursor = System.Windows.Input.Cursors.Hand,
                IsDefault = isDefault,
                IsCancel = isCancel
            };
            return button;
        }

        bool TryInt(TextBox box, string label, int min, int max, bool optional, out int value)
        {
            var text = box.Text.Trim();
            if (text.Length == 0 && optional) { value = 0; return true; }
            if (!int.TryParse(text, out value) || value < min || value > max)
            {
                error.Text = $"{label} must be a whole number from {min} to {max}.";
                error.Visibility = Visibility.Visible;
                box.Focus();
                box.SelectAll();
                return false;
            }
            return true;
        }

        bool TryClock(TextBox box, out int seconds)
        {
            seconds = 0;
            var parts = box.Text.Trim().Split(':');
            if (parts.Length != 2
                || !int.TryParse(parts[0].Trim(), out var minutes) || minutes < 0 || minutes > 99
                || !int.TryParse(parts[1].Trim(), out var secs) || secs < 0 || secs > 59)
            {
                error.Text = "Clock must be MM:SS (for example 07:30).";
                error.Visibility = Visibility.Visible;
                box.Focus();
                box.SelectAll();
                return false;
            }
            seconds = minutes * 60 + secs;
            return true;
        }

        var addButton = DialogButton(existing is not null ? "Save Play" : "Add Play", true, isDefault: true);
        var cancelButton = DialogButton("Cancel", false, isCancel: true);
        addButton.Click += (_, _) =>
        {
            error.Visibility = Visibility.Collapsed;
            if (_engine is null) return;
            if (!TryInt(periodBox, "Period", 1, 99, false, out var period)) return;
            if (!TryClock(clockBox, out var clock)) return;
            if (!TryInt(downBox, "Down", 0, 4, true, out var down)) return;
            if (!TryInt(distanceBox, "Distance", 0, 99, true, out var distance)) return;
            if (!TryInt(airBox, "Air/pass yards", 0, 999, true, out var airYards)) return;
            if (!TryInt(yacBox, "Yards after catch", 0, 999, true, out var yac)) return;
            int yards;
            if (yardsBox.Text.Trim().Length == 0) yards = airYards + yac;
            else if (!TryInt(yardsBox, "Yards gained", -999, 999, false, out yards)) return;

            var homeHasBall = teamBox.SelectedItem is TeamChoice { Home: true };
            var scoring = scoringBox.IsChecked == true;
            var scoringHome = scoreTeamBox.SelectedItem is TeamChoice { Home: true };
            var scorePoints = 0;
            var scoreType = "";
            if (scoring)
            {
                if (!TryInt(pointsBox, "Points", 1, 99, false, out scorePoints))
                {
                    if (string.IsNullOrWhiteSpace(error.Text)) error.Text = "Points must be greater than 0.";
                    error.Visibility = Visibility.Visible;
                    return;
                }
                scoreType = (scoreTypeBox.SelectedItem as ScoreChoice)?.Option.Type ?? "Score";
            }

            var passer = (passerBox.SelectedItem as PlayerChoice)?.Player;
            var receiver = (receiverBox.SelectedItem as PlayerChoice)?.Player;
            var rusher = (rusherBox.SelectedItem as PlayerChoice)?.Player;
            var play = new GamePlayRecord
            {
                Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
                Sequence = existing?.Sequence ?? 0,
                Period = period,
                ClockSeconds = clock,
                HomeHasBall = homeHasBall,
                Down = down,
                Distance = distance,
                PlayType = playTypeBox.SelectedItem as string ?? "Other",
                YardsGained = yards,
                YardsAtLeast = existing is not null && existing.YardsAtLeast && yards == existing.YardsGained,
                AirYards = airYards,
                YardsAfterCatch = yac,
                PasserId = passer?.Id ?? "",
                PasserName = passer?.Record ?? "",
                ReceiverId = receiver?.Id ?? "",
                ReceiverName = receiver?.Record ?? "",
                RusherId = rusher?.Id ?? "",
                RusherName = rusher?.Record ?? "",
                IsScoring = scoring,
                ScoringHome = scoringHome,
                Points = scorePoints,
                ScoreType = scoreType,
                Description = descriptionBox.Text.Trim(),
                RecordedAt = existing?.RecordedAt ?? DateTimeOffset.Now
            };
            if (existing is not null)
            {
                if (!_engine.UpdateGamePlay(play))
                {
                    error.Text = "That play is no longer in the game.";
                    error.Visibility = Visibility.Visible;
                    return;
                }
            }
            else _engine.RecordGamePlay(play);
            if (System.Windows.Interop.ComponentDispatcher.IsThreadModal) window.DialogResult = true;
            else window.Close();
        };
        cancelButton.Click += (_, _) =>
        {
            if (System.Windows.Interop.ComponentDispatcher.IsThreadModal) window.DialogResult = false;
            else window.Close();
        };
        buttons.Children.Add(addButton);
        buttons.Children.Add(cancelButton);
        root.Children.Add(buttons);

        window.Content = root;
        var owner = Window.GetWindow(this);
        if (owner is not null && owner.IsLoaded)
        {
            window.Owner = owner;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        window.ShowDialog();
    }

    // ---------- drive and team stat dialogs ----------

    Window CreateStatDialog(string title, string heading, string description, double width,
        out Grid form, out StackPanel root, out TextBlock error)
    {
        var window = new Window
        {
            Title = title,
            Width = width,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 12
        };
        RosterPalette.Apply(_theme, window.Resources);
        var panelBrush = window.Resources["RosterPanelBrush"] as Brush ?? Brushes.Black;
        var textBrush = window.Resources["RosterTextBrush"] as Brush ?? Brushes.White;
        var mutedBrush = window.Resources["RosterMutedBrush"] as Brush ?? Brushes.Gray;
        var dangerBrush = window.Resources["RosterDangerBrush"] as Brush ?? Brushes.OrangeRed;
        window.Background = panelBrush;
        window.Foreground = textBrush;

        root = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
        root.Children.Add(new TextBlock
        {
            Text = heading,
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Foreground = textBrush,
            Margin = new Thickness(0, 0, 0, 2)
        });
        root.Children.Add(new TextBlock
        {
            Text = description,
            FontSize = 11,
            Foreground = mutedBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });
        form = new Grid();
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        error = new TextBlock
        {
            Foreground = dangerBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6),
            Visibility = Visibility.Collapsed
        };
        return window;
    }

    static TextBox DialogBox(Window window, string text, int maxLength = 100)
    {
        var inputBrush = window.Resources["RosterInputBrush"] as Brush ?? Brushes.Black;
        var textBrush = window.Resources["RosterTextBrush"] as Brush ?? Brushes.White;
        var borderBrush = window.Resources["RosterBorderBrush"] as Brush ?? Brushes.Gray;
        return new TextBox
        {
            Text = text,
            MinHeight = 28,
            Padding = new Thickness(6, 3, 6, 3),
            Background = inputBrush,
            Foreground = textBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CaretBrush = textBrush,
            MaxLength = maxLength
        };
    }

    static ComboBox DialogCombo(Window window)
    {
        var inputBrush = window.Resources["RosterInputBrush"] as Brush ?? Brushes.Black;
        var surfaceBrush = window.Resources["RosterSurfaceBrush"] as Brush ?? Brushes.Black;
        var textBrush = window.Resources["RosterTextBrush"] as Brush ?? Brushes.White;
        var borderBrush = window.Resources["RosterBorderBrush"] as Brush ?? Brushes.Gray;
        var combo = new ComboBox
        {
            MinHeight = 28,
            Padding = new Thickness(6, 2, 6, 2),
            Background = inputBrush,
            Foreground = textBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1)
        };
        var itemStyle = new Style(typeof(ComboBoxItem));
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, textBrush));
        itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, surfaceBrush));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 4, 8, 4)));
        combo.ItemContainerStyle = itemStyle;
        return combo;
    }

    static TextBlock DialogLabel(Window window, string text)
    {
        var mutedBrush = window.Resources["RosterMutedBrush"] as Brush ?? Brushes.Gray;
        return new TextBlock
        {
            Text = text,
            Foreground = mutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 8),
            TextWrapping = TextWrapping.Wrap
        };
    }

    static void AddDialogPair(Window window, Grid form, int rowIndex, string label1, FrameworkElement field1,
        string? label2, FrameworkElement? field2)
    {
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var l1 = DialogLabel(window, label1);
        Grid.SetRow(l1, rowIndex);
        Grid.SetColumn(l1, 0);
        form.Children.Add(l1);
        Grid.SetRow(field1, rowIndex);
        Grid.SetColumn(field1, 1);
        field1.Margin = new Thickness(0, 0, 12, 8);
        form.Children.Add(field1);
        if (label2 is not null && field2 is not null)
        {
            var l2 = DialogLabel(window, label2);
            Grid.SetRow(l2, rowIndex);
            Grid.SetColumn(l2, 2);
            form.Children.Add(l2);
            Grid.SetRow(field2, rowIndex);
            Grid.SetColumn(field2, 3);
            field2.Margin = new Thickness(0, 0, 0, 8);
            form.Children.Add(field2);
        }
    }

    static Button DialogButton(Window window, string text, bool primary, bool isDefault = false, bool isCancel = false)
    {
        var textBrush = window.Resources["RosterTextBrush"] as Brush ?? Brushes.White;
        var altBrush = window.Resources["RosterSurfaceAltBrush"] as Brush ?? Brushes.Black;
        var borderBrush = window.Resources["RosterBorderBrush"] as Brush ?? Brushes.Gray;
        var accentBrush = window.Resources["RosterAccentBrush"] as Brush ?? Brushes.LimeGreen;
        var accentText = window.Resources["RosterAccentTextBrush"] as Brush ?? Brushes.Black;
        return new Button
        {
            Content = text,
            MinHeight = 32,
            Padding = new Thickness(14, 5, 14, 5),
            Margin = new Thickness(6, 0, 0, 0),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            BorderThickness = new Thickness(1),
            Background = primary ? accentBrush : altBrush,
            Foreground = primary ? accentText : textBrush,
            BorderBrush = borderBrush,
            Cursor = System.Windows.Input.Cursors.Hand,
            IsDefault = isDefault,
            IsCancel = isCancel
        };
    }

    static bool TryDialogInt(TextBox box, string label, int min, int max, TextBlock error, out int value)
    {
        if (!int.TryParse(box.Text.Trim(), out value) || value < min || value > max)
        {
            error.Text = $"{label} must be a whole number from {min} to {max}.";
            error.Visibility = Visibility.Visible;
            box.Focus();
            box.SelectAll();
            return false;
        }
        return true;
    }

    static bool TryDialogClock(TextBox box, string label, TextBlock error, out double seconds)
    {
        seconds = 0;
        var parts = box.Text.Trim().Split(':');
        if (parts.Length != 2
            || !int.TryParse(parts[0].Trim(), out var minutes) || minutes < 0 || minutes > 999
            || !int.TryParse(parts[1].Trim(), out var secs) || secs < 0 || secs > 59)
        {
            error.Text = $"{label} must be MM:SS (for example 07:30).";
            error.Visibility = Visibility.Visible;
            box.Focus();
            box.SelectAll();
            return false;
        }
        seconds = minutes * 60 + secs;
        return true;
    }

    static void ShowDialogWindow(Window window, Window owner, FrameworkElement content)
    {
        window.Content = content;
        if (owner is not null && owner.IsLoaded)
        {
            window.Owner = owner;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        window.ShowDialog();
    }

    void ShowDriveDialog(GameDriveRecord? existing = null)
    {
        if (_engine is null) return;
        var state = _engine.State;
        var analytics = _engine.Analytics;
        var window = CreateStatDialog(existing is not null ? "Edit Drive" : "Add Drive",
            existing is not null ? "Edit drive" : "Record a drive",
            "Drive totals and time of possession fill in while Auto is on. Editing or adding a drive saves your numbers as edited; that drive is not overwritten by automatic updates. The clock and possession boxes are MM:SS.",
            650, out var form, out var root, out var error);

        var teamBox = DialogCombo(window);
        var teamChoices = new[]
        {
            new TeamChoice(true, $"Home · {TeamName(state, true)}"),
            new TeamChoice(false, $"Visitors · {TeamName(state, false)}")
        };
        teamBox.ItemsSource = teamChoices;
        teamBox.SelectedIndex = existing is not null ? (existing.HomeHasBall ? 0 : 1) : (state.HomePossession ? 0 : 1);

        var nextSequence = analytics.Drives.Count == 0 ? Math.Max(1, analytics.CurrentDrive)
            : Math.Max(analytics.Drives.Max(drive => drive.Sequence), analytics.CurrentDrive) + (existing is null ? 1 : 0);
        var sequenceBox = DialogBox(window, (existing?.Sequence ?? Math.Max(1, nextSequence)).ToString(), 3);
        var startPeriodBox = DialogBox(window, Math.Max(1, existing?.StartPeriod ?? state.Period).ToString(), 3);
        var startClockBox = DialogBox(window, FormatClock(existing?.StartClockSeconds ?? Math.Max(0, state.ClockSeconds)), 6);
        var endPeriodBox = DialogBox(window, Math.Max(1, existing?.EndPeriod ?? state.Period).ToString(), 3);
        var endClockBox = DialogBox(window, FormatClock(existing?.EndClockSeconds ?? Math.Max(0, state.ClockSeconds)), 6);
        var possessionBox = DialogBox(window, GameStatCalculator.FormatPossession(existing?.PossessionSeconds ?? 0), 6);
        var playsBox = DialogBox(window, (existing?.Plays ?? 0).ToString(), 4);
        var yardsBox = DialogBox(window, (existing?.Yards ?? 0).ToString(), 6);
        var passBox = DialogBox(window, (existing?.PassingYards ?? 0).ToString(), 6);
        var rushBox = DialogBox(window, (existing?.RushingYards ?? 0).ToString(), 6);
        var resultBox = DialogCombo(window);
        resultBox.IsEditable = true;
        resultBox.ItemsSource = new[] { "Touchdown", "Field Goal", "Punt", "Turnover", "Downs", "End of Half", "End of Game", "Other" };
        resultBox.Text = existing?.Result ?? "";
        var notesBox = DialogBox(window, existing?.Notes ?? "", 180);

        AddDialogPair(window, form, 0, "Team", teamBox, "Drive number", sequenceBox);
        AddDialogPair(window, form, 1, "Start period", startPeriodBox, "Start clock", startClockBox);
        AddDialogPair(window, form, 2, "End period", endPeriodBox, "End clock", endClockBox);
        AddDialogPair(window, form, 3, "Possession (MM:SS)", possessionBox, "Plays", playsBox);
        AddDialogPair(window, form, 4, "Total yards", yardsBox, "Passing yards", passBox);
        AddDialogPair(window, form, 5, "Rushing yards", rushBox, "Result", resultBox);
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var notesLabel = DialogLabel(window, "Notes");
        Grid.SetRow(notesLabel, 6);
        Grid.SetColumn(notesLabel, 0);
        form.Children.Add(notesLabel);
        Grid.SetRow(notesBox, 6);
        Grid.SetColumn(notesBox, 1);
        Grid.SetColumnSpan(notesBox, 3);
        notesBox.Margin = new Thickness(0, 0, 0, 6);
        form.Children.Add(notesBox);
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(error, 7);
        Grid.SetColumn(error, 0);
        Grid.SetColumnSpan(error, 4);
        form.Children.Add(error);
        root.Children.Add(form);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var saveButton = DialogButton(window, existing is not null ? "Save Drive" : "Add Drive", true, isDefault: true);
        var cancelButton = DialogButton(window, "Cancel", false, isCancel: true);
        saveButton.Click += (_, _) =>
        {
            error.Visibility = Visibility.Collapsed;
            if (_engine is null) return;
            if (!TryDialogInt(sequenceBox, "Drive number", 1, 999, error, out var sequence)) return;
            if (!TryDialogInt(startPeriodBox, "Start period", 1, 99, error, out var startPeriod)) return;
            if (!TryDialogClock(startClockBox, "Start clock", error, out var startClock)) return;
            if (!TryDialogInt(endPeriodBox, "End period", 1, 99, error, out var endPeriod)) return;
            if (!TryDialogClock(endClockBox, "End clock", error, out var endClock)) return;
            if (!TryDialogClock(possessionBox, "Possession", error, out var possession)) return;
            if (!TryDialogInt(playsBox, "Plays", 0, 999, error, out var plays)) return;
            if (!TryDialogInt(yardsBox, "Total yards", -9999, 9999, error, out var yards)) return;
            if (!TryDialogInt(passBox, "Passing yards", -9999, 9999, error, out var passYards)) return;
            if (!TryDialogInt(rushBox, "Rushing yards", -9999, 9999, error, out var rushYards)) return;
            var record = new GameDriveRecord
            {
                Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
                Sequence = sequence,
                HomeHasBall = teamBox.SelectedItem is TeamChoice { Home: true },
                StartPeriod = startPeriod,
                StartClockSeconds = (int)Math.Round(startClock),
                EndPeriod = endPeriod,
                EndClockSeconds = (int)Math.Round(endClock),
                PossessionSeconds = possession,
                Plays = plays,
                Yards = yards,
                PassingYards = passYards,
                RushingYards = rushYards,
                Result = (resultBox.Text ?? "").Trim(),
                Notes = notesBox.Text.Trim(),
                ManualEdited = true
            };
            if (!_engine.SaveDrive(record))
            {
                error.Text = "The drive could not be saved.";
                error.Visibility = Visibility.Visible;
                return;
            }
            if (System.Windows.Interop.ComponentDispatcher.IsThreadModal) window.DialogResult = true;
            else window.Close();
        };
        cancelButton.Click += (_, _) =>
        {
            if (System.Windows.Interop.ComponentDispatcher.IsThreadModal) window.DialogResult = false;
            else window.Close();
        };
        buttons.Children.Add(saveButton);
        buttons.Children.Add(cancelButton);
        root.Children.Add(buttons);
        ShowDialogWindow(window, Window.GetWindow(this), root);
    }

    void ShowTeamStatsDialog()
    {
        if (_engine is null) return;
        var state = _engine.State;
        var analytics = _engine.Analytics;
        var window = CreateStatDialog("Edit Team Stats", "Edit team stats",
            "Correct the displayed team totals by hand: total yards, turnovers, drives, plays and time of possession. Possession is MM:SS. Per-period rows and the drives list still come from plays, recorded possession and saved drives.",
            620, out var form, out var root, out var error);
        form.ColumnDefinitions.Clear();
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var homeHeader = DialogLabel(window, $"Home · {TeamName(state, true)}");
        homeHeader.FontWeight = FontWeights.Bold;
        var awayHeader = DialogLabel(window, $"Visitors · {TeamName(state, false)}");
        awayHeader.FontWeight = FontWeights.Bold;
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(homeHeader, 0);
        Grid.SetColumn(homeHeader, 1);
        form.Children.Add(homeHeader);
        Grid.SetRow(awayHeader, 0);
        Grid.SetColumn(awayHeader, 2);
        form.Children.Add(awayHeader);

        var homeYards = DialogBox(window, state.HomeYards.ToString(), 6);
        var awayYards = DialogBox(window, state.AwayYards.ToString(), 6);
        var homeTurnovers = DialogBox(window, state.HomeTurnovers.ToString(), 5);
        var awayTurnovers = DialogBox(window, state.AwayTurnovers.ToString(), 5);
        var homeDrives = DialogBox(window, analytics.HomeDrives.ToString(), 5);
        var awayDrives = DialogBox(window, analytics.AwayDrives.ToString(), 5);
        var homePlays = DialogBox(window, analytics.HomePlays.ToString(), 5);
        var awayPlays = DialogBox(window, analytics.AwayPlays.ToString(), 5);
        var homePossession = DialogBox(window, GameStatCalculator.FormatPossession(analytics.HomePossessionSeconds), 7);
        var awayPossession = DialogBox(window, GameStatCalculator.FormatPossession(analytics.AwayPossessionSeconds), 7);

        void AddStatRow(int row, string label, FrameworkElement homeField, FrameworkElement awayField)
        {
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var caption = DialogLabel(window, label);
            Grid.SetRow(caption, row);
            Grid.SetColumn(caption, 0);
            form.Children.Add(caption);
            Grid.SetRow(homeField, row);
            Grid.SetColumn(homeField, 1);
            homeField.Margin = new Thickness(0, 0, 12, 8);
            form.Children.Add(homeField);
            Grid.SetRow(awayField, row);
            Grid.SetColumn(awayField, 2);
            awayField.Margin = new Thickness(0, 0, 0, 8);
            form.Children.Add(awayField);
        }

        AddStatRow(1, "Total yards", homeYards, awayYards);
        AddStatRow(2, "Turnovers", homeTurnovers, awayTurnovers);
        AddStatRow(3, "Drives", homeDrives, awayDrives);
        AddStatRow(4, "Plays", homePlays, awayPlays);
        AddStatRow(5, "Time of possession (MM:SS)", homePossession, awayPossession);
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(error, 6);
        Grid.SetColumn(error, 0);
        Grid.SetColumnSpan(error, 3);
        form.Children.Add(error);
        root.Children.Add(form);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var saveButton = DialogButton(window, "Save Stats", true, isDefault: true);
        var cancelButton = DialogButton(window, "Cancel", false, isCancel: true);
        saveButton.Click += (_, _) =>
        {
            error.Visibility = Visibility.Collapsed;
            if (_engine is null) return;
            if (!TryDialogInt(homeYards, "Home total yards", 0, 9999, error, out var hy)) return;
            if (!TryDialogInt(awayYards, "Visitors total yards", 0, 9999, error, out var ay)) return;
            if (!TryDialogInt(homeTurnovers, "Home turnovers", 0, 9999, error, out var hto)) return;
            if (!TryDialogInt(awayTurnovers, "Visitors turnovers", 0, 9999, error, out var ato)) return;
            if (!TryDialogInt(homeDrives, "Home drives", 0, 999, error, out var hd)) return;
            if (!TryDialogInt(awayDrives, "Visitors drives", 0, 999, error, out var ad)) return;
            if (!TryDialogInt(homePlays, "Home plays", 0, 9999, error, out var hp)) return;
            if (!TryDialogInt(awayPlays, "Visitors plays", 0, 9999, error, out var ap)) return;
            if (!TryDialogClock(homePossession, "Home time of possession", error, out var hposs)) return;
            if (!TryDialogClock(awayPossession, "Visitors time of possession", error, out var aposs)) return;
            if (!_engine.SetTeamStats(hy, ay, hto, ato, hd, ad, hp, ap, hposs, aposs))
            {
                error.Text = "The team stats could not be saved.";
                error.Visibility = Visibility.Visible;
                return;
            }
            if (System.Windows.Interop.ComponentDispatcher.IsThreadModal) window.DialogResult = true;
            else window.Close();
        };
        cancelButton.Click += (_, _) =>
        {
            if (System.Windows.Interop.ComponentDispatcher.IsThreadModal) window.DialogResult = false;
            else window.Close();
        };
        buttons.Children.Add(saveButton);
        buttons.Children.Add(cancelButton);
        root.Children.Add(buttons);
        ShowDialogWindow(window, Window.GetWindow(this), root);
    }

    // ---------- formatting helpers ----------

    static string[] PlayTypes(string? sportId) => (sportId ?? "").ToLowerInvariant() switch
    {
        "football" => ["Pass", "Run", "Sack", "Punt", "Field Goal", "Touchdown", "Extra Point", "Safety", "Other"],
        "basketball" => ["2-Pointer", "3-Pointer", "Free Throw", "Field Goal", "Other"],
        "soccer" => ["Goal", "Shot", "Assist", "Other"],
        "baseball" => ["Single", "Double", "Triple", "Home Run", "Walk", "Strikeout", "Other"],
        _ => ["Play", "Score", "Other"]
    };

    string HomeTeam() => TeamFor(true);
    string AwayTeam() => TeamFor(false);

    string TeamFor(bool home)
    {
        var state = _engine?.State;
        if (state is null) return home ? "HOME" : "AWAY";
        var abbreviation = home ? state.HomeAbbreviation : state.AwayAbbreviation;
        if (!string.IsNullOrWhiteSpace(abbreviation)) return abbreviation.Trim();
        var name = home ? state.HomeTeam : state.AwayTeam;
        return string.IsNullOrWhiteSpace(name) ? (home ? "HOME" : "AWAY") : name.Trim();
    }

    static string TeamName(GameState state, bool home)
    {
        var name = (home ? state.HomeTeam : state.AwayTeam) ?? "";
        name = name.Trim();
        var abbreviation = ((home ? state.HomeAbbreviation : state.AwayAbbreviation) ?? "").Trim();
        if (name.Length == 0) name = home ? "Home" : "Visitors";
        return abbreviation.Length > 0 && !string.Equals(name, abbreviation, StringComparison.OrdinalIgnoreCase)
            ? $"{name} ({abbreviation})"
            : name;
    }

    string PeriodText(GameState state, int? periodOverride = null)
    {
        var period = Math.Max(1, periodOverride ?? state.Period);
        var label = (state.PeriodLabel ?? "").Trim();
        return label.Length > 0 ? $"{label} {period}" : $"Period {period}";
    }

    static string FormatClock(int totalSeconds)
    {
        totalSeconds = Math.Max(0, totalSeconds);
        var minutes = totalSeconds / 60;
        var seconds = totalSeconds % 60;
        return $"{minutes:00}:{seconds:00}";
    }

    static string DownText(int down) => down switch
    {
        1 => "1st",
        2 => "2nd",
        3 => "3rd",
        4 => "4th",
        _ => $"{down}th"
    };

    static string YardsText(int yards, bool atLeast = false) => atLeast
        ? $">={Math.Max(0, yards)} yds"
        : yards > 0 ? $"+{yards} yds" : yards < 0 ? $"{yards} yds" : "0 yds";

    static string FirstNonEmpty(params string?[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? "";

    Brush ResourceBrush(string key) => Resources[key] as Brush ?? Brushes.Transparent;
}
