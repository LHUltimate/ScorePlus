using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

public sealed record ChannelHealth(string Id, string Name, string Layout, string Status, string Url, string AudioUrl = "",
    string PlayerUrl = "");

/// <summary>
/// A small local HTTP/MJPEG headend. Every display gets a real stream URL that VLC, a browser or a
/// TV can open; the same server exposes JSON health for the Live Channel page. Nothing leaves the
/// machine unless the operator points a player at the LAN address.
/// </summary>
public sealed class ChannelStreamServer : IDisposable
{
    readonly ConcurrentDictionary<string, byte[]> _frames = new(StringComparer.OrdinalIgnoreCase);
    // Viewers are counted per stream id, not per connection, so the Vision and Live Channel health
    // rows can say whether anyone is actually watching a destination.
    readonly ConcurrentDictionary<string, int> _viewers = new(StringComparer.OrdinalIgnoreCase);
    // When a browser last asked for a still. The Live Channel page renders 720p frames only while
    // somebody is actually watching, so an idle headend costs no CPU on the show machine.
    readonly ConcurrentDictionary<string, DateTime> _frameRequests = new(StringComparer.OrdinalIgnoreCase);
    // A number that grows with every delivered picture. A player waits for it to change instead of
    // comparing arrays: a producer that reuses one buffer still marks a new picture this way.
    readonly ConcurrentDictionary<string, long> _frameStamps = new(StringComparer.OrdinalIgnoreCase);
    long _nextStamp;
    readonly ConcurrentDictionary<string, DateTime> _askedAt = new(StringComparer.OrdinalIgnoreCase);
    CancellationTokenSource _stop = new();
    TcpListener? _listener;
    Task? _accept;
    SystemAudioTap? _audio;

    /// <summary>The port the Live Channel headend listens on unless another port is requested.</summary>
    public const int DefaultPort = 8099;

    public int Port { get; private set; }
    /// <summary>
    /// The port the links advertise. Before the server starts it is the port the next Start will
    /// try, never 0: a link printed while the stream is off must not read "http://host:0/...".
    /// </summary>
    public int PlannedPort { get; set; } = DefaultPort;
    /// <summary>The port written into every printed link: the live port, or the planned one.</summary>
    public int LinkPort => Port is >= 1024 and <= 65535 ? Port : Math.Clamp(PlannedPort, 1024, 65535);
    public bool IsRunning => _listener is not null;
    public string? Error { get; private set; }
    public Func<IReadOnlyList<ChannelHealth>>? HealthProvider { get; set; }
    public Func<string, byte[]?>? FrameProvider { get; set; }
    /// <summary>
    /// Called when a player is waiting for a newer picture of this id. The window that draws the
    /// stream uses it to render on the spot, so a viewer never waits for a watch flag or a timer.
    /// </summary>
    public Action<string>? FrameWanted { get; set; }
    /// <summary>Supplies one still PNG for the fill or key plane. The bool is true for key.</summary>
    public Func<string, bool, byte[]?>? PngProvider { get; set; }

    /// <summary>
    /// The hosts advertised in every link this headend prints. Blank asks for this machine's LAN
    /// address, and an entry may carry its own port ("10.20.0.5:8099") when a second network card
    /// should serve that plane. The server still listens on one socket; only the printed address
    /// differs, which is what lets a venue put video and audio on different networks.
    /// </summary>
    public string VideoAddress { get; set; } = "";
    public string AudioAddress { get; set; } = "";
    public string CombinedAddress { get; set; } = "";

    /// <summary>The combined player address: picture and programme audio on one page.</summary>
    public string BaseUrl => $"http://{Host(CombinedAddress)}";
    /// <summary>The address printed for the picture plane.</summary>
    public string VideoBaseUrl => $"http://{Host(VideoAddress)}";
    /// <summary>The address printed for programme audio.</summary>
    public string AudioBaseUrl => $"http://{Host(AudioAddress)}";

    public int ViewerCount(string id) => _viewers.TryGetValue(id, out var count) ? Math.Max(0, count) : 0;
    public bool HasFrame(string id) => _frames.ContainsKey(id);
    public void RemoveFrame(string id) => _frames.TryRemove(id, out _);

    /// <summary>
    /// Opens the headend on the requested port. A port that is already taken (0 means the default,
    /// and the next nearby ports are tried in turn) must never leave the links reading port 0, so
    /// the server walks forward to a free port and reports the one it really bound in <see cref="Port"/>
    /// and in <see cref="Error"/> when every attempt fails.
    /// </summary>
    public bool Start(int port)
    {
        if (IsRunning) return true;
        var requested = port <= 0 ? DefaultPort : port;
        PlannedPort = Math.Clamp(requested, 1024, 65535);
        var firstError = "";
        for (var offset = 0; offset < 24; offset++)
        {
            var candidate = PlannedPort + offset;
            if (candidate > 65535) break;
            try
            {
                if (_stop.IsCancellationRequested) _stop = new CancellationTokenSource();
                var listener = new TcpListener(IPAddress.Any, candidate);
                listener.Start();
                _listener = listener;
                Port = candidate;
                Error = null;
                _accept = Task.Run(AcceptLoopAsync);
                return true;
            }
            catch (Exception ex) when (ex is SocketException or InvalidOperationException or ArgumentOutOfRangeException)
            {
                firstError = $"Stream port {candidate} could not open: {ex.Message}";
                _listener = null;
            }
        }
        Port = 0;
        Error = firstError.Length > 0 ? firstError : $"Stream port {PlannedPort} could not open.";
        return false;
    }

    public void Stop()
    {
        try { _stop.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _frames.Clear();
        _viewers.Clear();
        _frameRequests.Clear();
        _frameStamps.Clear();
        _askedAt.Clear();
        _listener = null;
        _accept = null;
        // Links go back to the planned port while the stream is off, never to a stale or 0 port.
        Port = 0;
    }

    public void UpdateFrame(string displayId, byte[] jpeg)
    {
        if (jpeg.Length == 0) return;
        _frames[displayId] = jpeg;
        _frameStamps[displayId] = Interlocked.Increment(ref _nextStamp);
    }

    /// <summary>The picture plane: full-rate MJPEG for VLC, OBS and hardware decoders.</summary>
    public string VideoUrl(string displayId) => $"{VideoBaseUrl}/display/{Uri.EscapeDataString(displayId)}.mjpeg";
    public string DisplayUrl(string displayId) => VideoUrl(displayId);
    /// <summary>
    /// A browser page for one stream. It draws completed JPEG frames instead of holding a
    /// multipart connection open, so a TV or browser shows no endless "transferring data" status,
    /// and it letterboxes the whole programmed picture instead of clipping the edges.
    /// </summary>
    public string PlayerUrl(string id) => $"{BaseUrl}/player/{Uri.EscapeDataString(id)}";
    /// <summary>The same player page with no sound at all: picture only.</summary>
    public string VideoPlayerUrl(string id) => $"{BaseUrl}/video/{Uri.EscapeDataString(id)}";
    /// <summary>The combined address, named for the links printed on the Live Channel page.</summary>
    public string CombinedUrl(string id) => PlayerUrl(id);
    /// <summary>A single still of one stream, for the player page.</summary>
    public string FrameUrl(string id) => $"{VideoBaseUrl}/frame/{Uri.EscapeDataString(id)}.jpg";
    /// <summary>The programme audio for one display or channel, as a continuous WAV stream.</summary>
    public string AudioUrl(string id) => $"{AudioBaseUrl}/audio/{Uri.EscapeDataString(id)}.wav";

    /// <summary>True while a browser has asked for this stream's picture recently.</summary>
    public bool IsWatched(string id)
    {
        if (ViewerCount(id) > 0) return true;
        return _frameRequests.TryGetValue(id, out var at) && DateTime.UtcNow - at < TimeSpan.FromSeconds(20);
    }

    /// <summary>
    /// Resolves an advertised host into "host:port". A bare host takes the headend's port; a value
    /// that already names a port keeps it, which is how one machine advertises two networks.
    /// </summary>
    string Host(string? advertised)
    {
        var linkPort = LinkPort;
        var text = BroadcastSettings.NormalizeAddress(advertised);
        if (text.Length == 0) return $"{LocalAddress()}:{linkPort}";
        if (text.Contains("::", StringComparison.Ordinal)) return $"[{text.Trim('[', ']')}]:{linkPort}";
        var colon = text.LastIndexOf(':');
        if (colon > 0 && int.TryParse(text[(colon + 1)..], out var advertisedPort)
            && advertisedPort is >= 1 and <= 65535) return text;
        return $"{text}:{linkPort}";
    }

    async Task AcceptLoopAsync()
    {
        var listener = _listener;
        if (listener is null) return;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                _ = Task.Run(() => HandleAsync(client));
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { break; }
        }
    }

    async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                var request = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(request)) return;
                // The headers decide how a raw picture link is answered. A browser gets a page that
                // fills the window; VLC, OBS and hardware decoders get the multipart stream they ask for.
                var userAgent = string.Empty;
                var accept = string.Empty;
                while (true)
                {
                    var header = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(header)) break;
                    if (header.StartsWith("User-Agent:", StringComparison.OrdinalIgnoreCase)) userAgent = header[11..].Trim();
                    else if (header.StartsWith("Accept:", StringComparison.OrdinalIgnoreCase)) accept = header[7..].Trim();
                }
                var path = request.Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1) ?? "/";
                path = path.Split('?')[0];
                if (path.Equals("/health", StringComparison.OrdinalIgnoreCase)
                    || path.Equals("/channels", StringComparison.OrdinalIgnoreCase))
                {
                    var json = JsonSerializer.Serialize(HealthProvider?.Invoke() ?? []);
                    await WriteResponse(stream, "application/json", Encoding.UTF8.GetBytes(json)).ConfigureAwait(false);
                    return;
                }
                if (path is "/" or "/index.html")
                {
                    await WriteResponse(stream, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(IndexPage())).ConfigureAwait(false);
                    return;
                }
                if (path.StartsWith("/player/", StringComparison.OrdinalIgnoreCase))
                {
                    var playerId = Uri.UnescapeDataString(path["/player/".Length..].Trim('/'));
                    await WriteResponse(stream, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(PlayerPage(playerId, sound: true))).ConfigureAwait(false);
                    return;
                }
                if (path.StartsWith("/video/", StringComparison.OrdinalIgnoreCase))
                {
                    var videoId = Uri.UnescapeDataString(path["/video/".Length..].Trim('/'));
                    await WriteResponse(stream, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(PlayerPage(videoId, sound: false))).ConfigureAwait(false);
                    return;
                }
                if (path.StartsWith("/frame/", StringComparison.OrdinalIgnoreCase)
                    && path.EndsWith(".mjpeg", StringComparison.OrdinalIgnoreCase))
                {
                    // The player page holds one connection here: the browser decodes the multipart
                    // pictures as they arrive, so no picture waits for a request to finish. Asking
                    // for one picture at a time was the ceiling on the rate a browser could show.
                    await StreamMjpegRaw(stream, FrameIdOf(path)).ConfigureAwait(false);
                    return;
                }
                if (path.StartsWith("/frame/", StringComparison.OrdinalIgnoreCase))
                {
                    // The player page asks for one picture at a time and asks again the moment it has
                    // it. A request that has no newer picture yet is answered with "nothing new" (204)
                    // instead of the picture it already shows: sending the same JPEG again over and
                    // over is what made a player look frozen on one still image.
                    var frameId = FrameIdOf(path);
                    long sent = -1;
                    while (!_stop.IsCancellationRequested)
                    {
                        _frameRequests[frameId] = DateTime.UtcNow;
                        AskForFrame(frameId);
                        var deadline = Environment.TickCount64 + 400;
                        byte[]? frame = null;
                        var stamp = sent;
                        while (Environment.TickCount64 < deadline && !_stop.IsCancellationRequested)
                        {
                            stamp = StampOf(frameId);
                            if (stamp != sent)
                            {
                                frame = LatestFrame(frameId);
                                if (frame is { Length: > 0 }) break;
                                // A stamped picture that the provider has not produced yet: wait a
                                // beat longer rather than answering with nothing.
                                frame = null;
                            }
                            await Task.Delay(4, _stop.Token).ConfigureAwait(false);
                        }
                        if (frame is not { Length: > 0 })
                        {
                            if (!_frames.ContainsKey(frameId))
                            {
                                await WriteResponse(stream, "text/plain; charset=utf-8",
                                    Encoding.UTF8.GetBytes($"No frame for {frameId}."), "404 Not Found").ConfigureAwait(false);
                                return;
                            }
                            await WriteResponse(stream, "image/jpeg", [], keepAlive: true, status: "204 No Content").ConfigureAwait(false);
                        }
                        else
                        {
                            sent = stamp;
                            await WriteResponse(stream, "image/jpeg", frame, keepAlive: true).ConfigureAwait(false);
                        }
                        // The next still on this connection: read its request line and headers.
                        var next = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(next)) return;
                        while (true)
                        {
                            var header = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false);
                            if (string.IsNullOrWhiteSpace(header)) break;
                        }
                        var nextPath = (next.Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1) ?? "/").Split('?')[0];
                        if (!nextPath.StartsWith("/frame/", StringComparison.OrdinalIgnoreCase)) return;
                        frameId = FrameIdOf(nextPath);
                    }
                    return;
                }
                if (path.StartsWith("/fill/", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith("/key/", StringComparison.OrdinalIgnoreCase))
                {
                    var key = path.StartsWith("/key/", StringComparison.OrdinalIgnoreCase);
                    var prefix = key ? "/key/" : "/fill/";
                    var raw = path[prefix.Length..];
                    var pngId = raw.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? raw[..^4] : raw;
                    var png = PngProvider?.Invoke(pngId, key);
                    if (png is not { Length: > 0 })
                    {
                        await WriteResponse(stream, "text/plain", Encoding.UTF8.GetBytes(
                            $"No {(key ? "key" : "fill")} frame for {pngId}."), "404 Not Found").ConfigureAwait(false);
                        return;
                    }
                    await WriteResponse(stream, "image/png", png).ConfigureAwait(false);
                    return;
                }
                if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                {
                    await StreamAudio(stream).ConfigureAwait(false);
                    return;
                }
                if (!path.EndsWith(".mjpeg", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteResponse(stream, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(
                        "ScorePlus channel headend. Use / (player list), /player/{id}, /health, /display/{display}.mjpeg, /channel/{channel}.mjpeg, /audio/{id}.wav, /fill/{id}.png or /key/{id}.png")).ConfigureAwait(false);
                    return;
                }
                var id = path.StartsWith("/display/", StringComparison.OrdinalIgnoreCase)
                    ? path[9..^6]
                    : path.StartsWith("/channel/", StringComparison.OrdinalIgnoreCase)
                        ? path[9..^6]
                        : path.Trim('/').Replace(".mjpeg", "", StringComparison.OrdinalIgnoreCase);
                await StreamMjpeg(stream, Uri.UnescapeDataString(id), userAgent, accept).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // A viewer closing a TV or browser is normal; it must not stop the headend.
            }
        }
    }

    async Task StreamMjpeg(NetworkStream stream, string displayId, string userAgent, string accept)
    {
        // A person who pasted the .mjpeg link into a browser tab wants to watch the picture, not a
        // bare image at its native size with black around it. Give that client the player page, which
        // fits the picture to the window and never sits in a half-finished download. Decoders keep
        // the plain MJPEG they asked for.
        // Every browser engine and the OBS browser source send one of these tokens. A decoder, a TV
        // box or ffmpeg does not, so it still gets the MJPEG it was built for. Adding ?raw=1 forces
        // the decoder path for anyone who wants the plain stream in a browser.
        // Only a real decoder asks for the plain stream. Everything else (a browser, a TV, a
        // media player that renders pages) gets the page, which fills the window. Guessing the
        // other way round left some players with a small picture in the corner.
        var decoder = userAgent.Contains("VLC", StringComparison.OrdinalIgnoreCase)
            || userAgent.Contains("Lavf", StringComparison.OrdinalIgnoreCase)
            || userAgent.Contains("ffmpeg", StringComparison.OrdinalIgnoreCase)
            || userAgent.Contains("GStreamer", StringComparison.OrdinalIgnoreCase)
            || userAgent.Contains("LibVLC", StringComparison.OrdinalIgnoreCase);
        var browser = !decoder;
        if (browser)
        {
            await WriteResponse(stream, "text/html; charset=utf-8",
                Encoding.UTF8.GetBytes(PlayerPage(displayId, sound: false))).ConfigureAwait(false);
            return;
        }
        await StreamMjpegRaw(stream, displayId).ConfigureAwait(false);
    }

    /// <summary>Sends the multipart pictures for any stream id, whichever client asked. The player
    /// page keeps one of these open so the browser never waits for a picture to arrive.</summary>
    async Task StreamMjpegRaw(NetworkStream stream, string displayId)
    {
        _viewers.AddOrUpdate(displayId, 1, (_, count) => count + 1);
        try
        {
            var header = "HTTP/1.1 200 OK\r\nContent-Type: multipart/x-mixed-replace; boundary=scoreplus\r\n"
                + "Cache-Control: no-store, no-cache\r\nConnection: close\r\n\r\n";
            var headerBytes = Encoding.ASCII.GetBytes(header);
            await stream.WriteAsync(headerBytes, _stop.Token).ConfigureAwait(false);
            byte[]? lastSent = null;
            while (!_stop.IsCancellationRequested)
            {
                var frame = LatestFrame(displayId);
                // Send the moment a new picture exists. A fixed wait between writes added up to a
                // whole frame of delay to every frame, which is what made the stream feel late.
                if (frame is { Length: > 0 } && !ReferenceEquals(frame, lastSent))
                {
                    lastSent = frame;
                    var head = Encoding.ASCII.GetBytes($"--scoreplus\r\nContent-Type: image/jpeg\r\nContent-Length: {frame.Length}\r\n\r\n");
                    await stream.WriteAsync(head, _stop.Token).ConfigureAwait(false);
                    await stream.WriteAsync(frame, _stop.Token).ConfigureAwait(false);
                    await stream.WriteAsync("\r\n"u8.ToArray(), _stop.Token).ConfigureAwait(false);
                    continue;
                }
                // Nothing new yet: glance again in a millisecond instead of waiting a whole frame.
                await Task.Delay(1, _stop.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            if (_viewers.AddOrUpdate(displayId, 0, (_, count) => Math.Max(0, count - 1)) == 0)
                _viewers.TryRemove(displayId, out _);
        }
    }

    async Task StreamAudio(NetworkStream stream)
    {
        var audio = _audio ??= new SystemAudioTap();
        audio.AddClient();
        try
        {
            var header = "HTTP/1.1 200 OK\r\nContent-Type: audio/wav\r\nCache-Control: no-store, no-cache\r\n"
                + "Connection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(header), _stop.Token).ConfigureAwait(false);
            await stream.WriteAsync(audio.WavHeader(), _stop.Token).ConfigureAwait(false);
            while (!_stop.IsCancellationRequested)
            {
                var chunk = await audio.ReadAsync(_stop.Token).ConfigureAwait(false);
                await stream.WriteAsync(chunk, _stop.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            audio.RemoveClient();
        }
    }

    /// <summary>
    /// The page a browser or TV opens for one stream. Frames arrive as completed JPEGs, so the
    /// browser never sits in a permanent "transferring data" state, and the picture is letterboxed
    /// with object-fit:contain instead of being clipped by the viewport.
    /// </summary>
    string PlayerPage(string id, bool sound)
    {
        // The page is a broadcast monitor, not a debug view: it names the stream the operator gave it
        // and never prints the internal id the headend happens to key the frames by.
        var row = HealthProvider?.Invoke()?.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase));
        var title = string.IsNullOrWhiteSpace(row?.Name) ? "Live" : row!.Name.Trim();
        return PlayerTemplate
            .Replace("__ID__", JsonSerializer.Serialize(id))
            .Replace("__TITLE__", System.Net.WebUtility.HtmlEncode(title))
            .Replace("__AUDIO__", JsonSerializer.Serialize(sound ? AudioUrl(id) : ""));
    }

    const string PlayerTemplate = """
        <!doctype html><html lang="en"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>__TITLE__ · ScorePlus</title><style>
        :root{color-scheme:dark}
        *{box-sizing:border-box}
        html,body{margin:0;height:100%;background:#05070a;overflow:hidden;font:13px/1.4 'Segoe UI',system-ui,Arial,sans-serif;color:#eaf1f8}
        /* The picture is pinned to the top left corner and sized to the window, not centred inside
           a flex box. A television browser that ignores vh/vw then still gets a full screen. */
        #stage{position:fixed;top:0;left:0;right:0;bottom:0;width:100%;height:100%;min-width:100%;min-height:100%;max-width:none;max-height:none;margin:0;padding:0;background:#05070a;overflow:hidden}
        /* Fixed to every edge as well as sized in percent, so a browser that ignores one of the
           two still gets a full screen picture instead of a natural-size image in the corner. */
        #shot{position:fixed;top:0;left:0;right:0;bottom:0;display:block;margin:0;padding:0;min-width:100%;min-height:100%;max-width:none;max-height:none;width:100%;height:100%;object-fit:fill;background:#05070a;opacity:0;transition:opacity .25s ease}
        #shot.ready{opacity:1}
        #wait{position:fixed;inset:0;display:flex;flex-direction:column;gap:12px;align-items:center;justify-content:center;color:#7f8fa3;font-size:12px;letter-spacing:.06em;pointer-events:none;transition:opacity .3s ease}
        #wait.gone{opacity:0}
        .spin{width:26px;height:26px;border-radius:50%;border:2px solid #1d2836;border-top-color:#38d7a3;animation:spin 1s linear infinite}
        @keyframes spin{to{transform:rotate(360deg)}}
        </style></head><body>
        <div id="stage"><img id="shot" alt="Programme picture" style="position:fixed;top:0;left:0;width:100%;height:100%;object-fit:fill"></div>
        <div id="wait"><div class="spin"></div><span>CONNECTING TO THE PROGRAMME</span></div>
        <audio id="audio" preload="auto"></audio>
        <script>(function(){
          var id=__ID__, audioUrl=__AUDIO__;
          var shot=document.getElementById('shot'),wait=document.getElementById('wait');
          var audio=document.getElementById('audio');
                          var holding='',fails=0;
          // Fill the whole page with the picture, like a television. The size is written in pixels
          // as well as CSS, because some TV browsers ignore vh/vw and showed a small box in a corner.
          function fit(){
            var w=innerWidth||document.documentElement.clientWidth||(document.body&&document.body.clientWidth)||screen.width||1280;
            var h=innerHeight||document.documentElement.clientHeight||(document.body&&document.body.clientHeight)||screen.height||720;
            shot.style.width=w+'px';shot.style.height=h+'px';
            shot.style.minWidth=w+'px';shot.style.minHeight=h+'px';
            shot.style.maxWidth='none';shot.style.maxHeight='none';
            shot.style.left='0px';shot.style.top='0px';
            // fill, not cover: the frame is already 16:9 like the screen, and cover cropped a
            // browser window that was slightly off 16:9.
            shot.style.objectFit='fill';
            shot.setAttribute('width',w);shot.setAttribute('height',h);
            try{document.body.style.margin='0';document.body.style.height=h+'px';}catch(e){}
          }
          fit();
          addEventListener('resize',fit);
          // A window that reports its size late (a television, a phone turning over) is measured
          // again a moment later and on every loaded picture, so the size can never stay wrong.
          setInterval(fit,500);
          // The page is the programme picture and, on the combined link, its sound. Nothing else is
          // on screen: no bar, no buttons, no key hints. A browser that blocks sound until the page is
          // touched starts it on the first click or key instead, still without drawing anything.
          function startSound(){
            if(!audioUrl||!audio.paused)return;
            audio.play().catch(function(){});
          }
          audio.src=audioUrl;
          startSound();
          ['click','touchstart','keydown'].forEach(function(event){
            document.addEventListener(event,startSound,{passive:true});
          });
          // The page asks for the next picture as soon as it has this one. Holding a multipart
          // connection in an img element showed a single still picture, so the player keeps the
          // one-picture-at-a-time loop that a browser draws on every device.
          function tick(){
            fetch('/frame/'+encodeURIComponent(id)+'.jpg?t='+Date.now(),{cache:'no-store'})
              .then(function(r){if(!r.ok)throw new Error('frame');return r.blob();})
              .then(function(blob){
                // The picture is alive again: sound resumes from now, not from the old buffer,
                // so a new clip never plays the sound of the previous one where it stopped.
                // Resume the same element: a fresh src would replay the second the player
                // already had buffered, which was heard as one second of sound on a loop.
                if(audioUrl&&audio.paused){audio.play().catch(function(){});}
                var next=URL.createObjectURL(blob);
                var picture=new Image();
                picture.onload=function(){
                  if(holding)URL.revokeObjectURL(holding);
                  holding=next;
                  shot.src=next;shot.classList.add('ready');fit();
                  wait.classList.add('gone');
                  fails=0;
                };
                picture.onerror=function(){URL.revokeObjectURL(next);};
                picture.src=next;
              })
              .catch(function(){
                // No picture means no sound: the audio stream stops with the video instead of
                // playing on over a frozen screen.
                if(++fails===3){try{audio.pause();}catch(e){}}
                if(fails>=10){wait.classList.remove('gone');shot.classList.remove('ready');}
              })
              // The next picture is asked for at once, not on the next screen refresh: that wait
              // was added to every frame the player showed.
              .then(function(){setTimeout(tick,0);});
          }
          tick();
        })();</script></body></html>
        """;

    /// <summary>The headend's front page: one link per display and channel.</summary>
    string IndexPage()
    {
        IReadOnlyList<ChannelHealth> rows = HealthProvider?.Invoke() ?? Array.Empty<ChannelHealth>();
        var list = new StringBuilder();
        foreach (var row in rows)
        {
            var player = string.IsNullOrWhiteSpace(row.PlayerUrl) ? PlayerUrl(row.Id) : row.PlayerUrl;
            list.Append($"<a class=\"row\" href=\"{System.Net.WebUtility.HtmlEncode(player)}\">")
                .Append($"<b>{System.Net.WebUtility.HtmlEncode(row.Name)}</b>")
                .Append($"<span>{System.Net.WebUtility.HtmlEncode(row.Layout)} · {System.Net.WebUtility.HtmlEncode(row.Status)}</span>")
                .Append("</a>");
        }
        if (rows.Count == 0) list.Append("<p class=\"muted\">No displays or channels are registered yet. Start a stream in ScorePlus.</p>");
        return IndexTemplate
            .Replace("__ROWS__", list.ToString())
            .Replace("__BASE__", System.Net.WebUtility.HtmlEncode(BaseUrl));
    }

    const string IndexTemplate = """
        <!doctype html><html lang="en"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>ScorePlus — Streams</title><style>
        *{box-sizing:border-box}html,body{margin:0;min-height:100%;background:#070a0e;color:#eaf1f8;font:14px/1.4 'Segoe UI',Arial,sans-serif}
        main{max-width:760px;margin:0 auto;padding:28px 18px}
        h1{font-size:19px;margin:0 0 4px;letter-spacing:.04em}.muted{color:#8c9bad;font-size:12px;margin:0 0 18px}
        .row{display:flex;align-items:center;justify-content:space-between;gap:14px;padding:12px 14px;margin:0 0 8px;border:1px solid #293443;border-radius:8px;background:#121922;color:inherit;text-decoration:none}
        .row:hover{border-color:#38d7a3}.row b{font-size:14px}.row span{color:#8c9bad;font-size:11px;text-align:right}
        footer{color:#5c6b7e;font-size:11px;margin-top:18px}
        </style></head><body><main>
        <h1>SCOREPLUS · STREAMS</h1>
        <p class="muted">Open a stream in any browser or TV. Each stream has a combined player with picture and sound, a picture-only player, and a sound-only link.</p>
        __ROWS__
        <footer>__BASE__ · also serves /display/{id}.mjpeg for VLC, OBS and hardware decoders</footer>
        </main></body></html>
        """;

    /// <summary>
    /// The newest picture for an id. The stored frame is used first: it is written once per
    /// delivered frame by the renderer, so reading it costs nothing. Only a server with no stored
    /// frame asks its provider, which draws a picture and is far too costly to call in a poll loop.
    /// </summary>
    byte[]? LatestFrame(string id)
    {
        if (_frames.TryGetValue(id, out var stored) && stored.Length > 0) return stored;
        return FrameProvider?.Invoke(id);
    }

    /// <summary>The number of the newest picture for this id, or 0 when none has arrived.</summary>
    long StampOf(string id) => _frameStamps.TryGetValue(id, out var stamp) ? stamp : 0;

    /// <summary>
    /// Tells the window that draws this stream that somebody is waiting for a picture. It is asked at
    /// most every 20 ms, so a page polling in a tight loop cannot flood the drawing window, and a
    /// viewer never depends on the headend guessing which streams are being watched.
    /// </summary>
    void AskForFrame(string id)
    {
        var wanted = FrameWanted;
        if (wanted is null) return;
        var now = DateTime.UtcNow;
        if (_askedAt.TryGetValue(id, out var asked) && now - asked < TimeSpan.FromMilliseconds(20)) return;
        _askedAt[id] = now;
        try { wanted(id); } catch { }
    }

    static string FrameIdOf(string path)
    {
        var raw = path["/frame/".Length..];
        var id = raw.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? raw[..^4]
            : raw.EndsWith(".mjpeg", StringComparison.OrdinalIgnoreCase) ? raw[..^6]
            : raw;
        return Uri.UnescapeDataString(id);
    }

    static async Task WriteResponse(NetworkStream stream, string contentType, byte[] body, string status = "200 OK",
        bool keepAlive = false)
    {
        var header = $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\n"
            + $"Cache-Control: no-store\r\nConnection: {(keepAlive ? "keep-alive" : "close")}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header)).ConfigureAwait(false);
        await stream.WriteAsync(body).ConfigureAwait(false);
    }

    static string LocalAddress()
    {
        try
        {
            return Dns.GetHostAddresses(Dns.GetHostName())
                .FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork
                    && !IPAddress.IsLoopback(address))?.ToString() ?? "127.0.0.1";
        }
        catch { return "127.0.0.1"; }
    }

    public void Dispose()
    {
        Stop();
        _audio?.Dispose();
        _audio = null;
        _stop.Dispose();
    }
}