using System.Globalization;
using System.Text.Json;

namespace SteamRelink;

/// <summary>
/// Builds the JavaScript payloads injected into Steam's own CEF pages:
///   - variant "main"    -> Steam main window (Steam target)
///   - variant "friends" -> Friends List window (好友列表 / Friends List target)
/// The overlay lives in a closed-off shadow root with fixed positioning in the top-right
/// corner of each window (same area as the user-marked red boxes).
/// Left click asks SteamRelink to reconnect; right click asks it to show the same context menu as the tray icon.
/// Three monochrome icons are bundled in the DOM (Yagi antenna / lightning / refresh arrows); the
/// active style is switched through button[data-icon] so settings changes apply without re-injecting.
/// On the Friends List page the overlay tracks the height of Steam's offline banner (.ConnectionTrouble)
/// so it shifts down together with the whole friends list while the banner is shown.
/// </summary>
internal static class OverlayScripts
{
    public const string MainVariant = "main";
    public const string FriendsVariant = "friends";
    public const int ScriptVersion = 10;

    private const string SyncTemplate = """
(()=>{const CFG={variant:__VARIANT__,port:__PORT__,token:__TOKEN__,visible:__VISIBLE__,phase:__PHASE__,style:__STYLE__,reconnectTtl:__RECON_TTL__,html:__HTML__};try{
if(!(window.__steamRelinkOverlay&&window.__steamRelinkOverlay.version===__SCRIPT_VER__&&document.getElementById('steamrelink-overlay-host'))){
  try{const oldApi=window.__steamRelinkOverlay;if(oldApi&&typeof oldApi.destroy==='function')oldApi.destroy();const old=document.getElementById('steamrelink-overlay-host');if(old)old.remove();}catch(e){}
  try{delete window.__steamRelinkOverlay;}catch(e){}
  const host=document.createElement('div');host.id='steamrelink-overlay-host';
  const isFriends=CFG.variant==='friends';
  const baseTop=isFriends?35:39;
  host.style.setProperty('position','fixed','important');
  host.style.setProperty('top',baseTop+'px','important');
  host.style.setProperty('right',isFriends?'14px':'8px','important');
  host.style.setProperty('z-index','2147483000','important');
  host.style.setProperty('pointer-events','auto','important');
  host.style.setProperty('-webkit-app-region','no-drag','important');
  const shadow=host.attachShadow({mode:'open'});
  shadow.innerHTML=CFG.html;
  const button=shadow.querySelector('button');
  const label=shadow.querySelector('.sr-label');
  let lastClick=0;
  async function req(path,timeoutMs){
    if(!api||!api.cfg.port||!api.cfg.token)return false;
    const ctl=new AbortController();
    const t=setTimeout(()=>{try{ctl.abort();}catch(e){}},timeoutMs||1800);
    try{
      const r=await fetch('http://127.0.0.1:'+api.cfg.port+path+'?token='+encodeURIComponent(api.cfg.token),{cache:'no-store',signal:ctl.signal});
      return !!(r&&r.ok);
    }catch(e){return false;}finally{clearTimeout(t);}
  }
  function applyPhase(p){const titles={online:'Steam 已连接 · 左键重连，右键打开菜单',disconnected:'Steam 已断开 · 左键重新连接，右键打开菜单',reconnecting:'正在重新连接 Steam…（右键打开菜单）'};button.dataset.phase=p;button.title=titles[p]||titles.online;}
  // Single helper that keeps BOTH cfg.phase and DOM dataset.phase in sync; never diverge.
  function setPhase(p){if(api)api.cfg.phase=p;applyPhase(p);}
  function renderBackendBadge(){const offline=!api||api.backendOnline===false;button.dataset.backend=offline?'offline':'online';if(offline){button.title='SteamRelink 后台未运行或未响应 · 请重新启动 SteamRelink';return;}const titles={online:'Steam 已连接 · 左键重连，右键打开菜单',disconnected:'Steam 已断开 · 左键重新连接，右键打开菜单',reconnecting:'正在重新连接 Steam…（右键打开菜单）'};button.title=titles[button.dataset.phase]||titles.online;}
  function dropStaleReconnect(){if(button.dataset.phase==='reconnecting'){if(api)api.reconnectDeadline=0;setPhase('disconnected');}renderBackendBadge();}
  button.addEventListener('click',ev=>{if(ev.button!==0)return;ev.preventDefault();ev.stopPropagation();
    const now=Date.now();
    if(api&&api.reconnectDeadline>0&&now>api.reconnectDeadline)dropStaleReconnect();
    if(now-lastClick<700)return;lastClick=now;
    // Optimistic short provisional phase ONLY; confirmed immediately by the actual /reconnect HTTP result.
    if(api){api.reconnectDeadline=now+4000;api.backendOnline=true;}
    setPhase('reconnecting');renderBackendBadge();
    req('/reconnect',2000).then(ok=>{
      if(!api)return;
      if(ok){api.lastSeenAlive=Date.now();api.backendOnline=true;if(button.dataset.phase==='reconnecting')api.reconnectDeadline=Date.now()+20000;}
      else{api.backendOnline=false;dropStaleReconnect();}
      renderBackendBadge();
    });
  });
  button.addEventListener('contextmenu',ev=>{ev.preventDefault();ev.stopPropagation();if(api)req('/menu',1800);});
  let layoutTimer=0,layoutInterval=0,layoutObserver=null,resizeHandler=null,lastTop=-1;
  function calcFriendsShift(){
    if(!isFriends)return 0;
    let shift=0;
    try{
      const banner=document.querySelector('.ConnectionTrouble');
      if(banner){const r=banner.getBoundingClientRect();if(r.height>0)shift=r.height;}
      const main=document.querySelector('.chat_main');
      const flex=main&&main.querySelector('.chat_main_flex');
      if(main&&flex){const delta=flex.getBoundingClientRect().top-main.getBoundingClientRect().top;if(delta>shift&&delta<200)shift=delta;}
    }catch(e){}
    return shift>0.5?shift:0;
  }
  function applyLayout(){
    const top=baseTop+(isFriends?calcFriendsShift():0);
    if(Math.abs(top-lastTop)<0.01)return;
    lastTop=top;
    host.style.setProperty('top',top.toFixed(2)+'px','important');
  }
  function scheduleLayout(){
    if(layoutTimer)return;
    layoutTimer=setTimeout(()=>{layoutTimer=0;applyLayout();},40);
  }
  if(isFriends){
    resizeHandler=()=>scheduleLayout();
    window.addEventListener('resize',resizeHandler);
    try{layoutObserver=new MutationObserver(scheduleLayout);layoutObserver.observe(document.documentElement,{childList:true,subtree:true});}catch(e){}
    layoutInterval=setInterval(applyLayout,250);
  }
  applyLayout();
  const api={version:__SCRIPT_VER__,host,button,reconnectDeadline:0,lastSeenAlive:Date.now(),backendOnline:true,cfg:{variant:CFG.variant,port:CFG.port,token:CFG.token,visible:!!CFG.visible,phase:CFG.phase||'online',style:CFG.style||'yagi'},isVisible(){return !!this.cfg.visible;},
    update(next){Object.assign(this.cfg,next);this.lastSeenAlive=Date.now();this.backendOnline=true;this.reconnectDeadline=this.cfg.phase==='reconnecting'?Date.now()+Math.max(1000,this.cfg.reconnectTtl||20000):0;const show=!!this.cfg.visible;host.style.setProperty('display',show?'block':'none','important');button.style.setProperty('display',show?'flex':'none','important');applyPhase(this.cfg.phase||'online');button.dataset.icon=this.cfg.style||'yagi';renderBackendBadge();applyLayout();if(label)label.textContent='回连';},
    destroy(){try{if(layoutTimer)clearTimeout(layoutTimer);if(layoutInterval)clearInterval(layoutInterval);if(watchdogTimer)clearInterval(watchdogTimer);if(heartbeatTimer)clearInterval(heartbeatTimer);if(layoutObserver)layoutObserver.disconnect();if(resizeHandler)window.removeEventListener('resize',resizeHandler);host.remove();}catch(e){}try{delete window.__steamRelinkOverlay;}catch(e){}}
  };
  function checkDeadline(){
    try{
      // Check the ACTUAL displayed phase on the button (never only cfg.phase, which could diverge).
      if(button.dataset.phase==='reconnecting'){
        if(api.reconnectDeadline>0&&Date.now()>api.reconnectDeadline){api.reconnectDeadline=0;setPhase('disconnected');}
        if(!api.backendOnline){api.reconnectDeadline=0;setPhase('disconnected');}
      }
      // Timer throttling in hidden pages can delay periodic checks; if long since last contact, re-probe on activity.
      if(Date.now()-api.lastSeenAlive>15000)heartbeat();
      renderBackendBadge();
    }catch(e){}
  }
  let hbBusy=false;
  async function heartbeat(){
    if(hbBusy||!api)return;hbBusy=true;
    try{
      const ok=await req('/health',1800);
      const now=Date.now();
      if(ok){api.lastSeenAlive=now;api.backendOnline=true;if(api.cfg.visible&&host.style.display==='none'&&button.dataset.backend==='offline')host.style.setProperty('display','block','important');}
      else if(now-api.lastSeenAlive>10000){api.backendOnline=false;dropStaleReconnect();if(now-api.lastSeenAlive>30000)host.style.setProperty('display','none','important');}
      renderBackendBadge();
    }finally{hbBusy=false;}
  }
  const watchdogTimer=setInterval(checkDeadline,1000);
  const heartbeatTimer=setInterval(heartbeat,5000);
  button.addEventListener('pointerenter',checkDeadline);
  button.addEventListener('focus',checkDeadline);
  window.__steamRelinkOverlay=api;
  document.documentElement.appendChild(host);
}
const api=window.__steamRelinkOverlay;api.update(CFG);return JSON.stringify({ok:true,visible:api.isVisible(),version:api.version,style:api.cfg.style,top:api.host.style.top});
}catch(e){return JSON.stringify({ok:false,error:String(e)})}})()
""";

    private const string CleanupScript = """
(()=>{try{if(window.__steamRelinkOverlay){try{window.__steamRelinkOverlay.destroy();}catch(e){}}const h=document.getElementById('steamrelink-overlay-host');if(h)h.remove();try{delete window.__steamRelinkOverlay;}catch(e){}return 'ok';}catch(e){return String(e)}})()
""";

    private const string OverlayCss = """
<style>
  :host { all: initial; }
  * { box-sizing: border-box; }
  button {
    all: unset;
    display: flex; align-items: center; justify-content: center; gap: 5px;
    height: 30px; padding: 0 9px 0 7px; border-radius: 8px;
    background: linear-gradient(180deg, rgba(31,48,68,.96), rgba(20,31,45,.96));
    border: 1px solid rgba(102,192,244,.55);
    color: #d7e9f7;
    font: 600 12px/1 "Microsoft YaHei UI", "Segoe UI", "Microsoft YaHei", sans-serif;
    cursor: pointer; user-select: none; white-space: nowrap;
    transition: transform .12s ease, background .12s ease, border-color .12s ease;
    -webkit-app-region: no-drag;
  }
  button:hover {
    background: linear-gradient(180deg, rgba(42,71,94,.98), rgba(27,44,62,.98));
    border-color: #66c0f4;
  }
  button:active { transform: scale(.95); }
  button:focus-visible { outline: 2px solid #66c0f4; outline-offset: 1px; }
  svg { width: 16px; height: 16px; flex: 0 0 auto; color: #66c0f4; }
  .ic { display: none; }
  button[data-icon="yagi"] .ic-yagi,
  button[data-icon="lightning"] .ic-lightning,
  button[data-icon="refresh"] .ic-refresh { display: block; }
  button[data-phase="disconnected"] { border-color: rgba(245,166,35,.85); color: #ffe0a8; }
  button[data-phase="disconnected"] svg { color: #f5a623; }
  button[data-phase="reconnecting"] { border-color: rgba(245,166,35,.85); color: #ffe0a8; }
  button[data-phase="reconnecting"] svg { color: #f5a623; animation: sr-pulse .8s ease-in-out infinite alternate; }
  button[data-backend="offline"] { border-color: rgba(150,160,175,.5); color: #aeb8c4; }
  button[data-backend="offline"] svg { color: #8f9baa; animation: none; }
  @keyframes sr-pulse { from { opacity: .45; } to { opacity: 1; } }
  button.compact { width: 30px; height: 28px; padding: 0; border-radius: 7px; }
</style>
""";

    private static string BuildHtml(string variant)
    {
        if (variant == FriendsVariant)
        {
            return OverlayCss + "\n" +
                   "<button type=\"button\" class=\"sr-btn compact\" aria-label=\"SteamRelink：左键重新连接 Steam，右键打开菜单\">" +
                   OverlayIconFactory.AllSvgMarkup + "</button>";
        }

        return OverlayCss + "\n" +
               "<button type=\"button\" class=\"sr-btn\" aria-label=\"SteamRelink：左键重新连接 Steam，右键打开菜单\">" +
               OverlayIconFactory.AllSvgMarkup + "<span class=\"sr-label\">回连</span></button>";
    }

    public static string BuildSyncScript(string variant, int port, string token, bool visible, string phase, OverlayIconStyle iconStyle, int reconnectTtlMs = 20000)
    {
        return SyncTemplate
            .Replace("__SCRIPT_VER__", ScriptVersion.ToString(CultureInfo.InvariantCulture))
            .Replace("__VARIANT__", JsonSerializer.Serialize(variant))
            .Replace("__PORT__", port.ToString(CultureInfo.InvariantCulture))
            .Replace("__TOKEN__", JsonSerializer.Serialize(token))
            .Replace("__VISIBLE__", visible ? "true" : "false")
            .Replace("__PHASE__", JsonSerializer.Serialize(phase))
            .Replace("__STYLE__", JsonSerializer.Serialize(OverlayIconFactory.CssKey(iconStyle)))
            .Replace("__RECON_TTL__", Math.Max(1000, reconnectTtlMs).ToString(CultureInfo.InvariantCulture))
            .Replace("__HTML__", JsonSerializer.Serialize(BuildHtml(variant)));
    }

    public static string Cleanup => CleanupScript;
}