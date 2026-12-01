using System.Globalization;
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
    readonly ScorebugCatalog _catalog;
    readonly GameEngine _engine;
    readonly VenueEngine _venue;
    readonly OperationsStore _operations;
    readonly string _theme;
    readonly Func<IReadOnlyList<string>>? _snapshotFiles;
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Style? _tabStyle;
    FailoverLink? _link;
    DateTimeOffset _monitorRefreshed = DateTimeOffset.MinValue;

    // Operators
    readonly ListBox _operatorList = new() { Height = 168 };
    readonly TextBox _operatorName = Field();
    readonly TextBox _operatorPin = Field();
    readonly ComboBox _operatorRole = new() { MinHeight = 30 };
    readonly TextBlock _sessionText = Body("");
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
    readonly TextBlock _status = Body("");
    readonly TabControl _tabs = new();

    public OperationsWindow(ScorebugCatalog catalog, GameEngine engine, VenueEngine venue, OperationsStore operations,
        string theme = "Dark", Func<IReadOnlyList<string>>? snapshotFiles = null)
    {
        _catalog = catalog;
        _engine = engine;
        _venue = venue;
        _operations = operations;
        _theme = theme;
        _snapshotFiles = snapshotFiles;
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
        ThemeManager.Apply(this, theme);
        // The show's own audit trail is the one this window reads and the console writes.
        _engine.Audit = _operations.Audit;
        _catalog.Rehearsal = _operations.State.Rehearsal;
        _tick.Tick += (_, _) => Tick();
        _tick.Start();
        RefreshOperators();
        RefreshAudit();
        RefreshFailover();
        RefreshBackups();
        RefreshMonitor();
        RefreshRollouts();
        RefreshRehearsal();
        Closed += (_, _) => { _tick.Stop(); _link?.Dispose(); _link = null; };
    }

    public OperationsStore Operations => _operations;
    public TabControl Pages => _tabs;
    public ListBox OperatorList => _operatorList;
    public ListBox AuditList => _auditList;
    public ListBox MonitorList => _monitorList;
    public ListBox RolloutList => _rolloutList;
    public ListBox RolloutTargetList => _rolloutTargets;
    public TextBlock RehearsalText => _rehearsalText;
    public TextBlock FailoverText => _failoverText;
    public int HeldCount => _operations.State.Rehearsal.Held.Count;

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
        header.Children.Add(Body("Who is signed in, which machine owns the show, the backups, every machine on the network, the node rollout and the rehearsal switch."));
        header.Children.Add(_sessionText);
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
        _tabs.Items.Add(Tab("Operators", BuildOperators()));
        _tabs.Items.Add(Tab("Audit", BuildAudit()));
        _tabs.Items.Add(Tab("Failover", BuildFailover()));
        _tabs.Items.Add(Tab("Backups", BuildBackups()));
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

    // ── Operators ───────────────────────────────────────────────────────────────────────────

    UIElement BuildOperators()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(Caption("SIGNED IN"));
        panel.Children.Add(Buttons(
            Button("SIGN IN", SignInSelected),
            Button("SIGN OUT", () => { _operations.SignOut(); RefreshAll(); }),
            Button("REMOVE", RemoveSelected, destructive: true)));
        panel.Children.Add(Caption("OPERATORS"));
        _operatorList.SelectionChanged += (_, _) => LoadOperator();
        panel.Children.Add(_operatorList);
        _operatorRole.ItemsSource = Enum.GetValues<OperatorRole>()
            .Select(role => new RoleChoice(role, OperatorPermissions.Label(role))).ToArray();
        _operatorRole.SelectedIndex = (int)OperatorRole.Admin;
        _operatorPin.Width = 90;
        _operatorPin.ToolTip = "Optional four-digit guard. Leave blank for no PIN";
        _operatorName.Width = 200;
        panel.Children.Add(Caption("NAME, ROLE AND PIN"));
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_operatorName);
        row.Children.Add(_operatorRole);
        row.Children.Add(_operatorPin);
        panel.Children.Add(row);
        panel.Children.Add(Buttons(
            Button("ADD OPERATOR", AddOperator),
            Button("SET PIN", SetPinForSelected)));
        panel.Children.Add(Caption("PERMISSIONS FOR THE SELECTED ROLE"));
        var permissions = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11, Opacity = 0.75 };
        void ShowRole()
        {
            var role = (_operatorRole.SelectedItem as RoleChoice)?.Role ?? OperatorRole.Admin;
            permissions.Text = string.Join(" · ", OperatorPermissions.For(role).Select(permission => permission.ToString()))
                + (OperatorPermissions.For(role).Count == 0 ? "watch only" : "");
        }
        _operatorRole.SelectionChanged += (_, _) => ShowRole();
        ShowRole();
        panel.Children.Add(permissions);
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    void RefreshOperators()
    {
        var session = _operations.Session;
        _sessionText.Text = session.PermissionLine;
        var selectedId = (_operatorList.SelectedItem as OperatorRow)?.Account.Id;
        _operatorList.ItemsSource = _operations.State.Operators
            .Select(account => new OperatorRow(account)).ToList();
        _operatorList.SelectedItem = _operatorList.Items.OfType<OperatorRow>()
            .FirstOrDefault(row => row.Account.Id == selectedId);
    }

    void LoadOperator()
    {
        if (_operatorList.SelectedItem is not OperatorRow row) return;
        _operatorName.Text = row.Account.Name;
        _operatorRole.SelectedItem = _operatorRole.Items.OfType<RoleChoice>()
            .FirstOrDefault(choice => choice.Role == row.Account.Role);
    }

    void AddOperator()
    {
        var name = _operatorName.Text.Trim();
        if (name.Length == 0) { _status.Text = "Type a name for the operator first."; return; }
        var role = (_operatorRole.SelectedItem as RoleChoice)?.Role ?? OperatorRole.Admin;
        var account = _operations.AddOperator(name, role, _operatorPin.Text);
        _status.Text = $"Added {account.Name} · {OperatorPermissions.ShortLabel(role)}. Sign in from the list.";
        RefreshAll();
    }

    void SignInSelected()
    {
        if (_operatorList.SelectedItem is not OperatorRow row) { _status.Text = "Choose an operator first."; return; }
        _status.Text = _operations.SignIn(row.Account.Id, _operatorPin.Text, out var message) ? message : message;
        _engine.Audit = _operations.Audit;
        RefreshAll();
    }

    void SetPinForSelected()
    {
        if (_operatorList.SelectedItem is not OperatorRow row) { _status.Text = "Choose an operator first."; return; }
        row.Account.SetPin(_operatorPin.Text);
        _operations.Audit.Record("PIN changed", row.Account.Name, "operator");
        _operations.Save();
        _status.Text = _operatorPin.Text.Trim().Length == 0 ? "PIN cleared." : "PIN set.";
        RefreshAll();
    }

    void RemoveSelected()
    {
        if (_operatorList.SelectedItem is not OperatorRow row) { _status.Text = "Choose an operator first."; return; }
        _operations.RemoveOperator(row.Account.Id);
        _status.Text = $"Removed {row.Account.Name}.";
        RefreshAll();
    }

    // ── Audit ───────────────────────────────────────────────────────────────────────────────

    UIElement BuildAudit()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(Caption("WHO CHANGED IT?"));
        _auditTime.Width = 80;
        _auditTime.ToolTip = "24-hour time, for example 19:42. The nearest entry within a minute answers.";
        _auditSearch.Width = 200;
        _auditCategory.ItemsSource = new[] { "Any", "score", "clock", "show", "backup", "rollout", "operator", "device" };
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
        panel.Children.Add(Body("Every score, clock change, layout publish, backup, rollout and sign-in is recorded with the operator who made it. The trail travels in operations.json."));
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
        _operations.State.Rehearsal.Start(_operations.Session.Name);
        _catalog.Rehearsal = _operations.State.Rehearsal;
        _operations.Audit.Record("Rehearsal started", _operations.Session.Name, "show");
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
        RefreshOperators();
        RefreshAudit();
        RefreshFailover();
        RefreshBackups();
        RefreshMonitor();
        RefreshRollouts();
        RefreshRehearsal();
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

    sealed record RoleChoice(OperatorRole Role, string Label)
    {
        public override string ToString() => Label;
    }

    sealed record OperatorRow(OperatorAccount Account)
    {
        public override string ToString() =>
            $"{Account.Name} · {OperatorPermissions.ShortLabel(Account.Role)}"
            + (Account.Enabled ? "" : " · off")
            + (_signedIn(Account) ? " · SIGNED IN" : "")
            + (Account.HasPin ? " · PIN" : "");

        static bool _signedIn(OperatorAccount account) =>
            account.LastSignedInAt is { } at && (DateTimeOffset.Now - at).TotalMinutes < 1;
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
