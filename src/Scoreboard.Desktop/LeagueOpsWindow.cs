using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Stage 3 league operations desk: officiating review cases and evidence, the data overlay
/// engine, auto highlights and approvals, federated multi-venue operations, and compliance and
/// reporting. All state lives in the LeagueOpsStore (league-ops.json), with changes recorded in
/// its history and shared through Work Together's windows section.
/// Built in code with the operator theme brushes.
/// </summary>
public sealed class LeagueOpsWindow : Window
{
    readonly LeagueOpsStore _store;
    readonly OperationsStore? _operations;
    readonly ScorebugCatalog _catalog;
    readonly GameEngine _engine;
    readonly VenueEngine _venue;
    readonly string _theme;

    readonly TextBlock _status = new()
    {
        FontSize = 11,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(2, 6, 2, 0)
    };
    readonly StackPanel _tabBar = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
    readonly Grid _pageHost = new();
    readonly Dictionary<string, (Button Button, UIElement Page)> _pages = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Action> _refreshers = new(StringComparer.OrdinalIgnoreCase);
    string _activePage = "Officiating";
    bool _loading;

    // Officiating controls
    readonly TextBox _reviewerName = InputBox("Reviewer or official name");
    readonly ComboBox _reviewerRole = ThemedCombo("Reviewer role");
    readonly StackPanel _reviewerList = new();
    readonly TextBox _caseTitle = InputBox("Case title");
    readonly TextBox _caseCameras = InputBox("Synced camera names, separated by commas");
    readonly ListBox _caseList = ThemedList();
    readonly TextBlock _caseDetail = Text("", 11, muted: true);
    readonly TextBox _syncFrame = InputBox("Shared review frame");
    readonly TextBox _syncCamera = InputBox("Primary angle / camera");
    readonly TextBox _decision = InputBox("Decision (for example Confirmed, Overturned, Stands)");
    readonly TextBox _ruleReference = InputBox("Rule reference");
    readonly StackPanel _markList = new();
    readonly TextBox _markFrame = InputBox("Frame");
    readonly TextBox _markCamera = InputBox("Camera");
    readonly TextBox _markX = InputBox("X position in design space");
    readonly TextBox _markY = InputBox("Y position in design space");
    readonly TextBox _markTool = InputBox("Tool (pen, line, zone, spot)");
    readonly TextBox _markColor = InputBox("Mark color, for example #FFFFD400");
    readonly TextBox _markNote = InputBox("Review note");
    readonly TextBox _evidenceFolder = InputBox("Evidence export folder");
    readonly TextBlock _evidenceResult = Text("No evidence exported yet.", 11, muted: true);
    readonly CheckBox _gatewayEnabled = new() { Content = "Gateway enabled" };
    readonly TextBox _gatewayEndpoint = InputBox("Central replay center gateway URL");
    readonly TextBox _gatewayVenue = InputBox("Venue id");
    readonly TextBox _gatewayToken = InputBox("Shared gateway token");
    readonly TextBox _gatewayRetry = InputBox("Retry seconds");
    readonly ListBox _outboxList = ThemedList();
    EvidencePackage? _lastPackage;

    // Data overlay controls
    readonly TextBox _ingestSource = InputBox("Source name");
    readonly ComboBox _ingestKind = ThemedCombo("Source kind: Tracking, Scoreboard or League");
    readonly TextBox _ingestValues = InputBox("Readings, one key=value per line or separated by semicolons");
    readonly TextBox _overlayKey = InputBox("Field key, used as {{DATA:KEY}}");
    readonly TextBox _overlayLabel = InputBox("Field label");
    readonly TextBox _overlayValue = InputBox("Field value");
    readonly TextBox _overlaySource = InputBox("Source name for this field");
    readonly TextBox _overlayRule = InputBox("Validation rule: empty, nonempty, number, integer, bool, range:min:max or regex:pattern");
    readonly TextBox _overlayConfidence = InputBox("Base confidence 0..1");
    readonly ListBox _overlayFieldsList = ThemedList();
    readonly ListBox _overlayReadingsList = ThemedList();

    // Highlights controls
    readonly TextBox _highlightLabel = InputBox("Highlight label");
    readonly TextBox _highlightClip = InputBox("Clip path");
    readonly TextBox _highlightEvent = InputBox("Event type: ScoringPlay, Replay, PGM or Manual");
    readonly TextBox _highlightTags = InputBox("Tags, separated by commas");
    readonly ListBox _highlightList = ThemedList();
    readonly TextBox _highlightRejectReason = InputBox("Reason when rejecting");
    readonly ComboBox _highlightTarget = ThemedCombo("Export target");
    readonly TextBox _highlightFolder = InputBox("Export destination folder");
    readonly TextBox _rightsName = InputBox("Rights tag name");
    readonly CheckBox _rightsBlocked = new() { Content = "Blocked" };
    readonly CheckBox _rightsApproval = new() { Content = "Needs approval" };
    readonly ListBox _rightsList = ThemedList();
    readonly ListBox _highlightExports = ThemedList();

    // Federation controls
    readonly TextBox _localVenueId = InputBox("Local venue id");
    readonly TextBox _localVenueName = InputBox("Local venue name");
    readonly TextBox _venueName = InputBox("Remote venue name");
    readonly TextBox _venueUrl = InputBox("Remote venue URL");
    readonly TextBox _venueToken = InputBox("Remote venue token");
    readonly TextBox _venueCameras = InputBox("Cameras, separated by commas");
    readonly TextBox _venueDesks = InputBox("Desks, separated by commas");
    readonly CheckBox _venueView = new() { Content = "View", IsChecked = true };
    readonly CheckBox _venueReview = new() { Content = "Review", IsChecked = true };
    readonly CheckBox _venueControl = new() { Content = "Control" };
    readonly CheckBox _venuePublish = new() { Content = "Publish" };
    readonly CheckBox _venueEnabled = new() { Content = "Enabled", IsChecked = true };
    readonly ListBox _venueList = ThemedList();
    readonly TextBox _packageName = InputBox("Shared show package name");
    readonly TextBox _packageFolder = InputBox("Folder holding the show files");
    readonly TextBox _packagePaths = InputBox("Relative file paths, one per line");
    readonly ListBox _packageList = ThemedList();
    readonly TextBox _journalMachine = InputBox("Machine name");
    readonly TextBox _journalKind = InputBox("Event kind, for example Failover, Promotion, Recovery");
    readonly TextBox _journalDetail = InputBox("Detail");
    readonly ListBox _journalList = ThemedList();
    readonly TextBox _recoveryFolder = InputBox("Offline recovery folder");
    readonly TextBox _recoveryFile = InputBox("Offline recovery file to apply");
    readonly TextBlock _federationResult = Text("", 11, muted: true);

    // Compliance controls
    readonly ComboBox _profilePicker = ThemedCombo("League rule profile");
    readonly ComboBox _controlKind = ThemedCombo("Hold or blackout");
    readonly TextBox _controlScope = InputBox("Scope: All, Display:<id>, Channel:<id>, Layout:<id> or Sponsor:<name>");
    readonly TextBox _controlReason = InputBox("Reason");
    readonly TextBox _controlHours = InputBox("Hours until release; 0 = until manually released");
    readonly ListBox _controlList = ThemedList();
    readonly TextBox _incidentKind = InputBox("Incident kind, for example Alert, Violation, Halt or Review");
    readonly TextBox _incidentSeverity = InputBox("Severity: Info, Warning or Critical");
    readonly TextBox _incidentDetail = InputBox("Incident detail");
    readonly TextBox _incidentMachine = InputBox("Machine");
    readonly ListBox _incidentList = ThemedList();
    readonly TextBox _incidentResolution = InputBox("How the incident was resolved");
    readonly ListBox _reportList = ThemedList();
    readonly TextBlock _reportResult = Text("No report built yet.", 11, muted: true);

    sealed record RowItem(string Label, object Value)
    {
        public override string ToString() => Label;
    }

    public LeagueOpsWindow(LeagueOpsStore store, OperationsStore? operations, ScorebugCatalog catalog,
        GameEngine engine, VenueEngine venue, string theme)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _operations = operations;
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _venue = venue ?? throw new ArgumentNullException(nameof(venue));
        _theme = theme;

        DataOverlayEngine.Active = _store.State.Overlay;

        Title = "ScorePlus — League Operations";
        Width = 1280;
        Height = 860;
        MinWidth = 980;
        MinHeight = 680;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        SetResourceReference(BackgroundProperty, "OperatorPanelBrush");
        SetResourceReference(ForegroundProperty, "OperatorTextBrush");

        Defaults();
        Content = BuildRoot();
        ThemeManager.Apply(this, theme);
        ShowPage("Officiating");
        RefreshAll();
        _store.Saved += OnStoreChanged;
        Closed += (_, _) => _store.Saved -= OnStoreChanged;
    }

    /// <summary>Compact line for the Control Room card.</summary>
    public static string ControlRoomStatus(LeagueOpsStore? store)
    {
        if (store is null) return "not attached";
        var state = store.State;
        var openCases = state.Officiating.Cases.Count(candidate =>
            !string.Equals(candidate.Status, "Decided", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(candidate.Status, "Exported", StringComparison.OrdinalIgnoreCase));
        var now = DateTimeOffset.Now;
        var readings = state.Overlay.Evaluate(now);
        var fields = readings.Count;
        var ok = readings.Count(reading => reading.State == OverlayValidation.Ok);
        var pending = state.Highlights.Candidates.Count(candidate => candidate.Status == HighlightStatus.Pending);
        var venues = state.Federation.Registry.Venues.Count;
        var holds = state.Compliance.ActiveControls(now).Count;
        return $"{openCases} open case{(openCases == 1 ? "" : "s")} · overlay {ok}/{fields} OK · {pending} highlights pending · {venues} venue{(venues == 1 ? "" : "s")} · {holds} hold{(holds == 1 ? "" : "s")}";
    }

    void Defaults()
    {
        if (string.IsNullOrWhiteSpace(_caseTitle.Text)) _caseTitle.Text = $"Review · {_engine.State.GameName}";
        if (string.IsNullOrWhiteSpace(_caseCameras.Text)) _caseCameras.Text = "Camera 1, Camera 2";
        if (string.IsNullOrWhiteSpace(_markFrame.Text)) _markFrame.Text = "0";
        if (string.IsNullOrWhiteSpace(_markCamera.Text)) _markCamera.Text = "Camera 1";
        if (string.IsNullOrWhiteSpace(_markX.Text)) _markX.Text = "640";
        if (string.IsNullOrWhiteSpace(_markY.Text)) _markY.Text = "360";
        if (string.IsNullOrWhiteSpace(_markTool.Text)) _markTool.Text = "pen";
        if (string.IsNullOrWhiteSpace(_markColor.Text)) _markColor.Text = "#FFFFD400";
        if (string.IsNullOrWhiteSpace(_evidenceFolder.Text)) _evidenceFolder.Text = AppPaths.Combine("evidence");
        if (string.IsNullOrWhiteSpace(_gatewayRetry.Text)) _gatewayRetry.Text = "30";
        if (string.IsNullOrWhiteSpace(_ingestSource.Text)) _ingestSource.Text = "League data";
        if (string.IsNullOrWhiteSpace(_ingestValues.Text)) _ingestValues.Text = "WinProb=72.5; HomePossession=1";
        if (string.IsNullOrWhiteSpace(_overlayKey.Text)) _overlayKey.Text = "WinProb";
        if (string.IsNullOrWhiteSpace(_overlayLabel.Text)) _overlayLabel.Text = "Win probability";
        if (string.IsNullOrWhiteSpace(_overlaySource.Text)) _overlaySource.Text = "League data";
        if (string.IsNullOrWhiteSpace(_overlayConfidence.Text)) _overlayConfidence.Text = "1";
        if (string.IsNullOrWhiteSpace(_highlightEvent.Text)) _highlightEvent.Text = "PGM";
        if (string.IsNullOrWhiteSpace(_highlightFolder.Text)) _highlightFolder.Text = AppPaths.Combine("highlights");
        if (string.IsNullOrWhiteSpace(_localVenueId.Text)) _localVenueId.Text = _store.State.Federation.Registry.LocalVenueId;
        if (string.IsNullOrWhiteSpace(_localVenueName.Text)) _localVenueName.Text = _store.State.Federation.Registry.LocalVenueName;
        if (string.IsNullOrWhiteSpace(_packageFolder.Text)) _packageFolder.Text = AppPaths.Root;
        if (string.IsNullOrWhiteSpace(_packagePaths.Text)) _packagePaths.Text = "scorebug.json" + Environment.NewLine + "venue.json";
        if (string.IsNullOrWhiteSpace(_journalMachine.Text)) _journalMachine.Text = _store.State.Federation.Journal.LocalMachine;
        if (string.IsNullOrWhiteSpace(_recoveryFolder.Text)) _recoveryFolder.Text = AppPaths.Combine("federation");
        if (string.IsNullOrWhiteSpace(_controlScope.Text)) _controlScope.Text = "All";
        if (string.IsNullOrWhiteSpace(_controlHours.Text)) _controlHours.Text = "0";
        if (string.IsNullOrWhiteSpace(_incidentKind.Text)) _incidentKind.Text = "Review";
        if (string.IsNullOrWhiteSpace(_incidentSeverity.Text)) _incidentSeverity.Text = "Info";

        _reviewerRole.ItemsSource = Enum.GetValues<ReviewerRole>();
        _reviewerRole.SelectedItem = ReviewerRole.Reviewer;
        _ingestKind.ItemsSource = new[] { "Tracking", "Scoreboard", "League" };
        _ingestKind.SelectedIndex = 0;
        _highlightTarget.ItemsSource = Enum.GetValues<HighlightExportTarget>();
        _highlightTarget.SelectedIndex = 0;
        _profilePicker.ItemsSource = LeagueRuleProfiles.Profiles;
        _controlKind.ItemsSource = Enum.GetValues<ContentControlKind>();
        _controlKind.SelectedIndex = 0;
    }

    void OnStoreChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(OnStoreChanged)); return; }
        DataOverlayEngine.Active = _store.State.Overlay;
        RefreshAll();
    }

    UIElement BuildRoot()
    {
        var root = new Grid { Margin = new Thickness(20, 16, 20, 14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new StackPanel();
        var title = Text("LEAGUE OPERATIONS", 18, bold: true);
        title.Margin = new Thickness(0, 0, 0, 2);
        heading.Children.Add(title);
        heading.Children.Add(Text("Stage 3 · officiating review, data overlay, auto highlights, multi-venue cloud operations and compliance reports.", 11, muted: true));
        Grid.SetRow(heading, 0);
        root.Children.Add(heading);

        _pages["Officiating"] = (TabButton("OFFICIATING"), BuildOfficiatingPage());
        _pages["Data Overlay"] = (TabButton("DATA OVERLAY"), BuildOverlayPage());
        _pages["Highlights"] = (TabButton("HIGHLIGHTS"), BuildHighlightsPage());
        _pages["Federation"] = (TabButton("FEDERATION"), BuildFederationPage());
        _pages["Compliance"] = (TabButton("COMPLIANCE"), BuildCompliancePage());
        foreach (var pair in _pages) _tabBar.Children.Add(pair.Value.Button);
        Grid.SetRow(_tabBar, 1);
        root.Children.Add(_tabBar);

        foreach (var pair in _pages)
        {
            pair.Value.Page.Visibility = Visibility.Collapsed;
            _pageHost.Children.Add(pair.Value.Page);
        }
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _pageHost
        };
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);

        var footer = new Border
        {
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 10, 0, 0),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7)
        };
        footer.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        var footerPanel = new StackPanel();
        footerPanel.Children.Add(_status);
        footer.Child = footerPanel;
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);
        return root;
    }

    Button TabButton(string label)
    {
        var button = new Button
        {
            Content = label,
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            MinHeight = 32,
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 6, 0)
        };
        button.SetResourceReference(Control.BackgroundProperty, "OperatorSurfaceBrush");
        button.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        button.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        button.Click += (_, _) => ShowPage(label);
        return button;
    }

    void ShowPage(string name)
    {
        if (!_pages.ContainsKey(name)) return;
        _activePage = name;
        foreach (var pair in _pages)
        {
            pair.Value.Page.Visibility = string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible : Visibility.Collapsed;
            pair.Value.Button.FontWeight = string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)
                ? FontWeights.ExtraBold : FontWeights.Bold;
            pair.Value.Button.Opacity = string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase) ? 1 : 0.8;
        }
        if (_refreshers.TryGetValue(name, out var refresh)) refresh();
    }

    void RefreshAll()
    {
        DataOverlayEngine.Active = _store.State.Overlay;
        foreach (var refresh in _refreshers.Values) refresh();
        if (_refreshers.TryGetValue(_activePage, out var active)) active();
    }

    string Actor => string.IsNullOrWhiteSpace(_reviewerName.Text) ? "Local operator" : _reviewerName.Text.Trim();

    void Run(string action, string detail, Action change)
    {
        try
        {
            change();
            _store.Record(action, detail);
            _store.Save();
            DataOverlayEngine.Active = _store.State.Overlay;
            RefreshAll();
            _status.Text = $"OK · {action}{(detail.Length == 0 ? "" : " · " + detail)}";
        }
        catch (Exception ex)
        {
            _status.Text = $"ERROR · {action} · {ex.Message}";
        }
    }

    // ── Officiating review workspace ────────────────────────────────────────────────────────

    UIElement BuildOfficiatingPage()
    {
        var page = new StackPanel();
        page.Children.Add(Card("REVIEWERS AND ROLES", "Add reviewers and choose what each role can do: mark, decide, export evidence, manage reviewers or use the gateway.", Wrap(
            _reviewerName, _reviewerRole, Primary("ADD REVIEWER", (_, _) => Run("Add reviewer", _reviewerName.Text,
                () => _store.State.Officiating.EnsureReviewer(_reviewerName.Text, SelectedRole()))),
            _reviewerList)));

        page.Children.Add(Card("REVIEW CASES", "Open a case for the current game. A case holds the synced angles, frame-accurate marks, decision and rule reference.",
            VStack(_caseTitle, Wrap(Text("SYNCED CAMERAS", 10, bold: true), _caseCameras,
                Primary("OPEN CASE", (_, _) => Run("Open case", _caseTitle.Text, () =>
                    _store.State.Officiating.OpenCase(_engine.State.GameId, _engine.State.GameName, _caseTitle.Text, Actor,
                        SplitList(_caseCameras.Text), DateTimeOffset.Now)))),
                _caseList, _caseDetail,
                Wrap(Text("SYNC FRAME", 10, bold: true), _syncFrame, _syncCamera,
                    Btn("SYNC ANGLES", (_, _) => WithSelectedCase((c, by) =>
                        _store.State.Officiating.Sync(c.Id, ParseInt(_syncFrame.Text), _syncCamera.Text, by)))))));

        page.Children.Add(Card("MARKS AND DECISION", "Add frame-accurate marks for the selected case, then record the decision and rule reference.",
            VStack(Wrap(Text("FRAME", 10, bold: true), _markFrame, _markCamera, _markX, _markY, _markTool, _markColor),
                Wrap(_markNote, Btn("ADD MARK", (_, _) => WithSelectedCase((c, by) =>
                    _store.State.Officiating.AddMark(c.Id, ParseInt(_markFrame.Text), _markCamera.Text,
                        ParseDouble(_markX.Text), ParseDouble(_markY.Text), _markTool.Text, _markColor.Text, _markNote.Text, by, DateTimeOffset.Now)))),
                _markList,
                Wrap(_decision, _ruleReference, Btn("RECORD DECISION", (_, _) => WithSelectedCase((c, by) =>
                    _store.State.Officiating.Decide(c.Id, _decision.Text, _ruleReference.Text, by, DateTimeOffset.Now)))))));

        page.Children.Add(Card("PROTECTED EVIDENCE AND CENTRAL GATEWAY", "Export the case with SHA-256 digests and send a signed envelope to a centralized replay center; submissions queue offline and retry.",
            VStack(Wrap(Text("EXPORT FOLDER", 10, bold: true), _evidenceFolder,
                    Primary("EXPORT EVIDENCE", (_, _) => ExportEvidence()),
                    Btn("VERIFY LAST EXPORT", (_, _) => VerifyEvidence())),
                _evidenceResult,
                Wrap(_gatewayEnabled, _gatewayEndpoint, _gatewayVenue, _gatewayToken, Text("RETRY S", 10, bold: true), _gatewayRetry,
                    Btn("SAVE GATEWAY", (_, _) => SaveGateway())),
                Wrap(Primary("SUBMIT EVIDENCE TO GATEWAY", (_, _) => SubmitEvidence()),
                    Btn("MARK SELECTED SENT", (_, _) => MarkSent())),
                _outboxList)));

        _caseList.SelectionChanged += (_, _) => ShowSelectedCase();
        _refreshers["Officiating"] = RefreshOfficiating;
        RefreshOfficiating();
        return page;
    }

    ReviewerRole SelectedRole() => _reviewerRole.SelectedItem is ReviewerRole role ? role : ReviewerRole.Reviewer;

    void RefreshOfficiating()
    {
        var ws = _store.State.Officiating;
        Fill(_reviewerList, ws.Reviewers.Select(reviewer => (FrameworkElement)Text(
            $"{reviewer.Name} · {reviewer.Role}{(reviewer.Active ? "" : " · OFF")}", 11)));

        var caseId = (_caseList.SelectedItem as RowItem)?.Value as string;
        var rows = ws.Cases.Select(c => new RowItem($"{c.Title} · {c.Status} · {c.Marks.Count} mark{(c.Marks.Count == 1 ? "" : "s")} · {c.OpenedBy}", c.Id)).ToList();
        _caseList.ItemsSource = rows;
        var selected = rows.FirstOrDefault(row => string.Equals((string)row.Value, caseId, StringComparison.OrdinalIgnoreCase));
        if (selected is not null) _caseList.SelectedItem = selected;
        else if (rows.Count > 0) _caseList.SelectedIndex = 0;
        ShowSelectedCase();

        _gatewayEnabled.IsChecked = ws.Gateway.Enabled;
        if (!_gatewayEndpoint.IsKeyboardFocusWithin) _gatewayEndpoint.Text = ws.Gateway.Endpoint;
        if (!_gatewayVenue.IsKeyboardFocusWithin) _gatewayVenue.Text = ws.Gateway.VenueId;
        if (!_gatewayToken.IsKeyboardFocusWithin) _gatewayToken.Text = ws.Gateway.SharedToken;
        if (!_gatewayRetry.IsKeyboardFocusWithin) _gatewayRetry.Text = ws.Gateway.RetrySeconds.ToString(CultureInfo.InvariantCulture);
        _outboxList.ItemsSource = ws.Gateway.Outbox.Select(item => new RowItem(
            $"{item.Status} · {item.CreatedAt:HH:mm:ss} · attempts {item.Attempts}{(string.IsNullOrWhiteSpace(item.LastError) ? "" : " · " + item.LastError)}", item.Id)).ToList();
        _outboxList.DisplayMemberPath = null;
    }

    void ShowSelectedCase()
    {
        var selected = SelectedCase();
        if (selected is null)
        {
            _caseDetail.Text = "No case selected. Open a case above.";
            _markList.Children.Clear();
            return;
        }
        _caseDetail.Text = $"CASE {selected.Title} · {selected.Status} · opened {selected.OpenedAt:g} by {selected.OpenedBy} · angles: {string.Join(", ", selected.Cameras)}"
            + (selected.Decision.Length == 0 ? "" : $" · decision: {selected.Decision} ({selected.DecisionBy}) · rule {selected.RuleReference}");
        if (!_syncFrame.IsKeyboardFocusWithin) _syncFrame.Text = selected.SyncFrame.ToString(CultureInfo.InvariantCulture);
        if (!_syncCamera.IsKeyboardFocusWithin) _syncCamera.Text = selected.SyncCamera;
        Fill(_markList, selected.Marks.Select(mark => (FrameworkElement)Text(
            $"#{mark.Frame} · {mark.Camera} · ({mark.X:0},{mark.Y:0}) · {mark.Tool} · {mark.Note} · by {mark.CreatedBy} at {mark.CreatedAt:HH:mm:ss}", 10)));
    }

    OfficiatingCase? SelectedCase()
    {
        var id = (_caseList.SelectedItem as RowItem)?.Value as string;
        return id is null ? null : _store.State.Officiating.Cases.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    void WithSelectedCase(Action<OfficiatingCase, string> action)
    {
        var selected = SelectedCase();
        if (selected is null) { _status.Text = "Choose a case first."; return; }
        Run("Review update", selected.Title, () => action(selected, Actor));
    }

    void ExportEvidence()
    {
        var selected = SelectedCase();
        if (selected is null) { _status.Text = "Choose a case first."; return; }
        Run("Export evidence", selected.Title, () =>
        {
            Directory.CreateDirectory(_evidenceFolder.Text.Trim());
            _lastPackage = _store.State.Officiating.ExportEvidence(selected.Id, _evidenceFolder.Text.Trim(), Actor, DateTimeOffset.Now);
            _evidenceResult.Text = $"Exported · {Path.GetFileName(_lastPackage.ManifestPath)} · digest {ShortHash(_lastPackage.Digest)} · {_lastPackage.Protection}";
        });
    }

    void VerifyEvidence()
    {
        if (_lastPackage is null) { _status.Text = "Export evidence first."; return; }
        try
        {
            var ok = _store.State.Officiating.VerifyEvidence(_lastPackage);
            _evidenceResult.Text = ok ? $"VERIFIED · {Path.GetFileName(_lastPackage.ManifestPath)} · digest {ShortHash(_lastPackage.Digest)}"
                : $"VERIFY FAILED · {Path.GetFileName(_lastPackage.ManifestPath)} no longer matches its digest";
            _status.Text = _evidenceResult.Text;
        }
        catch (Exception ex) { _status.Text = $"ERROR · Verify evidence · {ex.Message}"; }
    }

    void SaveGateway()
    {
        Run("Save gateway", _gatewayEndpoint.Text, () =>
        {
            var gateway = _store.State.Officiating.Gateway;
            gateway.Enabled = _gatewayEnabled.IsChecked == true;
            gateway.Endpoint = _gatewayEndpoint.Text.Trim();
            gateway.VenueId = _gatewayVenue.Text.Trim();
            gateway.SharedToken = _gatewayToken.Text;
            gateway.RetrySeconds = Math.Max(5, ParseInt(_gatewayRetry.Text, 30));
        });
    }

    void SubmitEvidence()
    {
        if (_lastPackage is null) { _status.Text = "Export evidence first."; return; }
        Run("Submit evidence", _lastPackage.Id, () =>
        {
            var submission = _store.State.Officiating.SubmitToGateway(_lastPackage, DateTimeOffset.Now);
            _status.Text = submission is null ? "Gateway is disabled or has no endpoint; set it up and save first."
                : $"QUEUED · {submission.Status} · signed envelope for {Path.GetFileName(_lastPackage.ManifestPath)}";
        });
    }

    void MarkSent()
    {
        var id = (_outboxList.SelectedItem as RowItem)?.Value as string;
        if (id is null) { _status.Text = "Choose an outbox item first."; return; }
        Run("Gateway submission", id, () => _store.State.Officiating.MarkGatewaySent(id, DateTimeOffset.Now, ""));
    }

    // ── Data overlay engine ────────────────────────────────────────────────────────────────

    UIElement BuildOverlayPage()
    {
        var page = new StackPanel();
        page.Children.Add(Card("INGEST DATA", "Read tracking, scoreboard or league data into overlay fields. Values are validated, tagged with their source time and given a confidence level.",
            VStack(Wrap(_ingestSource, _ingestKind, Primary("INGEST READINGS", (_, _) => IngestOverlay())), _ingestValues,
                Text("Layout tokens: {{DATA:KEY}} prints the value; {{DATA_CONFIDENCE}} prints the lowest confidence across fields; {{DATA_CONFIDENCE:KEY}} prints that field's indicator (for example ● HIGH, ▲ STALE, ○ MISSING).", 10, muted: true))));

        page.Children.Add(Card("FIELDS", "Add or update one field with its validation rule and base confidence.",
            VStack(Wrap(Text("KEY", 10, bold: true), _overlayKey, _overlayLabel, _overlayValue),
                Wrap(Text("SOURCE", 10, bold: true), _overlaySource, Text("RULE", 10, bold: true), _overlayRule, Text("BASE CONF", 10, bold: true), _overlayConfidence,
                    Primary("UPSERT FIELD", (_, _) => UpsertField())),
                _overlayFieldsList)));

        page.Children.Add(Card("LIVE READINGS", "Validation, source timestamp, confidence and indicator for every field right now.",
            VStack(Wrap(Btn("REFRESH READINGS", (_, _) => RefreshOverlay()), Text("Confidence: HIGH at or above 0.8, MEDIUM at or above 0.5, otherwise LOW. Readings become STALE after their source's stale-after window.", 10, muted: true)),
                _overlayReadingsList)));

        _refreshers["Data Overlay"] = RefreshOverlay;
        RefreshOverlay();
        return page;
    }

    void IngestOverlay()
    {
        Run("Ingest data", _ingestSource.Text, () =>
        {
            var readings = new List<KeyValuePair<string, string>>();
            foreach (var line in _ingestValues.Text.Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var split = line.IndexOf('=');
                if (split <= 0) continue;
                var key = line[..split].Trim();
                var value = line[(split + 1)..].Trim();
                if (key.Length > 0) readings.Add(new KeyValuePair<string, string>(key, value));
            }
            if (readings.Count == 0) throw new InvalidOperationException("Enter at least one key=value reading.");
            var kind = _ingestKind.SelectedItem as string ?? "League";
            _store.State.Overlay.Ingest(_ingestSource.Text.Trim(), kind, readings, DateTimeOffset.Now);
        });
    }

    void UpsertField()
    {
        Run("Upsert overlay field", _overlayKey.Text, () =>
        {
            var key = _overlayKey.Text.Trim();
            if (key.Length == 0) throw new InvalidOperationException("Enter a field key.");
            var sourceName = _overlaySource.Text.Trim();
            if (sourceName.Length == 0) sourceName = _ingestSource.Text.Trim();
            var source = _store.State.Overlay.Sources.FirstOrDefault(s => string.Equals(s.Name, sourceName, StringComparison.OrdinalIgnoreCase))
                ?? _store.State.Overlay.EnsureSource(sourceName.Length == 0 ? "Manual" : sourceName, "Manual", "");
            var confidence = Math.Clamp(ParseDouble(_overlayConfidence.Text, 1), 0, 1);
            _store.State.Overlay.SetField(key, string.IsNullOrWhiteSpace(_overlayLabel.Text) ? key : _overlayLabel.Text.Trim(),
                _overlayValue.Text.Trim(), source.Id, DateTimeOffset.Now, confidence, _overlayRule.Text.Trim());
        });
    }

    void RefreshOverlay()
    {
        var engine = _store.State.Overlay;
        DataOverlayEngine.Active = engine;
        _overlayFieldsList.ItemsSource = engine.Fields.Select(field => new RowItem(
            $"{field.Key} · {field.Label} = {field.Value} · rule {(field.ValidationRule.Length == 0 ? "any" : field.ValidationRule)} · base conf {field.Confidence:0.##} · source {engine.Sources.FirstOrDefault(s => s.Id == field.SourceId)?.Name ?? field.SourceId}",
            field.Key)).ToList();
        _overlayReadingsList.ItemsSource = engine.Evaluate(DateTimeOffset.Now).Select(reading => new RowItem(
            $"{reading.Indicator} · {reading.Key} = {(string.IsNullOrEmpty(reading.Value) ? "—" : reading.Value)} · {reading.StateLabel}"
            + (string.IsNullOrWhiteSpace(reading.Message) ? "" : $" · {reading.Message}")
            + (reading.SourceTimestamp is { } at ? $" · source {at:HH:mm:ss}" : " · no source time")
            + $" · confidence {reading.Confidence:0.00} ({reading.ConfidenceLabel})", reading.Key)).ToList();
    }

    // ── Auto highlights and publishing ─────────────────────────────────────────────────────

    UIElement BuildHighlightsPage()
    {
        var page = new StackPanel();
        page.Children.Add(Card("DETECT AND SUBMIT", "Detect highlight candidates from the review library's plays and scoring events, or submit a replay/PGM event by hand.",
            VStack(Wrap(Primary("DETECT FROM PLAYS", (_, _) => DetectHighlights()),
                    Text("New candidates start pending. Rights tags mark a clip cleared, needing approval, or blocked.", 10, muted: true)),
                Wrap(_highlightLabel, _highlightClip, _highlightEvent, _highlightTags,
                    Btn("SUBMIT EVENT", (_, _) => SubmitHighlightEvent())))));

        page.Children.Add(Card("APPROVAL QUEUE", "Choose a candidate, then approve it, reject it with a reason or export an approved clip to Social, Stream or Archive.",
            VStack(_highlightList,
                Wrap(Text("TARGET", 10, bold: true), _highlightTarget, _highlightFolder,
                    Primary("APPROVE", (_, _) => ApproveHighlight()),
                    Btn("REJECT", (_, _) => RejectHighlight()),
                    Primary("EXPORT APPROVED", (_, _) => ExportHighlight())),
                _highlightRejectReason)));

        page.Children.Add(Card("RIGHTS TAGS", "Tag rules applied to every candidate's tags while it is approved and exported.",
            VStack(Wrap(_rightsName, _rightsBlocked, _rightsApproval, Btn("ADD RIGHTS TAG", (_, _) => AddRightsTag())), _rightsList)));

        page.Children.Add(Card("EXPORTS", "Each approved export writes a manifest and copies the clip into the target folder.",
            VStack(_highlightExports)));

        _refreshers["Highlights"] = RefreshHighlights;
        RefreshHighlights();
        return page;
    }

    void DetectHighlights()
    {
        Run("Detect highlights", "review library", () =>
        {
            var document = ReviewHub.Current?.Snapshot() ?? new ReviewLibraryDocument();
            var before = _store.State.Highlights.Candidates.Count;
            _store.State.Highlights.DetectFromPlays(document.Plays, DateTimeOffset.Now);
            var added = Math.Max(0, _store.State.Highlights.Candidates.Count - before);
            _status.Text = $"DETECTED · {added} new candidate{(added == 1 ? "" : "s")} from {document.Plays.Count} play{(document.Plays.Count == 1 ? "" : "s")}";
        });
    }

    void SubmitHighlightEvent()
    {
        Run("Submit highlight event", _highlightLabel.Text, () =>
        {
            var label = _highlightLabel.Text.Trim();
            if (label.Length == 0) throw new InvalidOperationException("Enter a highlight label.");
            _store.State.Highlights.SubmitEvent(_engine.State.GameId, _engine.State.GameName, label, _highlightClip.Text.Trim(),
                string.IsNullOrWhiteSpace(_highlightEvent.Text) ? "Manual" : _highlightEvent.Text.Trim(),
                SplitList(_highlightTags.Text), DateTimeOffset.Now);
        });
    }

    HighlightCandidate? SelectedHighlight() =>
        (_highlightList.SelectedItem as RowItem)?.Value as HighlightCandidate;

    void ApproveHighlight()
    {
        var candidate = SelectedHighlight();
        if (candidate is null) { _status.Text = "Choose a highlight candidate first."; return; }
        Run("Approve highlight", candidate.Label, () => _store.State.Highlights.Approve(candidate.Id, Actor, DateTimeOffset.Now));
    }

    void RejectHighlight()
    {
        var candidate = SelectedHighlight();
        if (candidate is null) { _status.Text = "Choose a highlight candidate first."; return; }
        Run("Reject highlight", candidate.Label, () => _store.State.Highlights.Reject(candidate.Id, Actor, _highlightRejectReason.Text.Trim(), DateTimeOffset.Now));
    }

    void ExportHighlight()
    {
        var candidate = SelectedHighlight();
        if (candidate is null) { _status.Text = "Choose a highlight candidate first."; return; }
        Run("Export highlight", candidate.Label, () =>
        {
            var target = _highlightTarget.SelectedItem is HighlightExportTarget kind ? kind : HighlightExportTarget.Archive;
            var folder = _highlightFolder.Text.Trim();
            if (folder.Length == 0) throw new InvalidOperationException("Enter an export folder.");
            Directory.CreateDirectory(folder);
            _store.State.Highlights.Export(candidate.Id, target, folder, Actor, DateTimeOffset.Now);
            var export = _store.State.Highlights.Exports.LastOrDefault();
            _status.Text = export is null ? $"EXPORTED · {target}" : $"EXPORTED · {target} · {export.ManifestPath}";
        });
    }

    void AddRightsTag()
    {
        Run("Add rights tag", _rightsName.Text, () =>
        {
            var name = _rightsName.Text.Trim();
            if (name.Length == 0) throw new InvalidOperationException("Enter a rights tag name.");
            _store.State.Highlights.AddRightsTag(new HighlightRightsTag
            {
                Name = name,
                Blocked = _rightsBlocked.IsChecked == true,
                RequiresApproval = _rightsApproval.IsChecked == true
            });
        });
    }

    void RefreshHighlights()
    {
        var queue = _store.State.Highlights;
        var selectedId = SelectedHighlight()?.Id;
        var rows = queue.Candidates.Select(candidate => new RowItem(
            $"{candidate.Label} · {candidate.Status} · rights {candidate.Rights} · {candidate.EventType}{(candidate.Tags.Count > 0 ? " · " + string.Join(", ", candidate.Tags) : "")}",
            candidate)).ToList();
        _highlightList.ItemsSource = rows;
        var selected = rows.FirstOrDefault(row => (row.Value as HighlightCandidate)?.Id == selectedId);
        if (selected is not null) _highlightList.SelectedItem = selected;
        else if (rows.Count > 0) _highlightList.SelectedIndex = 0;
        _rightsList.ItemsSource = queue.Rights.Select(tag => new RowItem(
            $"{tag.Name}{(tag.Blocked ? " · BLOCKED" : "")}{(tag.RequiresApproval ? " · needs approval" : "")}", tag.Name)).ToList();
        _highlightExports.ItemsSource = queue.Exports.Select(export => new RowItem(
            $"{export.Target} · {export.At:g} · {export.By} · {export.ManifestPath}", export.Id)).ToList();
        if (!string.IsNullOrWhiteSpace(queue.LastError)) _status.Text = $"HIGHLIGHTS · {queue.LastError}";
    }

    // ── Multi-venue cloud operations ───────────────────────────────────────────────────────

    UIElement BuildFederationPage()
    {
        var page = new StackPanel();
        page.Children.Add(Card("LOCAL VENUE AND REGISTRY", "Name this venue, then register remote venues with their cameras, desks and permissions.",
            VStack(Wrap(Text("LOCAL ID", 10, bold: true), _localVenueId, Text("NAME", 10, bold: true), _localVenueName,
                    Btn("SAVE LOCAL VENUE", (_, _) => SaveLocalVenue())),
                Wrap(_venueName, _venueUrl, _venueToken, _venueCameras, _venueDesks),
                Wrap(_venueView, _venueReview, _venueControl, _venuePublish, _venueEnabled,
                    Btn("REGISTER VENUE", (_, _) => RegisterVenue())),
                _venueList)));

        page.Children.Add(Card("SHARED SHOW PACKAGES", "Build a digest-verified package from the show files, write its manifest and verify it later.",
            VStack(Wrap(_packageName, _packageFolder, Primary("PUBLISH PACKAGE", (_, _) => PublishPackage())),
                _packagePaths,
                Wrap(Btn("VERIFY SELECTED PACKAGE", (_, _) => VerifyPackage())),
                _packageList)));

        page.Children.Add(Card("FAILOVER JOURNAL AND OFFLINE RECOVERY", "Append failover events, merge them deterministically, and write or apply an offline recovery snapshot.",
            VStack(Wrap(_journalMachine, _journalKind, _journalDetail, Btn("APPEND EVENT", (_, _) => AppendJournal())),
                _journalList,
                Wrap(Text("RECOVERY FOLDER", 10, bold: true), _recoveryFolder, Primary("WRITE OFFLINE RECOVERY", (_, _) => WriteRecovery())),
                Wrap(Text("RECOVERY FILE", 10, bold: true), _recoveryFile, Btn("RECOVER FROM FILE", (_, _) => RecoverOffline())),
                _federationResult)));

        _refreshers["Federation"] = RefreshFederation;
        RefreshFederation();
        return page;
    }

    void SaveLocalVenue()
    {
        Run("Save local venue", _localVenueName.Text, () =>
        {
            var registry = _store.State.Federation.Registry;
            registry.LocalVenueId = _localVenueId.Text.Trim();
            registry.LocalVenueName = _localVenueName.Text.Trim();
            registry.Normalize();
        });
    }

    void RegisterVenue()
    {
        Run("Register venue", _venueName.Text, () =>
        {
            if (string.IsNullOrWhiteSpace(_venueName.Text)) throw new InvalidOperationException("Enter the remote venue name.");
            _store.State.Federation.Registry.Register(new RemoteVenue
            {
                Name = _venueName.Text.Trim(),
                Url = _venueUrl.Text.Trim(),
                Token = _venueToken.Text.Trim(),
                Cameras = SplitList(_venueCameras.Text),
                Desks = SplitList(_venueDesks.Text),
                Permissions = new VenuePermissionSet
                {
                    View = _venueView.IsChecked == true,
                    Review = _venueReview.IsChecked == true,
                    Control = _venueControl.IsChecked == true,
                    Publish = _venuePublish.IsChecked == true
                },
                Enabled = _venueEnabled.IsChecked == true
            });
            _store.State.Federation.Registry.Normalize();
        });
    }

    void PublishPackage()
    {
        Run("Publish show package", _packageName.Text, () =>
        {
            var folder = _packageFolder.Text.Trim();
            if (folder.Length == 0 || !Directory.Exists(folder)) throw new InvalidOperationException("Enter an existing show folder.");
            var paths = _packagePaths.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(path => path.Trim()).Where(path => path.Length > 0).ToList();
            var name = string.IsNullOrWhiteSpace(_packageName.Text) ? $"show-{DateTime.Now:yyyyMMdd-HHmm}" : _packageName.Text.Trim();
            var package = _store.State.Federation.PublishPackage(name, folder, paths, Actor,
                _store.State.Federation.Registry.LocalVenueId.Length > 0 ? _store.State.Federation.Registry.LocalVenueId : "local",
                DateTimeOffset.Now);
            _federationResult.Text = $"PACKAGE · {package.Name} · {package.Files.Count} file{(package.Files.Count == 1 ? "" : "s")} · digest {ShortHash(package.Digest)}";
        });
    }

    void VerifyPackage()
    {
        var selected = (_packageList.SelectedItem as RowItem)?.Value as SharedShowPackage;
        if (selected is null) { _status.Text = "Choose a published package first."; return; }
        try
        {
            var ok = SharedShowPackageBuilder.Verify(selected, _packageFolder.Text.Trim(), out var message);
            _federationResult.Text = ok ? $"PACKAGE VERIFIED · {selected.Name} · {ShortHash(selected.Digest)}" : $"PACKAGE CHECK FAILED · {message}";
            _status.Text = _federationResult.Text;
        }
        catch (Exception ex) { _status.Text = $"ERROR · Verify package · {ex.Message}"; }
    }

    void AppendJournal()
    {
        Run("Append failover journal", _journalKind.Text, () =>
        {
            var journal = _store.State.Federation.Journal;
            var machine = string.IsNullOrWhiteSpace(_journalMachine.Text) ? Environment.MachineName : _journalMachine.Text.Trim();
            journal.LocalMachine = machine;
            journal.Append(string.IsNullOrWhiteSpace(_journalKind.Text) ? "Event" : _journalKind.Text.Trim(),
                _journalDetail.Text.Trim(), machine, DateTimeOffset.Now);
        });
    }

    void WriteRecovery()
    {
        Run("Write offline recovery", _recoveryFolder.Text, () =>
        {
            var folder = _recoveryFolder.Text.Trim();
            if (folder.Length == 0) throw new InvalidOperationException("Enter a recovery folder.");
            Directory.CreateDirectory(folder);
            var path = _store.State.Federation.WriteOfflineRecovery(folder, DateTimeOffset.Now);
            _recoveryFile.Text = path;
            _federationResult.Text = $"RECOVERY SNAPSHOT · {path}";
        });
    }

    void RecoverOffline()
    {
        Run("Recover from offline", _recoveryFile.Text, () =>
        {
            var path = _recoveryFile.Text.Trim();
            if (path.Length == 0 || !File.Exists(path)) throw new InvalidOperationException("Enter an existing recovery file.");
            var applied = _store.State.Federation.RecoverFromOffline(path, DateTimeOffset.Now);
            _federationResult.Text = applied ? $"RECOVERED · merged registry, packages and journal from {Path.GetFileName(path)}" : "Recovery file was not recognized.";
        });
    }

    void RefreshFederation()
    {
        var federation = _store.State.Federation;
        if (!_localVenueId.IsKeyboardFocusWithin) _localVenueId.Text = federation.Registry.LocalVenueId;
        if (!_localVenueName.IsKeyboardFocusWithin) _localVenueName.Text = federation.Registry.LocalVenueName;
        _venueList.ItemsSource = federation.Registry.Venues.Select(venue => new RowItem(venue.Summary, venue.Id)).ToList();
        _packageList.ItemsSource = federation.Packages.Select(package => new RowItem(
            $"{package.Name} · {package.Files.Count} file{(package.Files.Count == 1 ? "" : "s")} · digest {ShortHash(package.Digest)} · by {package.CreatedBy}", package)).ToList();
        _journalList.ItemsSource = federation.Journal.Entries.OrderByDescending(entry => entry.Sequence).Select(entry => new RowItem(
            $"#{entry.Sequence} · {entry.At:g} · {entry.Kind} · {entry.Detail} · {entry.Machine}", entry.Id)).ToList();
        if (!string.IsNullOrWhiteSpace(federation.LastError)) _status.Text = $"FEDERATION · {federation.LastError}";
    }

    // ── Compliance and reporting ───────────────────────────────────────────────────────────

    UIElement BuildCompliancePage()
    {
        var page = new StackPanel();
        page.Children.Add(Card("CONTENT HOLD AND BLACKOUT", "Choose the league rule profile and apply holds or blackouts to all boards or to a named target. Active controls are listed with their scope.",
            VStack(Wrap(Text("LEAGUE PROFILE", 10, bold: true), _profilePicker, Text("Every control is saved with the compliance document.", 10, muted: true)),
                Wrap(_controlKind, _controlScope, _controlReason, Text("HOURS", 10, bold: true), _controlHours,
                    Primary("ADD CONTROL", (_, _) => AddControl())),
                _controlList,
                Wrap(Btn("RELEASE SELECTED CONTROL", (_, _) => ReleaseControl())))));

        page.Children.Add(Card("INCIDENT LOG", "Record incidents with severity, machine and author, then resolve them with a note.",
            VStack(Wrap(_incidentKind, _incidentSeverity, _incidentDetail, _incidentMachine,
                    Btn("LOG INCIDENT", (_, _) => LogIncident())),
                _incidentList,
                Wrap(_incidentResolution, Btn("RESOLVE SELECTED INCIDENT", (_, _) => ResolveIncident())))));

        page.Children.Add(Card("POST-GAME OPERATIONS REPORT", "Build a report from the league profile, venue checklist, retention policy, active controls, incidents and the review library; save it as printable HTML.",
            VStack(Wrap(Primary("BUILD AND SAVE REPORT", (_, _) => BuildReport()),
                    Text("Reports are saved in the reports folder beside the show data.", 10, muted: true)),
                _reportResult, _reportList)));

        _profilePicker.SelectionChanged += (_, _) =>
        {
            if (_loading || _profilePicker.SelectedItem is not string profile) return;
            if (string.Equals(_store.State.Compliance.LeagueProfile, profile, StringComparison.Ordinal)) return;
            Run("League profile", profile, () => _store.State.Compliance.LeagueProfile = profile);
        };
        _refreshers["Compliance"] = RefreshCompliance;
        RefreshCompliance();
        return page;
    }

    void AddControl()
    {
        Run("Add content control", _controlScope.Text, () =>
        {
            var kind = _controlKind.SelectedItem is ContentControlKind selected ? selected : ContentControlKind.Hold;
            var scope = string.IsNullOrWhiteSpace(_controlScope.Text) ? "All" : _controlScope.Text.Trim();
            var hours = ParseDouble(_controlHours.Text, 0);
            var now = DateTimeOffset.Now;
            _store.State.Compliance.AddControl(kind, scope, _controlReason.Text.Trim(), Actor, now,
                hours > 0 ? now.AddHours(hours) : null);
        });
    }

    void ReleaseControl()
    {
        var id = (_controlList.SelectedItem as RowItem)?.Value as string;
        if (id is null) { _status.Text = "Choose a control first."; return; }
        Run("Release control", id, () => _store.State.Compliance.ReleaseControl(id, DateTimeOffset.Now));
    }

    void LogIncident()
    {
        Run("Log incident", _incidentKind.Text, () =>
        {
            var detail = _incidentDetail.Text.Trim();
            if (detail.Length == 0) throw new InvalidOperationException("Enter incident detail.");
            _store.State.Compliance.LogIncident(
                string.IsNullOrWhiteSpace(_incidentKind.Text) ? "Alert" : _incidentKind.Text.Trim(),
                string.IsNullOrWhiteSpace(_incidentSeverity.Text) ? "Info" : _incidentSeverity.Text.Trim(),
                detail,
                string.IsNullOrWhiteSpace(_incidentMachine.Text) ? Environment.MachineName : _incidentMachine.Text.Trim(),
                Actor, DateTimeOffset.Now);
        });
    }

    void ResolveIncident()
    {
        var id = (_incidentList.SelectedItem as RowItem)?.Value as string;
        if (id is null) { _status.Text = "Choose an incident first."; return; }
        Run("Resolve incident", id, () => _store.State.Compliance.ResolveIncident(id, _incidentResolution.Text.Trim(), DateTimeOffset.Now));
    }

    void BuildReport()
    {
        Run("Build operations report", _engine.State.GameName, () =>
        {
            var now = DateTimeOffset.Now;
            var report = _store.State.Compliance.BuildReport(
                _engine.State.GameId, _engine.State.GameName,
                ReviewHub.Current?.Snapshot(), _venue.Store.State, _operations?.State.House,
                Actor, now);
            var folder = AppPaths.Combine("reports");
            Directory.CreateDirectory(folder);
            var path = _store.State.Compliance.SaveReport(report, folder);
            _reportResult.Text = $"REPORT · {path}{Environment.NewLine}{report.Summary}";
        });
    }

    void RefreshCompliance()
    {
        var compliance = _store.State.Compliance;
        _loading = true;
        try
        {
            if (_profilePicker.SelectedItem as string != compliance.LeagueProfile)
            {
                var match = LeagueRuleProfiles.Profiles.FirstOrDefault(profile =>
                    string.Equals(profile, compliance.LeagueProfile, StringComparison.OrdinalIgnoreCase));
                _profilePicker.SelectedItem = match ?? LeagueRuleProfiles.Profiles[0];
            }
        }
        finally { _loading = false; }

        var now = DateTimeOffset.Now;
        var controlId = (_controlList.SelectedItem as RowItem)?.Value as string;
        var controls = compliance.Controls.Select(control => new RowItem(
            $"{control.Kind} · {control.Scope} · {(control.IsActive(now) ? "ACTIVE" : "released")} · {control.Reason}"
            + (control.Until is { } until ? $" · until {until:g}" : "")
            + $" · by {control.CreatedBy}", control.Id)).ToList();
        _controlList.ItemsSource = controls;
        var chosenControl = controls.FirstOrDefault(row => string.Equals(row.Value as string, controlId, StringComparison.OrdinalIgnoreCase));
        if (chosenControl is not null) _controlList.SelectedItem = chosenControl;

        var incidents = compliance.Incidents.OrderByDescending(incident => incident.At).Select(incident => new RowItem(
            $"{incident.At:g} · {incident.Severity} · {incident.Kind} · {incident.Status} · {incident.Detail} · {incident.Machine}", incident.Id)).ToList();
        _incidentList.ItemsSource = incidents;

        _reportList.ItemsSource = compliance.Reports.OrderByDescending(report => report.GeneratedAt).Select(report => new RowItem(
            $"{report.GeneratedAt:g} · {report.LeagueProfile} · {report.Summary}", report.Id)).ToList();
    }

    // ── Small UI helpers ───────────────────────────────────────────────────────────────────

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

    static TextBox InputBox(string tooltip, double width = 0)
    {
        var box = new TextBox
        {
            MinHeight = 28,
            MinWidth = width > 0 ? width : 120,
            ToolTip = tooltip,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 2, 6, 2)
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
            MinWidth = 130,
            ToolTip = tooltip,
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 2, 6, 2)
        };
        box.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        box.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        return box;
    }

    static ListBox ThemedList()
    {
        var list = new ListBox
        {
            MinHeight = 70,
            MaxHeight = 190,
            FontSize = 11,
            Margin = new Thickness(0, 4, 0, 4)
        };
        list.SetResourceReference(Control.BackgroundProperty, "OperatorInputBrush");
        list.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        list.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        return list;
    }

    static Button Btn(string label, RoutedEventHandler click) => ActionButton(label, click, primary: false);

    static Button Primary(string label, RoutedEventHandler click) => ActionButton(label, click, primary: true);

    static Button ActionButton(string label, RoutedEventHandler click, bool primary)
    {
        var button = new Button
        {
            Content = label,
            FontSize = 11,
            FontWeight = primary ? FontWeights.Bold : FontWeights.SemiBold,
            MinHeight = 30,
            Padding = new Thickness(11, 5, 11, 5),
            Margin = new Thickness(0, 2, 6, 2)
        };
        if (primary)
        {
            button.SetResourceReference(Control.BackgroundProperty, "Accent");
            button.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        }
        else
        {
            button.SetResourceReference(Control.BackgroundProperty, "OperatorSurfaceBrush");
            button.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        }
        button.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        button.Click += click;
        return button;
    }

    static WrapPanel Wrap(params UIElement[] children)
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
        foreach (var child in children)
        {
            if (child is FrameworkElement element) element.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(child);
        }
        return panel;
    }

    static StackPanel VStack(params UIElement[] children)
    {
        var panel = new StackPanel();
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    static Border Card(string title, string description, UIElement body)
    {
        var stack = new StackPanel();
        stack.Children.Add(Text(title, 12, bold: true));
        var hint = Text(description, 10, muted: true);
        hint.Margin = new Thickness(0, 1, 0, 8);
        stack.Children.Add(hint);
        stack.Children.Add(body);
        var card = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 10)
        };
        card.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");
        card.Child = stack;
        return card;
    }

    static void Fill(StackPanel panel, IEnumerable<FrameworkElement> children)
    {
        panel.Children.Clear();
        foreach (var child in children) panel.Children.Add(child);
    }

    static void Fill(StackPanel panel, IEnumerable<TextBlock> children)
    {
        panel.Children.Clear();
        foreach (var child in children) panel.Children.Add(child);
    }

    static List<string> SplitList(string? text) =>
        (text ?? "").Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(item => item.Trim()).Where(item => item.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    static int ParseInt(string? text, int fallback = 0) =>
        int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    static double ParseDouble(string? text, double fallback = 0) =>
        double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : fallback;

    static string ShortHash(string? digest)
    {
        var clean = (digest ?? "").Trim();
        return clean.Length <= 12 ? clean : clean[..12];
    }
}
