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
/// </summary>
internal static class OverlayScripts
{
    public const string MainVariant = "main";
    public const string FriendsVariant = "friends";
    public const int ScriptVersion = 4;

    private const string SyncTemplate = """
(()=>{const CFG={variant:__VARIANT__,port:__PORT__,token:__TOKEN__,visible:__VISIBLE__,phase:__PHASE__,html:__HTML__};try{
if(!(window.__steamRelinkOverlay&&window.__steamRelinkOverlay.version===4&&document.getElementById('steamrelink-overlay-host'))){
  try{const old=document.getElementById('steamrelink-overlay-host');if(old)old.remove();}catch(e){}
  try{delete window.__steamRelinkOverlay;}catch(e){}
  const host=document.createElement('div');host.id='steamrelink-overlay-host';
  const isFriends=CFG.variant==='friends';
  host.style.setProperty('position','fixed','important');
  host.style.setProperty('top',isFriends?'35px':'39px','important');
  host.style.setProperty('right',isFriends?'14px':'8px','important');
  host.style.setProperty('z-index','2147483000','important');
  host.style.setProperty('pointer-events','auto','important');
  host.style.setProperty('-webkit-app-region','no-drag','important');
  const shadow=host.attachShadow({mode:'open'});
  shadow.innerHTML=CFG.html;
  const button=shadow.querySelector('button');
  const label=shadow.querySelector('.sr-label');
  let lastClick=0;
  function ping(path){if(api.cfg.port&&api.cfg.token){try{fetch('http://127.0.0.1:'+api.cfg.port+path+'?token='+encodeURIComponent(api.cfg.token),{mode:'no-cors',cache:'no-store'}).catch(()=>{});}catch(e){}}}
  button.addEventListener('click',ev=>{if(ev.button!==0)return;ev.preventDefault();ev.stopPropagation();
    const now=Date.now();if(now-lastClick<700)return;lastClick=now;
    ping('/reconnect');
    button.dataset.phase='reconnecting';button.title='正在重新连接 Steam…（右键打开菜单）';
  });
  button.addEventListener('contextmenu',ev=>{ev.preventDefault();ev.stopPropagation();ping('/menu');});
  const api={version:4,host,button,cfg:{variant:CFG.variant,port:CFG.port,token:CFG.token,visible:!!CFG.visible,phase:CFG.phase||'online'},isVisible(){return !!this.cfg.visible;},
    update(next){Object.assign(this.cfg,next);const show=!!this.cfg.visible;host.style.setProperty('display',show?'block':'none','important');button.style.setProperty('display',show?'flex':'none','important');button.dataset.phase=this.cfg.phase||'online';const titles={online:'Steam 已连接 · 左键重连，右键打开菜单',disconnected:'Steam 已断开 · 左键重新连接，右键打开菜单',reconnecting:'正在重新连接 Steam…（右键打开菜单）'};button.title=titles[this.cfg.phase]||titles.online;if(label)label.textContent='回连';},
    destroy(){try{host.remove();}catch(e){}try{delete window.__steamRelinkOverlay;}catch(e){}}
  };
  window.__steamRelinkOverlay=api;
  document.documentElement.appendChild(host);
}
const api=window.__steamRelinkOverlay;api.update(CFG);return JSON.stringify({ok:true,visible:api.isVisible(),version:api.version});
}catch(e){return JSON.stringify({ok:false,error:String(e)})}})()
""";

    private const string CleanupScript = """
(()=>{try{if(window.__steamRelinkOverlay){try{window.__steamRelinkOverlay.destroy();}catch(e){}}const h=document.getElementById('steamrelink-overlay-host');if(h)h.remove();try{delete window.__steamRelinkOverlay;}catch(e){}return 'ok';}catch(e){return String(e)}})()
""";

    private const string IconSvg = """
<svg viewBox="0 0 24 24" fill="currentColor" stroke="currentColor" stroke-width="1.1" stroke-linejoin="round" aria-hidden="true">
  <path d="M14.2 2.9 6.1 13.2h5.2L9.3 21.1 17.9 10.3h-5.5z"/>
</svg>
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
  button[data-phase="disconnected"] { border-color: rgba(245,166,35,.85); color: #ffe0a8; }
  button[data-phase="disconnected"] svg { color: #f5a623; }
  button[data-phase="reconnecting"] { border-color: rgba(245,166,35,.85); color: #ffe0a8; }
  button[data-phase="reconnecting"] svg { color: #f5a623; animation: sr-pulse .8s ease-in-out infinite alternate; }
  @keyframes sr-pulse { from { opacity: .45; } to { opacity: 1; } }
  button.compact { width: 30px; height: 28px; padding: 0; border-radius: 7px; }
</style>
""";

    private static string BuildHtml(string variant)
    {
        if (variant == FriendsVariant)
        {
            return OverlayCss + "\n" +
                   "<button type=\"button\" class=\"sr-btn compact\" aria-label=\"SteamRelink：左键重新连接 Steam，右键打开菜单\">" + IconSvg + "</button>";
        }

        return OverlayCss + "\n" +
               "<button type=\"button\" class=\"sr-btn\" aria-label=\"SteamRelink：左键重新连接 Steam，右键打开菜单\">" +
               IconSvg + "<span class=\"sr-label\">回连</span></button>";
    }

    public static string BuildSyncScript(string variant, int port, string token, bool visible, string phase)
    {
        return SyncTemplate
            .Replace("__VARIANT__", JsonSerializer.Serialize(variant))
            .Replace("__PORT__", port.ToString(CultureInfo.InvariantCulture))
            .Replace("__TOKEN__", JsonSerializer.Serialize(token))
            .Replace("__VISIBLE__", visible ? "true" : "false")
            .Replace("__PHASE__", JsonSerializer.Serialize(phase))
            .Replace("__HTML__", JsonSerializer.Serialize(BuildHtml(variant)));
    }

    public static string Cleanup => CleanupScript;
}