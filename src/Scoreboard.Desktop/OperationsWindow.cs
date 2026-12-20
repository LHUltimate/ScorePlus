using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Stage 8 in one window: who is signed in and what they did, which machine owns the show, the
/// versioned backups, every computer and display at a glance, the node rollout, and the rehearsal
/// switch. It owns no show state of its own — the game file, the venue document and the operations
/// document stay the only places a show lives.
/// </summary>
public sealed class OperationsWindow : Window
{
    static readonly List<OperationsWindow> OpenWindows = [];

    readonly ScorebugCatalog _catalog;
    readonly GameEngine _engine;
    readonly VenueEngine _venue;
    readonly OperationsStore _operations;
    readonly string _theme;
    readonly Func<IReadOnlyList<string>>? _snapshotFiles;
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Style? _tabStyle;
    readonly CollabLink? _collab;
    FailoverLink? _link;
    DateTimeOffset _monitorRefreshed = DateTimeOffset.MinValue;

    // Audit
    readonly ListBox _auditList = new() { Height = 250 };
    readonly TextBox _auditSearch = Field();
    readonly TextBox _auditTime = Field("19:42");
    readonly ComboBox _auditCategory = new() { MinHeight = 30 };
    readonly TextBlock _auditAnswer = Body("");
    // Failover
    readonly TextBlock _failoverText = Body("");
    readonly TextBox _machineBox = Field();
    readonly TextBox _peerBox = Field();
    readonly TextBox _portBox = Field();
    readonly TextBox _tokenBox = Field();
    readonly TextBox _leaseBox = Field();
    readonly CheckBox _failoverOn = new() { Content = "Failover on for this machine", Margin = new Thickness(0, 4, 0, 4) };
    readonly CheckBox _autoPromote = new() { Content = "Backup promotes itself when the lease expires", Margin = new Thickness(0, 0, 0, 4) };
    readonly ListBox _procedureList = new() { Height = 150 };
    // Work Together
    readonly TextBlock _collabText = Body("");
    readonly TextBox _collabMachineBox = Field();
    readonly TextBox _collabPortBox = Field();
    readonly TextBox _collabTokenBox = Field();
    readonly TextBox _collabPeersBox = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72, Margin = new Thickness(0, 0, 6, 4),
        Padding = new Thickness(6, 4, 6, 4), VerticalContentAlignment = VerticalAlignment.Top
    };
    readonly CheckBox _collabOn = new() { Content = "Work Together on for this machine", Margin = new Thickness(0, 4, 0, 4) };
    // Backups
    readonly ListBox _backupList = new() { Height = 210 };
    readonly TextBox _backupLabel = Field("Before the show");
    readonly TextBox _backupRetention = Field("20");
    readonly TextBlock _backupText = Body("");
    // Monitor
    readonly ListBox _monitorList = new() { Height = 300 };
    readonly TextBlock _monitorText = Body("");
    // Rollouts
    readonly ListBox _rolloutList = new() { Height = 132 };
    readonly ListBox _rolloutTargets = new() { Height = 132 };
    readonly TextBox _rolloutName = Field("Node update");
    readonly TextBox _rolloutVersion = Field("b1.3");
    readonly TextBox _rolloutHash = Field("");
    readonly TextBlock _rolloutText = Body("");
    // Rehearsal
    readonly TextBlock _rehearsalText = Body("");
    readonly ListBox _heldList = new() { Height = 260 };
    // Review failover (Stage 5)
    readonly TextBlock _reviewFailoverText = Body("");
    readonly CheckBox _reviewFailoverOn = new() { Content = "Review failover on for this machine", Margin = new Thickness(0, 4, 0, 4) };
    readonly TextBox _reviewPrimaryBox = Field();
    readonly TextBox _reviewBackupBox = Field();
    readonly TextBox _reviewLeaseBox = Field("8");
    readonly ListBox _reviewProcedureList = new() { Height = 120 };
    DateTimeOffset? _reviewRehearsalStarted;
    // Pre-show (Stage 5)
    readonly TextBlock _preShowText = Body("");
    readonly ListBox _preShowList = new() { Height = 220 };
    readonly TextBox _preShowBufferBox = Field("60");
    readonly TextBox _preShowDiskGbBox = Field("10");
    readonly CheckBox _preShowPermissions = new() { Content = "Permissions verified", IsChecked = true, Margin = new Thickness(0, 2, 0, 2) };
    readonly CheckBox _preShowLicences = new() { Content = "Licences verified", IsChecked = true, Margin = new Thickness(0, 2, 0, 2) };
    // Retention, archive and storage map (Stage 5)
    readonly ListBox _retentionRuleList = new() { Height = 120 };
    readonly ComboBox _retentionRuleKind = new() { MinHeight = 30, Width = 150 };
    readonly TextBox _retentionRuleValue = Field();
    readonly CheckBox _retentionRuleKeep = new() { Content = "Keep (protect matching items)", Margin = new Thickness(6, 0, 6, 0) };
    readonly ComboBox _archiveKind = new() { MinHeight = 30, Width = 150 };
    readonly TextBox _archiveFolder = Field();
    readonly CheckBox _archiveOn = new() { Content = "Archive tier on", Margin = new Thickness(0, 2, 0, 2) };
    readonly CheckBox _archiveBeforeDelete = new() { Content = "Archive matching items before deleting", Margin = new Thickness(0, 2, 0, 2) };
    readonly TextBox _quotaPercent = Field("85");
    readonly TextBlock _retentionText = Body("");
    readonly ListBox _retentionPreviewList = new() { Height = 170 };
    readonly TextBlock _archiveText = Body("");
    readonly TextBlock _storageText = Body("");
    readonly ListBox _storageList = new() { Height = 120 };
    // Multi-venue registry (Stage 5)
    readonly ListBox _venueList = new() { Height = 140 };
    readonly TextBox _localVenueNameBox = Field(Environment.MachineName);
    readonly TextBox _localVenueIdBox = Field();
    readonly TextBox _venueNameBox = Field();
    readonly TextBox _venueUrlBox = Field();
    readonly TextBox _venueCamerasBox = Field();
    readonly TextBox _venueDesksBox = Field();
    readonly CheckBox _venueOn = new() { Content = "Enabled", IsChecked = true, Margin = new Thickness(0, 2, 6, 2) };
    readonly CheckBox _venueView = new() { Content = "View", IsChecked = true, Margin = new Thickness(0, 2, 6, 2) };
    readonly CheckBox _venueReview = new() { Content = "Review", IsChecked = true, Margin = new Thickness(0, 2, 6, 2) };
    readonly CheckBox _venueControl = new() { Content = "Control", Margin = new Thickness(0, 2, 6, 2) };
    readonly CheckBox _venuePublish = new() { Content = "Publish", Margin = new Thickness(0, 2, 6, 2) };
    readonly TextBlock _venueText = Body("");
    readonly TextBlock _status = Body("");
    readonly TabControl _tabs = new();

    public OperationsWindow(ScorebugCatalog catalog, GameEngine engine, VenueEngine venue, OperationsStore operations,
        string theme = "Dark", Func<IReadOnlyList<string>>? snapshotFiles = null, CollabLink? collaboration = null)
    {
        _catalog = catalog;
        _engine = engine;
        _venue = venue;
        _operations = operations;
        _theme = theme;
        _snapshotFiles = snapshotFiles;
        _collab = collaboration;
        Title = "ScorePlus — Stage 8 Operations";
        Width = 1080;
        Height = 800;
        MinWidth = 900;
        MinHeight = 640;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        // Every list used to keep the system's white plate: a TabItem carries SkipTheme so the
        // theme pass never descends into a tab's content, and the app styles buttons, fields and
        // pickers but not lists. A window-level list style gives them the same themed brushes as
        // the rest of the operator chrome instead of a white block in a dark window.
        var listStyle = new Style(typeof(ListBox));
        listStyle.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("OperatorInputBrush")));
        listStyle.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("OperatorTextBrush")));
        listStyle.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("OperatorBorderBrush")));
        listStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4)));
        Resources[typeof(ListBox)] = listStyle;
        _tabStyle = Application.Current?.TryFindResource("VenueTabItem") as Style;
        Content = Build();
        OpenWindows.Add(this);
        ThemeManager.Apply(this, theme);
        // The show's own audit trail is the one this window reads and the console writes.
        _engine.Audit = _operations.Audit;
        _catalog.Rehearsal = _operations.State.Rehearsal;
        _tick.Tick += (_, _) => Tick();
        _tick.Start();
        RefreshAudit();
        RefreshFailover();
        LoadCollaborationFields();
        RefreshCollaboration();
        RefreshBackups();
        RefreshMonitor();
        RefreshRollouts();
        RefreshRehearsal();
        RefreshReviewFailover();
        RefreshPreShow();
        RefreshRetention();
        RefreshStorage();
        RefreshVenues();
        Closed += (_, _) =>
        {
            OpenWindows.Remove(this);
            _tick.Stop();
            _link?.Dispose();
            _link = null;
        };
    }

    /// <summary>Refreshes every open Operations window that shares this store after Work Together
    /// applies Stage 5 House state from another machine.</summary>
    public static void NotifySharedStateChanged(OperationsStore operations)
    {
        foreach (var window in OpenWindows.ToArray())
        {
            if (!ReferenceEquals(window._operations, operations)) continue;
            void Refresh() => window.RefreshSharedHouse();
            if (window.Dispatcher.CheckAccess()) Refresh();
            else window.Dispatcher.BeginInvoke(new Action(Refresh));
        }
    }

    void RefreshSharedHouse()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(RefreshSharedHouse)); return; }
        RefreshPreShow();
        RefreshRetention();
        RefreshStorage();
        RefreshVenues();
        RefreshReviewFailover();
    }

    public OperationsStore Operations => _operations;
    public TabControl Pages => _tabs;
    public ListBox AuditList => _auditList;
    public ListBox MonitorList => _monitorList;
    public ListBox RolloutList => _rolloutList;
    public ListBox RolloutTargetList => _rolloutTargets;
    public TextBlock RehearsalText => _rehearsalText;
    public TextBlock FailoverText => _failoverText;
    public int HeldCount => _operations.State.Rehearsal.Held.Count;
    public TextBlock PreShowText => _preShowText;
    public ListBox PreShowList => _preShowList;
    public HouseCheckReport? LastPreShowReport => _operations.State.House.LastPreShow;
    public RetentionPreview? LastRetentionPreview { get; private set; }
    public StorageMapReport? LastStorageReport { get; private set; }
    public ListBox RetentionRuleList => _retentionRuleList;
    public ListBox RetentionPreviewList => _retentionPreviewList;
    public ListBox VenueList => _venueList;
    public TextBlock ReviewFailoverText => _reviewFailoverText;

    void Tick()
    {
        if (_link is not null && _operations.State.Failover.Enabled)
        {
            _link.Tick(DateTimeOffset.Now);
            RefreshFailover();
        }
        if ((DateTimeOffset.Now - _monitorRefreshed).TotalSeconds >= 2)
        {
            _monitorRefreshed = DateTimeOffset.Now;
            RefreshMonitor();
        }
        RefreshCollaboration();
        RefreshRehearsal();
    }

    UIElement Build()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        header.Children.Add(new TextBlock
        {
            Text = "OPERATIONS",
            FontSize = 22, FontWeight = FontWeights.Bold, Margin = new Thickness(2, 0, 2, 2)
        });
        header.Children.Add(Body("Which machine owns the show, the backups, every machine on the network, the node rollout and the rehearsal switch."));
        // One status line for every page: the result of the last action stays visible where it was
        // pressed instead of hiding on another tab.
        var footer = new Border { Padding = new Thickness(4, 6, 4, 0), Child = _status };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(header);

        // Nine tabs would overflow a narrow window; a wrap panel moves them down instead of
        // clipping the last one, the same fix the venue desk uses.
        var strip = new FrameworkElementFactory(typeof(WrapPanel));
        strip.SetValue(Panel.IsItemsHostProperty, true);
        _tabs.ItemsPanel = new ItemsPanelTemplate(strip);
        _tabs.Margin = new Thickness(0, 8, 0, 0);
        _tabs.Items.Add(Tab("Audit", BuildAudit()));
        _tabs.Items.Add(Tab("Failover", BuildFailover()));
        _tabs.Items.Add(Tab("Work Together", BuildCollaboration()));
        _tabs.Items.Add(Tab("Backups", BuildBackups()));
        _tabs.Items.Add(Tab("Pre-Show", BuildPreShow()));
        _tabs.Items.Add(Tab("Retention", BuildRetention()));
        _tabs.Items.Add(Tab("Venues", BuildVenues()));
        _tabs.Items.Add(Tab("Monitor", BuildMonitor()));
        _tabs.Items.Add(Tab("Rollouts", BuildRollouts()));
        _tabs.Items.Add(Tab("Rehearsal", BuildRehearsal()));
        root.Children.Add(_tabs);
        return root;
    }

    TabItem Tab(string header, UIElement content)
    {
        var tab = new TabItem { Header = header, Content = content, Style = _tabStyle };
        ThemeManager.SetSkipTheme(tab, true);
        return tab;
    }

    // ── Audit ───────────────────────────────────────────────────────────────────────────────

    UIElement BuildAudit()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(Caption("WHO CHANGED IT?"));
        _auditTime.Width = 80;
        _auditTime.ToolTip = "24-hour time, for example 19:42. The nearest entry within a minute answers.";
        _auditSearch.Width = 200;
        _auditCategory.ItemsSource = new[] { "Any", "score", "clock", "show", "backup", "rollout", "device", "review", "storage" };
        _auditCategory.SelectedIndex = 0;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_auditTime);
        row.Children.Add(Button("ANSWER", AnswerAt));
        row.Children.Add(_auditCategory);
        row.Children.Add(_auditSearch);
        row.Children.Add(Button("SEARCH", RefreshAudit));
        panel.Children.Add(row);
        panel.Children.Add(_auditAnswer);
        panel.Children.Add(Caption("AUDIT TRAIL · newest first"));
        panel.Children.Add(_auditList);
        panel.Children.Add(Body("Every score, clock change, layout publish, backup and rollout is recorded with the machine that made it. The trail travels in operations.json."));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    string? AuditCategory => (_auditCategory.SelectedItem as string) is { } value && value != "Any" ? value : null;

    void AnswerAt()
    {
        if (!TimeSpan.TryParse(_auditTime.Text.Trim(), CultureInfo.CurrentCulture, out var time)
            && !TimeSpan.TryParseExact(_auditTime.Text.Trim(), @"hh\:mm", CultureInfo.CurrentCulture, out time))
        {
            _auditAnswer.Text = "Type the time as HH:mm, for example 19:42.";
            return;
        }
        var today = DateTimeOffset.Now;
        var at = new DateTimeOffset(today.Year, today.Month, today.Day, 0, 0, 0, today.Offset) + time;
        _auditAnswer.Text = _operations.Audit.Answer(at, AuditCategory)
            + (AuditCategory is null ? "" : $" · {AuditCategory} changes only");
    }

    void RefreshAudit()
    {
        _auditList.ItemsSource = _operations.Audit.Search(_auditSearch.Text, AuditCategory)
            .Select(entry => $"{entry.At:HH:mm:ss} · {entry.Category.ToUpperInvariant()} · {entry.Action}"
                + (entry.Detail.Length == 0 ? "" : " · " + entry.Detail) + $" · {entry.Operator}")
            .ToList();
    }

    // ── Failover ────────────────────────────────────────────────────────────────────────────

    UIElement BuildFailover()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(Caption("THIS MACHINE"));
        panel.Children.Add(_failoverText);
        _machineBox.Width = 190;
        _peerBox.Width = 210;
        _portBox.Width = 70;
        _tokenBox.Width = 160;
        _leaseBox.Width = 60;
        _tokenBox.ToolTip = "The shared secret both machines sign their failover requests with";
        panel.Children.Add(Form(
            ("Machine name", _machineBox),
            ("Peer console", _peerBox),
            ("Listen port", _portBox),
            ("Shared token", _tokenBox),
            ("Lease seconds", _leaseBox)));
        panel.Children.Add(_failoverOn);
        panel.Children.Add(_autoPromote);
        panel.Children.Add(Buttons(
            Button("SAVE SETTINGS", SaveFailover),
            Button("START LINK", StartLink),
            Button("STOP LINK", () => { _link?.Stop(); RefreshFailover(); }),
            Button("TAKE THE LEASE", ClaimLease, destructive: true),
            Button("HAND BACK", HandBack),
            Button("SEND SHOW NOW", SendShowNow)));
        panel.Children.Add(Caption("WRITTEN PROCEDURE"));
        _procedureList.ItemsSource = FailoverRules.Procedure.ToList();
        panel.Children.Add(_procedureList);
        panel.Children.Add(Body("Both machines stay signed in and hold the same show. The backup promotes itself only after the lease has actually expired, so a network blip cannot flip the show."));
        panel.Children.Add(Caption("REVIEW FAILOVER · SECOND REVIEW MACHINE"));
        panel.Children.Add(_reviewFailoverText);
        _reviewPrimaryBox.Width = 190;
        _reviewBackupBox.Width = 190;
        _reviewLeaseBox.Width = 60;
        panel.Children.Add(Form(
            ("Primary review machine", _reviewPrimaryBox),
            ("Backup review machine", _reviewBackupBox),
            ("Lease seconds", _reviewLeaseBox)));
        panel.Children.Add(_reviewFailoverOn);
        panel.Children.Add(Buttons(
            Button("SAVE REVIEW FAILOVER", SaveReviewFailover),
            Button("START REHEARSAL", StartReviewRehearsal),
            Button("FINISH REHEARSAL", FinishReviewRehearsal),
            Button("ADOPT OPEN MARKS", AdoptReviewMarks)));
        _reviewProcedureList.ItemsSource = ReviewFailoverRules.Procedure.ToList();
        panel.Children.Add(_reviewProcedureList);
        panel.Children.Add(Body("Marks are written to the mark journal as they are made. If the recording desk fails, the backup adopts any open mark and the desk says which machine is recording."));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    void LoadFailoverFields()
    {
        var settings = _operations.State.Failover;
        _machineBox.Text = settings.MachineName;
        _peerBox.Text = settings.PeerUrl;
        _portBox.Text = settings.Port.ToString(CultureInfo.CurrentCulture);
        _tokenBox.Text = settings.Token;
        _leaseBox.Text = settings.LeaseSeconds.ToString("0.#", CultureInfo.CurrentCulture);
        _failoverOn.IsChecked = settings.Enabled;
        _autoPromote.IsChecked = settings.AutoPromote;
    }

    void SaveFailover()
    {
        var settings = _operations.State.Failover;
        settings.MachineName = _machineBox.Text;
        settings.PeerUrl = _peerBox.Text;
        settings.Port = (int)Number(_portBox.Text, settings.Port, 1024, 65535);
        settings.Token = _tokenBox.Text;
        settings.LeaseSeconds = Number(_leaseBox.Text, settings.LeaseSeconds, 2, 120);
        settings.Enabled = _failoverOn.IsChecked == true;
        settings.AutoPromote = _autoPromote.IsChecked == true;
        settings.Normalize();
        _operations.State.Cluster.Normalize();
        _operations.Audit.Record("Failover settings", $"{settings.MachineName} · peer {settings.PeerUrl} · {settings.LeaseSeconds:0}s lease", "show");
        _operations.Save();
        _link?.Dispose();
        _link = null;
        _status.Text = "Failover settings saved.";
        RefreshFailover();
    }

    FailoverLink? EnsureLink()
    {
        if (_link is not null) return _link;
        var settings = _operations.State.Failover;
        if (!settings.Enabled) { _status.Text = "Switch failover on and save before starting the link."; return null; }
        _link = new FailoverLink(settings, _operations.State.Cluster, SnapshotShow, ReceiveShow);
        _link.Status += message => { if (Dispatcher.CheckAccess()) { _status.Text = message; RefreshFailover(); } else Dispatcher.BeginInvoke(() => { _status.Text = message; RefreshFailover(); }); };
        return _link;
    }

    void StartLink()
    {
        var link = EnsureLink();
        if (link is null) return;
        if (!link.Start(out var message)) { _status.Text = message; return; }
        _operations.Audit.Record("Failover link started", message, "show");
        _operations.Save();
        _status.Text = message;
        RefreshFailover();
    }

    /// <summary>The show as one document, exactly the file the console would save.</summary>
    string SnapshotShow() => GameFiles.Serialize(_engine.State, _catalog.ExportDocument(), _venue.Store.State);

    /// <summary>A standby copy of what the primary sent, so a promoted backup opens a real show.</summary>
    void ReceiveShow(string json)
    {
        void Apply()
        {
            try
            {
                var path = AppPaths.Combine("standby.spg");
                var temp = path + ".tmp";
                System.IO.File.WriteAllText(temp, json);
                System.IO.File.Move(temp, path, true);
                _operations.State.Cluster.LastSyncAt = DateTimeOffset.Now;
                _operations.State.Cluster.LastSnapshotFrom = _operations.State.Failover.PeerUrl;
                _operations.Save();
                _status.Text = $"Show received · {json.Length / 1024} KB kept as standby.spg";
            }
            catch (Exception ex) { _status.Text = $"Standby copy failed: {ex.Message}"; }
            RefreshFailover();
        }
        if (Dispatcher.CheckAccess()) Apply(); else Dispatcher.BeginInvoke(Apply);
    }

    void ClaimLease()
    {
        var settings = _operations.State.Failover;
        var now = DateTimeOffset.Now;
        if (!FailoverRules.CanClaim(_operations.State.Cluster, settings.MachineName, now))
        {
            _status.Text = $"{_operations.State.Cluster.PrimaryMachine} still holds the lease for {FailoverRules.LeaseLeft(_operations.State.Cluster, now):0}s.";
            return;
        }
        FailoverRules.Claim(_operations.State.Cluster, settings.MachineName, now, settings.LeaseSeconds);
        _operations.Audit.Record("Took the lease", settings.MachineName, "show");
        _operations.Save();
        _status.Text = $"{settings.MachineName} is live.";
        RefreshFailover();
    }

    void HandBack()
    {
        FailoverRules.Demote(_operations.State.Cluster, _operations.State.Failover.MachineName, DateTimeOffset.Now);
        _operations.Audit.Record("Handed the lease back", _operations.State.Failover.MachineName, "show");
        _operations.Save();
        _status.Text = "Lease released; the other machine can take the show.";
        RefreshFailover();
    }

    void SendShowNow()
    {
        if (EnsureLink() is not { } link) return;
        _ = Push(link);
    }

    async Task Push(FailoverLink link)
    {
        var ok = await link.SendSnapshotAsync();
        void Done()
        {
            _status.Text = ok ? "Show sent to the backup." : "The backup did not answer.";
            RefreshFailover();
        }
        if (Dispatcher.CheckAccess()) Done();
        else _ = Dispatcher.BeginInvoke(new Action(Done));
    }

    void RefreshFailover()
    {
        if (_machineBox.Text.Trim().Length == 0) LoadFailoverFields();
        var settings = _operations.State.Failover;
        var now = DateTimeOffset.Now;
        var state = FailoverRules.StateLabel(_operations.State.Cluster, settings.MachineName, now, settings.Enabled);
        var sync = _operations.State.Cluster.LastSyncAt is { } at
            ? $" · last show {Math.Max(0, (now - at).TotalSeconds):0}s ago" : " · no show sent yet";
        _failoverText.Text = $"FAILOVER · {state}{sync}" + (_link is { Listening: true } ? $" · link on port {settings.Port}" : "");
    }

    void LoadReviewFailoverFields()
    {
        var settings = _operations.State.House.ReviewFailover;
        settings.Normalize();
        _reviewPrimaryBox.Text = settings.PrimaryMachine;
        _reviewBackupBox.Text = settings.BackupMachine;
        _reviewLeaseBox.Text = settings.LeaseSeconds.ToString("0.#", CultureInfo.CurrentCulture);
        _reviewFailoverOn.IsChecked = settings.Enabled;
    }

    void SaveReviewFailover()
    {
        var settings = _operations.State.House.ReviewFailover;
        settings.PrimaryMachine = _reviewPrimaryBox.Text;
        settings.BackupMachine = _reviewBackupBox.Text;
        settings.LeaseSeconds = Number(_reviewLeaseBox.Text, settings.LeaseSeconds, 2, 120);
        settings.Enabled = _reviewFailoverOn.IsChecked == true;
        settings.Normalize();
        var recording = _operations.State.House.ReviewRecording;
        if (!settings.Enabled) recording.RecordingMachine = settings.PrimaryMachine;
        _operations.Audit.Record("Review failover settings",
            $"{settings.PrimaryMachine} · backup {settings.BackupMachine} · {settings.LeaseSeconds:0}s lease", "review");
        _operations.Save();
        _status.Text = "Review failover settings saved.";
        RefreshReviewFailover();
    }

    void StartReviewRehearsal()
    {
        _reviewRehearsalStarted = DateTimeOffset.Now;
        _operations.Audit.Record("Review failover rehearsal started", _reviewPrimaryBox.Text, "review");
        _operations.Save();
        _status.Text = "Review failover rehearsal started; time the switch and press Finish rehearsal.";
        RefreshReviewFailover();
    }

    void FinishReviewRehearsal()
    {
        var now = DateTimeOffset.Now;
        var seconds = _reviewRehearsalStarted is { } started
            ? Math.Max(0.1, (now - started).TotalSeconds)
            : 0.1;
        _reviewRehearsalStarted = null;
        var recording = _operations.State.House.ReviewRecording;
        recording.LastRehearsedAt = now;
        recording.LastRehearsalSeconds = seconds;
        recording.RecordingMachine = _operations.State.House.ReviewFailover.PrimaryMachine;
        var report = _operations.ReviewJournal().AdoptInProgress(recording.RecordingMachine, now);
        _operations.RecordReview("Review failover rehearsal",
            $"{recording.RecordingMachine} · {seconds:0.0}s · {report.Message}");
        _operations.Save();
        _status.Text = $"Review failover rehearsed in {seconds:0.0}s; {report.Message}";
        RefreshReviewFailover();
    }

    void AdoptReviewMarks()
    {
        var setting = _operations.State.House.ReviewFailover;
        var report = _operations.ReviewJournal().AdoptInProgress(setting.PrimaryMachine, DateTimeOffset.Now);
        _operations.RecordReview("Review marks adopted", report.Message);
        _operations.Save();
        _status.Text = report.Message;
        RefreshReviewFailover();
    }

    void RefreshReviewFailover()
    {
        if (_reviewPrimaryBox.Text.Trim().Length == 0) LoadReviewFailoverFields();
        var house = _operations.State.House;
        var settings = house.ReviewFailover;
        var journal = _operations.ReviewJournal();
        _reviewFailoverText.Text = ReviewFailoverRules.StateLabel(settings, house.ReviewRecording, Environment.MachineName)
            + $" · {journal.Marks.Count} mark{(journal.Marks.Count == 1 ? "" : "s")} · {journal.InProgress().Count} in progress";
    }

    // ── Work Together ───────────────────────────────────────────────────────────────────────

    UIElement BuildCollaboration()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(Caption("WORK TOGETHER · MULTI-MACHINE LIVE SHOW"));
        panel.Children.Add(_collabText);
        _collabMachineBox.Width = 190;
        _collabPortBox.Width = 70;
        _collabTokenBox.Width = 180;
        _collabTokenBox.ToolTip = "Every machine in the group must use the same token";
        _collabPeersBox.Width = 460;
        panel.Children.Add(Form(
            ("Machine name", _collabMachineBox),
            ("Listen port", _collabPortBox),
            ("Shared token", _collabTokenBox)));
        panel.Children.Add(Caption("PEERS · one URL per line, for example http://100.64.0.12:8792"));
        panel.Children.Add(_collabPeersBox);
        panel.Children.Add(_collabOn);
        panel.Children.Add(Body("Everything is shared automatically: the game and clock, layouts and displays, the Live Switch and Show page, the venue, the media library and camera routing, and the live camera switch take. An edit on any machine reaches every machine."));
        panel.Children.Add(Buttons(
            Button("SAVE SETTINGS", SaveCollaboration),
            Button("SYNC NOW", () => { _collab?.SyncNow(); RefreshCollaboration(); })));
        panel.Children.Add(Body("Use Tailscale or any VPN: enter the Tailscale IP address or MagicDNS name with the port, allow the listen port through Windows Firewall, and give every machine the same token. This works across the internet or a VPN, not only on one LAN."));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    void LoadCollaborationFields()
    {
        var settings = _operations.State.Collaboration;
        _collabMachineBox.Text = settings.MachineName;
        _collabPortBox.Text = settings.Port.ToString(CultureInfo.CurrentCulture);
        _collabTokenBox.Text = settings.Token;
        _collabPeersBox.Text = settings.Peers;
        _collabOn.IsChecked = settings.Enabled;
    }

    void SaveCollaboration()
    {
        var settings = _operations.State.Collaboration;
        settings.Enabled = _collabOn.IsChecked == true;
        settings.MachineName = _collabMachineBox.Text;
        settings.Port = (int)Number(_collabPortBox.Text, settings.Port, 1024, 65535);
        settings.Token = _collabTokenBox.Text;
        settings.Peers = _collabPeersBox.Text;
        settings.Normalize();
        _operations.Audit.Record("Work Together settings",
            $"{settings.MachineName} · port {settings.Port} · {settings.PeerUrls().Count} peer(s) · sharing everything", "show");
        _operations.Save();
        _collab?.ApplySettings(settings);
        _status.Text = settings.Enabled ? "Work Together settings saved." : "Work Together settings saved (off).";
        RefreshCollaboration();
    }

    void RefreshCollaboration()
    {
        var settings = _operations.State.Collaboration;
        _collabText.Text = _collab?.LastStatus
            ?? (settings.Enabled
                ? $"WORK TOGETHER · on · port {settings.Port} · {settings.PeerUrls().Count} peer(s) · link runs in the main console"
                : "Work Together off · single machine");
    }

    // ── Backups ─────────────────────────────────────────────────────────────────────────────

    UIElement BuildBackups()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(Caption("VERSIONED BACKUPS"));
        panel.Children.Add(_backupText);
        _backupLabel.Width = 200;
        _backupRetention.Width = 60;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_backupLabel);
        row.Children.Add(Button("BACK UP NOW", BackUpNow));
        row.Children.Add(Button("RESTORE", RestoreSelected));
        row.Children.Add(_backupRetention);
        row.Children.Add(Button("PRUNE", PruneBackups));
        panel.Children.Add(row);
        panel.Children.Add(_backupList);
        panel.Children.Add(Body("A restore takes a backup of the current files first, so it can be undone. Every copy carries its SHA-256 in the manifest."));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    IReadOnlyList<string> BackupFiles()
    {
        var files = new List<string>();
        if (_snapshotFiles?.Invoke() is { Count: > 0 } supplied) files.AddRange(supplied);
        files.Add(_venue.Store.FilePath);
        files.Add(_operations.FilePath);
        return files.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    void BackUpNow()
    {
        var store = _operations.BackupStore();
        var point = store.Create(_backupLabel.Text, BackupFiles());
        if (point is null) { _backupText.Text = "Nothing to back up: no show file was found yet."; return; }
        _operations.State.LastBackupAt = point.CreatedAt;
        _operations.Audit.Record("Backup", point.Summary, "backup");
        _operations.Save();
        _backupText.Text = $"Backed up · {point.Summary}";
        RefreshBackups();
    }

    void RestoreSelected()
    {
        if (_backupList.SelectedItem is not BackupRow row) { _backupText.Text = "Choose a backup point first."; return; }
        var store = _operations.BackupStore();
        var ok = store.Restore(row.Point.Id, out var message);
        _operations.Audit.Record(ok ? "Restore" : "Restore refused", message, "backup");
        _operations.Save();
        _backupText.Text = message;
        RefreshBackups();
    }

    void PruneBackups()
    {
        var keep = (int)Number(_backupRetention.Text, _operations.State.BackupRetention, 1, 200);
        _operations.State.BackupRetention = keep;
        var removed = _operations.BackupStore().Prune(keep);
        _operations.Audit.Record("Backups pruned", $"{removed} removed · {keep} kept", "backup");
        _operations.Save();
        _backupText.Text = removed == 0 ? $"Nothing to prune; {keep} kept." : $"Removed {removed} old point{(removed == 1 ? "" : "s")}.";
        RefreshBackups();
    }

    void RefreshBackups()
    {
        var store = _operations.BackupStore();
        _backupList.ItemsSource = store.Points.Select(point => new BackupRow(point)).ToList();
        _backupText.Text = $"Folder {store.Folder} · {store.Points.Count} point{(store.Points.Count == 1 ? "" : "s")}"
            + (_operations.State.LastBackupAt is { } at ? $" · last {at:HH:mm:ss}" : " · no backup yet");
        _backupRetention.Text = _operations.State.BackupRetention.ToString(CultureInfo.CurrentCulture);
    }

    // ── Pre-show integrity check ────────────────────────────────────────────────────────────

    UIElement BuildPreShow()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(Caption("PRE-SHOW INTEGRITY CHECK · ONE PASS OR FAIL LIST BEFORE THE GAME"));
        panel.Children.Add(_preShowText);
        _preShowBufferBox.Width = 70;
        _preShowDiskGbBox.Width = 70;
        panel.Children.Add(Form(
            ("Minimum buffer per angle (seconds)", _preShowBufferBox),
            ("Minimum disk headroom (GB)", _preShowDiskGbBox)));
        panel.Children.Add(_preShowPermissions);
        panel.Children.Add(_preShowLicences);
        panel.Children.Add(Buttons(
            Button("RUN PRE-SHOW CHECK", RunPreShowCheck),
            Button("REFRESH", RefreshPreShow)));
        panel.Children.Add(_preShowList);
        panel.Children.Add(Body("Cameras present and online, clocks aligned, buffer depth, disk headroom, pack storage, permissions and licences are checked together. A degraded camera is named with its reason."));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    void RefreshPreShow()
    {
        var house = _operations.State.House;
        if (_preShowBufferBox.Text.Trim().Length == 0 || _preShowBufferBox.Text == "60")
            _preShowBufferBox.Text = house.Buffer.AngleSeconds.ToString("0.#", CultureInfo.CurrentCulture);
        var report = house.LastPreShow;
        _preShowText.Text = report is null
            ? "No pre-show check has run yet."
            : $"{report.Summary} · {report.RanAt:HH:mm:ss}";
        _preShowList.ItemsSource = report?.Checks.Select(check => check.Line).ToList() ?? new List<string>();
    }

    public void RunPreShowCheck()
    {
        var house = _operations.State.House;
        var buffer = Number(_preShowBufferBox.Text, house.Buffer.AngleSeconds, 1, 3600);
        var diskGb = Number(_preShowDiskGbBox.Text, 10, 0, 100000);
        house.Buffer.AngleSeconds = buffer;
        house.Buffer.Normalize();
        var input = new PreShowInput
        {
            MinBufferSeconds = buffer,
            MinDiskFreeBytes = (long)Math.Round(diskGb * 1024 * 1024 * 1024),
            MinPackFreeBytes = Math.Min(2L * 1024 * 1024 * 1024, (long)Math.Round(diskGb * 1024 * 1024 * 1024)),
            PermissionsOk = _preShowPermissions.IsChecked == true,
            LicencesOk = _preShowLicences.IsChecked == true,
            PackStoragePath = AppPaths.Combine("review", "packs")
        };
        var rootFree = DriveFreeBytes(AppPaths.Root);
        input.DiskFreeBytes = rootFree;
        input.PackStorageFreeBytes = DriveFreeBytes(input.PackStoragePath);
        input.PackStorageWritable = ArchiveTier.IsWritable(input.PackStoragePath);
        // Read the live capture health, not only the last saved snapshot. A camera can be
        // present on Windows while its feed has failed, is reconnecting, or has stopped with a full disk.
        var live = new Dictionary<int, CameraHealth>();
        try
        {
            foreach (var camera in CameraFeed.HealthSnapshot()) live[camera.CameraIndex] = camera;
        }
        catch { }
        var stored = house.Cameras;
        var devices = new List<CameraDevice>();
        try { devices = CameraFeed.NamedDevices().ToList(); } catch { }
        if (devices.Count > 0)
        {
            var listed = new HashSet<int>();
            foreach (var device in devices)
            {
                listed.Add(device.Index);
                var id = device.Index.ToString(CultureInfo.InvariantCulture);
                if (!live.TryGetValue(device.Index, out var current)) current = CameraFeed.HealthFor(device.Index);
                var saved = stored.FirstOrDefault(camera => string.Equals(camera.CameraId, id, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(camera.Name, device.Name, StringComparison.OrdinalIgnoreCase));
                var online = current.State is CameraCaptureState.Live;
                var degraded = current.IsDegraded || current.State is CameraCaptureState.Degraded or CameraCaptureState.Reconnecting;
                var reason = current.IsDegraded || current.State is CameraCaptureState.Degraded or CameraCaptureState.Reconnecting or CameraCaptureState.Failed
                    ? (string.IsNullOrWhiteSpace(current.Detail) ? current.Message : current.Message + " — " + current.Detail)
                    : saved?.Reason ?? "";
                input.Cameras.Add(new PreShowCamera
                {
                    Name = device.Name,
                    Present = true,
                    Online = online,
                    Degraded = degraded,
                    Reason = reason,
                    DriftMs = 0,
                    BufferSeconds = current.BufferSeconds > 0 ? current.BufferSeconds : saved?.BufferSeconds > 0 ? saved.BufferSeconds : buffer,
                    FreeBytes = current.DiskFreeBytes > 0 ? (long)current.DiskFreeBytes : -1
                });
            }
            // A feed that is reconnecting or failed can drop out of Windows' device list. Keep it
            // in the report so the pre-show check names the camera that needs attention.
            foreach (var current in live.Values.Where(camera => !listed.Contains(camera.CameraIndex)))
            {
                input.Cameras.Add(new PreShowCamera
                {
                    Name = CameraFeed.CameraName(current.CameraIndex),
                    Present = current.State != CameraCaptureState.Failed,
                    Online = current.State == CameraCaptureState.Live,
                    Degraded = current.IsDegraded || current.State is CameraCaptureState.Degraded or CameraCaptureState.Reconnecting,
                    Reason = current.Detail ?? current.Message,
                    DriftMs = 0,
                    BufferSeconds = current.BufferSeconds > 0 ? current.BufferSeconds : buffer,
                    FreeBytes = current.DiskFreeBytes > 0 ? (long)current.DiskFreeBytes : -1
                });
            }
        }
        else
        {
            var reported = live.Values.ToList();
            if (reported.Count == 0)
                reported = CameraFeed.HealthSnapshot().ToList();
            foreach (var current in reported)
                input.Cameras.Add(new PreShowCamera
                {
                    Name = CameraFeed.CameraName(current.CameraIndex),
                    Online = current.State == CameraCaptureState.Live,
                    Degraded = current.IsDegraded || current.State is CameraCaptureState.Degraded or CameraCaptureState.Reconnecting,
                    Reason = current.Detail ?? current.Message,
                    BufferSeconds = current.BufferSeconds > 0 ? current.BufferSeconds : buffer
                });
            if (reported.Count == 0)
                foreach (var state in stored)
                    input.Cameras.Add(new PreShowCamera
                    {
                        Name = state.Name,
                        Online = state.State == CameraHealthState.Online,
                        Degraded = state.State is CameraHealthState.Degraded or CameraHealthState.Reconnecting,
                        Reason = state.Reason,
                        BufferSeconds = state.BufferSeconds > 0 ? state.BufferSeconds : buffer
                    });
        }
        var report = PreShowCheck.Run(input, DateTimeOffset.Now);
        house.LastPreShowInput = input;
        house.LastPreShow = report;
        _operations.Audit.Record("Pre-show check", report.Summary, "show");
        _operations.Save();
        _status.Text = report.Summary;
        RefreshPreShow();
    }

    static long DriveFreeBytes(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            if (string.IsNullOrWhiteSpace(root)) return -1;
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return -1; }
    }

    static (long Used, long Capacity) DiskUsage(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            if (string.IsNullOrWhiteSpace(root)) return (-1, 0);
            var drive = new DriveInfo(root);
            return (Math.Max(0, drive.TotalSize - drive.AvailableFreeSpace), drive.TotalSize);
        }
        catch { return (-1, 0); }
    }

    // ── Retention, archive and storage map ──────────────────────────────────────────────────

    UIElement BuildRetention()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(Caption("RETENTION RULES · PREVIEWED AGAINST THE CURRENT LIBRARY"));
        _retentionRuleKind.ItemsSource = new[] { "Tag", "Rating at most", "Older than days", "Play", "Buffer" };
        _retentionRuleKind.SelectedIndex = 2;
        _retentionRuleValue.Width = 170;
        _retentionRuleValue.ToolTip = "Tag, rating (0–5), days or play id — leave empty for Buffer";
        var add = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        add.Children.Add(_retentionRuleKind);
        add.Children.Add(_retentionRuleValue);
        add.Children.Add(_retentionRuleKeep);
        add.Children.Add(Button("ADD RULE", AddRetentionRule));
        panel.Children.Add(add);
        panel.Children.Add(_retentionRuleList);
        panel.Children.Add(Buttons(
            Button("REMOVE SELECTED", RemoveRetentionRule),
            Button("PREVIEW", () => PreviewRetention(save: true)),
            Button("APPLY RETENTION", ApplyRetention, destructive: true)));
        panel.Children.Add(_retentionText);
        panel.Children.Add(_retentionPreviewList);
        panel.Children.Add(Body("A file referenced by a published cutup is never deleted; the preview reports the reference first. Rules are evaluated and shown before anything is removed."));
        panel.Children.Add(Caption("ARCHIVE TIER · EXTERNAL DRIVE OR NETWORK SHARE"));
        _archiveKind.ItemsSource = new[] { "External drive", "Network share", "Local folder" };
        _archiveKind.SelectedIndex = 0;
        _archiveFolder.Width = 420;
        _quotaPercent.Width = 55;
        panel.Children.Add(Form(("Archive folder", _archiveFolder)));
        panel.Children.Add(_archiveKind);
        panel.Children.Add(_archiveOn);
        panel.Children.Add(_archiveBeforeDelete);
        var quotaRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        quotaRow.Children.Add(new TextBlock { Text = "Quota warning %", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        quotaRow.Children.Add(_quotaPercent);
        quotaRow.Children.Add(Button("SAVE ARCHIVE", SaveRetentionSettings));
        quotaRow.Children.Add(Button("VERIFY ARCHIVE", VerifyArchive));
        panel.Children.Add(quotaRow);
        panel.Children.Add(_archiveText);
        panel.Children.Add(Caption("STORAGE MAP · WHAT EACH GAME COSTS AND WHAT CAN BE FREED"));
        panel.Children.Add(_storageText);
        panel.Children.Add(_storageList);
        panel.Children.Add(Buttons(
            Button("SCAN STORAGE", ScanStorage),
            Button("FREE BUFFER", FreeBufferAction, destructive: true)));
        panel.Children.Add(Body("Free the buffer keeps every published cutup and any clip a cutup references. Nothing is deleted without a confirmation."));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    void RefreshRetention()
    {
        var house = _operations.State.House;
        var policy = house.Retention;
        policy.Normalize();
        _retentionRuleList.ItemsSource = policy.Rules.Select(rule => rule.ToString()).ToList();
        _retentionText.Text = policy.Summary + " · " + house.Archive.Summary;
        _archiveFolder.Text = house.Archive.Path;
        _archiveOn.IsChecked = house.Archive.Enabled;
        _archiveBeforeDelete.IsChecked = policy.ArchiveBeforeDelete;
        _quotaPercent.Text = policy.QuotaWarningPercent.ToString("0.#", CultureInfo.CurrentCulture);
        _archiveKind.SelectedItem = house.Archive.Kind switch
        {
            ArchiveTierKind.NetworkShare => "Network share",
            ArchiveTierKind.LocalFolder => "Local folder",
            _ => "External drive"
        };
        _retentionPreviewList.ItemsSource = LastRetentionPreview?.Decisions.Select(decision => decision.ToString()).ToList()
            ?? new List<string>();
        if (_archiveText.Text.Trim().Length == 0)
            _archiveText.Text = house.Archive.Summary;
    }

    void ApplyRetentionFields()
    {
        var house = _operations.State.House;
        var policy = house.Retention;
        var archive = house.Archive;
        archive.Kind = (_archiveKind.SelectedItem as string) switch
        {
            "Network share" => ArchiveTierKind.NetworkShare,
            "Local folder" => ArchiveTierKind.LocalFolder,
            _ => ArchiveTierKind.ExternalDrive
        };
        archive.Path = _archiveFolder.Text;
        archive.Enabled = _archiveOn.IsChecked == true;
        archive.Normalize();
        policy.ArchiveFolder = archive.Path;
        policy.ArchiveBeforeDelete = _archiveBeforeDelete.IsChecked == true;
        policy.QuotaWarningPercent = Number(_quotaPercent.Text, policy.QuotaWarningPercent, 50, 99);
        policy.Normalize();
    }

    void SaveRetentionSettings()
    {
        ApplyRetentionFields();
        _operations.Save();
        _status.Text = "Retention and archive settings saved.";
        RefreshRetention();
    }

    void AddRetentionRule()
    {
        var policy = _operations.State.House.Retention;
        var kind = (_retentionRuleKind.SelectedItem as string) switch
        {
            "Tag" => RetentionRuleKind.Tag,
            "Rating at most" => RetentionRuleKind.RatingAtMost,
            "Older than days" => RetentionRuleKind.OlderThanDays,
            "Play" => RetentionRuleKind.Play,
            "Buffer" => RetentionRuleKind.Buffer,
            _ => RetentionRuleKind.OlderThanDays
        };
        var value = _retentionRuleValue.Text.Trim();
        var rule = new RetentionRule { Kind = kind, Keep = _retentionRuleKeep.IsChecked == true };
        if (kind == RetentionRuleKind.Tag && value.Length == 0)
        {
            _status.Text = "Type the tag a retention rule should match.";
            return;
        }
        if (kind == RetentionRuleKind.Play && value.Length == 0)
        {
            _status.Text = "Type the play id a retention rule should match.";
            return;
        }
        if (kind == RetentionRuleKind.Tag) rule.Value = value;
        else if (kind == RetentionRuleKind.Play) rule.PlayId = value;
        else if (kind == RetentionRuleKind.RatingAtMost) rule.RatingAtMost = (int)Number(value, 2, 0, 5);
        else if (kind == RetentionRuleKind.OlderThanDays) rule.Days = (int)Number(value, 30, 1, 3650);
        rule.Normalize();
        policy.Rules.Add(rule);
        policy.Normalize();
        _retentionRuleValue.Text = "";
        _operations.Audit.Record("Retention rule added", rule.ToString(), "storage");
        // Preview first: the rule is written with the operations document only after the desk
        // has seen what it would remove against the current library.
        PreviewRetention(save: true);
    }

    void RemoveRetentionRule()
    {
        var policy = _operations.State.House.Retention;
        if (_retentionRuleList.SelectedIndex < 0 || _retentionRuleList.SelectedIndex >= policy.Rules.Count)
        {
            _status.Text = "Choose a retention rule first.";
            return;
        }
        var removed = policy.Rules[_retentionRuleList.SelectedIndex];
        policy.Rules.RemoveAt(_retentionRuleList.SelectedIndex);
        _operations.Audit.Record("Retention rule removed", removed.ToString(), "storage");
        PreviewRetention(save: true);
    }

    void PreviewRetention(bool save)
    {
        var house = _operations.State.House;
        if (save) ApplyRetentionFields();
        else
        {
            house.Retention.ArchiveFolder = house.Archive.Path;
            house.Retention.Normalize();
        }
        var items = ScanHouseMedia();
        var usage = DiskUsage(AppPaths.Root);
        LastRetentionPreview = house.Retention.Preview(items, DateTimeOffset.Now, usage.Used, usage.Capacity);
        _operations.State.House.LastStorageScanAt = DateTimeOffset.Now;
        _operations.Save();
        _status.Text = "Retention preview · " + LastRetentionPreview.Summary;
        RefreshRetention();
        RefreshStorage(items);
    }

    void ApplyRetention()
    {
        PreviewRetention(save: false);
        var preview = LastRetentionPreview;
        if (preview is null || (preview.DeleteCount == 0 && preview.ArchiveCount == 0))
        {
            _retentionText.Text = "Retention preview · nothing to delete or archive.";
            _status.Text = "Nothing to delete or archive.";
            return;
        }
        if (MessageBox.Show(this,
                $"Apply retention to {preview.DeleteCount + preview.ArchiveCount} file(s)?\n\n{preview.Summary}",
                "Apply retention", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        var report = RetentionExecutor.Apply(preview, _operations.State.House.Retention);
        _operations.Audit.Record("Retention applied", report.Message, "storage");
        _operations.Save();
        _status.Text = report.Message;
        _retentionText.Text = report.Message;
        ScanStorage();
    }

    void RefreshStorage(IEnumerable<HouseMediaItem>? items = null)
    {
        var report = items is null ? LastStorageReport : StorageMap.Build(items);
        if (report is not null)
        {
            LastStorageReport = report;
            _storageText.Text = report.Summary + (_operations.State.House.LastStorageScanAt is { } at ? $" · scanned {at:HH:mm:ss}" : "");
            _storageList.ItemsSource = report.Games.OrderByDescending(game => game.TotalBytes).Select(game => game.Summary).ToList();
        }
        else
        {
            _storageText.Text = "Press Scan storage to see what each game costs and what can be freed.";
            _storageList.ItemsSource = new List<string>();
        }
    }

    void ScanStorage()
    {
        var items = ScanHouseMedia();
        _operations.State.House.LastStorageScanAt = DateTimeOffset.Now;
        _operations.Save();
        RefreshStorage(items);
        _status.Text = "Storage scanned · " + (LastStorageReport?.Summary ?? "nothing found");
    }

    void FreeBufferAction()
    {
        var items = ScanHouseMedia().Where(item => item.Kind == HouseMediaKind.Buffer).ToList();
        var plan = StorageMap.FreeBuffer(items, deleteFiles: false);
        if (plan.Deleted == 0)
        {
            _storageText.Text = "No ring buffer files can be freed right now." + (plan.Message.Length == 0 ? "" : " " + plan.Message);
            return;
        }
        if (MessageBox.Show(this, $"Free the ring buffer?\n\n{plan.Message}", "Free buffer",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        var result = StorageMap.FreeBuffer(items, deleteFiles: true);
        _operations.Audit.Record("Ring buffer freed", result.Message, "storage");
        _operations.Save();
        _status.Text = result.Message;
        ScanStorage();
    }

    void VerifyArchive()
    {
        var house = _operations.State.House;
        var archive = house.Archive;
        archive.Kind = (_archiveKind.SelectedItem as string) switch
        {
            "Network share" => ArchiveTierKind.NetworkShare,
            "Local folder" => ArchiveTierKind.LocalFolder,
            _ => ArchiveTierKind.ExternalDrive
        };
        archive.Path = _archiveFolder.Text;
        archive.Enabled = _archiveOn.IsChecked == true;
        archive.Normalize();
        var report = ArchiveService.Verify(archive.Path, DateTimeOffset.Now);
        house.LastArchiveVerifyAt = report.At;
        house.LastArchiveVerified = report.Passed;
        _operations.Audit.Record("Archive verified", report.Summary, "storage");
        _operations.Save();
        _archiveText.Text = report.Text;
        _status.Text = report.Summary;
        RefreshRetention();
    }

    List<HouseMediaItem> ScanHouseMedia()
    {
        var items = new List<HouseMediaItem>();
        var folders = new[] { AppPaths.Combine("review"), AppPaths.Combine("CameraClips") };
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".mp4", ".mov", ".mkv", ".avi", ".webm", ".m4v", ".wav", ".mp3", ".zip" };
        var root = AppPaths.Root;
        foreach (var folder in folders)
        {
            if (!Directory.Exists(folder)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                {
                    if (items.Count >= 2000) break;
                    if (!extensions.Contains(Path.GetExtension(file))) continue;
                    FileInfo info;
                    try { info = new FileInfo(file); } catch { continue; }
                    var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                    var parts = relative.Split('/');
                    var first = parts.Length > 0 ? parts[0] : "";
                    var second = parts.Length > 1 ? parts[1] : "";
                    var kind = first.Equals("CameraClips", StringComparison.OrdinalIgnoreCase)
                        ? HouseMediaKind.Buffer
                        : relative.Contains("/packs/", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(file).Equals(".zip", StringComparison.OrdinalIgnoreCase)
                            ? HouseMediaKind.Pack
                            : relative.Contains("cutup", StringComparison.OrdinalIgnoreCase) || relative.Contains("publish", StringComparison.OrdinalIgnoreCase)
                                ? HouseMediaKind.CutupOutput
                                : HouseMediaKind.Clip;
                    items.Add(new HouseMediaItem
                    {
                        Id = relative,
                        GameId = kind == HouseMediaKind.Buffer ? "ring-buffer" : second,
                        GameName = kind == HouseMediaKind.Buffer ? "Ring buffer" : second,
                        Name = info.Name,
                        Path = info.FullName,
                        Kind = kind,
                        SizeBytes = info.Length,
                        CreatedAt = new DateTimeOffset(info.CreationTimeUtc, TimeSpan.Zero),
                        LastAccessedAt = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
                        CutupReferences = 0
                    });
                }
            }
            catch { }
        }
        return items;
    }

    // ── Multi-venue registry ────────────────────────────────────────────────────────────────

    UIElement BuildVenues()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(Caption("MULTI-VENUE · CAMERAS AND DESKS PER VENUE WITH PERMISSIONS"));
        panel.Children.Add(_venueText);
        _localVenueNameBox.Width = 200;
        _localVenueIdBox.Width = 240;
        panel.Children.Add(Form(
            ("This venue name", _localVenueNameBox),
            ("This venue id", _localVenueIdBox)));
        panel.Children.Add(Caption("VENUES ON THE HOUSE REGISTRY"));
        _venueList.SelectionChanged += (_, _) => LoadSelectedVenue();
        panel.Children.Add(_venueList);
        _venueNameBox.Width = 180;
        _venueUrlBox.Width = 240;
        _venueCamerasBox.Width = 300;
        _venueDesksBox.Width = 300;
        _venueCamerasBox.ToolTip = "Camera names separated by commas, for example Court 1, Baseline";
        _venueDesksBox.ToolTip = "Desk names separated by commas, for example Review A, Coach desk";
        panel.Children.Add(Form(
            ("Venue name", _venueNameBox),
            ("LAN address", _venueUrlBox),
            ("Cameras", _venueCamerasBox),
            ("Desks", _venueDesksBox)));
        var permissions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        permissions.Children.Add(_venueOn);
        permissions.Children.Add(_venueView);
        permissions.Children.Add(_venueReview);
        permissions.Children.Add(_venueControl);
        permissions.Children.Add(_venuePublish);
        panel.Children.Add(permissions);
        panel.Children.Add(Buttons(
            Button("REGISTER VENUE", RegisterVenue),
            Button("REMOVE SELECTED", RemoveVenue, destructive: true),
            Button("SAVE LOCAL VENUE", SaveLocalVenue)));
        panel.Children.Add(Body("Cameras and review desks belong to a venue. The same registry and permission set lets a remote desk review a venue's angles over the LAN. A disabled venue or missing permission never shows its cameras."));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    void RefreshVenues()
    {
        var house = _operations.State.House;
        var registry = house.Venues;
        registry.Normalize();
        _venueText.Text = registry.Summary;
        _venueList.ItemsSource = registry.Venues.Select(venue => venue.Summary).ToList();
        if (_localVenueIdBox.Text.Trim().Length == 0)
        {
            _localVenueIdBox.Text = registry.LocalVenueId.Length > 0 ? registry.LocalVenueId : _venue.Store.State.VenueId;
            _localVenueNameBox.Text = registry.LocalVenueName.Length > 0 ? registry.LocalVenueName
                : _venue.Store.State.VenueName.Length > 0 ? _venue.Store.State.VenueName : Environment.MachineName;
        }
    }

    void LoadSelectedVenue()
    {
        var venues = _operations.State.House.Venues.Venues;
        if (_venueList.SelectedIndex < 0 || _venueList.SelectedIndex >= venues.Count) return;
        var venue = venues[_venueList.SelectedIndex];
        _venueNameBox.Text = venue.Name;
        _venueUrlBox.Text = venue.Url;
        _venueCamerasBox.Text = string.Join(", ", venue.Cameras);
        _venueDesksBox.Text = string.Join(", ", venue.Desks);
        _venueOn.IsChecked = venue.Enabled;
        _venueView.IsChecked = venue.Permissions.View;
        _venueReview.IsChecked = venue.Permissions.Review;
        _venueControl.IsChecked = venue.Permissions.Control;
        _venuePublish.IsChecked = venue.Permissions.Publish;
    }

    void SaveLocalVenue()
    {
        var house = _operations.State.House;
        var registry = house.Venues;
        var id = _localVenueIdBox.Text.Trim();
        if (id.Length == 0) id = Guid.NewGuid().ToString("N").ToUpperInvariant();
        registry.LocalVenueId = id;
        registry.LocalVenueName = _localVenueNameBox.Text.Trim();
        if (registry.LocalVenueName.Length == 0) registry.LocalVenueName = Environment.MachineName;
        _venue.Store.State.VenueId = registry.LocalVenueId;
        _venue.Store.State.VenueName = registry.LocalVenueName;
        _venue.Store.Save();
        _operations.Audit.Record("Local venue registered", $"{registry.LocalVenueName} · {registry.LocalVenueId}", "show");
        _operations.Save();
        _status.Text = $"Local venue saved · {registry.LocalVenueName}";
        RefreshVenues();
    }

    void RegisterVenue()
    {
        var registry = _operations.State.House.Venues;
        var existing = _venueList.SelectedIndex >= 0 && _venueList.SelectedIndex < registry.Venues.Count
            ? registry.Venues[_venueList.SelectedIndex] : null;
        var venue = new RemoteVenue
        {
            Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
            Name = _venueNameBox.Text,
            Url = _venueUrlBox.Text,
            Token = existing?.Token ?? "",
            Cameras = SplitVenueList(_venueCamerasBox.Text),
            Desks = SplitVenueList(_venueDesksBox.Text),
            Enabled = _venueOn.IsChecked == true,
            Permissions = new VenuePermissionSet
            {
                View = _venueView.IsChecked == true,
                Review = _venueReview.IsChecked == true,
                Control = _venueControl.IsChecked == true,
                Publish = _venuePublish.IsChecked == true
            }
        };
        venue.Normalize();
        registry.Register(venue);
        _operations.Audit.Record(existing is null ? "Venue registered" : "Venue updated", venue.Summary, "show");
        _operations.Save();
        _status.Text = $"Venue saved · {venue.Name}";
        RefreshVenues();
    }

    void RemoveVenue()
    {
        var registry = _operations.State.House.Venues;
        if (_venueList.SelectedIndex < 0 || _venueList.SelectedIndex >= registry.Venues.Count)
        {
            _status.Text = "Choose a venue first.";
            return;
        }
        var venue = registry.Venues[_venueList.SelectedIndex];
        if (MessageBox.Show(this, $"Remove {venue.Name} from the house registry?", "Remove venue",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        registry.Remove(venue.Id);
        _operations.Audit.Record("Venue removed", venue.Summary, "show");
        _operations.Save();
        _status.Text = $"Venue removed · {venue.Name}";
        RefreshVenues();
    }

    static List<string> SplitVenueList(string text) =>
        (text ?? "").Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(item => item.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    // ── Monitor ─────────────────────────────────────────────────────────────────────────────

    UIElement BuildMonitor()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(Caption("EVERY MACHINE, NODE AND DISPLAY"));
        panel.Children.Add(_monitorText);
        panel.Children.Add(_monitorList);
        panel.Children.Add(Buttons(Button("REFRESH", RefreshMonitor)));
        panel.Children.Add(Body("A node that stops reporting is shown stale or offline; it is never counted as healthy because it still exists in the venue file."));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    void RefreshMonitor()
    {
        var rows = MonitoringReport.Build(_operations.State.Failover.MachineName,
            _catalog.Displays, _venue.Store.State.Nodes, DateTimeOffset.Now);
        _monitorList.ItemsSource = rows
            .Select(row => $"{row.State.ToUpperInvariant(),-9} {row.Kind,-8} {row.Name} · {row.Detail}"
                + (row.Note.Length == 0 ? "" : $" · {row.Note}"))
            .ToList();
        _monitorText.Text = MonitoringReport.Summary(rows);
    }

    // ── Rollouts ────────────────────────────────────────────────────────────────────────────

    UIElement BuildRollouts()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(Caption("SIGNED NODE ROLLOUTS"));
        panel.Children.Add(_rolloutText);
        _rolloutName.Width = 160;
        _rolloutVersion.Width = 70;
        _rolloutHash.Width = 200;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_rolloutName);
        row.Children.Add(_rolloutVersion);
        row.Children.Add(_rolloutHash);
        row.Children.Add(Button("CREATE PLAN", CreateRollout));
        panel.Children.Add(row);
        panel.Children.Add(Caption("PLANS"));
        _rolloutList.SelectionChanged += (_, _) => RefreshRolloutTargets();
        panel.Children.Add(_rolloutList);
        panel.Children.Add(Caption("NODES IN THE SELECTED PLAN"));
        panel.Children.Add(_rolloutTargets);
        panel.Children.Add(Buttons(
            Button("STAGE", StageSelected),
            Button("REPORT OK", () => ApplySelected(true)),
            Button("REPORT FAILURE", () => ApplySelected(false), destructive: true),
            Button("ROLL BACK NODE", RollBackSelected),
            Button("ROLL BACK ALL", RollBackAll, destructive: true),
            Button("RESUME", ResumeSelected)));
        panel.Children.Add(Body("A rollout pauses on the first failed node. Nothing else is applied until an operator rolls back or resumes."));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    RolloutPlan? SelectedPlan => (_rolloutList.SelectedItem as RolloutRow)?.Plan;

    void CreateRollout()
    {
        var nodes = _venue.Store.State.Nodes;
        if (nodes.Count == 0) { _rolloutText.Text = "Add a node in the Venue window before pushing a package."; return; }
        var hash = _rolloutHash.Text.Trim();
        if (hash.Length == 0) { _rolloutText.Text = "Enter the package SHA-256 so the rollout can be signed."; return; }
        // A signature over an empty token proves nothing; ask for the venue token first.
        if (_operations.State.Failover.Token.Trim().Length == 0)
        {
            _rolloutText.Text = "Set the failover token on the Failover page first: a rollout is signed with it.";
            return;
        }
        var plan = _operations.CreateRollout(_rolloutName.Text, _rolloutVersion.Text, hash,
            _operations.State.Failover.Token, nodes);
        _rolloutText.Text = $"{plan.Name} created and signed for {plan.Targets.Count} node{(plan.Targets.Count == 1 ? "" : "s")}.";
        RefreshRollouts();
        _rolloutList.SelectedItem = _rolloutList.Items.OfType<RolloutRow>().FirstOrDefault(row => row.Plan.Id == plan.Id);
    }

    void StageSelected()
    {
        if (SelectedPlan is not { } plan) { _rolloutText.Text = "Choose a rollout plan first."; return; }
        var staged = plan.Stage();
        _operations.Audit.Record("Rollout staged", $"{plan.Name} · {staged} node{(staged == 1 ? "" : "s")}", "rollout");
        _operations.Save();
        _rolloutText.Text = $"{plan.Name} · {staged} node{(staged == 1 ? "" : "s")} staged.";
        RefreshRollouts();
    }

    void ApplySelected(bool ok)
    {
        if (SelectedPlan is not { } plan || _rolloutTargets.SelectedItem is not RolloutTargetRow row)
        {
            _rolloutText.Text = "Choose a plan and a node first.";
            return;
        }
        plan.Apply(row.Target.NodeId, ok, ok ? "" : "The node reported a failed apply.");
        _operations.Audit.Record(ok ? "Rollout applied" : "Rollout failed", $"{plan.Name} · {row.Target.NodeName}", "rollout");
        _operations.Save();
        _rolloutText.Text = ok
            ? $"{row.Target.NodeName} applied {plan.PackageVersion}."
            : $"{row.Target.NodeName} failed · the rollout is paused.";
        RefreshRollouts();
    }

    void RollBackSelected()
    {
        if (SelectedPlan is not { } plan || _rolloutTargets.SelectedItem is not RolloutTargetRow row)
        {
            _rolloutText.Text = "Choose a plan and a node first.";
            return;
        }
        var ok = plan.RollBack(row.Target.NodeId);
        _operations.Audit.Record("Rollout rolled back", $"{plan.Name} · {row.Target.NodeName}", "rollout");
        _operations.Save();
        _rolloutText.Text = ok ? $"{row.Target.NodeName} rolled back." : "That node has nothing to roll back.";
        RefreshRollouts();
    }

    void RollBackAll()
    {
        if (SelectedPlan is not { } plan) { _rolloutText.Text = "Choose a rollout plan first."; return; }
        var count = plan.RollBackAll();
        _operations.Audit.Record("Rollout rolled back", $"{plan.Name} · {count} node{(count == 1 ? "" : "s")}", "rollout");
        _operations.Save();
        _rolloutText.Text = $"{count} node{(count == 1 ? "" : "s")} rolled back.";
        RefreshRollouts();
    }

    void ResumeSelected()
    {
        if (SelectedPlan is not { } plan) { _rolloutText.Text = "Choose a rollout plan first."; return; }
        _rolloutText.Text = plan.Resume() ? $"{plan.Name} resumed." : "That rollout is not paused.";
        RefreshRollouts();
    }

    void RefreshRollouts()
    {
        var selected = SelectedPlan?.Id;
        _rolloutList.ItemsSource = _operations.State.Rollouts.Select(plan => new RolloutRow(plan)).ToList();
        _rolloutList.SelectedItem = _rolloutList.Items.OfType<RolloutRow>().FirstOrDefault(row => row.Plan.Id == selected);
        RefreshRolloutTargets();
    }

    void RefreshRolloutTargets()
    {
        if (SelectedPlan is not { } plan) { _rolloutTargets.ItemsSource = null; if (_rolloutText.Text.Length == 0) _rolloutText.Text = "No rollout plan yet."; return; }
        var selected = (_rolloutTargets.SelectedItem as RolloutTargetRow)?.Target.NodeId;
        _rolloutTargets.ItemsSource = plan.Targets.Select(target => new RolloutTargetRow(target)).ToList();
        _rolloutTargets.SelectedItem = _rolloutTargets.Items.OfType<RolloutTargetRow>()
            .FirstOrDefault(row => row.Target.NodeId == selected);
        _rolloutText.Text = $"{plan.Summary}"
            + (plan.Paused ? $" · paused: {plan.PausedReason}" : "")
            + $" · signature {(RolloutSignature.Verify(plan.PackageHash, plan.Signature, _operations.State.Failover.Token) ? "verified" : "NOT verified")}";
    }

    // ── Rehearsal ───────────────────────────────────────────────────────────────────────────

    UIElement BuildRehearsal()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(Caption("REHEARSE OR GO LIVE"));
        panel.Children.Add(_rehearsalText);
        panel.Children.Add(Buttons(
            Button("REHEARSE", StartRehearsal),
            Button("GO LIVE", StopRehearsal, destructive: true)));
        panel.Children.Add(Caption("PUBLISHES HELD"));
        panel.Children.Add(_heldList);
        panel.Children.Add(Body("Rehearsal runs every cue, macro and hand-over and withholds the publish. No frame reaches an audience output while it is on."));
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    void StartRehearsal()
    {
        _operations.State.Rehearsal.Start("Local operator");
        _catalog.Rehearsal = _operations.State.Rehearsal;
        _operations.Audit.Record("Rehearsal started", "Local operator", "show");
        _operations.Save();
        RefreshRehearsal();
    }

    void StopRehearsal()
    {
        var held = _operations.State.Rehearsal.Held.Count;
        _operations.State.Rehearsal.Stop();
        _operations.Audit.Record("Rehearsal ended", $"{held} publish{(held == 1 ? "" : "es")} were held", "show");
        _operations.Save();
        RefreshRehearsal();
    }

    void RefreshRehearsal()
    {
        var rehearsal = _operations.State.Rehearsal;
        _rehearsalText.Text = $"{(rehearsal.Enabled ? "REHEARSAL" : "LIVE")} · {rehearsal.Banner}"
            + (rehearsal.Enabled && rehearsal.StartedAt is { } at ? $" · since {at:HH:mm:ss} · {rehearsal.StartedBy}" : "");
        var items = rehearsal.Held.AsEnumerable().Reverse().ToList();
        if (_heldList.Items.Count != items.Count || _heldList.Items.Cast<string>().Skip(0).FirstOrDefault() != items.FirstOrDefault())
            _heldList.ItemsSource = items;
    }

    void RefreshAll()
    {
        RefreshAudit();
        RefreshFailover();
        RefreshCollaboration();
        RefreshBackups();
        RefreshPreShow();
        RefreshRetention();
        RefreshStorage();
        RefreshVenues();
        RefreshMonitor();
        RefreshRollouts();
        RefreshRehearsal();
        RefreshReviewFailover();
    }

    // ── small helpers ───────────────────────────────────────────────────────────────────────

    Button Button(string text, Action action, bool destructive = false)
    {
        var button = new Button
        {
            Content = text,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            MinHeight = 34,
            MinWidth = 92,
            Padding = new Thickness(12, 7, 12, 7),
            Margin = new Thickness(0, 0, 6, 0),
            Background = new SolidColorBrush(destructive ? Color.FromRgb(0xB3, 0x26, 0x1E) : Color.FromRgb(0x1E, 0x26, 0x31)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(destructive ? Color.FromRgb(0xE0, 0x5A, 0x52) : Color.FromRgb(0x3A, 0x47, 0x56))
        };
        ThemeManager.SetSkipTheme(button, true);
        button.Click += (_, _) => action();
        return button;
    }

    static TextBox Field(string text = "") => new()
    {
        Text = text, MinHeight = 28, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(6, 3, 6, 3),
        VerticalContentAlignment = VerticalAlignment.Center
    };

    static TextBlock Caption(string text) => new()
    {
        Text = text, FontSize = 10, FontWeight = FontWeights.Bold, Opacity = 0.7,
        Margin = new Thickness(0, 8, 0, 3)
    };

    static TextBlock Body(string text) => new()
    {
        Text = text, FontSize = 11, Opacity = 0.8, TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4, 0, 4)
    };

    static StackPanel Buttons(params UIElement[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 4) };
        foreach (var item in items) row.Children.Add(item);
        return row;
    }

    static StackPanel Form(params (string Label, UIElement Field)[] fields)
    {
        var panel = new StackPanel();
        foreach (var (label, field) in fields)
        {
            panel.Children.Add(Caption(label));
            panel.Children.Add(field);
        }
        return panel;
    }

    static double Number(string? text, double fallback, double min, double max)
    {
        var clean = (text ?? "").Trim();
        if (!double.TryParse(clean, NumberStyles.Float, CultureInfo.CurrentCulture, out var value)
            && !double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return Math.Clamp(fallback, min, max);
        return Math.Clamp(value, min, max);
    }

    sealed record BackupRow(BackupPoint Point)
    {
        public override string ToString() => Point.Summary;
    }

    sealed record RolloutRow(RolloutPlan Plan)
    {
        public override string ToString() => Plan.Summary;
    }

    sealed record RolloutTargetRow(RolloutTarget Target)
    {
        public override string ToString() => $"{Target.NodeName} · {Target.StateLabel}"
            + (Target.Error.Length == 0 ? "" : $" · {Target.Error}");
    }
}
