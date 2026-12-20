using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// A phone-sized remote console, served straight from the app over the local network. It uses a
/// plain TCP listener rather than <c>HttpListener</c> because a wildcard HttpListener prefix needs an
/// administrator URL reservation; a socket needs nothing, so the feature works out of the box.
/// Every action runs on the UI thread through the same control-panel code the on-screen buttons use.
/// </summary>
public sealed class RemoteControlServer : IDisposable
{
    const int MaxRequestBytes = 32 * 1024;
    // Touchline notes, drawings, playbooks and sync batches are larger than console actions.
    const int MaxTouchlineRequestBytes = 4 * 1024 * 1024;
    static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(12);

    readonly GameEngine _engine;
    readonly IControlPanelHost _host;
    readonly Func<string, bool> _execute;
    readonly Dispatcher _dispatcher;
    readonly int _port;
    readonly byte[] _passwordHash;
    readonly Dictionary<string, DateTimeOffset> _sessions = new(StringComparer.Ordinal);
    readonly Dictionary<string, (int Failures, DateTimeOffset First)> _attempts = new(StringComparer.Ordinal);
    readonly object _gate = new();
    TcpListener? _listener;
    CancellationTokenSource? _cancel;

    /// <summary>Raised with a human message when the server starts, stops or cannot bind.</summary>
    public event Action<string>? Status;

    public RemoteControlServer(GameEngine engine, IControlPanelHost host, Func<string, bool> execute, Dispatcher dispatcher, int port, string password)
    {
        _engine = engine;
        _host = host;
        _execute = execute;
        _dispatcher = dispatcher;
        _port = port;
        _passwordHash = Hash(password ?? string.Empty);
    }

    public bool Running => _listener is not null;

    /// <summary>
    /// What <c>/watch</c> draws: the layout and state going out on the program display right now.
    /// Set by the main window, because the server only knows the control panel — the program
    /// selection belongs to the studio.
    /// </summary>
    public static Func<(ScorebugLayout Layout, GameState State)?>? WatchSource { get; set; }

    /// <summary>
    /// The program graphic as a PNG, rendered by the app's own scorebug view. <c>/watch</c> used to
    /// rebuild the layout in HTML, which lost the real fonts, the palette colors and the made
    /// icons; a picture of the actual graphic cannot drift from what the audience sees.
    /// The number is a version the page watches so it only downloads a frame that changed.
    /// </summary>
    public static Func<string?, int, (byte[] Png, long Version)?>? WatchImage { get; set; }

    /// <summary>A specific multiview layout rendered by the app, so a browser program tile shows
    /// the chosen layout even when it is not the one on air.</summary>
    public static Func<string?, string?, int, (byte[] Png, long Version)?>? WatchLayoutImage { get; set; }

    /// <summary>True while the operator has locked the desk; every remote edit is refused until it clears.</summary>
    public static Func<bool>? LockState { get; set; }

    /// <summary>The browser camera wall's current state, selected camera and replay metadata.</summary>
    public static Func<string, string?>? CameraWallState { get; set; }

    /// <summary>A JPEG frame for the browser wall: live by default, or the selected replay when asked.</summary>
    public static Func<string, int, bool, byte[]?>? CameraWallFrame { get; set; }

    /// <summary>Browser commands for the camera walls: select, seek, step, play, pause and labels.</summary>
    public static Func<string, Dictionary<string, string>, bool>? CameraWallAction { get; set; }

    /// <summary>
    /// The wall board page. It shows one picture of the program graphic and swaps that picture when
    /// the version changes, so nothing is rebuilt in the browser and no font or color can be lost.
    /// </summary>
    const string WatchPage = """
        <!doctype html><html lang="en"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>ScorePlus — Program</title><style>
        html,body{margin:0;height:100%;background:#000;overflow:hidden}
        #shot{position:absolute;inset:0;width:100%;height:100%;object-fit:contain;display:none;image-rendering:auto}
        #wait{position:absolute;inset:0;display:flex;align-items:center;justify-content:center;color:#7C8A9C;font:600 14px/1.4 'Segoe UI',Arial,sans-serif;text-align:center;padding:24px}
        </style></head><body>
        <img id="shot" alt="ScorePlus program graphic">
        <div id="wait">Nothing is on the program output yet. Press Update Output in ScorePlus.</div>
        <script>(function(){
          var shot=document.getElementById('shot'),wait=document.getElementById('wait'),now='';
          // ?display=1 is the first display, ?display=Program matches a name, and no key follows
          // the desktop window's current display.
          var display=new URLSearchParams(location.search).get('display')||'';
          function url(path,version){
            var query=new URLSearchParams();
            if(display)query.set('display',display);
            if(version)query.set('v',version);
            var suffix=query.toString();
            return suffix?path+'?'+suffix:path;
          }
          var holding='';
          function tick(){
            fetch(url('/api/watch/version'),{cache:'no-store'}).then(function(r){return r.ok?r.json():null;})
              .then(function(v){
                if(!v||!v.version)return;
                var next=String(v.version);
                if(next===now)return;
                now=next;
                // Fetch the picture as a blob instead of pointing an <img> at it. The request
                // completes every time, so a TV or browser never sits in the permanent
                // "transferring data" corner that a reloading image leaves behind.
                return fetch(url('/watch.png',next),{cache:'no-store'})
                  .then(function(r){return r.ok?r.blob():null;})
                  .then(function(blob){
                    if(!blob)return;
                    var src=URL.createObjectURL(blob);
                    shot.onload=function(){if(holding)URL.revokeObjectURL(holding);holding=src;shot.style.display='block';wait.style.display='none';};
                    shot.src=src;
                  });
              }).catch(function(){})
              .then(function(){setTimeout(tick,1000);});
          }
          tick();
        })();</script></body></html>
        """;

    /// <summary>The addresses an operator can type on a phone on the same network.</summary>
    public static IReadOnlyList<string> Urls(int port)
    {
        var urls = new List<string> { $"http://localhost:{port}" };
        try
        {
            foreach (var address in Dns.GetHostAddresses(Dns.GetHostName()))
                if (address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
                    urls.Add($"http://{address}:{port}");
        }
        catch { /* No network adapter is not an error: localhost still works. */ }
        return urls;
    }

    public void Start()
    {
        if (_listener is not null) return;
        try
        {
            _listener = new TcpListener(IPAddress.Any, _port);
            _listener.Start();
            _cancel = new CancellationTokenSource();
            var token = _cancel.Token;
            _ = Task.Run(() => AcceptLoop(token), token);
            Status?.Invoke($"REMOTE ON · {Urls(_port).LastOrDefault()} · password required · /watch is the program feed");
        }
        catch (Exception ex)
        {
            _listener = null;
            Status?.Invoke($"REMOTE OFF · {ex.Message}");
        }
    }

    public void Stop()
    {
        try { _cancel?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        _cancel?.Dispose();
        _cancel = null;
        lock (_gate) _sessions.Clear();
        Status?.Invoke("REMOTE OFF");
    }

    public void Dispose() => Stop();

    async Task AcceptLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(token); }
            catch { break; }
            _ = Task.Run(() => Serve(client, token), token);
        }
    }

    async Task Serve(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 10000;
                using var stream = client.GetStream();
                var request = await ReadRequest(stream, token);
                if (request is null) return;
                await Handle(stream, request, token);
            }
            catch { /* A dropped phone connection is normal; nothing to report. */ }
        }
    }

    sealed record RemoteRequest(string Method, string Path, Dictionary<string, string> Headers, string Body, string Query);

    static async Task<RemoteRequest?> ReadRequest(NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[8192];
        var head = new List<byte>();
        string text = string.Empty;
        int headerEnd = -1;
        while (head.Count < MaxRequestBytes)
        {
            var read = await stream.ReadAsync(buffer, token);
            if (read <= 0) return null;
            for (var index = 0; index < read; index++) head.Add(buffer[index]);
            text = Encoding.UTF8.GetString(head.ToArray());
            headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (headerEnd >= 0) break;
        }
        if (headerEnd < 0) return null;
        var lines = text[..headerEnd].Split("\r\n");
        var startLine = lines[0].Split(' ');
        if (startLine.Length < 2) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }
        var rawPath = startLine[1];
        var query = string.Empty;
        var q = rawPath.IndexOf('?');
        if (q >= 0) { query = rawPath[(q + 1)..]; rawPath = rawPath[..q]; }
        var limit = rawPath.StartsWith("/api/touchline", StringComparison.OrdinalIgnoreCase) ? MaxTouchlineRequestBytes : MaxRequestBytes;
        var length = headers.TryGetValue("Content-Length", out var sizeText) && int.TryParse(sizeText, out var size)
            ? Math.Clamp(size, 0, limit) : 0;
        var already = head.ToArray();
        var bodyStart = Encoding.UTF8.GetByteCount(text[..(headerEnd + 4)]);
        var body = new byte[length];
        var copied = bodyStart < already.Length ? Math.Min(length, already.Length - bodyStart) : 0;
        if (copied > 0) Buffer.BlockCopy(already, bodyStart, body, 0, copied);
        var totalRead = copied;
        while (totalRead < length)
        {
            var read = await stream.ReadAsync(body.AsMemory(totalRead, length - totalRead), token);
            if (read <= 0) break;
            totalRead += read;
        }
        var bodyText = totalRead > 0 ? Encoding.UTF8.GetString(body, 0, totalRead) : string.Empty;
        return new RemoteRequest(startLine[0].ToUpperInvariant(), rawPath, headers, bodyText, query);
    }

    /// <summary>
    /// The phone's Media and Roster tabs read through these, so the server never keeps a copy of the
    /// library: the phone always shows what the desktop shows.
    /// </summary>
    public static Func<string>? MediaJson { get; set; }
    public static Func<string, string, bool>? MediaAction { get; set; }
    public static Func<string>? RosterJson { get; set; }
    public static Func<string, string, string, string, string, bool>? RosterAction { get; set; }

    /// <summary>The phone's flag card: raise or clear a penalty, and pick what it was for and who.</summary>
    public static Func<string, string, string, bool>? PenaltyAction { get; set; }

    /// <summary>Set by the console: false refuses score and clock actions for a graphics or cues profile.</summary>
    public static Func<string, bool>? ActionAllowed { get; set; }

    /// <summary>
    /// The operator's keybinds, as JSON, so the phone console's keyboard sends the same actions as
    /// the desktop desk. Set by the main window; the list is rebuilt on every request so a keybind
    /// edited in Preferences reaches the phone without reopening the page.
    /// </summary>
    public static Func<string>? KeybindJson { get; set; }

    /// <summary>
    /// Set by the main window: restarts the remote from the saved preferences. A running server
    /// holds the password hash it was created with, so changing the password while it serves used
    /// to leave phones signing in with the old one until ScorePlus was restarted.
    /// </summary>
    public static Action? RestartRequested { get; set; }

    /// <summary>The run of show as the phone's cue strip reads it, and the actions its buttons send.</summary>
    public static Func<string>? CueState { get; set; }
    public static Func<string, bool>? CueAction { get; set; }

    async Task Handle(NetworkStream stream, RemoteRequest request, CancellationToken token)
    {
        var ip = "remote";
        var authorized = IsAuthorized(request);
        if (request.Path == "/" && request.Method == "GET")
        {
            if (!authorized) { await Write(stream, 200, "text/html; charset=utf-8", RemotePage.Login(Html(RemotePage.ProductName), "Enter the remote password set in ScorePlus → Preferences.")); return; }
            await Write(stream, 200, "text/html; charset=utf-8", RemotePage.Panel());
            return;
        }
        if (request.Path == "/logo.png" && request.Method == "GET")
        {
            // The brand mark is the only asset the remote page needs; it is public like the sign-in page.
            var logo = LogoBytes.Value;
            if (logo is null) { await Write(stream, 404, "text/plain; charset=utf-8", "No logo."); return; }
            await WriteBytes(stream, 200, "image/png", logo);
            return;
        }
        if (request.Path == "/watch" && request.Method == "GET")
        {
            // The program feed: a page any phone, tablet or spare screen on the same network can
            // open. Read-only and public, because it is exactly what the audience is already
            // seeing; there is nothing here to control.
            await Write(stream, 200, "text/html; charset=utf-8", WatchPage);
            return;
        }
        if (request.Path == "/watch.png" && request.Method == "GET")
        {
            // The picture itself, drawn by the app's own scorebug view. This is what makes the wall
            // board look like the broadcast: real fonts, real palette colors, real logos.
            var query = Form(request.Query);
            var width = int.TryParse(query.GetValueOrDefault("w"), out var requested) ? Math.Clamp(requested, 160, 3840) : 0;
            var frame = WatchImage?.Invoke(query.GetValueOrDefault("display"), width);
            if (frame is null) { await Write(stream, 404, "text/plain; charset=utf-8", "Nothing is on the program output yet."); return; }
            await WriteBytes(stream, 200, "image/png", frame.Value.Png);
            return;
        }
        if (request.Path == "/api/watch/version" && request.Method == "GET")
        {
            // The page polls this, never the picture: a wall screen only downloads a new frame when
            // the graphic actually changed, and never reloads the page between changes.
            var frame = WatchImage?.Invoke(Form(request.Query).GetValueOrDefault("display"), 0);
            var version = frame is null ? string.Empty : frame.Value.Version.ToString();
            await Write(stream, 200, "application/json; charset=utf-8", $"{{\"version\":\"{version}\"}}");
            return;
        }
        if ((request.Path == "/replay" || request.Path == "/multiview") && request.Method == "GET")
        {
            // These pages show camera pictures and clock history, so they stay behind the same
            // password as the remote console instead of being public like /watch.
            if (!authorized)
            {
                await Write(stream, 200, "text/html; charset=utf-8", RemotePage.Login(Html(RemotePage.ProductName), "Sign in to open the camera wall."));
                return;
            }
            var page = request.Path == "/replay" ? CameraWallPage.ReplayBooth() : CameraWallPage.Multiview();
            await Write(stream, 200, "text/html; charset=utf-8", page);
            return;
        }
        if (request.Path == "/login" && request.Method == "POST")
        {
            var form = Form(request.Body);
            var password = form.GetValueOrDefault("password", string.Empty);
            if (TooManyAttempts(ip)) { await Write(stream, 429, "text/html; charset=utf-8", RemotePage.Login(RemotePage.ProductName, "Too many attempts. Wait half a minute and try again.")); return; }
            if (PasswordMatches(password))
            {
                var session = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
                lock (_gate) _sessions[session] = DateTimeOffset.UtcNow + SessionLifetime;
                await Write(stream, 303, "text/html; charset=utf-8", "", $"sp_session={session}; HttpOnly; Path=/; SameSite=Lax; Max-Age={(int)SessionLifetime.TotalSeconds}");
                return;
            }
            RecordFailure(ip);
            await Write(stream, 200, "text/html; charset=utf-8", RemotePage.Login(RemotePage.ProductName, "That password does not match. Try again."));
            return;
        }
        if (request.Path == "/logout")
        {
            lock (_gate) _sessions.Clear();
            await Write(stream, 303, "text/html; charset=utf-8", "", "sp_session=; HttpOnly; Path=/; SameSite=Lax; Max-Age=0");
            return;
        }
        if (request.Path.StartsWith("/api/touchline", StringComparison.OrdinalIgnoreCase)
            || request.Path.Equals("/touchline", StringComparison.OrdinalIgnoreCase)
            || request.Path.Equals("/touchline-sw.js", StringComparison.OrdinalIgnoreCase)
            || request.Path.StartsWith("/touchline.", StringComparison.OrdinalIgnoreCase)
            || request.Path.StartsWith("/share/", StringComparison.OrdinalIgnoreCase))
        {
            var range = request.Headers.TryGetValue("Range", out var requestedRange) ? requestedRange : null;
            if (await TouchlineRemote.HandleAsync(stream, request.Method, request.Path, request.Query, request.Body,
                range, authorized, LockState?.Invoke() == true, _engine)) return;
        }
        if (!authorized) { await Write(stream, 401, "text/plain; charset=utf-8", "Sign in first."); return; }

        if (request.Method == "POST" && LockState?.Invoke() == true)
        {
            await Write(stream, 423, "application/json; charset=utf-8",
                JsonSerializer.Serialize(new { ok = false, locked = true, message = "ScorePlus is locked on the desktop. Ask the operator to unlock it." }));
            return;
        }

        if (request.Path == "/api/state" && request.Method == "GET")
        {
            await Write(stream, 200, "application/json; charset=utf-8", Snapshot());
            return;
        }
        if (request.Path == "/api/keybinds" && request.Method == "GET")
        {
            await Write(stream, 200, "application/json; charset=utf-8", KeybindJson?.Invoke() ?? "[]");
            return;
        }
        if (request.Path == "/api/camera-wall" && request.Method == "GET")
        {
            var mode = Form(request.Query).GetValueOrDefault("mode", "replay");
            var state = _dispatcher.Invoke(() => CameraWallState?.Invoke(mode)) ?? "{}";
            await Write(stream, 200, "application/json; charset=utf-8", state);
            return;
        }
        if (request.Path == "/api/camera-wall/frame" && request.Method == "GET")
        {
            var query = Form(request.Query);
            var mode = query.GetValueOrDefault("mode", "replay");
            if (!int.TryParse(query.GetValueOrDefault("camera", "-1"), out var camera)) camera = -1;
            var replay = string.Equals(query.GetValueOrDefault("replay", ""), "1", StringComparison.Ordinal);
            var picture = _dispatcher.Invoke(() => CameraWallFrame?.Invoke(mode, camera, replay));
            if (picture is null || picture.Length == 0)
            {
                await Write(stream, 404, "text/plain; charset=utf-8", "No camera picture yet.");
                return;
            }
            await WriteBytes(stream, 200, "image/jpeg", picture);
            return;
        }
        if (request.Path == "/api/camera-wall/layout" && request.Method == "GET")
        {
            var query = Form(request.Query);
            var width = int.TryParse(query.GetValueOrDefault("w"), out var requested) ? Math.Clamp(requested, 160, 3840) : 0;
            var frame = _dispatcher.Invoke(() => WatchLayoutImage?.Invoke(
                query.GetValueOrDefault("display"), query.GetValueOrDefault("layout"), width));
            if (frame is null || frame.Value.Png.Length == 0)
            {
                await Write(stream, 404, "text/plain; charset=utf-8", "No layout picture yet.");
                return;
            }
            await WriteBytes(stream, 200, "image/png", frame.Value.Png);
            return;
        }
        if (request.Path == "/api/camera-wall/action" && request.Method == "POST")
        {
            var form = Form(request.Body);
            var mode = form.GetValueOrDefault("mode", "replay");
            var ok = _dispatcher.Invoke(() => CameraWallAction?.Invoke(mode, form) ?? false);
            await Write(stream, ok ? 200 : 400, "application/json; charset=utf-8", JsonSerializer.Serialize(new { ok }));
            return;
        }
        if (request.Path == "/api/annotations/current" && request.Method == "GET")
        {
            var query = Form(request.Query);
            int? frame = int.TryParse(query.GetValueOrDefault("frame", string.Empty), out var requestedFrame)
                ? Math.Max(0, requestedFrame) : null;
            await Write(stream, 200, "application/json; charset=utf-8", AnnotationRemote.BuildCurrentJson(frame));
            return;
        }
        if (request.Path == "/api/annotations/clip" && request.Method == "GET")
        {
            await Write(stream, 200, "application/json; charset=utf-8", AnnotationRemote.BuildClipJson());
            return;
        }
        if (request.Path == "/api/annotations/frame" && request.Method == "GET")
        {
            var picture = AnnotationRemote.FrameJpeg;
            if (picture is null || picture.Length == 0)
            {
                await Write(stream, 404, "text/plain; charset=utf-8", "No annotated frame yet.");
                return;
            }
            var contentType = picture.Length >= 2 && picture[0] == 0xFF && picture[1] == 0xD8 ? "image/jpeg" : "image/png";
            await WriteBytes(stream, 200, contentType, picture);
            return;
        }
        if (request.Path == "/api/annotations/video" && request.Method == "GET")
        {
            var clip = AnnotationRemote.ClipFile;
            if (clip is null)
            {
                await Write(stream, 404, "text/plain; charset=utf-8", "No annotated clip yet.");
                return;
            }
            await WriteFile(stream, clip, request.Headers.TryGetValue("Range", out var range) ? range : null);
            return;
        }
        if (request.Path == "/api/plays" && request.Method == "GET")
        {
            var hub = ReviewHub.Current;
            if (hub is null)
            {
                await Write(stream, 200, "application/json; charset=utf-8", "{\"gameId\":\"\",\"plays\":[]}");
                return;
            }
            var document = hub.Snapshot();
            var payload = new
            {
                gameId = string.IsNullOrWhiteSpace(document.GameId) ? hub.GameId : document.GameId,
                plays = document.Plays
            };
            await Write(stream, 200, "application/json; charset=utf-8", JsonSerializer.Serialize(payload));
            return;
        }
        if (request.Path == "/api/plays/log" && request.Method == "POST")
        {
            var hub = ReviewHub.Current;
            if (hub is null)
            {
                await Write(stream, 503, "application/json; charset=utf-8",
                    JsonSerializer.Serialize(new { ok = false, message = "The play log is not open on the desktop yet." }));
                return;
            }
            if (!TryParseJsonObject(request.Body, out var body))
            {
                await Write(stream, 400, "application/json; charset=utf-8",
                    JsonSerializer.Serialize(new { ok = false, message = "Send the play as a JSON object." }));
                return;
            }
            var play = hub.LogCurrent();
            ApplyPlayFields(body, play);
            var saved = hub.UpdatePlay(play) ?? play;
            await Write(stream, 200, "application/json; charset=utf-8", JsonSerializer.Serialize(saved));
            return;
        }
        if (request.Path == "/api/plays/update" && request.Method == "POST")
        {
            var hub = ReviewHub.Current;
            if (hub is null)
            {
                await Write(stream, 503, "application/json; charset=utf-8",
                    JsonSerializer.Serialize(new { ok = false, message = "The play log is not open on the desktop yet." }));
                return;
            }
            if (!TryParseJsonObject(request.Body, out var body))
            {
                await Write(stream, 400, "application/json; charset=utf-8",
                    JsonSerializer.Serialize(new { ok = false, message = "Send the play as a JSON object." }));
                return;
            }
            var id = JsonText(body, "id");
            var existing = string.IsNullOrWhiteSpace(id) ? null : hub.Snapshot().FindPlay(id);
            if (existing is null)
            {
                await Write(stream, 404, "application/json; charset=utf-8",
                    JsonSerializer.Serialize(new { ok = false, message = "That play is no longer in the log." }));
                return;
            }
            var play = existing.Copy();
            ApplyPlayFields(body, play);
            var saved = hub.UpdatePlay(play) ?? play;
            await Write(stream, 200, "application/json; charset=utf-8", JsonSerializer.Serialize(saved));
            return;
        }
        if ((request.Path == "/api/plays/delete" && request.Method == "POST")
            || (request.Path == "/api/plays/delete" && request.Method == "DELETE"))
        {
            var hub = ReviewHub.Current;
            if (hub is null)
            {
                await Write(stream, 503, "application/json; charset=utf-8",
                    JsonSerializer.Serialize(new { ok = false, message = "The play log is not open on the desktop yet." }));
                return;
            }
            string id;
            if (TryParseJsonObject(request.Body, out var body)) id = JsonText(body, "id");
            else id = Form(request.Body).GetValueOrDefault("id", string.Empty);
            var ok = !string.IsNullOrWhiteSpace(id) && hub.DeletePlay(id);
            await Write(stream, ok ? 200 : 404, "application/json; charset=utf-8",
                JsonSerializer.Serialize(new { ok, message = ok ? string.Empty : "That play is no longer in the log." }));
            return;
        }
        if (request.Path == "/api/action" && request.Method == "POST")
        {
            var form = Form(request.Body);
            var result = Execute(form);
            await Write(stream, result.Ok ? 200 : 400, "application/json; charset=utf-8", JsonSerializer.Serialize(new { ok = result.Ok, message = result.Message }));
            return;
        }
        if (request.Path == "/api/media" && request.Method == "GET")
        {
            await Write(stream, 200, "application/json; charset=utf-8", _dispatcher.Invoke(() => MediaJson?.Invoke()) ?? "{}");
            return;
        }
        if (request.Path == "/api/rosters" && request.Method == "GET")
        {
            await Write(stream, 200, "application/json; charset=utf-8", _dispatcher.Invoke(() => RosterJson?.Invoke()) ?? "{}");
            return;
        }
        if (request.Path == "/api/media/action" && request.Method == "POST")
        {
            var form = Form(request.Body);
            var ok = _dispatcher.Invoke(() => MediaAction?.Invoke(form.GetValueOrDefault("a", string.Empty), form.GetValueOrDefault("id", string.Empty)) ?? false);
            var message = ok ? string.Empty : "That media button is not available.";
            await Write(stream, ok ? 200 : 400, "application/json; charset=utf-8", JsonSerializer.Serialize(new { ok, message }));
            return;
        }
        if (request.Path == "/api/penalty/action" && request.Method == "POST")
        {
            var form = Form(request.Body);
            var ok = _dispatcher.Invoke(() => PenaltyAction?.Invoke(form.GetValueOrDefault("a", string.Empty), form.GetValueOrDefault("type", string.Empty), form.GetValueOrDefault("side", "home")) ?? false);
            await Write(stream, ok ? 200 : 400, "application/json; charset=utf-8", JsonSerializer.Serialize(new { ok }));
            return;
        }
        if (request.Path == "/api/roster/action" && request.Method == "POST")
        {
            var form = Form(request.Body);
            var ok = _dispatcher.Invoke(() => RosterAction?.Invoke(
                form.GetValueOrDefault("a", string.Empty),
                form.GetValueOrDefault("side", "home"),
                form.GetValueOrDefault("id", string.Empty),
                form.GetValueOrDefault("stat", string.Empty),
                form.GetValueOrDefault("value", string.Empty)) ?? false);
            var message = ok ? string.Empty : "That roster button is not available.";
            await Write(stream, ok ? 200 : 400, "application/json; charset=utf-8", JsonSerializer.Serialize(new { ok, message }));
            return;
        }
        await Write(stream, 404, "text/plain; charset=utf-8", "Not found.");
    }

    /// <summary>Runs one remote action on the UI thread, so the engine and every window stay in step.</summary>
    (bool Ok, string Message) Execute(Dictionary<string, string> form)
    {
        var action = form.GetValueOrDefault("a", string.Empty).Trim();
        if (action.Length == 0) return (false, "No action.");
        if (ActionAllowed?.Invoke(action) == false)
            return (false, "This operator profile cannot change the score. Ask the scorekeeper.");
        try
        {
            return _dispatcher.Invoke(() =>
            {
                var side = string.Equals(form.GetValueOrDefault("side"), "home", StringComparison.OrdinalIgnoreCase);
                int Number(string key, int fallback) => int.TryParse(form.GetValueOrDefault(key, string.Empty), out var parsed) ? parsed : fallback;
                switch (action)
                {
                    case "score.set": _engine.SetScore(side, Number("value", 0)); return (true, string.Empty);
                    case "clock.set": _engine.SetClock(Number("value", _engine.State.ClockSeconds)); return (true, string.Empty);
                    // Typed-over clocks from the phone, which used to need a desktop dialog.
                    case "playclock.set": _engine.SetPlayClock(Number("value", _engine.State.PlayClockSeconds)); return (true, string.Empty);
                    case "shotclock.set": _engine.SetShotClock(Number("value", _engine.State.ShotClockSeconds)); return (true, string.Empty);
                    case "timeoutclock.set": _engine.SetTimeoutClock(Number("value", _engine.State.TimeoutClockSeconds)); return (true, string.Empty);
                    case "panel.new": _host.OpenNewPanel(); return (true, string.Empty);
                    case "period.set": _engine.SetPeriod(Number("value", _engine.State.Period)); return (true, string.Empty);
                    case "sport.set": _engine.SetSportValue(form.GetValueOrDefault("control", string.Empty), Number("value", 0)); return (true, string.Empty);
                    case "football.down.set": _engine.SetDown(Number("value", 1)); return (true, string.Empty);
                    // The remote's down card steps without a confirmation dialog: the operator is
                    // not looking at the console, so a modal question would sit unseen.
                    case "football.down.plus": _engine.AdvanceDown(); return (true, string.Empty);
                    case "football.down.minus": _engine.PreviousDown(); return (true, string.Empty);
                    case "football.distance.set": _engine.SetFootballDistance(Number("value", _engine.State.YardsToGo)); return (true, string.Empty);
                    // The down line's own overrides, so a phone can say Goal, Inches, PAT or 2 PT
                    // without typing a number the graphic would print as yards.
                    case "football.distance.normal": _engine.SetFootballDownMode(FootballDownMode.Normal); return (true, string.Empty);
                    case "football.distance.inches": _engine.SetFootballDownMode(FootballDownMode.Inches); return (true, string.Empty);
                    case "football.distance.goal": _engine.SetFootballDownMode(FootballDownMode.Goal); return (true, string.Empty);
                    case "football.distance.pat": _engine.SetFootballDownMode(FootballDownMode.Pat); return (true, string.Empty);
                    case "football.distance.twopt": _engine.SetFootballDownMode(FootballDownMode.TwoPoint); return (true, string.Empty);
                    case "football.distance.none": _engine.SetFootballDownMode(FootballDownMode.None); return (true, string.Empty);
                    case "football.ball.set": _engine.SetFootballDistance(_engine.State.YardsToGo, Number("value", _engine.State.YardsToGoal)); return (true, string.Empty);
                    case "stat.adjust": _engine.AdjustStat(form.GetValueOrDefault("id", string.Empty), Number("value", 0)); return (true, string.Empty);
                    case "team.name":
                        var name = form.GetValueOrDefault("value", string.Empty).Trim();
                        if (name.Length == 0) return (false, "Enter a team name.");
                        if (side) _engine.SetTeams(name, _engine.State.AwayTeam); else _engine.SetTeams(_engine.State.HomeTeam, name);
                        return (true, string.Empty);
                    case "team.abbr":
                    {
                        var abbreviation = form.GetValueOrDefault("value", string.Empty).Trim();
                        if (abbreviation.Length == 0) return (false, "Enter an abbreviation.");
                        var s0 = _engine.State;
                        _engine.SetTeamIdentity(side, side ? s0.HomeTeam : s0.AwayTeam, abbreviation,
                            side ? s0.HomeLogoPath : s0.AwayLogoPath,
                            side ? s0.HomePrimaryColor : s0.AwayPrimaryColor,
                            side ? s0.HomeSecondaryColor : s0.AwaySecondaryColor);
                        return (true, string.Empty);
                    }
                    case "team.color":
                    {
                        var color = form.GetValueOrDefault("value", string.Empty).Trim();
                        if (color.Length == 0) return (false, "Enter a hex color.");
                        if (!color.StartsWith('#')) color = "#" + color;
                        // Both #RRGGBB and #AARRGGBB are accepted; the graphic stores either.
                        if (color.Length is not (7 or 9) || !color[1..].All(Uri.IsHexDigit)) return (false, "Use a color like #38D7A3.");
                        var s0 = _engine.State;
                        _engine.SetTeamIdentity(side, side ? s0.HomeTeam : s0.AwayTeam,
                            side ? s0.HomeAbbreviation : s0.AwayAbbreviation,
                            side ? s0.HomeLogoPath : s0.AwayLogoPath,
                            color,
                            side ? s0.HomeSecondaryColor : s0.AwaySecondaryColor);
                        return (true, string.Empty);
                    }
                    case "stat.add":
                    {
                        var statName = form.GetValueOrDefault("value", string.Empty).Trim();
                        if (statName.Length == 0) return (false, "Enter a stat name.");
                        _engine.AddStat(statName);
                        return (true, string.Empty);
                    }
                    case "stat.remove":
                        _engine.RemoveStat(form.GetValueOrDefault("id", string.Empty));
                        return (true, string.Empty);
                    case var cue when cue.StartsWith("cue.", StringComparison.Ordinal):
                        return CueAction?.Invoke(cue[4..]) == true ? (true, string.Empty) : (false, "The cue list is not available.");
                    case "stat.set":
                        var id = form.GetValueOrDefault("id", string.Empty);
                        _engine.SetStatText(id, form.GetValueOrDefault("value", string.Empty));
                        return (true, string.Empty);
                    case "display.select":
                        if (_host is IRemoteDisplayHost displayHost && !string.IsNullOrWhiteSpace(form.GetValueOrDefault("display")))
                            displayHost.RemoteSelectDisplay(form.GetValueOrDefault("display", string.Empty));
                        return (true, string.Empty);
                    case "layout.next":
                        ShiftRemoteLayout(form.GetValueOrDefault("display", string.Empty), 1);
                        return (true, string.Empty);
                    case "layout.prev":
                        ShiftRemoteLayout(form.GetValueOrDefault("display", string.Empty), -1);
                        return (true, string.Empty);
                    case "output.publish": _host.PublishOutput(); return (true, string.Empty);
                    case "live.on": _host.LiveScoreClock = true; return (true, string.Empty);
                    case "live.off": _host.LiveScoreClock = false; return (true, string.Empty);
                    default:
                        // Everything else goes through the console's own action table, so a remote
                        // button and its keybind can never drift apart.
                        return _execute(action) ? (true, string.Empty) : (false, $"Unknown action '{action}'.");
                }
            });
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>Moves any display's staged layout when the host supports it, or the previewed one otherwise.</summary>
    void ShiftRemoteLayout(string displayId, int delta)
    {
        if (_host is IRemoteDisplayHost displayHost) displayHost.RemoteShiftLayout(displayId, delta);
        else _host.ShiftLayout(delta);
    }

    string Snapshot() => _dispatcher.Invoke(() =>
    {
        var s = _engine.State;
        // Some saved games predate stored sport controls. Fall back to the active sport's control
        // definitions so SPORT VALUES is never an empty card on a fresh or restored game.
        var controls = s.Controls.Count > 0 ? s.Controls : _engine.Sport.Controls.ToList();
        var remote = _host as IRemoteDisplayHost;
        var displays = remote is null
            ? new[] { new { id = "", name = "Current display", layout = _host.LayoutLabel } }
            : remote.RemoteDisplays.Select(display => new { id = display.Id, name = display.Name, layout = remote.RemoteLayoutLabel(display.Id) }).ToArray();
        var displayId = remote?.RemoteDisplayId ?? "";
        var state = new
        {
            ok = true,
            home = new { name = s.HomeTeam, abbr = s.HomeAbbreviation, score = s.HomeScore, timeouts = s.HomeTimeouts, color = Hex(s.HomePrimaryColor) },
            away = new { name = s.AwayTeam, abbr = s.AwayAbbreviation, score = s.AwayScore, timeouts = s.AwayTimeouts, color = Hex(s.AwayPrimaryColor) },
            clock = GameEngine.FormatClock(s.ClockSeconds),
            clockRunning = s.ClockRunning,
            period = s.Period,
            periodLabel = s.PeriodLabel,
            periods = s.TotalPeriods,
            down = s.Down,
            toGo = s.YardsToGo,
            downMode = s.FootballDownMode.ToString(),
            ballOn = s.YardsToGoal,
            ballHome = s.BallOnHomeSide,
            playClock = s.PlayClockSeconds,
            playRunning = s.PlayClockRunning,
            shotClock = s.ShotClockSeconds,
            shotRunning = s.ShotClockRunning,
            timeoutClock = GameEngine.FormatClock(s.TimeoutClockSeconds),
            timeoutRunning = s.TimeoutClockRunning,
            possession = s.HomePossession ? "home" : "away",
            football = s.SportId == "football",
            hasShotClock = _engine.Sport.HasShotClock,
            sportId = s.SportId,
            sportName = _engine.Sport.Name,
            scoring = s.ScoringOptions,
            controls = controls.Select(c => new
            {
                id = c.Id,
                label = c.Label,
                flag = c.Kind == SportControlKind.Flag,
                value = SportValues.Read(s, c.Id),
                display = SportValues.Display(s, c),
                min = c.Min,
                max = c.Max
            }),
            stats = s.Stats.Select(x => new { id = x.Id, name = string.IsNullOrWhiteSpace(x.Name) ? "Custom value" : x.Name, display = x.Display }),
            penalty = new { active = s.PenaltyActive, type = s.PenaltyType, home = s.PenaltyHome },
            penaltyTypes = GameEngine.PenaltyTypesFor(s.SportId),
            layout = remote is null ? _host.LayoutLabel : remote.RemoteLayoutLabel(displayId),
            displayId,
            displays,
            staged = _host.HasStagedChanges,
            live = _host.LiveScoreClock,
            cue = CueElement(),
            annotations = AnnotationRemote.SummaryElement(),
            locked = LockState?.Invoke() == true
        };
        return JsonSerializer.Serialize(state);
    });

    /// <summary>The cue strip object, cloned so the parsed document is released on every poll.</summary>
    static JsonElement CueElement()
    {
        try
        {
            using var document = JsonDocument.Parse(CueState?.Invoke() ?? "{}");
            return document.RootElement.Clone();
        }
        catch { return JsonDocument.Parse("{}").RootElement.Clone(); }
    }

    /// <summary>#RRGGBB for a browser field and a color swatch: WPF stores #AARRGGBB, CSS does not.</summary>
    static string Hex(string? value)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Length == 0) return string.Empty;
        if (!text.StartsWith('#')) text = "#" + text;
        if (text.Length == 9) return "#" + text[3..];
        return text;
    }

    bool IsAuthorized(RemoteRequest request)
    {
        if (!request.Headers.TryGetValue("Cookie", out var cookie)) return false;
        var token = cookie.Split(';').Select(part => part.Trim()).FirstOrDefault(part => part.StartsWith("sp_session=", StringComparison.Ordinal))?["sp_session=".Length..];
        if (string.IsNullOrWhiteSpace(token)) return false;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(token, out var expiry)) return false;
            if (expiry < DateTimeOffset.UtcNow) { _sessions.Remove(token); return false; }
            return true;
        }
    }

    bool PasswordMatches(string password) =>
        CryptographicOperations.FixedTimeEquals(Hash(password ?? string.Empty), _passwordHash);

    static byte[] Hash(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));

    bool TooManyAttempts(string ip)
    {
        lock (_gate)
        {
            if (!_attempts.TryGetValue(ip, out var entry)) return false;
            if (DateTimeOffset.UtcNow - entry.First > TimeSpan.FromSeconds(30)) { _attempts.Remove(ip); return false; }
            return entry.Failures >= 6;
        }
    }

    void RecordFailure(string ip)
    {
        lock (_gate)
        {
            if (_attempts.TryGetValue(ip, out var entry) && DateTimeOffset.UtcNow - entry.First < TimeSpan.FromSeconds(30))
                _attempts[ip] = (entry.Failures + 1, entry.First);
            else
                _attempts[ip] = (1, DateTimeOffset.UtcNow);
        }
    }

    static bool TryParseJsonObject(string? body, out JsonElement root)
    {
        root = default;
        var text = (body ?? string.Empty).Trim();
        if (text.Length == 0) return false;
        try
        {
            using var parsed = JsonDocument.Parse(text);
            if (parsed.RootElement.ValueKind != JsonValueKind.Object) return false;
            root = parsed.RootElement.Clone();
            return true;
        }
        catch { return false; }
    }

    static bool TryJson(JsonElement body, string name, out JsonElement value)
    {
        foreach (var property in body.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            value = property.Value;
            return true;
        }
        value = default;
        return false;
    }

    static string JsonText(JsonElement body, string name, string fallback = "")
    {
        if (!TryJson(body, name, out var value)) return fallback;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? fallback,
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => fallback
        };
    }

    static int JsonInt(JsonElement body, string name, int fallback)
    {
        if (!TryJson(body, name, out var value)) return fallback;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        return value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed) ? parsed : fallback;
    }

    static double JsonDouble(JsonElement body, string name, double fallback)
    {
        if (!TryJson(body, name, out var value)) return fallback;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        return value.ValueKind == JsonValueKind.String
            && double.TryParse(value.GetString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;
    }

    static bool JsonBool(JsonElement body, string name, bool fallback)
    {
        if (!TryJson(body, name, out var value)) return fallback;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => value.TryGetInt32(out var number) && number != 0,
            JsonValueKind.String => value.GetString()?.Trim().ToLowerInvariant() switch
            {
                "true" or "1" or "yes" or "on" => true,
                "false" or "0" or "no" or "off" => false,
                _ => fallback
            },
            _ => fallback
        };
    }

    static List<string> JsonStrings(JsonElement body, string name)
    {
        if (!TryJson(body, name, out var value)) return [];
        var list = new List<string>();
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                var text = item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString();
                if (!string.IsNullOrWhiteSpace(text)) list.Add(text.Trim());
            }
        }
        else if (value.ValueKind == JsonValueKind.String)
        {
            list.AddRange((value.GetString() ?? "").Split([',', ';', '|'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        return list;
    }

    /// <summary>Copies the editable play fields present in a remote JSON body onto one play record.</summary>
    static void ApplyPlayFields(JsonElement body, PlayRecord play)
    {
        if (TryJson(body, "playType", out var playType))
        {
            if (playType.ValueKind == JsonValueKind.String
                && Enum.TryParse<PlayType>(playType.GetString(), ignoreCase: true, out var parsedType)) play.PlayType = parsedType;
            else if (playType.ValueKind == JsonValueKind.Number && playType.TryGetInt32(out var number)
                && Enum.IsDefined(typeof(PlayType), number)) play.PlayType = (PlayType)number;
        }
        if (TryJson(body, "result", out _)) play.Result = JsonText(body, "result");
        if (TryJson(body, "yards", out _)) play.Yards = JsonInt(body, "yards", play.Yards);
        if (TryJson(body, "success", out _)) play.Success = JsonBool(body, "success", play.Success);
        if (TryJson(body, "team", out _)) play.Team = JsonText(body, "team");
        if (TryJson(body, "opponent", out _)) play.Opponent = JsonText(body, "opponent");
        if (TryJson(body, "playerName", out _)) play.PlayerName = JsonText(body, "playerName");
        if (TryJson(body, "teammates", out _)) play.Teammates = JsonStrings(body, "teammates");
        if (TryJson(body, "formation", out _)) play.Formation = JsonText(body, "formation");
        if (TryJson(body, "pressure", out _)) play.Pressure = JsonText(body, "pressure");
        if (TryJson(body, "hash", out _)) play.Hash = JsonText(body, "hash");
        if (TryJson(body, "direction", out _)) play.Direction = JsonText(body, "direction");
        if (TryJson(body, "fieldZone", out _)) play.FieldZone = JsonText(body, "fieldZone");
        if (TryJson(body, "notes", out _)) play.Notes = JsonText(body, "notes");
        if (TryJson(body, "rating", out _)) play.Rating = JsonInt(body, "rating", play.Rating);
        if (TryJson(body, "tags", out _)) play.Tags = JsonStrings(body, "tags");
        if (TryJson(body, "down", out _)) play.Down = JsonInt(body, "down", play.Down);
        if (TryJson(body, "distance", out _)) play.Distance = JsonInt(body, "distance", play.Distance);
        if (TryJson(body, "markInBack", out _)) play.MarkInBack = JsonDouble(body, "markInBack", play.MarkInBack);
        if (TryJson(body, "markOutBack", out _)) play.MarkOutBack = JsonDouble(body, "markOutBack", play.MarkOutBack);
        if (TryJson(body, "cameraIndex", out _)) play.CameraIndex = JsonInt(body, "cameraIndex", play.CameraIndex);
        if (TryJson(body, "clipPath", out _)) play.ClipPath = JsonText(body, "clipPath");
        if (TryJson(body, "annotationSetId", out _)) play.AnnotationSetId = JsonText(body, "annotationSetId");
        play.Normalize();
    }

    static Dictionary<string, string> Form(string body)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in (body ?? string.Empty).Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = pair.IndexOf('=');
            if (split < 0) { values[Uri.UnescapeDataString(pair.Replace('+', ' '))] = string.Empty; continue; }
            var key = Uri.UnescapeDataString(pair[..split].Replace('+', ' '));
            var value = Uri.UnescapeDataString(pair[(split + 1)..].Replace('+', ' '));
            values[key] = value;
        }
        return values;
    }

    static string Html(string text) => WebUtility.HtmlEncode(text);

    /// <summary>The app's own brand mark, read once out of the assembly.</summary>
    static readonly Lazy<byte[]?> LogoBytes = new(() =>
    {
        try
        {
            // Assembly-qualified first: the remote can be hosted by a test harness whose entry
            // assembly is not ScorePlus, and a plain pack URI resolves against the entry assembly.
            var info = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/ScorePlus;component/Assets/logo.png"))
                ?? System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/logo.png"));
            if (info is null) return null;
            using var source = info.Stream;
            using var buffer = new MemoryStream();
            source.CopyTo(buffer);
            return buffer.ToArray();
        }
        catch { return null; }
    });

    static async Task WriteBytes(NetworkStream stream, int status, string contentType, byte[] body)
    {
        var reason = status switch { 200 => "OK", 404 => "Not Found", _ => "OK" };
        var head = new StringBuilder()
            .Append($"HTTP/1.1 {status} {reason}\r\n")
            .Append($"Content-Type: {contentType}\r\n")
            .Append($"Content-Length: {body.Length}\r\n")
            .Append("Cache-Control: no-store\r\n")
            .Append("X-Content-Type-Options: nosniff\r\n")
            .Append("Connection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.UTF8.GetBytes(head.ToString()));
        await stream.WriteAsync(body);
        await stream.FlushAsync();
    }

    /// <summary>Streams a published review clip with Range support so browsers can play and seek it.</summary>
    static async Task WriteFile(NetworkStream stream, string path, string? rangeHeader)
    {
        FileInfo info;
        try
        {
            info = new FileInfo(path);
            if (!info.Exists) { await Write(stream, 404, "text/plain; charset=utf-8", "No annotated clip yet."); return; }
        }
        catch { await Write(stream, 404, "text/plain; charset=utf-8", "No annotated clip yet."); return; }
        long start = 0, end = Math.Max(0, info.Length - 1);
        var status = 200;
        var requested = (rangeHeader ?? string.Empty).Trim();
        if (requested.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) && info.Length > 0)
        {
            var spec = requested[6..].Split(',')[0].Trim();
            var dash = spec.IndexOf('-');
            if (dash >= 0)
            {
                var fromText = spec[..dash].Trim();
                var toText = spec[(dash + 1)..].Trim();
                if (fromText.Length == 0 && long.TryParse(toText, out var suffix))
                    start = Math.Max(0, info.Length - Math.Max(0, suffix));
                else if (long.TryParse(fromText, out var from))
                {
                    start = Math.Clamp(from, 0, Math.Max(0, info.Length - 1));
                    if (toText.Length > 0 && long.TryParse(toText, out var to))
                        end = Math.Clamp(to, start, Math.Max(0, info.Length - 1));
                }
                status = 206;
            }
        }
        var length = Math.Max(0, end - start + 1);
        var contentType = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".mp4" or ".m4v" => "video/mp4",
            ".webm" => "video/webm",
            ".mov" => "video/quicktime",
            ".mkv" => "video/x-matroska",
            ".avi" => "video/x-msvideo",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            _ => "application/octet-stream"
        };
        var head = new StringBuilder()
            .Append($"HTTP/1.1 {status} {(status == 206 ? "Partial Content" : "OK")}\r\n")
            .Append($"Content-Type: {contentType}\r\n")
            .Append($"Content-Length: {length}\r\n")
            .Append("Accept-Ranges: bytes\r\n")
            .Append("Cache-Control: no-store\r\n")
            .Append("X-Content-Type-Options: nosniff\r\n")
            .Append("Connection: close\r\n");
        if (status == 206) head.Append($"Content-Range: bytes {start}-{end}/{info.Length}\r\n");
        head.Append("\r\n");
        await stream.WriteAsync(Encoding.UTF8.GetBytes(head.ToString()));
        if (length > 0)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            file.Seek(start, SeekOrigin.Begin);
            var buffer = new byte[64 * 1024];
            long left = length;
            while (left > 0)
            {
                var read = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)));
                if (read <= 0) break;
                await stream.WriteAsync(buffer.AsMemory(0, read));
                left -= read;
            }
        }
        await stream.FlushAsync();
    }

    static async Task Write(NetworkStream stream, int status, string contentType, string body, string? extraHeaders = null)
    {
        var reason = status switch { 200 => "OK", 303 => "See Other", 400 => "Bad Request", 401 => "Unauthorized", 404 => "Not Found", 423 => "Locked", 429 => "Too Many Requests", 503 => "Service Unavailable", _ => "OK" };
        var bytes = Encoding.UTF8.GetBytes(body ?? string.Empty);
        var head = new StringBuilder()
            .Append($"HTTP/1.1 {status} {reason}\r\n")
            .Append($"Content-Type: {contentType}\r\n")
            .Append($"Content-Length: {bytes.Length}\r\n")
            .Append("Cache-Control: no-store\r\n")
            .Append("X-Content-Type-Options: nosniff\r\n")
            .Append("X-Frame-Options: DENY\r\n")
            .Append("Referrer-Policy: no-referrer\r\n")
            .Append("Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; img-src 'self' data:; media-src 'self'\r\n")
            .Append("Connection: close\r\n");
        if (!string.IsNullOrEmpty(extraHeaders)) head.Append($"Set-Cookie: {extraHeaders}\r\n");
        if (status == 303) head.Append("Location: /\r\n");
        head.Append("\r\n");
        var headBytes = Encoding.UTF8.GetBytes(head.ToString());
        await stream.WriteAsync(headBytes);
        if (bytes.Length > 0) await stream.WriteAsync(bytes);
        await stream.FlushAsync();
    }
}
