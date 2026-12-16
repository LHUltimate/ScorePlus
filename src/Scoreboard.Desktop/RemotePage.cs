namespace Scoreboard.Desktop;

/// <summary>
/// The pages the remote control serves: a password sign-in, and one console that carries every
/// value the on-screen control panel has — scores, clocks, down and distance, sport values, custom
/// stats, layouts, Update Output and Live. Values are edited in the page and commit on Enter, so a
/// phone keyboard never needs a pop-up dialog.
/// </summary>
public static class RemotePage
{
    public const string ProductName = "ScorePlus";

    // Assembled by replacement rather than string interpolation: the page is mostly braces
    // (CSS and JavaScript), and an interpolated literal would have to escape every one of them.
    const string Style = """
        *{box-sizing:border-box}
        html,body{margin:0;padding:0;background:#0b0f15;color:#f4f7fb;font-family:"Segoe UI",system-ui,sans-serif}
        body{padding:10px 10px 34px;max-width:820px;margin:0 auto}
        header{display:flex;align-items:center;gap:9px;padding:6px 2px 12px}
        header .mark{height:26px;width:auto;display:block}
        header h1{font-size:12px;letter-spacing:1.6px;margin:0;font-weight:800;color:#8fa0b5}
        header .sport{font-size:11px;color:#8fa0b5;margin-left:auto;text-align:right}
        header a{color:#8fa0b5;font-size:11px;text-decoration:none;border:1px solid #263241;border-radius:6px;padding:5px 8px;white-space:nowrap}
        .card{background:#131a24;border:1px solid #1f2a37;border-radius:12px;padding:10px;margin-bottom:9px}
        .title{font-size:10px;letter-spacing:1.4px;color:#8fa0b5;font-weight:800;margin:0 0 8px;display:flex;align-items:center;gap:6px}
        .title:before{content:"";width:3px;height:11px;border-radius:2px;background:#38d7a3}
        .title .right{margin-left:auto;font-weight:700;letter-spacing:.4px;color:#5c6b7e}
        #mediaNow{max-width:68%;text-align:right;white-space:normal;overflow-wrap:anywhere;line-height:1.35}
        .score{display:grid;grid-template-columns:1fr 132px 1fr;gap:8px;align-items:stretch}
        .team{background:#101720;border:1px solid #1f2a37;border-radius:10px;padding:8px;min-width:0}
        .team .row{flex-wrap:wrap}
        .team .chip{width:16px;height:16px;border-radius:4px;border:1px solid #2b394a;flex:0 0 16px;margin-top:7px}
        .team input.name{width:100%;font-size:12px;font-weight:700;letter-spacing:.6px;text-transform:uppercase;padding:7px 6px;min-height:36px}
        .team input.num{width:100%;font-size:40px;font-weight:800;line-height:1;text-align:center;padding:2px 4px;min-height:56px;background:#0b1118;font-variant-numeric:tabular-nums}
        .team input.abbr{width:64px;font-size:11px;font-weight:700;text-transform:uppercase;padding:7px 6px;min-height:34px}
        .team input.color{flex:1 1 74px;min-width:0;font-size:11px;padding:7px 6px;min-height:34px}
        .tos{font-size:10px;color:#7d8da1;display:flex;align-items:center;gap:6px;margin-top:6px}
        .tos b{font-size:17px;color:#f4f7fb}
        .center{display:flex;flex-direction:column;align-items:center;gap:5px}
        .center input.clock{width:100%;font-size:30px;font-weight:800;text-align:center;font-variant-numeric:tabular-nums;letter-spacing:.5px;padding:4px 2px;min-height:48px}
        .center .periodrow{display:flex;align-items:center;gap:4px;width:100%}
        .center input.period{width:100%;text-align:center;font-size:12px;font-weight:700;padding:6px 2px;min-height:34px}
        .badge{font-size:9px;font-weight:800;border-radius:5px;padding:3px 6px;letter-spacing:.6px}
        .badge.ok{color:#38d7a3;background:#0d2a22}
        .badge.staged{color:#ffd166;background:#2c2410}
        button{font-family:inherit;font-size:13px;font-weight:700;color:#eef3f9;background:#1b2531;border:1px solid #2b394a;border-radius:8px;padding:9px 6px;min-height:42px;cursor:pointer;touch-action:manipulation}
        button:active{background:#26415a}
        button:disabled{opacity:.4;cursor:default}
        button.small{font-size:11px;min-height:36px;padding:7px 5px}
        input,select{font-family:inherit;color:#f4f7fb;background:#0b1118;border:1px solid #2b394a;border-radius:8px;font-size:14px;min-height:38px}
        input:focus{outline:2px solid #38d7a3;outline-offset:1px}
        .row{display:flex;gap:6px;margin-top:6px}
        .row button{flex:1 1 46px}
        .grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(160px,1fr));gap:7px}
        .value{display:grid;grid-template-columns:minmax(56px,1fr) 40px minmax(46px,62px) 40px;align-items:center;gap:4px;background:#101720;border:1px solid #1f2a37;border-radius:8px;padding:5px 6px;min-height:46px}
        .value .l{font-size:10px;letter-spacing:.4px;color:#9fb0c4;text-transform:uppercase;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
        .value input{text-align:center;font-weight:800;padding:4px 2px;min-height:38px;font-size:15px}
        /* A custom value carries a remove button as well, so it needs the full row width. On a
           phone the fixed buttons used to squeeze the name column to zero and only the number
           was visible. */
        .value.wide{grid-column:1/-1;grid-template-columns:minmax(84px,1fr) 40px minmax(46px,62px) 40px 34px}
        .value.wide .l{white-space:normal;overflow:visible;line-height:1.2}
        .value .x{font-size:14px;min-height:38px;padding:0;background:#2a1720;border-color:#5b2634;color:#ffd7df}
        .plus{background:#123c33;border-color:#1d6b56;color:#c9f7e8}
        .minus{background:#2a1720;border-color:#5b2634;color:#ffd7df}
        .flag{display:flex;align-items:center;justify-content:space-between;gap:6px;width:100%;background:#101720;border:1px solid #1f2a37;min-height:46px;padding:6px 10px}
        .flag .state{font-size:11px;font-weight:800;color:#7d8da1}
        .flag.on{border-color:#1d6b56;background:#0f2b24}
        .flag.on .state{color:#38d7a3}
        .muted{color:#5c6b7e;font-size:11px;padding:2px}
        .warn{background:#2c2410;border:1px solid #6b5620;color:#ffd166;font-size:10px;line-height:1.45;border-radius:8px;padding:7px 9px;margin:0 0 8px}
        .groupHead{grid-column:1/-1;color:#38d7a3;font-size:10px;font-weight:700;letter-spacing:.05em;padding:5px 2px 1px;border-bottom:1px solid #1d2632}
        .poss{display:grid;grid-template-columns:1fr 1fr;gap:6px}
        .poss button{min-height:44px}
        .poss button.on{background:#123c33;border-color:#14a67c;color:#c9f7e8}
        .layoutbar{display:flex;align-items:center;gap:6px}
        .layoutbar .label{flex:1 1 auto;text-align:center;font-size:12px;font-weight:700;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
        .publish{background:#0b6b50;border-color:#14a67c}
        .live-on{background:#123c33;border-color:#14a67c;color:#c9f7e8}
        .live-off{background:#2a1720;border-color:#5b2634;color:#ffd7df}
        .cueNow{font-size:17px;font-weight:800;color:#f4f7fb;padding:4px 2px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
        #cueNext{overflow:hidden;text-overflow:ellipsis;white-space:nowrap;margin-bottom:2px}
        .flash{position:fixed;left:0;right:0;bottom:0;background:#111a24;border-top:1px solid #2b394a;color:#9fb0c4;font-size:11px;padding:7px 12px;text-align:center;opacity:0;transition:opacity .2s}
        .flash.show{opacity:1}
        .statEdit{display:flex;align-items:center;gap:6px;margin-top:6px}
        .statEdit .l{flex:1 1 auto;font-size:11px;color:#9fb0c4;text-transform:uppercase;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
        .statEdit input{width:72px;text-align:center;font-weight:800}
        .statEdit button{min-width:42px}
        #lockScreen{position:fixed;inset:0;z-index:50;background:rgba(5,8,12,.94);display:flex;align-items:center;justify-content:center;padding:24px;text-align:center}
        #lockScreen .box{max-width:340px;background:#131a24;border:1px solid #5b2634;border-radius:14px;padding:22px}
        #lockScreen h2{font-size:15px;letter-spacing:1.4px;margin:0 0 8px;color:#ffd7df}
        #lockScreen p{color:#9fb0c4;font-size:12px;line-height:1.5;margin:0}
        .login{max-width:360px;margin:60px auto;padding:22px;background:#131a24;border:1px solid #1f2a37;border-radius:14px}
        .login .brand{height:54px;margin:0 auto 12px;display:block}
        .login h2{font-size:15px;letter-spacing:1.4px;margin:0 0 6px}
        .login p{color:#9fb0c4;font-size:12px;line-height:1.5;margin:0 0 14px}
        .login input{width:100%;padding:12px;font-size:15px}
        .login button{width:100%;margin-top:10px;background:#0b6b50;border-color:#14a67c;min-height:44px}
        .tos{flex-wrap:wrap}
        /* On a phone the three columns cannot share 390px without the clock buttons clipping, so
           the teams stack with the clock between them and each one gets the full width. */
        @media (max-width:640px){
          .score{grid-template-columns:1fr}
          .team input.num{font-size:38px;min-height:52px}
          .center input.clock{font-size:28px}
          .score .team:first-child{order:1}
          .score .center{order:2}
          .score .team:last-child{order:3}
          /* The value rows put their name first; two narrow columns squeezed that name to zero
             and left only the number visible. */
          #controls, #footballValues, #stats { grid-template-columns:1fr; }
        }
        /* A chosen down-line override and any other latched button reads as on, like a flag. */
        button.on{background:#123c33;border-color:#14a67c;color:#c9f7e8}
        .keys{display:flex;flex-direction:column;gap:5px}
        .keyRow{display:flex;align-items:center;gap:8px;font-size:11px;color:#9fb0c4;line-height:1.3}
        .keyRow kbd{font-family:inherit;font-weight:800;color:#c9f7e8;background:#0f2b24;border:1px solid #1d6b56;border-radius:5px;padding:3px 6px;min-width:30px;text-align:center;white-space:nowrap}
        """;

    const string Script = """
        const $ = id => document.getElementById(id);
        let signature = "";
        let statsSignature = "";
        let live = true;
        let clock = "0:00";
        let timeoutClock = "0:00";
        let penaltySide = "home";

        function flash(message) {
          const box = $('flash');
          if (!box) return;
          box.textContent = message;
          box.classList.add('show');
          clearTimeout(flash.timer);
          flash.timer = setTimeout(() => box.classList.remove('show'), 1600);
        }

        function post(body) {
          return fetch('/api/action', {
            method: 'POST',
            headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
            body: new URLSearchParams(body)
          }).then(r => {
            if (r.status === 401) { location = '/'; return null; }
            if (r.status === 423) { poll(); return null; }
            return r.json();
          }).then(result => {
            if (!result) return;
            if (result.ok === false && result.message) flash(result.message);
            return poll();
          }).catch(() => flash('Lost the console — check the app is running.'));
        }

        function act(id, extra) {
          const body = Object.assign({ a: id }, extra || {});
          return post(body);
        }

        // M:SS or plain seconds, so the operator can type either one anywhere.
        function toSeconds(text) {
          const clean = String(text || '').trim();
          if (clean.indexOf(':') >= 0) {
            const parts = clean.split(':');
            return Math.max(0, (parseInt(parts[0], 10) || 0) * 60 + (parseInt(parts[1], 10) || 0));
          }
          return Math.max(0, parseInt(clean, 10) || 0);
        }

        function commit(field) {
          const action = field.dataset.set;
          if (!action) return;
          const extra = Object.assign({}, field.dataset);
          delete extra.set;
          const raw = field.value;
          extra.value = field.dataset.kind === 'clock' ? String(toSeconds(raw)) : String(raw).trim();
          field.value = raw.trim();
          post(Object.assign({ a: action }, extra));
        }

        // The phone console's keyboard runs the operator's own keybinds. The list comes from the
        // app, so a gesture edited in Preferences reaches the phone without reopening the page.
        let keybinds = [];
        function loadKeybinds() {
          fetch('/api/keybinds', { cache: 'no-store', credentials: 'same-origin' })
            .then(r => r.ok ? r.json() : [])
            .then(list => { keybinds = Array.isArray(list) ? list : []; renderKeybinds(); })
            .catch(() => { });
        }

        function renderKeybinds() {
          const card = $('keysCard'), host = $('keysList');
          if (!card || !host) return;
          host.innerHTML = '';
          keybinds.forEach(bind => {
            const row = document.createElement('div');
            row.className = 'keyRow';
            const key = document.createElement('kbd');
            key.textContent = bind.gesture;
            const label = document.createElement('span');
            label.textContent = bind.label || bind.action;
            row.append(key, label);
            host.append(row);
          });
          card.style.display = keybinds.length ? '' : 'none';
        }

        // Turns a browser key event into the same text Keybinds uses: Ctrl+Shift+K, Space, F5.
        function gestureFor(event) {
          const parts = [];
          if (event.ctrlKey) parts.push('Ctrl');
          if (event.altKey) parts.push('Alt');
          if (event.shiftKey) parts.push('Shift');
          if (event.metaKey) parts.push('Win');
          let key = event.key;
          if (key === ' ') key = 'Space';
          else if (key === 'Escape') key = 'Esc';
          else if (key === 'Backspace') key = 'Backspace';
          else if (key === 'Enter') key = 'Enter';
          else if (key.startsWith('Arrow')) key = key.slice(5);
          else if (key.length === 1) key = key.toUpperCase();
          parts.push(key);
          return parts.join('+');
        }

        document.addEventListener('keydown', event => {
          if (event.defaultPrevented || !keybinds.length) return;
          const target = event.target;
          if (target && (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA'
              || target.tagName === 'SELECT' || target.isContentEditable)) return;
          const gesture = gestureFor(event);
          const match = keybinds.find(bind => String(bind.gesture || '').toLowerCase() === gesture.toLowerCase());
          if (!match) return;
          event.preventDefault();
          act(match.action);
          flash((match.label || match.action) + ' · ' + match.gesture);
        });

        document.addEventListener('keydown', event => {
          if (event.key !== 'Enter') return;
          const field = event.target;
          if (field && field.id === 'statName') {
            event.preventDefault();
            const add = document.querySelector('[data-act="stat.add"]');
            if (add) add.click();
            return;
          }
          if (!field || !field.dataset || !field.dataset.set) return;
          event.preventDefault();
          commit(field);
          field.blur();
        });

        document.addEventListener('focusout', event => {
          const field = event.target;
          if (!field || !field.dataset || !field.dataset.set) return;
          if (field.value !== field.dataset.was) commit(field);
        });

        document.addEventListener('focusin', event => {
          const field = event.target;
          if (field && field.dataset && field.dataset.set) field.dataset.was = field.value;
        });

        document.addEventListener('click', event => {
          const button = event.target.closest('[data-act]');
          if (!button) return;
          const action = button.dataset.act;
          if (action === 'stat.add') {
            const name = ($('statName').value || '').trim();
            if (!name) { flash('Type a name for the new stat first.'); return; }
            $('statName').value = '';
            return act('stat.add', { value: name });
          }
          if (action === 'live.toggle') return act(live ? 'live.off' : 'live.on');
          if (action.startsWith('stat.plus.')) return act('stat.adjust', { id: action.slice(10), value: 1 });
          if (action.startsWith('stat.minus.')) return act('stat.adjust', { id: action.slice(11), value: -1 });
          if (action.startsWith('stat.remove.')) return act('stat.remove', { id: action.slice(12) });
          if (action === 'layout.next' || action === 'layout.prev') {
            const select = $('displaySelect');
            return act(action, { display: select ? select.value : '' });
          }
          return act(action);
        });

        document.addEventListener('change', event => {
          if (event.target && event.target.id === 'displaySelect') {
            act('display.select', { display: event.target.value });
          }
        });

        function valueRow(control, prefix, setAction, extra) {
          const wrap = document.createElement('div');
          wrap.className = 'value';
          const label = document.createElement('span');
          label.className = 'l';
          label.textContent = control.label;
          label.title = control.label;
          const minus = document.createElement('button');
          minus.className = 'minus';
          minus.textContent = '−';
          minus.dataset.act = prefix + '.minus';
          const input = document.createElement('input');
          input.inputMode = 'numeric';
          input.value = control.display;
          input.dataset.stat = control.id;
          input.dataset.set = setAction || 'sport.set';
          if (!setAction) input.dataset.control = control.id;
          Object.keys(extra || {}).forEach(key => { input.dataset[key] = extra[key]; });
          const plus = document.createElement('button');
          plus.className = 'plus';
          plus.textContent = '+';
          plus.dataset.act = prefix + '.plus';
          wrap.append(label, minus, input, plus);
          return wrap;
        }

        function flagRow(control, prefix) {
          const button = document.createElement('button');
          button.className = 'flag';
          button.dataset.act = prefix + '.toggle';
          const name = document.createElement('span');
          name.textContent = control.label;
          const state = document.createElement('span');
          state.className = 'state';
          state.textContent = control.display || 'OFF';
          button.append(name, state);
          button.dataset.flag = control.id;
          return button;
        }

        function renderDownModes(state) {
          const modes = document.querySelectorAll('#downModes [data-mode]');
          for (let index = 0; index < modes.length; index++) {
            modes[index].classList.toggle('on', modes[index].dataset.mode === state.downMode);
          }
        }

        function renderControls(state) {
          const controls = state.controls || [];
          const key = state.sportId + '|' + controls.map(c => c.id + c.label + c.flag + c.min + c.max).join(',');
          if (key !== signature) {
            signature = key;
            const host = $('controls');
            host.innerHTML = '';
            controls.forEach(control => {
              host.append(control.flag ? flagRow(control, 'sport.' + control.id) : valueRow(control, 'sport.' + control.id));
            });
            // An empty card says nothing: the sport simply has no extra values to offer.
            const football = $('footballValues');
            football.innerHTML = '';
            const down = valueRow({ id: 'down', label: 'Down', display: String(state.down) }, 'football.down', 'football.down.set');
            const toGo = valueRow({ id: 'togo', label: 'To go', display: String(state.toGo) }, 'football.distance', 'football.distance.set');
            const ball = valueRow({ id: 'ball', label: 'Ball on', display: String(state.ballOn) }, 'football.ball', 'football.ball.set');
            football.append(down, toGo, ball);
          }
          controls.forEach(control => {
            if (control.flag) {
              const button = document.querySelector('[data-flag="' + control.id + '"]');
              if (!button) return;
              button.classList.toggle('on', control.value !== 0);
              button.querySelector('.state').textContent = control.display || 'OFF';
            } else {
              const box = document.querySelector('[data-stat="' + control.id + '"]');
              if (box && document.activeElement !== box) box.value = control.display;
            }
          });
          // A sport with no extra values gets no empty SPORT VALUES card on the phone.
          const sportValues = $('sportValuesCard');
          if (sportValues) sportValues.style.display = controls.length ? '' : 'none';
          ['down', 'togo', 'ball'].forEach((id, index) => {
            const box = $('footballValues').querySelectorAll('.value input')[index];
            if (!box || document.activeElement === box) return;
            box.value = String(id === 'down' ? state.down : id === 'togo' ? state.toGo : state.ballOn);
          });
          $('footballCard').style.display = state.football ? '' : 'none';
        }

        function renderScoreButtons(state) {
          ['away', 'home'].forEach(side => {
            const host = $(side + 'ScoreButtons');
            const key = side + state.scoring.join(',');
            if (host.dataset.key === key) return;
            host.dataset.key = key;
            host.innerHTML = '';
            state.scoring.forEach(amount => {
              const plus = document.createElement('button');
              plus.className = 'plus small';
              plus.textContent = '+' + amount;
              plus.dataset.act = side + '.score.plus' + amount;
              host.append(plus);
            });
            state.scoring.forEach(amount => {
              const minus = document.createElement('button');
              minus.className = 'minus small';
              minus.textContent = '−' + amount;
              minus.dataset.act = side + '.score.minus' + amount;
              host.append(minus);
            });
          });
        }

        function renderDisplays(state) {
          const select = $('displaySelect');
          if (!select) return;
          const displays = state.displays || [];
          const key = displays.map(d => d.id + '|' + d.name).join(',');
          if (select.dataset.key !== key) {
            select.innerHTML = '';
            displays.forEach(display => {
              const option = document.createElement('option');
              option.value = display.id;
              option.textContent = display.name || 'Display';
              select.append(option);
            });
            select.dataset.key = key;
          }
          if (document.activeElement !== select) select.value = state.displayId || '';
          const chosen = displays.find(d => d.id === state.displayId);
          $('layout').textContent = chosen ? chosen.layout : state.layout;
        }

        function renderStats(state) {
          const stats = state.stats || [];
          const key = stats.map(s => s.id + s.name).join(',');
          if (key !== statsSignature) {
            statsSignature = key;
            const host = $('stats');
            host.innerHTML = '';
            stats.forEach(stat => {
              const label = stat.name || stat.label || 'Custom value';
              const row = valueRow({ id: stat.id, label: label, display: stat.display }, 'stat', 'stat.set');
              row.classList.add('wide');
              const box = row.querySelector('input');
              box.dataset.id = stat.id;
              box.title = label;
              row.title = label;
              // The steppers must name the stat they belong to: a bare "stat.plus" reached the
              // console as an unknown action, so the + and − beside a stat did nothing at all.
              const steppers = row.querySelectorAll('button');
              steppers[0].dataset.act = 'stat.minus.' + stat.id;
              steppers[1].dataset.act = 'stat.plus.' + stat.id;
              const remove = document.createElement('button');
              remove.className = 'x';
              remove.textContent = '×';
              remove.title = 'Remove ' + stat.name;
              remove.dataset.act = 'stat.remove.' + stat.id;
              row.append(remove);
              host.append(row);
            });
            // Nothing to say when the list is empty: the field below is the way to add one.
          }
          stats.forEach(stat => {
            const box = document.querySelector('[data-stat="' + stat.id + '"]');
            if (box && document.activeElement !== box) box.value = stat.display;
          });
        }

        function setField(id, value) {
          const field = $(id);
          if (!field || document.activeElement === field) return;
          field.value = value;
        }

        // The flag card: raise or clear a penalty and say what it was for and who it was on.
        // Choosing a type or a side leaves the flag itself alone, so a correction never blinks it off.
        function penalty(body) {
          return fetch('/api/penalty/action', {
            method: 'POST',
            headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
            body: new URLSearchParams(body)
          }).then(() => poll());
        }

        function renderPenalty(state) {
          const card = $('penaltyCard');
          if (card) card.style.display = (state.penaltyTypes || []).length ? '' : 'none';
          if (!state.penalty) return;
          penaltySide = state.penalty.home ? 'home' : 'away';
          const flag = $('penaltyFlag');
          flag.textContent = state.penalty.active ? 'Flag: ' + state.penalty.type : 'Flag down';
          flag.classList.toggle('plus', !!state.penalty.active);
          $('penaltyHome').classList.toggle('plus', penaltySide === 'home');
          $('penaltyAway').classList.toggle('plus', penaltySide === 'away');
          const select = $('penaltyType');
          const key = (state.penaltyTypes || []).join('|');
          if (select.dataset.keys !== key) {
            select.innerHTML = '';
            (state.penaltyTypes || []).forEach(type => {
              const option = document.createElement('option');
              option.value = type;
              option.textContent = type;
              select.append(option);
            });
            select.dataset.keys = key;
          }
          if (document.activeElement !== select) select.value = state.penalty.type;
        }

        $('penaltyFlag').onclick = () => penalty({ a: 'flag', type: $('penaltyType').value, side: penaltySide });
        $('penaltyHome').onclick = () => { penaltySide = 'home'; penalty({ a: 'team', type: $('penaltyType').value, side: 'home' }); };
        $('penaltyAway').onclick = () => { penaltySide = 'away'; penalty({ a: 'team', type: $('penaltyType').value, side: 'away' }); };
        $('penaltyType').onchange = () => penalty({ a: 'type', type: $('penaltyType').value, side: penaltySide });

        function render(state) {
          $('sport').textContent = state.sportName;
          setField('awayName', state.away.name);
          setField('homeName', state.home.name);
          setField('awayScore', String(state.away.score));
          setField('homeScore', String(state.home.score));
          setField('awayAbbr', state.away.abbr);
          setField('homeAbbr', state.home.abbr);
          setField('awayColor', state.away.color);
          setField('homeColor', state.home.color);
          $('awayChip').style.background = state.away.color;
          $('homeChip').style.background = state.home.color;
          $('awayTimeouts').textContent = state.away.timeouts;
          $('homeTimeouts').textContent = state.home.timeouts;
          clock = state.clock;
          setField('clock', state.clock);
          setField('period', String(state.period));
          $('periodsTotal').textContent = state.periodLabel + ' · ' + state.periods + ' in the game';
          $('clockToggle').textContent = state.clockRunning ? 'Stop' : 'Start';
          $('clockToggle').classList.toggle('plus', !state.clockRunning);
          timeoutClock = state.timeoutClock;
          setField('timeoutClock', state.timeoutClock);
          $('timeoutClockToggle').textContent = state.timeoutRunning ? 'Stop' : 'Start';
          setField('playClock', String(state.playClock));
          $('playClockToggle').textContent = state.playRunning ? 'Stop' : 'Start';
          $('playCard').style.display = state.football ? '' : 'none';
          setField('shotClock', String(state.shotClock));
          $('shotClockToggle').textContent = state.shotRunning ? 'Stop' : 'Start';
          $('shotCard').style.display = state.hasShotClock ? '' : 'none';
          $('possAway').classList.toggle('on', state.possession === 'away');
          $('possHome').classList.toggle('on', state.possession === 'home');
          $('ballSide').textContent = state.ballHome ? 'HOME ▶' : '◀ VISITORS';
          $('ballSide').dataset.act = 'football.ball.side';
          renderDisplays(state);
          const badge = $('liveBadge');
          badge.textContent = state.staged ? 'NOT ON AIR' : 'LIVE';
          badge.className = 'badge ' + (state.staged ? 'staged' : 'ok');
          live = state.live;
          const liveButton = $('liveButton');
          liveButton.textContent = live ? 'Live: ON' : 'Live: OFF';
          liveButton.className = live ? 'live-on' : 'live-off';
          renderScoreButtons(state);
          renderControls(state);
          renderDownModes(state);
          renderStats(state);
          renderPenalty(state);
          renderCue(state);
          var lock = $('lockScreen');
          if (lock) lock.hidden = !state.locked;
        }

        function renderCue(state) {
          const cue = state.cue || {};
          const card = $('cueCard');
          if (!card) return;
          card.style.display = cue.count ? '' : 'none';
          if (!cue.count) return;
          $('cueName').textContent = (cue.index + 1) + ' · ' + (cue.name || 'Cue');
          $('cueCount').textContent = (cue.index + 1) + ' / ' + cue.count;
          $('cueNext').textContent = cue.next ? 'NEXT · ' + cue.next : (cue.armed ? 'END OF LIST' : 'DISARMED');
          const arm = document.querySelector('[data-act="cue.arm"]');
          if (arm) arm.textContent = cue.armed ? 'ARMED' : 'DISARMED';
        }

        async function poll() {
          try {
            const response = await fetch('/api/state', { cache: 'no-store' });
            if (response.status === 401) { location = '/'; return; }
            render(await response.json());
          } catch (_) { /* the next poll picks the console back up */ }
        }

        // ---------- Stage 2: annotated frame and annotated clip on the remote page ----------
        var annotationClipState = null;
        var annotationClipKey = '';
        var annotationClipVideoKey = '';
        var annotationClipRaf = 0;

        function annotationShow(show) {
          var card = $('annotationCard');
          if (card) card.style.display = show ? '' : 'none';
        }

        function annotationColor(value, fallback) {
          var c = String(value || fallback || '#FFFFD400').trim();
          if (/^#[0-9a-fA-F]{8}$/.test(c)) {
            var a = parseInt(c.slice(1, 3), 16) / 255;
            var r = parseInt(c.slice(3, 5), 16), g = parseInt(c.slice(5, 7), 16), b = parseInt(c.slice(7, 9), 16);
            return 'rgba(' + r + ',' + g + ',' + b + ',' + a.toFixed(3) + ')';
          }
          return c;
        }

        function annotationPoint(point, w, h) {
          var x = Math.max(0, Math.min(1, Number(point && point.x) || 0));
          var y = Math.max(0, Math.min(1, Number(point && point.y) || 0));
          return [x * w, y * h];
        }

        function annotationArrow(ctx, from, to, size) {
          var dx = to[0] - from[0], dy = to[1] - from[1], len = Math.hypot(dx, dy);
          if (len < 1) return;
          var ux = dx / len, uy = dy / len, head = Math.min(size * 4.5, len * 0.65);
          if (head < 4) head = 4;
          var bx = to[0] - ux * head, by = to[1] - uy * head, half = head * 0.42;
          ctx.beginPath(); ctx.moveTo(bx - uy * half, by + ux * half); ctx.lineTo(to[0], to[1]); ctx.lineTo(bx + uy * half, by - ux * half); ctx.stroke();
        }

        function annotationDrawMarks(canvas, marks, w, h) {
          if (!canvas || w <= 0 || h <= 0) return;
          var dpr = window.devicePixelRatio || 1;
          var cw = Math.max(1, Math.round(w * dpr)), ch = Math.max(1, Math.round(h * dpr));
          if (canvas.width !== cw || canvas.height !== ch) { canvas.width = cw; canvas.height = ch; }
          var ctx = canvas.getContext('2d');
          ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
          ctx.clearRect(0, 0, w, h);
          (marks || []).forEach(function (mark) { annotationDrawMark(ctx, mark, w, h); });
        }

        function annotationDrawMark(ctx, mark, w, h) {
          var pts = (mark.points || []).map(function (p) { return annotationPoint(p, w, h); });
          if (!pts.length) return;
          var tool = String(mark.tool || 'Pen').toLowerCase();
          var width = Math.max(1, (Number(mark.width) || 3) * Math.max(w / 1280, 0.5));
          var color = annotationColor(mark.color);
          ctx.save();
          ctx.lineJoin = 'round'; ctx.lineCap = 'round';
          ctx.strokeStyle = color; ctx.fillStyle = color; ctx.lineWidth = width;
          function poly(close) {
            ctx.beginPath();
            pts.forEach(function (p, i) { if (i === 0) ctx.moveTo(p[0], p[1]); else ctx.lineTo(p[0], p[1]); });
            if (close) ctx.closePath();
          }
          function bounds() {
            var xs = pts.map(function (p) { return p[0]; });
            var ys = pts.map(function (p) { return p[1]; });
            return { x0: Math.min.apply(null, xs), x1: Math.max.apply(null, xs), y0: Math.min.apply(null, ys), y1: Math.max.apply(null, ys) };
          }
          if (tool === 'highlighter') { ctx.globalAlpha = 0.45; ctx.lineWidth = Math.max(8, width * 5); }
          if (tool === 'pen' || tool === 'highlighter' || tool === 'line') {
            poly(false); ctx.stroke();
          } else if (tool === 'arrow') {
            poly(false); ctx.stroke(); if (pts.length >= 2) annotationArrow(ctx, pts[pts.length - 2], pts[pts.length - 1], width);
          } else if (tool === 'doublearrow') {
            poly(false); ctx.stroke();
            if (pts.length >= 2) { annotationArrow(ctx, pts[1], pts[0], width); annotationArrow(ctx, pts[pts.length - 2], pts[pts.length - 1], width); }
          } else if (tool === 'rectangle') {
            var r = bounds(); ctx.strokeRect(r.x0, r.y0, r.x1 - r.x0, r.y1 - r.y0);
          } else if (tool === 'diamond') {
            var ds = bounds(), mx = (ds.x0 + ds.x1) / 2, my = (ds.y0 + ds.y1) / 2;
            ctx.beginPath(); ctx.moveTo(mx, ds.y0); ctx.lineTo(ds.x1, my); ctx.lineTo(mx, ds.y1); ctx.lineTo(ds.x0, my); ctx.closePath(); ctx.stroke();
          } else if (tool === 'ellipse') {
            var es = bounds();
            ctx.beginPath(); ctx.ellipse((es.x0 + es.x1) / 2, (es.y0 + es.y1) / 2, Math.max(1, (es.x1 - es.x0) / 2), Math.max(1, (es.y1 - es.y0) / 2), 0, 0, Math.PI * 2); ctx.stroke();
          } else if (tool === 'wedge') {
            if (pts.length >= 2) {
              var dx = pts[1][0] - pts[0][0], dy = pts[1][1] - pts[0][1], len = Math.hypot(dx, dy);
              if (len >= 1) {
                var ux = dx / len, uy = dy / len, half = len * 0.45;
                ctx.globalAlpha = 0.3;
                ctx.beginPath(); ctx.moveTo(pts[0][0], pts[0][1]); ctx.lineTo(pts[1][0] - uy * half, pts[1][1] + ux * half); ctx.lineTo(pts[1][0] + uy * half, pts[1][1] - ux * half); ctx.closePath(); ctx.fill();
                ctx.globalAlpha = 1; ctx.stroke();
              }
            }
          } else if (tool === 'spot' || tool === 'magnifier') {
            if (pts.length >= 2) {
              var sdx = pts[1][0] - pts[0][0], sdy = pts[1][1] - pts[0][1], sr = Math.max(8, Math.hypot(sdx, sdy));
              ctx.beginPath(); ctx.ellipse(pts[0][0], pts[0][1], sr, sr, 0, 0, Math.PI * 2);
              ctx.globalAlpha = tool === 'spot' ? 0.22 : 0.08; ctx.fill(); ctx.globalAlpha = 1; ctx.stroke();
              if (tool === 'magnifier') { ctx.beginPath(); ctx.ellipse(pts[0][0], pts[0][1], sr * 0.65, sr * 0.65, 0, 0, Math.PI * 2); ctx.stroke(); }
            }
          } else if (tool === 'spotlight') {
            if (pts.length >= 2) {
              var ldx = pts[1][0] - pts[0][0], ldy = pts[1][1] - pts[0][1], lr = Math.max(8, Math.hypot(ldx, ldy));
              ctx.save(); ctx.fillStyle = 'rgba(0,0,0,0.55)';
              ctx.beginPath(); ctx.rect(0, 0, w, h); ctx.ellipse(pts[0][0], pts[0][1], lr, lr, 0, 0, Math.PI * 2, true); ctx.fill('evenodd'); ctx.restore();
              ctx.beginPath(); ctx.ellipse(pts[0][0], pts[0][1], lr, lr, 0, 0, Math.PI * 2); ctx.stroke();
            }
          } else if (tool === 'label') {
            var text = String(mark.text || '');
            if (text) {
              if (pts.length >= 2) { ctx.beginPath(); ctx.moveTo(pts[0][0], pts[0][1]); ctx.lineTo(pts[pts.length - 1][0], pts[pts.length - 1][1]); ctx.stroke(); }
              var fs = Math.max(13, width * 7);
              ctx.font = '700 ' + fs + 'px "Segoe UI",Arial,sans-serif'; ctx.textBaseline = 'bottom';
              var tx = pts[0][0], ty = Math.max(fs + 4, pts[0][1] - 6);
              var tw = ctx.measureText(text).width;
              ctx.fillStyle = 'rgba(0,0,0,0.72)'; ctx.fillRect(tx, ty - fs - 4, tw + 12, fs + 8);
              ctx.strokeRect(tx, ty - fs - 4, tw + 12, fs + 8); ctx.fillStyle = color; ctx.fillText(text, tx + 6, ty);
            }
          } else if (tool === 'arc') {
            if (pts.length >= 3) {
              var a = pts[0], b = pts[Math.floor(pts.length / 2)], c = pts[pts.length - 1];
              ctx.beginPath(); ctx.moveTo(a[0], a[1]); ctx.quadraticCurveTo(b[0], b[1], c[0], c[1]); ctx.stroke();
            } else { poly(false); ctx.stroke(); }
          } else if (tool === 'number') {
            var n = Number(mark.number) || 1, nr = Math.max(12, width * 4.5);
            ctx.beginPath(); ctx.arc(pts[0][0], pts[0][1], nr, 0, Math.PI * 2); ctx.fill();
            ctx.fillStyle = '#000'; ctx.font = '700 ' + Math.round(nr * 1.2) + 'px Arial'; ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
            ctx.fillText(String(n), pts[0][0], pts[0][1] + 1); ctx.textAlign = 'left';
          } else if (tool === 'hash') {
            var hx = pts[0][0], hy = pts[0][1], hr = Math.max(12, width * 4.5);
            ctx.beginPath();
            ctx.moveTo(hx - hr, hy - hr * 0.5); ctx.lineTo(hx - hr, hy + hr * 0.5);
            ctx.moveTo(hx + hr, hy - hr * 0.5); ctx.lineTo(hx + hr, hy + hr * 0.5);
            ctx.moveTo(hx - hr * 0.8, hy - hr * 0.15); ctx.lineTo(hx + hr * 0.8, hy - hr * 0.15);
            ctx.moveTo(hx - hr * 0.8, hy + hr * 0.15); ctx.lineTo(hx + hr * 0.8, hy + hr * 0.15);
            ctx.stroke();
          } else if (tool === 'lineofscrimmage' || tool === 'linetogain') {
            poly(false); ctx.stroke();
            if (pts.length >= 2) {
              var fmx = (pts[0][0] + pts[1][0]) / 2, fmy = (pts[0][1] + pts[1][1]) / 2;
              var fl = tool === 'lineofscrimmage' ? 'LOS' : 'LTG';
              ctx.font = '700 14px Arial'; var fw = ctx.measureText(fl).width + 8;
              ctx.fillStyle = 'rgba(0,0,0,0.75)'; ctx.fillRect(fmx - fw / 2, fmy - 20, fw, 20);
              ctx.fillStyle = color; ctx.fillText(fl, fmx - fw / 2 + 4, fmy - 5);
            }
          } else {
            poly(false); ctx.stroke();
          }
          if (mark.arrowEnd && tool !== 'arrow' && tool !== 'doublearrow' && pts.length >= 2)
            annotationArrow(ctx, pts[pts.length - 2], pts[pts.length - 1], width);
          ctx.restore();
        }

        function annotationClipMarks(data, frame) {
          if (!data) return [];
          var marks = [];
          (data.sets || []).forEach(function (set) {
            (set.marks || []).forEach(function (mark) {
              if (mark.frame !== frame) return;
              if (!set.sharedAcrossAngles && set.cameraIndex >= 0 && mark.cameraIndex >= 0 && mark.cameraIndex !== set.cameraIndex) return;
              marks.push(mark);
            });
          });
          return marks;
        }

        function annotationDrawClipFrame() {
          var video = $('annotationClipVideo'), canvas = $('annotationClipCanvas');
          if (!video || !canvas || !annotationClipState || !annotationClipState.clip) return;
          var clip = annotationClipState.clip;
          var fps = Number(clip.frameRate) > 0 ? Number(clip.frameRate) : 60;
          var frame = Math.round((Number(clip.startFrame) || 0) + (Number(video.currentTime) || 0) * fps);
          var marks = annotationClipMarks(annotationClipState, frame);
          annotationDrawMarks(canvas, marks, video.clientWidth, video.clientHeight);
          var status = $('annotationClipStatus');
          if (status) status.textContent = 'frame ' + frame + ' · ' + marks.length + ' mark' + (marks.length === 1 ? '' : 's') + (video.paused ? ' · paused' : ' · playing');
          var toggle = $('annotationClipToggle');
          if (toggle) toggle.textContent = video.paused ? 'Play annotated clip' : 'Pause annotated clip';
        }

        function annotationClipLoop() {
          annotationClipRaf = 0;
          annotationDrawClipFrame();
          var video = $('annotationClipVideo');
          if (video && !video.paused && !video.ended) annotationClipRaf = requestAnimationFrame(annotationClipLoop);
        }

        function annotationLoadClip(version, clip) {
          var key = String(clip.name || '') + '|' + clip.startFrame + '|' + clip.endFrame + '|' + clip.frameRate;
          if (annotationClipKey === key && annotationClipState) return;
          annotationClipKey = key;
          fetch('/api/annotations/clip', { cache: 'no-store', credentials: 'same-origin' })
            .then(function (r) { return r.ok ? r.json() : null; })
            .then(function (data) {
              annotationClipState = data && data.active ? data : null;
              var video = $('annotationClipVideo');
              if (!video) return;
              var videoKey = String(clip.name || '') + '|' + String(clip.startFrame || 0);
              if (annotationClipVideoKey !== videoKey) {
                annotationClipVideoKey = videoKey;
                video.src = '/api/annotations/video?v=' + encodeURIComponent(String(version || Date.now()));
              }
              annotationDrawClipFrame();
            }).catch(function () {});
        }

        function annotationRenderPresenters(data) {
          var host = $('annotationPresenters');
          if (!host) return;
          host.innerHTML = '';
          var list = (data && data.presenters) || [];
          if (!list.length && data && data.presenterName) list = [{ name: data.presenterName, color: data.presenterColor }];
          list.forEach(function (p) {
            var chip = document.createElement('span');
            chip.style.display = 'inline-flex'; chip.style.alignItems = 'center'; chip.style.gap = '5px'; chip.style.marginRight = '10px';
            var dot = document.createElement('span'); dot.style.width = '10px'; dot.style.height = '10px'; dot.style.borderRadius = '50%'; dot.style.background = annotationColor(p.color, '#FFFFD400');
            chip.appendChild(dot); chip.appendChild(document.createTextNode(p.name || 'Presenter'));
            host.appendChild(chip);
          });
        }

        async function annotationPoll() {
          try {
            var response = await fetch('/api/annotations/current', { cache: 'no-store', credentials: 'same-origin' });
            if (!response.ok) { annotationShow(false); return; }
            var data = await response.json();
            if (!data || !data.active) { annotationShow(false); return; }
            annotationShow(true);
            var marks = data.marks || [];
            var meta = [];
            if (data.cameraLabel) meta.push(data.cameraLabel);
            meta.push('frame ' + data.frame);
            if (data.setName) meta.push('set ' + data.setName);
            if (data.presenterName) meta.push('presenter ' + data.presenterName);
            $('annotationMeta').textContent = meta.join(' · ');
            $('annotationBadge').textContent = marks.length + ' mark' + (marks.length === 1 ? '' : 's');
            annotationRenderPresenters(data);
            var stage = $('annotationStage'), img = $('annotationFrame'), empty = $('annotationEmpty');
            if (marks.length) {
              stage.style.display = 'block'; empty.style.display = 'none';
              var key = String(data.version) + '-' + data.frame;
              if (img.dataset.key !== key) {
                img.dataset.key = key;
                if (data.hasFrame) img.src = '/api/annotations/frame?v=' + encodeURIComponent(data.version) + '&f=' + data.frame;
                else if (data.cameraIndex >= 0) img.src = '/api/camera-wall/frame?mode=replay&camera=' + data.cameraIndex + '&replay=1&v=' + encodeURIComponent(key);
              }
              var draw = function () { annotationDrawMarks($('annotationCanvas'), marks, img.clientWidth, img.clientHeight); };
              img.onload = draw; draw();
            } else {
              stage.style.display = 'none'; empty.style.display = 'block';
              empty.textContent = 'Frame ' + data.frame + ' has no marks.';
            }
            var clipWrap = $('annotationClipWrap');
            if (data.clip && data.clip.hasVideo) {
              clipWrap.style.display = 'block';
              $('annotationClipName').textContent = data.clip.name + (data.clip.hasVideo ? '' : ' · video missing');
              annotationLoadClip(data.version, data.clip);
            } else {
              clipWrap.style.display = 'none';
            }
          } catch (_) { /* the next poll picks the annotation back up */ }
        }

        (function AnnotationControls() {
          var video = $('annotationClipVideo');
          if (!video) return;
          $('annotationClipToggle').onclick = function () {
            if (video.paused) { video.play().catch(function () {}); } else { video.pause(); }
          };
          $('annotationClipRestart').onclick = function () {
            video.currentTime = 0; annotationDrawClipFrame();
            video.play().catch(function () {});
          };
          video.addEventListener('loadedmetadata', annotationDrawClipFrame);
          video.addEventListener('timeupdate', annotationDrawClipFrame);
          video.addEventListener('seeked', annotationDrawClipFrame);
          video.addEventListener('play', function () { if (!annotationClipRaf) annotationClipRaf = requestAnimationFrame(annotationClipLoop); });
          video.addEventListener('pause', annotationDrawClipFrame);
          window.addEventListener('resize', annotationDrawClipFrame);
        })();

        // ---------- Stage 3: play log on the remote page ----------
        var playsCache = [];
        var editingPlayId = '';

        function playField(id) { return $(id); }

        function playSet(id, value) {
          var field = playField(id);
          if (!field) return;
          if (field.type === 'checkbox') field.checked = !!value;
          else field.value = value === undefined || value === null ? '' : String(value);
        }

        function collectPlayForm() {
          var tags = String(playField('playTags').value || '').split(',')
            .map(function (tag) { return tag.trim(); }).filter(function (tag) { return tag.length > 0; });
          return {
            playType: playField('playType').value,
            result: playField('playResult').value,
            yards: parseInt(playField('playYards').value, 10) || 0,
            success: !!playField('playSuccess').checked,
            playerName: playField('playPlayer').value,
            formation: playField('playFormation').value,
            pressure: playField('playPressure').value,
            hash: playField('playHash').value,
            direction: playField('playDirection').value,
            fieldZone: playField('playZone').value,
            tags: tags,
            notes: playField('playNotes').value,
            rating: parseInt(playField('playRating').value, 10) || 3,
            teammates: []
          };
        }

        function fillPlayForm(play) {
          var p = play || {};
          playSet('playType', p.playType || 'Other');
          playSet('playResult', p.result || '');
          playSet('playYards', p.yards || 0);
          playSet('playSuccess', !!p.success);
          playSet('playPlayer', p.playerName || '');
          playSet('playFormation', p.formation || '');
          playSet('playPressure', p.pressure || '');
          playSet('playHash', p.hash || '');
          playSet('playDirection', p.direction || '');
          playSet('playZone', p.fieldZone || '');
          playSet('playTags', (p.tags || []).join(', '));
          playSet('playNotes', p.notes || '');
          playSet('playRating', p.rating || 3);
        }

        function clearPlayForm(keepType) {
          var previousType = playField('playType').value;
          editingPlayId = '';
          fillPlayForm({ playType: keepType ? previousType : 'Other', rating: 3, yards: 0 });
          var status = playField('playFormStatus');
          if (status) status.textContent = 'Ready to log the current play.';
          renderPlays();
        }

        function postPlayJson(url, body) {
          return fetch(url, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            credentials: 'same-origin',
            body: JSON.stringify(body || {})
          }).then(function (r) {
            if (r.status === 401) { location = '/'; return null; }
            return r.json().catch(function () { return null; }).then(function (data) {
              if (!r.ok) {
                flash((data && data.message) || 'The play log could not save that.');
                return null;
              }
              return data;
            });
          }).catch(function () { flash('Lost the play log — check the app is running.'); return null; });
        }

        function loadPlays() {
          return fetch('/api/plays', { cache: 'no-store', credentials: 'same-origin' })
            .then(function (r) { return r.ok ? r.json() : null; })
            .then(function (data) {
              if (!data) return;
              playsCache = Array.isArray(data.plays) ? data.plays : [];
              renderPlays();
            }).catch(function () { });
        }

        function renderPlays() {
          var host = $('playsList');
          if (!host) return;
          host.innerHTML = '';
          var badge = $('playLogBadge');
          if (badge) badge.textContent = playsCache.length + ' play' + (playsCache.length === 1 ? '' : 's');
          if (!playsCache.length) {
            var empty = document.createElement('div');
            empty.className = 'muted';
            empty.textContent = 'No plays logged yet. Press Log Play during the game.';
            host.appendChild(empty);
            return;
          }
          playsCache.slice().reverse().forEach(function (play) {
            var row = document.createElement('div');
            row.className = 'playRow';
            var head = document.createElement('div');
            head.className = 'playHead';
            var title = document.createElement('span');
            title.style.fontWeight = '700';
            title.style.fontSize = '12px';
            title.textContent = play.titleLine || ('Play ' + (play.sequence || ''));
            var del = document.createElement('button');
            del.className = 'small minus';
            del.textContent = 'Delete';
            del.onclick = function () {
              if (!confirm('Delete play ' + (play.label || '') + '?')) return;
              postPlayJson('/api/plays/delete', { id: play.id }).then(function (ok) {
                if (!ok) return;
                if (editingPlayId === play.id) clearPlayForm(false);
                loadPlays();
              });
            };
            var edit = document.createElement('button');
            edit.className = 'small';
            edit.textContent = 'Edit';
            edit.onclick = function () {
              editingPlayId = play.id;
              fillPlayForm(play);
              var status = $('playFormStatus');
              if (status) status.textContent = 'Editing ' + (play.label || 'play') + ' — press Update selected to save.';
              renderPlays();
              if ($('playFormStatus')) $('playFormStatus').scrollIntoView({ block: 'center', behavior: 'smooth' });
            };
            head.append(title, edit, del);
            row.appendChild(head);
            var meta = document.createElement('div');
            meta.className = 'muted';
            var bits = [];
            if (play.playType && play.playType !== 'Other') bits.push(play.playType);
            if (play.result) bits.push(play.result);
            if (play.yards) bits.push((play.yards > 0 ? '+' : '') + play.yards + ' yd');
            if (play.playerName) bits.push(play.playerName);
            if (play.periodLabel || play.gameClock) bits.push([play.periodLabel, play.gameClock].filter(Boolean).join(' '));
            bits.push(new Array((play.rating || 3) + 1).join('★'));
            meta.textContent = bits.join(' · ');
            row.appendChild(meta);
            if (play.tags && play.tags.length) {
              var tags = document.createElement('div');
              tags.className = 'muted';
              tags.textContent = 'Tags: ' + play.tags.join(', ');
              row.appendChild(tags);
            }
            if (play.notes) {
              var notes = document.createElement('div');
              notes.className = 'playNotes';
              notes.textContent = play.notes;
              row.appendChild(notes);
            }
            host.appendChild(row);
          });
        }

        (function PlayLogControls() {
          if (!$('playLogCard')) return;
          $('playLogButton').onclick = function () {
            postPlayJson('/api/plays/log', collectPlayForm()).then(function (saved) {
              if (!saved) return;
              flash('Play logged · ' + (saved.label || 'saved'));
              clearPlayForm(true);
              loadPlays();
            });
          };
          $('playUpdateButton').onclick = function () {
            if (!editingPlayId) { flash('Choose Edit on a play first.'); return; }
            var body = collectPlayForm();
            body.id = editingPlayId;
            postPlayJson('/api/plays/update', body).then(function (saved) {
              if (!saved) return;
              flash('Play updated · ' + (saved.label || 'saved'));
              clearPlayForm(true);
              loadPlays();
            });
          };
          $('playClearButton').onclick = function () { clearPlayForm(false); };
          loadPlays();
          setInterval(loadPlays, 2500);
        })();

        poll();
        setInterval(poll, 900);
        annotationPoll();
        setInterval(annotationPoll, 700);
        """;

    const string Body = """
        <header>
          <img class="mark" src="/logo.png" alt="ScorePlus"/>
          <h1>REMOTE</h1>
          <span class="sport" id="sport">—</span>
          <a href="/replay" title="Open the camera replay booth">Replay Booth</a>
          <a href="/multiview" title="Open the camera wall">Multiview</a>
          <a href="/logout">Sign out</a>
        </header>

        <div class="tabs">
          <button class="tab active" data-tab="console">Console</button>
          <button class="tab" data-tab="media">Media</button>
          <button class="tab" data-tab="roster">Roster</button>
        </div>

        <div class="card">
          <div class="title">SCORE <span class="right" id="liveBadge">LIVE</span></div>
          <div class="score">
            <div class="team">
              <input class="name" id="awayName" data-set="team.name" data-side="away" title="Visitors name"/>
              <input class="num" id="awayScore" data-set="score.set" data-side="away" inputmode="numeric" title="Visitors score — type it and press Enter"/>
              <div class="row" id="awayScoreButtons"></div>
              <div class="tos">
                <button class="small plus" data-act="away.timeout.plus">+ TO</button>
                <span><b id="awayTimeouts">3</b> timeouts</span>
                <button class="small" data-act="away.timeout">Timeout</button>
              </div>
              <div class="row">
                <input class="abbr" id="awayAbbr" data-set="team.abbr" data-side="away" title="Visitors abbreviation"/>
                <span class="chip" id="awayChip"></span>
                <input class="color" id="awayColor" data-set="team.color" data-side="away" title="Visitors color, for example #4EA8FF"/>
              </div>
            </div>

            <div class="center">
              <input class="clock" id="clock" data-set="clock.set" data-kind="clock" inputmode="numeric" title="Game clock M:SS — press Enter to set"/>
              <div class="row" style="width:100%">
                <button class="small minus" data-act="clock.minus60">−1:00</button>
                <button class="small minus" data-act="clock.minus1">−0:01</button>
                <button class="small plus" data-act="clock.plus1">+0:01</button>
                <button class="small plus" data-act="clock.plus60">+1:00</button>
              </div>
              <button id="clockToggle" data-act="clock.toggle" style="width:100%">Start</button>
              <div class="periodrow">
                <button class="small" data-act="period.previous" style="flex:0 0 38px">◀</button>
                <input class="period" id="period" data-set="period.set" inputmode="numeric" title="Period — type it and press Enter"/>
                <button class="small" data-act="period.next" style="flex:0 0 38px">▶</button>
              </div>
              <span class="muted" id="periodsTotal"></span>
            </div>

            <div class="team">
              <input class="name" id="homeName" data-set="team.name" data-side="home" title="Home name"/>
              <input class="num" id="homeScore" data-set="score.set" data-side="home" inputmode="numeric" title="Home score — type it and press Enter"/>
              <div class="row" id="homeScoreButtons"></div>
              <div class="tos">
                <button class="small plus" data-act="home.timeout.plus">+ TO</button>
                <span><b id="homeTimeouts">3</b> timeouts</span>
                <button class="small" data-act="home.timeout">Timeout</button>
              </div>
              <div class="row">
                <input class="abbr" id="homeAbbr" data-set="team.abbr" data-side="home" title="Home abbreviation"/>
                <span class="chip" id="homeChip"></span>
                <input class="color" id="homeColor" data-set="team.color" data-side="home" title="Home color, for example #38D7A3"/>
              </div>
            </div>
          </div>
        </div>

        <div class="card" id="cueCard">
          <div class="title">SHOW <span class="right" id="cueCount"></span></div>
          <div class="cueNow" id="cueName">No cues</div>
          <div class="muted" id="cueNext"></div>
          <div class="row">
            <button data-act="cue.prev" title="Move back one cue">◀ PREV</button>
            <button class="publish" data-act="cue.go" style="flex:2" title="Run the current cue">GO</button>
            <button data-act="cue.next" title="Move forward one cue">NEXT ▶</button>
            <button data-act="cue.arm" class="small" title="Arm or disarm the current cue">ARM</button>
          </div>
        </div>

        <div class="card" id="venueEmergencyCard">
          <div class="title">VENUE <span class="right">EMERGENCY</span></div>
          <div class="muted">Fires every screen at once. A cue, schedule or moment cannot override it.</div>
          <div class="row">
            <button data-act="venue.emergency" style="flex:2;background:#b3261e;color:#fff;font-weight:800"
                    title="Put the emergency message on every screen">EMERGENCY</button>
            <button data-act="venue.emergency.clear" style="flex:1"
                    title="Release the emergency and return every screen to the show">RELEASE</button>
          </div>
        </div>

        <div class="card">
          <div class="title">CLOCKS</div>
          <div class="grid">
            <div class="value" id="playCard">
              <span class="l">PLAY CLOCK</span>
              <button class="small" id="playClockToggle" data-act="football.playclock.toggle">Start</button>
              <input id="playClock" data-set="playclock.set" inputmode="numeric" title="Play clock — type it and press Enter"/>
              <button class="minus" data-act="football.playclock.minus">−</button>
            </div>
            <div class="value" id="shotCard">
              <span class="l">SHOT CLOCK</span>
              <button class="small" id="shotClockToggle" data-act="basketball.shotclock.toggle">Start</button>
              <input id="shotClock" data-set="shotclock.set" inputmode="numeric" title="Shot clock — type it and press Enter"/>
              <button class="minus" data-act="basketball.shotclock.minus">−</button>
            </div>
            <div class="value">
              <span class="l">TIMEOUT CLOCK</span>
              <button class="small" id="timeoutClockToggle" data-act="timeoutclock.toggle">Start</button>
              <input id="timeoutClock" data-set="timeoutclock.set" data-kind="clock" title="Timeout clock M:SS — press Enter to set"/>
              <button class="minus" data-act="timeoutclock.minus1">−</button>
            </div>
          </div>
          <div class="row">
            <button class="small plus" data-act="football.playclock.plus">Play +1</button>
            <button class="small" data-act="football.playclock.reset40">:40</button>
            <button class="small" data-act="football.playclock.reset25">:25</button>
            <button class="small plus" data-act="basketball.shotclock.plus">Shot +1</button>
            <button class="small" data-act="basketball.shotclock.reset">24</button>
            <button class="small" data-act="timeoutclock.plus1">TO +1</button>
            <button class="small" data-act="timeoutclock.reset">↺ 1:00</button>
          </div>
        </div>

        <div class="card" id="footballCard">
          <div class="title">DOWN &amp; DISTANCE</div>
          <div class="grid" id="footballValues"></div>
          <div class="row">
            <button class="small" data-act="football.down.plus">Next down</button>
            <button class="small" data-act="football.down.previous">Previous down</button>
            <button class="small" data-act="football.series.new">New Series</button>
            <button class="small" data-act="football.down.recall">Last Down</button>
            <button class="small" id="ballSide" data-act="football.ball.side">◀ VISITORS</button>
          </div>
          <!-- The distance overrides: the graphic prints Goal, Inches, PAT or 2 PT instead of a
               number, so the phone needs the same choice the console's down line has. -->
          <div class="row" id="downModes">
            <button class="small" data-mode="Normal" data-act="football.distance.normal">Yards</button>
            <button class="small" data-mode="Inches" data-act="football.distance.inches">Inches</button>
            <button class="small" data-mode="Goal" data-act="football.distance.goal">Goal</button>
            <button class="small" data-mode="Pat" data-act="football.distance.pat">PAT</button>
            <button class="small" data-mode="TwoPoint" data-act="football.distance.twopt">2 PT</button>
            <button class="small" data-mode="None" data-act="football.distance.none">None</button>
          </div>
        </div>

        <div class="card">
          <div class="title">POSSESSION</div>
          <div class="poss">
            <button id="possAway" data-act="possession.away">◀ Visitors</button>
            <button id="possHome" data-act="possession.home">Home ▶</button>
          </div>
        </div>

        <div class="card" id="penaltyCard">
          <div class="title">FLAG</div>
          <div class="row">
            <button class="small" id="penaltyFlag">Flag down</button>
            <button class="small" id="penaltyHome">Home</button>
            <button class="small" id="penaltyAway">Visitors</button>
          </div>
          <select id="penaltyType" title="What the flag was for" style="width:100%;margin-top:6px;padding:8px"></select>
        </div>

        <div class="card" id="sportValuesCard" style="display:none">
          <div class="title">SPORT VALUES</div>
          <div class="grid" id="controls"></div>
        </div>

        <div class="card">
          <div class="title">CUSTOM VALUES</div>
          <div class="grid" id="stats"></div>
          <div class="row">
            <input id="statName" placeholder="New stat name" style="flex:1 1 auto;padding:8px" />
            <button class="small plus" data-act="stat.add" style="flex:0 0 82px">Add</button>
          </div>
        </div>

        <div class="card">
          <div class="title">OUTPUT</div>
          <select id="displaySelect" title="Which display these layout buttons change" style="width:100%;margin-bottom:6px;padding:8px"></select>
          <div class="layoutbar">
            <button class="small" data-act="layout.prev" style="flex:0 0 44px">◀</button>
            <span class="label" id="layout">—</span>
            <button class="small" data-act="layout.next" style="flex:0 0 44px">▶</button>
          </div>
          <div class="row">
            <button class="publish" data-act="output.publish" style="flex:2 1 120px">Update Output</button>
            <button id="liveButton" data-act="live.toggle" style="flex:1 1 90px">Live: ON</button>
          </div>
          <div class="row">
            <button class="small" data-act="global.undo">Undo</button>
          </div>
        </div>

        <div class="card" id="playLogCard">
          <div class="title">PLAY LOG <span class="right" id="playLogBadge">—</span></div>
          <div class="grid">
            <label class="muted">PLAY TYPE
              <select id="playType" style="width:100%;margin-top:3px;padding:7px">
                <option value="Other">Other</option>
                <option value="Run">Run</option>
                <option value="Pass">Pass</option>
                <option value="Kick">Kick</option>
                <option value="Penalty">Penalty</option>
                <option value="Turnover">Turnover</option>
                <option value="Timeout">Timeout</option>
                <option value="Review">Review</option>
              </select>
            </label>
            <label class="muted">RESULT
              <input id="playResult" style="width:100%;margin-top:3px;padding:7px" placeholder="e.g. 12 yard pass"/>
            </label>
            <label class="muted">YARDS
              <input id="playYards" type="number" inputmode="numeric" value="0" style="width:100%;margin-top:3px;padding:7px"/>
            </label>
            <label class="muted">RATING
              <select id="playRating" style="width:100%;margin-top:3px;padding:7px">
                <option value="1">1</option><option value="2">2</option><option value="3" selected>3</option><option value="4">4</option><option value="5">5</option>
              </select>
            </label>
          </div>
          <div class="grid" style="margin-top:6px">
            <label class="muted">PLAYER
              <input id="playPlayer" style="width:100%;margin-top:3px;padding:7px" placeholder="Player name"/>
            </label>
            <label class="muted">FORMATION / SET
              <input id="playFormation" style="width:100%;margin-top:3px;padding:7px"/>
            </label>
            <label class="muted">PRESSURE
              <input id="playPressure" style="width:100%;margin-top:3px;padding:7px"/>
            </label>
            <label class="muted">HASH
              <input id="playHash" style="width:100%;margin-top:3px;padding:7px" placeholder="Left, Middle, Right"/>
            </label>
            <label class="muted">DIRECTION
              <input id="playDirection" style="width:100%;margin-top:3px;padding:7px" placeholder="Left, Right, Middle"/>
            </label>
            <label class="muted">FIELD ZONE
              <input id="playZone" style="width:100%;margin-top:3px;padding:7px" placeholder="Red Zone, Midfield"/>
            </label>
          </div>
          <label class="muted" style="display:block;margin-top:6px">TAGS (comma separated)
            <input id="playTags" style="width:100%;margin-top:3px;padding:7px" placeholder="3rd down, red zone"/>
          </label>
          <label class="muted" style="display:block;margin-top:6px">NOTES
            <textarea id="playNotes" rows="2" style="width:100%;margin-top:3px;padding:7px;background:#0b1118;color:#f4f7fb;border:1px solid #2b394a;border-radius:8px;font-family:inherit;font-size:14px"></textarea>
          </label>
          <label class="muted" style="display:inline-flex;align-items:center;gap:6px;margin-top:8px">
            <input id="playSuccess" type="checkbox" style="min-height:0"/> Successful play
          </label>
          <div class="row">
            <button class="publish small" id="playLogButton" style="flex:2">Log Play</button>
            <button class="small" id="playUpdateButton">Update selected</button>
            <button class="small" id="playClearButton">New</button>
          </div>
          <div class="muted" id="playFormStatus" style="margin-top:4px">Log the current play from the game state; correct only what the console cannot know.</div>
          <div id="playsList" style="margin-top:8px"></div>
        </div>

        <div class="card" id="annotationCard" style="display:none">
          <div class="title">TELESTRATION <span class="right" id="annotationBadge">—</span></div>
          <div class="muted" id="annotationMeta">No annotated frame yet.</div>
          <div class="muted" id="annotationPresenters"></div>
          <div id="annotationStage" style="position:relative;display:none;background:#000;border:1px solid #223;border-radius:8px;overflow:hidden;margin-top:6px">
            <img id="annotationFrame" alt="Annotated frame" style="display:block;width:100%;height:auto;max-height:60vh;object-fit:contain;background:#000">
            <canvas id="annotationCanvas" style="position:absolute;inset:0;width:100%;height:100%;pointer-events:none"></canvas>
          </div>
          <div class="muted" id="annotationEmpty" style="margin-top:6px">Nothing annotated on the desk yet.</div>
          <div id="annotationClipWrap" style="display:none;margin-top:10px">
            <div class="title" style="margin-top:6px">ANNOTATED CLIP <span class="right" id="annotationClipName"></span></div>
            <div class="row">
              <button class="small" id="annotationClipToggle">Play annotated clip</button>
              <button class="small" id="annotationClipRestart">Restart</button>
            </div>
            <div style="position:relative;background:#000;border:1px solid #223;border-radius:8px;overflow:hidden;margin-top:6px">
              <video id="annotationClipVideo" playsinline controls preload="metadata" style="display:block;width:100%;max-height:60vh;background:#000"></video>
              <canvas id="annotationClipCanvas" style="position:absolute;inset:0;width:100%;height:100%;pointer-events:none"></canvas>
            </div>
            <div class="muted" id="annotationClipStatus"></div>
          </div>
        </div>

        <div class="card" id="mediaCard" hidden>
          <div class="title">MEDIA <span class="right" id="mediaNow">—</span></div>
          <div class="warn">Experimental: remote media controls are still being refined. Paused clips and speaker buses are shown separately from playing media; check the desktop before going live.</div>
          <div class="muted" id="speakerNow"></div>
          <div class="row">
            <button class="small" id="mediaToggle">Play / Pause</button>
            <button class="small" id="mediaRefresh">Refresh</button>
          </div>
          <div class="grid" id="mediaList"></div>
        </div>

        <div class="card" id="rosterCard" hidden>
          <div class="title">ROSTER</div>
          <div class="row">
            <button class="small" id="rosterAway" data-rside="away">◀ Visitors</button>
            <button class="small" id="rosterHome" data-rside="home">Home ▶</button>
          </div>
          <div class="muted" id="rosterName">—</div>
          <button class="small" id="rosterOffAir" style="margin:6px 0 8px">TAKE PLAYER OFF AIR</button>
          <div class="grid" id="rosterList"></div>
          <div id="playerStats"></div>
        </div>

        <div class="card" id="keysCard" style="display:none">
          <div class="title">KEYBOARD <span class="right">from Preferences · Keybinds</span></div>
          <div class="keys" id="keysList"></div>
        </div>

        <div id="lockScreen" hidden><div class="box"><h2>SCOREPLUS LOCKED</h2><p>The operator has locked the console, media, rosters and remote. Ask them to unlock ScorePlus on the desktop.</p></div></div>
        <div class="flash" id="flash"></div>
        """;

    static string Shell(string title, string body, bool script)
    {
        var page = """
            <!doctype html>
            <html lang="en"><head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1,user-scalable=no">
            <meta name="theme-color" content="#0b0f15">
            <title>{{TITLE}} — {{PRODUCT}} Remote</title>
            <style>{{STYLE}}</style>
            </head><body>
            {{BODY}}
            {{SCRIPT}}
            </body></html>
            """;
        page = page.Replace("{{TITLE}}", title)
                   .Replace("{{PRODUCT}}", ProductName)
                   .Replace("{{STYLE}}", Style)
                   .Replace("{{BODY}}", body);
        page = page.Replace("{{SCRIPT}}", script ? "<script>\n" + Script + "\n</script>" : string.Empty);
        return page;
    }

    public static string Login(string product, string message)
    {
        var body = """
            <div class="login">
              <img class="brand" src="/logo.png" alt="ScorePlus"/>
              <h2>{{PRODUCT}} · REMOTE</h2>
              <p>{{MESSAGE}}</p>
              <form method="post" action="/login">
                <input type="password" name="password" autocomplete="current-password" autofocus placeholder="Remote password">
                <button type="submit">Sign in</button>
              </form>
              <p style="margin:14px 0 0">Turn the remote on and choose its password in ScorePlus → Preferences.</p>
            </div>
            """;
        body = body.Replace("{{PRODUCT}}", product).Replace("{{MESSAGE}}", System.Net.WebUtility.HtmlEncode(message));
        return Shell("Sign in", body, script: false);
    }

    public static string Panel()
    {
        var page = Shell("Remote", Body, script: true);
        return page.Replace("</body>", Tabs + "</body>", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The console tab keeps the live scoreboard and clock cards; Media and Roster are their own tabs
    /// with their own lists, so the phone offers the whole desk instead of only the score.
    /// </summary>
    const string Tabs = """
        <style>
        .tabs{position:sticky;top:0;z-index:5;display:flex;gap:6px;padding:8px 12px;background:#0b0f15;border-bottom:1px solid #223}
        .tab{flex:1 1 0;padding:10px 6px;border-radius:8px;border:1px solid #2a3546;background:#131a24;color:#9fb0c6;font:inherit;font-size:14px}
        .tab.active{background:#16382f;border-color:#38d7a3;color:#eaf7f2}
        [hidden]{display:none!important}
        .mediaRow{display:flex;align-items:center;gap:8px;padding:6px;border-bottom:1px solid #1d2632}
        /* A long clip or player name gets the room and ends in an ellipsis; the Air button keeps its
           own width instead of squeezing the name off the row. */
        .mediaRow button{flex:1 1 auto;text-align:left;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
        .mediaRow button:last-child{flex:0 0 auto}
        .mediaRow button.editing{color:#ffd766;border-color:#ffd766;font-weight:800}
        .playRow{padding:7px 2px;border-bottom:1px solid #1d2632}
        .playHead{display:flex;align-items:center;gap:6px}
        .playHead span{flex:1 1 auto;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
        .playHead button{flex:0 0 auto;min-height:32px;padding:5px 9px}
        .playNotes{font-size:11px;color:#c8d4e2;line-height:1.35;margin-top:3px;white-space:pre-wrap;overflow-wrap:anywhere}
        </style>
        <script>
        (function(){
          var tabs=[].slice.call(document.querySelectorAll('.tab'));
          var cards=[].slice.call(document.querySelectorAll('.card'));
          var consoleCards=cards.filter(function(c){return c.id!=='mediaCard'&&c.id!=='rosterCard';});
          var side='home';
          var editPlayer='';
          function el(tag,cls,text){var n=document.createElement(tag);if(cls)n.className=cls;if(text!==undefined)n.textContent=text;return n;}
          function post(url,body){
            return fetch(url,{method:'POST',headers:{'Content-Type':'application/x-www-form-urlencoded'},credentials:'same-origin',body:new URLSearchParams(body)});
          }
          function getJson(url){return fetch(url,{cache:'no-store',credentials:'same-origin'}).then(function(r){return r.ok?r.json():null;}).catch(function(){return null;});}
          function show(name){
            tabs.forEach(function(t){t.classList.toggle('active',t.dataset.tab===name);});
            consoleCards.forEach(function(c){c.hidden=name!=='console';});
            document.getElementById('mediaCard').hidden=name!=='media';
            document.getElementById('rosterCard').hidden=name!=='roster';
            if(name==='media')loadMedia();
            if(name==='roster')loadRoster();
          }
          function loadMedia(){
            getJson('/api/media').then(function(d){
              if(!d)return;
              var live=(d.live||[]).filter(function(x){return x;});
              var paused=(d.paused||[]).filter(function(x){return x;});
              var speakers=(d.speakers||[]).filter(function(x){return x;});
              var status=live.length?live.join(' + '):(paused.length?'PAUSED · '+paused.join(' + '):'nothing playing');
              document.getElementById('mediaNow').textContent=status;
              document.getElementById('speakerNow').textContent=speakers.length?'Speaker bus on air: '+speakers.join(' + '):'';
              document.getElementById('mediaToggle').textContent=paused.length?'Resume':'Pause';
              var list=document.getElementById('mediaList');
              list.innerHTML='';
              (d.clips||[]).slice(0,80).forEach(function(c){
                var row=el('div','mediaRow');
                var play=el('button','small',(c.kind?c.kind+' · ':'')+c.label+(c.length?'  ·  '+c.length.toFixed(1)+'s':''));
                play.onclick=function(){post('/api/media/action',{a:'play',id:c.id}).then(loadMedia);};
                var onair=el('button','small'+(c.onAir?' plus':''),c.onAir?'ON AIR':'Air');
                onair.onclick=function(){post('/api/media/action',{a:'onair',id:c.id}).then(loadMedia);};
                row.appendChild(play);row.appendChild(onair);
                list.appendChild(row);
              });
              if(!(d.clips||[]).length)list.appendChild(el('div','muted','No clips in the library yet.'));
            });
          }
          function loadRoster(){
            getJson('/api/rosters').then(function(d){
              if(!d)return;
              var sideData=(side==='home'?d.home:d.away)||{};
              document.getElementById('rosterName').textContent=(sideData.name||'No roster')+(sideData.rosterName?'  ·  '+sideData.rosterName:'');
              var list=document.getElementById('rosterList');
              list.innerHTML='';
              (d.rosters||[]).forEach(function(r){
                var b=el('button','small'+(r.id===sideData.rosterId?' plus':''),r.name);
                b.onclick=function(){post('/api/roster/action',{a:'roster',side:side,id:r.id}).then(loadRoster);};
                list.appendChild(b);
              });
              var players=(sideData.players||[]).slice().sort(function(a,b){
                return String(a.group||'').localeCompare(String(b.group||''));
              });
              // The player whose stats are on screen is lit up from the first paint, not only after
              // a row is tapped; with nothing chosen the on-air player is the one being edited.
              if(!editPlayer||!players.some(function(p){return p.id===editPlayer;})){
                var initial=players.find(function(p){return p.selected;})||players[0];
                editPlayer=initial?initial.id:'';
              }
              var lastGroup=null;
              players.forEach(function(p){
                var group=(p.group||'').trim();
                if(group!==lastGroup){list.appendChild(el('div','groupHead',group?group.toUpperCase():'UNGROUPED'));lastGroup=group;}
                var row=el('div','mediaRow');
                var b=el('button','small'+(p.id===editPlayer?' editing':''),(p.number?p.number+'  ':'')+p.name);
                b.onclick=function(){editPlayer=p.id;loadRoster();};
                var air=el('button','small'+(p.selected?' plus':''),p.selected?'ON AIR':'Air');
                air.title=p.selected?'Take this player off air':'Put this player on air';
                air.onclick=function(){post('/api/roster/action',p.selected?{a:'clear',side:side,id:p.id}:{a:'player',side:side,id:p.id}).then(loadRoster);};
                row.appendChild(b);row.appendChild(air);list.appendChild(row);
              });
              if(!(sideData.players||[]).length)list.appendChild(el('div','muted','Pick a roster to list its players.'));
              var editing=(sideData.players||[]).find(function(p){return p.id===editPlayer;})
                ||(sideData.players||[]).find(function(p){return p.selected;})
                ||(sideData.players||[])[0];
              if(editing)editPlayer=editing.id;
              renderPlayerStats(side,editing);
            });
          }
          function renderPlayerStats(side,player){
            var host=document.getElementById('playerStats');
            if(!host)return;
            host.innerHTML='';
            if(!player){host.appendChild(el('div','muted','Pick a player to edit their stats.'));return;}
            host.appendChild(el('div','muted','EDIT STATS — '+((player.number?player.number+'  ':'')+player.name)));
            (player.stats||[]).forEach(function(s){
              var row=el('div','statEdit');
              row.appendChild(el('span','l',s.name));
              var minus=el('button','small minus','−');
              var input=el('input');input.type='number';input.inputMode='numeric';input.value=s.value;
              var plus=el('button','small plus','+');
              function save(value){
                post('/api/roster/action',{a:'stat',side:side,id:player.id,stat:s.name,value:value}).then(loadRoster);
              }
              minus.onclick=function(){save(Math.max(0,(parseInt(s.value,10)||0)-1));};
              plus.onclick=function(){save((parseInt(s.value,10)||0)+1);};
              input.onchange=function(){var value=parseInt(input.value,10);if(!isNaN(value))save(value);};
              row.appendChild(minus);row.appendChild(input);row.appendChild(plus);
              host.appendChild(row);
            });
            if(!(player.stats||[]).length)host.appendChild(el('div','muted','This player has no stat columns yet.'));
          }
          tabs.forEach(function(t){t.addEventListener('click',function(){show(t.dataset.tab);});});
          document.getElementById('mediaToggle').onclick=function(){post('/api/media/action',{a:'toggle'}).then(loadMedia);};
          document.getElementById('mediaRefresh').onclick=loadMedia;
          document.getElementById('rosterHome').onclick=function(){side='home';loadRoster();};
          document.getElementById('rosterAway').onclick=function(){side='away';loadRoster();};
          document.getElementById('rosterOffAir').onclick=function(){post('/api/roster/action',{a:'clear',side:side,id:''}).then(loadRoster);};
          show('console');
          loadKeybinds();
        })();
        </script>
        """;
}
