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
    CancellationTokenSource _stop = new();
    TcpListener? _listener;
    Task? _accept;
    SystemAudioTap? _audio;

    public int Port { get; private set; }
    public bool IsRunning => _listener is not null;
    public string? Error { get; private set; }
    public Func<IReadOnlyList<ChannelHealth>>? HealthProvider { get; set; }
    public Func<string, byte[]?>? FrameProvider { get; set; }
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

    public bool Start(int port)
    {
        if (IsRunning) return true;
        try
        {
            if (_stop.IsCancellationRequested) _stop = new CancellationTokenSource();
            Port = Math.Clamp(port, 1024, 65535);
            _listener = new TcpListener(IPAddress.Any, Port);
            _listener.Start();
            Error = null;
            _accept = Task.Run(AcceptLoopAsync);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or InvalidOperationException or ArgumentOutOfRangeException)
        {
            Error = $"Stream port {port} could not open: {ex.Message}";
            _listener = null;
            return false;
        }
    }

    public void Stop()
    {
        try { _stop.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _frames.Clear();
        _viewers.Clear();
        _frameRequests.Clear();
        _listener = null;
        _accept = null;
    }

    public void UpdateFrame(string displayId, byte[] jpeg)
    {
        if (jpeg.Length > 0) _frames[displayId] = jpeg;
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
        var text = BroadcastSettings.NormalizeAddress(advertised);
        if (text.Length == 0) return $"{LocalAddress()}:{Port}";
        if (text.Contains("::", StringComparison.Ordinal)) return $"[{text.Trim('[', ']')}]:{Port}";
        var colon = text.LastIndexOf(':');
        if (colon > 0 && int.TryParse(text[(colon + 1)..], out _)) return text;
        return $"{text}:{Port}";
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
                while (!string.IsNullOrWhiteSpace(await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false))) { }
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
                if (path.StartsWith("/frame/", StringComparison.OrdinalIgnoreCase))
                {
                    var raw = path["/frame/".Length..];
                    var frameId = Uri.UnescapeDataString(raw.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? raw[..^4] : raw);
                    _frameRequests[frameId] = DateTime.UtcNow;
                    var frame = FrameProvider?.Invoke(frameId);
                    if (frame is null) _frames.TryGetValue(frameId, out frame);
                    if (frame is not { Length: > 0 })
                    {
                        await WriteResponse(stream, "text/plain; charset=utf-8",
                            Encoding.UTF8.GetBytes($"No frame for {frameId}."), "404 Not Found").ConfigureAwait(false);
                        return;
                    }
                    await WriteResponse(stream, "image/jpeg", frame).ConfigureAwait(false);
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
                await StreamMjpeg(stream, Uri.UnescapeDataString(id)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // A viewer closing a TV or browser is normal; it must not stop the headend.
            }
        }
    }

    async Task StreamMjpeg(NetworkStream stream, string displayId)
    {
        _viewers.AddOrUpdate(displayId, 1, (_, count) => count + 1);
        try
        {
            var header = "HTTP/1.1 200 OK\r\nContent-Type: multipart/x-mixed-replace; boundary=scoreplus\r\n"
                + "Cache-Control: no-store, no-cache\r\nConnection: close\r\n\r\n";
            var headerBytes = Encoding.ASCII.GetBytes(header);
            await stream.WriteAsync(headerBytes, _stop.Token).ConfigureAwait(false);
            while (!_stop.IsCancellationRequested)
            {
                var frame = FrameProvider?.Invoke(displayId);
                if (frame is null) _frames.TryGetValue(displayId, out frame);
                if (frame is { Length: > 0 })
                {
                    var head = Encoding.ASCII.GetBytes($"--scoreplus\r\nContent-Type: image/jpeg\r\nContent-Length: {frame.Length}\r\n\r\n");
                    await stream.WriteAsync(head, _stop.Token).ConfigureAwait(false);
                    await stream.WriteAsync(frame, _stop.Token).ConfigureAwait(false);
                    await stream.WriteAsync("\r\n"u8.ToArray(), _stop.Token).ConfigureAwait(false);
                }
                await Task.Delay(120, _stop.Token).ConfigureAwait(false);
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
        #stage{position:fixed;inset:0;display:flex;align-items:center;justify-content:center;background:#05070a}
        #shot{width:100%;height:100%;object-fit:contain;display:block;opacity:0;transition:opacity .25s ease}
        #shot.ready{opacity:1}
        #wait{position:fixed;inset:0;display:flex;flex-direction:column;gap:12px;align-items:center;justify-content:center;color:#7f8fa3;font-size:12px;letter-spacing:.06em;pointer-events:none;transition:opacity .3s ease}
        #wait.gone{opacity:0}
        .spin{width:26px;height:26px;border-radius:50%;border:2px solid #1d2836;border-top-color:#38d7a3;animation:spin 1s linear infinite}
        @keyframes spin{to{transform:rotate(360deg)}}
        </style></head><body>
        <div id="stage"><img id="shot" alt="Programme picture"></div>
        <div id="wait"><div class="spin"></div><span>CONNECTING TO THE PROGRAMME</span></div>
        <audio id="audio" preload="auto"></audio>
        <script>(function(){
          var id=__ID__, audioUrl=__AUDIO__;
          var shot=document.getElementById('shot'),wait=document.getElementById('wait');
          var audio=document.getElementById('audio');
          var holding='',fails=0;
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
          function tick(){
            fetch('/frame/'+encodeURIComponent(id)+'.jpg?t='+Date.now(),{cache:'no-store'})
              .then(function(r){if(!r.ok)throw new Error('frame');return r.blob();})
              .then(function(blob){
                var next=URL.createObjectURL(blob);
                var picture=new Image();
                picture.onload=function(){
                  if(holding)URL.revokeObjectURL(holding);
                  holding=next;
                  shot.src=next;shot.classList.add('ready');
                  wait.classList.add('gone');
                  fails=0;
                };
                picture.onerror=function(){URL.revokeObjectURL(next);};
                picture.src=next;
              })
              .catch(function(){
                if(++fails===10){wait.classList.remove('gone');shot.classList.remove('ready');}
              })
              .then(function(){setTimeout(tick,120);});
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

    static async Task WriteResponse(NetworkStream stream, string contentType, byte[] body, string status = "200 OK")
    {
        var header = $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\n"
            + "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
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