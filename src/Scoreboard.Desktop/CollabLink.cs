using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Work Together: a group of control machines keep one show in sync. Every machine listens on all
/// interfaces (so a LAN, Tailscale or any VPN can reach it) and exchanges the game, the graphics
/// design, the venue, the media/camera setup and the live camera switch with its peers. The
/// exchange is sealed and signed with the shared token. Each local edit bumps a Lamport version, and
/// the higher version wins, so every machine settles on the same show even when one peer is offline
/// for a while.
/// </summary>
public sealed class CollabLink : IDisposable
{
    const long MaxBodyBytes = 64L * 1024 * 1024;
    static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    readonly Dispatcher _dispatcher;
    readonly Func<string, string> _snapshot;
    readonly Action<string, string> _apply;
    readonly string? _statePath;
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(8) };
    readonly Dictionary<string, CollaborationSection> _sections = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, string> _peerErrors = new(StringComparer.OrdinalIgnoreCase);
    readonly DispatcherTimer _pushTimer;
    CollaborationSettings _settings = new();
    string _fingerprint = "";
    TcpListener? _listener;
    CancellationTokenSource? _stop;
    DateTimeOffset _lastScan = DateTimeOffset.MinValue;
    DateTimeOffset _lastExchange = DateTimeOffset.MinValue;
    DateTimeOffset? _lastSync;
    long _clock;
    int _generation;
    int _sentExchanges;
    int _receivedExchanges;
    volatile string _lastStatus = "Work Together off · single machine";
    int _pendingPush;
    int _pendingForce;
    bool _disposed;
    bool _applyingRemote;

    public CollabLink(CollaborationSettings settings, Dispatcher dispatcher,
        Func<string, string> snapshot, Action<string, string> apply, string? statePath = null)
    {
        _dispatcher = dispatcher;
        _snapshot = snapshot;
        _apply = apply;
        _statePath = statePath;
        _settings = settings?.Copy() ?? new CollaborationSettings();
        // A local edit asks for an exchange on the next UI turn instead of waiting for a poll.
        // The short delay lets a burst of edits (typing, dragging a slider) settle into one send.
        _pushTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(25)
        };
        _pushTimer.Tick += (_, _) =>
        {
            _pushTimer.Stop();
            var force = Interlocked.Exchange(ref _pendingForce, 0) == 1;
            Interlocked.Exchange(ref _pendingPush, 0);
            _pushTimer.Interval = TimeSpan.FromMilliseconds(25);
            PushLocal(forceExchange: force);
        };
    }

    /// <summary>Raised on the UI thread after a peer's file manifest changed, with the peer URL and manifest JSON.</summary>
    public event Action<string, string>? PeerFilesReceived;

    /// <summary>Maps a manifest key to a local file that this machine is allowed to serve.</summary>
    public Func<string, string?>? FileResolver { get; set; }

    /// <summary>Called by the console when a shared part changed locally; sends it at once.</summary>
    public void NotifyLocalChange()
    {
        if (_disposed || !_settings.Enabled || _listener is null) return;
        if (!_dispatcher.CheckAccess()) { _dispatcher.BeginInvoke(new Action(NotifyLocalChange)); return; }
        // An event raised while another machine's state is being applied is not a local edit.
        if (_applyingRemote) return;
        Interlocked.Exchange(ref _pendingPush, 1);
        _pushTimer.Stop();
        _pushTimer.Interval = TimeSpan.FromMilliseconds(25);
        _pushTimer.Start();
    }

    /// <summary>Scans the shared parts and exchanges immediately when anything changed locally.</summary>
    void PushLocal(bool forceExchange = false)
    {
        if (_disposed || !_settings.Enabled || _listener is null) return;
        if (!_dispatcher.CheckAccess()) { _dispatcher.BeginInvoke(new Action(() => PushLocal(forceExchange))); return; }
        Interlocked.Exchange(ref _pendingPush, 0);
        Interlocked.Exchange(ref _pendingForce, 0);
        _lastScan = DateTimeOffset.Now;
        var changed = ScanLocal();
        if (!changed && !forceExchange) return;
        _lastExchange = DateTimeOffset.Now;
        if (!ExchangeAll()) ArmRetryIfBusy();
    }

    /// <summary>A peer exchange already held the slot, so send this edit again shortly even if the
    /// in-flight exchange finishes before it reads the pending flag.</summary>
    void ArmRetryIfBusy()
    {
        Interlocked.Exchange(ref _pendingPush, 1);
        Interlocked.Exchange(ref _pendingForce, 1);
        if (_pushTimer is not null)
        {
            _pushTimer.Stop();
            _pushTimer.Interval = TimeSpan.FromMilliseconds(120);
            _pushTimer.Start();
        }
    }

    public string LastStatus => _lastStatus;
    public bool Running => _listener is not null;
    public int SentExchanges => Volatile.Read(ref _sentExchanges);
    public int ReceivedExchanges => Volatile.Read(ref _receivedExchanges);
    public DateTimeOffset? LastSyncAt => _lastSync;
    public int PeerCount => _settings.PeerUrls().Count;
    public int OnlinePeers => _settings.PeerUrls().Count(url =>
        _peerErrors.TryGetValue(url, out var error) && error.Length == 0);

    /// <summary>Applies a saved configuration. Called on the UI thread; a configuration that did
    /// not change leaves the running link alone.</summary>
    public void ApplySettings(CollaborationSettings settings)
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess()) { _dispatcher.BeginInvoke(new Action(() => ApplySettings(settings))); return; }
        var copy = settings?.Copy() ?? new CollaborationSettings();
        var print = $"{copy.Enabled}|{copy.Port}|{copy.Token}|{copy.MachineId}|{copy.MachineName}|"
            + copy.Peers;
        if (string.Equals(print, _fingerprint, StringComparison.Ordinal) && (Running || !copy.Enabled))
        {
            _settings = copy;
            return;
        }
        Stop();
        _settings = copy;
        TalkbackSharing.WorkTogetherToken = copy.Token;
        TalkbackSharing.RegisterLocalEndpoint(copy.MachineId, copy.MachineName, 0);
        _fingerprint = print;
        _sections.Clear();
        _peerErrors.Clear();
        _inFlight.Clear();
        if (!copy.Enabled)
        {
            _lastStatus = "Work Together off · single machine";
            return;
        }
        if (copy.Token.Length == 0)
        {
            _lastStatus = "Work Together needs a shared token before it can start";
            return;
        }
        try
        {
            foreach (var name in CollaborationSections.All)
            {
                var data = _snapshot(name) ?? "";
                _sections[name] = new CollaborationSection
                {
                    Name = name, Version = 0, Origin = copy.MachineId,
                    Hash = CollaborationRules.Digest(data), Data = data
                };
            }
            LoadMetadata();
            SaveMetadata();
        }
        catch (Exception ex)
        {
            _lastStatus = "Work Together could not read the show: " + ex.Message;
            return;
        }
        try
        {
            _listener = new TcpListener(IPAddress.Any, copy.Port);
            _listener.Start();
            _stop = new CancellationTokenSource();
            var token = _stop.Token;
            var listener = _listener;
            _ = Task.Run(() => AcceptLoopAsync(listener, token));
            // The Work Together listener is also the talkback endpoint for this machine. Keeping
            // its port here lets peers and nodes aim audio at this machine's speakers/microphones.
            TalkbackSharing.RegisterLocalEndpoint(copy.MachineId, copy.MachineName, copy.Port);
            RefreshStatus();
        }
        catch (Exception ex)
        {
            _listener = null;
            _lastStatus = $"Work Together listener failed on port {copy.Port}: {ex.Message}";
        }
    }

    public void Stop()
    {
        TalkbackSharing.RegisterLocalEndpoint(_settings.MachineId, _settings.MachineName, 0);
        _generation++;
        try { _stop?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        try { _stop?.Dispose(); } catch { }
        _stop = null;
        _listener = null;
        _inFlight.Clear();
    }

    /// <summary>One tick from the console timer: look for local edits and exchange with peers.</summary>
    public void Tick(DateTimeOffset now)
    {
        if (_disposed || !_settings.Enabled || _listener is null) return;
        if ((now - _lastScan).TotalMilliseconds >= 200)
        {
            _lastScan = now;
            if (ScanLocal())
            {
                // A change seen on the fallback scan goes out at once too, not on the next poll.
                _lastExchange = now;
                if (!ExchangeAll()) ArmRetryIfBusy();
                return;
            }
        }
        if ((now - _lastExchange).TotalMilliseconds >= 500)
        {
            _lastExchange = now;
            ExchangeAll();
        }
    }

    /// <summary>Sends the current show to every peer right now.</summary>
    public void SyncNow()
    {
        if (_disposed || !_settings.Enabled || _listener is null) return;
        ScanLocal();
        _lastExchange = DateTimeOffset.Now;
        ExchangeAll();
    }

    bool ScanLocal()
    {
        var changed = false;
        foreach (var name in CollaborationSections.All)
        {
            if (!_settings.Shares(name)) continue;
            if (!_sections.TryGetValue(name, out var local)) continue;
            string data;
            try { data = _snapshot(name) ?? ""; }
            catch (Exception ex) { _lastStatus = "Work Together could not read " + CollaborationSections.Label(name) + ": " + ex.Message; continue; }
            var hash = CollaborationRules.Digest(data);
            if (string.Equals(hash, local.Hash, StringComparison.OrdinalIgnoreCase)) continue;
            // A machine that receives a running clock ticks its local copy down too. It must not
            // send that tick back as a new version, or two machines would fight over the clock.
            if (string.Equals(name, CollaborationSections.Game, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(local.Origin, _settings.MachineId, StringComparison.Ordinal)
                && CollaborationRules.GameTickOnly(local.Data, data)) continue;
            _clock++;
            _sections[name] = new CollaborationSection
            {
                Name = name, Version = _clock, Origin = _settings.MachineId, Hash = hash, Data = data
            };
            changed = true;
            SaveMetadata();
        }
        return changed;
    }

    /// <summary>Starts an exchange with every peer; returns false when any peer already had one running.</summary>
    bool ExchangeAll()
    {
        var urls = _settings.PeerUrls();
        if (urls.Count == 0) { RefreshStatus(); return true; }
        var allStarted = true;
        foreach (var url in urls)
        {
            if (!_inFlight.TryAdd(url, 0)) { allStarted = false; continue; }
            _ = ExchangeAsync(url);
        }
        return allStarted;
    }

    CollaborationExchange BuildExchange()
    {
        var exchange = new CollaborationExchange
        {
            MachineId = _settings.MachineId, MachineName = _settings.MachineName,
            Port = _settings.Port, Clock = _clock,
            TalkbackDevices = TalkbackSharing.LocalRegistered().AsJson()
        };
        foreach (var name in CollaborationSections.All)
        {
            if (!_sections.TryGetValue(name, out var section)) continue;
            exchange.Sections.Add(CollaborationRules.CopyOf(section));
        }
        return exchange;
    }

    async Task ExchangeAsync(string url)
    {
        var generation = _generation;
        var settings = _settings;
        try
        {
            var request = BuildExchange();
            var plain = JsonSerializer.Serialize(request);
            var body = FailoverLink.Seal(plain, settings.Token);
            using var message = new HttpRequestMessage(HttpMethod.Post, url.TrimEnd('/') + "/collab/exchange")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            message.Headers.Add("X-ScorePlus-Token", settings.Token);
            message.Headers.Add("X-ScorePlus-Signature", Sign(body, settings.Token));
            using var reply = await _http.SendAsync(message).ConfigureAwait(false);
            if (!reply.IsSuccessStatusCode)
            {
                FailPeer(url, $"HTTP {(int)reply.StatusCode}");
                return;
            }
            var sealedReply = await reply.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!FailoverLink.TryOpen(sealedReply.Trim(), settings.Token, out var replyPlain))
            {
                FailPeer(url, "reply could not be opened (token mismatch)");
                return;
            }
            var response = JsonSerializer.Deserialize<CollaborationExchange>(replyPlain, JsonOptions);
            if (response is null) { FailPeer(url, "empty reply"); return; }
            await _dispatcher.InvokeAsync(() =>
            {
                if (generation != _generation || _disposed) return;
                MergeExchange(response, url);
                Interlocked.Increment(ref _sentExchanges);
                _lastSync = DateTimeOffset.Now;
                _peerErrors[url] = "";
            });
            if (generation != _generation) return;
            RefreshStatus();
        }
        catch (Exception ex)
        {
            if (generation == _generation) FailPeer(url, ShortError(ex));
        }
        finally
        {
            _inFlight.TryRemove(url, out _);
            // A local edit that arrived while this exchange was in flight gets its own send now
            // instead of waiting for the next poll. Force the exchange because the edit was
            // already scanned into its section before the send could start.
            if (Volatile.Read(ref _pendingPush) == 1 && generation == _generation)
            {
                _dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_disposed || generation != _generation) return;
                    Interlocked.Exchange(ref _pendingPush, 0);
                    Interlocked.Exchange(ref _pendingForce, 0);
                    PushLocal(forceExchange: true);
                }));
            }
        }
    }

    void FailPeer(string url, string error)
    {
        _peerErrors[url] = error;
        RefreshStatus();
    }

    void RefreshStatus()
    {
        if (!_settings.Enabled) { _lastStatus = "Work Together off · single machine"; return; }
        if (_listener is null)
        {
            if (_lastStatus.StartsWith("Work Together listener failed", StringComparison.Ordinal)
                || _lastStatus.StartsWith("Work Together needs", StringComparison.Ordinal)
                || _lastStatus.StartsWith("Work Together could not", StringComparison.Ordinal)) return;
            _lastStatus = "Work Together stopped";
            return;
        }
        var total = _settings.PeerUrls().Count;
        if (total == 0)
        {
            _lastStatus = $"WORK TOGETHER · listening on port {_settings.Port} · no peers configured";
            return;
        }
        var online = OnlinePeers;
        var synced = _lastSync is { } at ? $" · synced {at:HH:mm:ss}" : " · waiting for the first exchange";
        var errors = _peerErrors.Where(pair => pair.Value.Length > 0)
            .Select(pair => $"{pair.Key}: {pair.Value}").Take(2).ToList();
        _lastStatus = $"WORK TOGETHER · listening on port {_settings.Port} · {online}/{total} peer{(total == 1 ? "" : "s")} online{synced}"
            + (errors.Count == 0 ? "" : " · " + string.Join(" · ", errors));
    }

    static string ShortError(Exception ex) => ex is TaskCanceledException or TimeoutException
        ? "timed out" : ex.InnerException?.Message ?? ex.Message;

    /// <summary>Merges one exchange on the UI thread and applies any newer section to the show.</summary>
    void MergeExchange(CollaborationExchange exchange, string? peerUrl = null)
    {
        exchange.Normalize();
        _clock = Math.Max(_clock, exchange.Clock);
        if (!string.IsNullOrWhiteSpace(exchange.TalkbackDevices))
        {
            var host = HostOfUrl(peerUrl);
            TalkbackSharing.RecordPeerJson(exchange.TalkbackDevices, exchange.MachineId, exchange.MachineName,
                host, exchange.Port);
        }
        string? filesManifest = null;
        _applyingRemote = true;
        try
        {
            foreach (var incoming in exchange.Sections)
            {
                var name = incoming.Name;
                if (!CollaborationSections.All.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                if (!_sections.TryGetValue(name, out var local))
                {
                    local = new CollaborationSection
                    {
                        Name = name, Version = 0, Origin = _settings.MachineId, Hash = "", Data = ""
                    };
                    _sections[name] = local;
                }
                var previous = CollaborationRules.CopyOf(local);
                if (!CollaborationRules.ApplyIncoming(local, incoming, out var applied) || !applied) continue;
                try
                {
                    _apply(local.Name, local.Data);
                    if (string.Equals(local.Name, CollaborationSections.Files, StringComparison.OrdinalIgnoreCase))
                        filesManifest = local.Data;
                }
                catch (Exception ex)
                {
                    // A failed apply must not leave the link claiming it holds the new show.
                    _sections[name] = previous;
                    _lastStatus = $"Work Together could not apply {CollaborationSections.Label(name)}: {ex.Message}";
                }
                SaveMetadata();
            }
        }
        finally { _applyingRemote = false; }
        if (filesManifest is { Length: > 0 } && !string.IsNullOrWhiteSpace(peerUrl))
        {
            try { PeerFilesReceived?.Invoke(peerUrl!, filesManifest); }
            catch { }
        }
    }

    sealed class SavedSection
    {
        public string Name { get; set; } = "";
        public long Version { get; set; }
        public string Origin { get; set; } = "";
        public string Hash { get; set; } = "";
    }

    sealed class SavedState
    {
        public long Clock { get; set; }
        public List<SavedSection> Sections { get; set; } = [];
    }

    /// <summary>Restores the last logical versions after a restart. A section whose local state did
    /// not change since the last close keeps its version, so a stale copy cannot beat a peer's newer
    /// edit; a shared section that changed while ScorePlus was closed gets a new version so the local
    /// offline edit is not lost.</summary>
    void LoadMetadata()
    {
        if (_statePath is null) return;
        try
        {
            if (!File.Exists(_statePath)) return;
            var saved = JsonSerializer.Deserialize<SavedState>(File.ReadAllText(_statePath), JsonOptions);
            if (saved is null) return;
            _clock = Math.Max(_clock, saved.Clock);
            foreach (var item in saved.Sections ?? [])
            {
                if (item is null || !_sections.TryGetValue(item.Name, out var local)) continue;
                if (string.Equals(item.Hash, local.Hash, StringComparison.OrdinalIgnoreCase))
                {
                    local.Version = Math.Max(0, item.Version);
                    local.Origin = item.Origin ?? "";
                    _clock = Math.Max(_clock, local.Version);
                }
                else if (_settings.Shares(local.Name))
                {
                    _clock++;
                    local.Version = _clock;
                    local.Origin = _settings.MachineId;
                }
            }
        }
        catch { }
    }

    void SaveMetadata()
    {
        if (_statePath is null) return;
        try
        {
            var saved = new SavedState
            {
                Clock = _clock,
                Sections = CollaborationSections.All
                    .Where(name => _sections.ContainsKey(name))
                    .Select(name => _sections[name])
                    .Select(section => new SavedSection
                    {
                        Name = section.Name, Version = section.Version,
                        Origin = section.Origin, Hash = section.Hash
                    }).ToList()
            };
            var folder = Path.GetDirectoryName(_statePath);
            if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
            var temp = _statePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(saved));
            File.Move(temp, _statePath, true);
        }
        catch { }
    }

    async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false); }
            catch { break; }
            _ = Task.Run(() => HandleClientAsync(client, token));
        }
    }

    async Task HandleClientAsync(TcpClient client, CancellationToken stopToken)
    {
        using (client)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopToken))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            try
            {
                using var stream = client.GetStream();
                var request = await ReadRequestAsync(stream, timeout.Token).ConfigureAwait(false);
                if (request is null) return;
                var raw = request.Path ?? "";
                var queryAt = raw.IndexOf('?');
                var path = (queryAt >= 0 ? raw[..queryAt] : raw).TrimEnd('/').ToLowerInvariant();
                var queryText = queryAt >= 0 ? raw[(queryAt + 1)..] : "";
                var settings = _settings;
                bool TalkbackAllowed()
                {
                    // Talkback always requires the Work Together shared token. It is sent in the
                    // X-ScorePlus-Token header (or the token query value for simple clients).
                    if (string.IsNullOrWhiteSpace(settings.Token)) return false;
                    var supplied = request.Headers.TryGetValue("x-scoreplus-token", out var headerToken)
                        ? headerToken : QueryValue(queryText, "token");
                    return string.Equals(supplied, settings.Token, StringComparison.Ordinal);
                }
                // Talkback audio to this machine: raw 48 kHz / 16-bit / mono PCM for one of this
                // machine's speakers or headsets. No file is written; the bytes are played as they
                // arrive, so a held line is heard continuously.
                if (string.Equals(request.Method, "POST", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(path, "/talkback", StringComparison.Ordinal))
                {
                    if (!TalkbackAllowed()) { await ReplyAsync(stream, 403, "token", timeout.Token).ConfigureAwait(false); return; }
                    if (request.BodyBytes.Length <= 0) { await ReplyAsync(stream, 411, "pcm length required", timeout.Token).ConfigureAwait(false); return; }
                    if (request.BodyBytes.Length > 4 * 1024 * 1024) { await ReplyAsync(stream, 413, "pcm too large", timeout.Token).ConfigureAwait(false); return; }
                    var session = QueryValue(queryText, "session");
                    var device = QueryValue(queryText, "device");
                    var heard = TalkbackSharing.PlayOnDevice(string.IsNullOrWhiteSpace(session) ? "peer" : session,
                        device, request.BodyBytes, request.BodyBytes.Length);
                    await ReplyAsync(stream, 200, heard ? "{\"accepted\":true}" : "{\"accepted\":false}", timeout.Token).ConfigureAwait(false);
                    return;
                }
                // Microphone capture for another machine: streams this machine's chosen capture
                // device as raw PCM until the client closes the line or the show stops.
                if (string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(path, "/talkback/mic", StringComparison.Ordinal))
                {
                    if (!TalkbackAllowed()) { await ReplyAsync(stream, 403, "token", timeout.Token).ConfigureAwait(false); return; }
                    if (!int.TryParse(QueryValue(queryText, "device"), out var mic) || mic < 0)
                    {
                        await ReplyAsync(stream, 400, "device required", timeout.Token).ConfigureAwait(false);
                        return;
                    }
                    timeout.CancelAfter(TimeSpan.FromHours(2));
                    await TalkbackSharing.StreamMicrophoneHttpAsync(stream, mic, timeout.Token).ConfigureAwait(false);
                    return;
                }
                if (string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(path, "/collab/file", StringComparison.Ordinal))
                {
                    // File bodies can be large, so this one request gets a long-lived timeout.
                    timeout.CancelAfter(TimeSpan.FromHours(2));
                    var key = QueryValue(queryText, "key");
                    var supplied = request.Headers.TryGetValue("x-scoreplus-token", out var fileToken) ? fileToken : "";
                    var signed = request.Headers.TryGetValue("x-scoreplus-signature", out var fileSignature) ? fileSignature : "";
                    var wanted = CollaborationRules.FileSignature(settings.Token, key);
                    if (key.Length == 0 || !string.Equals(supplied, settings.Token, StringComparison.Ordinal)
                        || !string.Equals(signed, wanted, StringComparison.OrdinalIgnoreCase))
                    {
                        await ReplyAsync(stream, 403, "token", timeout.Token).ConfigureAwait(false);
                        return;
                    }
                    var resolved = FileResolver?.Invoke(key);
                    if (resolved is null || !File.Exists(resolved))
                    {
                        await ReplyAsync(stream, 404, "not found", timeout.Token).ConfigureAwait(false);
                        return;
                    }
                    await StreamFileAsync(stream, resolved, timeout.Token).ConfigureAwait(false);
                    return;
                }
                if (!string.Equals(request.Method, "POST", StringComparison.OrdinalIgnoreCase)
                    || !path.EndsWith("/collab/exchange", StringComparison.Ordinal))
                {
                    await ReplyAsync(stream, 404, "not found", timeout.Token).ConfigureAwait(false);
                    return;
                }
                var suppliedToken = request.Headers.TryGetValue("x-scoreplus-token", out var tokenHeader) ? tokenHeader : "";
                var signature = request.Headers.TryGetValue("x-scoreplus-signature", out var signatureHeader) ? signatureHeader : "";
                var expected = Sign(request.BodyText, settings.Token);
                if (!string.Equals(suppliedToken, settings.Token, StringComparison.Ordinal)
                    || !string.Equals(signature, expected, StringComparison.OrdinalIgnoreCase))
                {
                    await ReplyAsync(stream, 403, "token", timeout.Token).ConfigureAwait(false);
                    return;
                }
                if (!FailoverLink.TryOpen(request.BodyText.Trim(), settings.Token, out var plain))
                {
                    await ReplyAsync(stream, 400, "unreadable", timeout.Token).ConfigureAwait(false);
                    return;
                }
                var exchange = JsonSerializer.Deserialize<CollaborationExchange>(plain, JsonOptions);
                if (exchange is null || _dispatcher.HasShutdownStarted)
                {
                    await ReplyAsync(stream, 400, "bad request", timeout.Token).ConfigureAwait(false);
                    return;
                }
                var peerUrl = PeerUrlFor(client, settings, exchange.Port);
                var generation = _generation;
                var response = _dispatcher.Invoke(() =>
                {
                    if (generation != _generation || _disposed) return new CollaborationExchange
                    {
                        MachineId = settings.MachineId, MachineName = settings.MachineName,
                        Port = settings.Port, Clock = _clock
                    };
                    MergeExchange(exchange, peerUrl);
                    Interlocked.Increment(ref _receivedExchanges);
                    _lastSync = DateTimeOffset.Now;
                    var answer = BuildExchange();
                    RefreshStatus();
                    return answer;
                });
                var sealedReply = FailoverLink.Seal(JsonSerializer.Serialize(response), settings.Token);
                await ReplyAsync(stream, 200, sealedReply, timeout.Token).ConfigureAwait(false);
            }
            catch { }
        }
    }

    static string PeerUrlFor(TcpClient client, CollaborationSettings settings, int senderPort)
    {
        try
        {
            if (client.Client.RemoteEndPoint is IPEndPoint endPoint)
            {
                var address = endPoint.Address;
                var host = address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{address}]" : address.ToString();
                var port = senderPort > 0 ? senderPort : settings.Port;
                return $"http://{host}:{port}";
            }
        }
        catch { }
        return "";
    }

    static string QueryValue(string query, string name)
    {
        foreach (var pair in (query ?? "").Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            var key = equals < 0 ? pair : pair[..equals];
            if (!string.Equals(Uri.UnescapeDataString(key.Replace('+', ' ')), name, StringComparison.OrdinalIgnoreCase)) continue;
            var value = equals < 0 ? "" : pair[(equals + 1)..];
            return Uri.UnescapeDataString(value.Replace('+', ' '));
        }
        return "";
    }

    static async Task StreamFileAsync(NetworkStream stream, string path, CancellationToken token)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var header = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {file.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, token).ConfigureAwait(false);
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await file.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false)) > 0)
            await stream.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    sealed record HttpRequestData(string Method, string Path, Dictionary<string, string> Headers, string BodyText, byte[] BodyBytes);

    static string HostOfUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "";
        try { return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : ""; }
        catch { return ""; }
    }

    static async Task<HttpRequestData?> ReadRequestAsync(NetworkStream stream, CancellationToken token)
    {
        var memory = new MemoryStream();
        var buffer = new byte[8192];
        var headerEnd = -1;
        while (headerEnd < 0)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (read <= 0) return null;
            memory.Write(buffer, 0, read);
            if (memory.Length > 64 * 1024) return null;
            headerEnd = FindHeaderEnd(memory);
        }
        var headerText = Encoding.ASCII.GetString(memory.GetBuffer(), 0, headerEnd);
        var lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0) return null;
        var first = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (first.Length < 2) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 1; index < lines.Length; index++)
        {
            var colon = lines[index].IndexOf(':');
            if (colon <= 0) continue;
            headers[lines[index][..colon].Trim()] = lines[index][(colon + 1)..].Trim();
        }
        var contentLength = 0;
        if (headers.TryGetValue("content-length", out var lengthText)
            && (!int.TryParse(lengthText, out contentLength) || contentLength < 0 || contentLength > MaxBodyBytes))
            return null;
        var bodyStart = headerEnd + 4;
        var total = bodyStart + contentLength;
        if (total > MaxBodyBytes) return null;
        if (memory.Length < total)
        {
            while (memory.Length < total)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                if (read <= 0) return null;
                memory.Write(buffer, 0, read);
            }
        }
        var body = new byte[contentLength];
        if (contentLength > 0)
            Buffer.BlockCopy(memory.GetBuffer(), bodyStart, body, 0, contentLength);
        return new HttpRequestData(first[0], first[1], headers, Encoding.UTF8.GetString(body), body);
    }

    static int FindHeaderEnd(MemoryStream memory)
    {
        var bytes = memory.GetBuffer();
        var length = (int)memory.Length;
        for (var index = 0; index + 3 < length; index++)
        {
            if (bytes[index] == '\r' && bytes[index + 1] == '\n'
                && bytes[index + 2] == '\r' && bytes[index + 3] == '\n')
                return index;
        }
        return -1;
    }

    static async Task ReplyAsync(NetworkStream stream, int code, string body, CancellationToken token)
    {
        var bytes = Encoding.UTF8.GetBytes(body ?? "");
        var reason = code switch
        {
            200 => "OK", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found",
            411 => "Length Required", 413 => "Payload Too Large", 503 => "Service Unavailable",
            _ => "Error"
        };
        var header = $"HTTP/1.1 {code} {reason}\r\nContent-Type: text/plain; charset=utf-8\r\n"
            + $"Content-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token).ConfigureAwait(false);
        if (bytes.Length > 0) await stream.WriteAsync(bytes, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    static string Sign(string body, string token)
    {
        var key = Encoding.UTF8.GetBytes(token ?? "");
        return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(body ?? ""))).ToLowerInvariant();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pushTimer.Stop();
        SaveMetadata();
        Stop();
        _http.Dispose();
    }
}
