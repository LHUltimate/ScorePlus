namespace Scoreboard.Desktop;

/// <summary>
/// Stage 4 Touchline browser client: one page with login, live/review/coach modes, offline packs,
/// shared sessions, notes, drawings, playbook, practice scripts and read-only player share links.
/// The desktop remote server serves these static strings; every action checks permissions on the server.
/// </summary>
public static class TouchlinePage
{
    public static string Manifest() => """
    {
      "name": "ScorePlus Touchline",
      "short_name": "Touchline",
      "description": "Review game film, notes and playbooks on a tablet, online or offline.",
      "start_url": "/touchline",
      "scope": "/",
      "display": "standalone",
      "orientation": "any",
      "background_color": "#0b1118",
      "theme_color": "#0b1118",
      "icons": [
        { "src": "/logo.png", "sizes": "192x192", "type": "image/png", "purpose": "any" },
        { "src": "/logo.png", "sizes": "512x512", "type": "image/png", "purpose": "any maskable" }
      ]
    }
    """;

    public static string ServiceWorker() => """
    const CACHE = 'touchline-shell-v1';
    const SHELL = ['/touchline', '/touchline.webmanifest', '/logo.png'];
    self.addEventListener('install', event => {
      event.waitUntil(caches.open(CACHE).then(cache => cache.addAll(SHELL)).catch(() => null).then(() => self.skipWaiting()));
    });
    self.addEventListener('activate', event => {
      event.waitUntil(caches.keys().then(keys => Promise.all(keys.filter(key => key !== CACHE).map(key => caches.delete(key)))).then(() => self.clients.claim()));
    });
    self.addEventListener('fetch', event => {
      const request = event.request;
      if (request.method !== 'GET') return;
      const url = new URL(request.url);
      if (url.origin !== location.origin) return;
      if (url.pathname.startsWith('/api/') || url.pathname.startsWith('/touchline?') || url.pathname === '/' || url.pathname.startsWith('/watch')) return;
      if (url.pathname === '/touchline' || url.pathname === '/touchline.webmanifest' || url.pathname === '/logo.png') {
        event.respondWith(caches.match(request).then(cached => cached || fetch(request).then(response => {
          const copy = response.clone();
          caches.open(CACHE).then(cache => cache.put(request, copy)).catch(() => null);
          return response;
        }).catch(() => cached)));
      }
    });
    """;

    const string Style = """
        *{box-sizing:border-box}
        html,body{margin:0;padding:0;background:#0b1118;color:#eef3f9;font-family:"Segoe UI",system-ui,-apple-system,sans-serif}
        body{padding:0 0 36px;min-height:100vh}
        a{color:#7fe3c4}
        header.top{position:sticky;top:0;z-index:20;display:flex;align-items:center;gap:8px;flex-wrap:wrap;padding:8px 12px;background:#0b1118;border-bottom:1px solid #1f2a37}
        header.top .mark{height:26px;width:auto}
        .brand{display:flex;flex-direction:column;line-height:1.15}
        .brand b{font-size:12px;letter-spacing:1.6px;color:#9fb0c4}
        .brand span{font-size:11px;color:#5c6b7e}
        nav.modes{display:flex;gap:5px;margin-left:6px;flex-wrap:wrap}
        nav.modes a{font-size:12px;font-weight:700;text-decoration:none;color:#9fb0c4;border:1px solid #263241;border-radius:8px;padding:8px 10px;min-height:38px;display:flex;align-items:center}
        nav.modes a.active{color:#38d7a3;border-color:#14a67c;background:#0f2b24}
        .topright{margin-left:auto;display:flex;align-items:center;gap:6px;flex-wrap:wrap}
        .badge{font-size:10px;font-weight:800;border-radius:6px;padding:4px 7px;letter-spacing:.5px;background:#123c33;color:#38d7a3;border:1px solid #1d6b56}
        .badge.off{background:#2c2410;color:#ffd166;border-color:#6b5620}
        .badge.warnbadge{background:#2a1720;color:#ffd7df;border-color:#5b2634}
        .badge.pin{background:#1b2940;color:#9cc8ff;border-color:#2f4f7a}
        input,select,textarea,button{font-family:inherit;color:#eef3f9;background:#0b1118;border:1px solid #2b394a;border-radius:8px;font-size:14px;min-height:42px}
        input,select{padding:7px 8px}
        textarea{padding:8px;width:100%;resize:vertical}
        button{font-weight:700;font-size:13px;background:#1b2531;padding:9px 11px;cursor:pointer;touch-action:manipulation}
        button:active{background:#26415a}
        button:disabled{opacity:.4;cursor:default}
        button.accent{background:#0b6b50;border-color:#14a67c;color:#eafff7}
        button.small{font-size:11px;min-height:36px;padding:6px 8px}
        button.big{font-size:17px;min-height:58px;padding:14px 18px;border-radius:12px}
        button.danger{background:#2a1720;border-color:#5b2634;color:#ffd7df}
        button.on{background:#123c33;border-color:#14a67c;color:#c9f7e8}
        .muted{color:#7d8da1;font-size:11px}
        .card{background:#131a24;border:1px solid #1f2a37;border-radius:12px;padding:10px;margin-bottom:9px}
        .title{font-size:10px;letter-spacing:1.4px;color:#8fa0b5;font-weight:800;margin:0 0 8px;display:flex;align-items:center;gap:6px;flex-wrap:wrap}
        .title:before{content:"";width:3px;height:11px;border-radius:2px;background:#38d7a3}
        .title .right{margin-left:auto;font-weight:700;letter-spacing:.3px;color:#5c6b7e}
        main{max-width:1280px;margin:0 auto;padding:10px 12px}
        #offlineBanner{display:none;background:#2c2410;border-bottom:1px solid #6b5620;color:#ffd166;font-size:12px;padding:7px 12px;text-align:center}
        #offlineBanner.show{display:block}
        .subtabs{display:flex;gap:6px;overflow-x:auto;padding:2px 0 10px}
        .subtabs button{flex:0 0 auto;min-height:40px;font-size:12px}
        .subtabs button.active{background:#0f2b24;border-color:#14a67c;color:#c9f7e8}
        .workspace{display:grid;grid-template-columns:230px minmax(0,1fr) 290px;gap:9px;align-items:start}
        .workspace.coach{grid-template-columns:minmax(0,1fr);position:relative}
        @media (max-width:1000px){.workspace{grid-template-columns:1fr}.workspace aside#libraryPane{order:2}.workspace aside#sidePane{order:3}}
        .list{display:flex;flex-direction:column;gap:5px;max-height:56vh;overflow:auto}
        .item{text-align:left;display:flex;flex-direction:column;gap:2px;min-height:46px;padding:7px 8px;font-size:12px;background:#101720;border-color:#1f2a37}
        .item.active{border-color:#14a67c;background:#0f2b24}
        .item b{font-size:12px;font-weight:700;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
        .item span{font-size:10px;color:#7d8da1;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
        .row{display:flex;gap:6px;align-items:center;flex-wrap:wrap}
        .row.grow>*{flex:1 1 auto}
        .stack{display:flex;flex-direction:column;gap:8px}
        #stageWrap{position:relative;background:#000;border:1px solid #223;border-radius:10px;overflow:hidden;aspect-ratio:16/9;width:100%}
        #vid{display:block;width:100%;height:100%;background:#000;object-fit:contain}
        #overlay{position:absolute;inset:0;width:100%;height:100%;touch-action:none;pointer-events:none}
        #overlay.drawing{pointer-events:auto;cursor:crosshair}
        #stageEmpty{position:absolute;inset:0;display:flex;align-items:center;justify-content:center;text-align:center;color:#7d8da1;font-size:13px;padding:20px;pointer-events:none}
        .frameTag{position:absolute;left:8px;top:8px;background:rgba(0,0,0,.65);color:#9fb0c4;font-size:11px;padding:4px 7px;border-radius:6px;pointer-events:none}
        .sessionDot{position:absolute;width:14px;height:14px;border-radius:50%;background:#ffd166;border:2px solid #fff;transform:translate(-50%,-50%);pointer-events:none;box-shadow:0 0 0 2px rgba(0,0,0,.5)}
        .sessionDot span{position:absolute;left:16px;top:-2px;white-space:nowrap;font-size:10px;background:rgba(0,0,0,.7);padding:2px 5px;border-radius:4px}
        .controls{margin-top:8px;display:flex;flex-direction:column;gap:7px}
        .notebar{display:flex;flex-direction:column;gap:6px;margin-bottom:8px}
        .note{background:#101720;border:1px solid #1f2a37;border-radius:9px;padding:8px;margin-bottom:6px}
        .note.reply{margin-left:14px;border-left:3px solid #2b394a}
        .note.deleted{opacity:.55}
        .note .meta{font-size:10px;color:#7d8da1;display:flex;gap:6px;flex-wrap:wrap;align-items:center;margin-bottom:3px}
        .note .body{font-size:13px;line-height:1.4;white-space:pre-wrap;overflow-wrap:anywhere}
        .note .actions{display:flex;gap:5px;flex-wrap:wrap;margin-top:6px}
        .grid2{display:grid;grid-template-columns:repeat(auto-fit,minmax(180px,1fr));gap:8px}
        .grid3{display:grid;grid-template-columns:repeat(auto-fit,minmax(130px,1fr));gap:8px}
        .field{display:flex;flex-direction:column;gap:3px;font-size:11px;color:#8fa0b5}
        .field input,.field select,.field textarea{font-size:14px;color:#eef3f9}
        .pack{background:#101720;border:1px solid #1f2a37;border-radius:10px;padding:9px;margin-bottom:7px}
        .pack .packhead{display:flex;gap:6px;flex-wrap:wrap;align-items:center}
        .pack .packhead b{font-size:13px}
        .progress{height:8px;background:#0b1118;border-radius:4px;overflow:hidden;border:1px solid #1f2a37;margin-top:5px}
        .progress i{display:block;height:100%;background:#14a67c;width:0}
        .pbCanvasWrap{position:relative;width:100%;max-width:760px;aspect-ratio:16/10;background:#0d3b2a;border:1px solid #2b6b55;border-radius:10px;overflow:hidden;touch-action:none}
        .pbCanvasWrap canvas{width:100%;height:100%;display:block;touch-action:none}
        .shareCard{max-width:900px;margin:0 auto}
        .shareVideoWrap{position:relative;background:#000;border-radius:10px;overflow:hidden;aspect-ratio:16/9}
        .shareVideoWrap video{width:100%;height:100%;display:block;object-fit:contain;background:#000}
        .shareVideoWrap canvas{position:absolute;inset:0;width:100%;height:100%;pointer-events:none}
        .toast{position:fixed;left:50%;bottom:18px;transform:translateX(-50%);background:#1b2531;border:1px solid #14a67c;color:#eef3f9;padding:10px 14px;border-radius:10px;font-size:13px;z-index:50;opacity:0;pointer-events:none;transition:opacity .15s;max-width:90vw;text-align:center}
        .toast.show{opacity:1}
        .toast.bad{border-color:#b45454;background:#2a1720}
        .modal{position:fixed;inset:0;background:rgba(0,0,0,.65);display:flex;align-items:center;justify-content:center;z-index:40;padding:14px}
        .modal[hidden]{display:none}
        .modal .box{background:#131a24;border:1px solid #2b394a;border-radius:12px;padding:14px;max-width:520px;width:100%;max-height:86vh;overflow:auto}
        .tag{display:inline-block;font-size:10px;background:#1b2531;border:1px solid #2b394a;border-radius:5px;padding:2px 5px;margin:0 3px 3px 0;color:#9fb0c4}
        .coachOnly{display:none}
        body.coach .coachOnly{display:flex}
        body.coach .reviewOnly{display:none!important}
        body.review .coachOnly{display:none!important}
        .bigGrid{display:grid;grid-template-columns:repeat(auto-fit,minmax(120px,1fr));gap:8px}
        .hidden{display:none!important}
        .installBtn{border-color:#14a67c;color:#38d7a3}
        """;

    const string Body = """
        <header class="top">
          <img class="mark" src="/logo.png" alt="ScorePlus"/>
          <div class="brand"><b>TOUCHLINE</b><span id="gameSummary">Review client</span></div>
          <nav class="modes" id="normalModes">
            <a href="/">Live control</a>
            <a href="/touchline?mode=review" data-nav="review">Review</a>
            <a href="/touchline?mode=coach" data-nav="coach">Coach</a>
          </nav>
          <div class="topright">
            <span class="badge" id="connBadge">Online</span>
            <input id="authorInput" style="width:110px;min-height:36px;font-size:12px" placeholder="Your name" title="Name used on notes and drawings"/>
            <button class="small installBtn" id="installBtn" hidden>Install app</button>
          </div>
        </header>
        <div id="offlineBanner">Offline — showing saved data. Notes and drawings will sync when the network returns.</div>
        <main>
          <section id="shareView" class="hidden"></section>
          <section id="normalView">
            <div class="subtabs reviewOnly" id="subtabs">
              <button data-act="tab" data-tab="viewer" class="active">Viewer</button>
              <button data-act="tab" data-tab="playbook">Playbook</button>
              <button data-act="tab" data-tab="practice">Practice</button>
              <button data-act="tab" data-tab="players">Players &amp; links</button>
              <button data-act="tab" data-tab="packs">Offline packs</button>
              <button data-act="tab" data-tab="sync">Sync</button>
            </div>
            <div id="workspace" class="workspace">
              <aside id="libraryPane" class="card reviewOnly">
                <div class="title">LIBRARY <span class="right" id="libCount"></span></div>
                <div class="stack">
                  <input id="searchInput" data-bind="search" placeholder="Search plays, tags, players…" autocomplete="off"/>
                  <div class="row">
                    <select id="typeFilter" data-bind="typeFilter" style="flex:1">
                      <option value="">All play types</option>
                      <option>Run</option><option>Pass</option><option>Kick</option><option>Penalty</option><option>Turnover</option><option>Timeout</option><option>Review</option><option>Other</option>
                    </select>
                  </div>
                  <select id="cutupSelect" data-bind="cutup" title="Play a cutup as a sequence">
                    <option value="">All plays</option>
                  </select>
                  <div id="packBadge" class="muted"></div>
                  <div id="playList" class="list"></div>
                </div>
              </aside>

              <section id="viewerCard" class="card">
                <div class="title" id="playTitle">VIEWER <span class="right" id="playMeta"></span></div>
                <div id="stageWrap">
                  <video id="vid" playsinline preload="metadata"></video>
                  <canvas id="overlay"></canvas>
                  <div id="stageEmpty">Choose a play from the library to start.</div>
                  <div class="frameTag" id="frameTag">f 0</div>
                  <div id="sessionLayer"></div>
                </div>
                <div class="controls">
                  <div class="row" id="angleRow"></div>
                  <div class="row grow reviewOnly">
                    <button data-act="prev" title="Previous play">◀ Prev</button>
                    <button data-act="step" data-dir="-1" title="Step back one frame">◀| Frame</button>
                    <button data-act="playpause" class="accent" id="playPauseBtn">▶ Play</button>
                    <button data-act="step" data-dir="1" title="Step forward one frame">Frame |▶</button>
                    <button data-act="next" title="Next play">Next ▶</button>
                  </div>
                  <div class="row grow">
                    <label class="field" style="flex:0 0 76px">Speed
                      <select data-bind="speed" id="speedSelect"><option value="0.25">0.25×</option><option value="0.5">0.5×</option><option value="1" selected>1×</option><option value="1.5">1.5×</option><option value="2">2×</option></select>
                    </label>
                    <label class="field" style="flex:0 0 78px">FPS
                      <select data-bind="fps" id="fpsSelect"><option>24</option><option>25</option><option selected>30</option><option>50</option><option>60</option></select>
                    </label>
                    <button data-act="drawToggle" id="drawToggleBtn" class="reviewOnly">✏ Draw</button>
                    <select data-bind="tool" id="toolSelect" class="reviewOnly" title="Drawing tool">
                      <option value="Pen">Pen</option><option value="Line">Line</option><option value="Arrow">Arrow</option><option value="Rectangle">Box</option><option value="Ellipse">Ellipse</option><option value="Label">Label</option>
                    </select>
                    <input type="color" data-bind="color" id="colorInput" value="#ffd400" style="width:46px;padding:2px;min-height:42px" title="Drawing color"/>
                    <button class="small danger reviewOnly" data-act="clearFrame" title="Clear drawings on this frame">Clear frame</button>
                    <button class="small accent reviewOnly" data-act="markReview">⚑ Mark for review</button>
                    <button class="small reviewOnly" data-act="sessionJoin" id="sessionJoinBtn">Share session</button>
                    <label class="row reviewOnly" style="gap:4px;font-size:11px"><input type="checkbox" data-bind="follow" id="followBox" style="min-height:18px;width:18px"/> Follow</label>
                    <span class="muted" id="sessionInfo"></span>
                  </div>
                  <div class="row grow coachOnly">
                    <button class="big" data-act="step" data-dir="-1">◀| Step</button>
                    <button class="big accent" data-act="playpause" id="coachPlayBtn">▶ Play</button>
                    <button class="big" data-act="step" data-dir="1">Step |▶</button>
                    <button class="big" data-act="next">Next play ▶</button>
                    <button class="big" data-act="drawToggle" id="coachDrawBtn">✏ Draw</button>
                    <button class="big" data-act="markReview">⚑ Review</button>
                  </div>
                  <div class="muted" id="annotationStatus">Drawings show on their own frame. Pause or step to draw.</div>
                </div>
              </section>

              <aside id="sidePane" class="card">
                <div class="title">NOTES <span class="right" id="noteFrame"></span></div>
                <div class="notebar" id="noteBar">
                  <textarea id="noteBody" rows="2" placeholder="Note on this frame… use @name to mention"></textarea>
                  <div class="row">
                    <button class="accent small" data-act="addNote" style="flex:1">Add note on this frame</button>
                    <label class="row muted" style="gap:4px;font-size:11px"><input type="checkbox" data-bind="onMe" id="onMeBox" style="min-height:18px;width:18px"/> Notes on me</label>
                  </div>
                </div>
                <div id="notesList"></div>
              </aside>
            </div>
            <section id="extraPane" class="card hidden"></section>
          </section>
        </main>
        <div id="toast" class="toast"></div>
        <div id="modal" class="modal" hidden><div class="box" id="modalBox"></div></div>
        """;

    const string Script = """
        const $ = id => document.getElementById(id);
        const SHARE_MODE = __SHARE__;
        const INIT_MODE = '__INIT_MODE__';
        const TL = {
          share: SHARE_MODE, mode: INIT_MODE || 'review', tab: 'viewer',
          author: localStorage.getItem('tl_author') || 'Operator',
          clientId: localStorage.getItem('tl_client') || (Math.random().toString(36).slice(2) + Date.now().toString(36)),
          data: null, library: { plays: [], cutups: [], views: [], publishes: [] }, notes: [], playbooks: [], scripts: [], shareLinks: [], packs: [], players: [], games: [],
          play: null, playList: [], cutupId: '', offlinePack: '', packPlays: [], packNotes: [],
          camera: -1, fps: 30, speed: 1, drawing: false, tool: 'Pen', colorHex: '#ffd400', draft: null,
          currentAnn: null, annotationCache: {}, onMe: false, dirty: false,
          filter: { search: '', type: '' }, installed: {}, downloads: {}, speedBps: 8 * 1024 * 1024,
          session: null, joined: false, follow: false, sessionTimer: null,
          shareData: null, sharePlay: null, shareToken: '', shareAnnotation: null, shareMarks: [],
          playerName: '', playerAnnotations: {}, lastSentPointer: 0, lastContent: null,
          pbBookId: '', pbPlayId: '', pbTool: 'Pen', pbDraft: null,
          practice: { scriptId: '', index: 0, running: false, remaining: 0, timer: null },
          outSeq: 0, flushing: false, offline: false, syncing: false, applyingSession: false
        };
        localStorage.setItem('tl_client', TL.clientId);

        const esc = v => String(v == null ? '' : v).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
        const fmtBytes = n => { n = Number(n || 0); if (n < 1024) return n + ' B'; if (n < 1048576) return (n / 1024).toFixed(1) + ' KB'; if (n < 1073741824) return (n / 1048576).toFixed(1) + ' MB'; return (n / 1073741824).toFixed(2) + ' GB'; };
        const fmtTime = s => { s = Math.max(0, Number(s || 0)); const m = Math.floor(s / 60); const sec = Math.floor(s % 60); return m + ':' + String(sec).padStart(2, '0'); };
        const fmtDate = d => { if (!d) return '—'; const x = new Date(d); return isNaN(x) ? '—' : x.toLocaleString(); };
        const nowIso = () => new Date().toISOString();
        const rid = () => Math.random().toString(36).slice(2, 12) + Date.now().toString(36);
        let toastTimer = null;
        function toast(msg, bad) { const el = $('toast'); if (!el) return; el.textContent = msg; el.className = 'toast show' + (bad ? ' bad' : ''); clearTimeout(toastTimer); toastTimer = setTimeout(() => el.classList.remove('show'), 3200); }
        function parseMentions(text) { const out = []; const re = /(?<![\w@])@(?:"([^"]{1,80})"|([A-Za-z0-9_.\-]{1,80}))/g; let m; while ((m = re.exec(text || ''))) { const n = (m[1] || m[2] || '').trim(); if (n && !out.some(x => x.toLowerCase() === n.toLowerCase())) out.push(n); } return out; }
        function markColor() { return '#FF' + (TL.colorHex || '#ffd400').replace('#', '').slice(-6).toUpperCase(); }
        function colorCss(c) { c = String(c || '#FFFFD400').trim(); if (/^#[0-9a-fA-F]{8}$/.test(c)) return '#' + c.slice(3); return c || '#ffd400'; }

        // ---------- IndexedDB ----------
        let dbPromise = null;
        function db() { if (!dbPromise) dbPromise = new Promise((resolve, reject) => { const r = indexedDB.open('touchline-offline', 2); r.onupgradeneeded = () => { const d = r.result; ['kv', 'blobs', 'outbox'].forEach(n => { if (!d.objectStoreNames.contains(n)) d.createObjectStore(n); }); }; r.onsuccess = () => resolve(r.result); r.onerror = () => reject(r.error); }); return dbPromise; }
        function idbReq(store, mode, fn) { return db().then(d => new Promise((resolve, reject) => { const tx = d.transaction(store, mode); const req = fn(tx.objectStore(store)); tx.oncomplete = () => resolve(req ? req.result : undefined); tx.onerror = () => reject(tx.error); tx.onabort = () => reject(tx.error); })); }
        const idbGet = (s, k) => idbReq(s, 'readonly', o => o.get(k));
        const idbPut = (s, k, v) => idbReq(s, 'readwrite', o => o.put(v, k));
        const idbDel = (s, k) => idbReq(s, 'readwrite', o => o.delete(k));
        const idbKeys = s => idbReq(s, 'readonly', o => o.getAllKeys());
        const idbAll = s => idbReq(s, 'readonly', o => o.getAll());

        // ---------- API ----------
        async function api(url, opts) {
          opts = opts || {};
          opts.credentials = 'same-origin';
          opts.headers = Object.assign({ 'Accept': 'application/json' }, opts.headers || {});
          if (opts.json) { opts.method = opts.method || 'POST'; opts.headers['Content-Type'] = 'application/json'; opts.body = JSON.stringify(opts.json); }
          try {
            const r = await fetch(url, opts);
            let data = null; try { data = await r.json(); } catch (e) {}
            if (!r.ok || (data && data.ok === false)) { const err = new Error((data && (data.message || data.detail)) || ('HTTP ' + r.status)); err.status = r.status; err.data = data; throw err; }
            setOnline(true); return data || {};
          } catch (e) { if (e instanceof TypeError || e.name === 'AbortError' || e.message === 'Failed to fetch') setOnline(false); throw e; }
        }
        function setOnline(v) {
          if (TL.offline === !v) return; TL.offline = !v;
          const b = $('connBadge'); if (b) { b.textContent = v ? 'Online' : 'Offline'; b.className = 'badge' + (v ? '' : ' off'); }
          const ob = $('offlineBanner'); if (ob) ob.classList.toggle('show', !v);
          if (v) { flushOutbox(); syncNow(true); }
        }
        function cacheData(d) { try { localStorage.setItem('tl_cache', JSON.stringify(d)); } catch (e) {} }
        function loadCache() { try { const t = localStorage.getItem('tl_cache'); return t ? JSON.parse(t) : null; } catch (e) { return null; } }

        // ---------- Outbox / offline sync ----------
        async function queue(kind, payload) {
          const id = Date.now() + '-' + (++TL.outSeq) + '-' + rid();
          await idbPut('outbox', id, { id, kind, payload, at: nowIso() });
          await flushOutbox();
        }
        async function flushOutbox() {
          if (TL.offline || TL.share || TL.flushing || (TL.data && TL.data.permissions && TL.data.permissions.readOnly)) return;
          TL.flushing = true;
          try {
            const all = (await idbAll('outbox')) || [];
            if (!all.length) return;
            const notes = [], drawings = [], reads = [];
            for (const item of all) {
              if (item.kind === 'note') notes.push(item.payload);
              else if (item.kind === 'drawing') drawings.push(item.payload);
              else if (item.kind === 'read') reads.push(item.payload);
            }
            if (notes.length || drawings.length || reads.length) {
              const res = await api('/api/touchline/sync', { json: { notes, drawings, reads, author: TL.author } });
              if (res.notes && res.notes.length) mergeNotes(res.notes);
              for (const item of all) if (['note', 'drawing', 'read'].includes(item.kind)) await idbDel('outbox', item.id);
              toast('Synced ' + (notes.length + drawings.length + reads.length) + ' offline change(s).');
            }
            const requests = all.filter(item => item.kind === 'request');
            for (const item of requests) {
              await api('/api/touchline/requests', { json: item.payload });
              await idbDel('outbox', item.id);
            }
            if (requests.length) toast('Sent ' + requests.length + ' review request(s).');
          } catch (e) {
            if (e.status === 403) toast(e.message || 'Read-only link cannot upload.', true);
          } finally { TL.flushing = false; await updateOutboxCount(); }
        }
        async function updateOutboxCount() {
          try { const n = (await idbAll('outbox') || []).length; const el = $('outboxCount'); if (el) el.textContent = n ? (n + ' offline change(s) waiting to sync') : 'Everything is synced.'; } catch (e) {}
        }

        // ---------- Data ----------
        function applyData(d, fromCache) {
          if (!d) return;
          TL.data = d;
          TL.library = d.library || { plays: [], cutups: [], views: [], publishes: [] };
          TL.notes = d.notes || tlSafeArr(TL.notes); TL.playbooks = d.playbooks || tlSafeArr(TL.playbooks);
          TL.scripts = d.scripts || tlSafeArr(TL.scripts); TL.shareLinks = d.shareLinks || tlSafeArr(TL.shareLinks);
          TL.packs = d.packs || tlSafeArr(TL.packs); TL.players = d.players || tlSafeArr(TL.players);
          TL.games = d.games || tlSafeArr(TL.games); TL.session = d.session || TL.session;
          if (d.drawFps) TL.fps = Number(d.drawFps) || 30;
          if (!TL.offlinePack) TL.packPlays = [];
          if (!fromCache) cacheData(d);
          const summary = d.gameSummary || {};
          const gs = $('gameSummary'); if (gs) gs.textContent = [summary.awayTeam && summary.homeTeam ? (summary.awayTeam + ' @ ' + summary.homeTeam) : (d.gameId || 'Review client'), summary.period ? ('P' + summary.period) : '', summary.clock || ''].filter(Boolean).join(' · ');
          const authorEl = $('authorInput'); if (authorEl && document.activeElement !== authorEl) authorEl.value = TL.author;
          renderAll();
        }
        function tlSafeArr(v) { return Array.isArray(v) ? v : []; }
        async function loadData(quiet) {
          if (TL.share) return;
          try {
            const q = new URLSearchParams(); q.set('mode', TL.mode === 'coach' ? 'coach' : 'review'); if (TL.playerName) q.set('player', TL.playerName);
            const d = await api('/api/touchline/data?' + q.toString());
            if (!quiet) applyData(d, false);
            else {
              TL.data = d; TL.library = d.library || TL.library; TL.notes = d.notes || TL.notes; TL.playbooks = d.playbooks || TL.playbooks;
              TL.scripts = d.scripts || TL.scripts; TL.shareLinks = d.shareLinks || TL.shareLinks; TL.packs = d.packs || TL.packs;
              TL.players = d.players || TL.players; TL.session = d.session || TL.session; cacheData(d);
              renderLibrary(); renderNotes(); renderHeaderBits(); if (TL.tab === 'packs' || TL.tab === 'players' || TL.tab === 'playbook' || TL.tab === 'practice' || TL.tab === 'sync') renderExtra(); else if (TL.tab === 'viewer') renderViewerBits();
            }
          } catch (e) { if (!quiet) toast(e.message || 'Could not load Touchline data.', true); }
        }
        function mergeNotes(notes) {
          if (!notes) return;
          for (const n of notes) { const i = TL.notes.findIndex(x => x.id === n.id); if (i >= 0) TL.notes[i] = n; else TL.notes.push(n); }
          renderNotes();
        }

        function renderHeaderBits() {
          const modes = document.querySelectorAll('nav.modes a'); modes.forEach(a => a.classList.toggle('active', (a.dataset.nav || '') === TL.mode));
          const p = TL.data && TL.data.permissions;
          const ob = $('offlineBanner'); if (ob && TL.offline) ob.classList.add('show');
          const rb = $('readOnlyBanner'); if (rb) rb.classList.toggle('hidden', !(p && p.readOnly));
        }

        // ---------- Library / plays ----------
        function playSummary(p) { return [p.label, p.playerName, p.selectedPlayer, p.playType, p.result, p.yards != null ? String(p.yards) + 'y' : '', (p.tags || []).join(' ')].filter(Boolean).join(' · '); }
        function playTitle(p) { return '#' + (p.sequence || '?') + ' · ' + (p.playerName || p.selectedPlayer || p.playType || 'Play') + (p.result ? ' · ' + p.result : '') + (p.yards ? ' · ' + p.yards + 'y' : ''); }
        function currentCutup() { return (TL.library.cutups || []).find(c => c.id === TL.cutupId) || null; }
        function sourcePlays() { if (TL.offlinePack) return TL.packPlays || []; return TL.library.plays || []; }
        function filteredPlays() {
          const list = sourcePlays(); const q = (TL.filter.search || '').trim().toLowerCase(); const type = TL.filter.type || '';
          let out = list.filter(p => {
            if (type && String(p.playType || '') !== type) return false;
            if (q && !(playSummary(p) + ' ' + (p.down || '') + ' ' + (p.distance || '') + ' ' + (p.gameName || '')).toLowerCase().includes(q)) return false;
            return true;
          });
          const cut = currentCutup();
          if (cut && !TL.offlinePack) {
            const ids = (cut.entries || []).filter(e => (e.kind === 'Play' || e.kind === 0) && e.playId).map(e => e.playId);
            const byId = new Map(list.map(p => [String(p.id).toLowerCase(), p]));
            out = ids.map(id => byId.get(String(id).toLowerCase())).filter(Boolean);
          }
          return out;
        }
        function renderLibrary() {
          const sel = $('cutupSelect'); if (sel) {
            const cur = TL.cutupId;
            sel.innerHTML = '<option value="">All plays' + (TL.offlinePack ? ' (pack)' : '') + '</option>' + (TL.library.cutups || []).map(c => '<option value="' + esc(c.id) + '">' + esc(c.name || 'Cutup') + ' (' + ((c.entries || []).filter(e => e.kind === 'Play' || e.kind === 0).length) + ')</option>').join('');
            sel.value = cur;
          }
          const plays = filteredPlays(); TL.playList = plays;
          const cnt = $('libCount'); if (cnt) cnt.textContent = plays.length + ' play' + (plays.length === 1 ? '' : 's');
          const list = $('playList'); if (list) {
            if (TL.offlinePack) {
              const meta = TL.installed[TL.offlinePack];
              list.innerHTML = '<div class="badge pin">Offline pack: ' + esc(meta ? meta.manifest.name : TL.offlinePack) + '</div><button class="small" data-act="exitPack">Exit pack</button>' + plays.map(p => playItemHtml(p)).join('');
            } else if (!plays.length) list.innerHTML = '<div class="muted">No plays match. Try another search or filter.</div>';
            else list.innerHTML = plays.map(p => playItemHtml(p)).join('');
          }
          const pb = $('packBadge'); if (pb) pb.textContent = TL.offlinePack ? 'Playing from a verified offline pack.' : (Object.keys(TL.installed).length ? Object.keys(TL.installed).length + ' offline pack(s) installed' : '');
        }
        function playItemHtml(p) {
          return '<button class="item' + (TL.play && TL.play.id === p.id ? ' active' : '') + '" data-act="open" data-id="' + esc(p.id) + '"><b>' + esc(playTitle(p)) + '</b><span>' + esc(playSummary(p)) + '</span></button>';
        }

        // ---------- Viewer ----------
        let videoEl = null, overlayEl = null;
        let currentClipObjectUrl = null;
        function frameNow() { return videoEl ? Math.max(0, Math.round(videoEl.currentTime * TL.fps)) : 0; }
        function activeSet(ann) {
          ann = ann || TL.currentAnn;
          if (!ann) return null;
          ann.sets = ann.sets || [];
          if (!ann.sets.length) ann.sets.push({ id: rid(), name: 'Set 1', cameraIndex: -1, sharedAcrossAngles: true, presenter: '', marks: [] });
          let set = ann.sets.find(s => s.id === ann.activeSetId) || ann.sets[0];
          ann.activeSetId = set.id; return set;
        }
        function ensureAnnotation() {
          if (!TL.currentAnn) TL.currentAnn = { schemaVersion: 2, clipPath: TL.play ? (TL.play.clipPath || '') : '', sets: [{ id: rid(), name: 'Set 1', cameraIndex: -1, sharedAcrossAngles: true, presenter: '', marks: [] }], activeSetId: '', fieldMarks: {} };
          activeSet(TL.currentAnn); return TL.currentAnn;
        }
        async function loadAnnotation(playId) {
          if (TL.annotationCache[playId]) { TL.currentAnn = TL.annotationCache[playId]; ensureAnnotation(); return; }
          let ann = null;
          if (TL.shareData) { ann = (TL.shareData.annotations || {})[playId] || null; }
          else {
            try {
              const token = TL.offlinePack ? '' : '';
              const r = await api('/api/touchline/annotations?playId=' + encodeURIComponent(playId));
              ann = r.annotation;
            } catch (e) {
              ann = await idbGet('kv', 'ann:' + playId);
              if (!ann && TL.offlinePack) ann = await packAnnotation(TL.offlinePack, playId);
            }
          }
          if (ann) { ann = normalizeAnn(ann); TL.annotationCache[playId] = ann; await idbPut('kv', 'ann:' + playId, ann); }
          TL.currentAnn = ann || { schemaVersion: 2, clipPath: TL.play ? (TL.play.clipPath || '') : '', sets: [{ id: rid(), name: 'Set 1', cameraIndex: -1, sharedAcrossAngles: true, presenter: '', marks: [] }], activeSetId: '', fieldMarks: {} };
          ensureAnnotation();
        }
        function normalizeAnn(a) {
          a.schemaVersion = 2; a.sets = a.sets || []; a.fieldMarks = a.fieldMarks || {};
          if (!a.sets.length) a.sets.push({ id: rid(), name: 'Set 1', cameraIndex: -1, sharedAcrossAngles: true, presenter: '', marks: [] });
          a.sets.forEach(s => { s.marks = s.marks || []; s.id = s.id || rid(); });
          if (!a.activeSetId || !a.sets.some(s => s.id === a.activeSetId)) a.activeSetId = a.sets[0].id;
          return a;
        }
        async function packAnnotation(packId, playId) {
          const meta = TL.installed[packId]; if (!meta) return null;
          const f = (meta.manifest.files || []).find(x => /^annotations\//.test(x.relativePath) && x.playId === playId);
          if (!f) return null;
          const blob = await idbGet('blobs', packId + '::' + f.relativePath);
          if (!blob) return null;
          try { return JSON.parse(await blob.text()); } catch (e) { return null; }
        }
        async function findPackClip(playId) {
          const order = TL.offlinePack ? [TL.offlinePack] : Object.keys(TL.installed);
          for (const packId of order) {
            const meta = TL.installed[packId]; if (!meta) continue;
            const f = (meta.manifest.files || []).find(x => x.playId === playId && (x.kind === 'video' || /^video\//.test(x.relativePath)));
            if (!f) continue;
            const blob = await idbGet('blobs', packId + '::' + f.relativePath);
            if (blob) return blob;
          }
          return null;
        }
        async function openPlay(id, opts) {
          opts = opts || {};
          const all = sourcePlays().concat(TL.shareData ? (TL.shareData.plays || []) : []);
          let play = all.find(p => String(p.id) === String(id));
          if (!play && TL.library.plays) play = TL.library.plays.find(p => String(p.id) === String(id));
          if (!play) { toast('That play is not in the library.', true); return; }
          if (TL.play && TL.play.id === play.id && !opts.force) { if (opts.startAt != null && videoEl) { TL.applyingSession = true; videoEl.currentTime = opts.startAt; setTimeout(() => TL.applyingSession = false, 150); } return; }
          TL.play = play; TL.camera = -1; TL.drawing = TL.drawing && TL.mode === 'coach'; TL.draft = null;
          renderLibrary(); renderViewerBits(); renderNotes();
          await loadAnnotation(play.id);
          let blob = null;
          if (!TL.share) blob = await findPackClip(play.id);
          if (currentClipObjectUrl) { try { URL.revokeObjectURL(currentClipObjectUrl); } catch (e) {} currentClipObjectUrl = null; }
          const empty = $('stageEmpty');
          if (!videoEl) return;
          if (blob) { currentClipObjectUrl = URL.createObjectURL(blob); videoEl.src = currentClipObjectUrl; }
          else if (TL.share && TL.shareToken) { videoEl.src = '/api/touchline/clip?id=' + encodeURIComponent(play.id) + '&token=' + encodeURIComponent(TL.shareToken); }
          else if (play.clipPath || play.hasClip || TL.share) { videoEl.src = '/api/touchline/clip?id=' + encodeURIComponent(play.id); }
          else { videoEl.removeAttribute('src'); videoEl.load(); if (empty) { empty.style.display = 'flex'; empty.textContent = 'No clip for this play.'; } toast('This play has no clip file.'); redrawOverlay(); return; }
          if (empty) { empty.style.display = 'none'; empty.textContent = 'Choose a play from the library to start.'; }
          videoEl.playbackRate = TL.speed;
          videoEl.onloadedmetadata = () => {
            if (opts.startAt != null) { TL.applyingSession = true; try { videoEl.currentTime = Math.max(0, opts.startAt); } catch (e) {} setTimeout(() => { TL.applyingSession = false; }, 200); }
            if (opts.play) videoEl.play().catch(() => {});
            redrawOverlay(); updateFrameTag();
          };
          videoEl.load();
          redrawOverlay(); updateFrameTag();
          if (!opts.silent) sendSessionUpdate(true);
        }
        function renderViewerBits() {
          const title = $('playTitle'), meta = $('playMeta');
          if (TL.play) {
            if (title) title.innerHTML = 'VIEWER <span class="muted" style="letter-spacing:0">' + esc(playTitle(TL.play)) + '</span>';
            if (meta) meta.textContent = [TL.play.playType, TL.play.down ? 'D' + TL.play.down : '', TL.play.distance ? '& ' + TL.play.distance : '', (TL.play.tags || []).join(', ')].filter(Boolean).join(' · ');
          } else { if (title) title.textContent = 'VIEWER'; if (meta) meta.textContent = ''; }
          const angles = $('angleRow'); if (angles) {
            const list = (TL.play && Array.isArray(TL.play.cameras) && TL.play.cameras.length) ? TL.play.cameras : (TL.play ? [0] : []);
            angles.innerHTML = list.map((c, i) => '<button class="small' + (TL.camera === c || (list.length === 1 && i === 0) ? ' on' : '') + '" data-act="angle" data-cam="' + esc(c) + '">Angle ' + (Number(c) + 1) + '</button>').join('');
          }
          const fpsSel = $('fpsSelect'); if (fpsSel && String(fpsSel.value) !== String(TL.fps)) fpsSel.value = String(TL.fps);
          updateFrameTag(); renderSessionBits(); updateDrawButtons();
        }
        function updateDrawButtons() {
          ['drawToggleBtn', 'coachDrawBtn'].forEach(id => { const b = $(id); if (b) { b.classList.toggle('on', TL.drawing); b.textContent = TL.drawing ? '✏ Drawing on' : '✏ Draw'; } });
          if (overlayEl) overlayEl.classList.toggle('drawing', TL.drawing);
        }
        function updateFrameTag() {
          const ft = $('frameTag'); if (ft) ft.textContent = TL.play ? ('f ' + frameNow() + ' · ' + videoEl.currentTime.toFixed(2) + 's · ' + TL.fps + ' fps') : 'No play';
          const nf = $('noteFrame'); if (nf) nf.textContent = TL.play ? ('frame ' + frameNow()) : '';
          const pp = $('playPauseBtn'), cp = $('coachPlayBtn'); const playing = videoEl && !videoEl.paused; if (pp) pp.textContent = playing ? '❚❚ Pause' : '▶ Play'; if (cp) cp.textContent = playing ? '❚❚ Pause' : '▶ Play';
          const as = $('annotationStatus'); if (as) { const set = activeSet(); const n = set ? (set.marks || []).filter(m => m.frame === frameNow()).length : 0; as.textContent = TL.play ? (n + ' mark' + (n === 1 ? '' : 's') + ' on frame ' + frameNow() + (TL.drawing ? ' · drawing with ' + TL.tool : ' · pause or step to draw')) : 'Drawings show on their own frame. Pause or step to draw.'; }
        }
        function stepFrame(dir) {
          if (!TL.play || !videoEl) return;
          videoEl.pause(); TL.applyingSession = true;
          const t = Math.max(0, videoEl.currentTime + dir / TL.fps);
          const apply = () => { try { videoEl.currentTime = t; } catch (e) {} redrawOverlay(); updateFrameTag(); setTimeout(() => { TL.applyingSession = false; }, 80); sendSessionUpdate(true); };
          if (videoEl.readyState >= 1) apply(); else videoEl.addEventListener('loadedmetadata', apply, { once: true });
        }
        function togglePlay() {
          if (!TL.play || !videoEl) return;
          if (videoEl.paused) videoEl.play().catch(() => {}); else videoEl.pause();
          sendSessionUpdate(true);
        }
        function openRelative(delta) {
          const list = filteredPlays(); if (!list.length) list = sourcePlays(); if (!list.length) return;
          let idx = TL.play ? list.findIndex(p => p.id === TL.play.id) : -1;
          idx = idx < 0 ? 0 : (idx + delta + list.length) % list.length;
          openPlay(list[idx].id);
        }

        // ---------- Drawing ----------
        function contentRect(video, cw, ch) {
          const vw = video.videoWidth || 16, vh = video.videoHeight || 9;
          const scale = Math.min(cw / vw, ch / vh);
          const w = vw * scale, h = vh * scale;
          return { x: (cw - w) / 2, y: (ch - h) / 2, w, h };
        }
        function visibleMarks() {
          const ann = TL.currentAnn; if (!ann) return [];
          const set = activeSet(ann); if (!set) return [];
          const f = frameNow();
          return (set.marks || []).filter(m => Number(m.frame) === f && (set.sharedAcrossAngles || m.cameraIndex < 0 || TL.camera < 0 || Number(m.cameraIndex) === Number(TL.camera)));
        }
        function drawMark(ctx, m, r) {
          const pts = m.points || []; if (!pts.length) return;
          const X = p => r.x + p.x * r.w, Y = p => r.y + p.y * r.h;
          const color = colorCss(m.color); const lw = Math.max(1.2, Number(m.width || 3) * r.w / 900);
          ctx.save(); ctx.strokeStyle = color; ctx.fillStyle = color; ctx.lineWidth = lw; ctx.lineCap = 'round'; ctx.lineJoin = 'round';
          const tool = String(m.tool || 'Pen'); const p0 = pts[0], p1 = pts[pts.length - 1];
          if (tool === 'Pen' || tool === 'Highlighter' || tool === 'Wedge' || pts.length > 2) {
            ctx.beginPath(); ctx.moveTo(X(pts[0]), Y(pts[0])); for (let i = 1; i < pts.length; i++) ctx.lineTo(X(pts[i]), Y(pts[i])); ctx.stroke();
          } else if (tool === 'Line' || tool === 'Arrow' || tool === 'DoubleArrow') {
            ctx.beginPath(); ctx.moveTo(X(p0), Y(p0)); ctx.lineTo(X(p1), Y(p1)); ctx.stroke();
            if (tool === 'Arrow' || tool === 'DoubleArrow') drawArrowHead(ctx, X(p0), Y(p0), X(p1), Y(p1), color, lw);
            if (tool === 'DoubleArrow') drawArrowHead(ctx, X(p1), Y(p1), X(p0), Y(p0), color, lw);
          } else if (tool === 'Rectangle') {
            ctx.strokeRect(X(p0), Y(p0), X(p1) - X(p0), Y(p1) - Y(p0));
          } else if (tool === 'Ellipse') {
            ctx.beginPath(); ctx.ellipse((X(p0) + X(p1)) / 2, (Y(p0) + Y(p1)) / 2, Math.abs(X(p1) - X(p0)) / 2, Math.abs(Y(p1) - Y(p0)) / 2, 0, 0, Math.PI * 2); ctx.stroke();
          } else if (tool === 'Label' || tool === 'Number' || tool === 'Hash') {
            const text = tool === 'Label' ? (m.text || '') : (tool === 'Number' ? String(m.number || 1) : '#');
            ctx.font = '700 ' + Math.max(14, r.w * 0.028) + 'px Segoe UI, sans-serif'; ctx.fillText(text, X(p0), Y(p0));
          } else {
            ctx.beginPath(); ctx.moveTo(X(p0), Y(p0)); for (let i = 1; i < pts.length; i++) ctx.lineTo(X(pts[i]), Y(pts[i])); ctx.stroke();
          }
          ctx.restore();
        }
        function drawArrowHead(ctx, x0, y0, x1, y1, color, lw) {
          const a = Math.atan2(y1 - y0, x1 - x0), len = Math.max(9, lw * 4.5);
          ctx.beginPath(); ctx.moveTo(x1, y1); ctx.lineTo(x1 - len * Math.cos(a - Math.PI / 6), y1 - len * Math.sin(a - Math.PI / 6)); ctx.lineTo(x1 - len * Math.cos(a + Math.PI / 6), y1 - len * Math.sin(a + Math.PI / 6)); ctx.closePath(); ctx.fill();
        }
        function drawMarksOn(ctx, marks, vw, vh, cw, ch) {
          const r = contentRect({ videoWidth: vw, videoHeight: vh }, cw, ch);
          marks.forEach(m => drawMark(ctx, m, r));
          return r;
        }
        function redrawOverlay() {
          if (!overlayEl || !videoEl) return;
          const rect = overlayEl.getBoundingClientRect(); if (rect.width < 2 || rect.height < 2) return;
          const dpr = Math.min(2, window.devicePixelRatio || 1);
          const cw = Math.round(rect.width * dpr), ch = Math.round(rect.height * dpr);
          if (overlayEl.width !== cw || overlayEl.height !== ch) { overlayEl.width = cw; overlayEl.height = ch; }
          const ctx = overlayEl.getContext('2d'); ctx.setTransform(1, 0, 0, 1, 0, 0); ctx.clearRect(0, 0, cw, ch);
          const vw = videoEl.videoWidth || 16, vh = videoEl.videoHeight || 9;
          const r = contentRect({ videoWidth: vw, videoHeight: vh }, cw, ch); TL.lastContent = { cw, ch, r };
          const marks = visibleMarks();
          marks.forEach(m => drawMark(ctx, m, r));
          if (TL.draft) { const dm = Object.assign({ color: markColor(), width: 4, frame: frameNow(), cameraIndex: TL.camera }, TL.draft); drawMark(ctx, dm, r); }
          // shared pointer
          if (TL.session && TL.session.pointerVisible && TL.joined && TL.follow) {
            const px = r.x + Number(TL.session.pointerX || 0.5) * r.w, py = r.y + Number(TL.session.pointerY || 0.5) * r.h;
            ctx.beginPath(); ctx.arc(px, py, 8 * dpr, 0, Math.PI * 2); ctx.fillStyle = '#ffd166'; ctx.fill(); ctx.lineWidth = 2 * dpr; ctx.strokeStyle = '#fff'; ctx.stroke();
            if (TL.session.driver) { ctx.font = (12 * dpr) + 'px Segoe UI, sans-serif'; ctx.fillStyle = '#fff'; ctx.fillText(TL.session.driver, px + 12 * dpr, py - 8 * dpr); }
          }
        }
        function pointerNorm(e) {
          const c = TL.lastContent; if (!c || !overlayEl) return { x: 0, y: 0 };
          const rect = overlayEl.getBoundingClientRect(); const dpr = Math.min(2, window.devicePixelRatio || 1);
          const x = (e.clientX - rect.left) * dpr, y = (e.clientY - rect.top) * dpr;
          return { x: Math.max(0, Math.min(1, (x - c.r.x) / c.r.w)), y: Math.max(0, Math.min(1, (y - c.r.y) / c.r.h)) };
        }
        function beginMark(e) {
          if (!TL.play || !TL.drawing) return;
          if (TL.data && TL.data.permissions && TL.data.permissions.readOnly) { toast('Read-only: drawing is disabled.', true); return; }
          e.preventDefault(); overlayEl.setPointerCapture(e.pointerId);
          const p = pointerNorm(e);
          if (TL.tool === 'Label') { const text = prompt('Label text:', ''); if (text == null) return; TL.draft = { tool: 'Label', points: [p], text: text.trim() }; }
          else TL.draft = { tool: TL.tool, points: [p, p] };
          redrawOverlay();
        }
        function moveMark(e) {
          if (!TL.draft) { if (TL.joined && TL.follow && TL.session && TL.session.driver !== TL.author) sendPointer(e); return; }
          const p = pointerNorm(e);
          if (TL.draft.tool === 'Pen') TL.draft.points.push(p);
          else if (TL.draft.points.length > 1) TL.draft.points[1] = p; else TL.draft.points.push(p);
          redrawOverlay();
        }
        function endMark(e) {
          if (!TL.draft) return;
          const draft = TL.draft; TL.draft = null;
          const pts = draft.points || [];
          const valid = draft.tool === 'Pen' ? pts.length > 1 : (draft.tool === 'Label' ? pts.length >= 1 : pts.length >= 2 && (Math.abs(pts[0].x - pts[1].x) + Math.abs(pts[0].y - pts[1].y) > 0.003));
          if (valid) {
            const set = activeSet(ensureAnnotation());
            set.marks.push({ id: rid(), tool: draft.tool, frame: frameNow(), cameraIndex: TL.camera, color: markColor(), width: TL.tool === 'Pen' ? 4 : 3.5, points: pts.slice(0, 200), text: draft.text || '', arrowStart: false, arrowEnd: draft.tool === 'Arrow', number: 0, presenter: TL.author });
            saveAnnotation();
          }
          redrawOverlay();
        }
        async function saveAnnotation() {
          if (!TL.play || !TL.currentAnn) return;
          const ann = normalizeAnn(TL.currentAnn); TL.annotationCache[TL.play.id] = ann; await idbPut('kv', 'ann:' + TL.play.id, ann);
          if (TL.share) return;
          const payload = { playId: TL.play.id, annotation: ann, author: TL.author };
          try { await api('/api/touchline/annotations', { method: 'POST', json: payload }); toast('Drawings saved on frame ' + frameNow() + '.'); }
          catch (e) {
            if (e.status === 403) { toast(e.message || 'Read-only: draw saved on device only.', true); return; }
            setOnline(false); await queue('drawing', payload); toast('Offline: drawing queued.');
          }
        }
        function clearFrameMarks() {
          if (!TL.play || !TL.currentAnn) return;
          if (TL.data && TL.data.permissions && TL.data.permissions.readOnly) return;
          const set = activeSet(ensureAnnotation()); const f = frameNow();
          const before = set.marks.length; set.marks = set.marks.filter(m => Number(m.frame) !== f);
          if (set.marks.length !== before) { saveAnnotation(); redrawOverlay(); updateFrameTag(); }
        }

        // ---------- Notes ----------
        function noteOnMe(n) { const me = (TL.author || '').toLowerCase(); return (n.mentions || []).some(m => String(m).toLowerCase() === me) || (n.body || '').toLowerCase().includes('@' + me); }
        function renderNotes() {
          const list = $('notesList'); if (!list) return;
          const notes = TL.offlinePack ? (TL.notes.concat(TL.packNotes || [])) : TL.notes;
          const seen = new Set(); const unique = [];
          notes.forEach(n => { if (!seen.has(n.id)) { seen.add(n.id); unique.push(n); } });
          let shown = TL.play ? unique.filter(n => n.playId === TL.play.id) : unique.slice();
          if (TL.onMe) shown = shown.filter(noteOnMe);
          if (!shown.length) { list.innerHTML = '<div class="muted">' + (TL.play ? 'No notes for this play yet.' : 'Open a play to see its notes.') + '</div>'; return; }
          const roots = shown.filter(n => !n.parentId || !shown.some(x => x.id === n.parentId)).sort((a, b) => String(a.createdUtc).localeCompare(String(b.createdUtc)));
          const renderTree = (n, depth) => {
            const read = (n.readBy || []).some(r => String(r).toLowerCase() === String(TL.author).toLowerCase());
            const replies = shown.filter(x => x.parentId === n.id).sort((a, b) => String(a.createdUtc).localeCompare(String(b.createdUtc)));
            const couldEdit = TL.share || ((TL.data && TL.data.permissions && TL.data.permissions.readOnly) || false) ? '' :
              '<button class="small" data-act="replyNote" data-id="' + esc(n.id) + '">Reply</button>' +
              '<button class="small" data-act="editNote" data-id="' + esc(n.id) + '">Edit</button>' +
              '<button class="small" data-act="' + (read ? 'unreadNote' : 'readNote') + '" data-id="' + esc(n.id) + '">' + (read ? 'Unread' : 'Mark read') + '</button>' +
              '<button class="small danger" data-act="deleteNote" data-id="' + esc(n.id) + '">Delete</button>';
            return '<div class="note' + (depth ? ' reply' : '') + (n.deleted ? ' deleted' : '') + '">' +
              '<div class="meta"><b>' + esc(n.author || 'Unknown') + '</b><button class="small" data-act="seekFrame" data-frame="' + esc(n.frame || 0) + '">f ' + esc(n.frame || 0) + '</button>' + (noteOnMe(n) ? '<span class="badge pin">on me</span>' : '') + (read ? '<span class="badge">read</span>' : '') + '<span>' + esc(fmtDate(n.updatedUtc || n.createdUtc)) + '</span></div>' +
              '<div class="body">' + (n.deleted ? '<i>[deleted]</i>' : esc(n.body).replace(/@([A-Za-z0-9_.\-]+)/g, '<b>@$1</b>')) + '</div>' +
              ((n.revisions || []).length ? '<div class="muted">' + n.revisions.length + ' old revision(s) kept</div>' : '') +
              (couldEdit ? '<div class="actions">' + couldEdit + '</div>' : '') + replies.map(r => renderTree(r, depth + 1)).join('') + '</div>';
          };
          list.innerHTML = roots.map(n => renderTree(n, 0)).join('');
        }
        function currentPlayNotes() { return TL.notes.filter(n => TL.play && n.playId === TL.play.id); }
        async function addNote() {
          if (!TL.play) { toast('Open a play first.'); return; }
          const input = $('noteBody'); const body = (input ? input.value : '').trim(); if (!body) { toast('Type a note first.'); return; }
          const note = { id: rid(), gameId: TL.data ? TL.data.gameId : '', playId: TL.play.id, frame: frameNow(), parentId: '', body, author: TL.author, mentions: parseMentions(body), readBy: [TL.author], createdUtc: nowIso(), updatedUtc: nowIso(), deleted: false, revisions: [] };
          if (input) input.value = '';
          await submitLocalNote('add', note);
        }
        async function addReply(id) {
          const parent = TL.notes.find(n => n.id === id); if (!parent) return;
          const body = (prompt('Reply', '') || '').trim(); if (!body) return;
          const note = { id: rid(), gameId: parent.gameId || (TL.data ? TL.data.gameId : ''), playId: parent.playId, frame: parent.frame || 0, parentId: parent.id, body, author: TL.author, mentions: parseMentions(body), readBy: [TL.author], createdUtc: nowIso(), updatedUtc: nowIso(), deleted: false, revisions: [] };
          await submitLocalNote('reply', note);
        }
        async function submitLocalNote(action, note, extra) {
          if (TL.share) return;
          const ro = TL.data && TL.data.permissions && TL.data.permissions.readOnly;
          if (ro) { toast(TL.data.permissions.reason || 'Read-only: notes cannot be changed.', true); return; }
          // optimistic local update
          const i = TL.notes.findIndex(n => n.id === note.id);
          if (i >= 0) { const old = TL.notes[i]; if ((note.updatedUtc || '') >= (old.updatedUtc || '') && note.body !== old.body) { note.revisions = (old.revisions || []).concat([{ body: old.body, author: old.author, savedUtc: old.updatedUtc || nowIso() }]); } TL.notes[i] = Object.assign({}, old, note); }
          else TL.notes.push(note);
          renderNotes();
          try {
            const res = await api('/api/touchline/notes', { json: Object.assign({ action, note, author: TL.author }, extra || {}) });
            if (res.notes) TL.notes = res.notes; else if (res.note) mergeNotes([res.note]);
            renderNotes(); cacheData(Object.assign({}, TL.data, { notes: TL.notes }));
          } catch (e) {
            if (e.status === 403) { toast(e.message || 'Read-only: cannot upload.', true); return; }
            setOnline(false); await queue('note', note); toast('Offline: note saved on this device and queued.');
          }
        }
        async function editNote(id) {
          const n = TL.notes.find(x => x.id === id); if (!n) return;
          const body = prompt('Edit note', n.body || ''); if (body == null) return;
          const copy = Object.assign({}, n, { body: body.trim(), updatedUtc: nowIso() });
          copy.mentions = parseMentions(copy.body);
          await submitLocalNote('edit', copy);
        }
        async function deleteNote(id) {
          const n = TL.notes.find(x => x.id === id); if (!n) return;
          if (!confirm('Delete this note? The old text is kept as a revision.')) return;
          const copy = Object.assign({}, n, { deleted: true, body: '', updatedUtc: nowIso() });
          await submitLocalNote('delete', copy);
        }
        async function readNote(id, read) {
          const n = TL.notes.find(x => x.id === id); if (!n) return;
          n.readBy = n.readBy || [];
          if (read) { if (!n.readBy.some(r => r.toLowerCase() === TL.author.toLowerCase())) n.readBy.push(TL.author); }
          else n.readBy = n.readBy.filter(r => r.toLowerCase() !== TL.author.toLowerCase());
          renderNotes();
          try {
            const res = await api('/api/touchline/notes', { json: { action: read ? 'read' : 'unread', noteId: id, reader: TL.author, author: TL.author } });
            if (res.notes) { TL.notes = res.notes; renderNotes(); }
          } catch (e) { if (e.status !== 403) { setOnline(false); await queue('read', { noteId: id, reader: TL.author, read }); } }
        }
        async function markReview() {
          if (!TL.play) { toast('Open a play first.'); return; }
          const raw = prompt('Mark this play for review on the desk. Add a note (optional):', 'Check this play');
          if (raw == null) return;
          const body = raw.trim();
          const payload = { playId: TL.play.id, frame: frameNow(), body: body || 'Review requested', author: TL.author };
          if (TL.share || (TL.data && TL.data.permissions && TL.data.permissions.readOnly)) { toast('Read-only: review requests are disabled.', true); return; }
          const localNote = { id: rid(), gameId: TL.data ? TL.data.gameId : '', playId: TL.play.id, frame: frameNow(), parentId: '', body: payload.body, author: TL.author, mentions: parseMentions(payload.body), readBy: [], createdUtc: nowIso(), updatedUtc: nowIso(), deleted: false };
          try {
            const res = await api('/api/touchline/requests', { json: payload });
            if (res.note) mergeNotes([res.note]);
            toast('Play marked for review on the desk.');
          } catch (e) {
            if (e.status === 403) { toast(e.message || 'Read-only.', true); return; }
            setOnline(false); mergeNotes([localNote]); await queue('request', payload); toast('Offline: review request queued.');
          }
        }

        // ---------- Shared session ----------
        function renderSessionBits() {
          const info = $('sessionInfo'); const btn = $('sessionJoinBtn');
          if (btn) btn.textContent = TL.joined ? 'Leave session' : 'Share session'; if (btn) btn.classList.toggle('on', TL.joined);
          if (!info) return;
          const s = TL.session;
          if (!s) { info.textContent = 'Shared session: not started'; return; }
          const parts = (s.participants || []).map(p => p.name + (p.online === false ? ' (away)' : '')).join(', ');
          info.textContent = 'Session' + (s.driver ? ' · ' + s.driver + ' driving' : '') + (parts ? ' · ' + parts : '') + (TL.follow ? ' · following' : '');
        }
        async function toggleSession() {
          if (TL.share) return;
          if (TL.joined) {
            try { const r = await api('/api/touchline/session', { json: { action: 'leave', author: TL.author, clientId: TL.clientId } }); TL.session = r.session || TL.session; } catch (e) {}
            TL.joined = false; renderSessionBits(); toast('Left shared session.'); return;
          }
          try {
            const r = await api('/api/touchline/session', { json: { action: 'join', author: TL.author, clientId: TL.clientId, name: TL.author, role: TL.mode } });
            TL.session = r.session; TL.joined = true; TL.follow = false; if ($('followBox')) $('followBox').checked = false;
            renderSessionBits(); sendSessionUpdate(true); toast('Joined shared session.');
            if (!TL.sessionTimer) TL.sessionTimer = setInterval(pollSession, 1500);
          } catch (e) { if (e.status === 403) toast(e.message || 'Read-only.', true); else { setOnline(false); toast('Offline: cannot join a shared session now.', true); } }
        }
        let sessionSendAt = 0;
        async function sendSessionUpdate(force) {
          if (!TL.joined || TL.share || !TL.data) return;
          const t = Date.now(); if (!force && t - sessionSendAt < 450) return; sessionSendAt = t;
          const playing = videoEl && !videoEl.paused;
          const payload = { action: 'update', author: TL.author, clientId: TL.clientId, driver: TL.author, gameId: TL.data.gameId, cutupId: TL.cutupId || '', playId: TL.play ? TL.play.id : '', playIndex: TL.play ? TL.playList.findIndex(p => p.id === TL.play.id) : 0, positionSeconds: videoEl ? videoEl.currentTime : 0, frame: frameNow(), playing: !!playing, pointerX: TL.session ? TL.session.pointerX : 0.5, pointerY: TL.session ? TL.session.pointerY : 0.5, pointerVisible: !!(TL.session && TL.session.pointerVisible), pointerLabel: TL.session ? TL.session.pointerLabel : '' };
          try { const r = await api('/api/touchline/session', { json: payload }); if (r.session) { TL.session = r.session; renderSessionBits(); } } catch (e) { if (e.status !== 403) setOnline(false); }
        }
        async function sendPointer(e) {
          const t = Date.now(); if (t - TL.lastSentPointer < 180 || !TL.joined) return; TL.lastSentPointer = t;
          const p = pointerNorm(e);
          try { const r = await api('/api/touchline/session', { json: { action: 'update', author: TL.author, clientId: TL.clientId, driver: TL.session ? TL.session.driver : TL.author, pointerX: p.x, pointerY: p.y, pointerVisible: true, pointerLabel: TL.author } }); if (r.session) { TL.session = r.session; renderSessionBits(); } } catch (e) {}
        }
        async function pollSession() {
          if (TL.share || TL.offline || !TL.data) return;
          try {
            const r = await api('/api/touchline/session');
            const s = r.session; if (!s) { TL.session = null; renderSessionBits(); return; }
            TL.session = s; renderSessionBits();
            if (TL.follow && TL.joined && s.driver && String(s.driver).toLowerCase() !== String(TL.author).toLowerCase() && s.updatedUtc) {
              const age = Date.now() - new Date(s.updatedUtc).getTime();
              if (age < 6000 || s.playing) applySession(s);
            }
          } catch (e) {}
        }
        function applySession(s) {
          if (TL.applyingSession || !s) return;
          if (s.playId && (!TL.play || TL.play.id !== s.playId)) { TL.applyingSession = true; openPlay(s.playId, { startAt: Number(s.positionSeconds || 0), play: !!s.playing, silent: true }).then(() => { setTimeout(() => { TL.applyingSession = false; }, 600); }); return; }
          if (!videoEl || !TL.play) return;
          TL.applyingSession = true;
          if (Math.abs(videoEl.currentTime - Number(s.positionSeconds || 0)) > 0.08) { try { videoEl.currentTime = Number(s.positionSeconds || 0); } catch (e) {} }
          if (s.playing && videoEl.paused) videoEl.play().catch(() => {}); else if (!s.playing && !videoEl.paused) videoEl.pause();
          redrawOverlay();
          setTimeout(() => { TL.applyingSession = false; }, 250);
        }
        async function seekToFrame(f) {
          if (!videoEl || !TL.play) return;
          videoEl.pause(); TL.applyingSession = true; const t = Math.max(0, f / TL.fps);
          try { videoEl.currentTime = t; } catch (e) {}
          redrawOverlay(); updateFrameTag(); setTimeout(() => { TL.applyingSession = false; }, 120); sendSessionUpdate(true);
        }

        // ---------- Offline packs ----------
        async function loadInstalled() {
          TL.installed = {};
          try {
            const keys = (await idbKeys('kv')) || [];
            for (const k of keys) if (typeof k === 'string' && k.indexOf('pack:') === 0) { const meta = await idbGet('kv', k); if (meta && meta.manifest && meta.manifest.id) TL.installed[meta.manifest.id] = meta; }
          } catch (e) {}
        }
        function packExpired(p) { return p.expiresUtc && new Date(p.expiresUtc).getTime() <= Date.now(); }
        function packList() {
          const map = new Map();
          (TL.packs || []).forEach(p => { const m = p.manifest || p; if (m && m.id) map.set(m.id, Object.assign({}, m, { zipBytes: p.zipBytes || m.totalBytes || 0, exists: p.exists !== false, expired: !!p.expired || packExpired(m) })); });
          Object.values(TL.installed || {}).forEach(meta => { const m = meta.manifest; if (!map.has(m.id)) map.set(m.id, Object.assign({}, m, { zipBytes: m.totalBytes || 0, exists: true, expired: packExpired(m) })); else map.get(m.id).installed = true; });
          map.forEach(m => { m.installed = !!TL.installed[m.id]; m.expired = packExpired(m); });
          return Array.from(map.values());
        }
        function checkPackSelected() {
          const sel = Array.from(document.querySelectorAll('.packPlayCheck:checked')).map(x => x.value);
          return sel;
        }
        function packEstimateHtml() {
          const ids = checkPackSelected(); const count = ids.length; const q = ($('packQuality') && $('packQuality').value) || 'High1080';
          const factor = { Original: 1, High1080: 0.72, Medium720: 0.38, Low480: 0.18 }[q] || 0.72;
          const bytes = Math.round(count * 4.2 * 1024 * 1024 * factor);
          const secs = bytes / (TL.speedBps || 8 * 1024 * 1024);
          return '<div class="muted" id="packEstimate">' + (count ? (count + ' play(s) · about ' + fmtBytes(bytes) + ' · about ' + fmtTime(secs) + ' at current speed') : 'Choose plays or a cutup to see the estimated size and download time.') + '</div>';
        }
        function renderPacks() {
          const pane = $('extraPane'); if (!pane) return;
          const packs = packList(); const plays = sourcePlays();
          const totalUsed = packs.filter(p => p.installed).reduce((n, p) => n + Number(p.totalBytes || 0), 0);
          const installedCount = packs.filter(p => p.installed).length;
          pane.innerHTML = '<div class="title">OFFLINE PACKS <span class="right">' + fmtBytes(totalUsed) + ' stored · ' + installedCount + ' installed</span></div>' +
            '<div class="grid2"><div><div class="field">Name<input id="packName" value="' + esc((TL.data ? (TL.data.gameId || 'Game') : 'Game') + ' pack') + '"/></div>' +
            '<div class="row" style="margin-top:6px"><label class="field" style="flex:1">Quality<select id="packQuality" data-bind="packEstimate"><option>Original</option><option selected>High1080</option><option>Medium720</option><option>Low480</option></select></label>' +
            '<label class="field" style="flex:1">Expires<select id="packExpiry"><option value="1">1 day</option><option value="7" selected>7 days</option><option value="30">30 days</option><option value="0">Never</option></select></label></div>' +
            '<div class="row" style="margin-top:6px"><button class="accent" data-act="packBuild">Build pack</button><button class="small" data-act="clearExpired">Clear expired</button></div>' +
            '<div id="packEstimateWrap">' + packEstimateHtml() + '</div></div>' +
            '<div><div class="muted" style="margin-bottom:4px">Plays to include (none checked = all filtered plays)</div><div class="list" style="max-height:180px">' + plays.map(p => '<label class="row" style="font-size:12px;padding:3px 0"><input type="checkbox" class="packPlayCheck" value="' + esc(p.id) + '" style="min-height:18px;width:18px" data-bind="packEstimate" onchange="tlEstimate()"/> ' + esc(playTitle(p)) + '</label>').join('') + '</div></div></div>' +
            '<div style="margin-top:10px">' + (packs.length ? packs.map(p => {
              const meta = TL.installed[p.id]; const dl = TL.downloads[p.id];
              const status = p.installed ? '<span class="badge">verified</span>' : (dl && dl.state === 'running' ? '<span class="badge off">downloading ' + Math.round(100 * (dl.received || 0) / Math.max(1, dl.total || p.totalBytes || 1)) + '%</span>' : (p.exists === false ? '<span class="badge warnbadge">file missing on desk</span>' : '<span class="badge warnbadge">not downloaded</span>'));
              const expiry = p.expiresUtc ? ('expires ' + fmtDate(p.expiresUtc)) : 'never expires';
              return '<div class="pack"><div class="packhead"><b>' + esc(p.name || 'Pack') + '</b> <span class="tag">' + esc(p.quality || '') + '</span><span class="tag">' + fmtBytes(p.totalBytes || p.zipBytes || 0) + '</span>' + status + (p.pinned ? ' <span class="badge pin">pinned</span>' : '') + (p.expired ? ' <span class="badge warnbadge">expired</span>' : '') + '<span class="muted" style="margin-left:auto">' + esc(expiry) + ' · ' + (p.files || []).length + ' files</span></div>' +
                '<div class="muted" style="margin-top:4px">' + esc((p.playIds || []).length + ' play(s) · ' + (p.filterDescription || 'selected plays')) + '</div>' +
                (dl && dl.state === 'running' ? '<div class="progress"><i style="width:' + Math.min(100, 100 * (dl.received || 0) / Math.max(1, dl.total || p.totalBytes || 1)) + '%"></i></div><div class="muted">' + fmtBytes(dl.received || 0) + ' of ' + fmtBytes(dl.total || p.totalBytes || 0) + (dl.resumed ? ' · resumed' : '') + '</div>' : '') +
                (dl && dl.state === 'verifying' ? '<div class="muted">Checking SHA-256 digest…</div>' : '') +
                '<div class="row" style="margin-top:6px">' +
                '<button class="small accent" data-act="packDownload" data-id="' + esc(p.id) + '"' + (p.expired && !p.pinned ? ' disabled' : '') + '>' + (p.installed ? 'Download again' : (dl && dl.state === 'running' ? 'Downloading…' : 'Download')) + '</button>' +
                '<button class="small" data-act="openPack" data-id="' + esc(p.id) + '"' + (!p.installed || (p.expired && !p.pinned) ? ' disabled' : '') + '>Open offline</button>' +
                '<button class="small" data-act="pinPack" data-id="' + esc(p.id) + '">' + (p.pinned ? 'Unpin' : 'Pin') + '</button>' +
                '<button class="small" data-act="refreshPack" data-id="' + esc(p.id) + '">Refresh</button>' +
                '<button class="small" data-act="verifyPack" data-id="' + esc(p.id) + '">Verify</button>' +
                '<button class="small danger" data-act="deletePack" data-id="' + esc(p.id) + '">Remove</button></div></div>';
            }).join('') : '<div class="muted">No offline packs yet. Pick plays, choose a quality, and build one.</div>') + '</div>';
        }
        window.tlEstimate = function () { const w = $('packEstimateWrap'); if (w) w.innerHTML = packEstimateHtml(); };
        function entriesFromZip(blob) {
          return blob.arrayBuffer().then(buf => {
            const dv = new DataView(buf), u8 = new Uint8Array(buf);
            let eocd = -1;
            for (let i = u8.length - 22; i >= Math.max(0, u8.length - 65557); i--) { if (dv.getUint32(i, true) === 0x06054b50) { eocd = i; break; } }
            if (eocd < 0) throw new Error('The download is not a valid pack ZIP.');
            const count = dv.getUint16(eocd + 10, true); let off = dv.getUint32(eocd + 16, true); const entries = {};
            for (let i = 0; i < count; i++) {
              if (dv.getUint32(off, true) !== 0x02014b50) break;
              const method = dv.getUint16(off + 10, true); const compSize = dv.getUint32(off + 20, true);
              const nameLen = dv.getUint16(off + 28, true), extraLen = dv.getUint16(off + 30, true), commentLen = dv.getUint16(off + 32, true), localOff = dv.getUint32(off + 42, true);
              const name = new TextDecoder().decode(u8.subarray(off + 46, off + 46 + nameLen)); off += 46 + nameLen + extraLen + commentLen;
              if (name.endsWith('/')) continue;
              const lnameLen = dv.getUint16(localOff + 26, true), lextraLen = dv.getUint16(localOff + 28, true);
              const start = localOff + 30 + lnameLen + lextraLen;
              entries[name] = { method, raw: u8.slice(start, start + compSize) };
            }
            return entries;
          });
        }
        async function unpackZip(blob) {
          const entries = await entriesFromZip(blob); const out = {};
          for (const name of Object.keys(entries)) {
            const e = entries[name];
            if (e.method === 0) out[name] = e.raw;
            else if (e.method === 8) {
              if (typeof DecompressionStream === 'undefined') throw new Error('This browser cannot open compressed packs.');
              const stream = new Blob([e.raw]).stream().pipeThrough(new DecompressionStream('deflate-raw'));
              out[name] = new Uint8Array(await new Response(stream).arrayBuffer());
            } else throw new Error('Unsupported compression in pack file: ' + name);
          }
          return out;
        }
        async function sha256Hex(bytes) {
          const digest = await crypto.subtle.digest('SHA-256', bytes);
          return Array.from(new Uint8Array(digest)).map(b => b.toString(16).padStart(2, '0')).join('');
        }
        function packAction(id, action, extra) {
          return api('/api/touchline/packs/action', { json: Object.assign({ action, id }, extra || {}) });
        }
        async function verifyAndInstallPack(pack, zipBlob) {
          TL.downloads[pack.id] = { state: 'verifying', received: pack.totalBytes, total: pack.totalBytes };
          if (TL.tab === 'packs') renderPacks();
          let entries;
          try { entries = await unpackZip(zipBlob); } catch (e) { delete TL.downloads[pack.id]; toast(e.message, true); throw e; }
          let manifest = pack;
          if (entries['manifest.json']) {
            try { const zm = JSON.parse(new TextDecoder().decode(entries['manifest.json'])); if (zm && zm.files) manifest = zm; } catch (e) {}
          }
          const files = manifest.files || pack.files || [];
          if (!files.length) throw new Error('Pack manifest has no files to verify.');
          for (const f of files) {
            const bytes = entries[f.relativePath];
            if (!bytes) { delete TL.downloads[pack.id]; throw new Error('Pack is missing file: ' + f.relativePath); }
            const hash = await sha256Hex(bytes);
            if (String(f.sha256 || '').toLowerCase() !== hash) { delete TL.downloads[pack.id]; throw new Error('Digest check failed: ' + f.relativePath + ' is bad.'); }
          }
          const storedManifest = Object.assign({}, pack, manifest, { id: pack.id || manifest.id, files });
          for (const name of Object.keys(entries)) await idbPut('blobs', storedManifest.id + '::' + name, new Blob([entries[name]]));
          const meta = { manifest: storedManifest, installedUtc: nowIso(), verified: true, bytes: zipBlob.size };
          await idbPut('kv', 'pack:' + storedManifest.id, meta);
          await idbDel('kv', 'partial:' + storedManifest.id);
          TL.installed[storedManifest.id] = meta;
          delete TL.downloads[pack.id];
          toast('Pack verified and ready offline: ' + (storedManifest.name || 'Offline pack'));
        }
        async function downloadPack(id) {
          const packs = packList(); const pack = packs.find(p => p.id === id); if (!pack) return;
          if (pack.expired && !pack.pinned) { toast('This pack expired. Refresh it before downloading.', true); return; }
          if (TL.downloads[id] && TL.downloads[id].state === 'running') return;
          let partial = await idbGet('kv', 'partial:' + id).catch(() => null);
          let offset = partial ? partial.size : 0;
          const headers = {}; if (offset > 0) headers['Range'] = 'bytes=' + offset + '-';
          let res;
          try { res = await fetch('/api/touchline/packs/download?id=' + encodeURIComponent(id), { headers, credentials: 'same-origin' }); }
          catch (e) { setOnline(false); toast('Offline: download paused. It will resume when online.', true); return; }
          if (!res.ok) { toast('Download failed: HTTP ' + res.status, true); return; }
          if (offset > 0 && res.status !== 206) { offset = 0; partial = null; headers['Range'] = ''; }
          const total = offset + Number(res.headers.get('Content-Length') || (pack.totalBytes || 0) - offset || 0);
          TL.downloads[id] = { state: 'running', received: offset, total, resumed: offset > 0 };
          if (TL.tab === 'packs') renderPacks();
          const parts = partial ? [partial] : []; let received = offset; let lastSave = 0;
          try {
            const reader = res.body.getReader();
            while (true) {
              const { done, value } = await reader.read(); if (done) break;
              parts.push(value); received += value.length;
              const dl = TL.downloads[id]; if (dl) { dl.received = received; dl.total = total || received; }
              if (TL.tab === 'packs' && Date.now() - lastSave > 400) { lastSave = Date.now(); renderPacks(); }
              if (Date.now() - lastSave > 1200) { await idbPut('kv', 'partial:' + id, new Blob(parts)); }
              const started = Date.now();
              if (!TL._dlStart) TL._dlStart = { t: started, bytes: offset };
              const elapsed = (Date.now() - TL._dlStart.t) / 1000;
              if (elapsed > 1) TL.speedBps = Math.max(150000, (received - TL._dlStart.bytes) / elapsed);
            }
            const zipBlob = new Blob(parts, { type: 'application/zip' });
            await idbPut('kv', 'partial:' + id, zipBlob);
            await verifyAndInstallPack(pack, zipBlob);
            TL._dlStart = null;
          } catch (e) {
            try { await idbPut('kv', 'partial:' + id, new Blob(parts)); } catch (x) {}
            TL.downloads[id] = { state: 'paused', received, total }; setOnline(false);
            toast(e.message && e.message.indexOf('Digest') >= 0 ? e.message : 'Download paused at ' + fmtBytes(received) + '. It will resume when online.', true);
            if (e.message && (e.message.indexOf('Digest') >= 0 || e.message.indexOf('missing file') >= 0)) { delete TL.downloads[id]; await idbDel('kv', 'partial:' + id); }
            if (TL.tab === 'packs') renderPacks();
          }
        }
        async function buildPack() {
          const checked = checkPackSelected();
          const playIds = checked.length ? checked : filteredPlays().map(p => p.id);
          if (!playIds.length) { toast('No plays to pack.', true); return; }
          const quality = ($('packQuality') && $('packQuality').value) || 'High1080';
          const expiryDays = Number(($('packExpiry') && $('packExpiry').value) || '7');
          const payload = { playIds, quality, name: (($('packName') && $('packName').value) || 'Offline pack').trim(), filter: TL.filter.search || TL.filter.type || '', expiryDays, author: TL.author };
          toast('Building pack with ' + playIds.length + ' play(s)…');
          try {
            const r = await api('/api/touchline/packs/build', { json: payload }); const manifest = r.manifest;
            if (!manifest) throw new Error('The desk did not return a pack manifest.');
            await loadData(true);
            if (!TL.packs.some(p => p.id === manifest.id)) TL.packs.push(Object.assign({}, manifest, { exists: true }));
            renderExtra(); toast('Pack built: ' + fmtBytes(manifest.totalBytes || 0) + '. Starting download.');
            downloadPack(manifest.id);
          } catch (e) { toast(e.message || 'Pack build failed.', true); }
        }
        async function openOfflinePack(id) {
          const meta = TL.installed[id]; if (!meta) { toast('Download this pack before opening it offline.', true); return; }
          const m = meta.manifest;
          if (packExpired(m) && !m.pinned) { toast('This pack expired. Refresh or pin it to open it.', true); return; }
          let plays = [], notes = [];
          try {
            const pb = await idbGet('blobs', id + '::data/plays.json'); if (pb) { const j = JSON.parse(await pb.text()); plays = Array.isArray(j) ? j : (j.plays || []); }
            const nb = await idbGet('blobs', id + '::data/notes.json'); if (nb) { const j = JSON.parse(await nb.text()); notes = Array.isArray(j) ? j : (j.notes || []); }
          } catch (e) {}
          if (!plays.length) { toast('The pack has no play data.', true); return; }
          TL.offlinePack = id; TL.packPlays = plays; TL.packNotes = notes; TL.cutupId = ''; TL.tab = 'viewer'; TL.drawing = false;
          renderAll(); toast('Opened offline pack: ' + (m.name || 'pack') + ' (' + plays.length + ' plays)');
          openPlay(plays[0].id);
        }
        function exitPack() { TL.offlinePack = ''; TL.packPlays = []; TL.packNotes = []; TL.tab = 'viewer'; renderAll(); }
        async function verifyPack(id) {
          try { const r = await api('/api/touchline/packs/verify?id=' + encodeURIComponent(id)); const v = r.verify || {}; toast(v.ok ? ('Pack verified: ' + (v.checkedFiles || (r.manifest && r.manifest.files ? r.manifest.files.length : 0)) + ' files OK.') : ('Pack check failed: ' + (v.badFile || v.detail || 'unknown file')), !v.ok); }
          catch (e) { toast(e.message || 'Could not verify pack.', true); }
        }
        async function pinPack(id) {
          const packs = packList(); const p = packs.find(x => x.id === id); if (!p) return;
          const action = p.pinned ? 'unpin' : 'pin';
          try {
            const r = await packAction(id, action); if (r.packs) TL.packs = r.packs;
            const meta = TL.installed[id]; if (meta) { meta.manifest.pinned = !p.pinned; await idbPut('kv', 'pack:' + id, meta); }
            renderExtra(); toast(action === 'pin' ? 'Pack pinned.' : 'Pack unpinned.');
          } catch (e) {
            const meta = TL.installed[id]; if (meta) { meta.manifest.pinned = !p.pinned; await idbPut('kv', 'pack:' + id, meta); }
            if (TL.offline) toast('Saved pin on this device; sync when online.'); else toast(e.message || 'Could not pin pack.', true);
            renderExtra();
          }
        }
        async function refreshPack(id) {
          const packs = packList(); const p = packs.find(x => x.id === id); if (!p) return;
          try {
            toast('Refreshing pack metadata…');
            const r = await packAction(id, 'refresh'); if (r.packs) TL.packs = r.packs;
            const updated = (r.manifest || (r.packs || []).find(x => x.id === id) || p);
            if (r.packs) TL.packs = r.packs; else { const i = TL.packs.findIndex(x => x.id === id); if (i >= 0) TL.packs[i] = Object.assign({}, updated, { exists: true }); else TL.packs.push(Object.assign({}, updated, { exists: true })); }
            renderExtra(); toast('Pack refreshed with the latest tags and clips. Re-download if it changed.');
          } catch (e) { toast(e.message || 'Could not refresh pack.', true); }
        }
        async function deletePack(id) {
          const meta = TL.installed[id]; const name = meta ? meta.manifest.name : id;
          if (!confirm('Remove "' + name + '" from this device? Its downloaded video and offline files will be deleted. Queued notes and drawings stay.')) return;
          const keys = (await idbKeys('blobs')).filter(k => String(k).indexOf(id + '::') === 0);
          for (const k of keys) await idbDel('blobs', k);
          await idbDel('kv', 'pack:' + id); await idbDel('kv', 'partial:' + id); delete TL.installed[id];
          if (TL.offlinePack === id) exitPack(); else renderExtra();
          try { const r = await packAction(id, 'delete'); if (r.packs) TL.packs = r.packs; } catch (e) {}
          renderExtra(); toast('Removed offline pack from this device.');
        }
        async function clearExpired() {
          const list = packList().filter(p => p.expired && !p.pinned); if (!list.length) { toast('No expired, unpinned packs.'); return; }
          if (!confirm('Remove ' + list.length + ' expired pack(s)? Pinned packs are kept.')) return;
          for (const p of list) {
            if (TL.installed[p.id]) { const keys = (await idbKeys('blobs')).filter(k => String(k).indexOf(p.id + '::') === 0); for (const k of keys) await idbDel('blobs', k); await idbDel('kv', 'pack:' + p.id); delete TL.installed[p.id]; }
            try { await packAction(p.id, 'delete'); } catch (e) {}
          }
          await loadData(true); renderExtra(); toast('Cleared ' + list.length + ' expired pack(s).');
        }

        // ---------- Playbook ----------
        function pbBook() { return (TL.playbooks || []).find(b => b.id === TL.pbBookId) || (TL.playbooks || [])[0] || null; }
        function pbPlay() { const b = pbBook(); if (!b) return null; return (b.plays || []).find(p => p.id === TL.pbPlayId) || (b.plays || [])[0] || null; }
        function drawPbCanvas() {
          const c = $('pbCanvas'); if (!c) return;
          const rect = c.getBoundingClientRect(); if (rect.width < 2) return;
          const dpr = Math.min(2, window.devicePixelRatio || 1); c.width = Math.round(rect.width * dpr); c.height = Math.round(rect.height * dpr);
          const ctx = c.getContext('2d'); ctx.setTransform(1, 0, 0, 1, 0, 0); ctx.clearRect(0, 0, c.width, c.height);
          ctx.strokeStyle = 'rgba(255,255,255,.25)'; ctx.lineWidth = dpr;
          for (let i = 1; i < 10; i++) { ctx.beginPath(); ctx.moveTo(c.width * i / 10, 0); ctx.lineTo(c.width * i / 10, c.height); ctx.stroke(); }
          const play = pbPlay(); const r = { x: 0, y: 0, w: c.width, h: c.height };
          (play && play.diagram || []).forEach(m => drawMark(ctx, m, r));
          if (TL.pbDraft) drawMark(ctx, Object.assign({ color: markColor(), width: 4 }, TL.pbDraft), r);
        }
        function pbNorm(e) { const c = $('pbCanvas'); const r = c.getBoundingClientRect(); return { x: Math.max(0, Math.min(1, (e.clientX - r.left) / r.width)), y: Math.max(0, Math.min(1, (e.clientY - r.top) / r.height)) }; }
        function pbDown(e) {
          const play = pbPlay(); if (!play) return;
          if (TL.data && TL.data.permissions && TL.data.permissions.readOnly) { toast('Read-only.', true); return; }
          e.preventDefault(); $('pbCanvas').setPointerCapture(e.pointerId); const p = pbNorm(e);
          if (TL.pbTool === 'Label') { const t = prompt('Label text:', ''); if (t == null) return; TL.pbDraft = { tool: 'Label', points: [p], text: t.trim() }; }
          else TL.pbDraft = { tool: TL.pbTool, points: [p, p], frame: 0, cameraIndex: -1 };
          drawPbCanvas();
        }
        function pbMove(e) { if (!TL.pbDraft) return; const p = pbNorm(e); if (TL.pbDraft.tool === 'Pen') TL.pbDraft.points.push(p); else if (TL.pbDraft.points.length > 1) TL.pbDraft.points[1] = p; else TL.pbDraft.points.push(p); drawPbCanvas(); }
        function pbUp(e) {
          if (!TL.pbDraft) return; const d = TL.pbDraft; TL.pbDraft = null; const play = pbPlay(); if (!play) return;
          const pts = d.points || []; const ok = d.tool === 'Pen' ? pts.length > 1 : (d.tool === 'Label' ? pts.length >= 1 : pts.length >= 2 && (Math.abs(pts[0].x - pts[1].x) + Math.abs(pts[0].y - pts[1].y) > 0.003));
          if (ok) { play.diagram = play.diagram || []; play.diagram.push({ id: rid(), tool: d.tool, frame: 0, cameraIndex: -1, color: markColor(), width: d.tool === 'Pen' ? 4 : 3.5, points: pts.slice(0, 200), text: d.text || '', arrowEnd: d.tool === 'Arrow', presenter: TL.author }); drawPbCanvas(); }
        }
        function renderPlaybook() {
          const pane = $('extraPane'); if (!pane) return;
          const books = TL.playbooks || []; let book = pbBook(); if (book) TL.pbBookId = book.id; let play = pbPlay(); if (play) TL.pbPlayId = play.id;
          const plays = sourcePlays();
          const assignments = play && play.assignments ? Object.entries(play.assignments).map(([k, v]) => k + ': ' + v).join('\n') : '';
          pane.innerHTML = '<div class="title">PLAYBOOK <span class="right">' + books.length + ' book(s)</span></div>' +
            '<div class="row" style="margin-bottom:8px"><select data-bind="pbBook" id="pbBookSel">' + (books.length ? books.map(b => '<option value="' + esc(b.id) + '"' + (book && b.id === book.id ? ' selected' : '') + '>' + esc(b.name || 'Playbook') + '</option>').join('') : '<option value="">No playbooks yet</option>') + '</select>' +
            '<button class="small accent" data-act="pbNew">New book</button><button class="small" data-act="pbImportTrigger">Import .spbook</button><input type="file" id="pbImport" accept=".spbook,.json" class="hidden" data-bind="pbImport"/>' +
            (book ? '<button class="small" data-act="pbExport">Export .spbook</button><button class="small danger" data-act="pbDeleteBook">Delete book</button>' : '') + '</div>' +
            (book ? '<div class="grid2" style="margin-bottom:8px"><label class="field">Book name<input data-bind="pbField" data-field="name" value="' + esc(book.name) + '"/></label><label class="field">Description<input data-bind="pbField" data-field="description" value="' + esc(book.description || '') + '"/></label></div>' +
            '<div class="row" style="margin-bottom:8px"><select id="pbPlaySel" data-bind="pbPlay">' + ((book.plays || []).length ? book.plays.map(p => '<option value="' + esc(p.id) + '"' + (play && p.id === play.id ? ' selected' : '') + '>' + esc(p.name || 'Play') + '</option>').join('') : '<option value="">No plays in this book</option>') + '</select><button class="small accent" data-act="pbAddPlay">Add play</button>' + (play ? '<button class="small danger" data-act="pbDeletePlay">Delete play</button>' : '') + '</div>' +
            (play ? '<div class="grid2"><div class="stack"><label class="field">Play name<input data-bind="pbPlayField" data-field="name" value="' + esc(play.name || '') + '"/></label><div class="grid2"><label class="field">Formation<input data-bind="pbPlayField" data-field="formation" value="' + esc(play.formation || '') + '"/></label><label class="field">Offense<input data-bind="pbPlayField" data-field="offense" value="' + esc(play.offense || '') + '"/></label><label class="field">Defense<input data-bind="pbPlayField" data-field="defense" value="' + esc(play.defense || '') + '"/></label><label class="field">Play type<select data-bind="pbPlayField" data-field="playType">' + ['Other','Run','Pass','Kick','Penalty','Turnover','Timeout','Review'].map(t => '<option' + ((play.playType || 'Other') === t ? ' selected' : '') + '>' + t + '</option>').join('') + '</select></label></div>' +
            '<label class="field">Assignment notes<textarea rows="3" data-bind="pbPlayField" data-field="assignmentNotes">' + esc(play.assignmentNotes || '') + '</textarea></label><label class="field">Assignments per position (one per line, Position: assignment)<textarea rows="4" data-bind="pbAssignments" placeholder="QB: Hand off left&#10;RB: Secure ball, follow guard">' + esc(assignments) + '</textarea></label>' +
            '<label class="field">Linked clip<select data-bind="pbLinkPlay"><option value="">Choose a logged play…</option>' + plays.map(p => '<option value="' + esc(p.id) + '">' + esc(playTitle(p)) + '</option>').join('') + '</select></label><div>' + (play.linkedPlayIds || []).map(id => '<span class="tag">' + esc(id) + '</span>').join('') + '</div>' +
            '<div class="row"><button class="accent" data-act="pbSaveBook">Save playbook</button><button class="small" data-act="pbOpenLinked"' + ((play.linkedPlayIds || []).length ? '' : ' disabled') + '>Open linked clip</button></div></div>' +
            '<div><div class="row" style="margin-bottom:5px">' + ['Pen','Line','Arrow','Rectangle','Ellipse','Label'].map(t => '<button class="small' + (TL.pbTool === t ? ' on' : '') + '" data-act="pbTool" data-tool="' + t + '">' + t + '</button>').join('') + '<input type="color" data-bind="color" value="' + esc(TL.colorHex) + '" style="width:44px;min-height:36px;padding:2px"/><button class="small danger" data-act="pbClear">Clear diagram</button></div>' +
            '<div class="pbCanvasWrap"><canvas id="pbCanvas"></canvas></div><div class="muted">Draw on the field with the selected tool. Shapes are saved with the playbook.</div></div></div>' : '<div class="muted">Add a play to this book to draw a diagram and add assignments.</div>') : '<div class="muted">Create a playbook or import a .spbook file.</div>');
          if (play) requestAnimationFrame(drawPbCanvas);
        }
        async function saveBook(book) {
          if (!book) return;
          try { const r = await api('/api/touchline/playbooks', { json: { action: 'save', playbook: book, author: TL.author } }); if (r.playbooks) TL.playbooks = r.playbooks; toast('Playbook saved.'); renderExtra(); }
          catch (e) { toast(e.message || 'Could not save playbook.', true); }
        }

        // ---------- Practice ----------
        function prScript() { return (TL.scripts || []).find(s => s.id === TL.practice.scriptId) || (TL.scripts || [])[0] || null; }
        function stopPracticeTimer() { if (TL.practice.timer) { clearInterval(TL.practice.timer); TL.practice.timer = null; } TL.practice.running = false; }
        function renderPractice() {
          const pane = $('extraPane'); if (!pane) return;
          const scripts = TL.scripts || []; let sc = prScript(); if (sc) TL.practice.scriptId = sc.id;
          const plays = sourcePlays();
          let seg = sc && sc.segments && sc.segments.length ? sc.segments[Math.max(0, Math.min(TL.practice.index, sc.segments.length - 1))] : null;
          if (!TL.practice.running && seg && (!TL.practice.remaining || TL.practice.lastSeg !== seg.id)) { TL.practice.remaining = Number(seg.seconds || 0); TL.practice.lastSeg = seg.id; }
          const total = sc ? (sc.segments || []).reduce((n, s) => n + Math.max(0, Number(s.seconds || 0)), 0) : 0;
          pane.innerHTML = '<div class="title">PRACTICE SCRIPT <span class="right">' + (sc ? fmtTime(total) + ' total' : '') + '</span></div>' +
            '<div class="row" style="margin-bottom:8px"><select data-bind="prScript" id="prScriptSel">' + (scripts.length ? scripts.map(s => '<option value="' + esc(s.id) + '"' + (sc && s.id === sc.id ? ' selected' : '') + '>' + esc(s.name || 'Script') + '</option>').join('') : '<option value="">No scripts yet</option>') + '</select><button class="small accent" data-act="prNew">New script</button>' + (sc ? '<button class="small danger" data-act="prDelete">Delete script</button>' : '') + '</div>' +
            (sc ? '<div class="grid2" style="margin-bottom:8px"><label class="field">Script name<input data-bind="prField" data-field="name" value="' + esc(sc.name || '') + '"/></label><label class="field">Notes<input data-bind="prField" data-field="notes" value="' + esc(sc.notes || '') + '"/></label></div>' +
            '<div class="card" style="background:#101720"><div class="title">TIMER <span class="right">' + (TL.practice.running ? 'RUNNING' : 'PAUSED') + '</span></div>' +
            '<div style="font-size:38px;font-weight:800;font-variant-numeric:tabular-nums;text-align:center" id="practiceClock">' + fmtTime(TL.practice.remaining || 0) + '</div>' +
            '<div style="text-align:center;font-size:13px;margin:4px 0 8px" id="practiceSegName">' + esc(seg ? (seg.name || 'Play') + ' · ' + (seg.seconds || 0) + 's' : 'No segments yet') + '</div>' +
            '<div class="row grow"><button class="big accent" data-act="prStartPause">' + (TL.practice.running ? '❚❚ Pause' : '▶ Start') + '</button><button class="big" data-act="prReset">↺ Reset</button><button class="big" data-act="prPrev">◀ Previous</button><button class="big" data-act="prNext">Next ▶</button></div>' +
            '<div class="row" style="margin-top:7px"><button class="big" data-act="prOpenClip">▶ Open linked clip</button><button class="small" data-act="prAdd" style="flex:1">+ Add current play</button></div></div>' +
            '<div style="margin-top:8px">' + ((sc.segments || []).length ? sc.segments.map((s, i) => '<div class="pack" style="' + (i === TL.practice.index ? 'border-color:#14a67c' : '') + '"><div class="row"><b>' + (i + 1) + '. ' + esc(s.name || 'Play') + '</b><span class="tag">' + esc(s.seconds || 0) + 's</span><span class="muted" style="margin-left:auto">' + esc(playTitleById(s.playId)) + '</span></div>' + (s.notes ? '<div class="muted">' + esc(s.notes) + '</div>' : '') + '<div class="row" style="margin-top:5px"><button class="small" data-act="prMove" data-i="' + i + '" data-dir="-1"' + (i === 0 ? ' disabled' : '') + '>↑</button><button class="small" data-act="prMove" data-i="' + i + '" data-dir="1"' + (i === (sc.segments || []).length - 1 ? ' disabled' : '') + '>↓</button><button class="small" data-act="prEdit" data-i="' + i + '">Edit</button><button class="small danger" data-act="prDeleteSeg" data-i="' + i + '">Remove</button></div></div>').join('') : '<div class="muted">No segments. Select a play in the Viewer, then press "+ Add current play".</div>') + '</div>' +
            '<div class="row" style="margin-top:8px"><button class="accent" data-act="prSave">Save script</button></div>' : '<div class="muted">Create a practice script to order plays with timers and linked clips.</div>');
        }
        function playTitleById(id) { const p = (TL.library.plays || []).find(x => x.id === id) || (TL.packPlays || []).find(x => x.id === id); return p ? playTitle(p) : (id ? 'linked play' : ''); }
        function updatePracticeClock() {
          const el = $('practiceClock'); if (!el) { renderPractice(); return; }
          el.textContent = fmtTime(TL.practice.remaining || 0);
          const sc = prScript(); const seg = sc && sc.segments ? sc.segments[TL.practice.index] : null;
          const sn = $('practiceSegName'); if (sn) sn.textContent = seg ? ((seg.name || 'Play') + ' · ' + (seg.seconds || 0) + 's') : 'No segments yet';
        }
        function togglePractice() {
          const sc = prScript(); if (!sc || !(sc.segments || []).length) { toast('Add segments first.'); return; }
          if (TL.practice.running) { stopPracticeTimer(); renderPractice(); return; }
          const seg = sc.segments[Math.max(0, Math.min(TL.practice.index, sc.segments.length - 1))];
          if (!TL.practice.remaining) TL.practice.remaining = Number(seg.seconds || 0);
          TL.practice.running = true; TL.practice.lastSeg = seg.id;
          TL.practice.timer = setInterval(() => {
            if (!TL.practice.running) return;
            TL.practice.remaining = Math.max(0, TL.practice.remaining - 1); updatePracticeClock();
            if (TL.practice.remaining <= 0) {
              if (TL.practice.index < (sc.segments || []).length - 1) { TL.practice.index++; const nx = sc.segments[TL.practice.index]; TL.practice.remaining = Number(nx.seconds || 0); TL.practice.lastSeg = nx.id; renderPractice(); }
              else { stopPracticeTimer(); renderPractice(); toast('Practice script complete.'); }
            }
          }, 1000);
          renderPractice();
        }
        function practiceGo(delta) {
          const sc = prScript(); if (!sc || !(sc.segments || []).length) return;
          stopPracticeTimer(); TL.practice.index = Math.max(0, Math.min((sc.segments || []).length - 1, TL.practice.index + delta));
          const seg = sc.segments[TL.practice.index]; TL.practice.remaining = Number(seg.seconds || 0); TL.practice.lastSeg = seg.id; renderPractice();
        }
        async function savePractice() {
          const sc = prScript(); if (!sc) return;
          try { const r = await api('/api/touchline/scripts', { json: { action: 'save', script: sc, author: TL.author } }); if (r.scripts) TL.scripts = r.scripts; toast('Practice script saved.'); renderExtra(); }
          catch (e) { toast(e.message || 'Could not save practice script.', true); }
        }

        // ---------- Players & share links ----------
        function allPlayerNames() {
          const map = new Map();
          (TL.players || []).forEach(p => { if (p.name) map.set(p.name, p); });
          (sourcePlays() || []).forEach(p => { const n = p.playerName || p.selectedPlayer; if (n && !map.has(n)) map.set(n, { id: n, name: n, number: '', team: p.team || '' }); (p.teammates || []).forEach(t => { if (!map.has(t)) map.set(t, { id: t, name: t, number: '', team: p.team || '' }); }); });
          return Array.from(map.values()).sort((a, b) => String(a.name).localeCompare(String(b.name)));
        }
        function playerPageData(name) {
          const plays = (sourcePlays() || []).filter(p => { const n = String(name).toLowerCase(); return String(p.playerName || '').toLowerCase().includes(n) || String(p.selectedPlayer || '').toLowerCase().includes(n) || (p.teammates || []).some(t => String(t).toLowerCase().includes(n)); });
          const ids = new Set(plays.map(p => p.id));
          const notes = (TL.notes || []).filter(n => ids.has(n.playId) || noteOnMeName(n, name));
          const byType = {}, byResult = {};
          let success = 0;
          plays.forEach(p => { const t = p.playType || 'Other'; byType[t] = (byType[t] || 0) + 1; const r = p.result || 'No result'; byResult[r] = (byResult[r] || 0) + 1; if (p.success) success++; });
          const tendencies = Object.entries(byType).map(([label, count]) => ({ label: 'Play type · ' + label, value: String(count), count, percentage: plays.length ? Math.round(100 * count / plays.length) : 0 }))
            .concat(Object.entries(byResult).map(([label, count]) => ({ label: 'Result · ' + label, value: String(count), count, percentage: plays.length ? Math.round(100 * count / plays.length) : 0 })));
          const drawings = [];
          plays.forEach(p => { const ann = TL.playerAnnotations[p.id] || TL.annotationCache[p.id]; if (ann) (ann.sets || []).forEach(s => (s.marks || []).forEach(m => { if (m.frame) drawings.push(m); })); });
          return { name, plays, notes, drawings, tendencies, success };
        }
        function noteOnMeName(n, name) { const x = String(name).toLowerCase(); return (n.mentions || []).some(m => String(m).toLowerCase() === x) || String(n.body || '').toLowerCase().includes('@' + x); }
        async function loadPlayerAnnotations(plays) {
          for (const p of plays.slice(0, 30)) {
            if (TL.annotationCache[p.id]) { TL.playerAnnotations[p.id] = TL.annotationCache[p.id]; continue; }
            try { const r = await api('/api/touchline/annotations?playId=' + encodeURIComponent(p.id)); if (r.annotation) { TL.playerAnnotations[p.id] = normalizeAnn(r.annotation); TL.annotationCache[p.id] = r.annotation; } } catch (e) {}
          }
        }
        function renderPlayers() {
          const pane = $('extraPane'); if (!pane) return;
          const players = allPlayerNames(); if (!TL.playerName && players.length) TL.playerName = players[0].name;
          const page = TL.playerName ? playerPageData(TL.playerName) : null;
          const links = (TL.shareLinks || []).filter(l => !TL.playerName || l.playerName === TL.playerName);
          pane.innerHTML = '<div class="title">PLAYERS &amp; SHARE LINKS <span class="right">read-only, expiring links</span></div>' +
            '<div class="row" style="margin-bottom:8px"><select data-bind="player" id="playerSel">' + (players.length ? players.map(p => '<option value="' + esc(p.name) + '"' + (p.name === TL.playerName ? ' selected' : '') + '>' + esc((p.number ? '#' + p.number + ' ' : '') + p.name + (p.team ? ' · ' + p.team : '')) + '</option>').join('') : '<option value="">No players in this game</option>') + '</select>' +
            '<label class="field" style="flex:0 0 130px">Link expires<select id="shareExpiry"><option value="60">1 hour</option><option value="1440" selected>1 day</option><option value="10080">7 days</option><option value="43200">30 days</option></select></label>' +
            '<button class="accent" data-act="createShare"' + (TL.playerName ? '' : ' disabled') + '>Create read-only link</button></div>' +
            (page ? '<div class="grid3" style="margin-bottom:8px"><div class="card" style="margin:0"><div class="muted">PLAYS</div><b style="font-size:22px">' + page.plays.length + '</b></div><div class="card" style="margin:0"><div class="muted">NOTES</div><b style="font-size:22px">' + page.notes.length + '</b></div><div class="card" style="margin:0"><div class="muted">DRAWINGS</div><b style="font-size:22px">' + page.drawings.length + '</b></div></div>' +
            '<div class="grid2"><div><div class="muted" style="margin-bottom:4px">TENDENCIES</div>' + (page.tendencies.length ? page.tendencies.map(t => '<div class="row" style="justify-content:space-between;font-size:12px;padding:3px 0;border-bottom:1px solid #1f2a37"><span>' + esc(t.label) + '</span><b>' + t.count + (t.percentage != null ? ' (' + t.percentage + '%)' : '') + '</b></div>').join('') : '<div class="muted">No plays logged for this player yet.</div>') + '</div>' +
            '<div><div class="muted" style="margin-bottom:4px">PLAYS</div><div class="list" style="max-height:220px">' + (page.plays.length ? page.plays.map(p => '<button class="item" data-act="openPlayerPlay" data-id="' + esc(p.id) + '"><b>' + esc(playTitle(p)) + '</b><span>' + esc(playSummary(p)) + '</span></button>').join('') : '<div class="muted">No plays.</div>') + '</div></div></div>' +
            '<div style="margin-top:8px"><div class="muted" style="margin-bottom:4px">NOTES AND DRAWINGS</div>' + (page.notes.length ? page.notes.map(n => '<div class="note"><div class="meta"><b>' + esc(n.author) + '</b> f ' + esc(n.frame || 0) + '<span>' + esc(fmtDate(n.updatedUtc)) + '</span></div><div class="body">' + esc(n.deleted ? '[deleted]' : n.body) + '</div></div>').join('') : '<div class="muted">No notes for this player.</div>') + '</div>' : '<div class="muted">Choose a player.</div>') +
            '<div style="margin-top:10px"><div class="muted" style="margin-bottom:4px">SHARE LINKS FOR ' + esc(TL.playerName || 'PLAYER') + '</div>' +
            (links.length ? links.map(l => '<div class="pack"><div class="row"><b>' + esc(l.playerName) + '</b><span class="badge' + (l.revoked || new Date(l.expiresUtc).getTime() <= Date.now() ? ' warnbadge' : '') + '">' + (l.revoked ? 'revoked' : (new Date(l.expiresUtc).getTime() <= Date.now() ? 'expired' : 'active')) + '</span><span class="muted">expires ' + esc(fmtDate(l.expiresUtc)) + '</span></div><div class="row" style="margin-top:5px"><input readonly value="' + esc(location.origin + '/share/' + l.token) + '" style="flex:1;min-width:160px;font-size:12px"/><button class="small" data-act="copyShare" data-token="' + esc(l.token) + '">Copy</button><button class="small danger" data-act="revokeShare" data-token="' + esc(l.token) + '">Revoke</button></div></div>').join('') : '<div class="muted">No share links for this player yet.</div>') + '</div>';
        }
        async function createShare() {
          if (!TL.playerName) return;
          const exp = Number(($('shareExpiry') && $('shareExpiry').value) || '1440');
          try {
            const player = allPlayerNames().find(p => p.name === TL.playerName) || { id: TL.playerName, name: TL.playerName, team: '' };
            const r = await api('/api/touchline/share', { json: { action: 'create', playerId: player.id || player.name, playerName: TL.playerName, expiresMinutes: exp, createdBy: TL.author } });
            if (r.links) TL.shareLinks = r.links; else if (r.link) TL.shareLinks.push(r.link);
            renderExtra(); toast('Read-only link created. It expires in ' + (exp >= 1440 ? Math.round(exp / 1440) + ' day(s)' : exp + ' minute(s)') + '.');
          } catch (e) { toast(e.message || 'Could not create link.', true); }
        }
        async function revokeShare(token) {
          if (!confirm('Revoke this link? Anyone using it will lose access.')) return;
          try { const r = await api('/api/touchline/share', { json: { action: 'revoke', token, author: TL.author } }); if (r.links) TL.shareLinks = r.links; else { const l = TL.shareLinks.find(x => x.token === token); if (l) l.revoked = true; } renderExtra(); toast('Link revoked.'); }
          catch (e) { toast(e.message || 'Could not revoke link.', true); }
        }

        // ---------- Extra tabs / shell ----------
        function renderExtra() {
          const pane = $('extraPane'); if (!pane) return;
          const workspace = $('workspace'), subtabs = $('subtabs');
          if (TL.mode === 'coach') { pane.classList.add('hidden'); workspace.classList.remove('hidden'); renderCoachMode(); renderNotes(); return; }
          const showViewer = TL.tab === 'viewer';
          workspace.classList.toggle('hidden', !showViewer); pane.classList.toggle('hidden', showViewer);
          if (subtabs) subtabs.querySelectorAll('button').forEach(b => b.classList.toggle('active', b.dataset.tab === TL.tab));
          if (showViewer) { renderViewerBits(); renderNotes(); return; }
          if (TL.tab === 'packs') renderPacks();
          else if (TL.tab === 'playbook') renderPlaybook();
          else if (TL.tab === 'practice') renderPractice();
          else if (TL.tab === 'players') { renderPlayers(); if (TL.playerName) { const page = playerPageData(TL.playerName); if (page.plays.length) loadPlayerAnnotations(page.plays).then(() => { if (TL.tab === 'players') renderPlayers(); }); } }
          else if (TL.tab === 'sync') {
            pane.innerHTML = '<div class="title">OFFLINE SYNC</div><div id="outboxCount" class="muted">Checking offline changes…</div>' +
              '<div class="row" style="margin-top:8px"><button class="accent" data-act="syncNow">Sync now</button><button class="small" data-act="refreshData">Refresh desk data</button></div>' +
              '<div class="muted" style="margin-top:8px">Notes, review requests and drawings made offline are saved on this device and uploaded to the desk when online. A read-only share link cannot upload.</div>' +
              '<div style="margin-top:8px"><div class="muted">CONNECTION</div><b>' + (TL.offline ? 'Offline — using saved data' : 'Online — connected to the desk') + '</b></div>';
            updateOutboxCount();
          }
        }
        function renderCoachMode() {
          document.body.className = 'coach';
          const lib = $('libraryPane'); if (lib) lib.classList.add('hidden');
          const ws = $('workspace'); if (ws) ws.classList.add('coach');
          // side pane notes moved underneath on small screens via CSS grid; grade big controls remain visible
          renderViewerBits(); renderNotes();
        }
        function renderAll() {
          if (TL.share) { renderShare(); return; }
          document.body.className = TL.mode === 'coach' ? 'coach' : 'review';
          $('normalView').classList.remove('hidden'); $('shareView').classList.add('hidden');
          $('normalModes').classList.remove('hidden');
          if ($('authorInput')) $('authorInput').value = TL.author;
          renderHeaderBits(); renderLibrary(); renderViewerBits(); renderNotes(); renderExtra();
          if (TL.mode === 'coach') { const lib = $('libraryPane'); if (lib) lib.classList.add('hidden'); document.querySelectorAll('.reviewOnly').forEach(el => el.classList.add('hidden')); }
          else { document.querySelectorAll('.reviewOnly').forEach(el => el.classList.remove('hidden')); renderLibrary(); }
          const speedSel = $('speedSelect'); if (speedSel) speedSel.value = String(TL.speed);
          const toolSel = $('toolSelect'); if (toolSel) toolSel.value = TL.tool;
          const colorInput = $('colorInput'); if (colorInput) colorInput.value = TL.colorHex;
          const fpsSel = $('fpsSelect'); if (fpsSel) fpsSel.value = String(TL.fps);
        }

        // ---------- Share read-only player page ----------
        async function bootShare(token) {
          TL.share = true; TL.shareToken = token; document.body.className = 'share';
          $('normalView').classList.add('hidden'); $('shareView').classList.remove('hidden'); $('normalModes').classList.add('hidden'); $('authorInput').classList.add('hidden'); $('installBtn').classList.add('hidden');
          document.querySelector('.brand b').textContent = 'TOUCHLINE · READ ONLY'; $('offlineBanner').classList.remove('show');
          try {
            const d = await api('/api/touchline/share/' + encodeURIComponent(token)); TL.shareData = d;
            $('gameSummary').textContent = 'Player page · expires ' + fmtDate(d.expiresUtc);
            renderShare();
          } catch (e) {
            $('shareView').innerHTML = '<div class="card shareCard"><div class="title">LINK UNAVAILABLE</div><p>' + esc(e.message || 'This link has expired or was revoked.') + '</p><p class="muted">Ask the coach for a new link.</p></div>';
          }
        }
        function renderShare() {
          const view = $('shareView'); const d = TL.shareData; if (!view || !d) return;
          const page = d.page || { name: d.player ? d.player.name : 'Player', plays: d.plays || [], notes: d.notes || [], drawings: [], tendencies: [] };
          const plays = d.plays || page.plays || [];
          const notes = d.notes || page.notes || [];
          const tendencies = page.tendencies || [];
          const cur = TL.sharePlay || plays[0] || null;
          const marks = cur ? (((d.annotations || {})[cur.id] || {}).sets || []).flatMap(s => (s.marks || []).filter(m => Number(m.frame) === TL.shareFrame())) : [];
          view.innerHTML = '<div class="card shareCard"><div class="title">' + esc(page.name || 'Player') + ' <span class="right">READ ONLY' + (d.expiresUtc ? ' · expires ' + esc(fmtDate(d.expiresUtc)) : '') + '</span></div>' +
            '<div class="muted" style="margin-bottom:8px">' + esc([page.team, page.opponent ? 'vs ' + page.opponent : '', (d.gameSummary && d.gameSummary.homeTeam) ? (d.gameSummary.awayTeam + ' @ ' + d.gameSummary.homeTeam) : ''].filter(Boolean).join(' · ')) + '</div>' +
            '<div class="grid3" style="margin-bottom:8px"><div class="card" style="margin:0"><div class="muted">PLAYS</div><b style="font-size:22px">' + plays.length + '</b></div><div class="card" style="margin:0"><div class="muted">NOTES</div><b style="font-size:22px">' + notes.length + '</b></div><div class="card" style="margin:0"><div class="muted">DRAWINGS</div><b style="font-size:22px">' + ((page.drawings || []).length) + '</b></div></div>' +
            (cur ? '<div class="shareVideoWrap"><video id="shareVid" playsinline preload="metadata"></video><canvas id="shareCanvas"></canvas></div>' +
            '<div class="row grow" style="margin-top:7px"><button data-act="sPrev">◀ Prev</button><button data-act="sStep" data-dir="-1">◀| Frame</button><button class="accent" data-act="sPlay">▶ Play</button><button data-act="sStep" data-dir="1">Frame |▶</button><button data-act="sNext">Next ▶</button></div>' +
            '<div class="row" style="margin-top:6px"><b>' + esc(playTitle(cur)) + '</b><span class="muted">' + esc(playSummary(cur)) + '</span><span class="muted" id="shareClock" style="margin-left:auto"></span></div>' : '<div class="muted">No plays for this player yet.</div>') +
            '<div class="grid2" style="margin-top:9px"><div><div class="title">PLAYS</div><div class="list" style="max-height:220px">' + plays.map(p => '<button class="item' + (cur && p.id === cur.id ? ' active' : '') + '" data-act="sOpen" data-id="' + esc(p.id) + '"><b>' + esc(playTitle(p)) + '</b><span>' + esc(playSummary(p)) + '</span></button>').join('') + '</div></div>' +
            '<div><div class="title">TENDENCIES</div>' + (tendencies.length ? tendencies.map(t => '<div class="row" style="justify-content:space-between;font-size:12px;padding:3px 0;border-bottom:1px solid #1f2a37"><span>' + esc(t.label) + '</span><b>' + t.count + (t.percentage != null ? ' (' + t.percentage + '%)' : '') + '</b></div>').join('') : '<div class="muted">No tendencies yet.</div>') + '</div></div>' +
            '<div style="margin-top:9px"><div class="title">NOTES</div>' + (notes.length ? notes.map(n => '<div class="note"><div class="meta"><b>' + esc(n.author) + '</b> f ' + esc(n.frame || 0) + '<span>' + esc(fmtDate(n.updatedUtc || n.createdUtc)) + '</span></div><div class="body">' + esc(n.deleted ? '[deleted]' : n.body) + '</div></div>').join('') : '<div class="muted">No notes shared.</div>') + '</div>' +
            '<div class="muted" style="margin-top:9px">Read-only link. Editing, uploading and review requests are disabled.</div></div>';
          wireShareVideo();
        }
        function TLShareFrame() { const v = $('shareVid'); return v ? Math.max(0, Math.round(v.currentTime * 30)) : 0; }
        TL.shareFrame = function () { return TLShareFrame(); };
        let shareBlobUrl = null;
        function wireShareVideo() {
          const v = $('shareVid'); if (!v || !TL.sharePlay) return;
          const cur = TL.sharePlay;
          if (shareBlobUrl) { try { URL.revokeObjectURL(shareBlobUrl); } catch (e) {} shareBlobUrl = null; }
          v.src = '/api/touchline/clip?id=' + encodeURIComponent(cur.id) + '&token=' + encodeURIComponent(TL.shareToken);
          v.playbackRate = 1;
          v.onloadedmetadata = () => { redrawShare(); updateShareClock(); };
          v.ontimeupdate = () => { redrawShare(); updateShareClock(); };
          v.onseeked = () => { redrawShare(); updateShareClock(); };
          v.onerror = () => { const wrap = v.parentElement; if (wrap) wrap.insertAdjacentHTML('afterend', '<div class="muted" style="margin-top:4px">No clip is available for this play, or the link expired.</div>'); };
          v.load(); redrawShare(); updateShareClock();
        }
        function updateShareClock() { const v = $('shareVid'); const c = $('shareClock'); if (v && c) c.textContent = 'f ' + TLShareFrame() + ' · ' + v.currentTime.toFixed(2) + 's'; }
        function redrawShare() {
          const v = $('shareVid'), c = $('shareCanvas'); if (!v || !c) return;
          const rect = c.getBoundingClientRect(); if (rect.width < 2) return;
          const dpr = Math.min(2, window.devicePixelRatio || 1); c.width = Math.round(rect.width * dpr); c.height = Math.round(rect.height * dpr);
          const ctx = c.getContext('2d'); ctx.setTransform(1, 0, 0, 1, 0, 0); ctx.clearRect(0, 0, c.width, c.height);
          if (!TL.sharePlay) return;
          const ann = (TL.shareData.annotations || {})[TL.sharePlay.id];
          const frame = TLShareFrame();
          const marks = ann ? (ann.sets || []).flatMap(s => (s.marks || []).filter(m => Number(m.frame) === frame)) : [];
          drawMarksOn(ctx, marks, v.videoWidth || 16, v.videoHeight || 9, c.width, c.height);
        }
        function shareOpen(id) { const plays = (TL.shareData && TL.shareData.plays) || []; TL.sharePlay = plays.find(p => p.id === id) || null; renderShare(); }
        function shareStep(dir) { const v = $('shareVid'); if (!v) return; v.pause(); try { v.currentTime = Math.max(0, v.currentTime + dir / 30); } catch (e) {} redrawShare(); updateShareClock(); }

        // ---------- Events ----------
        const actions = {
          tab(el) { TL.tab = el.dataset.tab; renderExtra(); },
          open(el) { openPlay(el.dataset.id); },
          openPlayerPlay(el) { TL.tab = 'viewer'; renderExtra(); openPlay(el.dataset.id); },
          prev() { openRelative(-1); }, next() { openRelative(1); },
          step(el) { stepFrame(Number(el.dataset.dir)); },
          playpause() { togglePlay(); },
          angle(el) { TL.camera = Number(el.dataset.cam); TL.drawing = false; updateDrawButtons(); renderViewerBits(); redrawOverlay(); },
          drawToggle() { if (!TL.play) { toast('Open a play first.'); return; } if (TL.data && TL.data.permissions && TL.data.permissions.readOnly) { toast('Read-only: drawing disabled.', true); return; } TL.drawing = !TL.drawing; if (TL.drawing && videoEl && !videoEl.paused) videoEl.pause(); updateDrawButtons(); resetOverlaySize(); redrawOverlay(); },
          clearFrame() { clearFrameMarks(); },
          markReview() { markReview(); },
          seekFrame(el) { seekToFrame(Number(el.dataset.frame)); },
          addNote() { addNote(); },
          replyNote(el) { addReply(el.dataset.id); },
          editNote(el) { editNote(el.dataset.id); },
          deleteNote(el) { deleteNote(el.dataset.id); },
          readNote(el) { readNote(el.dataset.id, true); },
          unreadNote(el) { readNote(el.dataset.id, false); },
          sessionJoin() { toggleSession(); },
          packBuild() { buildPack(); },
          openPack(el) { openOfflinePack(el.dataset.id); },
          packDownload(el) { downloadPack(el.dataset.id); },
          pinPack(el) { pinPack(el.dataset.id); },
          refreshPack(el) { refreshPack(el.dataset.id); },
          verifyPack(el) { verifyPack(el.dataset.id); },
          deletePack(el) { deletePack(el.dataset.id); },
          clearExpired() { clearExpired(); },
          exitPack() { exitPack(); },
          pbNew() { const b = { format: 'ScorePlus Playbook', version: 1, id: rid(), name: 'Playbook ' + ((TL.playbooks || []).length + 1), teamId: '', teamName: '', description: '', plays: [], createdUtc: nowIso(), updatedUtc: nowIso() }; TL.playbooks.push(b); TL.pbBookId = b.id; saveBook(b); },
          pbDeleteBook() { const b = pbBook(); if (!b) return; if (!confirm('Delete playbook "' + (b.name || '') + '"? This removes it from the desk too.')) return; api('/api/touchline/playbooks', { json: { action: 'delete', playbook: b, id: b.id } }).then(r => { if (r.playbooks) TL.playbooks = r.playbooks; TL.pbBookId = ''; TL.pbPlayId = ''; renderExtra(); toast('Playbook deleted.'); }).catch(e => toast(e.message || 'Could not delete.', true)); },
          pbImportTrigger() { const f = $('pbImport'); if (f) f.click(); },
          pbExport() { const b = pbBook(); if (!b) return; const blob = new Blob([JSON.stringify(b, null, 2)], { type: 'application/json' }); const a = document.createElement('a'); a.href = URL.createObjectURL(blob); a.download = (b.name || 'Playbook').replace(/[^\w\-]+/g, '_') + '.spbook'; a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 2000); toast('Playbook exported.'); },
          pbAddPlay() { const b = pbBook(); if (!b) return; const p = { id: rid(), name: 'New play', playType: 'Other', formation: '', offense: '', defense: '', assignmentNotes: '', assignments: {}, diagram: [], linkedPlayIds: [], linkedClipPaths: [], tags: [], createdUtc: nowIso(), updatedUtc: nowIso() }; b.plays = b.plays || []; b.plays.push(p); TL.pbPlayId = p.id; renderExtra(); },
          pbDeletePlay() { const b = pbBook(), p = pbPlay(); if (!b || !p) return; if (!confirm('Remove this play from the playbook?')) return; b.plays = (b.plays || []).filter(x => x.id !== p.id); TL.pbPlayId = b.plays.length ? b.plays[0].id : ''; drawPbCanvas(); renderExtra(); },
          pbSaveBook() { const b = pbBook(); if (!b) return; b.updatedUtc = nowIso(); saveBook(b); },
          pbTool(el) { TL.pbTool = el.dataset.tool; if ($('toolSelect')) {} renderExtra(); },
          pbClear() { const p = pbPlay(); if (!p) return; if (!confirm('Clear all diagram marks for this play?')) return; p.diagram = []; renderExtra(); },
          pbOpenLinked() { const p = pbPlay(); if (!p || !(p.linkedPlayIds || []).length) return; TL.tab = 'viewer'; renderExtra(); openPlay(p.linkedPlayIds[0]); },
          prNew() { const s = { id: rid(), name: 'Practice script ' + ((TL.scripts || []).length + 1), notes: '', segments: [], currentIndex: 0, createdUtc: nowIso(), updatedUtc: nowIso() }; TL.scripts.push(s); TL.practice.scriptId = s.id; TL.practice.index = 0; TL.practice.remaining = 0; renderExtra(); },
          prDelete() { const sc = prScript(); if (!sc) return; if (!confirm('Delete practice script "' + (sc.name || '') + '"?')) return; stopPracticeTimer(); api('/api/touchline/scripts', { json: { action: 'delete', script: sc, id: sc.id } }).then(r => { if (r.scripts) TL.scripts = r.scripts; TL.practice.scriptId = ''; renderExtra(); toast('Script deleted.'); }).catch(e => toast(e.message || 'Could not delete.', true)); },
          prAdd() { const sc = prScript(); if (!sc) { toast('Create a script first.'); return; } if (!TL.play) { toast('Open a play in the Viewer first.', true); return; } const seg = { id: rid(), name: playTitle(TL.play), playId: TL.play.id, playbookPlayId: '', clipPath: TL.play.clipPath || '', seconds: 60, notes: '' }; sc.segments = sc.segments || []; sc.segments.push(seg); renderExtra(); },
          prDeleteSeg(el) { const sc = prScript(); if (!sc) return; const i = Number(el.dataset.i); sc.segments.splice(i, 1); TL.practice.index = Math.max(0, Math.min(TL.practice.index, (sc.segments || []).length - 1)); renderExtra(); },
          prMove(el) { const sc = prScript(); if (!sc) return; const i = Number(el.dataset.i), d = Number(el.dataset.dir), j = i + d; if (j < 0 || j >= sc.segments.length) return; const x = sc.segments[i]; sc.segments[i] = sc.segments[j]; sc.segments[j] = x; if (TL.practice.index === i) TL.practice.index = j; else if (TL.practice.index === j) TL.practice.index = i; renderExtra(); },
          prEdit(el) { const sc = prScript(); if (!sc) return; const seg = sc.segments[Number(el.dataset.i)]; if (!seg) return; const name = prompt('Segment name', seg.name || ''); if (name != null) seg.name = name.trim(); const secs = prompt('Seconds', String(seg.seconds || 60)); if (secs != null) seg.seconds = Math.max(1, Math.min(7200, parseInt(secs, 10) || 60)); const notes = prompt('Notes', seg.notes || ''); if (notes != null) seg.notes = notes.trim(); renderExtra(); },
          prSave() { savePractice(); },
          prStartPause() { togglePractice(); },
          prReset() { stopPracticeTimer(); const sc = prScript(); const seg = sc && sc.segments ? sc.segments[TL.practice.index] : null; TL.practice.remaining = seg ? Number(seg.seconds || 0) : 0; TL.practice.lastSeg = seg ? seg.id : ''; renderPractice(); },
          prPrev() { practiceGo(-1); }, prNext() { practiceGo(1); },
          prOpenClip() { const sc = prScript(); const seg = sc && sc.segments ? sc.segments[TL.practice.index] : null; if (!seg || !seg.playId) { toast('This segment has no linked play.'); return; } TL.tab = 'viewer'; renderExtra(); openPlay(seg.playId); },
          createShare() { createShare(); },
          copyShare(el) { const url = location.origin + '/share/' + el.dataset.token; if (navigator.clipboard) navigator.clipboard.writeText(url).then(() => toast('Link copied.')).catch(() => toast(url)); else toast(url); },
          revokeShare(el) { revokeShare(el.dataset.token); },
          syncNow() { syncNow(); },
          refreshData() { loadData(false).then(() => toast('Desk data refreshed.')); },
          sOpen(el) { shareOpen(el.dataset.id); },
          sPrev() { const plays = (TL.shareData && TL.shareData.plays) || []; const i = plays.findIndex(p => TL.sharePlay && p.id === TL.sharePlay.id); if (i > 0) shareOpen(plays[i - 1].id); },
          sNext() { const plays = (TL.shareData && TL.shareData.plays) || []; const i = plays.findIndex(p => TL.sharePlay && p.id === TL.sharePlay.id); if (i >= 0 && i < plays.length - 1) shareOpen(plays[i + 1].id); },
          sStep(el) { shareStep(Number(el.dataset.dir)); },
          sPlay() { const v = $('shareVid'); if (!v) return; if (v.paused) v.play().catch(() => {}); else v.pause(); }
        };
        document.addEventListener('click', e => { const el = e.target.closest('[data-act]'); if (!el) return; const act = actions[el.dataset.act]; if (act) { e.preventDefault(); try { act(el); } catch (err) { console.error(err); toast(err.message || 'Action failed.', true); } } });
        document.addEventListener('input', e => { const el = e.target.closest('[data-bind]'); if (!el) return; const b = binds[el.dataset.bind]; if (b) b(el, e); });
        document.addEventListener('change', e => { const el = e.target.closest('[data-bind]'); if (!el) return; const b = binds[el.dataset.bind]; if (b) b(el, e); });
        const binds = {
          search(el) { TL.filter.search = el.value; renderLibrary(); },
          typeFilter(el) { TL.filter.type = el.value; renderLibrary(); },
          cutup(el) { TL.cutupId = el.value; renderLibrary(); },
          speed(el) { TL.speed = Number(el.value) || 1; if (videoEl) videoEl.playbackRate = TL.speed; },
          fps(el) { const old = TL.fps; TL.fps = Number(el.value) || 30; if (videoEl && old !== TL.fps) { const t = videoEl.currentTime; videoEl.pause(); TL.applyingSession = true; videoEl.currentTime = t; setTimeout(() => { TL.applyingSession = false; }, 100); } redrawOverlay(); updateFrameTag(); },
          tool(el) { TL.tool = el.value; },
          color(el) { TL.colorHex = el.value; },
          onMe(el) { TL.onMe = !!el.checked; renderNotes(); },
          follow(el) { TL.follow = !!el.checked; if (TL.follow && !TL.joined) { toast('Join the shared session to follow.'); el.checked = false; TL.follow = false; } renderSessionBits(); },
          packEstimate() { tlEstimate(); },
          pbBook(el) { TL.pbBookId = el.value; TL.pbPlayId = ''; renderExtra(); },
          pbPlay(el) { TL.pbPlayId = el.value; renderExtra(); },
          pbField(el) { const b = pbBook(); if (b) { b[el.dataset.field] = el.value; } },
          pbPlayField(el) { const p = pbPlay(); if (p) { p[el.dataset.field] = el.value; p.updatedUtc = nowIso(); } },
          pbAssignments(el) { const p = pbPlay(); if (!p) return; const map = {}; String(el.value || '').split(/\n+/).forEach(line => { const i = line.indexOf(':'); if (i > 0) { const k = line.slice(0, i).trim(), v = line.slice(i + 1).trim(); if (k) map[k] = v; } }); p.assignments = map; p.updatedUtc = nowIso(); saveBook(pbBook()); },
          pbLinkPlay(el) { const p = pbPlay(); if (!p || !el.value) return; p.linkedPlayIds = p.linkedPlayIds || []; if (!p.linkedPlayIds.includes(el.value)) p.linkedPlayIds.push(el.value); const linked = (sourcePlays() || []).find(x => x.id === el.value); if (linked && linked.clipPath) { p.linkedClipPaths = p.linkedClipPaths || []; if (!p.linkedClipPaths.includes(linked.clipPath)) p.linkedClipPaths.push(linked.clipPath); } p.updatedUtc = nowIso(); saveBook(pbBook()); },
          pbImport(el) { const file = el.files && el.files[0]; if (!file) return; const reader = new FileReader(); reader.onload = async () => { try { const book = JSON.parse(String(reader.result || '')); if (!book || !book.name || !Array.isArray(book.plays)) throw new Error('Not a ScorePlus playbook file.'); book.id = book.id || rid(); book.format = 'ScorePlus Playbook'; book.version = book.version || 1; const r = await api('/api/touchline/playbooks', { json: { action: 'save', playbook: book, author: TL.author } }); if (r.playbooks) TL.playbooks = r.playbooks; TL.pbBookId = book.id; renderExtra(); toast('Playbook imported.'); } catch (err) { toast(err.message || 'Could not import playbook.', true); } }; reader.readAsText(file); el.value = ''; },
          prScript(el) { TL.practice.scriptId = el.value; TL.practice.index = 0; TL.practice.remaining = 0; renderExtra(); },
          prField(el) { const sc = prScript(); if (sc) sc[el.dataset.field] = el.value; },
          player(el) { TL.playerName = el.value; renderPlayers(); const page = playerPageData(TL.playerName); if (page.plays.length) loadPlayerAnnotations(page.plays).then(() => { if (TL.tab === 'players') renderPlayers(); }); },
          author() {}
        };

        function syncNow(quiet) {
          if (TL.syncing) return Promise.resolve();
          TL.syncing = true;
          return (async () => {
            try {
              if (navigator.onLine !== false) { await flushOutbox(); if (!quiet) await loadData(true); }
            } finally { TL.syncing = false; }
          })();
        }
        let resizeTimer = null;
        function resetOverlaySize() { redrawOverlay(); }
        function redrawMain() { if (!videoEl) return; redrawOverlay(); updateFrameTag(); if (!TL.applyingSession && TL.joined) sendSessionUpdate(false); }
        function wireMainVideo() {
          videoEl = $('vid'); overlayEl = $('overlay'); if (!videoEl || !overlayEl) return;
          videoEl.addEventListener('loadedmetadata', () => { redrawOverlay(); updateFrameTag(); });
          videoEl.addEventListener('timeupdate', redrawMain);
          videoEl.addEventListener('seeked', redrawMain);
          videoEl.addEventListener('play', () => { updateFrameTag(); sendSessionUpdate(true); });
          videoEl.addEventListener('pause', () => { updateFrameTag(); sendSessionUpdate(true); });
          videoEl.addEventListener('error', () => { if (TL.play) { const empty = $('stageEmpty'); if (empty) { empty.style.display = 'flex'; empty.textContent = 'That clip could not be loaded. Check that the file still exists on the desk.'; } } });
          overlayEl.addEventListener('pointerdown', beginMark);
          overlayEl.addEventListener('pointermove', moveMark);
          overlayEl.addEventListener('pointerup', endMark);
          overlayEl.addEventListener('pointercancel', () => { TL.draft = null; redrawOverlay(); });
          window.addEventListener('resize', () => { clearTimeout(resizeTimer); resizeTimer = setTimeout(() => { redrawOverlay(); drawPbCanvas(); redrawShare(); }, 120); });
          setInterval(() => { if (TL.tab === 'packs' && Object.keys(TL.downloads).length) { const any = Object.values(TL.downloads).some(d => d.state === 'running'); if (any) renderPacks(); } }, 1000);
        }
        function wirePbCanvas() {
          document.addEventListener('pointerdown', e => { if (e.target && e.target.id === 'pbCanvas') pbDown(e); });
          document.addEventListener('pointermove', e => { if (TL.pbDraft) pbMove(e); });
          document.addEventListener('pointerup', e => { if (TL.pbDraft) pbUp(e); });
          document.addEventListener('pointercancel', () => { TL.pbDraft = null; drawPbCanvas(); });
        }

        async function boot() {
          const installBtn = $('installBtn');
          let deferredPrompt = null;
          window.addEventListener('beforeinstallprompt', e => { e.preventDefault(); deferredPrompt = e; if (installBtn) installBtn.hidden = false; });
          if (installBtn) installBtn.addEventListener('click', async () => { if (!deferredPrompt) return; deferredPrompt.prompt(); try { await deferredPrompt.userChoice; } catch (e) {} deferredPrompt = null; installBtn.hidden = true; });
          if ('serviceWorker' in navigator) navigator.serviceWorker.register('/touchline-sw.js', { scope: '/' }).catch(() => {});
          window.addEventListener('online', () => { setOnline(true); });
          window.addEventListener('offline', () => setOnline(false));
          document.addEventListener('visibilitychange', () => { if (!document.hidden && !TL.share && !TL.offline) loadData(true); });
          wireMainVideo(); wirePbCanvas();
          setInterval(() => { if (!TL.share && !TL.offline && document.visibilityState === 'visible' && !TL.flushing && (!TL.play || (videoEl && videoEl.paused))) loadData(true); }, 9000);
          setInterval(() => { if (!TL.offline && !TL.share) flushOutbox(); }, 25000);
          if (SHARE_MODE) {
            const seg = decodeURIComponent(location.pathname.split('/').filter(Boolean).pop() || '');
            await bootShare(seg); return;
          }
          const qm = new URLSearchParams(location.search).get('mode');
          TL.mode = qm === 'coach' ? 'coach' : 'review';
          TL.author = localStorage.getItem('tl_author') || 'Operator';
          const input = $('authorInput'); if (input) { input.value = TL.author; input.addEventListener('change', () => { TL.author = (input.value || 'Operator').trim() || 'Operator'; localStorage.setItem('tl_author', TL.author); renderNotes(); renderViewerBits(); }); }
          const typeSel = $('typeFilter'); if (typeSel) TL.filter.type = '';
          await loadInstalled();
          const cached = loadCache();
          if (cached) applyData(cached, true);
          renderAll();
          if (!cached) loadData(false); else { loadData(false); updateOutboxCount(); }
          setInterval(pollSession, 1500);
        }
        boot().catch(e => { console.error(e); try { $('stageEmpty').textContent = e.message || 'Could not start Touchline.'; } catch (x) {} });
        """;

    const string PageTemplate = """
        <!doctype html>
        <html lang="en">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
          <meta name="theme-color" content="#0b1118">
          <meta name="mobile-web-app-capable" content="yes">
          <meta name="apple-mobile-web-app-capable" content="yes">
          <meta name="apple-mobile-web-app-status-bar-style" content="black-translucent">
          <title>ScorePlus Touchline</title>
          <link rel="manifest" href="/touchline.webmanifest">
          <link rel="apple-touch-icon" href="/logo.png">
          <style>
        {{STYLE}}
          </style>
        </head>
        <body>
        {{BODY}}
          <script>
        {{SCRIPT}}
          </script>
        </body>
        </html>
        """;

    public static string Page(bool share = false)
    {
        var mode = share ? "share" : "review";
        var html = PageTemplate
            .Replace("{{STYLE}}", Style)
            .Replace("{{BODY}}", Body)
            .Replace("{{SCRIPT}}", Script
                .Replace("__SHARE__", share ? "true" : "false")
                .Replace("__INIT_MODE__", mode));
        return html;
    }
}
