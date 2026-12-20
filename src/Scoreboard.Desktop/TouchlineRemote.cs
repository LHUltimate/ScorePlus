using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Scoreboard.Core;

namespace Scoreboard.Desktop;

/// <summary>
/// Stage 4 Touchline API: review data, frame notes, drawings, shared sessions, playbooks,
/// practice scripts, player pages, expiring share links and verified offline packs.
/// The page and the desktop share the same Core models and per-game store.
/// </summary>
public static class TouchlineRemote
{
    const string PageCsp = "default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; connect-src 'self'; img-src 'self' data: blob:; media-src 'self' blob:; worker-src 'self' blob:; manifest-src 'self'; font-src 'self' data:";
    const int MaxPackNameLength = 120;

    static readonly object Gate = new();
    static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Raised with a short desktop status message when a remote client adds a note,
    /// marks a play for review, saves a drawing or syncs offline edits.</summary>
    public static event Action<string>? Changed;

    public static async Task<bool> HandleAsync(NetworkStream stream, string method, string path, string query,
        string body, string? rangeHeader, bool authorized, bool locked, GameEngine? engine)
    {
        var q = ParseQuery(query);
        var get = string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase);
        var post = string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase);

        // Public pages and the installable app shell.
        if (path.Equals("/touchline", StringComparison.OrdinalIgnoreCase))
        {
            if (!get) { await Error(stream, 405, "Use GET for the Touchline page."); return true; }
            if (!authorized)
            {
                var login = RemotePage.Login(WebUtility.HtmlEncode(RemotePage.ProductName), "Sign in to open Touchline.");
                await WriteBody(stream, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(login), null, PageCsp);
                return true;
            }
            await WriteHtml(stream, 200, TouchlinePage.Page(false));
            return true;
        }
        if (path.StartsWith("/share/", StringComparison.OrdinalIgnoreCase))
        {
            if (!get) { await Error(stream, 405, "Use GET for a shared page."); return true; }
            await WriteHtml(stream, 200, TouchlinePage.Page(true));
            return true;
        }
        if (path.Equals("/touchline.webmanifest", StringComparison.OrdinalIgnoreCase))
        {
            if (!get) { await Error(stream, 405, "Use GET for the manifest."); return true; }
            await WriteBody(stream, 200, "application/manifest+json; charset=utf-8",
                Encoding.UTF8.GetBytes(TouchlinePage.Manifest()), "Cache-Control: no-cache\r\n", null);
            return true;
        }
        if (path.Equals("/touchline-sw.js", StringComparison.OrdinalIgnoreCase))
        {
            if (!get) { await Error(stream, 405, "Use GET for the service worker."); return true; }
            await WriteBody(stream, 200, "application/javascript; charset=utf-8",
                Encoding.UTF8.GetBytes(TouchlinePage.ServiceWorker()),
                "Cache-Control: no-cache\r\nService-Worker-Allowed: /\r\n", null);
            return true;
        }

        if (!path.StartsWith("/api/touchline", StringComparison.OrdinalIgnoreCase))
        {
            await Error(stream, 404, "Unknown Touchline route.");
            return true;
        }

        // Expiring read-only player page API (the token is the credential).
        if (path.StartsWith("/api/touchline/share/", StringComparison.OrdinalIgnoreCase))
        {
            if (!get) { await Error(stream, 405, "Use GET for a shared page."); return true; }
            var token = Uri.UnescapeDataString(path["/api/touchline/share/".Length..]);
            await HandleSharePageAsync(stream, token, q, engine);
            return true;
        }

        // Video clips and drawing documents support either the sign-in cookie or a valid share token.
        if (path.Equals("/api/touchline/clip", StringComparison.OrdinalIgnoreCase))
        {
            if (!get) { await Error(stream, 405, "Use GET for a clip."); return true; }
            await HandleClipAsync(stream, q, rangeHeader, authorized, engine);
            return true;
        }
        if (path.Equals("/api/touchline/annotations", StringComparison.OrdinalIgnoreCase))
        {
            if (get)
            {
                await HandleAnnotationsGetAsync(stream, q, authorized, engine);
                return true;
            }
            if (!post) { await Error(stream, 405, "Use GET or POST for annotations."); return true; }
        }

        if (!authorized)
        {
            if (post && !string.IsNullOrWhiteSpace(q.GetValueOrDefault("token")))
                await Error(stream, 403, "This is a read-only link. Notes and drawings cannot be uploaded through it.");
            else
                await Error(stream, 401, "Sign in first.");
            return true;
        }
        if (post && q.ContainsKey("token"))
        {
            await Error(stream, 403, "This is a read-only link. Notes and drawings cannot be uploaded through it.");
            return true;
        }
        if (post && locked)
        {
            await JsonAsync(stream, 423, new { ok = false, locked = true, message = "ScorePlus is locked on the desktop. Ask the operator to unlock it." });
            return true;
        }

        if (path.Equals("/api/touchline/data", StringComparison.OrdinalIgnoreCase) && get)
        {
            await HandleDataAsync(stream, q, engine);
            return true;
        }
        if (path.Equals("/api/touchline/annotations", StringComparison.OrdinalIgnoreCase) && post)
        {
            await HandleAnnotationsPostAsync(stream, q, body, engine);
            return true;
        }
        if (path.Equals("/api/touchline/notes", StringComparison.OrdinalIgnoreCase) && post)
        {
            await HandleNotesPostAsync(stream, q, body, engine);
            return true;
        }
        if (path.Equals("/api/touchline/requests", StringComparison.OrdinalIgnoreCase) && post)
        {
            await HandleRequestPostAsync(stream, q, body, engine);
            return true;
        }
        if (path.Equals("/api/touchline/session", StringComparison.OrdinalIgnoreCase))
        {
            if (get) await HandleSessionGetAsync(stream, q, engine);
            else if (post) await HandleSessionPostAsync(stream, q, body, engine);
            else await Error(stream, 405, "Use GET or POST for the session.");
            return true;
        }
        if (path.Equals("/api/touchline/playbooks", StringComparison.OrdinalIgnoreCase) && post)
        {
            await HandlePlaybookPostAsync(stream, q, body, engine);
            return true;
        }
        if (path.Equals("/api/touchline/playbook", StringComparison.OrdinalIgnoreCase) && get)
        {
            await HandlePlaybookDownloadAsync(stream, q, engine);
            return true;
        }
        if (path.Equals("/api/touchline/scripts", StringComparison.OrdinalIgnoreCase) && post)
        {
            await HandleScriptPostAsync(stream, q, body, engine);
            return true;
        }
        if (path.Equals("/api/touchline/share", StringComparison.OrdinalIgnoreCase) && post)
        {
            await HandleShareCreateAsync(stream, q, body, engine);
            return true;
        }
        if (path.Equals("/api/touchline/packs", StringComparison.OrdinalIgnoreCase) && get)
        {
            var gameId = ResolveGame(q.GetValueOrDefault("game"), null, engine);
            var doc = LoadDoc(gameId);
            await JsonAsync(stream, 200, new { ok = true, packs = PackNodes(doc, DateTimeOffset.UtcNow) });
            return true;
        }
        if (path.Equals("/api/touchline/packs/build", StringComparison.OrdinalIgnoreCase) && post)
        {
            await HandlePackBuildAsync(stream, q, body, engine);
            return true;
        }
        if (path.Equals("/api/touchline/packs/download", StringComparison.OrdinalIgnoreCase) && get)
        {
            await HandlePackDownloadAsync(stream, q, rangeHeader, engine);
            return true;
        }
        if (path.Equals("/api/touchline/packs/action", StringComparison.OrdinalIgnoreCase) && post)
        {
            await HandlePackActionAsync(stream, q, body, engine);
            return true;
        }
        if (path.Equals("/api/touchline/packs/verify", StringComparison.OrdinalIgnoreCase) && get)
        {
            await HandlePackVerifyAsync(stream, q, engine);
            return true;
        }
        if (path.Equals("/api/touchline/packs/estimate", StringComparison.OrdinalIgnoreCase) && (get || post))
        {
            await HandlePackEstimateAsync(stream, q, post ? body : null, engine);
            return true;
        }
        if (path.Equals("/api/touchline/sync", StringComparison.OrdinalIgnoreCase) && post)
        {
            await HandleSyncPostAsync(stream, q, body, engine);
            return true;
        }

        await Error(stream, 404, "Unknown Touchline route.");
        return true;
    }

    // ---------- data ----------

    static async Task HandleDataAsync(NetworkStream stream, Dictionary<string, string> q, GameEngine? engine)
    {
        var gameId = ResolveGame(q.GetValueOrDefault("game"), null, engine);
        var library = LoadLibrary(gameId, engine);
        var doc = LoadDoc(gameId);
        var now = DateTimeOffset.UtcNow;
        var libraryNode = JsonSerializer.SerializeToNode(library, JsonOptions) as JsonObject ?? new JsonObject();
        var playById = library.Plays.Where(play => play is not null)
            .GroupBy(play => play.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        if (libraryNode["plays"] is JsonArray playsArray)
        {
            foreach (var node in playsArray)
            {
                if (node is not JsonObject playNode) continue;
                var id = Str(playNode, "id");
                if (id.Length == 0 || !playById.TryGetValue(id, out var play)) continue;
                long bytes = 0;
                try
                {
                    if (!string.IsNullOrWhiteSpace(play.ClipPath) && File.Exists(play.ClipPath))
                        bytes = new FileInfo(play.ClipPath).Length;
                }
                catch { }
                playNode["clipBytes"] = bytes;
            }
        }
        var summary = GameSummary(gameId, library, engine);
        var user = q.GetValueOrDefault("author", string.Empty).Trim();
        if (user.Length == 0) user = "Remote";
        var payload = new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["serverTime"] = now,
            ["gameId"] = gameId,
            ["activePlayId"] = doc.Session?.PlayId ?? string.Empty,
            ["gameSummary"] = summary,
            ["modes"] = new[] { "live", "review", "coach" },
            ["permissions"] = new Dictionary<string, object?>
            {
                ["canEdit"] = true, ["canUpload"] = true, ["readOnly"] = false, ["reason"] = string.Empty
            },
            ["user"] = user,
            ["library"] = libraryNode,
            ["players"] = BuildPlayers(library),
            ["games"] = BuildGames(gameId, summary, engine),
            ["notes"] = doc.Notes,
            ["playbooks"] = doc.Playbooks,
            ["scripts"] = doc.Scripts,
            ["shareLinks"] = doc.ShareLinks,
            ["packs"] = PackNodes(doc, now),
            ["session"] = doc.Session,
            ["drawFps"] = 30,
            ["clipBase"] = "/api/touchline/clip"
        };
        await JsonAsync(stream, 200, payload);
    }

    // ---------- annotations ----------

    static async Task HandleAnnotationsGetAsync(NetworkStream stream, Dictionary<string, string> q,
        bool authorized, GameEngine? engine)
    {
        var playId = q.GetValueOrDefault("playId", q.GetValueOrDefault("id", string.Empty)).Trim();
        if (playId.Length == 0) { await Error(stream, 400, "Name the play to read drawings for."); return; }
        var token = q.GetValueOrDefault("token", string.Empty).Trim();
        string gameId;
        ReviewLibraryDocument library;
        if (token.Length > 0)
        {
            if (!TryFindShare(token, q.GetValueOrDefault("game"), engine, out gameId, out var sdoc, out var link, out var reason))
            {
                await Error(stream, 403, reason);
                return;
            }
            library = LoadLibrary(gameId, engine);
            if (!ShareAllowsPlay(library, link, playId))
            {
                await Error(stream, 403, "This play is not part of the shared player page.");
                return;
            }
        }
        else
        {
            if (!authorized) { await Error(stream, 401, "Sign in first."); return; }
            gameId = ResolveGame(q.GetValueOrDefault("game"), null, engine);
            library = LoadLibrary(gameId, engine);
        }
        var play = library.FindPlay(playId);
        if (play is null) { await Error(stream, 404, "That play is not in the review library."); return; }
        var annotation = LoadAnnotation(play);
        await JsonAsync(stream, 200, new { ok = true, playId = play.Id, annotation });
    }

    static async Task HandleAnnotationsPostAsync(NetworkStream stream, Dictionary<string, string> q, string body, GameEngine? engine)
    {
        if (!TryParseJsonObject(body, out var root, out var error)) { await Error(stream, 400, error); return; }
        var playId = Str(root, "playId", q.GetValueOrDefault("playId", string.Empty)).Trim();
        if (playId.Length == 0) { await Error(stream, 400, "Name the play to save drawings for."); return; }
        if (!TryProp(root, "annotation", out var annotationElement) || annotationElement.ValueKind != JsonValueKind.Object)
        {
            await Error(stream, 400, "Send the drawing document in annotation.");
            return;
        }
        AnnotationDocument? document;
        try { document = JsonSerializer.Deserialize<AnnotationDocument>(annotationElement.GetRawText(), JsonOptions); }
        catch { await Error(stream, 400, "The drawing document is not valid."); return; }
        if (document is null) { await Error(stream, 400, "The drawing document is empty."); return; }
        var gameId = ResolveGame(q.GetValueOrDefault("game"), Str(root, "gameId"), engine);
        var library = LoadLibrary(gameId, engine);
        var play = library.FindPlay(playId);
        if (play is null) { await Error(stream, 404, "That play is not in the review library."); return; }
        if (string.IsNullOrWhiteSpace(play.ClipPath)) { await Error(stream, 400, "That play has no clip to attach drawings to."); return; }
        document.ClipPath = string.IsNullOrWhiteSpace(document.ClipPath) ? play.ClipPath : document.ClipPath;
        document.Normalize();
        var path = AnnotationStore.PathForClip(play.ClipPath);
        if (!AnnotationStore.Save(document, path)) { await Error(stream, 500, "The drawing file could not be saved."); return; }
        var author = Str(root, "author").Trim();
        ReviewAuditWiring.AuditDraw($"Touchline drawing · {play.Label} · play {play.Id}"
            + (author.Length > 0 ? " · by " + author : string.Empty));
        RaiseChanged($"TOUCHLINE · drawing saved{(author.Length > 0 ? " by " + author : string.Empty)} · {play.Label}");
        await JsonAsync(stream, 200, new { ok = true, annotation = document });
    }

    // ---------- notes and review requests ----------

    static async Task HandleNotesPostAsync(NetworkStream stream, Dictionary<string, string> q, string body, GameEngine? engine)
    {
        if (!TryParseJsonObject(body, out var root, out var error)) { await Error(stream, 400, error); return; }
        var action = Str(root, "action", "add").Trim().ToLowerInvariant();
        var author = Str(root, "author").Trim();
        var gameId = ResolveGame(q.GetValueOrDefault("game"), Str(root, "gameId"), engine);
        var doc = LoadDoc(gameId);
        var path = TouchlineStore.PathForGame(gameId);
        FrameNote? result = null;
        string message = "";
        lock (Gate)
        {
            if (action is "add" or "reply" or "edit")
            {
                FrameNote? incoming;
                try
                {
                    if (TryProp(root, "note", out var noteElement) && noteElement.ValueKind == JsonValueKind.Object)
                        incoming = JsonSerializer.Deserialize<FrameNote>(noteElement.GetRawText(), JsonOptions);
                    else
                        incoming = JsonSerializer.Deserialize<FrameNote>(root.GetRawText(), JsonOptions);
                }
                catch { incoming = null; }
                if (incoming is null) { message = "!The note is not valid."; }
                else
                {
                    incoming.GameId = string.IsNullOrWhiteSpace(incoming.GameId) ? gameId : incoming.GameId.Trim();
                    if (incoming.Author.Length == 0) incoming.Author = author.Length > 0 ? author : "Remote";
                    if (action == "reply" && incoming.ParentId.Length == 0)
                    {
                        var parent = Str(root, "parentId").Trim();
                        if (parent.Length > 0) incoming.ParentId = parent;
                    }
                    if (incoming.PlayId.Length == 0) incoming.PlayId = Str(root, "playId").Trim();
                    if (incoming.Body.Length == 0) { message = "!Write the note first."; }
                    else
                    {
                        if (action == "edit") incoming.UpdatedUtc = DateTimeOffset.UtcNow;
                        else if (incoming.CreatedUtc == default || incoming.UpdatedUtc == default)
                        {
                            var now = DateTimeOffset.UtcNow;
                            if (incoming.CreatedUtc == default) incoming.CreatedUtc = now;
                            if (incoming.UpdatedUtc == default) incoming.UpdatedUtc = now;
                        }
                        var (note, added, conflict) = doc.UpsertNote(incoming);
                        result = note;
                        message = action == "edit"
                            ? $"TOUCHLINE · note edited{(author.Length > 0 ? " by " + author : string.Empty)}"
                            : $"TOUCHLINE · note added{(author.Length > 0 ? " by " + author : string.Empty)}";
                    }
                }
            }
            else if (action is "delete" or "read" or "unread")
            {
                var noteId = Str(root, "noteId").Trim();
                if (noteId.Length == 0 && TryProp(root, "note", out var n) && n.ValueKind == JsonValueKind.Object) noteId = Str(n, "id").Trim();
                if (noteId.Length == 0) message = "!Name the note first.";
                else
                {
                    var existing = doc.Notes.FirstOrDefault(item => string.Equals(item.Id, noteId, StringComparison.OrdinalIgnoreCase));
                    if (existing is null) message = "!That note was not found.";
                    else if (action == "delete")
                    {
                        doc.DeleteNote(noteId);
                        result = doc.Notes.FirstOrDefault(item => string.Equals(item.Id, noteId, StringComparison.OrdinalIgnoreCase));
                        message = "TOUCHLINE · note deleted";
                    }
                    else
                    {
                        var reader = Str(root, "reader", author).Trim();
                        if (reader.Length == 0) reader = "Remote";
                        if (action == "read") doc.MarkNoteRead(noteId, reader);
                        else FrameNotes.MarkUnread(existing, reader);
                        result = existing;
                        message = "TOUCHLINE · note read state updated";
                    }
                }
            }
            else message = "!That note action is not supported.";
            if (!message.StartsWith('!')) TouchlineStore.Save(doc, path);
        }
        if (message.StartsWith('!')) { await Error(stream, 400, message[1..]); return; }
        if (action == "delete")
            ReviewAuditWiring.AuditDelete($"Touchline note · {gameId}" + (author.Length > 0 ? " · by " + author : string.Empty));
        else if (action is "add" or "reply" or "edit")
            ReviewAuditWiring.AuditAction(action == "edit" ? "Note edited" : action == "reply" ? "Note reply" : "Note added",
                $"Touchline note · play {result?.PlayId ?? ""} · {gameId}" + (author.Length > 0 ? " · by " + author : string.Empty));
        RaiseChanged(message);
        await JsonAsync(stream, 200, new { ok = true, note = result, notes = doc.Notes });
    }

    static async Task HandleRequestPostAsync(NetworkStream stream, Dictionary<string, string> q, string body, GameEngine? engine)
    {
        if (!TryParseJsonObject(body, out var root, out var error)) { await Error(stream, 400, error); return; }
        var playId = Str(root, "playId").Trim();
        if (playId.Length == 0) { await Error(stream, 400, "Name the play to mark for review."); return; }
        var gameId = ResolveGame(q.GetValueOrDefault("game"), Str(root, "gameId"), engine);
        var library = LoadLibrary(gameId, engine);
        var play = library.FindPlay(playId);
        if (play is null) { await Error(stream, 404, "That play is not in the review library."); return; }
        var author = Str(root, "author").Trim();
        if (author.Length == 0) author = "Coach";
        var bodyText = Str(root, "body").Trim();
        if (bodyText.Length == 0) bodyText = "Review requested";
        var frame = Math.Max(0, Int(root, "frame", 0));
        var note = new FrameNote
        {
            GameId = gameId, PlayId = playId, Frame = frame, Author = author, Body = bodyText,
            ReviewRequest = true, CreatedUtc = DateTimeOffset.UtcNow, UpdatedUtc = DateTimeOffset.UtcNow
        };
        var doc = LoadDoc(gameId);
        var path = TouchlineStore.PathForGame(gameId);
        FrameNote saved;
        lock (Gate)
        {
            saved = doc.AddNote(note);
            TouchlineStore.Save(doc, path);
        }
        ReviewAuditWiring.AuditMark($"Review requested · {play.Label} · play {play.Id} · by {author}");
        RaiseChanged($"TOUCHLINE · review request from {author} · {play.Label} · {bodyText}");
        await JsonAsync(stream, 200, new { ok = true, note = saved, notes = doc.Notes });
    }

    // ---------- shared session ----------

    static async Task HandleSessionGetAsync(NetworkStream stream, Dictionary<string, string> q, GameEngine? engine)
    {
        var gameId = ResolveGame(q.GetValueOrDefault("game"), null, engine);
        var doc = LoadDoc(gameId);
        await JsonAsync(stream, 200, new { ok = true, session = doc.Session });
    }

    static async Task HandleSessionPostAsync(NetworkStream stream, Dictionary<string, string> q, string body, GameEngine? engine)
    {
        if (!TryParseJsonObject(body, out var root, out var error)) { await Error(stream, 400, error); return; }
        var action = Str(root, "action", "update").Trim().ToLowerInvariant();
        var author = Str(root, "author", Str(root, "name")).Trim();
        if (author.Length == 0) author = "Remote";
        var clientId = Str(root, "clientId").Trim();
        if (clientId.Length == 0) clientId = author;
        var gameId = ResolveGame(q.GetValueOrDefault("game"), Str(root, "gameId"), engine);
        var doc = LoadDoc(gameId);
        var path = TouchlineStore.PathForGame(gameId);
        SharedReviewSession session;
        lock (Gate)
        {
            session = doc.Session?.Copy() ?? new SharedReviewSession { GameId = gameId };
            if (session.GameId.Length == 0) session.GameId = gameId;
            if (action == "leave")
            {
                session.Leave(clientId);
                session.Leave(author);
            }
            else
            {
                if (TryProp(root, "cutupId", out _)) session.CutupId = Str(root, "cutupId").Trim();
                if (TryProp(root, "playId", out _)) session.PlayId = Str(root, "playId").Trim();
                if (TryProp(root, "playTitle", out _)) session.PlayTitle = Str(root, "playTitle").Trim();
                if (TryProp(root, "playIndex", out _)) session.PlayIndex = Math.Clamp(Int(root, "playIndex", session.PlayIndex), 0, 100000);
                if (TryProp(root, "frame", out _)) session.Frame = Math.Clamp(Int(root, "frame", session.Frame), 0, 9999999);
                if (TryProp(root, "positionSeconds", out _)) session.PositionSeconds = Math.Max(0, Double(root, "positionSeconds", session.PositionSeconds));
                if (TryProp(root, "playing", out _)) session.Playing = Bool(root, "playing", session.Playing);
                if (TryProp(root, "driver", out _)) session.Driver = Str(root, "driver").Trim();
                if (TryProp(root, "pointerX", out _)) session.PointerX = Double(root, "pointerX", session.PointerX);
                if (TryProp(root, "pointerY", out _)) session.PointerY = Double(root, "pointerY", session.PointerY);
                if (TryProp(root, "pointerVisible", out _)) session.PointerVisible = Bool(root, "pointerVisible", session.PointerVisible);
                if (TryProp(root, "pointerLabel", out _)) session.PointerLabel = Str(root, "pointerLabel").Trim();
                if (session.Driver.Length == 0 && action == "update") session.Driver = author;
                if (action == "join")
                {
                    var role = Str(root, "role", "review").Trim();
                    session.Join(clientId, author, role.Length > 0 ? role : "review");
                }
                else session.Join(clientId, author, Str(root, "role", "review"));
            }
            doc.SaveSession(session);
            TouchlineStore.Save(doc, path);
        }
        await JsonAsync(stream, 200, new { ok = true, session = doc.Session });
    }

    // ---------- playbooks and practice scripts ----------

    static async Task HandlePlaybookPostAsync(NetworkStream stream, Dictionary<string, string> q, string body, GameEngine? engine)
    {
        if (!TryParseJsonObject(body, out var root, out var error)) { await Error(stream, 400, error); return; }
        var action = Str(root, "action", "save").Trim().ToLowerInvariant();
        var gameId = ResolveGame(q.GetValueOrDefault("game"), Str(root, "gameId"), engine);
        var doc = LoadDoc(gameId);
        var path = TouchlineStore.PathForGame(gameId);
        lock (Gate)
        {
            if (action == "delete")
            {
                var id = Str(root, "id").Trim();
                if (id.Length == 0 && TryProp(root, "playbook", out var pb)) id = Str(pb, "id").Trim();
                if (id.Length > 0) doc.DeletePlaybook(id);
            }
            else
            {
                PlaybookDocument? playbook = null;
                try
                {
                    if (TryProp(root, "playbook", out var element) && element.ValueKind == JsonValueKind.Object)
                        playbook = JsonSerializer.Deserialize<PlaybookDocument>(element.GetRawText(), JsonOptions);
                    else if (root.TryGetProperty("id", out _) || root.TryGetProperty("plays", out _))
                        playbook = JsonSerializer.Deserialize<PlaybookDocument>(root.GetRawText(), JsonOptions);
                }
                catch { playbook = null; }
                if (playbook is null) { error = "The playbook is not valid."; }
                else doc.SavePlaybook(playbook);
            }
            if (error.Length == 0) TouchlineStore.Save(doc, path);
        }
        if (error.Length > 0) { await Error(stream, 400, error); return; }
        if (action == "delete")
            ReviewAuditWiring.AuditDelete($"Touchline playbook · {gameId}");
        await JsonAsync(stream, 200, new { ok = true, playbooks = doc.Playbooks });
    }

    static async Task HandlePlaybookDownloadAsync(NetworkStream stream, Dictionary<string, string> q, GameEngine? engine)
    {
        var gameId = ResolveGame(q.GetValueOrDefault("game"), null, engine);
        var doc = LoadDoc(gameId);
        var id = q.GetValueOrDefault("id", string.Empty).Trim();
        var playbook = string.IsNullOrWhiteSpace(id) ? doc.Playbooks.FirstOrDefault() : doc.FindPlaybook(id);
        if (playbook is null) { await Error(stream, 404, "That playbook was not found."); return; }
        var json = PlaybookFiles.Serialize(playbook);
        var safe = SafeFilePart(playbook.Name, "playbook");
        await WriteBody(stream, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json),
            $"Content-Disposition: attachment; filename=\"{safe}.spbook\"\r\n", null);
    }

    static async Task HandleScriptPostAsync(NetworkStream stream, Dictionary<string, string> q, string body, GameEngine? engine)
    {
        if (!TryParseJsonObject(body, out var root, out var error)) { await Error(stream, 400, error); return; }
        var action = Str(root, "action", "save").Trim().ToLowerInvariant();
        var gameId = ResolveGame(q.GetValueOrDefault("game"), Str(root, "gameId"), engine);
        var doc = LoadDoc(gameId);
        var path = TouchlineStore.PathForGame(gameId);
        lock (Gate)
        {
            if (action == "delete")
            {
                var id = Str(root, "id").Trim();
                if (id.Length == 0 && TryProp(root, "script", out var s)) id = Str(s, "id").Trim();
                if (id.Length > 0) doc.DeleteScript(id);
            }
            else
            {
                PracticeScript? script = null;
                try
                {
                    if (TryProp(root, "script", out var element) && element.ValueKind == JsonValueKind.Object)
                        script = JsonSerializer.Deserialize<PracticeScript>(element.GetRawText(), JsonOptions);
                    else if (root.TryGetProperty("id", out _) || root.TryGetProperty("segments", out _))
                        script = JsonSerializer.Deserialize<PracticeScript>(root.GetRawText(), JsonOptions);
                }
                catch { script = null; }
                if (script is null) error = "The practice script is not valid.";
                else doc.SaveScript(script);
            }
            if (error.Length == 0) TouchlineStore.Save(doc, path);
        }
        if (error.Length > 0) { await Error(stream, 400, error); return; }
        if (action == "delete")
            ReviewAuditWiring.AuditDelete($"Touchline practice script · {gameId}");
        await JsonAsync(stream, 200, new { ok = true, scripts = doc.Scripts });
    }

    // ---------- player pages and expiring share links ----------

    static async Task HandleShareCreateAsync(NetworkStream stream, Dictionary<string, string> q, string body, GameEngine? engine)
    {
        if (!TryParseJsonObject(body, out var root, out var error)) { await Error(stream, 400, error); return; }
        var action = Str(root, "action", "create").Trim().ToLowerInvariant();
        var gameId = ResolveGame(q.GetValueOrDefault("game"), Str(root, "gameId"), engine);
        var doc = LoadDoc(gameId);
        var path = TouchlineStore.PathForGame(gameId);
        ShareLink? created = null;
        if (action == "revoke")
        {
            var token = Str(root, "token").Trim();
            if (token.Length == 0) { await Error(stream, 400, "Name the share link to revoke."); return; }
            lock (Gate)
            {
                if (!doc.RevokeShareLink(token)) { error = "That share link was not found."; }
                else TouchlineStore.Save(doc, path);
            }
            if (error.Length > 0) { await Error(stream, 404, error); return; }
            await JsonAsync(stream, 200, new { ok = true, link = doc.FindShareLink(token), links = doc.ShareLinks });
            return;
        }
        if (action != "create") { await Error(stream, 400, "That share action is not supported."); return; }
        var library = LoadLibrary(gameId, engine);
        var playerId = Str(root, "playerId").Trim();
        var playerName = Str(root, "playerName").Trim();
        if (playerName.Length == 0 && TryProp(root, "player", out var playerElement) && playerElement.ValueKind == JsonValueKind.Object)
        {
            playerId = Str(playerElement, "id").Trim();
            playerName = Str(playerElement, "name").Trim();
        }
        playerName = ResolvePlayerName(library, playerId, playerName);
        if (string.IsNullOrWhiteSpace(playerName))
        {
            await Error(stream, 400, "Choose a player before making a share link.");
            return;
        }
        var minutes = Double(root, "expiresMinutes", 7 * 24 * 60);
        if (minutes <= 0) minutes = 7 * 24 * 60;
        minutes = Math.Clamp(minutes, 1, 60 * 24 * 60);
        var createdBy = Str(root, "createdBy", Str(root, "author")).Trim();
        if (createdBy.Length == 0) createdBy = "Remote";
        var link = ShareLinkRules.Create(gameId, playerId, playerName, createdBy, TimeSpan.FromMinutes(minutes), DateTimeOffset.UtcNow, readOnly: true);
        lock (Gate)
        {
            created = doc.SaveShareLink(link);
            TouchlineStore.Save(doc, path);
        }
        await JsonAsync(stream, 200, new { ok = true, link = created, links = doc.ShareLinks });
    }

    static async Task HandleSharePageAsync(NetworkStream stream, string token, Dictionary<string, string> q, GameEngine? engine)
    {
        if (!TryFindShare(token, q.GetValueOrDefault("game"), engine, out var gameId, out var doc, out var link, out var reason))
        {
            await Error(stream, 403, reason);
            return;
        }
        var library = LoadLibrary(gameId, engine);
        var playerName = ResolvePlayerName(library, link.PlayerId, link.PlayerName);
        var team = string.Empty;
        var basePage = PlayerPage.Build(library, doc, link.PlayerId, playerName, team, null);
        var annotations = new Dictionary<string, AnnotationDocument>(StringComparer.OrdinalIgnoreCase);
        var drawings = new List<AnnotationDocument>();
        foreach (var play in basePage.Plays)
        {
            if (!play.HasClip) continue;
            var annotation = LoadAnnotation(play);
            annotations[play.Id] = annotation;
            drawings.Add(annotation);
        }
        var page = PlayerPage.Build(library, doc, link.PlayerId, playerName, basePage.Team, drawings);
        await JsonAsync(stream, 200, new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["readOnly"] = true,
            ["expiresUtc"] = link.ExpiresUtc,
            ["token"] = link.Token,
            ["player"] = new { id = link.PlayerId, name = page.PlayerName, team = page.Team },
            ["page"] = page,
            ["plays"] = page.Plays,
            ["notes"] = page.Notes,
            ["annotations"] = annotations,
            ["gameSummary"] = GameSummary(gameId, library, engine),
            ["gameId"] = gameId,
            ["clipBase"] = "/api/touchline/clip"
        });
    }

    // ---------- clip streaming ----------

    static async Task HandleClipAsync(NetworkStream stream, Dictionary<string, string> q, string? rangeHeader,
        bool authorized, GameEngine? engine)
    {
        var playId = q.GetValueOrDefault("id", q.GetValueOrDefault("playId", string.Empty)).Trim();
        if (playId.Length == 0) { await Error(stream, 400, "Name the play whose clip to play."); return; }
        var token = q.GetValueOrDefault("token", string.Empty).Trim();
        string gameId;
        ReviewLibraryDocument library;
        if (token.Length > 0)
        {
            if (!TryFindShare(token, q.GetValueOrDefault("game"), engine, out gameId, out _, out var link, out var reason))
            {
                await Error(stream, 403, reason);
                return;
            }
            library = LoadLibrary(gameId, engine);
            if (!ShareAllowsPlay(library, link, playId))
            {
                await Error(stream, 403, "This play is not part of the shared player page.");
                return;
            }
        }
        else
        {
            if (!authorized) { await Error(stream, 401, "Sign in first."); return; }
            gameId = ResolveGame(q.GetValueOrDefault("game"), null, engine);
            library = LoadLibrary(gameId, engine);
        }
        var play = library.FindPlay(playId);
        if (play is null) { await Error(stream, 404, "That play is not in the review library."); return; }
        if (string.IsNullOrWhiteSpace(play.ClipPath) || !File.Exists(play.ClipPath))
        {
            await Error(stream, 404, "That play has no clip file.");
            return;
        }
        await StreamFileAsync(stream, play.ClipPath, rangeHeader, ContentTypeFor(play.ClipPath));
    }

    // ---------- offline packs ----------

    static async Task HandlePackBuildAsync(NetworkStream stream, Dictionary<string, string> q, string body, GameEngine? engine)
    {
        if (!TryParseJsonObject(body, out var root, out var error)) { await Error(stream, 400, error); return; }
        var gameId = ResolveGame(q.GetValueOrDefault("game"), Str(root, "gameId"), engine);
        var library = LoadLibrary(gameId, engine);
        var doc = LoadDoc(gameId);
        var playIds = StrList(root, "playIds");
        var options = ReadPackOptions(root);
        options.IncludeNotes = true;
        options.IncludeAnnotations = true;
        var folder = TouchlineStore.PacksFolder;
        try { Directory.CreateDirectory(folder); } catch { }
        var temp = Path.Combine(folder, "build-" + Guid.NewGuid().ToString("N") + ".zip");
        OfflinePackBuildResult result;
        try
        {
            result = TouchlinePackBuilder.Build(library, temp, playIds, options, doc, CancellationToken.None);
        }
        catch (Exception ex)
        {
            CleanupBuildTemp(temp);
            await Error(stream, 500, "Could not build offline pack: " + ex.Message);
            return;
        }
        if (!result.Ok || result.Manifest is null)
        {
            CleanupBuildTemp(temp);
            await JsonAsync(stream, 500, new { ok = false, message = result.Message, warnings = result.Warnings });
            return;
        }
        result.Manifest.GameId = string.IsNullOrWhiteSpace(result.Manifest.GameId) ? gameId : result.Manifest.GameId.Trim();
        result.Manifest.Normalize();
        var final = PackPath(result.Manifest.Id);
        try
        {
            if (File.Exists(final)) File.Delete(final);
            File.Move(temp, final, true);
        }
        catch (Exception ex)
        {
            CleanupBuildTemp(temp);
            await Error(stream, 500, "The offline pack file could not be stored: " + ex.Message);
            return;
        }
        var path = TouchlineStore.PathForGame(gameId);
        lock (Gate)
        {
            doc.RecordPack(result.Manifest.Copy());
            TouchlineStore.Save(doc, path);
        }
        ReviewAuditWiring.AuditPublish($"Touchline offline pack · {result.Manifest.Name} · {result.Manifest.PlayIds.Count} play{(result.Manifest.PlayIds.Count == 1 ? "" : "s")} · {final}");
        await JsonAsync(stream, 200, new
        {
            ok = true, manifest = result.Manifest, message = result.Message, warnings = result.Warnings,
            packs = PackNodes(doc, DateTimeOffset.UtcNow)
        });
    }

    static OfflinePackOptions ReadPackOptions(JsonElement root)
    {
        var options = new OfflinePackOptions
        {
            Name = Truncate(Str(root, "name").Trim(), MaxPackNameLength),
            CutupId = Str(root, "cutupId").Trim(),
            FilterDescription = Truncate(Str(root, "filterDescription", Str(root, "filter")).Trim(), 1000),
            Quality = ParseQuality(Str(root, "quality", "High1080")),
            Pinned = Bool(root, "pinned", false),
            Author = Str(root, "author").Trim()
        };
        if (TryProp(root, "filter", out var filterEl) && filterEl.ValueKind == JsonValueKind.Object)
        {
            try { options.Filter = JsonSerializer.Deserialize<PlayFilter>(filterEl.GetRawText(), JsonOptions); }
            catch { options.Filter = null; }
        }
        if (TryProp(root, "expiresUtc", out var expiresEl) && expiresEl.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(expiresEl.GetString(), out var expires)) options.ExpiresUtc = expires;
        else
        {
            var days = Double(root, "expiresDays", Double(root, "expiryDays", double.NaN));
            var minutes = Double(root, "expiresMinutes", Double(root, "expiryMinutes", double.NaN));
            if (!double.IsNaN(days) && days > 0) options.ExpiresUtc = DateTimeOffset.UtcNow.AddDays(Math.Min(days, 3650));
            else if (!double.IsNaN(minutes) && minutes > 0) options.ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(Math.Min(minutes, 3650 * 24 * 60));
        }
        return options;
    }

    static async Task HandlePackDownloadAsync(NetworkStream stream, Dictionary<string, string> q, string? rangeHeader, GameEngine? engine)
    {
        var gameId = ResolveGame(q.GetValueOrDefault("game"), null, engine);
        var doc = LoadDoc(gameId);
        var id = q.GetValueOrDefault("id", q.GetValueOrDefault("pack", string.Empty)).Trim();
        var pack = doc.Packs.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
        if (pack is null) { await Error(stream, 404, "That offline pack is not stored on the desktop."); return; }
        var path = PackPath(pack.Id);
        if (!File.Exists(path)) { await Error(stream, 404, "That offline pack file is missing."); return; }
        var etag = "\"" + SafePackId(pack.Id) + "-" + pack.UpdatedUtc.UtcTicks.ToString() + "\"";
        var extra = $"ETag: {etag}\r\n";
        await StreamFileAsync(stream, path, rangeHeader, "application/zip", extra, SafeFilePart(pack.Name, "pack") + ".zip");
    }

    static async Task HandlePackActionAsync(NetworkStream stream, Dictionary<string, string> q, string body, GameEngine? engine)
    {
        if (!TryParseJsonObject(body, out var root, out var error)) { await Error(stream, 400, error); return; }
        var action = Str(root, "action").Trim().ToLowerInvariant();
        var id = Str(root, "id").Trim();
        if (id.Length == 0) { await Error(stream, 400, "Name the offline pack."); return; }
        var gameId = ResolveGame(q.GetValueOrDefault("game"), Str(root, "gameId"), engine);
        var path = TouchlineStore.PathForGame(gameId);
        var doc = LoadDoc(gameId);
        JsonObject? manifestNode = null;
        var packNames = doc.Packs.GroupBy(pack => pack.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Name, StringComparer.OrdinalIgnoreCase);
        var deletedPacks = new List<string>();
        if (action == "refresh")
        {
            var existing = doc.Packs.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (existing is null) { await Error(stream, 404, "That offline pack is not stored on the desktop."); return; }
            var library = LoadLibrary(gameId, engine);
            var options = new OfflinePackOptions
            {
                Name = existing.Name, CutupId = existing.CutupId, FilterDescription = existing.FilterDescription,
                Quality = existing.Quality, ExpiresUtc = existing.ExpiresUtc, Pinned = existing.Pinned,
                IncludeNotes = true, IncludeAnnotations = true
            };
            var folder = TouchlineStore.PacksFolder;
            try { Directory.CreateDirectory(folder); } catch { }
            var temp = Path.Combine(folder, "refresh-" + Guid.NewGuid().ToString("N") + ".zip");
            OfflinePackBuildResult built;
            try { built = TouchlinePackBuilder.Build(library, temp, existing.PlayIds, options, doc, CancellationToken.None); }
            catch (Exception ex)
            {
                CleanupBuildTemp(temp);
                await Error(stream, 500, "Could not refresh the offline pack: " + ex.Message);
                return;
            }
            if (!built.Ok || built.Manifest is null)
            {
                CleanupBuildTemp(temp);
                await Error(stream, 500, built.Message);
                return;
            }
            var refreshed = built.Manifest;
            refreshed.Id = existing.Id;
            refreshed.CreatedUtc = existing.CreatedUtc;
            refreshed.UpdatedUtc = DateTimeOffset.UtcNow;
            refreshed.Pinned = existing.Pinned;
            refreshed.ExpiresUtc = existing.ExpiresUtc;
            refreshed.GameId = gameId;
            refreshed.Normalize();
            try
            {
                PatchManifest(temp, manifest =>
                {
                    manifest.Id = refreshed.Id;
                    manifest.CreatedUtc = refreshed.CreatedUtc;
                    manifest.UpdatedUtc = refreshed.UpdatedUtc;
                    manifest.Pinned = refreshed.Pinned;
                    manifest.ExpiresUtc = refreshed.ExpiresUtc;
                    manifest.GameId = refreshed.GameId;
                });
                var final = PackPath(existing.Id);
                if (File.Exists(final)) File.Delete(final);
                File.Move(temp, final, true);
            }
            catch (Exception ex)
            {
                CleanupBuildTemp(temp);
                await Error(stream, 500, "The refreshed pack could not be stored: " + ex.Message);
                return;
            }
            lock (Gate)
            {
                doc.RecordPack(refreshed);
                TouchlineStore.Save(doc, path);
            }
            ReviewAuditWiring.AuditPublish($"Touchline offline pack refreshed · {refreshed.Name} · {refreshed.PlayIds.Count} play{(refreshed.PlayIds.Count == 1 ? "" : "s")}");
            manifestNode = JsonSerializer.SerializeToNode(refreshed, JsonOptions) as JsonObject;
            await JsonAsync(stream, 200, new { ok = true, packs = PackNodes(doc, DateTimeOffset.UtcNow), manifest = manifestNode });
            return;
        }
        lock (Gate)
        {
            var pack = doc.Packs.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (pack is null) { error = "That offline pack is not stored on the desktop."; }
            else if (action == "pin" || action == "unpin")
            {
                pack.Pinned = action == "pin";
                pack.UpdatedUtc = DateTimeOffset.UtcNow;
                TouchlineStore.Save(doc, path);
                manifestNode = JsonSerializer.SerializeToNode(pack, JsonOptions) as JsonObject;
            }
            else if (action == "delete")
            {
                deletedPacks.Add(pack.Name);
                doc.RemovePack(id);
                TouchlineStore.Save(doc, path);
                try { if (File.Exists(PackPath(id))) File.Delete(PackPath(id)); } catch { }
            }
            else if (action == "clearexpired")
            {
                var removed = doc.PruneExpiredPacks(DateTimeOffset.UtcNow);
                TouchlineStore.Save(doc, path);
                foreach (var removedId in removed)
                {
                    deletedPacks.Add(packNames.TryGetValue(removedId, out var packName) ? packName : removedId);
                    try { if (File.Exists(PackPath(removedId))) File.Delete(PackPath(removedId)); } catch { }
                }
            }
            else error = "That offline pack action is not supported.";
        }
        if (error.Length > 0)
        {
            await Error(stream, error.StartsWith("That offline pack is not", StringComparison.Ordinal) ? 404 : 400, error);
            return;
        }
        foreach (var deleted in deletedPacks)
            ReviewAuditWiring.AuditDelete($"Touchline offline pack · {deleted}");
        await JsonAsync(stream, 200, new { ok = true, packs = PackNodes(doc, DateTimeOffset.UtcNow), manifest = manifestNode });
    }

    static async Task HandlePackVerifyAsync(NetworkStream stream, Dictionary<string, string> q, GameEngine? engine)
    {
        var gameId = ResolveGame(q.GetValueOrDefault("game"), null, engine);
        var doc = LoadDoc(gameId);
        var id = q.GetValueOrDefault("id", q.GetValueOrDefault("pack", string.Empty)).Trim();
        var pack = doc.Packs.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
        if (pack is null) { await Error(stream, 404, "That offline pack is not stored on the desktop."); return; }
        var verification = TouchlinePackBuilder.Verify(PackPath(pack.Id));
        await JsonAsync(stream, 200, new
        {
            ok = verification.Ok, manifest = pack,
            verify = new { ok = verification.Ok, badFile = verification.BadFile, detail = verification.Detail, missingFiles = verification.MissingFiles, checkedFiles = verification.CheckedFiles }
        });
    }

    static async Task HandlePackEstimateAsync(NetworkStream stream, Dictionary<string, string> q, string? body, GameEngine? engine)
    {
        JsonElement root = default;
        var bodyGame = string.Empty;
        if (!string.IsNullOrWhiteSpace(body) && TryParseJsonObject(body, out var parsed, out _))
        {
            root = parsed;
            bodyGame = Str(root, "gameId");
        }
        var gameId = ResolveGame(q.GetValueOrDefault("game"), bodyGame, engine);
        var library = LoadLibrary(gameId, engine);
        var ids = root.ValueKind == JsonValueKind.Object ? StrList(root, "playIds") : new List<string>();
        if (ids.Count == 0)
        {
            var csv = q.GetValueOrDefault("playIds", q.GetValueOrDefault("ids", string.Empty));
            ids = csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        }
        var options = root.ValueKind == JsonValueKind.Object ? ReadPackOptions(root) : new OfflinePackOptions();
        var cutupId = root.ValueKind == JsonValueKind.Object ? Str(root, "cutupId") : q.GetValueOrDefault("cutupId", string.Empty);
        var estimate = TouchlinePackBuilder.Estimate(library, ids, options, cutupId, null);
        await JsonAsync(stream, 200, new { ok = true, estimate });
    }

    // ---------- offline sync back ----------

    static async Task HandleSyncPostAsync(NetworkStream stream, Dictionary<string, string> q, string body, GameEngine? engine)
    {
        if (!TryParseJsonObject(body, out var root, out var error)) { await Error(stream, 400, error); return; }
        var author = Str(root, "author").Trim();
        if (author.Length == 0) author = "Remote";
        var gameId = ResolveGame(q.GetValueOrDefault("game"), Str(root, "gameId"), engine);
        var library = LoadLibrary(gameId, engine);
        var doc = LoadDoc(gameId);
        var path = TouchlineStore.PathForGame(gameId);
        var batch = new OfflineSyncBatch
        {
            GameId = gameId, Author = author, ClientId = Str(root, "clientId").Trim(),
            ClientTimeUtc = DateTimeOffset.UtcNow
        };
        if (TryProp(root, "notes", out var notesEl) && notesEl.ValueKind == JsonValueKind.Array)
        {
            try { batch.Notes = JsonSerializer.Deserialize<List<FrameNote>>(notesEl.GetRawText(), JsonOptions) ?? []; }
            catch { batch.Notes = []; }
        }
        var updatedPlayIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (TryProp(root, "drawings", out var drawingsEl) && drawingsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in drawingsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var playId = Str(item, "playId").Trim();
                AnnotationDocument? annotation = null;
                try
                {
                    if (TryProp(item, "annotation", out var annotationEl) && annotationEl.ValueKind == JsonValueKind.Object)
                        annotation = JsonSerializer.Deserialize<AnnotationDocument>(annotationEl.GetRawText(), JsonOptions);
                    else if (TryProp(item, "document", out var documentEl) && documentEl.ValueKind == JsonValueKind.Object)
                        annotation = JsonSerializer.Deserialize<AnnotationDocument>(documentEl.GetRawText(), JsonOptions);
                }
                catch { annotation = null; }
                if (annotation is null) continue;
                var play = string.IsNullOrWhiteSpace(playId) ? null : library.FindPlay(playId);
                var clipPath = Str(item, "clipPath").Trim();
                if (clipPath.Length == 0 && play is not null) clipPath = play.ClipPath;
                var updated = DateTimeOffset.UtcNow;
                if (TryProp(item, "updatedUtc", out var updatedEl) && updatedEl.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(updatedEl.GetString(), out var parsedUpdated)) updated = parsedUpdated;
                batch.Drawings.Add(new OfflineDrawingEdit
                {
                    PlayId = playId, ClipPath = clipPath, Document = annotation, UpdatedUtc = updated,
                    Author = Str(item, "author", author).Trim(), ClientId = batch.ClientId
                });
            }
        }
        OfflineSyncBatch? appliedBatch = null;
        TouchlineSyncResult? result = null;
        var savedDrawings = new List<string>();
        lock (Gate)
        {
            appliedBatch = batch.CopyForSync();
            result = doc.ApplyOfflineSync(appliedBatch);
            foreach (var drawing in result.Drawings)
            {
                var clipPath = drawing.ClipPath;
                if (clipPath.Length == 0 && drawing.PlayId.Length > 0)
                    clipPath = library.FindPlay(drawing.PlayId)?.ClipPath ?? string.Empty;
                if (clipPath.Length == 0) { result.Warnings.Add("A drawing had no clip path."); continue; }
                drawing.Document.ClipPath = string.IsNullOrWhiteSpace(drawing.Document.ClipPath) ? clipPath : drawing.Document.ClipPath;
                drawing.Document.Normalize();
                if (AnnotationStore.Save(drawing.Document, AnnotationStore.PathForClip(clipPath)))
                {
                    if (drawing.PlayId.Length > 0) updatedPlayIds.Add(drawing.PlayId);
                    var label = string.IsNullOrWhiteSpace(drawing.PlayId) ? clipPath : $"play {drawing.PlayId}";
                    savedDrawings.Add(label + (string.IsNullOrWhiteSpace(drawing.Author) ? "" : " · by " + drawing.Author.Trim()));
                }
                else result.Warnings.Add("A drawing sidecar could not be saved.");
            }
            if (TryProp(root, "reads", out var readsEl) && readsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in readsEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var noteId = Str(item, "noteId", Str(item, "id")).Trim();
                    var reader = Str(item, "reader", author).Trim();
                    if (reader.Length == 0) reader = author;
                    if (noteId.Length == 0) continue;
                    if (Bool(item, "read", true)) doc.MarkNoteRead(noteId, reader);
                    else
                    {
                        var note = doc.Notes.FirstOrDefault(candidate =>
                            string.Equals(candidate.Id, noteId, StringComparison.OrdinalIgnoreCase));
                        FrameNotes.MarkUnread(note, reader);
                    }
                }
            }
            TouchlineStore.Save(doc, path);
        }
        foreach (var savedDraw in savedDrawings)
            ReviewAuditWiring.AuditDraw($"Touchline offline drawing · {savedDraw}");
        if (result.NotesAdded + result.NotesUpdated + result.NotesConflicted > 0)
            ReviewAuditWiring.AuditAction("Note sync",
                $"Touchline offline sync from {author} · {result.NotesAdded} added, {result.NotesUpdated} updated, {result.NotesConflicted} conflicted");
        RaiseChanged($"TOUCHLINE · offline sync from {author} · {result.NotesAdded + result.NotesUpdated + result.NotesConflicted} note(s), {result.DrawingsAccepted} drawing(s)");
        await JsonAsync(stream, 200, new
        {
            ok = true, notes = doc.Notes, annotationsUpdated = updatedPlayIds.ToList(),
            result = new
            {
                notesAdded = result.NotesAdded, notesUpdated = result.NotesUpdated,
                notesConflicted = result.NotesConflicted, drawingsAccepted = result.DrawingsAccepted,
                warnings = result.Warnings
            }
        });
    }

    // ---------- helpers ----------

    static void RaiseChanged(string message)
    {
        try { Changed?.Invoke(message); } catch { }
    }

    /// <summary>Removes a failed pack staging file, and the builder's own partial beside it.</summary>
    static void CleanupBuildTemp(string temp)
    {
        foreach (var path in new[] { temp, temp + ".tmp" })
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    static string ResolveGame(string? requested, string? bodyGameId, GameEngine? engine)
    {
        if (!string.IsNullOrWhiteSpace(requested)) return requested.Trim();
        if (!string.IsNullOrWhiteSpace(bodyGameId)) return bodyGameId.Trim();
        try
        {
            var live = (engine?.State?.GameId ?? string.Empty).Trim();
            if (live.Length > 0) return live;
        }
        catch { }
        try
        {
            var hubGame = ReviewHub.Current?.GameId;
            if (!string.IsNullOrWhiteSpace(hubGame)) return hubGame.Trim();
        }
        catch { }
        return "game";
    }

    static TouchlineDocument LoadDoc(string gameId)
    {
        var doc = TouchlineStore.Load(TouchlineStore.PathForGame(gameId), gameId);
        if (string.IsNullOrWhiteSpace(doc.GameId)) doc.GameId = gameId;
        doc.Normalize();
        return doc;
    }

    static ReviewLibraryDocument LoadLibrary(string gameId, GameEngine? engine)
    {
        try
        {
            var hub = ReviewHub.Current;
            if (hub is not null)
            {
                var live = hub.Snapshot();
                if (string.IsNullOrWhiteSpace(live.GameId)) live.GameId = gameId;
                if (string.Equals(live.GameId, gameId, StringComparison.OrdinalIgnoreCase)) return live;
            }
        }
        catch { }
        var library = ReviewLibraryStore.Load(ReviewLibraryStore.PathForGame(gameId), gameId);
        if (string.IsNullOrWhiteSpace(library.GameId)) library.GameId = gameId;
        return library;
    }

    static object GameSummary(string gameId, ReviewLibraryDocument library, GameEngine? engine)
    {
        GameState? state = null;
        try
        {
            if (engine is not null)
            {
                var stateGame = (engine.State.GameId ?? string.Empty).Trim();
                if (stateGame.Length == 0 || string.Equals(stateGame, gameId, StringComparison.OrdinalIgnoreCase))
                    state = engine.State;
            }
        }
        catch { }
        var play = library.Plays.FirstOrDefault(item => string.Equals(item.GameId, gameId, StringComparison.OrdinalIgnoreCase))
            ?? library.Plays.FirstOrDefault();
        var clock = string.Empty;
        if (state is not null)
        {
            try { clock = GameEngine.FormatClock(state.ClockSeconds); } catch { }
        }
        return new Dictionary<string, object?>
        {
            ["gameId"] = gameId,
            ["homeTeam"] = state?.HomeTeam ?? play?.HomeTeam ?? "HOME",
            ["awayTeam"] = state?.AwayTeam ?? play?.AwayTeam ?? "VISITORS",
            ["homeScore"] = state?.HomeScore ?? play?.HomeScore ?? 0,
            ["awayScore"] = state?.AwayScore ?? play?.AwayScore ?? 0,
            ["period"] = state?.Period ?? play?.Period ?? 0,
            ["clock"] = clock.Length > 0 ? clock : (play?.GameClock ?? string.Empty),
            ["gameName"] = (state?.GameName ?? play?.GameName ?? string.Empty).Trim()
        };
    }

    static List<object> BuildPlayers(ReviewLibraryDocument library)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<object>();
        void Add(string? id, string? name, int number, string? team)
        {
            var clean = (name ?? string.Empty).Trim();
            if (clean.Length == 0 || !seen.Add(clean)) return;
            list.Add(new
            {
                id = string.IsNullOrWhiteSpace(id) ? clean : id.Trim(),
                name = clean, number, team = (team ?? string.Empty).Trim()
            });
        }
        try
        {
            foreach (var roster in RosterStore.All())
            {
                if (roster is null) continue;
                foreach (var player in roster.Players ?? [])
                {
                    var display = $"{player.Number} {player.Name}".Trim();
                    Add(player.Id, display, player.Number, roster.Name);
                    if (!string.IsNullOrWhiteSpace(player.Name)) Add(player.Id + ":" + player.Number, player.Name, player.Number, roster.Name);
                }
            }
        }
        catch { }
        foreach (var play in library.Plays)
        {
            Add(play.PlayerName, play.PlayerName, 0, play.Team);
            Add(play.SelectedPlayer, play.SelectedPlayer, 0, play.Team);
        }
        return list;
    }

    static List<object> BuildGames(string currentGameId, object currentSummary, GameEngine? engine)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<object>();
        var summaryName = string.Empty;
        try
        {
            var summaryNode = JsonSerializer.SerializeToNode(currentSummary, JsonOptions) as JsonObject;
            if (summaryNode is not null)
            {
                var gameName = Str(summaryNode, "gameName");
                var home = Str(summaryNode, "homeTeam");
                var away = Str(summaryNode, "awayTeam");
                summaryName = gameName.Length > 0 ? gameName : (home.Length > 0 && away.Length > 0 ? $"{home} vs {away}" : currentGameId);
            }
        }
        catch { }
        void Add(string id, string name)
        {
            id = (id ?? string.Empty).Trim();
            if (id.Length == 0 || !seen.Add(id)) return;
            if (name.Length == 0) name = id;
            list.Add(new { id, gameId = id, name });
        }
        Add(currentGameId, summaryName);
        try
        {
            var folder = AppPaths.Combine("review");
            if (Directory.Exists(folder))
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
                {
                    var baseName = Path.GetFileNameWithoutExtension(file);
                    if (baseName.EndsWith(".annotations", StringComparison.OrdinalIgnoreCase)) continue;
                    if (baseName.StartsWith("touchline-", StringComparison.OrdinalIgnoreCase))
                    {
                        var suffix = baseName["touchline-".Length..];
                        var doc = TouchlineStore.Load(file, suffix);
                        Add(string.IsNullOrWhiteSpace(doc.GameId) ? suffix : doc.GameId, suffix);
                    }
                    else
                    {
                        var library = ReviewLibraryStore.Load(file, baseName);
                        Add(string.IsNullOrWhiteSpace(library.GameId) ? baseName : library.GameId, baseName);
                    }
                    if (list.Count >= 50) break;
                }
            }
        }
        catch { }
        return list;
    }

    static List<JsonObject> PackNodes(TouchlineDocument doc, DateTimeOffset now)
    {
        var list = new List<JsonObject>();
        foreach (var pack in doc.Packs)
        {
            var node = JsonSerializer.SerializeToNode(pack, JsonOptions) as JsonObject ?? new JsonObject();
            var path = PackPath(pack.Id);
            long bytes = 0;
            var exists = false;
            try
            {
                var info = new FileInfo(path);
                exists = info.Exists;
                if (exists) bytes = info.Length;
            }
            catch { }
            node["zipBytes"] = bytes;
            node["exists"] = exists;
            node["expired"] = pack.IsExpired(now);
            list.Add(node);
        }
        return list;
    }

    static string PackPath(string? id) => Path.Combine(TouchlineStore.PacksFolder, SafePackId(id) + ".zip");

    static string SafePackId(string? value)
    {
        var raw = (value ?? string.Empty).Trim();
        var safe = new string(raw.Where(character => char.IsLetterOrDigit(character) || character is '-' or '_').ToArray());
        if (safe.Length == 0) safe = "pack";
        return safe.Length > 80 ? safe[..80] : safe;
    }

    static string SafeFilePart(string? value, string fallback)
    {
        var raw = (value ?? string.Empty).Trim();
        var builder = new StringBuilder();
        foreach (var character in raw)
            builder.Append(char.IsLetterOrDigit(character) || character is '-' or '_' or ' ' ? character : '_');
        var safe = builder.ToString().Trim().Replace(' ', '_');
        if (safe.Length == 0) safe = fallback;
        return safe.Length > 64 ? safe[..64] : safe;
    }

    static PackQuality ParseQuality(string? value)
    {
        if (Enum.TryParse<PackQuality>((value ?? string.Empty).Trim(), true, out var quality) && Enum.IsDefined(quality))
            return quality;
        return PackQuality.High1080;
    }

    static AnnotationDocument LoadAnnotation(PlayRecord play)
    {
        if (play is null || string.IsNullOrWhiteSpace(play.ClipPath)) return AnnotationDocument.Create(play?.ClipPath ?? string.Empty);
        var path = AnnotationStore.PathForClip(play.ClipPath);
        return AnnotationStore.Load(path) ?? AnnotationDocument.Create(play.ClipPath);
    }

    static string ResolvePlayerName(ReviewLibraryDocument library, string? playerId, string? playerName)
    {
        var name = (playerName ?? string.Empty).Trim();
        if (name.Length > 0) return name;
        var id = (playerId ?? string.Empty).Trim();
        if (id.Length == 0) return string.Empty;
        var play = library.Plays.FirstOrDefault(item =>
            string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.PlayerName, id, StringComparison.OrdinalIgnoreCase));
        if (play is not null && !string.IsNullOrWhiteSpace(play.PlayerName)) return play.PlayerName.Trim();
        try
        {
            foreach (var roster in RosterStore.All())
            {
                var player = roster?.Players?.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
                if (player is not null) return $"{player.Number} {player.Name}".Trim();
            }
        }
        catch { }
        return id;
    }

    static bool ShareAllowsPlay(ReviewLibraryDocument library, ShareLink link, string playId)
    {
        var play = library.FindPlay(playId);
        if (play is null) return false;
        var playerName = ResolvePlayerName(library, link.PlayerId, link.PlayerName);
        var page = PlayerPage.Build(library, null, link.PlayerId, playerName, null, null);
        return page.Plays.Any(item => string.Equals(item.Id, playId, StringComparison.OrdinalIgnoreCase));
    }

    static bool TryFindShare(string token, string? preferredGame, GameEngine? engine,
        out string gameId, out TouchlineDocument doc, out ShareLink link, out string reason)
    {
        gameId = string.Empty;
        doc = new TouchlineDocument();
        link = null!;
        reason = string.Empty;
        token = (token ?? string.Empty).Trim();
        if (token.Length == 0) { reason = "No share token was given."; return false; }
        var candidates = new List<(string GameId, string Path)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? id, string? explicitPath = null)
        {
            var clean = (id ?? string.Empty).Trim();
            if (clean.Length == 0) return;
            var path = explicitPath ?? TouchlineStore.PathForGame(clean);
            string full;
            try { full = Path.GetFullPath(path); } catch { return; }
            if (seen.Add(full)) candidates.Add((clean, path));
        }
        if (!string.IsNullOrWhiteSpace(preferredGame)) Add(preferredGame);
        Add(ResolveGame(null, null, engine));
        try
        {
            var folder = AppPaths.Combine("review");
            if (Directory.Exists(folder))
            {
                foreach (var file in Directory.EnumerateFiles(folder, "touchline-*.json"))
                {
                    var baseName = Path.GetFileNameWithoutExtension(file);
                    var suffix = baseName.StartsWith("touchline-", StringComparison.OrdinalIgnoreCase)
                        ? baseName["touchline-".Length..] : baseName;
                    Add(suffix, file);
                }
            }
        }
        catch { }
        foreach (var (candidateId, path) in candidates)
        {
            var candidate = TouchlineStore.Load(path, candidateId);
            var found = candidate.FindShareLink(token);
            if (found is null) continue;
            if (!ShareLinkRules.CanView(found, false, DateTimeOffset.UtcNow, out var why))
            {
                reason = why;
                return false;
            }
            doc = candidate;
            link = found;
            var resolved = string.IsNullOrWhiteSpace(candidate.GameId) ? candidateId : candidate.GameId;
            if (!string.IsNullOrWhiteSpace(found.GameId)) resolved = found.GameId.Trim();
            gameId = resolved;
            return true;
        }
        reason = "That share link was not found.";
        return false;
    }

    static void PatchManifest(string zipPath, Action<OfflinePackManifest> patch)
    {
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Update);
        var entry = zip.GetEntry("manifest.json");
        if (entry is null) return;
        OfflinePackManifest? manifest;
        using (var stream = entry.Open())
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            manifest = JsonSerializer.Deserialize<OfflinePackManifest>(reader.ReadToEnd(), JsonOptions);
        if (manifest is null) return;
        patch(manifest);
        manifest.Normalize();
        entry.Delete();
        var replacement = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
        using var output = replacement.Open();
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, JsonOptions));
        output.Write(bytes, 0, bytes.Length);
    }

    static Dictionary<string, string> ParseQuery(string? query)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in (query ?? string.Empty).Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = pair.IndexOf('=');
            if (split < 0)
            {
                values[Uri.UnescapeDataString(pair.Replace('+', ' '))] = string.Empty;
                continue;
            }
            var key = Uri.UnescapeDataString(pair[..split].Replace('+', ' '));
            var value = Uri.UnescapeDataString(pair[(split + 1)..].Replace('+', ' '));
            values[key] = value;
        }
        return values;
    }

    static bool TryParseJsonObject(string body, out JsonElement root, out string error)
    {
        root = default;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(body))
        {
            error = "Send a JSON object.";
            return false;
        }
        try
        {
            using var parsed = JsonDocument.Parse(body);
            if (parsed.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "Send a JSON object.";
                return false;
            }
            root = parsed.RootElement.Clone();
            return true;
        }
        catch
        {
            error = "The request body is not valid JSON.";
            return false;
        }
    }

    static bool TryProp(JsonElement root, string name, out JsonElement value)
    {
        value = default;
        if (root.ValueKind != JsonValueKind.Object) return false;
        if (root.TryGetProperty(name, out value)) return true;
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            value = property.Value;
            return true;
        }
        return false;
    }

    static string Str(JsonNode? node, string name, string fallback = "")
    {
        if (node is not JsonObject obj) return fallback;
        if (!obj.TryGetPropertyValue(name, out var value) || value is null) return fallback;
        if (value is JsonValue jsonValue)
        {
            try
            {
                if (jsonValue.TryGetValue<string>(out var text)) return text ?? fallback;
            }
            catch { }
            return jsonValue.ToJsonString().Trim('"');
        }
        return value.ToJsonString();
    }

    static string Str(JsonElement root, string name, string fallback = "")
    {
        if (!TryProp(root, name, out var value)) return fallback;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? fallback,
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => fallback
        };
    }

    static int Int(JsonElement root, string name, int fallback)
    {
        if (!TryProp(root, name, out var value)) return fallback;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        return int.TryParse(Str(root, name), out var parsed) ? parsed : fallback;
    }

    static double Double(JsonElement root, string name, double fallback)
    {
        if (!TryProp(root, name, out var value)) return fallback;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)) return number;
        return double.TryParse(Str(root, name), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;
    }

    static bool Bool(JsonElement root, string name, bool fallback)
    {
        if (!TryProp(root, name, out var value)) return fallback;
        if (value.ValueKind == JsonValueKind.True) return true;
        if (value.ValueKind == JsonValueKind.False) return false;
        return bool.TryParse(Str(root, name), out var parsed) ? parsed : fallback;
    }

    static List<string> StrList(JsonElement root, string name)
    {
        var list = new List<string>();
        if (!TryProp(root, name, out var value)) return list;
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    list.Add(item.GetString()!.Trim());
            }
        }
        else if (value.ValueKind == JsonValueKind.String)
        {
            foreach (var item in (value.GetString() ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (item.Length > 0) list.Add(item);
        }
        return list;
    }

    static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    static string ContentTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4",
        ".webm" => "video/webm",
        ".mov" => "video/quicktime",
        ".mkv" => "video/x-matroska",
        ".avi" => "video/x-msvideo",
        ".m4a" => "audio/mp4",
        ".aac" => "audio/aac",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        ".ogg" => "audio/ogg",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".zip" => "application/zip",
        _ => "application/octet-stream"
    };

    // ---------- HTTP plumbing ----------

    static async Task WriteHtml(NetworkStream stream, int status, string html)
    {
        await WriteBody(stream, status, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html ?? string.Empty), null, PageCsp);
    }

    static async Task JsonAsync(NetworkStream stream, int status, object? payload, string? extraHeaders = null)
    {
        var json = JsonSerializer.Serialize(payload, JsonOptions);
        await WriteBody(stream, status, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json),
            extraHeaders, "default-src 'none'");
    }

    static Task Error(NetworkStream stream, int status, string message) =>
        JsonAsync(stream, status, new { ok = false, message });

    static async Task WriteBody(NetworkStream stream, int status, string contentType, byte[] body,
        string? extraHeaders, string? csp)
    {
        var reason = status switch
        {
            200 => "OK", 206 => "Partial Content", 303 => "See Other", 400 => "Bad Request",
            401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed",
            416 => "Range Not Satisfiable", 423 => "Locked", 429 => "Too Many Requests",
            500 => "Internal Server Error", 503 => "Service Unavailable", _ => "OK"
        };
        var head = new StringBuilder()
            .Append($"HTTP/1.1 {status} {reason}\r\n")
            .Append($"Content-Type: {contentType}\r\n")
            .Append($"Content-Length: {body.Length}\r\n")
            .Append("Cache-Control: no-store\r\n")
            .Append("X-Content-Type-Options: nosniff\r\n");
        if (!string.IsNullOrEmpty(csp)) head.Append($"Content-Security-Policy: {csp}\r\n");
        if (!string.IsNullOrEmpty(extraHeaders)) head.Append(extraHeaders);
        head.Append("Connection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.UTF8.GetBytes(head.ToString()));
        if (body.Length > 0) await stream.WriteAsync(body);
        await stream.FlushAsync();
    }

    static async Task StreamFileAsync(NetworkStream stream, string path, string? rangeHeader, string contentType,
        string? extraHeaders = null, string? downloadName = null)
    {
        FileInfo info;
        try
        {
            info = new FileInfo(path);
            if (!info.Exists) { await Error(stream, 404, "The file is missing."); return; }
        }
        catch { await Error(stream, 404, "The file is missing."); return; }
        long start = 0;
        long end = Math.Max(0, info.Length - 1);
        var status = 200;
        var requested = (rangeHeader ?? string.Empty).Trim();
        var hasRange = requested.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) && info.Length > 0;
        if (hasRange)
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
        if (hasRange && start >= info.Length)
        {
            var headers = $"Content-Range: bytes */{info.Length}\r\n";
            await WriteBody(stream, 416, "text/plain; charset=utf-8", Array.Empty<byte>(), headers, null);
            return;
        }
        var length = Math.Max(0, end - start + 1);
        var reason = status == 206 ? "Partial Content" : "OK";
        var head = new StringBuilder()
            .Append($"HTTP/1.1 {status} {reason}\r\n")
            .Append($"Content-Type: {contentType}\r\n")
            .Append($"Content-Length: {length}\r\n")
            .Append("Accept-Ranges: bytes\r\n")
            .Append("Cache-Control: no-store\r\n")
            .Append("X-Content-Type-Options: nosniff\r\n");
        if (status == 206) head.Append($"Content-Range: bytes {start}-{end}/{info.Length}\r\n");
        if (!string.IsNullOrWhiteSpace(downloadName))
        {
            var safe = SafeFilePart(downloadName, "download");
            head.Append($"Content-Disposition: attachment; filename=\"{safe}\"; filename*=UTF-8''{Uri.EscapeDataString(downloadName ?? safe)}\r\n");
        }
        if (!string.IsNullOrEmpty(extraHeaders)) head.Append(extraHeaders);
        head.Append("Connection: close\r\n\r\n");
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
}

internal static class TouchlineRemoteBatchExtensions
{
    /// <summary>Copies a sync batch so the original JSON lists cannot be mutated while saving.</summary>
    public static OfflineSyncBatch CopyForSync(this OfflineSyncBatch batch)
    {
        var copy = new OfflineSyncBatch
        {
            GameId = batch.GameId, ClientId = batch.ClientId, Author = batch.Author,
            ClientTimeUtc = batch.ClientTimeUtc,
            Notes = batch.Notes.Select(note => note.Copy()).ToList(),
            Drawings = batch.Drawings.Select(drawing => drawing.Copy()).ToList()
        };
        copy.Normalize();
        return copy;
    }
}
