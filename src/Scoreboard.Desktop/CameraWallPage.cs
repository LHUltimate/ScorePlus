namespace Scoreboard.Desktop;

/// <summary>
/// The browser side of the camera walls. Both pages use the same controller as the desktop booth:
/// arrow keys change the selection, Enter opens the big picture, and the Replay Booth adds a
/// configurable-length scrubber, recorded clocks and a stoppage stopwatch. The Multiview page also
/// renders the operator's saved layout tiles, not only the camera wall.
/// </summary>
public static class CameraWallPage
{
    public static string ReplayBooth() => Template
        .Replace("__MODE__", "replay")
        .Replace("__TITLE__", "REPLAY BOOTH")
        .Replace("__REPLAY__", "true");

    public static string Multiview() => Template
        .Replace("__MODE__", "multiview")
        .Replace("__TITLE__", "MULTIVIEW")
        .Replace("__REPLAY__", "false");

    const string Template = """
        <!doctype html><html lang="en"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width,initial-scale=1">
        <title>ScorePlus — __TITLE__</title>
        <style>
        :root{--ink:#eaf1f8;--muted:#8c9bad;--line:#293443;--accent:#38d7a3;--panel:#121922;--black:#070a0e}
        *{box-sizing:border-box}
        html,body{margin:0;min-height:100%;background:var(--black);color:var(--ink);font:14px/1.35 'Segoe UI',Arial,sans-serif}
        body{display:flex;flex-direction:column;height:100vh;overflow:hidden}
        header{display:flex;align-items:center;justify-content:space-between;gap:12px;padding:10px 14px;background:#10161f;border-bottom:1px solid var(--line)}
        .brand{font-weight:800;letter-spacing:.08em}.sub{color:var(--muted);font-size:11px;margin-left:8px;letter-spacing:.06em}
        .tools{display:flex;align-items:center;gap:10px;color:var(--muted);font-size:12px}
        .tools label{display:flex;align-items:center;gap:5px;cursor:pointer}
        .tools a{color:var(--accent);text-decoration:none;border:1px solid #2b6654;border-radius:6px;padding:4px 8px}
        main{flex:1;min-height:0;padding:6px;overflow:hidden;display:flex;flex-direction:column;gap:6px}
        #wall{flex:1;min-height:0;display:grid;grid-template-columns:repeat(auto-fit,minmax(230px,1fr));grid-auto-rows:1fr;gap:6px}
        #banner{flex:0 0 auto;display:grid;grid-template-columns:minmax(0,1fr);gap:4px}
        .bannerStrip{position:relative;text-align:center;white-space:pre-wrap;line-height:1.1;overflow:hidden;padding:8px 18px;background:#000000;border-radius:4px}
        .tile{position:relative;min-height:130px;background:#000;border:2px solid var(--line);border-radius:7px;overflow:hidden;cursor:pointer}
        .tile.selected{border-color:var(--accent);box-shadow:0 0 0 1px #0b5a45 inset}
        #wall.borderless .tile{border:0;border-radius:0}
        #wall.borderless .tile.selected{box-shadow:inset 0 0 0 2px var(--accent)}
        .tile.blank{background:#000}
        .tile.text{display:flex;align-items:center;justify-content:center;padding:10px;text-align:center;white-space:pre-wrap;line-height:1.1;overflow:hidden;background:#000000}
        .tile.text .texttile{white-space:pre-wrap;line-height:1.1;max-width:100%;max-height:100%;overflow:hidden}
        .tile .media{position:absolute;inset:0;overflow:hidden}
        .tile img{position:absolute;inset:0;width:100%;height:100%;object-fit:contain;display:block}
        .name{position:absolute;left:8px;bottom:8px;max-width:calc(100% - 16px);padding:4px 8px;border-radius:5px;background:rgba(0,0,0,.8);font-size:22px;font-weight:700;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;z-index:2}
        .tile[data-label-pos="TopLeft"] .name{left:8px;right:auto;top:8px;bottom:auto}
        .tile[data-label-pos="TopCenter"] .name{left:50%;right:auto;top:8px;bottom:auto;transform:translateX(-50%)}
        .tile[data-label-pos="TopRight"] .name{left:auto;right:8px;top:8px;bottom:auto}
        .tile[data-label-pos="BottomCenter"] .name{left:50%;right:auto;bottom:8px;top:auto;transform:translateX(-50%)}
        .tile[data-label-pos="BottomRight"] .name{left:auto;right:8px;bottom:8px;top:auto}
        .tile.lp-outside{display:flex;flex-direction:column;align-items:stretch}
        .tile.lp-outside .media{position:relative;inset:auto;flex:1 1 auto;min-height:0;width:100%;order:1}
        .tile.lp-outside .name{position:static;order:2;flex:0 0 auto;left:auto;right:auto;top:auto;bottom:auto;transform:none;max-width:calc(100% - 12px);margin:4px 6px;align-self:flex-start}
        .tile.lp-outside[data-label-pos^="OutsideTop"] .name{order:0}
        .tile.lp-outside[data-label-pos^="OutsideTop"] .media{order:2}
        .tile.lp-outside[data-label-pos$="Center"] .name{align-self:center}
        .tile.lp-outside[data-label-pos$="Right"] .name{align-self:flex-end}
        .empty{display:flex;align-items:center;justify-content:center;height:100%;color:var(--muted);text-align:center;padding:30px}
        #bigview{display:none;height:100%;grid-template-rows:minmax(0,1fr) auto}
        #bigview.open{display:grid}
        #wall.hidden{display:none}
        #bigpix{position:relative;min-height:0;background:#000;display:flex;align-items:center;justify-content:center;overflow:hidden}
        #bigmedia{position:absolute;inset:0;display:flex;align-items:center;justify-content:center;overflow:hidden}
        #bigimg{max-width:100%;max-height:100%;object-fit:contain;display:none}
        #bigempty{position:absolute;color:var(--muted);text-align:center;padding:24px}
        #bigname{position:absolute;left:14px;bottom:14px;top:auto;right:auto;background:rgba(0,0,0,.82);padding:6px 10px;border-radius:6px;font-weight:700;z-index:2}
        #bigpix[data-label-pos="TopLeft"] #bigname{left:14px;right:auto;top:14px;bottom:auto;transform:none}
        #bigpix[data-label-pos="TopCenter"] #bigname{left:50%;right:auto;top:14px;bottom:auto;transform:translateX(-50%)}
        #bigpix[data-label-pos="TopRight"] #bigname{left:auto;right:14px;top:14px;bottom:auto;transform:none}
        #bigpix[data-label-pos="BottomCenter"] #bigname{left:50%;right:auto;bottom:14px;top:auto;transform:translateX(-50%)}
        #bigpix[data-label-pos="BottomRight"] #bigname{left:auto;right:14px;bottom:14px;top:auto;transform:none}
        #bigpix.lp-outside{flex-direction:column;align-items:stretch}
        #bigpix.lp-outside #bigmedia{position:relative;inset:auto;flex:1 1 auto;min-height:0;width:100%;order:1}
        #bigpix.lp-outside #bigname{position:static;order:2;flex:0 0 auto;left:auto;right:auto;top:auto;bottom:14px;transform:none;max-width:calc(100% - 28px);margin:6px 10px;align-self:flex-start}
        #bigpix.lp-outside[data-label-pos^="OutsideTop"] #bigname{order:0}
        #bigpix.lp-outside[data-label-pos^="OutsideTop"] #bigmedia{order:2}
        #bigpix.lp-outside[data-label-pos$="Center"] #bigname{align-self:center}
        #bigpix.lp-outside[data-label-pos$="Right"] #bigname{align-self:flex-end}
        #controls{padding:9px 14px 12px;background:#111821;border-top:1px solid var(--line)}
        #meta{color:var(--muted);font-size:12px;min-height:18px}
        #metabold{color:#ffd266;font-weight:700;margin-left:8px}
        .row{display:flex;align-items:center;gap:7px;justify-content:center;margin-top:6px;flex-wrap:wrap}
        .row.stopwatch{justify-content:flex-end;color:var(--muted);font-size:11px}
        .row.stopwatch b{color:#ffd266;min-width:44px;text-align:center}
        button{background:#1d2936;color:var(--ink);border:1px solid #354457;border-radius:5px;padding:6px 10px;font:inherit;cursor:pointer}
        button:hover{border-color:var(--accent)} button.primary{background:#17634d;border-color:#2b8e6d;font-weight:700}
        #scrub{flex:1;min-width:100px;max-width:600px;accent-color:var(--accent)}
        #windowLabel{font-size:10px;color:var(--muted);white-space:nowrap}
        footer{padding:5px 14px 8px;color:var(--muted);font-size:11px;background:#0c1118}
        @media(max-width:700px){#wall{grid-template-columns:repeat(2,minmax(120px,1fr));gap:4px}.sub{display:none}.tile{min-height:90px}body{font-size:13px}}
        </style></head><body>
        <header><div><span class="brand">__TITLE__</span><span class="sub" id="sub">ARROWS SELECT · ENTER ENLARGE · ESC WALL</span></div>
        <div class="tools"><label><input id="labels" type="checkbox" checked> Names</label><a href="/">Console</a></div></header>
        <main><div id="wall"></div><div id="banner"></div><div id="bigview"><div id="bigpix"><div id="bigmedia"><img id="bigimg" alt=""><div id="bigempty">Select a tile, then press Enter.</div></div><div id="bigname"></div></div>
        <div id="controls"><div><span id="meta"></span><span id="metabold"></span></div>
        <div class="row"><button id="back15">−15s</button><button id="back5">−5s</button><button id="play" class="primary">Play</button><button id="fwd5">+5s</button><button id="fwd15">+15s</button><button id="live">Live Edge</button></div>
        <div class="row"><span style="font-size:10px;color:var(--accent)">LIVE</span><input id="scrub" type="range" min="0" max="120" value="0" step="0.1"><span id="windowLabel">2 MIN</span></div>
        <div class="row stopwatch" id="stoppageRow"><span>⏱ STOPPAGE</span><b id="stoppageValue">0:00</b><button id="stoppageToggle">Start</button><button id="stoppageReset">Reset</button></div></div></div></main>
        <footer id="status">Connecting to ScorePlus…</footer>
        <script>(function(){
          var mode='__MODE__', supportsReplay=__REPLAY__;
          var wall=document.getElementById('wall'), banner=document.getElementById('banner'), big=document.getElementById('bigview'), bigimg=document.getElementById('bigimg'), bigpix=document.getElementById('bigpix');
          var bigmedia=document.getElementById('bigmedia'), bigempty=document.getElementById('bigempty'), bigname=document.getElementById('bigname'), meta=document.getElementById('meta'), metabold=document.getElementById('metabold');
          var scrub=document.getElementById('scrub'), play=document.getElementById('play'), labels=document.getElementById('labels'), status=document.getElementById('status');
          var windowLabel=document.getElementById('windowLabel'), stoppageRow=document.getElementById('stoppageRow');
          var stoppageValue=document.getElementById('stoppageValue'), stoppageToggle=document.getElementById('stoppageToggle');
          var state={cameras:[],tiles:[]}, expanded=false, selected=-1, tileIndex=0, signature='', imageNodes={}, scrubbing=false, seekTimer=0;
          if(!supportsReplay)document.getElementById('controls').style.display='none';
          function q(path,params){var p=new URLSearchParams(params||{});p.set('mode',mode);return path+'?'+p.toString();}
          function act(params){var p=new URLSearchParams(params||{});p.set('mode',mode);p.set('a',params.a);return fetch('/api/camera-wall/action',{method:'POST',headers:{'Content-Type':'application/x-www-form-urlencoded'},body:p.toString()}).catch(function(){});}
          function cameraVersion(index){var camera=(state.cameras||[]).find(function(c){return c.index===index;});return camera&&camera.frame?camera.frame:0;}
          // A stable version per camera is intentional: selecting a tile must not change every
          // other tile's URL, which made the browser reload all of them and flash black.
          function frame(camera,replay,version){var p=new URLSearchParams({mode:mode,camera:camera,v:String(version||0)});if(replay)p.set('replay','1');return '/api/camera-wall/frame?'+p.toString();}
          function useTiles(){return mode==='multiview'&&Array.isArray(state.tiles)&&state.tiles.length>0;}
          function labelVisible(){return state.showLabels!==false;}
          function gridColumns(){
            var tracks=(getComputedStyle(wall).gridTemplateColumns||'').split(' ').filter(function(x){return x;});
            return Math.max(1,tracks.length);
          }
          function visualVersion(){return state.tilesVersion||0;}
          function textLuminance(hex){var h=String(hex||'').replace('#','');if(h.length===8)h=h.substring(2);if(h.length===3)h=h[0]+h[0]+h[1]+h[1]+h[2]+h[2];if(h.length!==6)return 256;var r=parseInt(h.substring(0,2),16),g=parseInt(h.substring(2,4),16),b=parseInt(h.substring(4,6),16);if(isNaN(r)||isNaN(g)||isNaN(b))return 256;return 0.299*r+0.587*g+0.114*b;}
          // A colour is #AARRGGBB (WPF) or #RRGGBB. CSS uses #RRGGBB or rgba(), so convert it here
          // instead of pasting eight hex digits into a style where CSS would read the wrong end.
          function cssColor(value,fallback){var h=String(value||'').trim();if(!/^#([0-9a-fA-F]{6}|[0-9a-fA-F]{8})$/.test(h))return fallback;if(h.length===9){var a=parseInt(h.substring(1,3),16)/255,r=parseInt(h.substring(3,5),16),g=parseInt(h.substring(5,7),16),b=parseInt(h.substring(7,9),16);return 'rgba('+r+','+g+','+b+','+a.toFixed(3)+')';}return h;}
          // Only a family name reaches CSS: a stored file-backed font source is reduced to its family.
          function fontCss(name){var raw=String(name||'');var hash=raw.lastIndexOf('#');if(hash>=0&&hash<raw.length-1)raw=raw.substring(hash+1);else if(/^file:/i.test(raw.trim()))raw='';var clean=raw.replace(/[\r\n;"\\<>]/g,'').trim();return clean?('"'+clean+'",Segoe UI,Arial,sans-serif'):'';}
          function tileName(item){var custom=String((item&&item.name)||'').trim();if(custom)return custom;return item&&item.kind!=='text'?(item.label||''):'';}
          function isBottomText(item){return !!item&&item.kind==='text'&&item.textBottom===true;}
          // How many columns the wall grid really has at this width, so the bottom banner wraps
          // exactly like the desktop wall (same count as the grid tracks).
          function wallColumnCount(){
            if(window.innerWidth<=700)return 2;
            try{
              var tracks=(getComputedStyle(wall).gridTemplateColumns||'').trim();
              if(tracks&&tracks.indexOf('repeat')<0&&tracks.indexOf('minmax')<0&&tracks!=='none'){
                var parts=tracks.split(/\s+/).filter(function(x){return x;});
                if(parts.length)return parts.length;
              }
            }catch(e){}
            var width=wall.clientWidth||0;
            if(width<=0)return 1;
            var count=Math.max(1,Math.floor((width+6)/(230+6)));
            if(wall.children.length>0)count=Math.min(count,wall.children.length);
            return Math.max(1,count);
          }
          // Bottom text tiles sit side by side across the wall (first in the list = leftmost);
          // when there are more of them than the wall's columns the rest wrap below.
          function layoutBanner(){
            var strips=banner.children.length;
            if(!strips){banner.style.gridTemplateColumns='';return;}
            var columns=strips<=1?1:Math.min(strips,wallColumnCount());
            var template='repeat('+Math.max(1,columns)+',minmax(0,1fr))';
            if(banner.style.gridTemplateColumns!==template)banner.style.gridTemplateColumns=template;
          }
          // Timecode text tiles: the live local time of day, in the same shapes as the desktop
          // ScoreboardTemplates.TimecodeAt (full HH:MM:SS:TT, Seconds, Minutes and the 12-hour forms).
          var timecodeNodes=[];
          function pad2(n){return n<10?'0'+n:''+n;}
          function padWidth(n,width){var s=''+n;while(s.length<width)s='0'+s;return s;}
          function timecodeText(format,moment,fps){
            var now=moment?new Date(moment):new Date();
            if(isNaN(now.getTime()))return timecodePlaceholder(format);
            var ms=now.getMilliseconds(), fmt=String(format||'').trim().toLowerCase();
            var h=now.getHours(), m=pad2(now.getMinutes()), s=pad2(now.getSeconds());
            var tenths=Math.floor(ms/100), hundredths=Math.floor((ms%100)/10);
            var rate=Number(fps)||0, finer;
            if(rate>1){var frames=Math.floor(ms/1000*rate);finer=padWidth(frames,rate>99?3:2);}
            else finer=''+tenths+hundredths;
            function hour12(){var hh=h%12;return pad2(hh===0?12:hh);}
            var ampm=h<12?'AM':'PM';
            if(fmt==='minutes')return pad2(h)+':'+m;
            if(fmt==='seconds')return pad2(h)+':'+m+':'+s;
            if(fmt==='twelveminutes')return hour12()+':'+m+' '+ampm;
            if(fmt==='twelveseconds')return hour12()+':'+m+':'+s+' '+ampm;
            if(fmt==='twelve')return hour12()+':'+m+':'+s+':'+finer+' '+ampm;
            return pad2(h)+':'+m+':'+s+':'+finer;
          }
          function timecodePlaceholder(format){
            var fmt=String(format||'').trim().toLowerCase();
            if(fmt==='seconds')return '--:--:--';
            if(fmt==='minutes')return '--:--';
            if(fmt==='twelve')return '--:--:--:-- --';
            if(fmt==='twelveseconds')return '--:--:-- --';
            if(fmt==='twelveminutes')return '--:-- --';
            return '--:--:--:--';
          }
          function usesTimecode(item){return !!item&&(item.textTimecode===true||String(item.text||'').indexOf('{{TIMECODE}}')>=0);}
          function replayFillIndex(item){
            if(!item||item.kind!=='text')return -1;
            var fill=Number(item.textReplayFill);
            return isFinite(fill)&&fill>=0&&fill<12?Math.floor(fill):-1;
          }
          function textTimecode(item){
            var fill=replayFillIndex(item);
            if(fill>=0){
              var info=((state&&state.replayFills)||[])[fill];
              if(!info||!info.moment)return timecodePlaceholder(item.textTimecodeFormat);
              return timecodeText(item.textTimecodeFormat,info.moment,info.frameRate);
            }
            return timecodeText(item.textTimecodeFormat);
          }
          function textContent(item){
            var raw=item.text||item.label||'';
            var tc=textTimecode(item);
            if(item.textTimecode===true)return tc;
            if(raw.indexOf('{{TIMECODE}}')>=0)return raw.replace(/\{\{TIMECODE\}\}/g,tc);
            return raw;
          }
          function refreshTimecodes(){
            timecodeNodes=timecodeNodes.filter(function(el){return document.body.contains(el);});
            timecodeNodes.forEach(function(el){var item=el.__tcItem;if(item&&usesTimecode(item))el.textContent=textContent(item);});
          }
          function styleText(el,item,autoSize){el.textContent=textContent(item);el.style.color=cssColor(item.textColor,'#f4f7fb');el.style.fontWeight=item.textBold?'800':'600';var family=fontCss(item.textFont);el.style.fontFamily=family;el.style.fontSize=(Number(item.textSize)>0)?Number(item.textSize)+'px':autoSize;el.style.background=cssColor(item.textBackground,'#000000');el.__tcItem=item;if(usesTimecode(item)&&timecodeNodes.indexOf(el)<0)timecodeNodes.push(el);}
          function isFillSource(kind){return /^(clips|replay|camera)-[a-l]$/.test(String(kind||''));}
          // A spacer or an empty fill tile: custom colour and/or fitted image, default solid black, no text.
          function fillBackground(el,item){
            if(!el||!item)return;
            el.style.backgroundColor=cssColor(item.fillColor,'#000000');
            var img=String(item.fillImage||'');
            if(img){el.style.backgroundImage='url("'+img.replace(/["\\]/g,function(c){return '%'+c.charCodeAt(0).toString(16);})+'")';el.style.backgroundSize='contain';el.style.backgroundPosition='center';el.style.backgroundRepeat='no-repeat';}
            else{el.style.backgroundImage='none';}
          }
          // Where tile names sit, matching MultiviewWindow.NormalizeLabelPosition.
          function labelPosition(){
            var raw=String(state.multiviewLabelPosition||'BottomLeft').replace(/[\s_-]/g,'').toLowerCase();
            var map={topleft:'TopLeft',topcenter:'TopCenter',topmiddle:'TopCenter',topright:'TopRight',bottomleft:'BottomLeft',bottomcenter:'BottomCenter',bottommiddle:'BottomCenter',bottomright:'BottomRight',outsidetopleft:'OutsideTopLeft',outsidetopcenter:'OutsideTopCenter',outsidetopmiddle:'OutsideTopCenter',outsidetopright:'OutsideTopRight',outsidebottomleft:'OutsideBottomLeft',outsidebottomcenter:'OutsideBottomCenter',outsidebottommiddle:'OutsideBottomCenter',outsidebottomright:'OutsideBottomRight'};
            return map[raw]||'BottomLeft';
          }
          function applyLabelPosition(el,pos){
            if(!el)return;
            el.dataset.labelPos=pos;
            el.classList.toggle('lp-outside',pos.indexOf('Outside')===0);
          }
          function imageFor(item,live){
            if(!item)return '';
            if(isFillSource(item.kind))return '';
            if(item.kind==='camera')return frame(item.camera,false,cameraVersion(item.camera));
            if(item.kind==='replay'){
              var camera=state.selected>=0?state.selected:(item.camera>=0?item.camera:0);
              var version=Math.round(Number(state.back||0)*10)+'-'+(state.playing?'1':'0')+'-'+camera;
              return frame(camera,true,version);
            }
            if(item.kind==='preview'){
              var base='/api/camera-wall/layout?w=640&display='+encodeURIComponent(item.display||'')+'&v='+visualVersion();
              return item.layout?base+'&layout='+encodeURIComponent(item.layout):base;
            }
            if(item.kind==='audience')return '/watch.png?w=640&display='+encodeURIComponent(item.display||'')+'&v='+visualVersion();
            return '';
          }
          // The desktop wall's border look: gap thickness, colour behind the tiles, or a photo
          // behind the tiles that shows through the gaps as the border.
          function applyWallStyle(){
            if(!state)return;
            var hasStyle=state.multiviewBorderThickness!=null||state.multiviewBorderColor!=null||state.multiviewBorderImage!=null;
            if(!hasStyle){wall.style.gap='';wall.style.backgroundImage='';wall.style.backgroundColor='';wall.classList.remove('borderless');return;}
            var gap=Number(state.multiviewBorderThickness);
            if(!isFinite(gap))gap=4;
            gap=Math.max(0,Math.min(64,Math.round(gap*10)/10));
            wall.style.gap=gap+'px';
            var image=String(state.multiviewBorderImage||'');
            if(image){
              wall.style.backgroundImage='url("'+image.replace(/["\\]/g,function(c){return '%'+c.charCodeAt(0).toString(16);})+'")';
              wall.style.backgroundSize='cover';wall.style.backgroundPosition='center';wall.style.backgroundRepeat='no-repeat';
              wall.style.backgroundColor='#000000';
            }else{
              wall.style.backgroundImage='none';
              wall.style.backgroundColor=cssColor(state.multiviewBorderColor,'#070a0e');
            }
            wall.classList.add('borderless');
          }
          function renderWall(){
            applyWallStyle();
            var items=useTiles()?state.tiles:state.cameras.map(function(c){return {kind:'camera',label:c.label,camera:c.index};});
            var gridItems=items.filter(function(item){return !isBottomText(item);});
            var bannerItems=items.filter(isBottomText);
            var labelFont=fontCss(state.multiviewLabelFont), labelSize=Number(state.multiviewLabelSize), labelPos=labelPosition();
            if(!isFinite(labelSize)||labelSize<=0)labelSize=22;
            var sig=String(labelFont)+'|'+labelSize+'|'+labelPos+'|'+items.map(function(item){var fi=String(item.fillImage||'');return item.kind+'|'+item.label+'|'+(item.name||'')+'|'+(item.camera==null?'':item.camera)+'|'+(item.display||'')+'|'+(item.layout||'')+'|'+(item.text||'')+'|'+(item.textColor||'')+'|'+(item.textSize||0)+'|'+(item.textBold?'1':'0')+'|'+(item.textBackground||'')+'|'+(item.textFont||'')+'|'+(item.textBottom?'1':'0')+'|'+(item.textTimecode?'1':'0')+'|'+(item.textTimecodeFormat||'')+'|'+(item.showTimecode?'1':'0')+'|'+(item.textReplayFill==null?'':item.textReplayFill)+'|'+(item.fillColor||'')+'|'+fi.length+'|'+fi.slice(-24);}).join('~');
            if(sig!==signature||wall.children.length!==gridItems.length||banner.children.length!==bannerItems.length){signature=sig;wall.innerHTML='';banner.innerHTML='';imageNodes={};
              if(!gridItems.length&&!bannerItems.length){wall.innerHTML='<div class="empty">No cameras or layout tiles.<br>Add them in the ScorePlus Media tab or Multiview editor.</div>';}
              gridItems.forEach(function(item){
                var index=items.indexOf(item);
                var tile=document.createElement('div');tile.className='tile'+(item.kind==='blank'?' blank':'');tile.dataset.index=String(index);
                applyLabelPosition(tile,labelPos);
                var isText=item.kind==='text', img=null, incoming=null, media=null;
                if(!isText){
                  media=document.createElement('div');media.className='media';tile.appendChild(media);
                  if(item.kind==='blank')fillBackground(media,item);
                }
                if(isText){
                  tile.classList.add('text');
                  var textDiv=document.createElement('div');textDiv.className='texttile';
                  styleText(textDiv,item,'clamp(16px,6vmin,64px)');
                  tile.style.background=cssColor(item.textBackground,'#000000');
                  tile.appendChild(textDiv);
                }
                if(!isText&&item.kind!=='blank'&&!isFillSource(item.kind)){img=document.createElement('img');img.alt=item.label||'';incoming=document.createElement('img');incoming.alt='';incoming.style.display='none';media.appendChild(img);media.appendChild(incoming);}
                if(!isText&&isFillSource(item.kind)){tile.classList.add('blank');fillBackground(media,item);}
                var name=document.createElement('div');name.className='name';name.textContent=tileName(item);name.style.fontSize=labelSize+'px';if(labelFont)name.style.fontFamily=labelFont;tile.appendChild(name);
                tile.addEventListener('click',function(){
                  if(useTiles()){tileIndex=index;renderWall();}
                  else act({a:'select',index:item.camera});
                });
                tile.addEventListener('dblclick',function(){
                  if(useTiles()){tileIndex=index;expanded=true;showBig();}
                  else {act({a:'select',index:item.camera});expanded=true;showBig();}
                });
                wall.appendChild(tile);imageNodes[index]={tile:tile,imgs:isText?[]:[img,incoming],active:0,src:'',name:name,item:item};
              });
              // Text docked to the bottom is a strip under the grid, not a tile cell. Several
              // bottom tiles share a row (tile order left to right) and wrap below when the wall
              // has fewer columns than bottom tiles; one tile stays full width.
              bannerItems.forEach(function(item){
                var strip=document.createElement('div');strip.className='bannerStrip';
                styleText(strip,item,'clamp(18px,5vmin,56px)');
                banner.appendChild(strip);
              });
            }
            layoutBanner();
            items.forEach(function(item,index){
              var node=imageNodes[index];if(!node)return;
              node.tile.classList.toggle('selected',useTiles()?index===tileIndex:item.camera===state.selected);
              node.name.style.display=labelVisible()&&tileName(item)?'block':'none';
              if(node.imgs&&node.imgs.length&&node.imgs[0]&&node.imgs[1]&&item.kind!=='blank'&&!isFillSource(item.kind)){
                var next=imageFor(item);
                if(node.src!==next){
                  node.src=next;
                  // Load into the hidden layer and swap only after it decodes. Replacing the visible
                  // image directly left a black frame between the old and new JPEGs.
                  var front=node.imgs[node.active], back=node.imgs[1-node.active];
                  back.onload=function(){back.style.display='block';front.style.display='none';node.active=1-node.active;back.onload=null;};
                  back.onerror=function(){back.onload=null;};
                  back.src=next;
                }
              }
            });
          }
          function showBig(){
            wall.classList.toggle('hidden',expanded);big.classList.toggle('open',expanded);
            document.getElementById('sub').textContent=expanded?'ARROWS CHANGE CAMERA · ENTER / ESC WALL':'ARROWS SELECT · ENTER ENLARGE · ESC WALL';
          }
          function renderBig(){
            if(!expanded)return;
            var item=useTiles()?(state.tiles[tileIndex]||null):null;
            var camera=state.cameras.find(function(x){return x.index===state.selected;})||null;
            var bigLabel=item?tileName(item):(camera?camera.label:'No camera');
            bigname.textContent=bigLabel;bigname.style.display=labelVisible()&&bigLabel?'block':'none';
            var bigLabelSize=Number(state.multiviewLabelSize);if(!isFinite(bigLabelSize)||bigLabelSize<=0)bigLabelSize=22;
            bigname.style.fontSize=bigLabelSize+'px';var bigLabelFont=fontCss(state.multiviewLabelFont);if(bigLabelFont)bigname.style.fontFamily=bigLabelFont;
            applyLabelPosition(bigpix,labelPosition());
            var src=item?imageFor(item,true):(camera?frame(camera.index,supportsReplay,cameraVersion(camera.index)):'');
            bigpix.style.backgroundImage='none';bigpix.style.backgroundColor='#000';
            bigmedia.style.backgroundImage='none';bigmedia.style.backgroundColor='#000';
            if(item&&item.kind==='text'){
              bigimg.style.display='none';
              bigempty.style.cssText='position:absolute;inset:0;display:flex;align-items:center;justify-content:center;text-align:center;padding:24px;white-space:pre-wrap;line-height:1.1;';
              styleText(bigempty,item,'clamp(20px,7vmin,84px)');
            }else if(item&&(item.kind==='blank'||isFillSource(item.kind))){
              bigimg.style.display='none';bigempty.style.cssText='';bigempty.__tcItem=null;bigempty.textContent='';bigempty.style.display='none';fillBackground(bigmedia,item);
            }else if(src){bigimg.getAttribute('src')!==src&&(bigimg.src=src);bigimg.style.display='block';bigempty.style.display='none';bigempty.__tcItem=null;}
            else{bigimg.style.display='none';bigempty.style.cssText='';bigempty.__tcItem=null;bigempty.textContent='Select a tile, then press Enter.';bigempty.style.display='block';}
            if(!supportsReplay)return;
            var game=state.gameClock||'--:--',playClock=state.playClock||':--',stoppage=state.stoppage||'0:00';
            meta.textContent='GAME '+game+'   ·   PLAY '+playClock+(state.hasStoppage?'   ·   STOPPAGE '+stoppage:'')+'   ·   '+(state.period||'');
            metabold.textContent=state.hasReplay?(state.back<0.15?'LIVE EDGE':Math.round(state.back)+'s BACK'):'WAITING FOR RECORDING';
            var windowSeconds=state.windowSeconds||120;
            windowLabel.textContent=windowSeconds%60===0?(windowSeconds/60)+' MIN':windowSeconds+' SEC';
            if(!scrubbing){scrub.max=Math.max(1,windowSeconds);scrub.value=Math.min(Number(state.back||0),Number(scrub.max));}
            play.textContent=state.playing?'Pause':'Play';
            stoppageRow.style.display=state.hasStoppage?'flex':'none';
            stoppageValue.textContent=stoppage;
            stoppageToggle.textContent=state.stoppageRunning?'Stop':'Start';
          }
          function render(){renderWall();renderBig();labels.checked=state.showLabels!==false;
            var count=useTiles()?state.tiles.length:state.cameras.length;
            status.textContent='Connected · '+count+(useTiles()?' tile':' camera')+(count===1?'':'s')+' · click a tile or use the arrow keys';
          }
          function tick(){fetch(q('/api/camera-wall'),{cache:'no-store'}).then(function(r){return r.ok?r.json():null;}).then(function(s){if(!s)return;state=s;if(!useTiles())selected=s.selected;render();}).catch(function(){status.textContent='Waiting for ScorePlus…';}).then(function(){setTimeout(tick,600);});}
          function moveCamera(dx,dy){
            var cameras=state.cameras||[];if(!cameras.length)return;
            var index=Math.max(0,cameras.findIndex(function(c){return c.index===state.selected;}));
            var columns=gridColumns();
            if(dy){var row=Math.floor(index/columns)+dy;index=Math.min(Math.max(0,row)*columns+(index%columns),cameras.length-1);}
            if(dx)index=Math.max(0,Math.min(cameras.length-1,index+dx));
            act({a:'select',index:cameras[index].index});
          }
          function moveTile(dx,dy){
            var tiles=state.tiles||[];if(!tiles.length)return;
            var index=Math.max(0,Math.min(tileIndex,tiles.length-1)),columns=gridColumns();
            if(dy){var row=Math.floor(index/columns)+dy;index=Math.min(Math.max(0,row)*columns+(index%columns),tiles.length-1);}
            if(dx)index=Math.max(0,Math.min(tiles.length-1,index+dx));
            tileIndex=index;renderWall();
          }
          function parseGesture(text){
            var parts=String(text||'').split('+');if(!parts.length)return null;
            var gesture={key:parts.pop(),ctrl:false,shift:false,alt:false,win:false};
            parts.forEach(function(part){var p=part.toLowerCase();if(p==='ctrl'||p==='control')gesture.ctrl=true;else if(p==='shift')gesture.shift=true;else if(p==='alt')gesture.alt=true;else if(p==='win'||p==='windows')gesture.win=true;});
            return gesture;
          }
          function eventKey(e){
            var names={ArrowLeft:'Left',ArrowRight:'Right',ArrowUp:'Up',ArrowDown:'Down',Escape:'Esc',' ':'Space',Enter:'Enter'};
            return names[e.key]||(e.key.length===1?e.key.toUpperCase():e.key);
          }
          function boundAction(e){
            var key=eventKey(e),bindings=state.bindings||{};
            for(var id in bindings){
              var g=parseGesture(bindings[id]);if(!g)continue;
              if(g.key.toLowerCase()!==key.toLowerCase())continue;
              if(g.ctrl!==e.ctrlKey||g.shift!==e.shiftKey||g.alt!==e.altKey||g.win!==e.metaKey)continue;
              return id;
            }
            return '';
          }
          function handleAction(id){
            if(id.indexOf('camera.')===0){
              if(id==='camera.left')useTiles()?moveTile(-1,0):moveCamera(-1,0);
              else if(id==='camera.right')useTiles()?moveTile(1,0):moveCamera(1,0);
              else if(id==='camera.up')useTiles()?moveTile(0,-1):moveCamera(0,-1);
              else if(id==='camera.down')useTiles()?moveTile(0,1):moveCamera(0,1);
              else if(id==='camera.enter'){expanded=!expanded;showBig();}
              else if(id==='camera.back'){expanded=false;showBig();}
              return;
            }
            if(!supportsReplay)return;
            if(id==='replay.back')act({a:'step',delta:'2'});
            else if(id==='replay.forward')act({a:'step',delta:'-2'});
            else if(id==='replay.live'){act({a:'seek',back:'0'});act({a:'pause'});}
            else if(id==='replay.start')act({a:'seek',back:String(state.depth||0)});
            else if(id==='replay.playpause')act({a:'toggle'});
          }
          labels.addEventListener('change',function(){act({a:'labels',value:labels.checked?'1':'0'});});
          window.addEventListener('resize',layoutBanner);
          document.addEventListener('keydown',function(e){
            if(['INPUT','TEXTAREA','SELECT'].indexOf(document.activeElement.tagName)>=0)return;
            var action=boundAction(e);
            // Only consume bindings this page can actually run. Swallowing a console binding here
            // made Enter (and the arrow keys) stop working when one of them shared the same key.
            if(action&&(action.indexOf('camera.')===0||(supportsReplay&&action.indexOf('replay.')===0))){handleAction(action);e.preventDefault();return;}
            if(useTiles()){
              if(e.key==='ArrowLeft'){moveTile(-1,0);e.preventDefault();}
              else if(e.key==='ArrowRight'){moveTile(1,0);e.preventDefault();}
              else if(e.key==='ArrowUp'){moveTile(0,-1);e.preventDefault();}
              else if(e.key==='ArrowDown'){moveTile(0,1);e.preventDefault();}
              else if(e.key==='Enter'){expanded=!expanded;showBig();e.preventDefault();}
              else if(e.key==='Escape'){expanded=false;showBig();}
              return;
            }
            if(supportsReplay){
              if(e.key==='ArrowLeft'){moveCamera(-1,0);e.preventDefault();}
              else if(e.key==='ArrowRight'){moveCamera(1,0);e.preventDefault();}
              else if(e.key==='ArrowUp'){moveCamera(0,-1);e.preventDefault();}
              else if(e.key==='ArrowDown'){moveCamera(0,1);e.preventDefault();}
              else if(e.key==='Enter'){expanded=!expanded;showBig();e.preventDefault();}
              else if(e.key==='Escape'){expanded=false;showBig();}
              else if(e.key==='a'||e.key==='A'){act({a:'step',delta:'2'});e.preventDefault();}
              else if(e.key==='d'||e.key==='D'){act({a:'step',delta:'-2'});e.preventDefault();}
              else if(e.key==='w'||e.key==='W'){act({a:'seek',back:'0'});act({a:'pause'});e.preventDefault();}
              else if(e.key==='s'||e.key==='S'){act({a:'seek',back:String(state.depth||0)});e.preventDefault();}
            }
          });
          document.getElementById('back15').addEventListener('click',function(){act({a:'step',delta:'15'});});
          document.getElementById('back5').addEventListener('click',function(){act({a:'step',delta:'5'});});
          document.getElementById('fwd5').addEventListener('click',function(){act({a:'step',delta:'-5'});});
          document.getElementById('fwd15').addEventListener('click',function(){act({a:'step',delta:'-15'});});
          document.getElementById('live').addEventListener('click',function(){act({a:'seek',back:'0'});act({a:'pause'});});
          play.addEventListener('click',function(){act({a:'toggle'});});
          stoppageToggle.addEventListener('click',function(){act({a:'stoppage',value:'toggle'});});
          document.getElementById('stoppageReset').addEventListener('click',function(){act({a:'stoppage',value:'reset'});});
          scrub.addEventListener('input',function(){scrubbing=true;clearTimeout(seekTimer);var value=scrub.value;seekTimer=setTimeout(function(){act({a:'seek',back:value});scrubbing=false;},90);});
          setInterval(refreshTimecodes,100);
          tick();
        })();</script></body></html>
        """;
}
