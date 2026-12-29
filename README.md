# SteamRelink

> Steam 无重启回连工具（独立版）——不关闭游戏、不重启 Steam，断联自动回连，也可以随时一键重连。
>
> GitHub：[Luoxuchan/SteamRelink](https://github.com/Luoxuchan/SteamRelink) · 许可：[MIT](LICENSE) · 最新发布：[Releases](https://github.com/Luoxuchan/SteamRelink/releases)

SteamRelink 是一个独立的 Windows 托盘小程序（不是 Steam 插件，不依赖 Millennium / Decky）。
当 Steam 网络断开、主界面下方显示“无连接”、好友与聊天显示“已断开连接”，而 Steam 自己的自动重连被 Connect Tokens 限流推迟时，SteamRelink 会检测断联、在 Steam 窗口内显示“回连”悬浮窗，并按设置自动触发 Steam 的重连接口。

程序没有主界面，只常驻系统托盘：通过圆形图标颜色、悬停提示和右键菜单显示状态；仅保留一个可滚动的简约独立设置窗口。

![SteamRelink 设置界面](docs/settings.png)

## 主要功能

- **断联检测 + 自动回连**：每秒轮询 Steam 连接状态（1014 起每轮只拉取一次 CDP 目标列表并并行同步两处悬浮窗，单轮典型耗时由数秒降至毫秒级，托盘/菜单在悬浮窗同步前先更新），断联持续约 2 秒后触发通知并立即尝试回连一次；之后按设定周期重试（15 秒 / 30 秒 / 1 分钟 / 2 分钟 / 5 分钟，默认 30 秒）。每次尝试最多等待 12 秒（刷新代理缓存后 14 秒），恢复在线即判定成功；1014 起新增**最大重连超时 20 秒**（单次连续重连态硬上限）与执行工作超时（16 秒），即使状态在 `Disconnected`/`Waiting` 间抖动也会强制退出重连态回到实时检测结果，杜绝 Steam 已连接却卡在“正在重连”。1015 起悬浮窗脚本升级 v9：统一用 `setPhase` 同步 `cfg.phase` 与按钮 DOM `data-phase`，点击先给 4 秒临时乐观期限，只有本地回调 `/reconnect` 真正返回 HTTP 2xx 才续期到 20 秒；看门狗直接检查按钮实际的 `dataset.phase`，并新增每 5 秒 `/health` 心跳与离线样式/提示——即使后台进程被结束，悬浮窗也会立即退出假重连态并提示后台未运行，不再永久显示“正在重新连接 Steam…”。1016 起加入**独立守护进程与双路心跳自愈**：主程序启动时把自身复制为独立文件名 `SteamRelink.Guardian.<构建号>.exe` 并通过 WMI `Win32_Process.Create` 启动守护进程（使守护进程与自动拉起的新主进程均位于沙箱/外部 Job Object 之外，不会因代启动会话被回收而连带终止；按进程名结束 `SteamRelink.exe` 也不会杀掉守护进程）。守护进程监听主进程内核句柄并独立检查 **UI 线程心跳**（4 秒刷新）与**监测循环心跳**：一旦非主动退出（且未置正常退出事件/标记），先清理 Steam 页面残留悬浮窗，再限频自动拉起（15 分钟内最多 5 次防崩溃风暴）；若主程序卡死无响应超阈值也会强制结束并恢复。用户主动退出或自更新走 `ExitApp` 时会置正常退出事件，守护进程确认后直接退出不误拉起；用户点“退出”的清理流程也有 4 秒硬上限，不会卡死。悬浮窗脚本同步升级 v10：后台心跳失联超过 30 秒自动隐藏失联按钮（后台恢复后自动按设置恢复显示），杜绝孤儿按钮残留。
- **关闭系统代理后的下载修复（1007 起，1009 快速重做为非挂起约 2.4 秒刷新）**：如果 Steam 是在系统代理开启时启动的，之后关闭系统代理去直连下载/更新，Steam 会缓存旧代理（例如 `127.0.0.1:7897`）导致显示“无互联网连接”。1009 起彻底放弃 `test_os_suspend`/`test_resume`（实测会主动断开当前已连接的 CM 并触发新的重连冷却）与后台驻留假代理：改为极短探测窗口内两次 `Network.ForceRefresh()` 触发非挂起代理重新发现，`finally` 中立即原样恢复注册表；同时新增**系统代理开启 → 关闭（ON→OFF）跳变即时感知**，一旦检测到代理被关闭立即清除失败退避与已完成标记并触发一轮自动回连，好友在线状态不再无谓等待数十秒；若 Steam 原生重连仍在冷却或 Connect Tokens 限流中，会读取 `connection_log.txt` 剩余等待时间并避开重复 `Reconnect()` 调用，防止耗尽 Connect Tokens 被推迟数分钟。
- **Steam 内悬浮窗**：在 Steam 主窗口与好友列表的内部右上角显示“回连”悬浮窗，点击立即执行一次回连。显示方式按窗口独立设置，设置页分为 **Steam 主界面 / 好友界面** 两列，每列选项顺序为 **永不显示 / 断联时显示 / 常驻显示**；默认 **主界面断联时显示、好友界面常驻显示**。
  - 左键点击：立即执行一次回连；
  - 右键点击：弹出与托盘图标完全相同的右键菜单（可打开设置、立即重连、查看构建版本等）；
  - 图标风格可在设置页选择 **八木天线（默认）/ 闪电 / 刷新按钮（两个旋转箭头）**，两个窗口共用同一图标风格，点击卡片即时切换，无需重新注入；
  - 好友列表顶部出现 Steam 离线提醒横幅时，好友界面悬浮窗跟随整个好友列表同步下移相同距离，横幅消失后自动复位；
  - 全部图标与按钮样式均为单色平面风格，**无外发光 / 投影 / 文字阴影**。
- **纯托盘运行**：取消主窗口，仅保留托盘图标与右键菜单；左键双击托盘图标或再次运行 exe 可打开设置窗口。可在设置中隐藏托盘图标（主界面或好友界面至少一个悬浮窗为「常驻显示」时允许开启）。
- **紧凑设置窗口**：内容区引入滚动条，默认客户区高度 600 逻辑像素（100% 缩放下 600px，150% 缩放下 900px 物理像素），页头和底栏固定；支持鼠标滚轮（整格输入会平滑缓动滚动）以及右侧细滚动条的拖动/点击；窗口带 `WS_EX_COMPOSITED` 合成，快速拖动不拉丝；滚轮仅在指针位于本窗口可见区域时响应，不会穿透遮挡它的前台窗口。
- **圆形多风格图标**：4 种圆形 Steam 风格图标可选，颜色表示连接状态；默认「经典」为抽象的白色八木天线（突出“连接”含义），同时作为 exe、窗口、标题栏和设置页的整个程序默认图标。
- **构建版本号**：托盘/悬浮窗右键菜单、设置窗口标题栏与页脚显示构建版本；首次发布为 **1001**，当前代码构建为 **1016**（GitHub 最新 Release 为 v1.0.1016），以后每次发布构建 +1。
- **默认管理员运行 + 低权限 Steam 启动隔离**：`app.manifest` 声明 `requireAdministrator`（避免修改快捷方式/启动项权限不足，并保证高权限托盘消息与计划任务自启正常）。程序自身提权运行，但启动/重启 Steam 时会先在工作目录外的 `%TEMP%\SteamRelink-launch` 生成带 `-cef-enable-debugging` 的临时快捷方式并交由 `explorer.exe` 代为打开，使 Steam 始终以普通（非管理员）权限运行，避免游戏或系统交互权限异常。
- **启动集成横幅（随内容滚动）**：当 Steam 启动集成未启用时，**每次打开设置窗口**会在内容区顶部展示黄色边框、半透明黄色底色横幅（“启用 Steam 启动集成服务”/“下次启动 SteamRelink 时无需重启 Steam”）。1011 起该横幅与更新横幅都放在可滚动内容区内部，**向下滚动时随页面一起滚上去，不再固定占用页头下方区域**；窗口客户区始终为 600 逻辑像素高（150% 缩放下 900px 物理像素），滚动视口与右侧滚动条高度固定不变。右侧 `[启用]` 无二次确认直接修改并立即隐藏横幅；`[不再提醒]` 隐藏本次会话的横幅并将 `DismissIntegrationBanner=true` 持久保存（仅关闭启动黄色通知，下次打开设置页横幅仍会显示）；底部 `撤销` 成功后重置会话标记与 `DismissIntegrationBanner=false`，横幅立即重新出现并恢复启动黄色通知。程序启动时若启动集成未启用、`DismissIntegrationBanner=false` 且总通知开启，会弹出黄色主题自绘通知卡片，点击跳转打开设置页。
- **GitHub 自动检查更新与一键自动更新（1011 新增）**：
  - 启动后自动在后台请求 GitHub API `releases/latest` 检查新版本（默认每 4 小时复查一次，打开设置页时若距上次检查超过 30 分钟也会触发一次异步检查），不阻塞启动与托盘运行；网络不可用时静默记日志，不打扰用户。
  - 检测到高于当前构建号的新版本时，在设置页顶部展示**更新横幅**（蓝框半透明蓝色卡片，位置就在启动集成横幅的**下方**；若启动集成横幅隐藏则更新横幅自动顶到第一个位置，正文内容整体顺延下移，条幅与设置项绝不重叠）。横幅右侧两个按钮：`[一键更新]`、`[不再提醒此版本]`。
  - **`[不再提醒此版本]`**：只针对当前这个版本号生效（持久保存 `DismissedUpdateVersion` 为 release tag，如 `v1.0.1011`）；同一个版本以后不再弹横幅，但 GitHub 发布更新的版本时依然会正常提醒。
  - **`[一键更新]`**：后台从 GitHub Release 下载 `SteamRelink.exe`（5 分钟超时保护），核对文件大小与发布说明中的 **SHA-256** 哈希；校验通过后启动下载目录中的新版本 EXE 进入 `--apply-update` 独立替换模式并立即退出当前托盘程序（正常清理悬浮窗与托盘）。替换器等待旧进程退出后，将新 EXE 写入目标目录临时文件再原子改名覆盖原路径，并以 `--tray` 重新启动新版本（继承管理员权限、无 UAC 弹窗，也不会与旧实例争单实例锁）。
  - **更新失败回退 `[手动更新]`**：若点击一键更新后无法正常连接 GitHub 服务器、下载返回非成功 HTTP、下载中断、文件大小或 SHA-256 校验不符，横幅内立即显示 **“一键更新失败，可手动下载更新”**（暖黄色提示文字），原更新按钮自动变为 **`[手动更新]`**；点击 `[手动更新]` 直接在默认浏览器打开 https://github.com/Luoxuchan/SteamRelink/releases/latest 。极端情况下若文件替换阶段未能写入目标路径，替换器仍会保留原版本并重启托盘，同时生成标记文件在下一次启动时弹出可点击手动下载的提醒。
- **启动前明确确认**：启动时若检测到 Steam 未运行或未带 `-cef-enable-debugging` 参数，会先弹窗说明；默认按钮为“否”，只有明确点击“是”才会启动或重启 Steam。
- **自绘卡片通知（1010 加入渐入渐出动画）**：不再依赖 Windows 系统托盘气泡（系统气泡会缓存早期 EXE 图标，且在隐藏托盘图标后无法显示），改为自绘置顶圆角卡片（`WS_EX_NOACTIVATE` 不抢焦点、点击或右上角 × 关闭、悬停暂停自动关闭、5.2 秒停留后自动关闭、多条向上堆叠并平滑换位）。窗口零子控件，图标、标题、正文与 × 全部在 `OnPaint` 绘制，通过 `WS_EX_LAYERED` + `SetLayeredWindowAttributes(LWA_ALPHA)` 由 15 ms 动画定时器驱动平滑**渐入（约 260 ms smoothstep）与渐出（约 360 ms）**，多条堆叠位置变化采用插值平滑过渡；左侧状态色条，图标实时按当前选中的 `TrayIconStyle` 用 `IconFactory` 绘制（默认即八木天线），支持主题色标题/边框/图标强调色与点击回调（用于启动黄色通知跳转设置页）；关闭对应通知子开关时不弹，隐藏托盘图标后依然正常通知。

## 悬浮窗位置与显示模式

悬浮窗位于 Steam 主窗口右上角（标题栏按钮下方、地址栏行右侧）以及好友列表右上角（窗口控制按钮下方、个人资料区右侧）。下图为仅保留右上角局部并放大的示意截图（已裁剪去除账号与好友信息）：

![Steam 主窗口悬浮窗](docs/main-overlay.png)

![好友列表悬浮窗](docs/friends-overlay.png)

> 上图为“常驻显示”示意图（两个窗口都设为常驻时的效果）。默认设置为 **Steam 主界面「断联时显示」/ 好友界面「常驻显示」**：在线时主界面悬浮窗隐藏、好友列表悬浮窗常驻显示。

悬浮窗显示模式按窗口分别设置。设置页分为两列（Steam 主界面 / 好友界面），每列三个半宽按键自上而下按 **永不显示 / 断联时显示 / 常驻显示** 排列，点击即保存并生效：

| 每列选项（自上而下） | Steam 主窗口 | 好友列表 |
| --- | --- | --- |
| 永不显示 | 永不显示 | 永不显示 |
| 断联时显示 | 断联 / 回连时显示 | 断联 / 回连时显示 |
| 常驻显示 | 始终显示 | 始终显示 |

- 默认值：**Steam 主界面 = 断联时显示；好友界面 = 常驻显示**。
- 旧版本（1001/1002）保存的单一 `OverlayMode` 设置会在首次加载时自动迁移到两个窗口的独立模式（例如旧 `仅好友界面常驻显示` → 主界面断联时显示、好友界面常驻显示），无需手动重设。
- 主窗口按钮带“回连”文字；好友列表按钮为紧凑图标按钮。
- 在线时按钮为蓝色；断联时为琥珀色；正在回连时当前所选图标为琥珀色并做明暗呼吸（无外发光）。
- 好友列表顶部出现 Steam 离线提醒横幅（`.ConnectionTrouble`，32 CSS px 高）时，好友悬浮窗的 `top` 会加上横幅高度，与好友列表整体同步下移；横幅移除后自动回到原位。
- 右键菜单与托盘菜单共用同一份菜单逻辑与内容。

## 快速开始

1. 双击 `dist\SteamRelink.exe`（win-x64 自包含单文件，35,985,830 B / 约 34.32 MiB，无需安装 .NET 运行时；默认请求管理员权限运行，体积优化见下文「构建体积优化」）。
2. 启动时会先检测 Steam：

| 启动时检测到的状态 | 弹窗提示 | 确认后的动作 |
| --- | --- | --- |
| Steam 已运行且已带 `-cef-enable-debugging` | 不弹窗，直接进入托盘 | — |
| Steam 正在运行但未带调试参数 | 「SteamRelink · 需要重启 Steam」，默认“否” | 点“是”后先 `steam.exe -shutdown` 再带 `-cef-enable-debugging` 启动 Steam（**会中断正在运行的游戏**） |
| Steam 未运行 | 「SteamRelink · 启动 Steam」，默认“否” | 点“是”后带 `-cef-enable-debugging` 启动 Steam |
| Steam 正在启动中 | 短暂等待直至界面就绪 | 就绪后不再打扰；若最终无调试端口则按“需要重启 Steam”处理 |

3. 取消弹窗后程序仍会留在托盘（图标为灰/红色），可在之后通过托盘右键菜单“重启 Steam…”或“启动 Steam…”手动执行。
4. 所有状态、自动/手动回连结果、设置变更都会写入日志 `%LOCALAPPDATA%\SteamRelink\SteamRelink.log`。

## 托盘图标与右键菜单

托盘图标为圆形徽章，颜色表示当前状态：

![托盘图标状态](docs/tray-states.png)

| 颜色 | 状态 |
| --- | --- |
| 绿色 | Steam 已连接（在线） |
| 琥珀色 | Steam 已断连，或正在回连 |
| 红色 | Steam 正在运行但未启用本地重连端口，需要重启 Steam |
| 灰色 | 正在检测 / 等待 Steam 就绪 / Steam 未运行 |

可选图标风格（在设置页「托盘图标风格」中点击卡片即时保存并刷新）：

| 风格 | 图案 | 说明 |
| --- | --- | --- |
| 经典（默认） | 抽象白色八木天线 | 深蓝圆盘 + 指向性八木天线（长反射器、状态色有源振子、两根渐短引向器）；程序默认图标与 `assets\app.ico` 均来自这一风格 |
| 极简徽章 | 白色闪电 | 状态色渐变实心圆盘 + 白色闪电 |
| 霓虹光环 | 双链环 | 近黑圆盘 + 状态色霓虹环 + 两个互扣链环 |
| 信号徽章 | 电波圆点 | 深蓝圆盘 + 状态色圆点与两道广播弧线 |

默认「经典」八木天线同时是程序本身的图标（嵌入 `dist\SteamRelink.exe` 的 PE 图标资源，并用于设置窗口标题栏与页头）：

<img src="docs/app-icon.png" width="96" alt="SteamRelink 默认八木天线图标">

右键菜单每次打开都会刷新显示，并已精简为紧凑的短文案：`● 已连接`、`自动回连：开 · 30 秒重试`、`悬浮窗：主 断联 ✓ · 友 常驻 ✓`、`上次：…`、`立即重连`、按需出现的 `重启 Steam…` / `启动 Steam…`、`设置…`、`运行日志`、`构建版本 1011`、`退出`（下图为历史构建的悬浮窗右键菜单截图，布局与文案相同，仅版本号不同；当前构建 1011 的菜单显示 `构建版本 1011`）：

![右键菜单](docs/tray-menu.png)

- 左键双击托盘图标或再次运行 exe：打开设置窗口（单实例，不会启动第二个程序）。
- 关闭设置窗口只是隐藏，程序继续在托盘运行；只有托盘菜单“退出”才会真正退出（退出时会尽量清理注入到 Steam 页面的悬浮窗）。
- **隐藏托盘图标**：开启后托盘图标隐藏；只要主界面或好友界面**至少有一个**悬浮窗设为「常驻显示」就允许开启（两个都不是「常驻显示」时开关禁用；若已开启隐藏托盘，之后把主界面和好友界面都改成非「常驻显示」，会自动关闭隐藏并恢复托盘图标）。隐藏期间仍可通过悬浮窗右键菜单打开设置，或再次运行 `SteamRelink.exe` 唤出设置窗口。

## 设置项

更新“不再提醒此版本”记忆保存在 `settings.json` 的 `DismissedUpdateVersion` 字段（对应 release tag）。设置保存在 `%LOCALAPPDATA%\SteamRelink\settings.json`，在设置窗口内修改后立即生效并持久化。设置窗口默认客户区 500×600 逻辑像素（150% DPI 下 750×900 物理像素，含标题栏与外框为 772×956），内容较长时通过右侧滚动条或鼠标滚轮滚动，页头与底栏固定；滚轮滚动采用约 55 ms 时间常数的指数缓动，连续滚轮输入会累加目标并平滑滚动到位：

| 分组 | 设置项 | 默认值 | 说明 |
| --- | --- | --- | --- |
| 常规 | 开机启动 | 关 | 优先创建计划任务 `SteamRelink`（登录触发、`RunLevel=Highest`，兼容管理员模式自启）并清理旧版 HKCU Run 项；创建失败回退写 HKCU Run；启动时自动把旧版 Run 项迁移为计划任务；关闭时同时删除计划任务与 Run 项 |
| 常规 | 自动回连 | 开 | 断联稳定后立即尝试一次；失败后按周期重试 |
| 常规 | 重试周期 | 30 秒 | 可选 15 秒 / 30 秒 / 1 分钟 / 2 分钟 / 5 分钟 |
| Steam 内悬浮窗 | 主界面显示方式 | 断联时显示 | 与好友界面分列独立设置；列内顺序：永不显示 / 断联时显示 / 常驻显示 |
| Steam 内悬浮窗 | 好友界面显示方式 | 常驻显示 | 与主界面分列独立设置；列内顺序：永不显示 / 断联时显示 / 常驻显示 |
| Steam 内悬浮窗 | 悬浮窗图标风格 | 八木天线 | 八木天线 / 闪电 / 刷新按钮（两个旋转箭头）；两个窗口共用，点击即时保存并刷新悬浮窗 |
| Steam 内悬浮窗 | 隐藏托盘图标 | 关 | 主界面或好友界面至少一个为「常驻显示」时可开启；两个都未常驻时开关禁用，已开启的会自动关闭并恢复托盘图标；隐藏时自绘通知卡片仍正常弹出 |
| 托盘图标风格 | 图标风格 | 经典（八木天线） | 经典 / 极简徽章 / 霓虹光环 / 信号徽章；点击预览卡片即时保存并更新托盘图标 |
| 通知 | 总通知 | 开 | 关闭后不再弹出任何自绘通知卡片（不影响日志与悬浮窗） |
| 通知 | 启动通知 | 开 | 程序启动时提示已在后台监测 |
| 通知 | 断连通知 | 开 | 检测到 Steam 断联时提示 |
| 通知 | 自动重连成功通知 | 开 | 自动回连后恢复在线时提示 |
| 通知 | 自动重连失败尝试通知 | 关 | 某次自动回连尝试超时失败时提示（之后会按周期继续重试） |
| 通知 | 手动重连结果通知 | 开 | 通过悬浮窗或托盘菜单手动重连成功/失败时提示 |
| Steam 启动集成 | 状态行（单行合并） | 未启用 | 原“Steam 启动集成”小标题与下方“启动项带参数”状态行合并为一行显示（如 `Steam 启动集成：未启用`），删除“（可选）”字样；下方两行提示为“让 Steam 启动时带上 -cef-enable-debugging（修改启动项与快捷方式）”与新增行“启动 SteamRelink 时无需重启 Steam”；右侧 `启用…` / `撤销` 均带确认，未启用时撤销按钮禁用 |

启动集成横幅与提醒规则（1011 起两条横幅均随内容滚动）：
- 只要启动集成未启用，**每次打开设置页**都会在内容区顶部显示黄色提示横幅（位置在更新横幅上方，两者随页面滚动而滚走）（标题“启用 Steam 启动集成服务”、副标题“下次启动 SteamRelink 时无需重启 Steam”、右侧 `[启用]` `[不再提醒]`），不受此前是否点过“不再提醒”影响。
- `[不再提醒]`：仅本次会话隐藏该横幅，并持久保存 `DismissIntegrationBanner=true`（同时关闭启动时黄色提醒通知）；下次打开设置页时黄色横幅仍会显示。
- 底部 `撤销`：撤销成功后立即把会话隐藏标记与 `DismissIntegrationBanner` 都重置为 false，黄色横幅立即重现（也重新启用启动黄色通知）。
- 启动黄色通知：程序启动时若启动集成未启用、`DismissIntegrationBanner=false` 且总通知开启，弹一张黄色主题卡片（黄色左条、图标强调色与标题色），点击正文直接打开设置页并显示黄色横幅；点过 `[不再提醒]` 后不再出现。

> “开机启动”只控制 SteamRelink 自身是否随 Windows 启动；“Steam 启动集成”是另一项可选设置，让 Steam 自身启动时带上 `-cef-enable-debugging`。两者互不绑定。

## 工作原理

- Steam 客户端内置 Chromium 调试入口：以 `-cef-enable-debugging` 启动时，steamwebhelper 在 `127.0.0.1:8080` 开放本地 CDP。
- SteamRelink 连接该端口，在 Steam 的 `SharedJSContext` 页面里读取好友/共享连接状态（`g_FriendsUIApp.m_CMInterface` 的 `m_bConnected` / `m_bLoggedOn` / `m_bConnectionFailed`），并调用 Steam 自己的重连接口：
  - `SteamClient.User.Reconnect()`：登录错误弹窗“重试”按钮调用的接口；离线/断开时立即发起新一轮 CM 连接重试，已在线时是安全的 no-op。
  - `SteamClient.User.GoOnline()`：从离线/离线模式恢复在线（已在线时无副作用）。
  - `g_FriendsUIApp.Reconnect()`：重建好友与聊天界面共享连接；同时兼容旧版 `WebLogonManager.ReconnectNow()`（存在才调用）。
- 悬浮窗注入（脚本版本 6）：在 `Steam` 主窗口和 `好友列表` 两个 CEF 页面中，把固定定位宿主挂到 `document.documentElement` 右上角，并用 Shadow DOM 隔离页面样式，不依赖 Steam 内部的 hash 类名。三套单色内联 SVG 图标（八木天线 / 闪电 / 刷新按钮）同时嵌入 DOM，通过 `button[data-icon]` 切换；每次轮询都以幂等方式分别同步两个窗口的显隐、阶段（online / disconnected / reconnecting）与风格，页面重载后会自动重新注入。
  - 左键点击：通过 `fetch('http://127.0.0.1:<随机端口>/reconnect?token=<随机令牌>', { mode: 'no-cors' })` 通知本机 SteamRelink 进程；
  - 右键点击：通过同一回调服务的 `/menu?token=...` 通知本机显示与托盘共用的右键菜单；
  - 好友列表窗口用 `MutationObserver` + 250 ms 轮询检查 `.ConnectionTrouble` 横幅与 `.chat_main_flex` 相对 `.chat_main` 的下移量，把差值实时加到宿主 `top`（35px → 67px，再自动还原）；
  - 页面内按钮样式不包含 `box-shadow`、`filter`、`text-shadow` 等任何外发光；悬浮窗右键菜单会强制切到前台，避免后台进程弹出菜单被 Steam 抢焦点而无法点击。
- 自动回连状态机（约 1 秒轮询一次）：
  1. 连接状态连续约 2 秒离线 → 判定“断联” → 发送断连通知；
  2. 若开启自动回连：立即发送第 1 次重连请求并进入“正在回连…”；
  3. 12 秒内恢复在线 → 判定成功 → 发送自动重连成功通知并重置计数；
  4. 12 秒未恢复 → 判定本次失败（默认不通知）→ 按设定周期安排下一次尝试，如此循环；
  5. 若在已断联状态下重新打开自动回连开关，也会立即开始尝试；
  6. 手动回连也会等待 12 秒判定结果；在线时手动点一下则立即返回“当前已在线，已发送一次重连请求”。
- 它不会关闭游戏、不会重启 Steam，也不修改 Steam 安装文件；只有用户明确确认后才启动/重启 Steam，或在用户点击“启用…”后修改启动项与快捷方式。

## 关闭系统代理后的下载修复（1007 引入，1009 重做快速恢复）

**问题现象**：例如在系统代理开启（`127.0.0.1:7897`）时启动 Steam，随后关闭系统代理准备直连下载或更新游戏，Steam 却显示“无互联网连接”、好友长时间显示离线，必须重启 Steam 才能恢复。原因是 Steam 的 HTTP 客户端在系统代理关闭后重新发现代理时走了提前返回分支，没有清掉内部缓存的旧代理地址和端口。

**为什么 1008 慢**：1007/1008 使用 `test_os_suspend` → `test_resume` 唤醒网络刷新，但实测 Steam 日志显示 `test_os_suspend` 会执行 `CCMInterface::OnSystemPowerStateSuspend - Disconnecting and forcing proxy refresh later` —— **把原本在线的 CM 连接主动断开**，并触发 Steam 原生重连排程与 Connect Tokens 消耗；同时后台 watcher 把假代理 `http=:0;https=:0` 留在系统注册表最长约 36 秒，导致整个恢复拖到数十秒甚至更久。

**1009 快速流程**（`ProxyRepairService.cs`，无后台假代理驻留）：

1. 前置条件：系统代理已关闭且未使用 PAC / 自动配置；自动修复在**刚检测到系统代理从开启变为关闭（ON→OFF 边沿）**、近期旧代理失败迹象或手动回连时触发，每个代理关闭周期最多一次（`forceAfterProxySwitch` 可强制重做一次）。
2. 记录原始 `ProxyEnable` / `ProxyServer` 并写入恢复标记 `%LOCALAPPDATA%\SteamRelink\proxy-repair-recovery.json`；临时写入 `ProxyServer=http=:0;https=:0`、`ProxyEnable=1`（Steam 解析为地址区全 0、端口 0，即直连）。
3. **非挂起刷新（限时 2.4 秒）**：并发执行两次 `SteamClient.System.Network.ForceRefresh()`（间隔约 1.05 秒）触发 WinHTTP 代理代际重新发现，**绝不调用 `test_os_suspend` / `test_resume`**，也不主动断开当前 CM 连接；CDP 请求最多等待 `ProbeWindow`（2.4 秒）即放弃等待返回。
4. **立即恢复直连**：`finally` 中检查注册表当前值仍是我们的探测值时立即恢复原值并删除标记（若期间被用户/代理软件改过，则保留外部修改），随后短暂延时 220 ms 再补一次 `Network.ForceRefresh()`。函数返回前注册表必定已恢复，**没有任何后台假代理窗口**。
5. **自动回连去无谓等待**：监测循环每次 tick 读取 `ProxyEnable`，发现 `true→false` 跳变立即递增 `_proxyOffEpoch`、清零自动失败计数并立即尝试自动回连；若 Steam 原生重连冷却中（解析 `logs/connection_log.txt` 末尾 `reconnection is already scheduled in X s` 或 `No Connect Tokens left available, waiting X`），且剩余冷却 > 4 秒时跳过重复 `User.Reconnect()`，按剩余冷却时间（限制在 6～45 秒）后再检查，避免重复调用 `Reconnect()` 耗尽 Connect Tokens 被 Steam 推迟 200 秒以上；连续自动尝试失败采用温和渐进退避（周期基础上每次失败 +10 秒、上限 +40 秒且不小于 22 秒，封顶 60 秒），并补调 `g_FriendsUIApp.m_CMInterface.Connect()` 促使好友 CM 尽快建连。
6. **安全保护**：`RecoverInterruptedRepair()` 在下次启动时仅在注册表仍为探测值时才恢复原值并清理标记；手动与自动修复全程同步收尾。

## 命令行模式（适合脚本 / 排障）

`SteamRelink.exe` 是 GUI 程序；带命令行参数时进入无窗口模式，结果同时写入日志 `%LOCALAPPDATA%\SteamRelink\SteamRelink.log`。

| 参数 | 说明 | 退出码 |
| --- | --- | --- |
| 无参数 | 启动托盘程序（单实例，无主界面） | — |
| `--tray` | 同上（供开机启动使用） | — |
| `--port N` | 指定 Steam 调试端口（默认 8080，需与启动参数的 `-devtools-port N` 一致） | — |
| `--status` | 检测状态与连接状态（输出 probe / steamRunning / connection） | 0=就绪；1=端口已开但界面未就绪；2=未开端口且 Steam 未运行；3=Steam 正在运行但未启用重连端口 |
| `--reconnect` | 立即执行一次重连（系统代理关闭且需要时会先做限时约 2.4 秒的非挂起代理缓存刷新并立即恢复原注册表，无后台等待）；输出包含 `proxyRepaired` | 0=成功调用到重连 API；1=失败 |
| `--restart-debug` | 关闭 Steam（如正在运行）并以 `-cef-enable-debugging` 重新启动，最多等待 70 秒界面就绪 | 0=就绪；1=失败 |
| `--preview-integration` | 只读预览“Steam 启动集成”会改哪些项，不写入 | 0 |
| `--check-update` | 立即请求 GitHub 最新 Release 并检查是否有比当前构建更高的版本，输出 `ok / state / currentBuild / latestTag / latestBuild` | 0=检查成功（含已是最新）；1=网络/解析失败 |
| `--help` | 显示帮助 | 0 |

## 安全提示与限制

- 开启 `-cef-enable-debugging` 后，Steam 会在 `127.0.0.1:8080` 提供本地 CDP 接口，本机上任何程序都能借此执行 JS 控制 Steam 界面。请只在自己信任的电脑上启用。
- 给 Steam 快捷方式 / 启动项追加调试参数的做法与 2026-12 火绒安全报告里某恶意程序的手法相似，杀毒软件可能对相关行为敏感；如遇拦截请自行判断是否放行。启动时重启 Steam 需用户在弹窗中确认；顶部横幅 `[启用]` 与底部“启用…”分别为无二次确认直接启用与带确认启用（底部入口）两种明确用户点击路径。
- 重连只能让 Steam 立即重新尝试连接并刷新其缓存的代理配置，不能修复代理 / 路由 / 网卡本身的问题。如果系统代理仍开启且代理本身不通，请先恢复代理再重连。系统代理关闭后 Steam 仍缓存旧代理导致下载显示“无互联网连接”的问题，由构建 1007 起的代理缓存修复流程处理；使用 PAC / 自动配置或系统代理仍开启时跳过该修复。
- 代理缓存修复的同步探测窗口约 2.4 秒，在 `finally` 中立即恢复原注册表值（仅当注册表仍为探测值时才覆盖，外部修改会被完整保留），无后台假代理驻留。
- 重连发起后需要几秒完成 CM 握手与登录（实测约 7~9 秒，取决于当前网络 / 代理延迟）；若某次恢复耗时略超 12 秒，可能出现该次判定失败、下一轮轮询随即识别为已连接的情况。
- 自动回连尝试超时为 12 秒；若网络本身长时间不可用，程序会按设定周期持续重试而不会卡死，可在设置中关闭自动回连或调长周期。
- 该方式依赖 Steam 客户端当前的 JS 接口（在本机 Steam build `1797911173`、Chromium 126 上验证）。Steam 更新后接口若改名，程序仍会尝试调用存在的接口并把结果写入日志。
- 若 8080 端口被其他程序占用，可用 Steam 参数 `-devtools-port <端口>` 启动 Steam，并用 `SteamRelink.exe --port <端口>` 对齐。
- 开机启动项记录的是当前 exe 路径；移动 exe 后需要在设置里关闭再打开“开机启动”以更新路径。
- 隐藏托盘图标后自绘置顶通知卡片仍会正常弹出（图标按当前托盘图标风格绘制）；需要打开设置窗口时可通过悬浮窗右键菜单或再次运行 exe（会唤出设置窗口）。
- 本程序默认以管理员身份运行（`requireAdministrator`），因此开机启动使用 `ONLOGON` / `RunLevel=Highest` 计划任务（管理员组用户 UAC 开启时由计划任务直接提权免弹窗启动）；若创建计划任务失败回退到 HKCU Run，管理员模式下系统可能跳过自启。Steam 本身通过 `explorer.exe` 打开临时快捷方式以普通权限启动，避免继承管理员权限。

## 构建版本规则

- 当前构建版本：**1016**（定义在 `standalone\BuildInfo.cs` 的 `BuildInfo.BuildNumber`，并同步到 `SteamRelink.csproj` 的 `Version=1.0.1016` / `FileVersion=1.0.1016.0` / `AssemblyVersion=1.0.1016.0`）。
- 以后每次发布新构建，都将 `BuildInfo.BuildNumber` 与 csproj 的版本字段同步 +1（使用根目录 `build-release.ps1` 可自动完成）；设置窗口标题栏、页脚，以及托盘/悬浮窗右键菜单都会自动读取并显示新版本号。
- 构建记录：
  - **1016**：独立守护进程与双路心跳自愈、悬浮窗 v10 失联自动隐藏（独立守护复制在 `%LOCALAPPDATA%\SteamRelink\Guardian\` 下并经 WMI 脱离外部 Job 启动；非主动退出自动清理孤儿悬浮窗并限频拉起新主进程，UI/监测心跳超阈值判卡死并恢复；GracefulExit 事件+磁盘标记区分主动退出，`ExitApp` 清理加 4 秒硬上限）。EXE 为 **36,008,235 B（34.34 MiB）**，SHA-256 `BDB6E7ED9D77F53167B210503E664E1846D726016BEB46EF5F8225E544BEA120`。
  - **1015**：根治“Steam 已连接但悬浮窗卡在正在重连”——经 CDP 取证确认 1014 后端超时/最大重连超时逻辑本身生效（日志多次按 12 秒超时退出重连态），用户看到的卡死是好友页悬浮窗前端 v8 的**相位分裂 bug**：点击时 `applyPhase('reconnecting')` 只改了按钮 DOM `data-phase` 与提示文案，没改 `api.cfg.phase`（仍为 `online`）；而后台进程后续被外部结束（无崩溃转储/异常事件/正常退出日志），看门狗判断条件只看 `cfg.phase==='reconnecting'` 永远为假，`reconnectDeadline` 过期约 69 分钟按钮仍永久卡在 `reconnecting` 橙色脉冲态，点击又发往已失效的旧端口静默失败。修复：① `LocalCallbackServer` 新增 `/health?token=` 健康检查路由（返回 `200` + `Access-Control-Allow-Origin: *`），`/reconnect`、`/menu` 响应也带 CORS 头。② 悬浮窗 v9：新增 `setPhase` 统一修改 `cfg.phase` 与 `applyPhase`；点击乐观进入 `reconnecting` 只给 4 秒临时期限，用 CORS `fetch`（`AbortController` 2 秒超时）请求 `/reconnect`，只有读到 `r.ok` 才延长到 20 秒并标记后台在线，请求失败立即退出重连态并标记 `dataset.backend='offline'`、提示“SteamRelink 后台未运行或未响应”；`checkDeadline` 直接检查按钮实际的 `button.dataset.phase==='reconnecting'`，同时检查 `backendOnline`；新增每 5 秒一次 `/health` 心跳（失联超 10 秒判离线），并在 `pointerenter`/`focus`/1s 定时器里兜底检查。③ 启动日志输出构建号便于核对运行版本。EXE 为 **36,002,207 B（34.33 MiB）**，SHA-256 `C1AB84A63EB860C5B5F4A06A5D6D4C9014DCEA38DC2C0AEA411FA379C3427834`。
  - **1014**：修复“Steam 已连接但程序长时间卡在重连中”的问题并新增最大重连超时——① CDP 检测优化：单轮只请求一次 `/json/list` 并复用目标句柄，去掉每次脚本求值后最长 500 ms 的 WebSocket 关闭握手阻塞（改为 `Abort`），两处悬浮窗改为基于同一目标列表并行同步，且**在悬浮窗同步前先发布托盘/菜单快照**（实测并行注入同步仅约 5–8 ms）。② 手动重连改进：超时计时从请求开始计算，完成后立即在 2.5 秒窗口内复核在线状态（已在线则立即完成，不再因代理缓存刷新过而强插重连等待），手动请求结束后以全新 `now` 重新读取连接状态；超时检查移到所有非 `Connected` 分支统一执行，短暂 `Waiting` 探测抖动不再误清断联追踪或重发断连通知。③ **最大重连超时 `MaxReconnectTimeout=20s`**：任何一次连续 `Reconnecting` 相位超过 20 秒即强制清除全部 pending 标志并回到实时检测状态（`Connected` 或 `Disconnected`），附超时通知与下次重试退避；代理/重连 RPC 工作整体另有 16 秒执行超时保护，代理恢复后的 `ForceRefresh` 也加上 2.5 秒上限（不再用 `CancellationToken.None`）。④ 悬浮窗脚本升级 v8（以 `ScriptVersion` 统一替换模板版本，避免版本号漂移导致旧闭包复用）：注入 `reconnectTtl` 与本地 `reconnectDeadline` 看门狗，超时未收到新相位自动回退到断联外观，并同时绑定定时器与 `pointerenter`/`focus` 事件检查以抵御 Steam 后台隐藏页面的 Chrome 定时器节流。EXE 为 **36,000,404 B（34.33 MiB）**，SHA-256 `443AF1A33797CD8DB693AEB3971FFDA57EAD2C3111113F3F37558258F66EF51C`（本地构建 1012/1013 为中间验证构建，未单独入库）。
  - **1001**：首个正式构建（设置滚动条、四种悬浮窗模式、悬浮窗右键菜单、隐藏托盘图标联动、无外发光闪电图标、多图标风格、经典八木天线默认图标）。
  - **1002**：重新发布可执行文件并确保嵌入经典八木天线 16～256 多尺寸图标（提取资源与 `assets\app.ico` 逐字节一致），同时通知 Windows Shell 刷新该 exe 的图标缓存。
  - **1003**：悬浮窗设置改为两列独立设置（Steam 主界面 / 好友界面），每列按键自上而下为 永不显示 / 断联时显示 / 常驻显示，按键宽度为原来的一半（108 逻辑像素）；默认主界面断联时显示、好友界面常驻显示；自动迁移旧版单一 `OverlayMode` 设置；隐藏托盘图标改为只要任一悬浮窗常驻显示即可开启，两个都未常驻时自动关闭并恢复托盘。
  - **1004**：在完全不改变显示效果、交互与功能的前提下做自包含单文件体积优化——发布阶段仅剔除 27 个实测与功能均不使用的框架 DLL（保留全部转发门面 DLL、网络/JSON/加密核心库），并去除静态宿主 PE 内 1.29 MiB 的崩溃转储 DAC 辅助资源后紧凑重排包体偏移。EXE 从 **49,245,821 B（46.96 MiB）** 降至 **35,947,531 B（34.28 MiB）**，缩小 **27.00%**；仍为免装 .NET 的自包含单文件，图标 9 帧逐字节不变。
  - **1005**：首次以 MIT 许可在 GitHub 公开的开源发布构建——新增根目录 `LICENSE`（`Copyright (c) 2026 Luoxuchan`）与 `THIRD-PARTY-NOTICES.txt`（打包的 .NET 10.0.3 运行时与 Windows 桌面运行时 MIT 许可及第三方声明），并作为嵌入资源写入 EXE；更新 csproj 版权/作者/仓库地址元数据；`.gitignore` 排除 `dist/`；早期未采用的 `millennium-plugin/` 原型移出仓库；README 增补许可、第三方声明与 Valve 非官方声明。EXE 为 **35,962,211 B（34.30 MiB）**，仅比 1004 增加 14,680 B（嵌入声明压缩后），功能与界面不变。
  - **1006**：设置窗口引入 `WS_EX_COMPOSITED` 修复快速拖动拉丝；低层鼠标滚轮钩子在失焦下可滚动，且通过 `WindowFromPoint` 判断指针处顶层窗口，避免滚轮穿透前台窗口；滚轮改为约 55 ms 时间常数的平滑缓动；新增悬浮窗图标风格三选（八木天线默认 / 闪电 / 刷新按钮，设置页卡片即时切换）；精简托盘与悬浮窗共用右键菜单文案；好友列表离线横幅（`.ConnectionTrouble`）出现时悬浮窗同步下移 32 CSS px。EXE 为 **35,968,090 B（34.30 MiB）**。
  - **1007**：引入“关闭系统代理后 Steam 仍缓存旧代理导致下载无互联网连接”的免重启修复（`ProxyRepairService.cs`）——临时 `ProxyServer=http=:0;https=:0` 探测值 + `ProxyEnable=1` + `test_os_suspend`/`test_resume` + `Network.ForceRefresh()`，后台保持探测窗口等待内容下载器重试，支持外部改动保护、退出清理与启动崩溃恢复（中间构建，由 1008 取代）。
  - **1010**：① 黄色提醒横幅规则细化——只要启动集成未启用，每次打开设置页都会显示顶部黄色横幅（不受 `DismissIntegrationBanner` 持久标记抑制，移除 `SetIntegrationBannerVisible` 内残留旧守卫）；`[不再提醒]` 改为仅本次会话隐藏横幅并持久关闭启动黄色提醒通知；底部 `撤销` 成功后同时重置两项标记使横幅立即重现。② 自绘通知卡片加入渐入（约 260 ms smoothstep）/渐出（约 360 ms）整体透明度动画与堆叠位置平滑移动，卡片改为零子控件纯绘制 + `SetLayeredWindowAttributes` 控透明度。③ 启动集成未启用且未点过「不再提醒」（且总通知开启）时，程序启动弹一张黄色主题（非蓝色）通知卡片，点击直接跳转打开设置页。④ 设置页底部删除 `Steam 启动集成（可选）` 小标题与“（可选）”字样，小标题与“启动项带参数”状态合并为一行 `Steam 启动集成：…`，并新增一行说明“启动 SteamRelink 时无需重启 Steam”。EXE 为 **35,987,279 B（34.32 MiB）**，SHA-256 `1164C6C6C8B7D40DDED3CB0A791BC6FBFF868E8673C10FA00C95DA5715BC3DC7`。
  - **1011**：① 新增 GitHub 自动检查更新（后台每 4 小时 + 打开设置时隔 30 分钟节流检查 `releases/latest`）与 `[一键更新]` 自动下载升级（SHA-256 校验、独立 `--apply-update` 进程等待旧进程退出后同盘原子替换并重启托盘，无 UAC 弹窗）；支持 `[不再提醒此版本]` 按 release tag 记忆忽略、失败自动切换为“一键更新失败，可手动下载更新”+ `[手动更新]`（跳转最新 Release 页）。② 启动集成横幅与新更新横幅统一移入设置页可滚动 `_content` 内容区（启动集成在上、更新横幅紧贴其下），随页面滚动一起滚上去而不再固定常驻顶部；窗口客户区保持 600 逻辑像素高，页头、滚动视口与底栏高度固定。③ 新增 CLI `--check-update`（立即检查 GitHub 更新并输出状态）。EXE 为 **35,997,132 B（34.33 MiB）**，SHA-256 `3BC65E2433054E1A03B809BF4A7443899B5057B1F6AFDE587BE1E8B7702187CB`。
  - **1009**：① 代理缓存修复重做——去除 `test_os_suspend`/`test_resume`（避免主动断开 CM）与后台最长 36 秒假代理驻留，改为限时约 2.4 秒非挂起双次 `Network.ForceRefresh()` 并在 `finally` 立即恢复注册表；新增系统代理开启→关闭跳变即时自动回连、原生重连冷却与 Connect Tokens 保护（解析 `connection_log.txt` 冷却剩余秒数避免重复触发 `Reconnect()`）与好友 `m_CMInterface.Connect()` 补调。② 通知改为自绘置顶圆角卡片（`ToastNotifier.cs`），图标按当前选中的 `TrayIconStyle` 实时绘制（默认八木天线），隐藏托盘图标时同样弹出。③ 默认 `requireAdministrator` 管理员运行，Steam 启动改为经 `explorer.exe` 代开 `%TEMP%\SteamRelink-launch` 临时快捷方式以保持普通权限；开机启动迁移为 `ONLOGON` `Highest` 计划任务并自动迁移旧 HKCU Run 项；设置页顶部新增黄框半透明黄底「启用 Steam 启动集成服务」横幅（`[启用]` 无二次确认直接生效并隐藏、`[不再提醒]` 持久保存）。EXE 为 **35,985,830 B（34.32 MiB）**，SHA-256 `8804946D06DBADA3E3DF3D37C0ED2C5AD2FF860553D3514528A5FD3311BABE79`。
  - **1008**：完善旧代理迹象判定——改为“最近 4 分钟内最后一条内容连接日志仍为代理连接”才保持后台探测窗口，并识别下载调度器约 30 秒退避与约 2 分钟自动重试间隔，避免等待较久漏判或直连成功后误判；其余修复流程与 1007 相同。EXE 为 **35,978,647 B（34.31 MiB）**，SHA-256 `3C5284A2AF142E003E35CDA97480B9E82328786B2DBA72CFA8AAE05D254082A8`。

## 开源许可与声明

- **本项目许可**：SteamRelink 以 [MIT License](LICENSE) 开源，`Copyright (c) 2026 [Luoxuchan](https://github.com/Luoxuchan)`。
- **第三方组件声明**：自包含单文件 EXE 打包了 Microsoft .NET Runtime 10.0.3（`Microsoft.NETCore.App.Runtime.win-x64`）与 Microsoft Windows Desktop Runtime 10.0.3 / Windows Forms（`Microsoft.WindowsDesktop.App.Runtime.win-x64`），两者均为 MIT 许可（`Copyright (c) .NET Foundation and Contributors`）。完整许可与第三方声明见根目录 [`THIRD-PARTY-NOTICES.txt`](THIRD-PARTY-NOTICES.txt)；该文件与 `LICENSE` 已同时作为嵌入资源编译进 `SteamRelink.dll`（资源名 `SteamRelink.LICENSE.txt` / `SteamRelink.THIRD-PARTY-NOTICES.txt`）并随 GitHub Release 附件分发。
- **非官方声明**：SteamRelink 是非官方第三方工具，与 Valve Corporation 无关联，未获 Valve 认可或授权；“Steam”是 Valve Corporation 的商标。本项目不包含 Valve 的源代码、图标或其他素材，程序图标为原创的抽象八木天线。
- **文档截图**：README 与 `docs/` 中出现的 Steam 客户端界面截图仅作功能展示，相关界面与商标权利归 Valve Corporation 所有，不在本项目 MIT 许可范围内。

## 构建体积优化（1004）

### 1. 体积来自哪里

对 1003 基线单文件解包分析后确认：应用自身 `SteamRelink.dll` 压缩后仅约 **98 KB**，体积大头全部是自包含运行时——

| 组成部分 | 基线 1003 占用（文件中） | 说明 |
| --- | --- | --- |
| 静态链接宿主 `singlefilehost.exe`（PE 本体） | 10,004,992 B（9.54 MiB，未压缩） | 内含静态编进的 coreclr / jit / hostfxr / hostpolicy；其中 `.rsrc` 资源段含 **1,351,520 B** 的 `MINIDUMP_EMBEDDED_AUXILIARY_PROVIDER`（`mscordaccore` 崩溃转储辅助库） |
| 200 个托管框架 DLL（压缩后） | 约 37.38 MiB（原始合计 92.35 MiB） | 已用 Deflate 最高压缩等级（`SmallestSize` / level 9）压缩，重压缩无额外收益 |
| `deps.json` / `runtimeconfig.json` / manifest | 约 41 KB | 未压缩，随包体大小自动更新 |

### 2. 尝试过并排除的方案

- **经典小宿主 `apphost.exe`（约 195 KB）替换大静态宿主**：测试可生成约 37.6 MB 的单文件外壳，但经典 `apphost` 不内嵌 `hostpolicy`/`hostfxr` 的单文件包体加载逻辑，独立目录运行时无法从包内找到 `runtimeconfig.json`，启动失败，已排除。
- **调高压缩等级 / 开启 `InvariantGlobalization` / 清空 `SatelliteResourceLanguages`**：托管条目已经是 `SmallestSize` 等级，重压缩逐字节等大；Windows .NET 10 自包含包内本就没有 ICU dat；清空语言参数反而引入全部卫星资源使 EXE 变大到 51.8 MB。
- **UPX / 外部加壳**：破坏或干扰单文件 overlay 数据定位，且易触发杀毒误报（README 已说明火绒对相关行为敏感），不采用。
- **`PublishTrimmed` 裁剪**：官方不支持 WinForms 完整裁剪；本程序设置使用 `System.Text.Json` 反射序列化，裁剪存在丢属性/类型导致设置读写或界面异常的风险，不采用。
- **ReadyToRun / NativeAOT**：R2R 会额外增加原生代码体积；NativeAOT 不支持 WinForms。
- **把默认产物改成非自包含（framework-dependent）**：能降到约 398 KiB，但要求目标机已装 .NET 10 桌面运行时，违背“运行依赖打包进单文件、双击即用”的默认交付约定，因此只作为脚本可选开关提供（见下），默认 `dist` 仍保持自包含。

### 3. 实际采用的两项无损优化

1. **仅在自包含单文件发布时剔除 27 个未使用框架 DLL**（`standalone\Directory.Build.targets`）：
   - 先用程序集加载追踪（`AppDomain.AssemblyLoad`）跑遍 CLI 模式、启动气泡通知、设置页全部开关/图标卡片/两列悬浮窗按键、悬浮窗右键菜单、手动回连等流程，确认运行时只加载 **60 个**程序集。
   - 剔除对象全部经过源码引用核查且属于明确无关的功能模块：`System.Windows.Forms.Design*`、`System.Design`、`System.Drawing.Design`（设计时/PropertyGrid）、`System.Data*`（ADO.NET 四件套）、`System.Private.Xml`（XML 读取/序列化目标库）、`Microsoft.VisualBasic*`、`System.Configuration.ConfigurationManager`、`System.Private.DataContractSerialization`、`System.Text.Encoding.CodePages`、`System.DirectoryServices`（LDAP）、`System.Net.HttpListener`（本程序回调服务用 `TcpListener`）、`System.Net.Mail`、`System.CodeDom`、`System.Linq.Parallel`、`System.Transactions.Local`、`System.Threading.Tasks.Dataflow`、`System.Diagnostics.EventLog*` / `PerformanceCounter`、`System.IO.Packaging`、`System.Security.Cryptography.Xml`、`System.Net.WebClient`。
   - **保留**所有 9–11 KB 的类型转发门面 DLL（如 `netstandard`、`mscorlib`、`System.Xml.*` 门面）以及全部网络/HttpClient/ClientWebSocket/JSON/核心加密库。
   - 通过同时从 `RuntimePackAsset` 与 `ResolvedFileToPublish` 移除，让打包任务自动生成的内嵌 `deps.json` 与包内条目**严格一致**（实测 173 个托管 DLL 双向差集均为 0）。普通 `dotnet build` 与 IDE 调试不受影响。
2. **剥离崩溃转储 DAC 资源并紧凑重排单文件偏移**（`tools\Optimize-SingleFile.ps1`）：
   - `mscordaccore` 的 1,351,520 B 内嵌资源只供事后 dump 调试器解析堆栈使用，程序正常运行、显示、回连均不加载。
   - 用 Win32 `UpdateResource` 删除该资源项（图标 9 帧、组图标、版本与清单资源原样保留，实测 SHA-256 哈希逐帧一致），在 Windows 重建 PE 后把原 bundle 数据紧接新 PE 尾部重排，并同步修正 bundle 定位标记处的 headerOffset、`deps.json` / `runtimeconfig.json` 偏移及全部条目的绝对偏移；写出前逐项校验偏移边界和 JSON 起始字节。

### 4. 优化效果对比

| 构建变体 | EXE 大小 | 相对 1003 基线 | 运行依赖与使用方式 |
| --- | --- | --- | --- |
| 1003 基线（自包含单文件） | 49,245,821 B（46.96 MiB） | 基准 | 单文件、无需装 .NET |
| 仅剔除 27 个框架 DLL（未做 DAC 剥离） | 37,299,211 B（35.57 MiB） | -24.25% | 单文件、无需装 .NET |
| **1004 正式交付（自包含 + 两项优化）** | **35,947,531 B（34.28 MiB）** | **-27.00%（少 12.68 MiB）** | **与 1003 完全相同：单文件、双击即用** |
| 可选 `-FrameworkDependent`（非默认） | 407,743 B（约 398 KiB / 0.39 MiB） | -99.17% | 不打包运行时，需目标机已装 `Microsoft.WindowsDesktop.App 10.x`（本机已装 10.0.11） |

## 从源码构建

环境：Windows 10/11 x64 + .NET 10 SDK（含 Windows Desktop）。

推荐使用根目录一键发布脚本（自动递增构建号并同步 `BuildInfo.cs` 与 csproj 版本字段、清空 `bin/obj` 防止增量打包缓存复用旧文件清单、执行自包含单文件发布 + DAC 优化）：

```powershell
# 默认：自包含单文件并输出到 dist\SteamRelink.exe，构建号自动 +1
.\build-release.ps1

# 保持当前构建号重新构建同一个版本（不递增）
.\build-release.ps1 -SkipVersionBump

# 仅当本机/目标机已安装 .NET 10 桌面运行时时，可选生成约 398 KiB 的非自包含单文件到 dist-framework-dependent\
.\build-release.ps1 -FrameworkDependent
```

也可以手动执行原始命令（不递增版本号；其中 `Directory.Build.targets` 的 DLL 精简仍会生效，再单独跑 `tools\Optimize-SingleFile.ps1` 即可得到与一键脚本相同的结果）：

```powershell
dotnet build standalone\SteamRelink.csproj -c Release
dotnet publish standalone\SteamRelink.csproj -c Release -r win-x64 -p:SelfContained=true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o dist
pwsh -File tools\Optimize-SingleFile.ps1 -InputPath dist\SteamRelink.exe
```

产物：`dist\SteamRelink.exe`（自包含单文件；WinForms + HttpClient + ClientWebSocket + Registry + WScript.Shell COM，无 NuGet 外部依赖）。

源码结构：

```text
LICENSE                     # MIT 许可（Copyright (c) 2026 Luoxuchan）
THIRD-PARTY-NOTICES.txt     # 打包的 .NET 10.0.3 运行时 / Windows 桌面运行时许可与第三方声明（同时嵌入 EXE）
build-release.ps1           # 一键发布：构建号自动递增 + 清理增量缓存 + 自包含发布 + 包体优化
tools/Optimize-SingleFile.ps1 # 剥离 minidump DAC 资源并重排单文件包体绝对偏移（带自检）
standalone/
  Directory.Build.targets   # 仅在自包含单文件发布时剔除 27 个未使用框架 DLL（不影响 dotnet build / 调试）
  SteamRelink.csproj        # net10.0-windows WinExe，PerMonitorV2，应用图标，版本 1.0.1016，嵌入 LICENSE / THIRD-PARTY-NOTICES
  BuildInfo.cs              # 构建版本号（1016，后续构建 +1）
  Program.cs                # 入口：--apply-update 自更新替换前置分支、单实例、托盘上下文、CLI 模式（含 --check-update）
  TrayAppContext.cs         # 托盘图标颜色/风格/提示、动态右键菜单、启动确认流程、启动集成黄色提醒与自更新替换失败兜底通知、订阅更新状态刷新横幅、退出清理
  SteamMonitorService.cs    # 单一监测循环：断联状态机、自动/手动回连、通知分发、悬浮窗同步、代理缓存修复调度
  ProxyRepairService.cs     # 关闭系统代理后的 Steam 直连代理缓存修复（限时约 2.4 秒非挂起刷新、finally 立即恢复、探测值崩溃恢复与外部改动保护）
  SettingsForm.cs           # 简约暗色设置窗口（内容区顶部集成横幅 + 更新横幅双层叠放并随页面滚动、正文自动下移、更新失败切手动更新、固定页头页脚、平滑滚轮/防穿透钩子、手动 DPI 布局）
  ScrollBarControl.cs       # 设置窗口用的细窄自定义垂直滚动条
  ToggleSwitch.cs           # 设置窗口用的开关控件
  IconStyleOption.cs        # 设置窗口用的托盘图标风格预览选择卡片
  OverlayStyleOption.cs     # 设置窗口用的悬浮窗图标风格预览选择卡片
  OverlayIconFactory.cs     # 悬浮窗三套单色内联 SVG 图标（八木天线 / 闪电 / 刷新按钮）及设置页预览绘制
  CdpClient.cs              # CDP 目标发现、WebSocket Runtime.evaluate、状态读取/重连/悬浮窗注入、非挂起代理刷新（Network.ForceRefresh）
  OverlayScripts.cs         # 主窗口与好友列表悬浮窗脚本（Shadow DOM，三套图标，无外发光，跟随离线横幅下移）
  LocalCallbackServer.cs    # 仅监听 127.0.0.1 随机端口的回调服务（随机令牌校验，/reconnect 与 /menu）
  SteamLauncher.cs          # 启动 / -shutdown 重启并带调试参数（经 explorer 代开临时快捷方式使 Steam 保持非管理员权限）
  SteamDiscovery.cs         # 注册表定位 steam.exe、进程检测与运行时长
  StartupIntegration.cs     # 可选 Steam 启动集成（启用/撤销/预览/状态）
  AutoStartManager.cs       # SteamRelink 自身开机启动（计划任务 ONLOGON Highest 优先 + Run 回退 + 旧 Run 自动迁移）
  ToastNotifier.cs          # 自绘置顶非激活通知卡片（渐入/渐出动画、按 TrayIconStyle 绘制图标、支持黄色主题与点击跳转回调，多条向上堆叠平滑换位）
  UpdateService.cs          # GitHub releases/latest 检查、版本号比较、下载大小/SHA-256 校验、--apply-update 独立替换重启与手动下载跳转
  AppSettings.cs            # 设置模型与 settings.json 读写（主界面/好友界面独立悬浮窗模式、旧版 OverlayMode 迁移、隐藏托盘、图标风格等）
  AppLog.cs                 # %LOCALAPPDATA%\SteamRelink\SteamRelink.log 轮转日志
  IconFactory.cs            # 运行时绘制 4 种圆形图标风格 × 状态色（默认经典=八木天线）与设置窗口图标
  app.manifest              # requireAdministrator（默认管理员运行）、longPathAware
  assets\app.ico            # 16~256px 多尺寸应用图标（经典八木天线）
docs/                       # 界面、悬浮窗、托盘图标与右键菜单截图
```

> `dist/` 与 `dist-framework-dependent/` 为构建输出，已加入 `.gitignore` 不纳入 Git 仓库；正式单文件 EXE 与 `LICENSE`、`THIRD-PARTY-NOTICES.txt` 通过 [GitHub Releases](https://github.com/Luoxuchan/SteamRelink/releases) 分发。

核心 JS 载荷（在 Steam 的 `SharedJSContext` 中执行，带存在性检查与 try/catch；好友重连脚本另在 `g_FriendsUIApp.m_CMInterface` 未连接且非连接中时补调 `.Connect()`）：

```js
SteamClient.User.Reconnect();
SteamClient.User.GoOnline();
g_FriendsUIApp.Reconnect(); // Promise，catch 忽略
// 若 g_FriendsUIApp.m_DesktopApp.WebLogonManager.ReconnectNow() 存在也会调用
```
## 已验证记录

### 构建 1015（悬浮窗卡“正在重连”根治与后台存活心跳，2026-12-29，本机 Steam build 1797911173 / Chrome 126）

- 构建产物：`dist\SteamRelink.exe` 为 **36,002,207 B（34.33 MiB）**，`FileVersion=1.0.1015.0`，`BuildNumber=1015`，SHA-256 `C1AB84A63EB860C5B5F4A06A5D6D4C9014DCEA38DC2C0AEA411FA379C3427834`。
- 上次修复核查：1014 后端状态机日志确认在 12-28 晚多次断联中均于约 12 秒按 `AttemptTimeout` 准时退出 `Reconnecting`（19:48～20:36 多次 `Reconnecting → Disconnected` 后第 4 次恢复 `Connected`）；但进程在 `21:39:47` 之后被外部终止（无正常退出日志、无 Application Error / WER 转储、无睡眠重启），开机自启计划任务从未触发（`LastTaskResult=267011`），后台不再运行。此时 CDP 实测好友页残留 v8 悬浮窗 `{"ver":8,"phase":"online","datasetPhase":"reconnecting","deadlineInMs":-4168417}`，证实卡死来自前端 DOM 相位与 `cfg.phase` 分裂 + 后端死亡后无人刷新。
- 真实 Steam 好友列表页（`document.visibilityState="visible"`）11 项端到端测试全部通过：页面内 CORS `fetch` `/health` 返回 `200|true|ok`、错误 token 返回 `404|false`；回调服务存活时点击按钮真实触发 `/reconnect`（计数 `+1`），`dataset.phase` 与 `cfg.phase` 一致为 `reconnecting` 且 `reconnectDeadline` 续期至约 `19386 ms`；销毁回调服务模拟后台消失后，过期重连按钮触发 `pointerenter` 立即恢复 `disconnected|disconnected`，再次点击按钮在 `/reconnect` 连接失败时自动回到 `disconnected|disconnected` 且 `dataset.backend="offline"`，1.5 秒后仍稳定保持非重连态，tooltip 显示 `SteamRelink 后台未运行或未响应 · 请重新启动 SteamRelink`。
- 正式托盘实测：启动 `dist\SteamRelink.exe --tray`（PID 132564）后日志输出 `监测服务已启动（构建 1015，端口 8080，自动回连=开，周期=30 秒）`，主界面与好友页两处悬浮窗均覆盖升级为 `ver=9`、`cfg.phase` 与 `domPhase` 一致（当前因系统代理 `127.0.0.1:7897` 节点返回 HTTP 502 / WebSocket 超时导致 Steam 本身真断联 `m_bConnected=false`，程序按周期退避重连并在 12 秒超时后正常回到 `Disconnected`）；测试全程未修改用户 `settings.json`、未重启 Steam。

### 构建 1014（检测提速、卡重连修复与最大重连超时，2026-12-28，本机 Steam build 1797911173 / Chrome 126）

- 构建产物：`dist\SteamRelink.exe` 为 **36,000,404 B（34.33 MiB）**，`FileVersion=1.0.1014.0`，`BuildNumber=1014`，编译 0 警告 0 错误，SHA-256 `443AF1A33797CD8DB693AEB3971FFDA57EAD2C3111113F3F37558258F66EF51C`。
- 状态机与超时单元断言（独立测试器反射调用内部方法）：3 秒内的手动 pending 不误判超时，13 秒（>12 秒）pending 正确清理并写入手动重连失败文案；`EnforceMaxReconnectTimeout` 同时清空自动/手动 pending 与代理标记，写入 `手动重连超时（已达最大 20 秒）` 并触发「重连超时」通知（15 项断言全部通过）。`MaxReconnectTimeout` 常量实测 `00:00:20`。
- 真实 Steam CDP 验证：单次 `/json/list` 拉取即拿到 `SharedJSContext` / `Steam` / `好友列表` 目标；实时连接状态 `Ok=True, Connected=True, LoggedOn=True, Online=True`；基于同一目标列表并行执行主界面与好友界面悬浮窗同步两次共耗时 **7 ms**（此前串行各拉列表 + 关闭握手典型需数百至数千 ms）。
- 悬浮窗看门狗实测（针对隐藏 Steam 页面 `document.hidden=true` 的 Chrome 定时器节流）：发现仅靠 `setInterval` 在隐藏页面会被节流至秒级以上后，补充了 `pointerenter` / `focus` 事件触发检查。实测 v8 脚本进入 `reconnecting` 后：过期截止时间 + 触发 `pointerenter` 立即变为 `disconnected`（抗节流）；短 TTL 定时器路径也在约 1～2 秒内自动变为 `disconnected`。测试后两处悬浮窗恢复在线态。
- 正式托盘实测：启动 `dist\SteamRelink.exe --tray`（PID 152220）后首拍即 `Unknown → Connected（已连接）`，未进入重连态；主界面悬浮窗实测 `ver=8, phase="online", visible=false`（符合“主界面断联时显示”），好友列表悬浮窗 `ver=8, phase="online", visible=true`（符合“好友界面常驻显示”）；测试全程恢复原 `settings.json`，未重启 Steam。

### 构建 1010（横幅显示规则、通知渐入渐出、黄色启动提醒与底部合并，2026-12-28，本机 Windows 150% DPI）

- 构建产物：`dist\SteamRelink.exe` 为 **35,987,279 B（34.32 MiB）**，`FileVersion=1.0.1010.0`，`BuildNumber=1010`，SHA-256 `1164C6C6C8B7D40DDED3CB0A791BC6FBFF868E8673C10FA00C95DA5715BC3DC7`；客户区物理尺寸实测 `750×900`（=100% 缩放 500×600 逻辑像素 @150% DPI 下高度 900px）。
- 设置页横幅全流程 E2E（提权 WinForms 测试器真实实例化 `SettingsForm` 与点击按钮）：初始未启用横幅显示 `True` → 真实点击 `[不再提醒]` 后横幅隐藏 `False` 且 `DismissIntegrationBanner=True` → 关闭并重新打开设置页后 `ShouldShowIntegrationBanner=True` 且横幅重新显示 → 外部启用集成后真实点击底部 `[撤销]`（294 ms 完成，无二次弹窗阻塞），确认 `AnyConfigured=False`（已完整撤销）、顶部横幅 `bannerVisible=True` 且 `DismissIntegrationBanner=False`（已自动重置恢复）。
- 底部布局实测：合并后标签文本为 `'Steam 启动集成：未启用'`，不含 `（可选）`，不含旧的重复“启动项带参数”状态文案；下方提示区含新增行 `启动 SteamRelink 时无需重启 Steam`；已查看底部与顶部横幅同屏实拍截图，布局无重叠。
- 自绘通知动画与黄色主题：独立反射驱动 `ToastForm` 验证渐入阶段 `LWA_ALPHA` 透明度从 0 逐步上升，停留后进入渐出并自动 `Close()`，点击回调可正常触发；黄色卡片实拍为深底色 + 黄色左条 + 黄色强调圆环八木图标 + 暖黄标题 + 两行正文，清晰无裁切。
- 正式 EXE 启动黄色通知与点击跳转（真实进程 `dist\SteamRelink.exe --tray` 提权运行，测试时临时关闭普通 `NotifyOnStartup` 隔离观察，测后恢复原配置）：
  - Case A（集成未启用 + `DismissIntegrationBanner=false`）：启动后日志记录 `启动集成未启用：已弹出黄色启动提醒通知`，屏幕找到黄色通知窗口并截图；用真实物理光标移动并点击通知正文（点击前 `WindowFromPoint` 校验命中本进程 PID），设置窗口 `SteamRelink 设置 · 构建版本 1010` 随即打开，客户区 `750×900` 且顶部黄色横幅同时显示，已保存实拍截图。
  - Case B（集成未启用 + `DismissIntegrationBanner=true`）：启动后日志中黄色通知记录为 `False`，且本进程不存在任何通知窗口（关闭 `NotifyOnStartup` 条件下 `toastWindowFound=False`），确认点过「不再提醒」后启动黄色通知不再出现。
- 现场恢复：测试结束后已恢复用户原始 `settings.json`（含用户自选的 `OverlayIconStyle=Refresh`、`TrayIconStyle=Classic`、`DismissIntegrationBanner=true` 等）；按用户本人 00:54 的操作意愿保持 Steam 启动集成为**已撤销/未启用**状态（`HKCU Run\Steam` 为原 `-silent`、公共与开始菜单 Steam 快捷方式参数为空），未擅自重新启用。

### 构建 1011（GitHub 自动检查/一键自更新与双条幅随页滚动，2026-12-28，本机 Windows 150% DPI）

- 构建产物：`dist\SteamRelink.exe` 为 **35,997,132 B（34.33 MiB）**，`FileVersion=1.0.1011.0`，`BuildNumber=1011`，编译 0 警告 0 错误，SHA-256 `3BC65E2433054E1A03B809BF4A7443899B5057B1F6AFDE587BE1E8B7702187CB`。
- 条幅随滚动与双条幅堆叠实测（WinForms 测试器真实实例化 `SettingsForm`，本机 150% DPI；测试不改动系统启动集成状态，集成横幅通过内部显隐方法仅做界面布局测试）：
  - 两个条幅宿主控件的父容器均为 `_content` 滚动内容面板（随页面一起滚动，不再是 Form 上的固定层）；同时可见时启动集成条幅逻辑 top=0、更新条幅紧贴其下逻辑 top=80（物理 120px），下方 `常规` 首行被顺延到逻辑 top=168，互不重叠。
  - 客户区恒为 `750×900` 物理像素（600 逻辑像素高），滚动视口 Top=84、Height=732、滚动条高度=720 物理像素，均不受条幅显隐影响。
  - 调用滚动到底后，两个条幅的屏幕底边（-460 / -340）均远在视口顶边（371）之上，**确认随页面完全滚出视野**，实拍截图人工核对通过；回到顶部后集成横幅隐藏时更新横幅自动顶到 `top=0`，正文重新回收到紧贴条幅下方。
- `[不再提醒此版本]` 与手动更新回落实测：
  - 点 `[不再提醒此版本]` 后横幅隐藏、`DismissedUpdateVersion` 持久化为对应 tag（如 `v1.0.9999`），正文偏移恢复为 0 条幅状态；模拟远端出现另一个 tag（`v1.0.9998`）时 `ShouldShowBanner` 重新变为 true、横幅再次弹出。
  - 注入模拟网络异常（`HttpRequestException: unable to connect to GitHub server`）后触发一键更新，状态进入 `Failed`，横幅显示完全一致的文案 `一键更新失败，可手动下载更新`（文本测量宽 248px < 标签宽 369px，完整显示不省略），更新按钮文案变为 `手动更新`；点击按钮捕获到跳转地址严格等于 `https://github.com/Luoxuchan/SteamRelink/releases/latest`，实拍截图核对通过。
- 真实网络与真实 EXE 验证：
  - 正式 EXE 运行 `dist\SteamRelink.exe --check-update`（1011 未发布时）退出码 0，真实请求 GitHub API 返回 `ok=True state=UpToDate currentBuild=1011 latestTag=v1.0.1010 latestBuild=1010`。
  - 真实下载链路：直接对 GitHub Release `v1.0.1010` 的 `SteamRelink.exe` 跑完整 `DownloadAndApplyAsync` 下载与校验流程，仅耗时约 **5.6 秒**，落盘大小 `35,987,279 B` 且 SHA-256 与发布哈希完全一致（测试中通过钩子拦截了文件替换与进程退出步骤）。
  - **真实进程端到端一键升级实测（BuildNumber=1010 测试副本 → 已发布 GitHub Release `v1.0.1011` 正式资产）**：在临时目录运行带更新代码、`BuildNumber=1010` 的副本并启动后台自动检查，日志约 6 秒内出现 `检查更新：发现新版本 v1.0.1011（当前构建 1010）`；唤出设置窗口后确认 `[一键更新]`、`[不再提醒此版本]` 两个原生按钮均存在且横幅正确显示。用真实物理光标点击 `[一键更新]`（点击前 `WindowFromPoint` 校验命中该 1010 进程 PID）后：进程成功下载 Release 1011 EXE 并通过大小与 SHA-256 校验（日志 `更新包下载并校验完成`），随后启动 `--apply-update` 替换进程（独立 PID 151392），旧进程退出后目标 EXE 被原子替换为 `FileVersion=1.0.1011.0`、大小 `35,997,132 B` 的正式 1011 文件，并自动以 `--tray` 拉起新进程（模块版本确认为 `1.0.1011.0`），运行 6 秒后仍稳定在线。测试结束后已恢复原 `settings.json`、终止临时目录实例并启动 `dist\SteamRelink.exe` 正式 1011 托盘。

### 构建 1009（代理恢复提速、自绘通知图标、管理员运行与启动集成横幅，2026-12-28，本机 Windows 150% DPI）

- 构建产物：`dist\SteamRelink.exe` 为 **35,985,830 B（34.32 MiB）**，`FileVersion=1.0.1009.0`，`BuildNumber=1009`，SHA-256 `8804946D06DBADA3E3DF3D37C0ED2C5AD2FF860553D3514528A5FD3311BABE79`。
- 代理修复短窗口与恢复实测：调用新 `TryRepairAsync` 同步窗口约 2.4 秒后返回，返回前注册表 `ProxyEnable` / `ProxyServer` 已恢复为原值（实测 `ProxyEnable=0` 准时恢复），无 `test_os_suspend` / 后台驻留假代理；`SteamMonitorService` 系统代理 ON→OFF 边沿在 1 秒内被捕获并触发立即回连。
- 通知卡片实拍验证：自绘 `ToastForm` 在最上层显示且 `WS_EX_NOACTIVATE` 不抢焦点（修复 WinForms `ShowWithoutActivation` 下未保持 `HWND_TOPMOST` 的问题，改由 `SetWindowPos(HWND_TOPMOST, SWP_NOACTIVATE|SWP_SHOWWINDOW)` 显式置顶），窗口实测物理尺寸 561×156（374×104 逻辑像素 @150%）；屏幕实拍确认圆角深色卡片 + 左侧状态色条 + 当前 `TrayIconStyle=Classic` 对应的八木天线圆徽（横杆 + 左侧长反射器 + 蓝色有源振子 + 右侧两根渐短引向器），非系统缓存旧图标。
- 启动集成横幅端到端实测：在独立程序集加载上下文中真实实例化 `SettingsForm` 并临时撤销启动集成——横幅在 `Shown` 后按条件自然显示（黄框、半透明黄底、标题与小字、`[启用]`/`[不再提醒]` 右侧按钮排版正常，客户区保持 750×900 物理像素 = 600 逻辑像素上限，窗口含外框 772×956）；点击 `[启用]` 无确认弹窗在约 150 ms 内直接 `StartupIntegration.Apply()` 完成、`FullyConfigured` 变为 `True` 且横幅自动隐藏；重新撤销后点击 `[不再提醒]`，`DismissIntegrationBanner` 写入 `settings.json` 持久化为 `true` 且横幅隐藏；测试完成后已自动还原启动集成启用状态与用户原 `settings.json`。
- 权限、自启与在线实测：1009 正式 EXE 提权运行后，旧 `HKCU\...\Run\SteamRelink` 项被自动迁移到计划任务 `SteamRelink`（`RunLevel=Highest`，命令 `"<exe>" --tray`，旧 Run 值已删除）；进程令牌检查确认 SteamRelink `TokenIsElevated=1`（管理员）、Steam `TokenIsElevated=0`（普通权限），Steam CDP（8080）正常且状态 `Connected`。

### 构建 1008（关闭系统代理后的下载代理缓存修复，历史版本 2026-12-27，本机 Windows 150% DPI / Steam build 1797911173）

- 构建产物：`dist\SteamRelink.exe` 为 **35,978,647 B（34.31 MiB）**，`FileVersion=1.0.1008.0`，`LegalCopyright=Copyright (c) 2026 Luoxuchan`，SHA-256 `3C5284A2AF142E003E35CDA97480B9E82328786B2DBA72CFA8AAE05D254082A8`；`--help` 首行显示构建版本 1008，`--status` 退出码 0（`probe=Ready`、`online=True`）。
- 根因验证：确认 Steam 工作线程调用 `WinHttp!WinHttpGetIEProxyConfigForCurrentUser`；当系统代理从开启切为关闭时 `lpszProxy` 返回空，`steamclient64.dll` 的 `0xfc1fe0` 提前跳到 `0xfc23fa`，跳过清标志与地址/端口重写；`0xfbd1d0` 判断静态代理只看地址字符串非空与端口非 0，因此仅清标志无效。仅 `ForceRefresh` / `ClearAllHTTPCaches` / `ForceTestConnectivity` / `InternetSetOption` 广播 / 伪造 `WM_POWERBROADCAST` / `SetProxyInfo` / `socks=127.0.0.1:7897` 均无法清掉内容客户端缓存。
- 机制实测：临时写入 `ProxyServer=http=:0;https=:0` + `ProxyEnable=1` 后，Steam 解析为地址区全 0、端口 0（直连）；在真实 `Bongo Cat`（appid 3419430）下载任务上，探测窗口内 `content_log.txt` 出现直连记录 `cache8-fra1.steamcontent.com (162.254.197.22:443 / 162.254.197.22:443)`，manifest 返回 200 并完成更新（`scheduler finished (No Error)`），验证后系统代理注册表已恢复为原值。
- 1008 流程验证：`dist\SteamRelink.exe --reconnect` 在系统代理关闭状态下用时 5.6 秒，输出 `proxyRepaired=True`、`reconnect: ok=True`，完成后注册表原值 `ProxyEnable=0, ProxyServer=127.0.0.1:7788` 保持不变、崩溃恢复标记已删除；`test_os_suspend`/`test_resume` 使登录 HTTP 客户端重新发现并清掉缓存旧代理。旧代理证据判定改为“最近 4 分钟内最后一条内容连接记录仍非直连”，避免 30 秒下载退避 / 2 分钟调度间隔带来漏判，也避免旧失败日志在直连成功后造成误判。
- 内容日志判定与后台等待：对日志解析函数用真实日志格式夹具验证——只有旧代理行（`1.2.3.4:443 / 127.0.0.1:7897`）返回 false；追加直连行（`162.254.197.22:443 / 162.254.197.22:443`）后返回 true；回环地址（`127.0.0.1:443 / 127.0.0.1:443`）不被误判为直连。后台 watcher 用夹具日志实测：探测值保持期间出现直连行 → 约 1.4 秒后恢复原注册表并返回 true；等待期间注册表被外部改写为 `127.0.0.1:9999` → 返回 false 并完整保留外部值（`E=1 S=127.0.0.1:9999`），不覆盖用户/代理软件的修改。
- 说明：受本机当前无真实待更新游戏限制，1008 构建未重新制造一次完整的 30 秒退避下载失败任务；30 秒退避由后台探测窗口（上限约 36 秒）覆盖，日志判定、恢复、外部改动保护与退出/崩溃恢复路径已分别验证。

### 构建 1006（平滑滚动与离线横幅跟随，2026-12-27，本机 Windows 150% DPI / Steam build 1797911173）

- 构建产物：`dist\SteamRelink.exe` 为 **35,968,090 B（34.30 MiB）**，`FileVersion=1.0.1006.0`，`LegalCopyright=Copyright (c) 2026 Luoxuchan`，SHA-256 `5189A784361FA95ADE492C90AABF112AC8C73CD8DBB500B9924558E7B6E78602`；`--status` 退出码 0；`BuildInfo.cs` 与 csproj 版本字段均为 1006。
- 悬浮窗注入（脚本版本 6）：正式 EXE 启动后，好友列表与主窗口目标均检测到 `version=6`；默认在线时好友悬浮窗 `host.style.top=35px`，主界面在线隐藏（`hostRect` 0×0），DOM 三套 SVG 图标与默认 `data-icon="yagi"` 正常。
- 离线横幅跟随：用与 Steam 源码相同的 `.ConnectionTrouble > .ConnectionTroubleContent` 结构模拟 32 CSS px 离线横幅插入 `.chat_main` 顶部 → `.chat_main_flex` 与 `.friendListHeaderContainer` 下移 32px，悬浮窗自动由 `top:35px` 变为 `top:67px`（宿主 y=67）；移除横幅后自动恢复 `top:35px`（宿主 y=35）。
- 平滑滚动：设置窗口发送单个滚轮格后 0/25/55/95/150/240/420/700 ms 采样截帧，可见多帧连续中间位置并最终稳定在目标位置（15 ms 定时器、约 55 ms 指数缓动）；滚轮穿透检测在指针位于本窗口可见区域时才处理，被遮挡时交还给前台窗口（用户已确认正常）。
- 右键菜单：在好友列表悬浮窗（CSS 坐标 240,49）触发真实右键，成功弹出与托盘相同的精简菜单并切到前台，内容为「● 已连接 / 自动回连：开 · 30 秒重试 / 悬浮窗：主 断联 ✓ · 友 常驻 ✓ / 上次：无 / 立即重连 / 设置… / 运行日志 / 构建版本 1006 / 退出」，已重拍 `docs/tray-menu.png`。
- 设置界面：重拍 `docs/settings.png`（构建 1006，DWM 外框 754×947），默认设置下悬浮窗图标风格三张卡片并排（八木天线默认选中、闪电、刷新按钮）；滚轮平滑移动无残留轨迹。
- 临时状态清理：测试结束后已清除测试用 `settings.json`、`HKCU\...\Run\SteamRelink` 开机启动项与测试进程，并清理注入到 Steam 页面的测试 DOM。

### 构建 1005（MIT 开源发布，2026-12-27，本机 Windows 150% DPI / Steam build 1797911173）

- 许可与元数据：根目录新增 `LICENSE`（MIT，`Copyright (c) 2026 Luoxuchan`）与 `THIRD-PARTY-NOTICES.txt`（81,730 B：.NET Runtime 10.0.3 的 `LICENSE.TXT`、`THIRD-PARTY-NOTICES.TXT` 与 Windows Desktop Runtime 10.0.3 的 `LICENSE`）；`SteamRelink.csproj` 的 `Company` / `Authors` / `Copyright` / `RepositoryUrl` 已更新为 Luoxuchan 与仓库地址，并将两份声明作为 `EmbeddedResource` 嵌入 EXE（`SteamRelink.LICENSE.txt` 1,065 B、`SteamRelink.THIRD-PARTY-NOTICES.txt` 81,730 B，已从编译产物 `SteamRelink.dll` 的 manifest resources 读取核对）。
- 体积与版本：`dist\SteamRelink.exe` 为 **35,962,211 B（34.30 MiB）**，较 1004 的 35,947,531 B 仅增加 14,680 B；`FileVersion=1.0.1005.0`、`LegalCopyright=Copyright (c) 2026 Luoxuchan`；`--help` 首行显示「构建版本 1005」；9 个 PE 图标帧仍与 `assets\app.ico` 逐字节一致（SHA-256 全部相等）。
- 运行验证：把构建 1005 的单文件 EXE 复制到仅含该文件的干净目录执行 `--help`（退出码 0）与 `--status`（`probe=Ready`、`online=True`，退出码 0）正常，目录内未落地任何外部 DLL。
- 界面验证：设置窗口标题「SteamRelink 设置 · 构建版本 1005」、页脚「构建版本 1005」，DWM 可视外框 754×947（150% 缩放），布局、两列半宽悬浮窗按键与滚动条与 1004 一致；已重拍 `docs/settings.png`（754×947）。`docs/tray-menu.png` 仍为 1004 版截图（仅版本号不同）。
- 仓库整理：早期 `millennium-plugin/` 原型移出仓库并归档到同级目录 `..\SteamRelink-legacy\millennium-plugin`；`.gitignore` 增加 `dist/`、`dist-framework-dependent/`、`*.log`；`docs/main-overlay.png` 与 `docs/friends-overlay.png` 已裁剪为右上角局部并放大，去除账号昵称、好友列表与商店页面内容；仓库仅提交源码、脚本、文档与许可声明，EXE 与声明文件通过 GitHub Releases 发布。

### 构建 1004（体积优化后完整回归，2026-12-27，本机 Windows 150% DPI / Steam build 1797911173）

- 体积与版本：`dist\SteamRelink.exe` 为 **35,947,531 B（34.28 MiB）**，较 1003 的 49,245,821 B 减少 **13,298,290 B（-27.00%）**；`FileVersion=1.0.1004.0`，`--help` 首行显示「构建版本 1004」，构建号已同步到 `BuildInfo.cs` 与 csproj 全部版本字段。普通 `dotnet build -c Release` 0 警告 0 错误。
- 包体与依赖一致性：bundle v6 共 175 个条目（173 个托管 DLL + 内嵌 `deps.json` + `runtimeconfig.json`）；内嵌 `deps.json` 的 173 个 runtime DLL 与包内 DLL 双向差集均为 0；全部条目偏移均在 PE 之后、bundle 头之前（0 越界）。
- PE 图标与资源：DAC 剥离重排后 9 个 `RT_ICON` 图标帧与组图标（`RT_GROUP_ICON`）的 SHA-256 与原版完全一致；Shell 图标缓存已刷新；在只有单个 EXE 的干净目录中运行 `--help` / `--status` 正常，目录内未落地任何外部 DLL（仍为自包含单文件）。
- 在线悬浮窗与默认显示：好友界面默认「常驻显示」注入后约 2.2 秒可见（`visible=true`），主界面默认「断联时显示」在线时 `visible=false`；Shadow DOM 内所有元素计算样式 `box-shadow` / `filter` / `text-shadow` 均无发光（过滤后为空数组）。
- 设置界面与交互：设置窗口标题「SteamRelink 设置 · 构建版本 1004」，页脚「构建版本 1004」，DWM 可视外框实测 754×947（150% 缩放），与 1003 截图布局一致（两列半宽按键、八木天线图标、滚动条、高亮态完全相同）；重拍的 `docs/settings.png`（754×947）与 `docs/tray-menu.png`（含「构建版本：1004」和两窗口悬浮窗状态行）已更新。
- 点击实测：主界面/好友界面两列 6 个开关切换即时写入 `settings.json` 并同步 Steam 悬浮窗显隐（同一精简配置包上逐项实测）；隐藏托盘规则（无一常驻禁用、任一常驻可开、关闭恢复）实测符合预期；4 种图标风格卡片点击依次写入 `Classic/Mono/Neon/Signal`；开机启动开关写入/删除 `HKCU\Run\SteamRelink` 实测生效；总通知关闭后子通知开关禁用（与既有规则一致）。正式 `dist` 1004 产物另行实测了启动、悬浮窗默认显隐、设置窗口尺寸/截图、悬浮窗右键菜单与状态检测。
- 回连与异常分支：`--reconnect` 对真实 Steam（8080）执行重连退出码 0（`reconnect=True goOnline=True friends=True`）；`--status` 退出码 0；右键悬浮窗弹出共用菜单成功且菜单归属本进程并切到前台，Esc 正常关闭；用关闭端口 `--port 19999` 模拟未启用调试端口，启动确认弹窗「SteamRelink · 需要重启 Steam」正常弹出，按默认“否”关闭且不影响原 Steam 进程（8080 状态随后检测仍在线正常），该端口下 `--reconnect` 干净返回退出码 1 与错误说明；测试全程日志无 `FileNotFound` / `TypeLoad` / `Could not load` / 未处理异常记录。
- 可选 `-FrameworkDependent` 分支：已实测生成 407,743 B 单文件并在仅含该 EXE 的干净目录正常执行 `--status`（退出码 0）；默认交付未使用该模式，仍为自包含。

### 构建 1003（功能与界面基线，本机 Windows 150% DPI / Steam build 1797911173）


- 设置窗口：默认客户区 750×900 物理像素（500×600 逻辑像素；含外框 772×956），固定页头与底栏；鼠标滚轮上下滚动、右侧细滚动条拖动到最底部均已实测；新增悬浮窗两列半宽按键后正文可正常滚动到底部，页头页脚固定。
- 悬浮窗显示设置（1003）：设置页「Steam 内悬浮窗」分为 `Steam 主界面` / `好友界面` 两列，每列 3 个 108×28 逻辑像素半宽按键，自上而下为 永不显示 / 断联时显示 / 常驻显示；默认高亮主界面「断联时显示」、好友界面「常驻显示」。
- 悬浮窗默认显示：无设置文件启动时，在线状态下主界面 `visible=false`、好友列表 `visible=true`；`settings.json` 的 `MainOverlayMode` / `FriendsOverlayMode` 独立生效。
- 悬浮窗选项逐项点击实测：主界面 常驻显示 → 在线显示；永不显示 → 隐藏；断联时显示 → 在线隐藏；好友界面 永不显示 → 隐藏；断联时显示 → 在线隐藏；常驻显示 → 始终显示。每次点击即时写入 `settings.json` 并同步到两个 Steam 窗口，界面选中态同步刷新。
- 旧版设置迁移：分别用旧版 `OverlayMode = FriendsOnlyAlways / Never / Always / WhenDisconnected` 的 `settings.json` 启动验证，映射结果分别为（主断联/好友常驻）、（主永不/好友永不）、（主常驻/好友常驻）、（主断联/好友断联），旧版 `HideTrayIcon=true` 在 `FriendsOnlyAlways` 下保留隐藏状态。
- 悬浮窗外观与交互（脚本版本 4）：两个窗口内均注入单色闪电 SVG；读取 Shadow DOM 计算样式确认 `box-shadow` / `filter` / `text-shadow` 均为 `none`；左键点击触发回连请求；右键点击弹出与托盘共用的菜单，菜单含「构建版本：1003」。菜单第二项状态行同时显示两个窗口的悬浮窗模式与注入状态（如「主界面 断联时显示 ✓ · 好友界面 常驻显示 ✓」）。
- 悬浮窗右键菜单：在托盘图标隐藏的状态下，右键好友列表悬浮窗可正常弹出菜单；菜单被强制切到前台，点击「设置…」可成功打开设置窗口（修复了后台进程弹出菜单被 Steam 抢焦点导致无法点击的问题）。
- 隐藏托盘图标（1003 新规则）：只要主界面或好友界面**至少一个**悬浮窗为「常驻显示」就允许开启。实测默认好友界面常驻时开启写入 `HideTrayIcon=true`；主界面常驻 + 好友界面断联时显示时同样可开启并保持；两个都非「常驻显示」时点击开关无效，若隐藏中把最后一个常驻窗口改为非「常驻显示」则自动写回 `HideTrayIcon=false`、日志记录“两个悬浮窗均未常驻显示，已自动取消隐藏托盘图标”并恢复托盘图标。
- 图标风格：设置页 4 张预览卡片（经典八木天线 / 极简闪电 / 霓虹链环 / 信号电波）均可点击并即时保存；`settings.json` 的 `TrayIconStyle` 写入 `Signal` 等值后托盘图标即时刷新；`docs/tray-states.png` 为 4 风格 × 4 状态预览；`assets/app.ico` 已用经典八木天线重新生成（16/20/24/32/40/48/64/128/256 多尺寸），设置窗口标题栏图标、页头图标与默认托盘图标均使用该经典图标。
- 构建版本：界面显示均为 1003——设置窗口标题「SteamRelink 设置 · 构建版本 1003」、页脚「构建版本 1003」、托盘/悬浮窗右键菜单「构建版本：1003」、exe 文件版本 `1.0.1003.0`；1003 时已更新对应截图（本次交付已重拍为 1004 版本）。
- EXE 图标（`dist\SteamRelink.exe`）：枚举 PE 图标资源确认包含 16/20/24/32/40/48/64/128/256 共 9 个尺寸，且每个帧与 `standalone\assets\app.ico` 逐字节一致；256px 帧为经典八木天线；`Shell` 读取的 exe 图标已刷新为八木天线，并在发布后调用 Shell 通知刷新图标缓存。
- 断联自动回连：`SteamClient.User.GoOffline()` 模拟断联 → 两窗口出现琥珀色悬浮窗 → 约 2 秒后自动尝试 → 恢复在线后两窗口隐藏（或按所选模式同步）。观察到一次恢复约 13 秒时先报超时失败、下一轮轮询随即 Connected 的边界情形（12 秒阈值未改动）。
- 设置与通知：开机启动写入/删除 `HKCU\Run\SteamRelink`、自动回连与周期、主界面/好友界面悬浮窗模式、隐藏托盘联动、图标风格、总通知与 5 个分项通知均逐项点击验证并写入 `settings.json`；关闭总通知后子开关禁用且保持原值。
- 启动确认流程：Steam 已带调试参数在线时不弹窗；Steam 运行但无调试端口弹出「需要重启 Steam」（默认“否”）；Steam 未运行弹出「启动 Steam」（默认“否”）；选“是”后才执行启动/重启。
- 单实例：再次运行 exe 不启动第二进程，会唤出设置窗口；托盘菜单「退出 SteamRelink」实测正常退出并清理悬浮窗 DOM。
- 自动回连失败尝试分支（连续失败按周期重试）未在真实断网环境验证，仅做了逻辑审查；离线状态用 `GoOffline` 模拟，与真实断线共用同一套客户端状态机。
- “Steam 启动集成”的启用/撤销仍只通过只读预览验证发现逻辑，未在测试中修改本机 Steam 启动项与快捷方式；实际写入由用户点击“启用…”并确认后执行。