using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

public partial class LiveChannelWindow : Window
{
    readonly ScorebugCatalog _catalog;
    readonly GameEngine _engine;
    readonly MediaPlayback? _playback;
    readonly AutomationRuntime? _automation;
    readonly string _theme;
    readonly ChannelStreamServer _stream = new();
    // One picture per tick, and a tick every 20 ms at most: a full-HD rasterise plus JPEG encode
    // on the dispatcher starved the audience view and the program preview when this asked for
    // sixty a second. Twenty is smooth on a stream and leaves the show its own frames.
    readonly DispatcherTimer _streamTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    readonly VenueStore _venue;
    readonly DispatcherTimer _venueWatch = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Dictionary<int, CameraFeed> _cameraFeeds = [];
    readonly Dictionary<int, Action<BitmapSource>> _cameraHandlers = [];
    readonly HashSet<int> _ownedCameras = [];
    readonly Dictionary<int, BitmapSource> _cameraFrames = [];
    string _displayId;
    string? _viewChannelId;
    string? _viewLayoutId;
    string _venueSignature = "";
    ScorebugCanvasView? _channelView;
    VenueCanvasPresenter? _channelPresenter;
    readonly List<OutputWindow> _outputs = [];
    bool _refreshing;
    // One render surface per stream, rebuilt only when its layout or raster changes. A picture used
    // to build a whole ScorebugCanvasView for every frame, thirty times a second per stream, which
    // cost more than the JPEG encode and held the UI thread.
    readonly Dictionary<string, StreamSurface> _surfaces = [];
    readonly Dictionary<string, DateTime> _lastFrameAt = [];
    // At most one encode per tick: a full HD render is not free, and queueing several in one 33 ms
    // tick blocked the dispatcher and made every stream fall behind.
    // The most pictures one stream may be given in a second. Keeping it below the timer's own rate
    // leaves headroom for the rest of the window.
    const double FrameIntervalSeconds = 1.0 / 20;

    sealed class StreamSurface
    {
        public string Key = "";
        public Grid Stage = null!;
        public ScorebugCanvasView View = null!;
        public VenueCanvasPresenter? Presenter;
        public Image? Camera;
        public RenderTargetBitmap Bitmap = null!;
    }

    sealed record EventRow(string Time, string Text);
    static readonly (string Background, string Border, string Foreground)[] TileColors =
    [
        ("#1D3C50", "#3D8FB8", "#BFE7FA"), ("#2C2440", "#8A6BC8", "#D9C9FF"),
        ("#163C32", "#38D7A3", "#9BF2D7"), ("#3F2E18", "#D9A441", "#FFE0A3"),
        ("#3C1B28", "#D45C86", "#FFC1D4"), ("#23313F", "#6E8BA5", "#D2E1EE")
    ];

    // The color menu is deliberately a short, readable palette rather than a full color picker.
    // These are visual labels on the monitor buttons; they never publish a layout.
    static readonly (string Name, string Hex)[] LayoutColorChoices =
    [
        ("Red", "#B52B32"), ("Blue", "#2467B3"), ("Purple", "#6842A8"),
        ("Green", "#24754F"), ("Gold", "#A56B16"), ("Pink", "#A43A68"),
        ("Slate", "#34495E"), ("Charcoal", "#2B2F36")
    ];

    public LiveChannelWindow(ScorebugCatalog catalog, GameEngine engine, MediaPlayback? playback = null,
        AutomationRuntime? automation = null, string theme = "Dark", VenueStore? venueStore = null)
    {
        InitializeComponent();
        _catalog = catalog;
        _engine = engine;
        _playback = playback;
        _automation = automation;
        _theme = theme;
        _venue = venueStore ?? VenueStore.Load();
        _displayId = _catalog.ActiveDisplay.Id;
        ThemeManager.Apply(this, theme);
        WindowOwnerGuard.Attach(this);
        _catalog.Changed += CatalogChanged;
        _engine.Changed += EngineChanged;
        PreviewSync.Changed += SharedPreviewChanged;
        // Links printed before the stream starts must already show the port the server will open,
        // not port 0. The server also walks to a free nearby port if that one is taken.
        _stream.PlannedPort = ChannelStreamServer.DefaultPort;
        _stream.HealthProvider = BuildStreamHealth;
        // A player that is waiting for a picture asks the headend for one, and the headend asks this
        // window. Rendering on that request keeps the picture moving even when no watch flag or
        // stream timer says a stream is watched.
        _stream.FrameWanted = id =>
        {
            if (_closed) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_closed && _stream.IsRunning) CaptureStreamFrames(id);
            }));
        };
        PushNetworkAddresses();
        _streamTimer.Tick += (_, _) => CaptureStreamFrames();
        _venueWatch.Tick += (_, _) => RefreshVenueIfChanged();
        _venueWatch.Start();
        Refresh();
        Closed += (_, _) =>
        {
            _closed = true;
            _catalog.Changed -= CatalogChanged;
            _engine.Changed -= EngineChanged;
            PreviewSync.Changed -= SharedPreviewChanged;
            _streamTimer.Stop();
            _venueWatch.Stop();
            StopCameras();
            foreach (var surface in _surfaces.Values) DisposeSurface(surface);
            _surfaces.Clear();
            _stream.Dispose();
            DisposeView();
        };
    }

    void CatalogChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(CatalogChanged); return; }
        if (_refreshing) return;
        Refresh();
    }

    void SharedPreviewChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(SharedPreviewChanged); return; }
        if (PreviewSync.LastChange == PreviewChange.Live) return;
        if (_refreshing) return;
        Refresh();
    }

    void EngineChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(EngineChanged); return; }
        UpdateEvents();
        UpdateClock();
    }

    void Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var display = _catalog.FindDisplay(_displayId) ?? _catalog.ActiveDisplay;
            var channel = _viewChannelId is null ? null : _venue.State.Channels.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, _viewChannelId, StringComparison.OrdinalIgnoreCase));
            if (_viewChannelId is not null && channel is null) _viewChannelId = null;
            if (channel is not null && _catalog.FindDisplay(channel.DisplayId) is { } channelDisplay)
                display = channelDisplay;
            _displayId = display.Id;
            var publishedLayout = display.Layouts.ElementAtOrDefault(Math.Clamp(display.PublishedIndex, 0, Math.Max(0, display.Layouts.Count - 1)));
            if (channel is null)
            {
                if (string.IsNullOrWhiteSpace(_viewLayoutId) || display.Layouts.All(candidate =>
                        !string.Equals(candidate.Id, _viewLayoutId, StringComparison.OrdinalIgnoreCase)))
                    _viewLayoutId = publishedLayout?.Id;
            }
            var layout = channel is not null
                ? ChannelLayout(channel)
                : display.Layouts.FirstOrDefault(candidate =>
                    string.Equals(candidate.Id, _viewLayoutId, StringComparison.OrdinalIgnoreCase)) ?? publishedLayout;
            var live = channel is null && layout is not null && publishedLayout is not null
                && string.Equals(layout.Id, publishedLayout.Id, StringComparison.OrdinalIgnoreCase);
            ChannelName.Text = channel is null
                ? display.Name.ToUpperInvariant()
                : $"{channel.Name.ToUpperInvariant()} · {display.Name.ToUpperInvariant()}";
            ChannelName.ToolTip = ChannelName.Text;
            ChannelName.MaxWidth = 340;
            NowPlayingText.Text = layout is null
                ? "No layout on air"
                : $"{layout.Name} · {layout.Width} × {layout.Height}"
                    + (channel is not null || live ? " · ON AIR" : " · MONITOR ONLY");
            OnAirText.Text = channel is not null ? "● CHANNEL" : live ? "● ON AIR" : "● MONITOR";
            OnAirBadge.Background = new SolidColorBrush(channel is not null ? Color.FromRgb(0x17, 0x34, 0x3A)
                : live ? Color.FromRgb(0x3A, 0x17, 0x17) : Color.FromRgb(0x3A, 0x2E, 0x17));
            OnAirText.Foreground = new SolidColorBrush(channel is not null ? Color.FromRgb(0x7F, 0xD1, 0xFF)
                : live ? Color.FromRgb(0xFF, 0x9B, 0x9B) : Color.FromRgb(0xFF, 0xD1, 0x66));
            DisposeView();
            if (layout is not null)
            {
                _channelView = new ScorebugCanvasView(_catalog, _engine, stateProvider: () => _engine.State,
                    playback: null, layoutProvider: () => layout, liveValues: true)
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Stretch,
                    IsHitTestVisible = false
                };
                // A channel or display canvas gives the monitored picture its real board shape:
                // rotation, pixel aspect, size and mapping are applied by the shared presenter.
                var canvas = channel is not null
                    ? VenueCanvasRules.CanvasForChannel(_venue.State, channel.Id)
                    : VenueCanvasRules.CanvasForDisplay(_venue.State, display.Id);
                var geometry = canvas is null ? null : VenueCanvasRules.Geometry(canvas);
                var monitoredView = _channelView;
                _channelPresenter = new VenueCanvasPresenter(monitoredView,
                    () => { var l = monitoredView.Layout; return new Size(l.Width, l.Height); }, geometry);
                ChannelHost.Content = _channelPresenter;
            }
            BuildOutputStrip();
            SyncNetworkFields();
            LayoutMonitorsLabel.Text = channel is null
                ? "LAYOUT MONITORS · CLICK TO VIEW · RIGHT-CLICK FOR COLOR"
                : "DISPLAY LAYOUTS · CLICK TO VIEW · RIGHT-CLICK FOR COLOR";
            BuildActions(display, channel);
            OpenOutputButton.ToolTip = $"Open a separate audience output window for {display.Name}";
            BuildHealth();
            UpdateEvents();
            UpdateClock();
            StatusText.Text = channel is null
                ? $"LIVE CHANNEL · {display.Name} · {display.Layouts.Count} layouts · view only · {_engine.State.Events.Count} events"
                : $"LIVE CHANNEL · {channel.Name} · {ChannelLayout(channel)?.Name ?? "no layout"} · channel overlay · {_engine.State.Events.Count} events";
            _venueSignature = VenueSignature();
        }
        finally { _refreshing = false; }
    }

    string VenueSignature() => string.Join("|", _venue.State.Channels.Select(channel =>
        $"{channel.Id}:{channel.Name}:{channel.DisplayId}:{channel.LayoutId}:{channel.CameraIndex}:{channel.Enabled}"))
        + "|" + string.Join("|", _venue.State.LayoutColors.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => $"{pair.Key}={pair.Value}"))
        + "|" + string.Join("|", _venue.State.Canvases.Select(canvas => VenueCanvasRules.Signature(canvas)));

    void RefreshVenueIfChanged()
    {
        if (_refreshing) return;
        var signature = VenueSignature();
        if (string.Equals(signature, _venueSignature, StringComparison.Ordinal)) return;
        _venueSignature = signature;
        Refresh();
    }

    void DisposeView()
    {
        ChannelHost.Content = null;
        _channelPresenter?.Dispose();
        _channelPresenter = null;
        _channelView?.Dispose();
        _channelView = null;
    }

    void BuildOutputStrip()
    {
        OutputStrip.Children.Clear();
        for (var index = 0; index < _catalog.Displays.Count; index++)
        {
            var display = _catalog.Displays[index];
            var selected = _viewChannelId is null
                && string.Equals(display.Id, _displayId, StringComparison.OrdinalIgnoreCase);
            var layout = display.Layouts.ElementAtOrDefault(Math.Clamp(display.PublishedIndex, 0, Math.Max(0, display.Layouts.Count - 1)));
            var tile = new Button
            {
                Width = 168, Padding = new Thickness(3), Margin = new Thickness(0, 0, 6, 0),
                Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand,
                BorderThickness = new Thickness(selected ? 2 : 1),
                BorderBrush = new SolidColorBrush(selected ? Color.FromRgb(0x38, 0xD7, 0xA3) : Color.FromRgb(0x2E, 0x3B, 0x4A)),
                ToolTip = $"{display.Name}\n{layout?.Name ?? "no layout"}"
            };
            ThemeManager.SetSkipTheme(tile, true);
            var stack = new StackPanel();
            // A 16:9 picture box: the monitor tiles were short banners before, which squashed the
            // layout preview into an unreadable strip.
            var image = new Image { Source = layout is null ? null : Thumbnail(layout, 160, 90), Width = 160, Height = 90, Stretch = Stretch.Uniform };
            stack.Children.Add(new Border { Height = 90, Background = new SolidColorBrush(Color.FromRgb(5, 8, 12)), Child = image, ClipToBounds = true });
            stack.Children.Add(new TextBlock
            {
                Text = $"{index + 1}. {display.Name}", FontSize = 9, Margin = new Thickness(2, 3, 2, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new SolidColorBrush(selected ? Color.FromRgb(0x8D, 0xEB, 0xCB) : Color.FromRgb(0x93, 0xA0, 0xB2))
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"{display.Layouts.Count} layouts · {display.PublishedIndex + 1} on air",
                FontSize = 8, Margin = new Thickness(2, 1, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new SolidColorBrush(Color.FromRgb(0x5C, 0x6B, 0x7E))
            });
            tile.Content = stack;
            var target = display.Id;
            tile.Click += (_, _) =>
            {
                _displayId = target;
                _viewChannelId = null;
                _viewLayoutId = null;
                Refresh();
            };
            OutputStrip.Children.Add(tile);
        }
        if (_venue.State.Channels.Count > 0)
        {
            OutputStrip.Children.Add(new Border
            {
                Width = 1, Height = 110, Margin = new Thickness(2, 7, 8, 0),
                Background = new SolidColorBrush(Color.FromRgb(0x2E, 0x3B, 0x4A))
            });
            foreach (var channel in _venue.State.Channels)
                OutputStrip.Children.Add(BuildChannelTile(channel));
        }
    }

    Button BuildChannelTile(VenueChannel channel)
    {
        var display = _catalog.FindDisplay(channel.DisplayId);
        var layout = ChannelLayout(channel);
        var selected = string.Equals(_viewChannelId, channel.Id, StringComparison.OrdinalIgnoreCase);
        var tile = new Button
        {
            Width = 168, Padding = new Thickness(3), Margin = new Thickness(0, 0, 6, 0),
            Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand,
            BorderThickness = new Thickness(selected ? 2 : 1),
            BorderBrush = new SolidColorBrush(selected ? Color.FromRgb(0x7F, 0xD1, 0xFF) : Color.FromRgb(0x2E, 0x3B, 0x4A)),
            Opacity = channel.Enabled ? 1 : 0.55,
            Tag = channel.Id,
            ToolTip = $"{channel.Name}\n{display?.Name ?? "no display"} · {layout?.Name ?? "no layout"} · CAM {channel.CameraIndex}\nFollows the display; this never changes the output"
        };
        ThemeManager.SetSkipTheme(tile, true);
        var stack = new StackPanel();
        var image = new Image
        {
            Source = layout is null ? null : Thumbnail(layout, 160, 90),
            Width = 160, Height = 90, Stretch = Stretch.Uniform
        };
        stack.Children.Add(new Border
        {
            Height = 90, Background = new SolidColorBrush(Color.FromRgb(5, 8, 12)),
            Child = image, ClipToBounds = true
        });
        stack.Children.Add(new TextBlock
        {
            Text = $"CHANNEL · {channel.Name}", FontSize = 9, Margin = new Thickness(2, 3, 2, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = new SolidColorBrush(selected ? Color.FromRgb(0xBF, 0xE7, 0xFA) : Color.FromRgb(0x93, 0xA0, 0xB2))
        });
        stack.Children.Add(new TextBlock
        {
            // A channel is a display mirror: it names the display it follows, then that display's
            // on-air layout. An empty or stale overlay id is ignored deliberately.
            Text = $"{display?.Name ?? "No display"} · {layout?.Name ?? "No layout"} · CAM {channel.CameraIndex} · {(channel.Enabled ? "ENABLED" : "OFF")}",
            FontSize = 8, Margin = new Thickness(2, 1, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = new SolidColorBrush(selected ? Color.FromRgb(0x8D, 0xEB, 0xCB) : Color.FromRgb(0x5C, 0x6B, 0x7E))
        });
        tile.Content = stack;
        tile.Click += (_, _) => SelectChannel(channel);
        return tile;
    }

    /// <summary>Selections made from the Venue window open Live Channel already watching that
    /// channel, without publishing its overlay to a display.</summary>
    public void ShowChannel(string channelId)
    {
        var channel = _venue.State.Channels.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, channelId, StringComparison.OrdinalIgnoreCase));
        if (channel is not null) SelectChannel(channel);
    }

    void SelectChannel(VenueChannel channel)
    {
        _viewChannelId = channel.Id;
        _viewLayoutId = null;
        if (_catalog.FindDisplay(channel.DisplayId) is { } display) _displayId = display.Id;
        Refresh();
    }

    void StartStream_Click(object sender, RoutedEventArgs e) => StartStream();

    /// <summary>
    /// Starts the Live Channel headend and reports the port it really bound. A start that fails
    /// shows the error and keeps the links at the planned port instead of a dead address.
    /// </summary>
    bool StartStream()
    {
        if (_stream.IsRunning)
        {
            BuildHealth();
            return true;
        }
        var preferred = _stream.PlannedPort;
        if (_stream.Start(preferred))
        {
            EnsureCameras();
            _streamTimer.Start();
            StreamStatusText.Text = $"STREAM ON · port {_stream.Port} · {_stream.BaseUrl}/ · browser players letterbox the whole picture";
            StatusText.Text = $"LIVE CHANNEL · headend on {_stream.BaseUrl} (port {_stream.Port}) · every display has a browser player and an .mjpeg URL";
            CaptureStreamFrames();
            BuildHealth();
            return true;
        }
        _stream.PlannedPort = preferred;
        StreamStatusText.Text = _stream.Error ?? "Stream could not start.";
        StatusText.Text = "LIVE CHANNEL · " + (_stream.Error ?? "the stream could not start");
        BuildHealth();
        return false;
    }

    void StopStream_Click(object sender, RoutedEventArgs e)
    {
        _streamTimer.Stop();
        _stream.Stop();
        StopCameras();
        StreamStatusText.Text = "STREAM OFF";
        BuildHealth();
    }

    /// <summary>Opens one of the printed links. If the stream has not been started the server is
    /// started first, so an OPEN press never sends the browser to a closed port.</summary>
    void OpenLink(string url)
    {
        if (!_stream.IsRunning && !StartStream()) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = "PLAYER · could not open a browser: " + ex.Message; }
    }

    // ---------- advertised addresses ----------

    /// <summary>
    /// Hands the saved hosts to the headend so every printed link uses them. The socket still listens
    /// on this machine; only the address written into a link changes, which is what lets video sit on
    /// one card and sound on another.
    /// </summary>
    void PushNetworkAddresses()
    {
        var broadcast = _venue.State.Broadcast;
        _stream.VideoAddress = broadcast.VideoAddress;
        _stream.AudioAddress = broadcast.AudioAddress;
        _stream.CombinedAddress = broadcast.CombinedAddress;
    }

    /// <summary>Fills the boxes from the saved venue, without overwriting a field being typed in.</summary>
    void SyncNetworkFields()
    {
        var broadcast = _venue.State.Broadcast;
        if (!NetworkVideoBox.IsKeyboardFocusWithin) NetworkVideoBox.Text = broadcast.VideoAddress;
        if (!NetworkAudioBox.IsKeyboardFocusWithin) NetworkAudioBox.Text = broadcast.AudioAddress;
        if (!NetworkCombinedBox.IsKeyboardFocusWithin) NetworkCombinedBox.Text = broadcast.CombinedAddress;
    }

    void ApplyNetwork_Click(object sender, RoutedEventArgs e)
    {
        var broadcast = _venue.State.Broadcast;
        broadcast.VideoAddress = BroadcastSettings.NormalizeAddress(NetworkVideoBox.Text);
        broadcast.AudioAddress = BroadcastSettings.NormalizeAddress(NetworkAudioBox.Text);
        broadcast.CombinedAddress = BroadcastSettings.NormalizeAddress(NetworkCombinedBox.Text);
        _venue.Save();
        PushNetworkAddresses();
        SyncNetworkFields();
        BuildHealth();
        NetworkHint.Text = "  saved · links rebuilt";
        StatusText.Text = $"NETWORK · video {_stream.VideoBaseUrl} · audio {_stream.AudioBaseUrl} · combined {_stream.BaseUrl}";
    }

    /// <summary>The three links for whatever is being monitored: one channel, or one display.</summary>
    (string Video, string Audio, string Combined) LinksForView()
    {
        var id = _viewChannelId is { Length: > 0 } channelId ? channelId : _displayId;
        return (_stream.PlayerUrl(id), _stream.VideoPlayerUrl(id), _stream.AudioUrl(id));
    }

    /// <summary>Folds the advertised-address strip away. It is a network setting, not part of the
    /// everyday stream controls, so it starts hidden and opens only when asked for.</summary>
    void NetworkToggle_Click(object sender, RoutedEventArgs e) =>
        NetworkPanel.Visibility = NetworkPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed : Visibility.Visible;

    void CopyLinks_Click(object sender, RoutedEventArgs e)
    {
        var (player, video, audio) = LinksForView();
        var text = $"COMBINED  {player}\nPLAYER  {video}\nAUDIO  {audio}";
        try
        {
            Clipboard.SetText(text);
            NetworkHint.Text = "  links copied · combined, picture-only player and audio";
        }
        catch (Exception ex) { NetworkHint.Text = "  could not use the clipboard: " + ex.Message; }
    }

    /// <summary>
    /// Opens only the cameras a configured venue channel actually uses. A camera already opened by
    /// the media desk is shared and left running; one this page opened is stopped when the stream
    /// stops, so a channel does not leave the webcam light on overnight.
    /// </summary>
    void EnsureCameras()
    {
        var wanted = _venue.State.Channels
            .Where(channel => channel.Enabled)
            .Select(channel => Math.Clamp(channel.CameraIndex, 1, 64))
            .Distinct()
            .ToHashSet();
        foreach (var index in _cameraFeeds.Keys.Where(index => !wanted.Contains(index)).ToArray())
        {
            if (_cameraHandlers.Remove(index, out var handler)) _cameraFeeds[index].FrameReady -= handler;
            _cameraFeeds.Remove(index, out var feed);
            _cameraFrames.Remove(index);
            if (_ownedCameras.Remove(index)) feed?.Stop();
        }
        foreach (var index in wanted)
        {
            if (_cameraFeeds.ContainsKey(index)) continue;
            // Venue channels number cameras from 1 for the operator; OpenCV opens from 0.
            var feed = CameraFeed.Get(index - 1);
            void OnFrame(BitmapSource frame)
            {
                if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => _cameraFrames[index] = frame)); return; }
                _cameraFrames[index] = frame;
            }
            feed.FrameReady += OnFrame;
            _cameraFeeds[index] = feed;
            _cameraHandlers[index] = OnFrame;
            if (feed.IsLive) continue;
            feed.Start();
            _ownedCameras.Add(index);
        }
    }

    void StopCameras()
    {
        foreach (var (index, feed) in _cameraFeeds)
            if (_cameraHandlers.TryGetValue(index, out var handler)) feed.FrameReady -= handler;
        foreach (var index in _ownedCameras) _cameraFeeds.GetValueOrDefault(index)?.Stop();
        _cameraFeeds.Clear();
        _cameraHandlers.Clear();
        _cameraFrames.Clear();
        _ownedCameras.Clear();
    }

    bool _closed;

    /// <summary>
    /// Draws the next picture for one stream, or for whichever watched stream has waited longest.
    /// A picture asked for by a player is drawn on the spot: a viewer must never depend on the
    /// watch flag or on the timer having run.
    /// </summary>
    void CaptureStreamFrames(string? requestedId = null)
    {
        if (!_stream.IsRunning) return;
        EnsureCameras();
        // One picture per tick, given to whichever watched stream has waited longest. One stream on a
        // quiet machine gets its 60 frames a second; several watched at once share the same
        // encoder time instead of blocking the window and falling behind the game.
        string? bestId = null;
        ScorebugLayout? bestLayout = null;
        BitmapSource? bestCamera = null;
        VenueCanvasGeometry? bestGeometry = null;
        var bestWidth = 0;
        var bestHeight = 0;
        var bestAge = 0.0;
        var now = DateTime.UtcNow;
        var requested = string.IsNullOrWhiteSpace(requestedId) ? null : requestedId;
        void Consider(string id, ScorebugLayout layout, BitmapSource? camera, VenueCanvasGeometry? geometry)
        {
            if (requested is not null)
            {
                // One viewer is waiting for this stream: draw it now, limited only by the frame rate
                // so a page polling quickly cannot make the window render faster than sixty.
                if (!string.Equals(id, requested, StringComparison.OrdinalIgnoreCase)) return;
                if ((now - _lastFrameAt.GetValueOrDefault(id, DateTime.MinValue)).TotalSeconds < FrameIntervalSeconds) return;
            }
            else
            {
                // A frame is a real render, so only a stream somebody is watching is redrawn. The first
                // frame after Start stream is always made, which keeps the health rows honest.
                if (_stream.HasFrame(id) && !_stream.IsWatched(id)) return;
                var waited = (now - _lastFrameAt.GetValueOrDefault(id, DateTime.MinValue)).TotalSeconds;
                if (waited < FrameIntervalSeconds || waited <= bestAge) return;
            }
            var age = (now - _lastFrameAt.GetValueOrDefault(id, DateTime.MinValue)).TotalSeconds;
            // A canvas bound to this channel or display sets the delivered raster and mapping.
            var (width, height) = geometry is not null
                ? CanvasStreamSize(geometry)
                : StreamSize(layout, _catalog.FindDisplay(id)?.Broadcast);
            bestAge = age;
            bestId = id;
            bestLayout = layout;
            bestCamera = camera;
            bestGeometry = geometry;
            bestWidth = width;
            bestHeight = height;
        }
        foreach (var display in _catalog.Displays)
        {
            var layout = display.Layouts.ElementAtOrDefault(Math.Clamp(display.PublishedIndex, 0, Math.Max(0, display.Layouts.Count - 1)));
            if (layout is not null) Consider(display.Id, layout, null, DisplayCanvasGeometry(display.Id));
        }
        // A channel is a camera with the scorebug composited over it. Its URL is separate from the
        // clean display feed, so an operator can send either the graphic alone or the full channel.
        foreach (var channel in _venue.State.Channels.Where(channel => channel.Enabled))
        {
            var layout = ChannelLayout(channel);
            if (layout is null) continue;
            _cameraFrames.TryGetValue(Math.Clamp(channel.CameraIndex, 1, 64), out var camera);
            Consider(channel.Id, layout, camera, ChannelCanvasGeometry(channel.Id));
        }
        if (bestId is null || bestLayout is null) return;
        _lastFrameAt[bestId] = now;
        var frame = StreamJpegFrame(bestId, bestLayout, bestWidth, bestHeight, bestCamera, StreamQuality, bestGeometry);
        if (frame.Length > 0) _stream.UpdateFrame(bestId, frame);
    }

    ScorebugLayout? ChannelLayout(VenueChannel channel)
    {
        // A channel shows a display, nothing different. It follows the display's published layout
        // and never keeps a private overlay, so a stale LayoutId cannot leave it looking unassigned.
        var display = _catalog.FindDisplay(channel.DisplayId) ?? _catalog.ActiveDisplay;
        if (channel.Offline)
        {
            var offline = display.Layouts.FirstOrDefault(layout =>
                string.Equals(layout.Id, channel.OfflineLayoutId, StringComparison.OrdinalIgnoreCase))
                ?? display.Layouts.FirstOrDefault(layout =>
                    string.Equals(layout.Name, "OFFLINE", StringComparison.OrdinalIgnoreCase));
            if (offline is not null) return offline;
        }
        return display.Layouts.ElementAtOrDefault(Math.Clamp(display.PublishedIndex, 0,
            Math.Max(0, display.Layouts.Count - 1)));
    }

    IReadOnlyList<ChannelHealth> BuildStreamHealth()
    {
        var rows = new List<ChannelHealth>();
        foreach (var display in _catalog.Displays)
        {
            var layout = display.Layouts.ElementAtOrDefault(Math.Clamp(display.PublishedIndex, 0, Math.Max(0, display.Layouts.Count - 1)));
            rows.Add(new ChannelHealth(display.Id, display.Name, layout?.Name ?? "no layout",
                _stream.IsRunning ? "LIVE" : "READY", _stream.DisplayUrl(display.Id),
                _stream.AudioUrl(display.Id), _stream.PlayerUrl(display.Id)));
        }
        foreach (var channel in _venue.State.Channels)
        {
            var display = _catalog.FindDisplay(channel.DisplayId);
            var layout = ChannelLayout(channel);
            rows.Add(new ChannelHealth(channel.Id, channel.Name,
                $"{layout?.Name ?? display?.Name ?? "unassigned"} · CAM {Math.Clamp(channel.CameraIndex, 1, 64)}",
                channel.Offline ? "OFFLINE" : channel.Enabled ? (_stream.IsRunning ? "LIVE" : "READY") : "OFF",
                $"{_stream.BaseUrl}/channel/{channel.Id}.mjpeg", _stream.AudioUrl(channel.Id),
                _stream.PlayerUrl(channel.Id)));
        }
        return rows;
    }

    void BuildHealth()
    {
        HealthPanel.Children.Clear();
        var health = BuildStreamHealth();
        foreach (var row in health)
        {
            var entry = new StackPanel { Margin = new Thickness(0, 3, 0, 4) };
            var line = new DockPanel { ToolTip = row.Url };
            var dot = new Border
            {
                Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(row.Status == "LIVE" ? Color.FromRgb(0x38, 0xD7, 0xA3)
                    : row.Status == "OFF" ? Color.FromRgb(0x5C, 0x6B, 0x7E) : Color.FromRgb(0xD9, 0xA4, 0x41)),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(dot, Dock.Left);
            line.Children.Add(dot);
            line.Children.Add(new TextBlock
            {
                Text = $"{row.Name} · {row.Layout}", FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(0xD2, 0xE1, 0xEE)),
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = $"{row.Name}\n{row.Layout}"
            });
            var state = new TextBlock
            {
                Text = row.Status, FontSize = 8, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 4, 0),
                Foreground = new SolidColorBrush(row.Status == "LIVE" ? Color.FromRgb(0x8D, 0xEB, 0xCB)
                    : Color.FromRgb(0x93, 0xA0, 0xB2))
            };
            DockPanel.SetDock(state, Dock.Right);
            line.Children.Insert(0, state);
            entry.Children.Add(line);
            var player = string.IsNullOrWhiteSpace(row.PlayerUrl) ? _stream.PlayerUrl(row.Id) : row.PlayerUrl;
            // Three links, each named for what it carries: the combined player, the picture-only
            // player and the sound on its own. The raw MJPEG URL stays on the COPY tooltip for a
            // capture card or OBS, which cannot open a player page.
            var links = new (string Kind, string Detail, string Url)[]
            {
                ("COMBINED", "picture and sound", player),
                ("PLAYER", "picture only", _stream.VideoPlayerUrl(row.Id)),
                ("AUDIO", "sound only", row.AudioUrl)
            };
            var urls = string.Join("\n", links.Select(link => $"{link.Kind}  {link.Url}"));
            for (var index = 0; index < links.Length; index++)
            {
                var linkLine = new DockPanel { Margin = new Thickness(13, 2, 0, 0) };
                var link = links[index];
                var open = new Button { Content = "OPEN", MinHeight = 20, MinWidth = 40, Padding = new Thickness(4, 0, 4, 0), FontSize = 8, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 4, 0), ToolTip = $"Open the {link.Detail} link in a browser" };
                open.Click += (_, _) => OpenLink(link.Url);
                DockPanel.SetDock(open, Dock.Right);
                linkLine.Children.Add(open);
                if (index == 0)
                {
                    var copy = new Button { Content = "COPY", MinHeight = 20, MinWidth = 38, Padding = new Thickness(4, 0, 4, 0), FontSize = 8, VerticalAlignment = VerticalAlignment.Top, ToolTip = urls + $"\nMJPEG  {row.Url}" };
                    copy.Click += (_, _) => { try { Clipboard.SetText(urls); } catch { } };
                    DockPanel.SetDock(copy, Dock.Right);
                    linkLine.Children.Add(copy);
                }
                linkLine.Children.Add(new TextBlock
                {
                    Text = $"{link.Kind}  {link.Url}", FontFamily = new FontFamily("Consolas"), FontSize = 8,
                    TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(0x7C, 0x8A, 0x9C)),
                    Margin = new Thickness(0, 0, 5, 0), ToolTip = link.Detail
                });
                entry.Children.Add(linkLine);
            }
            HealthPanel.Children.Add(entry);
        }
        StreamStatusText.Text = _stream.IsRunning
            ? $"STREAM ON · port {_stream.Port} · {_stream.BaseUrl}/ · picture follows each display's raster (up to 4K) · browser player letterboxes it · sound on its own link"
            : $"STREAM OFF · Start stream to publish every display · links will use port {_stream.LinkPort}";
    }

    /// <summary>
    /// The size a stream frame is drawn at: the layout's own canvas pixels, so resizing a display
    /// to more or fewer pixels changes the real delivered stream size in both directions. A
    /// missing layout falls back to the display's chosen raster; odd sizes are made even.
    /// </summary>
    static (int Width, int Height) StreamSize(ScorebugLayout layout, BroadcastProfile? profile = null) =>
        BroadcastStandards.FrameSize(profile, layout);

    VenueCanvasGeometry? ChannelCanvasGeometry(string? channelId)
    {
        var canvas = VenueCanvasRules.CanvasForChannel(_venue.State, channelId);
        return canvas is null ? null : VenueCanvasRules.Geometry(canvas);
    }

    VenueCanvasGeometry? DisplayCanvasGeometry(string? displayId)
    {
        var canvas = VenueCanvasRules.CanvasForDisplay(_venue.State, displayId);
        return canvas is null ? null : VenueCanvasRules.Geometry(canvas);
    }

    /// <summary>The stream frame is the canvas output raster, kept even for the JPEG/MJPEG path.</summary>
    static (int Width, int Height) CanvasStreamSize(VenueCanvasGeometry geometry)
    {
        static int Even(int value) => Math.Max(2, value + (value & 1));
        return (Even(geometry.Width), Even(geometry.Height));
    }

    static string CanvasKey(VenueCanvasGeometry? geometry) => geometry is null ? "none"
        : $"{geometry.CanvasId}:{geometry.Width}x{geometry.Height}:{geometry.Rotation}:"
            + $"{geometry.PixelAspect.ToString("0.###", CultureInfo.InvariantCulture)}:"
            + $"{geometry.TilesX}x{geometry.TilesY}:{geometry.Mapping}";

    void DisposeSurface(StreamSurface surface)
    {
        surface.Presenter?.Dispose();
        surface.Presenter = null;
        surface.View.Dispose();
    }
    const int StreamQuality = 92;

    /// <summary>
    /// The five-argument form: one frame drawn with the shared surface. It keeps the original
    /// signature so callers (and the smoke test) that ask for a single composed frame still work.
    /// </summary>
    byte[] JpegFrame(ScorebugLayout layout, int width, int height, BitmapSource? camera = null, int quality = 82) =>
        StreamJpegFrame($"frame|{layout.Id}", layout, width, height, camera, quality);

    /// <summary>One stream's frame, drawn into that stream's own cached surface.</summary>
    byte[] StreamJpegFrame(string id, ScorebugLayout layout, int width, int height, BitmapSource? camera = null,
        int quality = 82, VenueCanvasGeometry? canvasGeometry = null)
    {
        try
        {
            var key = $"{layout.Id}|{width}x{height}|{(camera is not null ? "camera" : "clean")}|{CanvasKey(canvasGeometry)}";
            if (!_surfaces.TryGetValue(id, out var surface) || surface.Key != key)
            {
                if (surface is not null) DisposeSurface(surface);
                surface = BuildSurface(layout, width, height, camera is not null, key, canvasGeometry);
                _surfaces[id] = surface;
            }
            if (surface.Camera is { } picture && camera is not null && !ReferenceEquals(picture.Source, camera))
                picture.Source = camera;
            surface.Stage.Measure(new Size(width, height));
            surface.Stage.Arrange(new Rect(0, 0, width, height));
            surface.Stage.UpdateLayout();
            // The canvas presenter captures the live picture on demand, so refresh it after layout
            // and before the frame is rasterised; its own timer is not running in an offscreen stage.
            surface.Presenter?.Refresh();
            surface.Bitmap.Clear();
            surface.Bitmap.Render(surface.Stage);
            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(surface.Bitmap));
            using var output = new MemoryStream();
            encoder.Save(output);
            return output.ToArray();
        }
        catch { return []; }
    }

    /// <summary>Builds one stream's visual tree once: the same layout and size repaint into it.</summary>
    StreamSurface BuildSurface(ScorebugLayout layout, int width, int height, bool fill, string key,
        VenueCanvasGeometry? geometry = null)
    {
        var stage = new Grid { Width = width, Height = height, Background = Brushes.Black, ClipToBounds = true };
        Image? picture = null;
        if (fill)
        {
            picture = new Image { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        }
        // liveValues: the surface must follow every game value, not only the clocks. Without it a
        // score or a state change never repainted the surface, so the delivered stream kept showing
        // the picture from the moment it was built — a still image.
        var view = new ScorebugCanvasView(_catalog, _engine, stateProvider: () => _engine.State,
            playback: null, layoutProvider: () => layout, fillBox: fill, transparentBackdrop: fill,
            liveValues: true)
        {
            Width = geometry is null ? width : double.NaN,
            Height = geometry is null ? height : double.NaN,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        VenueCanvasPresenter? presenter = null;
        if (geometry is not null)
        {
            // The canvas maps the composed picture. For a channel the camera sits under the
            // transparent graphic, so both are captured together as one source.
            FrameworkElement source;
            if (fill)
            {
                var sourceGrid = new Grid
                {
                    Width = layout.Width, Height = layout.Height,
                    Background = Brushes.Transparent, ClipToBounds = true
                };
                sourceGrid.Children.Add(picture!);
                sourceGrid.Children.Add(view);
                source = sourceGrid;
            }
            else
            {
                source = view;
            }
            presenter = new VenueCanvasPresenter(source,
                () => new Size(Math.Max(1, layout.Width), Math.Max(1, layout.Height)), geometry)
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            stage.Children.Add(presenter);
        }
        else
        {
            if (picture is not null) stage.Children.Add(picture);
            stage.Children.Add(view);
        }
        return new StreamSurface
        {
            Key = key, Stage = stage, View = view, Presenter = presenter, Camera = picture,
            Bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32)
        };
    }

    void BuildActions(ScorebugDisplay display, VenueChannel? channel)
    {
        ActionPanel.Children.Clear();
        ActionCount.Text = (display.Layouts.Count + 2 + (channel is null ? 0 : 1)).ToString();
        for (var index = 0; index < display.Layouts.Count; index++)
        {
            var layout = display.Layouts[index];
            var palette = PaletteFor(layout, index);
            ActionPanel.Children.Add(LayoutActionButton(display, index, palette));
        }
        ActionPanel.Children.Add(ActionButton("CLOCK  ▶ / ■", "Start or stop the game clock",
            "#23313F", "#6E8BA5", "#D2E1EE", () => { _engine.ToggleClock(); UpdateClock(); }));
        ActionPanel.Children.Add(ActionButton("PLAY CLOCK  ▶ / ■", "Start or stop the play clock",
            "#23313F", "#6E8BA5", "#D2E1EE", () => { _engine.TogglePlayClock(); UpdateClock(); }));
    }

    /// <summary>
    /// A layout action is also its preview: the operator can recognise a graphic before taking it
    /// to air instead of choosing only by name from the live-channel menu.
    /// </summary>
    Button LayoutActionButton(ScorebugDisplay display, int index,
        (string Background, string Border, string Foreground) palette)
    {
        var layout = display.Layouts[index];
        var onAir = display.PublishedIndex == index;
        var monitored = _viewChannelId is null && string.Equals(_viewLayoutId, layout.Id, StringComparison.OrdinalIgnoreCase);
        var preview = Thumbnail(layout, 248, 140);
        var stack = new StackPanel();
        stack.Children.Add(new Border
        {
            Height = 140,
            Background = new SolidColorBrush(Color.FromRgb(5, 8, 12)),
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(palette.Border)),
            BorderThickness = new Thickness(monitored || onAir ? 2 : 1),
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            Child = new Image { Source = preview, Stretch = Stretch.Uniform }
        });
        var caption = new DockPanel { Margin = new Thickness(2, 5, 2, 1) };
        if (onAir || monitored)
        {
            var badge = new TextBlock
            {
                Text = monitored ? "● VIEWING" : "● ON AIR",
                FontSize = 8,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(monitored ? Color.FromRgb(0xFF, 0xD1, 0x66) : Color.FromRgb(0x8D, 0xEB, 0xCB)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };
            DockPanel.SetDock(badge, Dock.Right);
            caption.Children.Add(badge);
        }
        caption.Children.Add(new TextBlock
        {
            Text = $"{index + 1}  {layout.Name}",
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(palette.Foreground)),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        stack.Children.Add(caption);

        var button = new Button
        {
            Content = stack,
            Margin = new Thickness(0, 0, 0, 7),
            Padding = new Thickness(5, 5, 5, 4),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(palette.Background)),
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(palette.Border)),
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(palette.Foreground)),
            BorderThickness = new Thickness(monitored || onAir ? 2 : 1),
            Tag = layout.Id,
            ToolTip = $"View {layout.Name} on this monitor. This never changes what is on air. Right-click for button color."
        };
        ThemeManager.SetSkipTheme(button, true);
        button.ContextMenu = BuildLayoutColorMenu(layout);
        button.Click += (_, _) =>
        {
            _viewChannelId = null;
            _viewLayoutId = layout.Id;
            Refresh();
        };
        return button;
    }

    (string Background, string Border, string Foreground) PaletteFor(ScorebugLayout layout, int index)
    {
        if (_venue.State.LayoutColors.TryGetValue(layout.Id, out var custom) && TryColor(custom, out var color))
        {
            var border = UiPalette.Mix(color, Colors.White, 0.38);
            return (Hex(color), Hex(border), Hex(Readable(color)));
        }
        return TileColors[index % TileColors.Length];
    }

    static bool TryColor(string? text, out Color color)
    {
        color = Colors.Transparent;
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            color = (Color)ColorConverter.ConvertFromString(text);
            return true;
        }
        catch
        {
            return false;
        }
    }

    static Color Readable(Color background) =>
        (0.299 * background.R + 0.587 * background.G + 0.114 * background.B) / 255 > 0.6
            ? Color.FromRgb(24, 32, 43) : Colors.White;

    static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    ContextMenu BuildLayoutColorMenu(ScorebugLayout layout)
    {
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = "BUTTON COLOR", IsEnabled = false, FontWeight = FontWeights.Bold });
        var current = _venue.State.LayoutColors.TryGetValue(layout.Id, out var chosen) ? chosen : "";
        foreach (var (name, hex) in LayoutColorChoices)
        {
            var item = new MenuItem
            {
                Header = name,
                IsChecked = string.Equals(current, hex, StringComparison.OrdinalIgnoreCase),
                Icon = new Border
                {
                    Width = 13, Height = 13, CornerRadius = new CornerRadius(2),
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)),
                    BorderBrush = Brushes.Black, BorderThickness = new Thickness(1)
                }
            };
            item.Click += (_, _) => SetLayoutColor(layout.Id, hex);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var automatic = new MenuItem { Header = "Use automatic color", IsChecked = current.Length == 0 };
        automatic.Click += (_, _) => SetLayoutColor(layout.Id, null);
        menu.Items.Add(automatic);
        return menu;
    }

    void SetLayoutColor(string layoutId, string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) _venue.State.LayoutColors.Remove(layoutId);
        else _venue.State.LayoutColors[layoutId] = hex;
        _venue.Save();
        _venueSignature = "";
        Refresh();
    }

    Button ActionButton(string label, string tip, string background, string border, string foreground, Action action)
    {
        var button = new Button
        {
            Content = label, MinHeight = 38, Margin = new Thickness(0, 0, 0, 5), FontSize = 10, FontWeight = FontWeights.SemiBold,
            HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(9, 5, 9, 5),
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(background)),
            BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(border)),
            Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(foreground)),
            BorderThickness = new Thickness(1), ToolTip = tip
        };
        ThemeManager.SetSkipTheme(button, true);
        button.Click += (_, _) => action();
        return button;
    }

    void Publish(string displayId, int index)
    {
        var display = _catalog.FindDisplay(displayId);
        if (display is null || index < 0 || index >= display.Layouts.Count) return;
        var layout = display.Layouts[index];
        var scene = new StoryboardScene
        {
            Name = layout.Name, LayoutId = layout.Id,
            Transition = layout.Transition, TransitionSeconds = layout.TransitionSeconds,
            // A hand-over built for this layout travels with it; taking from Live Channel must not
            // quietly replace it with the preset.
            TransitionClip = layout.TransitionClip?.Snapshot()
        };
        if (!_catalog.PublishStoryboardScene(scene)) return;
        _displayId = displayId;
        StatusText.Text = $"ON AIR · {display.Name} · {layout.Name}";
        Refresh();
    }

    void UpdateEvents()
    {
        var rows = _engine.State.Events
            .TakeLast(200)
            .Reverse()
            .Select(gameEvent => new EventRow(gameEvent.At.ToLocalTime().ToString("HH:mm:ss"), $"{gameEvent.Type} · {gameEvent.Description}"))
            .ToArray();
        EventList.ItemsSource = rows;
        EventCountText.Text = $"{_engine.State.Events.Count}";
        DataStatus.Text = _engine.State.SavedAt == default ? "DATA · live" : "DATA · live";
    }

    void UpdateClock()
    {
        var state = _engine.State;
        ClockStatus.Text = $"{state.HomeAbbreviation} {state.HomeScore} – {state.AwayScore} {state.AwayAbbreviation}   ·   " +
            $"{GameEngine.FormatClock(state.ClockSeconds, ClockStyle.Padded)}   ·   {PeriodDisplay.Format(state)}";
    }

    void UpdateOutput_Click(object sender, RoutedEventArgs e)
    {
        var display = _catalog.FindDisplay(_displayId) ?? _catalog.ActiveDisplay;
        Publish(display.Id, Math.Clamp(display.PublishedIndex, 0, Math.Max(0, display.Layouts.Count - 1)));
    }

    void OpenStudio_Click(object sender, RoutedEventArgs e)
    {
        var studio = new ScorebugEditorWindow(_catalog, _engine, _playback, _theme, _automation) { Owner = this };
        studio.ShowDialog();
        Refresh();
    }

    /// <summary>
    /// Opens a normal audience output window for the display Live Channel is monitoring. The
    /// window is not owned by Live Channel, so closing Live Channel leaves the output on screen.
    /// </summary>
    void OpenOutput_Click(object sender, RoutedEventArgs e)
    {
        var channel = _viewChannelId is null ? null : _venue.State.Channels.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, _viewChannelId, StringComparison.OrdinalIgnoreCase));
        var display = (channel is null ? null : _catalog.FindDisplay(channel.DisplayId))
            ?? _catalog.FindDisplay(_displayId) ?? _catalog.ActiveDisplay;
        if (display is null) return;
        _outputs.RemoveAll(output => !output.IsLoaded && !output.IsVisible);
        var window = new OutputWindow(_engine, _catalog, _theme, _playback, display.Id, _automation,
            venue: _venue, channelId: channel?.Id);
        _outputs.Add(window);
        window.Closed += (_, _) => _outputs.Remove(window);
        App.ShowQuiet(window);
        var step = 32 * (_outputs.Count - 1);
        if (step > 0)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left += step;
            window.Top += step;
        }
        window.RefreshDisplay();
        App.ActivateQuiet(window);
        StatusText.Text = $"OUTPUT · {display.Name} · audience output window opened";
    }

    ImageSource Thumbnail(ScorebugLayout layout, int width, int height)
    {
        try
        {
            var view = new ScorebugCanvasView(_catalog, _engine, stateProvider: () => _engine.State,
                playback: null, layoutProvider: () => layout)
            {
                Width = width, Height = height
            };
            view.ShowAllLayers();
            view.Measure(new Size(width, height));
            view.Arrange(new Rect(0, 0, width, height));
            view.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view);
            bitmap.Freeze();
            view.Dispose();
            return bitmap;
        }
        catch { return new DrawingImage(); }
    }
}
