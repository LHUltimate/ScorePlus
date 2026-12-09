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
    /// existed still loads: that old single setting becomes line 1.
    /// </summary>
    sealed class SavedSettings
    {
        public int Microphone { get; set; } = -1;
        public string? Output { get; set; }
        public double Volume { get; set; } = 1;
        public List<LineSettings>? Lines { get; set; }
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

    static TalkbackWindow? _open;

    readonly List<Line> _lines = [];
    readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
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
    }

    public bool IsTalking => _activeLine >= 0;

    /// <summary>The line that is talking, or -1. The top-row button uses line 1.</summary>
    public int TalkingLine => _activeLine;

    Line? GetLine(int index) => index >= 0 && index < _lines.Count ? _lines[index] : null;

    static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScorePlus", "talkback.json");

    void LoadSettings()
    {
        var lines = Enumerable.Range(0, LineCount).Select(_ => new LineSettings()).ToList();
        try
        {
            if (File.Exists(SettingsPath))
            {
                var saved = JsonSerializer.Deserialize<SavedSettings>(File.ReadAllText(SettingsPath));
                if (saved is not null)
                {
                    if (saved.Lines is { Count: > 0 })
                    {
                        for (var index = 0; index < LineCount && index < saved.Lines.Count; index++)
                            lines[index] = Normalise(saved.Lines[index]);
                    }
                    else if (saved.Microphone >= 0 || saved.Output is not null)
                    {
                        // A file from before the three lines: the single setting becomes line 1.
                        lines[0] = Normalise(new LineSettings
                        {
                            Microphone = saved.Microphone,
                            Output = saved.Output,
                            Volume = saved.Volume
                        });
                    }
                }
            }
        }
        catch { }
        _settings = lines;
    }

    static LineSettings Normalise(LineSettings line) => new()
    {
        Microphone = line.Microphone,
        Output = line.Output,
        Volume = Math.Clamp(double.IsFinite(line.Volume) ? line.Volume : 1, 0, 1)
    };

    List<LineSettings> _settings = [];

    void SaveSettings()
    {
        var lines = _lines.Count == LineCount
            ? _lines.Select(line => Normalise(line.Settings)).ToList()
            : _settings.Select(Normalise).ToList();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new SavedSettings { Lines = lines },
                new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull }));
        }
        catch { }
    }

    /// <summary>Puts the saved settings into the built controls once the window has its lines.</summary>
    void ApplySettings()
    {
        for (var index = 0; index < _lines.Count && index < _settings.Count; index++)
            _lines[index].Settings = _settings[index];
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
