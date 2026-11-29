using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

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
    public string BaseUrl => $"http://{LocalAddress()}:{Port}";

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
        _listener = null;
        _accept = null;
    }

    public void UpdateFrame(string displayId, byte[] jpeg)
    {
        if (jpeg.Length > 0) _frames[displayId] = jpeg;
    }

    public string DisplayUrl(string displayId) => $"{BaseUrl}/display/{Uri.EscapeDataString(displayId)}.mjpeg";
    /// <summary>
    /// A browser page for one stream. It draws completed JPEG frames instead of holding a
    /// multipart connection open, so a TV or browser shows no endless "transferring data" status,
    /// and it letterboxes the whole programmed picture instead of clipping the edges.
    /// </summary>
    public string PlayerUrl(string id) => $"{BaseUrl}/player/{Uri.EscapeDataString(id)}";
    /// <summary>A single still of one stream, for the player page.</summary>
    public string FrameUrl(string id) => $"{BaseUrl}/frame/{Uri.EscapeDataString(id)}.jpg";
    /// <summary>The programme audio for one display or channel, as a continuous WAV stream.</summary>
    public string AudioUrl(string id) => $"{BaseUrl}/audio/{Uri.EscapeDataString(id)}.wav";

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
                    await WriteResponse(stream, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(PlayerPage(playerId))).ConfigureAwait(false);
                    return;
                }
                if (path.StartsWith("/frame/", StringComparison.OrdinalIgnoreCase))
                {
                    var raw = path["/frame/".Length..];
                    var frameId = Uri.UnescapeDataString(raw.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? raw[..^4] : raw);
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
    string PlayerPage(string id)
    {
        var title = System.Net.WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(id) ? "Programme" : id);
        return PlayerTemplate
            .Replace("__ID__", JsonSerializer.Serialize(id))
            .Replace("__TITLE__", title)
            .Replace("__MJPEG__", System.Net.WebUtility.HtmlEncode(DisplayUrl(id)))
            .Replace("__AUDIO__", JsonSerializer.Serialize(AudioUrl(id)));
    }

    const string PlayerTemplate = """
        <!doctype html><html lang="en"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>ScorePlus — __TITLE__</title><style>
        *{box-sizing:border-box}html,body{margin:0;height:100%;background:#000;overflow:hidden}
        #stage{position:fixed;inset:0;display:flex;align-items:center;justify-content:center;background:#000}
        #shot{width:100%;height:100%;object-fit:contain;display:block;background:#000}
        #note{position:fixed;inset:0;display:none;align-items:center;justify-content:center;color:#8c9bad;font:600 15px/1.5 'Segoe UI',Arial,sans-serif;text-align:center;padding:24px}
        #badge{position:fixed;top:12px;right:14px;padding:4px 9px;border-radius:4px;background:#2a1214;color:#ff9b9b;font:700 10px/1.4 'Segoe UI',Arial,sans-serif;letter-spacing:.08em}
        #badge.on{background:#123c33;color:#8debcb}
        #sound{position:fixed;top:12px;left:14px;padding:5px 10px;border-radius:4px;border:1px solid #2e3b4a;background:#111821;color:#d2e1ee;font:600 10px/1.4 'Segoe UI',Arial,sans-serif;cursor:pointer}
        #sound:hover{border-color:#38d7a3}
        </style></head><body>
        <div id="stage"><img id="shot" alt="ScorePlus programme stream"></div>
        <div id="note">Waiting for the programme picture.<br><span style="font-size:11px;opacity:.75">Start the stream in ScorePlus and give it a moment.</span></div>
        <div id="badge">CONNECTING</div>
        <button id="sound" type="button">Sound on</button>
        <audio id="audio" preload="none"></audio>
        <script>(function(){
          var id=__ID__;
          var shot=document.getElementById('shot'),note=document.getElementById('note'),badge=document.getElementById('badge');
          var holding='',fails=0;
          function tick(){
            fetch('/frame/'+encodeURIComponent(id)+'.jpg?t='+Date.now(),{cache:'no-store'})
              .then(function(r){if(!r.ok)throw new Error('frame');return r.blob();})
              .then(function(blob){
                var next=URL.createObjectURL(blob);
                shot.onload=function(){
                  if(holding)URL.revokeObjectURL(holding);
                  holding=next;note.style.display='none';badge.textContent='LIVE · '+(id||'programme');badge.className='on';
                };
                shot.src=next;fails=0;
              })
              .catch(function(){
                if(++fails===8){badge.textContent='WAITING';badge.className='';note.style.display='flex';}
              })
              .then(function(){setTimeout(tick,120);});
          }
          var audio=document.getElementById('audio'),sound=document.getElementById('sound');
          sound.addEventListener('click',function(){
            if(audio.paused){audio.src=__AUDIO__;audio.play().then(function(){sound.textContent='Sound off';}).catch(function(){});}
            else{audio.pause();sound.textContent='Sound on';}
          });
          document.addEventListener('keydown',function(e){
            if(e.key==='f'||e.key==='F'){
              if(document.fullscreenElement)document.exitFullscreen();
              else if(document.documentElement.requestFullscreen)document.documentElement.requestFullscreen();
            }
          });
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
        <p class="muted">Open a stream in any browser or TV. Press F for fullscreen · arrow-free viewing · sound is a button.</p>
        __ROWS__
        <footer>__BASE__ · also serves /display/{id}.mjpeg and /audio/{id}.wav for VLC, OBS and hardware decoders.</footer>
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