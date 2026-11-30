using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// The two-machine failover link. The primary renews its lease and pushes the show to the backup;
/// the backup stores what it receives and promotes itself when the lease runs out. Every request is
/// signed with the venue's failover token, so a stray program on the LAN cannot promote itself or
/// hand the show a document.
/// </summary>
public sealed class FailoverLink : IDisposable
{
    readonly FailoverSettings _settings;
    readonly FailoverCluster _cluster;
    readonly Func<string> _snapshot;
    readonly Action<string> _onSnapshot;
    readonly Action? _changed;
    HttpListener? _listener;
    CancellationTokenSource? _stop;
    DateTimeOffset _lastPush = DateTimeOffset.MinValue;
    bool _disposed;

    public FailoverLink(FailoverSettings settings, FailoverCluster cluster, Func<string> snapshot,
        Action<string> onSnapshot, Action? changed = null)
    {
        _settings = settings;
        _cluster = cluster;
        _snapshot = snapshot;
        _onSnapshot = onSnapshot;
        _changed = changed;
    }

    public string LastStatus { get; private set; } = "Failover off.";
    public event Action<string>? Status;
    public bool Listening => _listener?.IsListening == true;
    public int SentSnapshots { get; private set; }
    public int ReceivedSnapshots { get; private set; }

    void SayStatus(string message)
    {
        LastStatus = message;
        Status?.Invoke(message);
    }

    public bool Start(out string message)
    {
        message = "";
        if (_disposed) { message = "The failover link was closed."; return false; }
        if (Listening) return true;
        if (!_settings.Enabled) { message = "Failover is switched off for this machine."; return false; }
        try
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://127.0.0.1:{_settings.Port}/");
            _listener.Start();
            _stop = new CancellationTokenSource();
            _ = Task.Run(() => ListenLoop(_listener, _stop.Token));
            SayStatus($"FAILOVER · listening on 127.0.0.1:{_settings.Port}");
            message = LastStatus;
            return true;
        }
        catch (Exception ex)
        {
            _listener = null;
            message = $"Failover listener failed on port {_settings.Port}: {ex.Message}";
            SayStatus(message);
            return false;
        }
    }

    public void Stop()
    {
        try { _stop?.Cancel(); } catch { }
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _listener = null;
        _stop = null;
        SayStatus("FAILOVER · listening stopped");
    }

    async Task ListenLoop(HttpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync().ConfigureAwait(false); }
            catch { break; }
            _ = Task.Run(() => Handle(context), CancellationToken.None);
        }
    }

    static string Sign(string body, string token)
    {
        var key = Encoding.UTF8.GetBytes(token ?? "");
        return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(body ?? ""))).ToLowerInvariant();
    }

    static byte[] Key(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token ?? ""));

    /// <summary>
    /// Seals a body with AES-GCM under the venue token: the signature proves who sent it, the seal
    /// keeps the show itself off the LAN. Layout is nonce · tag · ciphertext, base64 encoded.
    /// </summary>
    public static string Seal(string? plain, string? token)
    {
        var bytes = Encoding.UTF8.GetBytes(plain ?? "");
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[bytes.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(Key(token ?? ""), 16)) aes.Encrypt(nonce, bytes, cipher, tag);
        var payload = new byte[nonce.Length + tag.Length + cipher.Length];
        Buffer.BlockCopy(nonce, 0, payload, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, payload, nonce.Length, tag.Length);
        Buffer.BlockCopy(cipher, 0, payload, nonce.Length + tag.Length, cipher.Length);
        return Convert.ToBase64String(payload);
    }

    public static bool TryOpen(string? sealedText, string? token, out string plain)
    {
        plain = "";
        try
        {
            var payload = Convert.FromBase64String(sealedText ?? "");
            if (payload.Length < 28) return false;
            var nonce = payload.AsSpan(0, 12);
            var tag = payload.AsSpan(12, 16);
            var cipher = payload.AsSpan(28);
            var bytes = new byte[cipher.Length];
            using (var aes = new AesGcm(Key(token ?? ""), 16)) aes.Decrypt(nonce, cipher, tag, bytes);
            plain = Encoding.UTF8.GetString(bytes);
            return true;
        }
        catch { return false; }
    }

    void Handle(HttpListenerContext context)
    {
        try
        {
            var request = context.Request;
            var response = context.Response;
            string body = "";
            if (request.HasEntityBody)
            {
                using var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8);
                body = reader.ReadToEnd();
            }
            var signature = request.Headers["X-ScorePlus-Signature"] ?? "";
            var supplied = request.Headers["X-ScorePlus-Token"] ?? "";
            var authorised = string.Equals(supplied, _settings.Token, StringComparison.Ordinal)
                || string.Equals(signature, Sign(body, _settings.Token), StringComparison.OrdinalIgnoreCase);
            var path = (request.Url?.AbsolutePath ?? "").TrimEnd('/').ToLowerInvariant();
            if (path.EndsWith("/status", StringComparison.Ordinal))
            {
                // Status is read-only, so it only needs the shared token.
                if (!authorised) { Reply(response, 403, "{\"error\":\"token\"}"); return; }
                Reply(response, 200, JsonSerializer.Serialize(_cluster));
                return;
            }
            if (!string.Equals(signature, Sign(body, _settings.Token), StringComparison.OrdinalIgnoreCase))
            {
                Reply(response, 403, "{\"error\":\"signature\"}");
                return;
            }
            if (!TryOpen(body, _settings.Token, out var plain))
            {
                Reply(response, 400, "{\"error\":\"unreadable\"}");
                return;
            }
            if (path.EndsWith("/snapshot", StringComparison.Ordinal))
            {
                _onSnapshot(plain);
                ReceivedSnapshots++;
                SayStatus($"FAILOVER · show received from the primary · {plain.Length / 1024} KB");
                Reply(response, 200, "{\"ok\":true}");
                _changed?.Invoke();
                return;
            }
            if (path.EndsWith("/beat", StringComparison.Ordinal))
            {
                var incoming = JsonSerializer.Deserialize<FailoverCluster>(plain);
                if (incoming is not null && incoming.Revision >= _cluster.Revision)
                {
                    _cluster.PrimaryMachine = incoming.PrimaryMachine;
                    _cluster.LeaseUntil = incoming.LeaseUntil;
                    _cluster.LeaseId = incoming.LeaseId;
                    _cluster.Revision = incoming.Revision;
                }
                Reply(response, 200, JsonSerializer.Serialize(_cluster));
                _changed?.Invoke();
                return;
            }
            Reply(response, 404, "{\"error\":\"unknown\"}");
        }
        catch { }
        finally { try { context.Response.Close(); } catch { } }
    }

    static void Reply(HttpListenerResponse response, int code, string json)
    {
        try
        {
            response.StatusCode = code;
            response.ContentType = "application/json";
            var bytes = Encoding.UTF8.GetBytes(json);
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes, 0, bytes.Length);
        }
        catch { }
    }

    /// <summary>Tells the peer which machine holds the lease, and reads back what the peer believes.</summary>
    public async Task<bool> SendHeartbeatAsync()
    {
        if (string.IsNullOrWhiteSpace(_settings.PeerUrl)) return false;
        try
        {
            var body = Seal(JsonSerializer.Serialize(_cluster), _settings.Token);
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var request = new HttpRequestMessage(HttpMethod.Post, _settings.PeerUrl.TrimEnd('/') + "/failover/beat")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            request.Headers.Add("X-ScorePlus-Signature", Sign(body, _settings.Token));
            using var reply = await client.SendAsync(request).ConfigureAwait(false);
            if (!reply.IsSuccessStatusCode) return false;
            var json = await reply.Content.ReadAsStringAsync().ConfigureAwait(false);
            var peer = JsonSerializer.Deserialize<FailoverCluster>(json);
            if (peer is null) return false;
            // The peer may hold a newer lease than this machine knew about (it just promoted itself).
            if (peer.Revision > _cluster.Revision && !FailoverRules.IsLive(_cluster, _settings.MachineName, DateTimeOffset.Now))
            {
                _cluster.PrimaryMachine = peer.PrimaryMachine;
                _cluster.LeaseUntil = peer.LeaseUntil;
                _cluster.LeaseId = peer.LeaseId;
                _cluster.Revision = peer.Revision;
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>Sends the whole show — game, designs and venue — to the backup as one document.</summary>
    public async Task<bool> SendSnapshotAsync()
    {
        if (string.IsNullOrWhiteSpace(_settings.PeerUrl)) return false;
        try
        {
            var show = _snapshot();
            if (string.IsNullOrWhiteSpace(show)) return false;
            var body = Seal(show, _settings.Token);
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var request = new HttpRequestMessage(HttpMethod.Post, _settings.PeerUrl.TrimEnd('/') + "/failover/snapshot")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            request.Headers.Add("X-ScorePlus-Signature", Sign(body, _settings.Token));
            using var reply = await client.SendAsync(request).ConfigureAwait(false);
            if (!reply.IsSuccessStatusCode) return false;
            _cluster.LastSyncAt = DateTimeOffset.Now;
            _cluster.LastSnapshotHash = Digest(show);
            _cluster.LastSnapshotFrom = _settings.MachineName;
            SentSnapshots++;
            SayStatus($"FAILOVER · show sent to the backup · {show.Length / 1024} KB");
            _changed?.Invoke();
            return true;
        }
        catch { return false; }
    }

    static string Digest(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();

    /// <summary>
    /// One second of lease housekeeping: renew while live, push the show periodically, and promote
    /// when the lease has genuinely expired. A brief network blip never promotes a backup.
    /// </summary>
    public void Tick(DateTimeOffset now)
    {
        if (_disposed || !_settings.Enabled) return;
        if (FailoverRules.IsLive(_cluster, _settings.MachineName, now))
        {
            FailoverRules.Heartbeat(_cluster, _settings.MachineName, now, _settings.LeaseSeconds);
            if ((now - _lastPush).TotalSeconds >= 5)
            {
                _lastPush = now;
                _ = SendSnapshotAsync();
            }
        }
        else if (_settings.AutoPromote && FailoverRules.CanClaim(_cluster, _settings.MachineName, now)
            && !FailoverRules.HasLease(_cluster, now))
        {
            FailoverRules.Claim(_cluster, _settings.MachineName, now, _settings.LeaseSeconds);
            SayStatus($"FAILOVER · {_settings.MachineName} took the lease and is live");
            _changed?.Invoke();
        }
        _ = SendHeartbeatAsync();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
