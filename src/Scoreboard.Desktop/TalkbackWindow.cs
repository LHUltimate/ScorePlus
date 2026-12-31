using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using NAudio.Wave;
using Scoreboard.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Scoreboard.Desktop;

/// <summary>
/// Push-to-talk between the operator and the room, on three independent lines. Each line has its
/// own microphone, its own speaker or headphone target and its own level, so a stage manager, a
/// referee and a commentator can each be called without re-patching. Holding one button opens that
/// line's microphone and sends it to that line's speaker, and the programme mix in the stream is
/// bypassed while the button is down. Letting go closes the microphone and the programme is back at
/// once, with no state to undo.
/// </summary>
public sealed class TalkbackWindow : Window
{
    /// <summary>One talkback line: which microphone, which speaker, how loud.</summary>
    public sealed class LineSettings
    {
        /// <summary>Old local microphone index. Kept so an older talkback.json still loads.</summary>
        public int Microphone { get; set; } = -1;
        /// <summary>Stable microphone choice: local:&lt;index&gt; or peer:&lt;nodeId&gt;:mic:&lt;index&gt;.</summary>
        public string MicrophoneId { get; set; } = "";
        public string? Output { get; set; }
        public double Volume { get; set; } = 1;
        /// <summary>True: talking mutes the programme mix. False: the programme mix stays audible.</summary>
        public bool BypassProgramMix { get; set; } = true;
    }

    /// <summary>
    /// The saved file. The three old fields are kept so a talkback.json written before lines
    /// existed still loads: that old single setting becomes line 1. A file written before pages
    /// existed keeps its single set of lines as page 1.
    /// </summary>
    sealed class SavedSettings
    {
        public int Microphone { get; set; } = -1;
        public string? Output { get; set; }
        public double Volume { get; set; } = 1;
        public List<LineSettings>? Lines { get; set; }
        public List<SavedPage>? Pages { get; set; }
        public int Page { get; set; }
    }

    /// <summary>One page of talkback: its own three lines, each with its own microphone and target.</summary>
    sealed class SavedPage
    {
        public string Name { get; set; } = "";
        public List<LineSettings> Lines { get; set; } = [];
    }

    sealed class Line
    {
        public required int Number { get; init; }
        public required ComboBox Microphones { get; init; }
        // The microphone id behind each microphone row, in list order.
        public required List<string> MicrophoneIds { get; init; }
        public required ComboBox Outputs { get; init; }
        // The device id behind each output row, in list order (a string item cannot carry it).
        public required List<string> OutputIds { get; init; }
        public required Slider Volume { get; init; }
        public required Button Lock { get; init; }
        public required Button Bypass { get; init; }
        public required Button Talk { get; init; }
        public required TextBlock Status { get; init; }
        public LineSettings Settings { get; set; } = new();
        /// <summary>Latched talk: when on, the line stays open without holding the talk button.</summary>
        public bool Locked { get; set; }
    }

    const int LineCount = 3;

    /// <summary>How many pages the window can hold. Each page is three lines, so eight is plenty.</summary>
    const int MaxPages = 8;

    static TalkbackWindow? _open;

    /// <summary>Raised after a local page or line change, so Work Together can send it.</summary>
    public static event Action? SharedChanged;

    static bool _applyingShared;
    string? _pendingSharedJson;

    readonly List<Line> _lines = [];
    readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
    readonly TextBlock _pageHint = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 0, 0, 12) };
    readonly WrapPanel _pageStrip = new() { VerticalAlignment = VerticalAlignment.Center };
    // Pages: a stage-manager page, a referee page and a commentator page each keep their own
    // microphones and targets, so a show does not re-patch three lines between calls.
    List<SavedPage> _pages = [];
    int _page;
    int _activeLine = -1;
    PeerMicTalk? _remoteMicTalk;
    PeerTalk? _peerTalk;
    readonly DispatcherTimer _deviceRefresh = new() { Interval = TimeSpan.FromSeconds(2) };
    string _deviceSignature = "";

    public TalkbackWindow()
    {
        Title = "Talkback";
        Width = 580;
        Height = 760;
        MinWidth = 500;
        MinHeight = 520;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        // The window takes the operator theme instead of a hardcoded navy: the console, the studio
        // and this window then read as one program whatever palette is chosen.
        SetResourceReference(BackgroundProperty, "OperatorPanelBrush");
        SetResourceReference(ForegroundProperty, "OperatorTextBrush");
        // Push the saved palette into this window's resources, so a light theme and the operator's
        // accent reach the controls built in code rather than only the shipped dark shades.
        try { ThemeManager.Apply(this, PreferencesStore.Load().Theme); } catch { }
        LoadSettings();
        Content = Build();
        // The lines exist now, so the saved choice goes into each one before the device lists are
        // filled. Filling first would write the defaults back over the saved file.
        ApplySettings();
        Loaded += (_, _) => FillDevices();
        Loaded += (_, _) => Focus();
        Loaded += (_, _) => _deviceRefresh.Start();
        Closed += (_, _) =>
        {
            _deviceRefresh.Stop();
            EndTalk();
            if (ReferenceEquals(_open, this)) _open = null;
        };
        // A pushed button that is still down when the window loses focus would stay open forever,
        // unless the line is locked on: a locked line stays open until its lock is turned off.
        Deactivated += (_, _) => ReleaseTalk();
        // Space is press-and-hold, like the buttons: release ends the line, so a tapped key can
        // never leave line 1 talking with no way back. A locked line stays open.
        KeyDown += (_, e) => { if (e.Key == Key.Space && _lines.Count > 0) { StartTalk(0); e.Handled = true; } };
        KeyUp += (_, e) => { if (e.Key == Key.Space) ReleaseTalk(); };
        KeyUp += (_, e) => { if (e.Key == Key.Space) { ReleaseTalk(); e.Handled = true; } };
        _deviceRefresh.Tick += (_, _) => RefreshDevicesIfChanged();
    }

    /// <summary>The one talkback window, so the top-row button and the window share one state.</summary>
    public static TalkbackWindow Open()
    {
        if (_open is null)
        {
            _open = new TalkbackWindow();
            if (Application.Current?.MainWindow is { IsVisible: true } owner && !ReferenceEquals(owner, _open))
                _open.Owner = owner;
            _open.Show();
        }
        else if (!_open.IsVisible) _open.Show();
        _open.Activate();
        return _open;
    }

    /// <summary>A production switcher binding can hold or toggle any line without the window focused.</summary>
    public static void StartLine(int line) => Open().StartTalk(Math.Clamp(line, 0, LineCount - 1));

    public static void StopLine() => _open?.EndTalk();

    /// <summary>Ends a held line, but leaves a locked-on line talking.</summary>
    public void ReleaseTalk()
    {
        if (_activeLine < 0) return;
        var line = GetLine(_activeLine);
        if (line is { Locked: true }) return;
        EndTalk();
    }

    /// <summary>Press once to open a line, press again to close it (a latching talk key on a panel).</summary>
    public static void ToggleLine(int line)
    {
        line = Math.Clamp(line, 0, LineCount - 1);
        var window = Open();
        if (window._activeLine == line) window.EndTalk();
        else window.StartTalk(line);
    }

    /// <summary>Used by the main window's top-row button while the mouse is held on it. Line 1.</summary>
    public static void Push(bool down)
    {
        // The click that opens the window must not also talk: opening is one action, holding the
        // button to talk is another. Only a press with the window already up starts a line.
        var wasOpen = _open is { IsVisible: true };
        if (down)
        {
            Open();
            if (wasOpen) _open?.StartTalk(0);
        }
        else _open?.ReleaseTalk();
    }

    UIElement Build()
    {
        var panel = new StackPanel { Margin = new Thickness(16) };

        panel.Children.Add(new TextBlock
        {
            Text = "TALKBACK",
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 4)
        });
        _hint.Text = "Three lines. Hold a line's button, or the microphone button in the top row (line 1), "
                   + "to talk to that line's speaker or headset. LOCK keeps a line open without holding; "
                   + "BYPASS MIX ON mutes the programme mix while you talk, OFF keeps it audible. "
                   + "Microphones and speakers/headsets on other Work Together machines are listed too.";
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        panel.Children.Add(_hint);

        panel.Children.Add(BuildPageStrip());
        _pageHint.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        panel.Children.Add(_pageHint);

        for (var index = 0; index < LineCount; index++) panel.Children.Add(BuildLine(index));

        var refresh = new Button { Content = "REFRESH DEVICES", Margin = new Thickness(0, 4, 0, 0), MinHeight = 30 };
        refresh.SetResourceReference(Control.BackgroundProperty, "OperatorSurfaceBrush");
        refresh.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        refresh.Click += (_, _) => FillDevices();
        panel.Children.Add(refresh);

        return new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = panel
        };
    }

    UIElement BuildLine(int index)
    {
        // Plain text items, not device records: a themed combo item can print the record's own form
        // ("MicrophoneDevice { Index = 0, ... }") whatever DisplayMemberPath says.
        var microphones = new ComboBox { MinWidth = 210, Margin = new Thickness(0, 0, 8, 0) };
        // Plain text items here too, for the same reason: the record's own form must never show.
        var outputs = new ComboBox { MinWidth = 210 };
        var microphoneIds = new List<string>();
        var outputIds = new List<string>();
        var volume = new Slider { Minimum = 0, Maximum = 1, Value = 1, Width = 170, VerticalAlignment = VerticalAlignment.Center };
        var lockButton = new Button
        {
            Content = "LOCK · OFF",
            MinHeight = 34,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "Click to lock this line on so the microphone stays open without holding. Click again to close it."
        };
        lockButton.SetResourceReference(Control.BackgroundProperty, "OperatorSurfaceBrush");
        lockButton.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        lockButton.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        var bypassButton = new Button
        {
            Content = "BYPASS MIX · ON",
            MinHeight = 34,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            ToolTip = "On: talking mutes the programme mix. Off: the programme mix stays audible while talking."
        };
        bypassButton.SetResourceReference(Control.BackgroundProperty, "OperatorSurfaceBrush");
        bypassButton.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        bypassButton.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        var talk = new Button
        {
            Content = $"HOLD TO TALK · LINE {index + 1}",
            MinHeight = 54,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 10, 0, 6)
        };
        talk.SetResourceReference(Control.BackgroundProperty, "OperatorSurfaceBrush");
        talk.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        talk.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");

        var status = new TextBlock { Text = "Ready.", TextWrapping = TextWrapping.Wrap, FontSize = 11 };
        status.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");

        var line = new Line
        {
            Number = index,
            Microphones = microphones,
            MicrophoneIds = microphoneIds,
            Outputs = outputs,
            OutputIds = outputIds,
            Volume = volume,
            Lock = lockButton,
            Bypass = bypassButton,
            Talk = talk,
            Status = status
        };
        _lines.Add(line);

        var card = new Border
        {
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 12),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };
        card.SetResourceReference(Border.BackgroundProperty, "OperatorSurfaceBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "OperatorBorderBrush");

        var body = new StackPanel();
        var title = new TextBlock { Text = $"LINE {index + 1}", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        body.Children.Add(title);

        body.Children.Add(Row("MICROPHONE", microphones));
        body.Children.Add(Row("TALK TO (SPEAKER OR HEADPHONES)", outputs));

        var volumeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
        volumeRow.Children.Add(Label("LEVEL"));
        volumeRow.Children.Add(volume);
        var percent = new TextBlock { Text = "%", Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        percent.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        volumeRow.Children.Add(percent);
        body.Children.Add(volumeRow);

        var toggleRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
        toggleRow.Children.Add(lockButton);
        toggleRow.Children.Add(bypassButton);
        body.Children.Add(toggleRow);

        TalkBindings(line);
        body.Children.Add(talk);
        body.Children.Add(status);

        card.Child = body;
        return card;
    }

    void TalkBindings(Line line)
    {
        var index = line.Number;

        line.Microphones.SelectionChanged += (_, _) =>
        {
            if (line.Microphones.SelectedIndex >= 0 && line.Microphones.SelectedIndex < line.MicrophoneIds.Count)
            {
                var id = line.MicrophoneIds[line.Microphones.SelectedIndex];
                line.Settings.MicrophoneId = id;
                line.Settings.Microphone = int.TryParse(id.StartsWith("local:", StringComparison.Ordinal) ? id[6..] : "", out var local) ? local : -1;
            }
            SaveSettings();
        };
        line.Outputs.SelectionChanged += (_, _) =>
        {
            if (line.Outputs.SelectedIndex >= 0 && line.Outputs.SelectedIndex < line.OutputIds.Count)
                line.Settings.Output = line.OutputIds[line.Outputs.SelectedIndex];
            SaveSettings();
        };
        line.Volume.ValueChanged += (_, _) =>
        {
            line.Settings.Volume = line.Volume.Value;
            if (_activeLine == index && LocalMicIndex(line.Settings) is var localMic && localMic >= 0)
                MicrophoneFeed.Get(localMic).SetVolume(line.Volume.Value);
            if (_activeLine == index) _remoteMicTalk?.SetVolume(line.Volume.Value);
            SaveSettings();
        };

        // Lock is a latch: turn it on to keep the line open with no button held, turn it off to
        // end the line. The line's bypass button decides whether talking mutes the programme mix.
        line.Lock.Click += (_, _) => ToggleLock(line);
        line.Bypass.Click += (_, _) => ToggleBypass(line);

        // Push to talk: down holds the microphone open, up releases it. A locked line stays open.
        // Dragging off the button while talking is normal on a touch surface, so mouse leave is
        // not a release.
        line.Talk.PreviewMouseLeftButtonDown += (_, e) =>
        {
            StartTalk(index);
            line.Talk.CaptureMouse();
            e.Handled = true;
        };
        line.Talk.PreviewMouseLeftButtonUp += (_, e) =>
        {
            ReleaseTalk();
            line.Talk.ReleaseMouseCapture();
            e.Handled = true;
        };
        line.Talk.LostMouseCapture += (_, _) => ReleaseTalk();
    }

    StackPanel Row(string text, FrameworkElement field)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        row.Children.Add(Label(text));
        row.Children.Add(field);
        return row;
    }

    TextBlock Label(string text)
    {
        var label = new TextBlock
        {
            Text = text,
            Width = 190,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "OperatorTextBrush");
        return label;
    }

    string DeviceSignature()
    {
        var localMics = string.Join("|", MicrophoneFeed.NamedDevices().Select(device => $"{device.Index}:{device.Name}"));
        var localOuts = string.Join("|", AudioRouter.Devices().Select(device => $"{device.Id}:{device.Name}"));
        var peers = string.Join("|", TalkbackSharing.LoadPeers().Select(peer =>
            $"{peer.NodeId}:{peer.Machine}:{peer.Address}:{peer.Port}:"
            + string.Join(",", peer.Capture.Select(device => $"c{device.Id}:{device.Name}")) + ":"
            + string.Join(",", peer.Render.Select(device => $"r{device.Id}:{device.Name}"))));
        return localMics + "||" + localOuts + "||" + peers;
    }

    void RefreshDevicesIfChanged()
    {
        if (IsTalking || _lines.Any(line => line.Microphones.IsDropDownOpen || line.Outputs.IsDropDownOpen)) return;
        if (string.Equals(DeviceSignature(), _deviceSignature, StringComparison.Ordinal)) return;
        FillDevices();
    }

    void FillDevices()
    {
        var microphones = MicrophoneFeed.NamedDevices().ToList();
        var outputs = AudioRouter.Devices().ToList();
        var peers = TalkbackSharing.LoadPeers()
            .Where(peer => !string.IsNullOrWhiteSpace(peer.Address) && peer.Port > 0)
            .OrderBy(peer => peer.Machine, StringComparer.OrdinalIgnoreCase).ThenBy(peer => peer.NodeId, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _deviceSignature = DeviceSignature();

        foreach (var line in _lines)
        {
            line.Microphones.Items.Clear();
            line.MicrophoneIds.Clear();
            foreach (var device in microphones)
            {
                // A device with no readable name is shown by its position, never by the record's
                // printed form, which read "MicrophoneDevice { Index = 0, Name = ... }".
                line.MicrophoneIds.Add($"local:{device.Index}");
                line.Microphones.Items.Add(string.IsNullOrWhiteSpace(device.Name)
                    ? $"Microphone {device.Index + 1}"
                    : device.Name);
            }
            // Microphones on other machines: a Work Together peer or node publishes its capture
            // devices with its exchange/health. The talk line streams that microphone over HTTP.
            foreach (var peer in peers)
                foreach (var device in peer.Capture)
                {
                    line.MicrophoneIds.Add($"peer:{peer.NodeId}:mic:{device.Id}");
                    line.Microphones.Items.Add($"{peer.Machine} · {device.Name} (other machine)");
                }
            var wantedMic = (line.Settings.MicrophoneId ?? "").Trim();
            if (wantedMic.Length == 0 && line.Settings.Microphone >= 0) wantedMic = $"local:{line.Settings.Microphone}";
            var chosen = line.MicrophoneIds.IndexOf(wantedMic);
            if (chosen < 0) chosen = line.MicrophoneIds.FindIndex(id => id == "local:0");
            if (chosen < 0 && line.MicrophoneIds.Count > 0) chosen = 0;
            line.Microphones.SelectedIndex = chosen;
            if (chosen >= 0 && chosen < line.MicrophoneIds.Count)
            {
                line.Settings.MicrophoneId = line.MicrophoneIds[chosen];
                line.Settings.Microphone = int.TryParse(line.Settings.MicrophoneId.StartsWith("local:", StringComparison.Ordinal)
                    ? line.Settings.MicrophoneId[6..] : "", out var localMic) ? localMic : -1;
            }

            line.Outputs.Items.Clear();
            line.OutputIds.Clear();
            foreach (var device in outputs)
            {
                line.OutputIds.Add(device.Id);
                line.Outputs.Items.Add(string.IsNullOrWhiteSpace(device.Name) ? "Speaker" : device.Name);
            }
            // Other machines on the network: a speaker or headphone on the far machine is a valid
            // talkback target exactly like a local one.
            foreach (var peer in peers)
                foreach (var device in peer.Render)
                {
                    line.OutputIds.Add($"peer:{peer.NodeId}:{device.Id}");
                    line.Outputs.Items.Add($"{peer.Machine} · {device.Name} (other machine)");
                }

            var saved = line.OutputIds.IndexOf(line.Settings.Output ?? "");
            line.Outputs.SelectedIndex = saved >= 0 ? saved : line.Outputs.Items.Count > 0 ? 0 : -1;

            line.Volume.Value = Math.Clamp(line.Settings.Volume, 0, 1);
            if (!IsTalking || _activeLine != line.Number)
                line.Status.Text = line.Microphones.Items.Count == 0
                    ? "No microphone found. Connect one, or check the other machine is online."
                    : "Ready.";
            RefreshLineButtons(line);
        }

        _hint.Text = microphones.Count == 0 && peers.All(peer => peer.Capture.Count == 0)
            ? "No microphone found. Connect one or open Work Together with a peer, then refresh devices."
            : "Three lines. Hold a line's button, or use LOCK to keep a line open without holding. "
              + "BYPASS MIX ON mutes the programme mix while talking; OFF keeps it audible. "
              + "Microphones and headsets on other Work Together machines are listed too.";
    }

    static int LocalMicIndex(LineSettings settings)
    {
        var id = (settings.MicrophoneId ?? "").Trim();
        if (id.StartsWith("local:", StringComparison.Ordinal) && int.TryParse(id[6..], out var index)) return index;
        return id.Length == 0 ? settings.Microphone : -1;
    }

    void RefreshLineButtons(Line line)
    {
        var lineNumber = line.Number + 1;
        var talking = _activeLine == line.Number;
        line.Talk.Content = talking
            ? (line.Locked ? $"LOCKED ON · LINE {lineNumber} · CLICK LOCK TO END" : $"TALKING · LINE {lineNumber} · RELEASE TO RETURN")
            : $"HOLD TO TALK · LINE {lineNumber}";
        line.Talk.SetResourceReference(Control.BackgroundProperty, talking ? "Accent" : "OperatorSurfaceBrush");
        line.Lock.Content = line.Locked ? "LOCK · ON" : "LOCK · OFF";
        line.Lock.SetResourceReference(Control.BackgroundProperty, line.Locked ? "Accent" : "OperatorSurfaceBrush");
        line.Bypass.Content = line.Settings.BypassProgramMix ? "BYPASS MIX · ON" : "BYPASS MIX · OFF";
        line.Bypass.SetResourceReference(Control.BackgroundProperty, line.Settings.BypassProgramMix ? "Accent" : "OperatorSurfaceBrush");
    }

    void ToggleLock(Line line)
    {
        if (line.Locked)
        {
            line.Locked = false;
            if (_activeLine == line.Number) EndTalk();
            else RefreshLineButtons(line);
            return;
        }
        if (_activeLine != line.Number)
        {
            // Start the line before latching it: StartTalk calls EndTalk, which clears idle
            // latches (including this one if it were set first).
            StartTalk(line.Number);
            if (_activeLine != line.Number) return;
        }
        line.Locked = true;
        ApplyMixBypass(line.Settings.BypassProgramMix);
        RefreshLineButtons(line);
    }

    void ToggleBypass(Line line)
    {
        line.Settings.BypassProgramMix = !line.Settings.BypassProgramMix;
        SaveSettings();
        RefreshLineButtons(line);
        if (_activeLine == line.Number)
        {
            ApplyMixBypass(line.Settings.BypassProgramMix);
            line.Status.Text = line.Settings.BypassProgramMix
                ? "Talking · programme mix bypassed."
                : "Talking · programme mix stays on.";
        }
        else
        {
            line.Status.Text = line.Settings.BypassProgramMix
                ? "Ready. Talking will bypass the programme mix."
                : "Ready. Talking will keep the programme mix on.";
        }
    }

    void ApplyMixBypass(bool bypass) =>
        SystemAudioTap.Duck = bypass ? 0f : 1f;

    void FailTalk(Line target, string message)
    {
        target.Status.Text = message;
        target.Locked = false;
        SystemAudioTap.Duck = 1f;
        RefreshLineButtons(target);
    }

    /// <summary>Opens one line's microphone to its speaker or headset, local or on another machine.</summary>
    public void StartTalk(int line)
    {
        if (GetLine(line) is not { } target) return;
        if (_activeLine == line) { RefreshLineButtons(target); return; }
        EndTalk();
        var micId = (target.Settings.MicrophoneId ?? "").Trim();
        if (micId.Length == 0 && target.Settings.Microphone >= 0) micId = $"local:{target.Settings.Microphone}";
        if (micId.Length == 0) { FailTalk(target, "Choose a microphone first."); return; }
        var chosen = target.Settings.Output ?? "";
        var talkingTo = target.Outputs.SelectedIndex >= 0 && target.Outputs.SelectedIndex < target.Outputs.Items.Count
            ? target.Outputs.Items[target.Outputs.SelectedIndex] as string
            : null;
        if (micId.StartsWith("peer:", StringComparison.Ordinal))
        {
            // A microphone on another machine. Its PCM comes over HTTP and plays on the chosen
            // local headset/speaker, or is sent on to another peer's headset.
            var micBits = micId.Split(':', 4);
            var sourcePeer = micBits.Length == 4 && micBits[2].Equals("mic", StringComparison.Ordinal)
                ? TalkbackSharing.LoadPeers().FirstOrDefault(p => p.NodeId == micBits[1]) : null;
            if (sourcePeer is null || string.IsNullOrWhiteSpace(sourcePeer.Address) || sourcePeer.Port <= 0
                || !int.TryParse(micBits![3], out var remoteMic) || remoteMic < 0)
            {
                FailTalk(target, "That microphone's machine is not on the network now. Refresh devices.");
                return;
            }
            string? localOutput = null, targetAddress = null, targetRender = null;
            var targetPort = 0;
            if (chosen.StartsWith("peer:", StringComparison.Ordinal))
            {
                var outBits = chosen.Split(':', 3);
                var targetPeer = outBits.Length == 3 ? TalkbackSharing.LoadPeers().FirstOrDefault(p => p.NodeId == outBits[1]) : null;
                if (targetPeer is null || string.IsNullOrWhiteSpace(targetPeer.Address) || targetPeer.Port <= 0)
                {
                    FailTalk(target, "That machine's headset is not on the network now. Refresh devices.");
                    return;
                }
                targetAddress = targetPeer.Address; targetPort = targetPeer.Port; targetRender = outBits[2];
            }
            else localOutput = chosen;
            var remote = new PeerMicTalk();
            remote.Failed += message =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!ReferenceEquals(_remoteMicTalk, remote) || _activeLine != line) return;
                    EndTalk();
                    if (GetLine(line) is { } failedLine) failedLine.Status.Text = message;
                }));
            };
            if (!remote.Start(sourcePeer.Address, sourcePeer.Port, remoteMic, localOutput,
                    targetAddress, targetPort, targetRender, target.Volume.Value, out var startError))
            {
                remote.Dispose();
                FailTalk(target, startError);
                return;
            }
            _remoteMicTalk?.Dispose();
            _remoteMicTalk = remote;
        }
        else if (micId.StartsWith("local:", StringComparison.Ordinal) && int.TryParse(micId[6..], out var micIndex) && micIndex >= 0)
        {
            if (chosen.StartsWith("peer:", StringComparison.Ordinal))
            {
                // A speaker on another machine. The voice travels as raw PCM to that machine, which
                // plays it on the named device; nothing is written to disk on either side.
                var bits = chosen.Split(':', 3);
                var peer = bits.Length == 3 ? TalkbackSharing.LoadPeers().FirstOrDefault(p => p.NodeId == bits[1]) : null;
                if (peer is null || string.IsNullOrWhiteSpace(peer.Address) || peer.Port <= 0)
                {
                    FailTalk(target, "That machine is not on the network now. Refresh devices.");
                    return;
                }
                _peerTalk?.Dispose();
                _peerTalk = new PeerTalk();
                _peerTalk.Start(peer.Address, peer.Port, bits[2], micIndex, target.Volume.Value);
                if (_peerTalk.Error is { Length: > 0 } peerError)
                {
                    var message = peerError;
                    _peerTalk.Dispose();
                    _peerTalk = null;
                    FailTalk(target, message);
                    return;
                }
            }
            else
            {
                var feed = MicrophoneFeed.Get(micIndex);
                feed.SetVolume(target.Volume.Value);
                feed.Start(chosen);
                if (feed.Error is { Length: > 0 } error)
                {
                    var message = error;
                    FailTalk(target, message);
                    return;
                }
            }
        }
        else
        {
            FailTalk(target, "Choose a microphone first.");
            return;
        }
        _activeLine = line;
        // The operator is heard in the room instead of the programme unless the line is set to
        // leave the programme mix on. Nothing else is touched, so the mix returns on release.
        ApplyMixBypass(target.Settings.BypassProgramMix);
        target.Status.Text = $"Talking to {talkingTo ?? "the default speaker"}" + (target.Settings.BypassProgramMix
            ? " · programme mix bypassed."
            : " · programme mix stays on.");
        RefreshLineButtons(target);
    }

    /// <summary>Closes the open line, clears its lock and restores the programme mix immediately.</summary>
    public void EndTalk()
    {
        SystemAudioTap.Duck = 1f;
        if (_activeLine < 0)
        {
            foreach (var idle in _lines.Where(item => item.Locked))
            {
                idle.Locked = false;
                RefreshLineButtons(idle);
            }
            return;
        }
        var line = _activeLine;
        _activeLine = -1;
        _remoteMicTalk?.Dispose();
        _remoteMicTalk = null;
        _peerTalk?.Dispose();
        _peerTalk = null;
        if (GetLine(line) is not { } target) return;
        var localMic = LocalMicIndex(target.Settings);
        if (localMic >= 0) MicrophoneFeed.Get(localMic).Stop();
        target.Locked = false;
        target.Status.Text = "Programme back on air.";
        RefreshLineButtons(target);
        if (_pendingSharedJson is { Length: > 0 } pending)
        {
            _pendingSharedJson = null;
            ApplySharedJson(pending);
        }
    }

    public bool IsTalking => _activeLine >= 0;

    /// <summary>The line that is talking, or -1. The top-row button uses line 1.</summary>
    public int TalkingLine => _activeLine;

    Line? GetLine(int index) => index >= 0 && index < _lines.Count ? _lines[index] : null;

    static string SettingsPath => AppPaths.Combine("talkback.json");

    /// <summary>A JSON snapshot of every page and the current page, for Work Together.</summary>
    public static string CaptureSharedJson()
    {
        try
        {
            if (_open is { } open) return open.SnapshotSharedJson();
            return File.Exists(SettingsPath) ? File.ReadAllText(SettingsPath) : "";
        }
        catch { return ""; }
    }

    string SnapshotSharedJson()
    {
        CaptureCurrentPage();
        var pages = _pages.Where(page => page is not null).Select(page => new SavedPage
        {
            Name = page.Name ?? "",
            Lines = NormalisePage(page.Lines)
        }).ToList();
        if (pages.Count == 0) pages.Add(NewPage());
        var pageIndex = Math.Clamp(_page, 0, pages.Count - 1);
        return JsonSerializer.Serialize(new SavedSettings
        {
            Lines = pages[pageIndex].Lines.Select(Normalise).ToList(),
            Pages = pages,
            Page = pageIndex
        }, new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
    }

    /// <summary>
    /// Applies a peer's pages and current page to the open window (or the next one to open).
    /// The local window is not treated as a new local edit, so the value is not echoed back out.
    /// </summary>
    public static bool ApplySharedJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        SavedSettings? saved;
        try
        {
            saved = JsonSerializer.Deserialize<SavedSettings>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch { return false; }
        if (saved is null) return false;
        var pages = ParsePages(saved, out var page);
        if (_open is { } open)
        {
            if (!open.Dispatcher.CheckAccess())
            {
                open.Dispatcher.BeginInvoke(new Action(() => ApplySharedJson(json)));
                return true;
            }
            if (open.IsTalking)
            {
                open._pendingSharedJson = json;
                return true;
            }
            open.ApplySharedPages(pages, page);
            return true;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var normalized = new SavedSettings
            {
                Lines = pages[page].Lines.Select(Normalise).ToList(),
                Pages = pages,
                Page = page
            };
            var temp = SettingsPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(normalized,
                new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull }));
            File.Move(temp, SettingsPath, true);
            return true;
        }
        catch { return false; }
    }

    void ApplySharedPages(List<SavedPage> pages, int page)
    {
        _applyingShared = true;
        try
        {
            _pages = pages;
            _page = Math.Clamp(page, 0, Math.Max(0, _pages.Count - 1));
            _settings = _pages[_page].Lines;
            ApplySettings();
            FillDevices();
            RebuildPageStrip();
            SaveSettings();
        }
        finally { _applyingShared = false; }
    }

    static List<SavedPage> ParsePages(SavedSettings saved, out int page)
    {
        var pages = new List<SavedPage>();
        page = 0;
        if (saved.Pages is { Count: > 0 })
        {
            foreach (var stored in saved.Pages.Take(MaxPages))
            {
                if (stored is null) continue;
                pages.Add(new SavedPage { Name = stored.Name ?? "", Lines = NormalisePage(stored.Lines) });
            }
            page = saved.Page;
        }
        else if (saved.Lines is { Count: > 0 })
        {
            pages.Add(new SavedPage { Lines = NormalisePage(saved.Lines) });
        }
        else if (saved.Microphone >= 0 || saved.Output is not null)
        {
            var lines = NormalisePage(null);
            lines[0] = Normalise(new LineSettings
            {
                Microphone = saved.Microphone,
                Output = saved.Output,
                Volume = saved.Volume
            });
            pages.Add(new SavedPage { Lines = lines });
        }
        if (pages.Count == 0) pages.Add(NewPage());
        page = Math.Clamp(page, 0, pages.Count - 1);
        return pages;
    }

    void LoadSettings()
    {
        var pages = new List<SavedPage>();
        var page = 0;
        try
        {
            if (File.Exists(SettingsPath))
            {
                var saved = JsonSerializer.Deserialize<SavedSettings>(File.ReadAllText(SettingsPath));
                if (saved is not null)
                {
                    if (saved.Pages is { Count: > 0 })
                    {
                        foreach (var stored in saved.Pages.Take(MaxPages))
                        {
                            if (stored is null) continue;
                            pages.Add(new SavedPage { Name = stored.Name ?? "", Lines = NormalisePage(stored.Lines) });
                        }
                        page = saved.Page;
                    }
                    else if (saved.Lines is { Count: > 0 })
                    {
                        // A file from before pages: its lines become page 1.
                        pages.Add(new SavedPage { Lines = NormalisePage(saved.Lines) });
                    }
                    else if (saved.Microphone >= 0 || saved.Output is not null)
                    {
                        // A file from before the three lines: the single setting becomes line 1.
                        var lines = NormalisePage(null);
                        lines[0] = Normalise(new LineSettings
                        {
                            Microphone = saved.Microphone,
                            Output = saved.Output,
                            Volume = saved.Volume
                        });
                        pages.Add(new SavedPage { Lines = lines });
                    }
                }
            }
        }
        catch { }
        if (pages.Count == 0) pages.Add(NewPage());
        _pages = pages;
        // A file that names a page the window no longer has falls back to the first page.
        _page = Math.Clamp(page, 0, _pages.Count - 1);
        _settings = _pages[_page].Lines;
    }

    /// <summary>Exactly three lines, whatever the file held: a short or long list is padded or cut.</summary>
    static List<LineSettings> NormalisePage(List<LineSettings>? lines)
    {
        var result = Enumerable.Range(0, LineCount).Select(_ => new LineSettings()).ToList();
        if (lines is null) return result;
        for (var index = 0; index < LineCount && index < lines.Count; index++)
            if (lines[index] is not null) result[index] = Normalise(lines[index]);
        return result;
    }

    static SavedPage NewPage() => new()
    {
        Lines = Enumerable.Range(0, LineCount).Select(_ => new LineSettings()).ToList()
    };

    static LineSettings Normalise(LineSettings? line)
    {
        var volume = line?.Volume ?? 1;
        return new LineSettings
        {
            Microphone = line?.Microphone ?? -1,
            MicrophoneId = (line?.MicrophoneId ?? "").Trim(),
            Output = line?.Output,
            Volume = Math.Clamp(double.IsFinite(volume) ? volume : 1, 0, 1),
            BypassProgramMix = line?.BypassProgramMix ?? true
        };
    }

    List<LineSettings> _settings = [];

    /// <summary>
    /// Copies the built lines into the page they belong to. The lines hold the page's own settings
    /// objects, so a control change is already in the page; this keeps the list in step.
    /// </summary>
    void CaptureCurrentPage()
    {
        if (_lines.Count != LineCount || _page < 0 || _page >= _pages.Count) return;
        _pages[_page].Lines = _lines.Select(line => line.Settings).ToList();
    }

    void SaveSettings()
    {
        CaptureCurrentPage();
        var pages = _pages.Select(page => new SavedPage
        {
            Name = page.Name,
            Lines = page.Lines.Select(Normalise).ToList()
        }).ToList();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new SavedSettings
            {
                // The current page is also written to the old field, so a build without pages still
                // opens on the lines the operator was using.
                Lines = pages[Math.Clamp(_page, 0, pages.Count - 1)].Lines,
                Pages = pages,
                Page = _page
            }, new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull }));
        }
        catch { }
        if (!_applyingShared)
        {
            try { SharedChanged?.Invoke(); } catch { }
        }
    }

    /// <summary>Puts the saved settings into the built controls once the window has its lines.</summary>
    void ApplySettings()
    {
        for (var index = 0; index < _lines.Count && index < _settings.Count; index++)
            _lines[index].Settings = _settings[index];
    }

    // ---- Pages -------------------------------------------------------------------------------

    /// <summary>The page strip: one button per page, then + and −. It wraps, so it fits the window
    /// at its smallest size instead of pushing the lines off the bottom.</summary>
    UIElement BuildPageStrip()
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10), LastChildFill = true };
        var label = Label("PAGE");
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);
        row.Children.Add(_pageStrip);
        RebuildPageStrip();
        return row;
    }

    void RebuildPageStrip()
    {
        _pageStrip.Children.Clear();
        for (var index = 0; index < _pages.Count; index++)
        {
            var number = index;
            var button = new Button
            {
                Content = $"{index + 1}", MinWidth = 34, MinHeight = 28, FontSize = 11,
                Margin = new Thickness(0, 0, 4, 0),
                ToolTip = index == _page
                    ? $"Page {index + 1} is on the desk"
                    : $"Show page {index + 1}: its own three lines"
            };
            // The current page carries the accent, so the desk reads at a glance.
            button.SetResourceReference(Control.BackgroundProperty, index == _page ? "Accent" : "OperatorSurfaceBrush");
            button.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
            button.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
            button.Click += (_, _) => SwitchPage(number);
            _pageStrip.Children.Add(button);
        }
        var add = new Button
        {
            Content = "+", MinWidth = 30, MinHeight = 28, FontSize = 12, Margin = new Thickness(4, 0, 4, 0),
            ToolTip = "Add a page: it starts empty"
        };
        add.SetResourceReference(Control.BackgroundProperty, "OperatorSurfaceBrush");
        add.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        add.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        add.Click += (_, _) => AddPage();
        _pageStrip.Children.Add(add);
        var remove = new Button
        {
            Content = "−", MinWidth = 30, MinHeight = 28, FontSize = 12,
            ToolTip = "Remove this page"
        };
        remove.SetResourceReference(Control.BackgroundProperty, "OperatorSurfaceBrush");
        remove.SetResourceReference(Control.ForegroundProperty, "OperatorTextBrush");
        remove.SetResourceReference(Control.BorderBrushProperty, "OperatorBorderBrush");
        remove.Click += (_, _) => RemovePage();
        _pageStrip.Children.Add(remove);
        _pageHint.Text = $"Page {_page + 1} of {_pages.Count} · each page keeps its own three lines and its own routing.";
    }

    void SwitchPage(int index)
    {
        if (index < 0 || index >= _pages.Count || index == _page) return;
        // A held button belongs to the page it was pressed on. Changing the page under it would
        // point the open microphone at another page's speaker, so the desk asks for the release
        // first and never closes a live line by itself.
        if (IsTalking)
        {
            _pageHint.Text = "Release the talk button before changing pages.";
            return;
        }
        CaptureCurrentPage();
        _page = index;
        _settings = _pages[_page].Lines;
        ApplySettings();
        FillDevices();
        RebuildPageStrip();
        SaveSettings();
    }

    void AddPage()
    {
        if (_pages.Count >= MaxPages)
        {
            _pageHint.Text = $"The window holds {MaxPages} pages. Remove one before adding another.";
            return;
        }
        if (IsTalking)
        {
            _pageHint.Text = "Release the talk button before adding a page.";
            return;
        }
        CaptureCurrentPage();
        _pages.Add(NewPage());
        _page = _pages.Count - 1;
        _settings = _pages[_page].Lines;
        ApplySettings();
        FillDevices();
        RebuildPageStrip();
        SaveSettings();
    }

    void RemovePage()
    {
        if (_pages.Count <= 1)
        {
            _pageHint.Text = "The window keeps at least one page.";
            return;
        }
        if (IsTalking)
        {
            _pageHint.Text = "Release the talk button before removing a page.";
            return;
        }
        _pages.RemoveAt(_page);
        // A removed page falls back to the first page, so the window is never left with no page.
        _page = Math.Clamp(_page, 0, _pages.Count - 1);
        _settings = _pages[_page].Lines;
        ApplySettings();
        FillDevices();
        RebuildPageStrip();
        SaveSettings();
    }

}

/// <summary>
/// The audio endpoints a machine offers for talkback, and the path that carries talkback between
/// machines. A machine publishes its speakers and microphones with its node health; the console
/// lists them as "machine · speaker" beside its own. A target is stored as
/// peer:&lt;nodeId&gt;:&lt;deviceId&gt;, and a held line sends 48 kHz PCM to that machine, which plays it on
/// the named speaker through WASAPI. No file, no encoder and no permanent stream.
/// </summary>
public static class TalkbackSharing
{
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, PeerSession> Sessions = new();
    static readonly object DirectoryGate = new();
    static readonly object ShareGate = new();
    static string _endpointNodeId = "console";
    static string _endpointMachine = Environment.MachineName;
    static int _endpointPort;
    static TalkbackDeviceShare? _cachedLocalShare;
    static DateTime _cachedAt = DateTime.MinValue;
    static string _cachedKey = "";

    /// <summary>The current Work Together shared token, used on peer talkback requests.</summary>
    public static string WorkTogetherToken { get; set; } = "";

    sealed class PeerSession
    {
        public required NAudio.Wave.BufferedWaveProvider Buffer { get; init; }
        public required NAudio.Wave.IWavePlayer Output { get; init; }
        public DateTime Last { get; set; } = DateTime.UtcNow;
    }

    static string PeersPath => AppPaths.Combine("talkback-peers.json");

    static string LocalAddress()
    {
        try
        {
            using var socket = new System.Net.Sockets.Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect("8.8.8.8", 65530);
            if (socket.LocalEndPoint is IPEndPoint endPoint) return endPoint.Address.ToString();
        }
        catch { }
        try
        {
            var host = Dns.GetHostAddresses(Dns.GetHostName());
            return host.FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork)?.ToString() ?? "127.0.0.1";
        }
        catch { return ""; }
    }

    /// <summary>Work Together registers its listening port here so peer machines and nodes can reach this machine.</summary>
    public static void RegisterLocalEndpoint(string? nodeId, string? machine, int port)
    {
        lock (ShareGate)
        {
            _endpointNodeId = string.IsNullOrWhiteSpace(nodeId) ? "console" : nodeId.Trim();
            _endpointMachine = string.IsNullOrWhiteSpace(machine) ? Environment.MachineName : machine.Trim();
            _endpointPort = port is > 0 and <= 65535 ? port : 0;
            _cachedLocalShare = null;
        }
    }

    /// <summary>The share for this machine, using the port last registered by Work Together or Node mode.
    /// Device enumeration is cached briefly so the 500 ms Work Together exchange does not poll audio COM.</summary>
    public static TalkbackDeviceShare LocalRegistered()
    {
        lock (ShareGate)
        {
            var key = $"{_endpointNodeId}|{_endpointMachine}|{_endpointPort}";
            if (_cachedLocalShare is not null && _cachedKey == key
                && (DateTime.UtcNow - _cachedAt).TotalSeconds < 1) return _cachedLocalShare;
            _cachedLocalShare = Local(_endpointNodeId, _endpointMachine, _endpointPort);
            _cachedKey = key;
            _cachedAt = DateTime.UtcNow;
            return _cachedLocalShare;
        }
    }

    public static string HostForUrl(string? address)
    {
        var clean = (address ?? "").Trim().TrimEnd('/');
        if (clean.Contains(':', StringComparison.Ordinal) && !clean.StartsWith('[')) clean = $"[{clean}]";
        return clean;
    }

    /// <summary>This machine's endpoints. Read fresh each time, so a late headset shows up.</summary>
    public static TalkbackDeviceShare Local(string nodeId, string machine, int port)
    {
        var render = new List<TalkbackDevice>();
        var capture = new List<TalkbackDevice>();
        try
        {
            foreach (var device in AudioRouter.Devices())
                render.Add(new TalkbackDevice(device.Id, string.IsNullOrWhiteSpace(device.Name) ? "Speaker" : device.Name, "speaker"));
        }
        catch { }
        try
        {
            foreach (var device in MicrophoneFeed.NamedDevices())
                capture.Add(new TalkbackDevice(device.Index.ToString(), string.IsNullOrWhiteSpace(device.Name) ? $"Microphone {device.Index + 1}" : device.Name, "microphone"));
        }
        catch { }
        return new TalkbackDeviceShare
        {
            NodeId = nodeId, Machine = machine, Render = render, Capture = capture,
            Address = LocalAddress(), Port = port is > 0 and <= 65535 ? port : 0
        };
    }

    public static string AsJson(this TalkbackDeviceShare share) => JsonSerializer.Serialize(share);

    static List<TalkbackDeviceShare> ReadPeersUnlocked()
    {
        try
        {
            if (!File.Exists(PeersPath)) return [];
            var list = JsonSerializer.Deserialize<List<TalkbackDeviceShare>>(File.ReadAllText(PeersPath),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return list?.Where(peer => peer is not null).ToList() ?? [];
        }
        catch { return []; }
    }

    static void WritePeersUnlocked(List<TalkbackDeviceShare> peers)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PeersPath)!);
            var temp = PeersPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(peers,
                new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull }));
            File.Move(temp, PeersPath, true);
        }
        catch { /* a read-only profile must not stop talkback on this machine */ }
    }

    /// <summary>Every other machine's endpoints we have heard from, from Work Together exchanges and node health.</summary>
    public static IReadOnlyList<TalkbackDeviceShare> LoadPeers()
    {
        lock (DirectoryGate)
        {
            return ReadPeersUnlocked()
                .Where(peer => !string.IsNullOrWhiteSpace(peer.Address) && peer.Port > 0)
                .OrderBy(peer => peer.Machine, StringComparer.OrdinalIgnoreCase)
                .ThenBy(peer => peer.NodeId, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    static TalkbackDeviceShare CleanPeer(TalkbackDeviceShare peer)
    {
        static List<TalkbackDevice> CleanDevices(List<TalkbackDevice>? devices)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<TalkbackDevice>();
            foreach (var device in devices ?? [])
            {
                if (device is null || string.IsNullOrWhiteSpace(device.Id)) continue;
                var id = device.Id.Trim();
                if (!seen.Add(id)) continue;
                result.Add(new TalkbackDevice(id,
                    string.IsNullOrWhiteSpace(device.Name) ? "Device" : device.Name.Trim(),
                    string.IsNullOrWhiteSpace(device.Kind) ? "audio" : device.Kind.Trim()));
                if (result.Count >= 64) break;
            }
            return result;
        }
        return peer with
        {
            NodeId = (peer.NodeId ?? "").Trim(),
            Machine = (peer.Machine ?? "").Trim(),
            Address = (peer.Address ?? "").Trim(),
            Port = peer.Port is > 0 and <= 65535 ? peer.Port : 0,
            Render = CleanDevices(peer.Render),
            Capture = CleanDevices(peer.Capture)
        };
    }

    /// <summary>Adds or updates one machine's share in talkback-peers.json. Invalid or unreachable
    /// shares (no address or port) are ignored so the dropdown never lists a dead target.</summary>
    public static void RecordPeer(TalkbackDeviceShare? peer)
    {
        if (peer is null) return;
        var clean = CleanPeer(peer);
        if (clean.NodeId.Length == 0 || clean.Address.Length == 0 || clean.Port <= 0) return;
        lock (DirectoryGate)
        {
            var peers = ReadPeersUnlocked();
            var index = peers.FindIndex(existing => string.Equals(existing.NodeId, clean.NodeId, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                if (SamePeer(peers[index], clean)) return;
                peers[index] = clean;
            }
            else peers.Add(clean);
            WritePeersUnlocked(peers.TakeLast(32).ToList());
        }
    }

    static bool SamePeer(TalkbackDeviceShare left, TalkbackDeviceShare right) =>
        string.Equals(left.Machine, right.Machine, StringComparison.Ordinal)
        && string.Equals(left.Address, right.Address, StringComparison.Ordinal)
        && left.Port == right.Port
        && (left.Render ?? []).SequenceEqual(right.Render ?? [])
        && (left.Capture ?? []).SequenceEqual(right.Capture ?? []);

    /// <summary>Parses a peer's TalkbackDevices JSON and records it with fallback identity and address.</summary>
    public static TalkbackDeviceShare? RecordPeerJson(string? json, string? fallbackNodeId, string? fallbackMachine,
        string? fallbackAddress, int fallbackPort)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        TalkbackDeviceShare? share;
        try
        {
            share = JsonSerializer.Deserialize<TalkbackDeviceShare>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch { return null; }
        if (share is null) return null;
        var clean = CleanPeer(share with
        {
            NodeId = string.IsNullOrWhiteSpace(share.NodeId) ? fallbackNodeId ?? "" : share.NodeId,
            Machine = string.IsNullOrWhiteSpace(share.Machine) ? fallbackMachine ?? "" : share.Machine,
            Address = !string.IsNullOrWhiteSpace(fallbackAddress) ? fallbackAddress! : share.Address,
            Port = share.Port > 0 ? share.Port : fallbackPort
        });
        RecordPeer(clean);
        return clean;
    }

    public static bool IsMicrophoneIndex(int index)
    {
        try { return index >= 0 && index < NAudio.Wave.WaveInEvent.DeviceCount; }
        catch { return false; }
    }

    static void AddTokenHeader(HttpRequestMessage request)
    {
        var token = WorkTogetherToken;
        if (!string.IsNullOrWhiteSpace(token)) request.Headers.TryAddWithoutValidation("X-ScorePlus-Token", token);
    }

    /// <summary>Plays a talkback chunk on one speaker. A session keeps one player open, so the
    /// sound is continuous instead of a new device open per packet.</summary>
    public static bool PlayOnDevice(string session, string deviceId, byte[] pcm, int count)
    {
        if (count <= 0) return false;
        try
        {
            if (!Sessions.TryGetValue(session, out var state))
            {
                NAudio.CoreAudioApi.MMDevice? device = null;
                if (!string.IsNullOrWhiteSpace(deviceId))
                {
                    try
                    {
                        using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                        device = enumerator.GetDevice(deviceId);
                    }
                    catch { }
                }
                NAudio.Wave.IWavePlayer output = device is null
                    ? new NAudio.Wave.WaveOutEvent()
                    : new NAudio.Wave.WasapiOut(device, NAudio.CoreAudioApi.AudioClientShareMode.Shared, false, 60);
                // Two seconds of lead, and a slow peer drops its oldest sound instead of running
                // further and further behind the operator's voice.
                var buffer = new NAudio.Wave.BufferedWaveProvider(new NAudio.Wave.WaveFormat(48000, 16, 1))
                {
                    DiscardOnBufferOverflow = true
                };
                output.Init(buffer);
                output.Play();
                state = new PeerSession { Buffer = buffer, Output = output };
                Sessions[session] = state;
            }
            state.Last = DateTime.UtcNow;
            state.Buffer.AddSamples(pcm, 0, count);
            Sweep();
            return true;
        }
        catch { return false; }
    }

    /// <summary>Closes one playback session immediately when its talk line ends.</summary>
    public static void StopPlayback(string session)
    {
        if (!Sessions.TryRemove(session, out var state)) return;
        try { state.Output.Stop(); state.Output.Dispose(); } catch { }
    }

    /// <summary>Stops a session that has gone quiet for four seconds, so a dropped link releases
    /// the speaker instead of holding a player open.</summary>
    static void Sweep()
    {
        foreach (var pair in Sessions.ToArray())
        {
            if (DateTime.UtcNow - pair.Value.Last < TimeSpan.FromSeconds(4)) continue;
            if (!Sessions.TryRemove(pair.Key, out var state)) continue;
            try { state.Output.Stop(); state.Output.Dispose(); } catch { }
        }
    }

    /// <summary>Streams one capture device as raw 48 kHz / 16-bit / mono PCM over HTTP until the
    /// client disconnects or the token is cancelled. The capture device is always released on exit.</summary>
    public static async Task StreamMicrophoneHttpAsync(Stream stream, int deviceIndex, CancellationToken token)
    {
        async Task Reply(int code, string reason, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {reason}\r\nContent-Type: text/plain\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
            try { await stream.WriteAsync(head, token).ConfigureAwait(false); await stream.WriteAsync(bytes, token).ConfigureAwait(false); await stream.FlushAsync(token).ConfigureAwait(false); } catch { }
        }
        if (!IsMicrophoneIndex(deviceIndex))
        {
            await Reply(404, "Not Found", "{\"error\":\"microphone not found\"}").ConfigureAwait(false);
            return;
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var wave = new NAudio.Wave.WaveInEvent
        {
            DeviceNumber = deviceIndex,
            WaveFormat = new NAudio.Wave.WaveFormat(48000, 16, 1),
            BufferMilliseconds = 60,
            NumberOfBuffers = 3
        };
        var channel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(12)
        {
            SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.DropOldest
        });
        void OnData(object? sender, NAudio.Wave.WaveInEventArgs e)
        {
            if (e.BytesRecorded <= 0) return;
            var pcm = new byte[e.BytesRecorded];
            Array.Copy(e.Buffer, pcm, e.BytesRecorded);
            channel.Writer.TryWrite(pcm);
        }
        wave.DataAvailable += OnData;
        wave.RecordingStopped += (_, _) => channel.Writer.TryComplete();
        try { wave.StartRecording(); }
        catch (Exception ex)
        {
            await Reply(503, "Service Unavailable", JsonSerializer.Serialize(new { error = ex.Message })).ConfigureAwait(false);
            return;
        }
        try
        {
            var header = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\n"
                + "Cache-Control: no-store\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(header, linked.Token).ConfigureAwait(false);
            await stream.FlushAsync(linked.Token).ConfigureAwait(false);
            while (await channel.Reader.WaitToReadAsync(linked.Token).ConfigureAwait(false))
            {
                while (channel.Reader.TryRead(out var pcm))
                {
                    await stream.WriteAsync(pcm, linked.Token).ConfigureAwait(false);
                    await stream.FlushAsync(linked.Token).ConfigureAwait(false);
                }
            }
        }
        catch { /* the client closed the line or the show is stopping */ }
        finally
        {
            linked.Cancel();
            try { wave.DataAvailable -= OnData; } catch { }
            try { wave.StopRecording(); } catch { }
        }
    }
}

/// <summary>
/// One talkback line aimed at another machine. The microphone is captured here (16-bit, 48 kHz,
/// mono) and each buffer is posted to the peer as raw PCM, in order, so packets never overtake
/// one another and the far speaker hears a held button as a continuous voice.
/// </summary>
sealed class PeerTalk : IDisposable
{
    readonly System.Net.Http.HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(4) };
    readonly SemaphoreSlim _one = new(1, 1);
    readonly string _session = Guid.NewGuid().ToString("N");
    NAudio.Wave.WaveInEvent? _mic;
    string _url = "";
    public string? Error { get; private set; }

    public void Start(string address, int port, string deviceId, int microphone, double volume)
    {
        _url = $"http://{TalkbackSharing.HostForUrl(address)}:{port}/talkback?session={_session}&device={Uri.EscapeDataString(deviceId)}";
        try
        {
            var level = Math.Clamp(double.IsFinite(volume) ? volume : 1, 0, 1);
            _mic = new NAudio.Wave.WaveInEvent
            {
                DeviceNumber = Math.Max(0, microphone),
                WaveFormat = new NAudio.Wave.WaveFormat(48000, 16, 1),
                BufferMilliseconds = 60,
                NumberOfBuffers = 3
            };
            _mic.DataAvailable += (_, e) =>
            {
                var pcm = new byte[e.BytesRecorded];
                for (var index = 0; index + 1 < pcm.Length; index += 2)
                {
                    var sample = (short)(BitConverter.ToInt16(e.Buffer, index) * level);
                    pcm[index] = (byte)(sample & 0xFF);
                    pcm[index + 1] = (byte)((sample >> 8) & 0xFF);
                }
                _ = Post(pcm);
            };
            _mic.StartRecording();
        }
        catch (Exception ex)
        {
            Error = $"That microphone could not open: {ex.Message}";
        }
    }

    async Task Post(byte[] pcm)
    {
        await _one.WaitAsync().ConfigureAwait(false);
        try
        {
            using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, _url);
            request.Content = new System.Net.Http.ByteArrayContent(pcm);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            var token = TalkbackSharing.WorkTogetherToken;
            if (!string.IsNullOrWhiteSpace(token)) request.Headers.TryAddWithoutValidation("X-ScorePlus-Token", token);
            using var response = await _http.SendAsync(request).ConfigureAwait(false);
        }
        catch { /* a lost peer must not stop the operator's own talkback */ }
        finally { _one.Release(); }
    }

    public void Stop()
    {
        try { _mic?.StopRecording(); } catch { }
        try { _mic?.Dispose(); } catch { }
        _mic = null;
    }

    public void Dispose() { Stop(); _http.Dispose(); _one.Dispose(); }
}

/// <summary>
/// Talkback whose microphone is on another machine: the peer's microphone streams raw PCM over
/// HTTP and this machine plays it on a local headset/speaker, or forwards it to a third machine's
/// speaker. Volume is applied locally before playing.
/// </summary>
sealed class PeerMicTalk : IDisposable
{
    readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    readonly HttpClient _post = new() { Timeout = TimeSpan.FromSeconds(4) };
    readonly SemaphoreSlim _one = new(1, 1);
    readonly CancellationTokenSource _stop = new();
    readonly string _session = Guid.NewGuid().ToString("N");
    Task? _pump;
    string _urlMic = "";
    string? _postUrl;
    string _localDeviceId = "";
    double _volume = 1;
    bool _disposed;
    public string? Error { get; private set; }
    public event Action<string>? Failed;

    public bool Start(string sourceAddress, int sourcePort, int microphone, string? localOutput,
        string? targetAddress, int targetPort, string? targetRender, double volume, out string error)
    {
        error = "";
        if (microphone < 0)
        {
            error = "Choose a microphone on the other machine.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(sourceAddress) || sourcePort <= 0)
        {
            error = "That microphone's machine is not on the network now. Refresh devices.";
            return false;
        }
        _urlMic = $"http://{TalkbackSharing.HostForUrl(sourceAddress)}:{sourcePort}/talkback/mic?device={microphone}";
        _localDeviceId = localOutput ?? "";
        if (!string.IsNullOrWhiteSpace(targetAddress) && targetPort > 0 && !string.IsNullOrWhiteSpace(targetRender))
            _postUrl = $"http://{TalkbackSharing.HostForUrl(targetAddress)}:{targetPort}/talkback?session={_session}&device={Uri.EscapeDataString(targetRender)}";
        _volume = Math.Clamp(double.IsFinite(volume) ? volume : 1, 0, 1);
        _pump = Task.Run(() => PumpAsync(_stop.Token));
        return true;
    }

    public void SetVolume(double volume) => Volatile.Write(ref _volume,
        Math.Clamp(double.IsFinite(volume) ? volume : 1, 0, 1));

    void Notify(string message)
    {
        Error = message;
        try { Failed?.Invoke(message); } catch { }
    }

    static byte[] Scale(byte[] source, int count, double level)
    {
        var pcm = new byte[count];
        if (level >= 0.999)
        {
            Array.Copy(source, pcm, count);
            return pcm;
        }
        for (var index = 0; index + 1 < count; index += 2)
        {
            var sample = (short)(BitConverter.ToInt16(source, index) * level);
            pcm[index] = (byte)(sample & 0xFF);
            pcm[index + 1] = (byte)((sample >> 8) & 0xFF);
        }
        return pcm;
    }

    async Task PumpAsync(CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _urlMic);
            var shared = TalkbackSharing.WorkTogetherToken;
            if (!string.IsNullOrWhiteSpace(shared)) request.Headers.TryAddWithoutValidation("X-ScorePlus-Token", shared);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Notify(response.StatusCode == HttpStatusCode.NotFound
                    ? "That microphone is not available on the other machine."
                    : $"The microphone on the other machine refused the line (HTTP {(int)response.StatusCode}).");
                return;
            }
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[3840];
            while (!token.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read <= 0) break;
                var pcm = Scale(buffer, read, Volatile.Read(ref _volume));
                if (_postUrl is not null) await ForwardAsync(pcm, token).ConfigureAwait(false);
                else TalkbackSharing.PlayOnDevice("peermic:" + _session, _localDeviceId, pcm, pcm.Length);
            }
            if (!token.IsCancellationRequested) Notify("The microphone on the other machine stopped sending sound.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) Notify("Could not hear the microphone on the other machine: " + ex.Message);
        }
    }

    async Task ForwardAsync(byte[] pcm, CancellationToken token)
    {
        await _one.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _postUrl);
            request.Content = new ByteArrayContent(pcm);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            var shared = TalkbackSharing.WorkTogetherToken;
            if (!string.IsNullOrWhiteSpace(shared)) request.Headers.TryAddWithoutValidation("X-ScorePlus-Token", shared);
            using var response = await _post.SendAsync(request, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch { /* a lost target peer must not stop the remote microphone stream */ }
        finally { _one.Release(); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _stop.Cancel(); } catch { }
        TalkbackSharing.StopPlayback("peermic:" + _session);
        try { _http.Dispose(); } catch { }
        try { _post.Dispose(); } catch { }
    }
}
