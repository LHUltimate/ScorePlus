using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Scoreboard.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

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
        public int Microphone { get; set; } = -1;
        public string? Output { get; set; }
        public double Volume { get; set; } = 1;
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
        public required ComboBox Outputs { get; init; }
        // The device id behind each output row, in list order (a string item cannot carry it).
        public required List<string> OutputIds { get; init; }
        public required Slider Volume { get; init; }
        public required Button Talk { get; init; }
        public required TextBlock Status { get; init; }
        public LineSettings Settings { get; set; } = new();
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

    public TalkbackWindow()
    {
        Title = "Talkback";
        Width = 560;
        Height = 660;
        MinWidth = 480;
        MinHeight = 420;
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
        Closed += (_, _) =>
        {
            EndTalk();
            if (ReferenceEquals(_open, this)) _open = null;
        };
        // A pushed button that is still down when the window loses focus would stay open forever.
        Deactivated += (_, _) => EndTalk();
        // Space is press-and-hold, like the buttons: release ends the line, so a tapped key can
        // never leave line 1 talking with no way back.
        KeyDown += (_, e) => { if (e.Key == Key.Space && _lines.Count > 0) { StartTalk(0); e.Handled = true; } };
        KeyUp += (_, e) => { if (e.Key == Key.Space) EndTalk(); };
        KeyUp += (_, e) => { if (e.Key == Key.Space) { EndTalk(); e.Handled = true; } };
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
        else _open?.EndTalk();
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
                   + "to talk to that line's speaker. The programme mix is bypassed while you hold it "
                   + "and comes back the moment you let go.";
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
        var outputIds = new List<string>();
        var volume = new Slider { Minimum = 0, Maximum = 1, Value = 1, Width = 170, VerticalAlignment = VerticalAlignment.Center };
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
            Outputs = outputs,
            OutputIds = outputIds,
            Volume = volume,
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
            // The list is added in device-index order, so the position is the device index.
            if (line.Microphones.SelectedIndex >= 0) line.Settings.Microphone = line.Microphones.SelectedIndex;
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
            if (_activeLine == index && line.Settings.Microphone >= 0)
                MicrophoneFeed.Get(line.Settings.Microphone).SetVolume(line.Volume.Value);
            SaveSettings();
        };

        // Push to talk: down holds the microphone open, up releases it. Dragging off the button
        // while talking is normal on a touch surface, so mouse leave is not a release.
        line.Talk.PreviewMouseLeftButtonDown += (_, e) =>
        {
            StartTalk(index);
            line.Talk.CaptureMouse();
            e.Handled = true;
        };
        line.Talk.PreviewMouseLeftButtonUp += (_, e) =>
        {
            EndTalk();
            line.Talk.ReleaseMouseCapture();
            e.Handled = true;
        };
        line.Talk.LostMouseCapture += (_, _) => EndTalk();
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

    void FillDevices()
    {
        var microphones = MicrophoneFeed.NamedDevices().ToList();
        var outputs = AudioRouter.Devices().ToList();

        foreach (var line in _lines)
        {
            line.Microphones.Items.Clear();
            foreach (var device in microphones)
                // A device with no readable name is shown by its position, never by the record's
                // printed form, which read "MicrophoneDevice { Index = 0, Name = ... }".
                line.Microphones.Items.Add(string.IsNullOrWhiteSpace(device.Name)
                    ? $"Microphone {device.Index + 1}"
                    : device.Name);
            var chosen = line.Settings.Microphone >= 0 && line.Settings.Microphone < line.Microphones.Items.Count
                ? line.Settings.Microphone
                : line.Microphones.Items.Count > 0 ? 0 : -1;
            line.Microphones.SelectedIndex = chosen;

            line.Outputs.Items.Clear();
            line.OutputIds.Clear();
            foreach (var device in outputs)
            {
                line.OutputIds.Add(device.Id);
                line.Outputs.Items.Add(string.IsNullOrWhiteSpace(device.Name) ? "Speaker" : device.Name);
            }
            // Other machines on the network, from the console's latest health poll: a speaker or
            // headphone on the far machine is a valid talkback target exactly like a local one.
            foreach (var peer in LoadPeers())
                foreach (var device in peer.Render)
                {
                    line.OutputIds.Add($"peer:{peer.NodeId}:{device.Id}");
                    line.Outputs.Items.Add($"{peer.Machine} · {device.Name} (other machine)");
                }

            var saved = line.OutputIds.IndexOf(line.Settings.Output ?? "");
            line.Outputs.SelectedIndex = saved >= 0 ? saved : line.Outputs.Items.Count > 0 ? 0 : -1;

            line.Volume.Value = Math.Clamp(line.Settings.Volume, 0, 1);
            line.Status.Text = line.Microphones.Items.Count == 0
                ? "No microphone found. Connect one, then reopen this window."
                : "Ready.";
        }

        if (microphones.Count == 0)
            _hint.Text = "No microphone found. Connect one, then reopen this window.";
    }

    /// <summary>Opens one line's microphone to its speaker and bypasses the programme mix.</summary>
    public void StartTalk(int line)
    {
        if (GetLine(line) is not { } target) return;
        if (_activeLine == line) return;
        EndTalk();
        if (target.Settings.Microphone < 0) { target.Status.Text = "Choose a microphone first."; return; }
        var chosen = target.Settings.Output ?? "";
        var talkingTo = target.Outputs.SelectedIndex >= 0 && target.Outputs.SelectedIndex < target.Outputs.Items.Count
            ? target.Outputs.Items[target.Outputs.SelectedIndex] as string
            : null;
        if (chosen.StartsWith("peer:", StringComparison.Ordinal))
        {
            // A speaker on another machine. The voice travels as raw PCM to that machine, which
            // plays it on the named device; nothing is written to disk on either side.
            var bits = chosen.Split(':', 3);
            var peer = bits.Length == 3 ? LoadPeers().FirstOrDefault(p => p.NodeId == bits[1]) : null;
            if (peer is null || string.IsNullOrWhiteSpace(peer.Address))
            {
                target.Status.Text = "That machine is not on the network now. Refresh devices.";
                return;
            }
            _peerTalk?.Dispose();
            _peerTalk = new PeerTalk();
            _peerTalk.Start(peer.Address, peer.Port, bits[2], target.Settings.Microphone, target.Volume.Value);
            if (_peerTalk.Error is { Length: > 0 } peerError)
            {
                target.Status.Text = peerError;
                _peerTalk.Dispose();
                _peerTalk = null;
                SystemAudioTap.Duck = 1f;
                return;
            }
        }
        else
        {
            var feed = MicrophoneFeed.Get(target.Settings.Microphone);
            feed.SetVolume(target.Volume.Value);
            feed.Start(target.Settings.Output);
            if (feed.Error is { Length: > 0 } error)
            {
                target.Status.Text = error;
                SystemAudioTap.Duck = 1f;
                return;
            }
        }
        _activeLine = line;
        // The operator is heard in the room instead of the programme. Nothing else is touched, so
        // the audience never sees a change and the mix returns with no ramp to undo.
        SystemAudioTap.Duck = 0f;
        target.Talk.Content = $"TALKING · LINE {line + 1} · RELEASE TO RETURN";
        target.Talk.SetResourceReference(Control.BackgroundProperty, "Accent");
        target.Status.Text = $"Talking to {talkingTo ?? "the default speaker"}.";
    }

    /// <summary>Closes the open line and restores the programme mix immediately.</summary>
    public void EndTalk()
    {
        SystemAudioTap.Duck = 1f;
        if (_activeLine < 0) return;
        var line = _activeLine;
        _activeLine = -1;
        if (GetLine(line) is not { } target) return;
        _peerTalk?.Dispose();
        _peerTalk = null;
        if (target.Settings.Microphone >= 0) MicrophoneFeed.Get(target.Settings.Microphone).Stop();
        target.Talk.Content = $"HOLD TO TALK · LINE {line + 1}";
        target.Talk.SetResourceReference(Control.BackgroundProperty, "OperatorSurfaceBrush");
        target.Status.Text = "Programme back on air.";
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
            Output = line?.Output,
            Volume = Math.Clamp(double.IsFinite(volume) ? volume : 1, 0, 1)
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

    /// <summary>Talkback sent to another machine, so the window can close it on release.</summary>
    PeerTalk? _peerTalk;

    /// <summary>
    /// Every machine's speakers and headphones the console has heard from. NodeService writes
    /// this file on each health poll, so the window needs no direct handle on the transport.
    /// </summary>
    static IReadOnlyList<TalkbackDeviceShare> LoadPeers()
    {
        try
        {
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScorePlus");
            var file = Path.Combine(folder, "talkback-peers.json");
            if (!File.Exists(file)) return [];
            return JsonSerializer.Deserialize<List<TalkbackDeviceShare>>(File.ReadAllText(file),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
        }
        catch { return []; }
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

    sealed class PeerSession
    {
        public required NAudio.Wave.BufferedWaveProvider Buffer { get; init; }
        public required NAudio.Wave.IWavePlayer Output { get; init; }
        public DateTime Last { get; set; } = DateTime.UtcNow;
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
        return new TalkbackDeviceShare { NodeId = nodeId, Machine = machine, Render = render, Capture = capture, Port = port };
    }

    public static string AsJson(this TalkbackDeviceShare share) => JsonSerializer.Serialize(share);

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
                try {
                    using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                    device = enumerator.GetDevice(deviceId);
                } catch { }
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
                Sweep();
            }
            state.Last = DateTime.UtcNow;
            state.Buffer.AddSamples(pcm, 0, count);
            return true;
        }
        catch { return false; }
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
        _url = $"http://{address.Trim().TrimEnd('/')}:{port}/talkback?session={_session}&device={Uri.EscapeDataString(deviceId)}";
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
            using var body = new System.Net.Http.ByteArrayContent(pcm);
            body.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            using var response = await _http.PostAsync(_url, body).ConfigureAwait(false);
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
