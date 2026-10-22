# 项目长期备忘（self-service-machine-assistant）

## 后台 UI 状态（2026-10-20 定稿）
- **全量 Element Plus 迁移完成**：9 页面 + 3 二级页全部 EP 化，13 路由 puppeteer 实测 13/13 零报错。
- **关闭 SSR**（`nuxt.config ssr:false`）：内网运维台无 SEO 需求；SSR 曾两次整站 500，关后产物 6.28→1.92 MB。**别再开 SSR**。
- **不做触摸屏适配**（用户明确）：后台是鼠标运维台，`size="small"` 即最终形态。
- 验证铁律：每页改完必须 puppeteer 登录实测（curl 只见 302）；重建后等 3000 就绪再发请求。
  **测 SPA 行为必须站内点击导航**，`page.goto()` 等于刷新整页，keepalive 之类的「保留状态」断言会假阴性。
  页面 `definePageMeta({ keepalive: true })` 是生效的：Nuxt 的 `page.js` 会把 `route.meta.keepalive` 透传给 `<NuxtPage>`。
- `nuxt build` 走 esbuild **只转译不做类型检查**，类型错误会静默累积（曾有 7 处）；
  `verify.sh` 已挂 `tsc --noEmit` 关卡（~6s），别绕过。
- **`tsc --noEmit` 不解析 `.vue`**（只查 .ts）：`.vue` 的 script 里引用不存在的变量时，
  tsc 与 `nuxt build` 都不报错，运行期直接渲染成纯文本 `500 xxx is not defined`，**控制台无任何错误**。
  ⇒ UI 改完必须浏览器实测，且巡检要断言正文（`^\s*500\b|is not defined|Cannot read propert`）。
  puppeteer 起不来时用 `msedge --headless=new --remote-debugging-port=9333 --user-data-dir=…`
  + `puppeteer.connect({browserURL})`，且浏览器要与测试跑在同一次 bash 调用里（否则被回收）。
- 大表单拆二级页（列表只读 + 表单独立）：`/upgrade/publish`、`/nginx/publish`、`/nginx/config`、`/system/publish`。
- **操作反馈唯一出口** `composables/useToast.ts`（ElMessage）：全站 100+ 处 `notify()` 走它，
  **别改回「每页渲染 toast 组件」**——迁移时删了各页 `<AppToast>` 却留着 notify，12 个页面提示全静默丢了。
- **禁用原生 window.confirm/prompt/alert**：用 `composables/useConfirm.ts`（ElMessageBox）。verify.sh 有这两条棘轮。
- 任务状态值是 `active|success|cancelled`（**双 l**，以 store 为准）；页面筛选项写 `canceled` 会永远筛空。
- **三个任务页共用 `composables/useTaskBoard.ts`**（筛选/分页/设备明细/取消）：加列可以，别再各写一份看板逻辑；
  接口约定「同形状」——明细 `${base}/tasks/{id}/reports`、取消 `PATCH ${base}/tasks/{id}`。
  错误文案统一走 `composables/useApi.ts` 的 `errText()`（会多吃一层 `data.data.message`），别再写内联三元。
- **接口少字段是这类页面最常见的不报错 bug**：页面按 `row.groups` 渲染、接口只给了 `group`，
  分组列就恒显示「-」。凡是「设备形状」的接口（`/devices`、`/system/status`、`/nginx/status`）
  必须同时返回 `group`（主分组，兼容）与 `groups`（完整归属）。回归：`admin/scripts/test-admin-api.mjs`。
- **表格列宽会静默吃列**：`el-table` 列宽合计 > 容器时，尾部列被 `fixed` 列压住，而横向滚动条
  `el-scrollbar__bar` 默认只在 hover 才画 ⇒ 数据在、滚得到、没人知道。加列/改列宽后必须量
  「表头列宽之和 vs `.el-table` 宽度」（1440 视口容器 = 1134）。长 ID 用单行省略 + `show-overflow-tooltip`。
- **`show-overflow-tooltip` 对 `el-link` 里的文字无效**：文字实际在 `.el-link__inner`（EP 默认 inline-flex
  原子盒），`text-overflow` 不作用于原子盒内部 ⇒ 尾巴被硬切且无提示。要让 `.el-link__inner` 变成会截断的块，
  并补原生 `:title`（内部一截断，cell 不再溢出，EP 就不会弹 tooltip 了）。
- 顶栏标题只有 `layouts/default.vue` 的 `TITLE_RULES` 一张表（前缀→标题）；加页面时**只改这里**，
  别再写第二处 `startsWith` 兜底（`/groups` 就这样被漏成「概览」）。根路径必须特判 `path === '/'`。
  页签恢复也走同一张表（`titleFor()`），**不要信 sessionStorage 里存的 title**。
- 迁移踩坑：① 命令行文本命令改中文源文件会变乱码/截断，一律用 Edit/Write 工具；② Edit 替换"模板+样式"时 old_string 必须闭合到 `</style>`。
- **别用「布局类 + 原生标签」选择器给控件上样式**（`.toolbar input`、`.card select`…）。
  `.toolbar input`(0,1,1) 会盖掉 `.el-select__input`(0,1,0)，把 el-select 内部 input 刷成不透明白底，
  而选中文案 `.el-select__placeholder` 是 `z-index:-1` 垫在它下面 ⇒ **选完设备输入框一片空白**
  （2026-10-20 /logs 实测）。verify.sh 已有第三条棘轮拦住这类写法；调 EP 请用 `.el-*` 或 `:deep()`。
- **EP 输入类控件的边框是 inset box-shadow，不是 border**：`el-input__wrapper` / `el-select__wrapper`
  靠 `0 0 0 1px var(--el-border-color) inset` 画框。主题里写 `box-shadow: none` 会连边框一起抹掉
  （白底无框糊在白卡片上）。扁平化只给 `.el-button`，输入类交回 EP 自绘（hover/focus 态同一套）。
- 重建 `.output` 后**必须重启 node 服务**，否则旧 HTML 指向已删除的 chunk，全站 404：
  沙箱下用 `CODEBUDDY_SAFE_DELETE_ENABLED=0 node node_modules/nuxt/bin/nuxt.mjs build`（只放开构建缓存清理）；
  重启用 `Register-ScheduledTask SSM-Admin-Console` + `Start-ScheduledTask`（`Start-Process` 会被回收）。
  - **`nohup ... &` 起的 admin 活不过一次 Bash 调用**（子进程被回收）；`:3000` 探活要用 `Start-ScheduledTask` 才稳。
  - **`SSM-Admin-Console` 可能卡在 `Queued`**：任务 Settings `DisallowStartIfOnBatteries=True`，
    电池供电时直接拒绝启动（agent 无权限改任务设置）。变通：在**同一次 Bash 调用内**
    `node .output/server/index.mjs &` + 跑接口契约 + `kill $!`，进程不会跨调用被回收。
  - **`e2e-upgrade-test.ps1` 会先杀 3000 上所有 `index.mjs`，包括计划任务起的那个** ⇒ 跑完 e2e 必须重启任务。
- **本机 `dotnet` 只有 .NET 6 运行时、没有 SDK**（`dotnet --list-sdks` 为空）⇒ `verify.sh` 的
  `[4] 终端构建` / `[5] 单元测试` 直接跑不了。纯 admin 前端改动不阻塞；**改 C# 前先装 SDK**。
- **UI 实测工具链**：puppeteer 不在项目依赖里。装到
  `C:\Users\LF202\.workbuddy\binaries\node\workspace`（`npm i puppeteer-core`），
  `executablePath` 用 `C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe`（本机无 Chrome）。
  `requestfailed` 的 **`net::ERR_ABORTED` 多半是 goto 连跳掐断 in-flight 请求的假阳性**（单页停留 4s 实测为 0），
  统计 console 错误别用连跳计数。设备列表进详情是 `<NuxtLink>`，选择器用 `a[href^="/devices/"]`（非概览页的 `.id-link`）。

## 任务体系（2026-10-19 定稿）
- 存储保持原样：升级/前端/系统各自一张表，不合并。
- 上报协议唯一实现：`admin/server/utils/task-protocol.ts` 的 `SUCCESS_STAGES` + `isTaskCompleted()`；三 store 收敛都走它，别在 SQL 写死 stage。
- 成功阶段：升级 `verify|install`、前端 `install|command`、系统 `verify`（三者不同）。
- 取任务：`GET /api/terminal/plugin-tasks?kind=nginx|system&deviceId=`。
- 回归：`admin/scripts/test-task-protocol.mjs`（15 项零依赖），挂进 `scripts/verify.sh` 审计段。
- **按分组下发口径**（2026-10-20 修）：设备归属 = `device_group_members` ∪ `devices.group_name`（主分组）；
  匹配与计数一律走 `isDeviceInAnyGroup()` / `countDevicesInGroups()`，只比 `group_name` 会静默漏掉非主分组设备（看板还显示目标 0）。
  写分组也必须清旧成员行（统一 `setDeviceGroups`）。回归：`admin/scripts/test-group-scope.mjs`（20 项）。

## ThisDLL 主程序（C# 终端侧）
- HTTP=8081 / WS=8082，监听 `::`（IPv6 双栈）；外部 curl 取需 `curl -g "http://[::1]:8081/..."`。
- **窗口尺寸（2026-10-22 重做）**：现场分辨率混装 + 125%/150% 缩放 ⇒ 统一走
  `src/UI/Forms/WindowLayoutLogic.cs`（纯逻辑、无 Screen 依赖、可单测）。规则：按屏幕工作区
  等比收敛到 **7:4**，默认占工作区 **88%**（`Settings.WindowAutoFit=true` / `WindowFitPercent=88`）。
  **自适应模式忽略 settings 里的历史 WindowWidth/Height**（保留字段仅供 `WindowAutoFit=false` 时用）。
  位置恢复必须过 `EnsureVisible`（越界⇒居中），否则换分辨率后窗口会整块跑到屏幕外、现场只会报"程序打不开"。
  - ⚠️ **DPI 认知已修正（探针实测）**：SystemAware 下 `Screen.WorkingArea` 是**物理像素**
    （本机 2880×1800@175% 实测报 2880×1800，不是逻辑 1920×1200）——旧结论「按工作区比例天然 DPI 无关」是错的。
    **主窗口/弹窗的正确缩放 = `DeviceDpi / 96`**（跟随 Windows 显示缩放）；
    弹窗（CountdownLayout v2）已改，**主窗口（WindowLayoutLogic）仍是旧的「工作区/1920」方案，
    在 175% 屏上会比 Windows 标准小 14%，待迁移**。
  - **字体 pt 绝不乘缩放系数**：pt 是物理单位，渲染自动随 DPI 放大；再乘就是双重缩放、文字挤爆容器。
  - **`MaximumSize` 必须 ≥ `MinimumSize`**，否则 WinForms 抛异常、程序启动即崩。
    极端小屏真会踩到：1024×768@150% ⇒ 工作区 683×512，按 7:4 算出 683×390 < 最小高 400。
    已在 `KeepAspect` 守住并以单测锁定，别删那条用例。
- 目标机主屏 2880×1800。旧行为"上限写死 1920×1200"在 2.8K 屏上只占 44% 面积，已废弃。
- agent 实时抓 `/devices`：原始 TcpClient 发 `GET /devices`，Host 必须 `localhost` + `Api-Key: default-api-key`；别用 Invoke-WebRequest（遇 4xx 抛错）。
- **持久化正确解法**：agent 拉起子进程（含 Start-Process）在调用结束被回收 ⇒ 用 PowerShell `Register-ScheduledTask`+`Start-ScheduledTask`（任务由 Schedule 服务托管，非 agent 子进程，跨调用存活）。管理员终端：`Restart-Service Schedule` 后 `Start-ScheduledTask SSM-Admin2`。用户本机双击 `publish\ThisDLL.exe` 即常驻；后台 `admin\start-admin.cmd` 起集群。

## 鉴权与令牌（2026-10-22 起有角色）
- **admin-token.ts 是唯一令牌来源**：`resolveAdminToken()`（管理员）/ `resolveReadonlyToken()`（只读，可选）/
  `resolveTokenRole()`（判定角色，admin 优先）。中间件与「二次验证」必须共用它，别各读一份。
- **只读令牌**：`data/admin-token-readonly`（或 NUXT_ADMIN_TOKEN_READONLY），能看全部页面，
  写方法（POST/PUT/PATCH/DELETE）在 admin-auth 中间件一律 403 + 审计；删除文件即吊销、立即生效
  （每请求重读文件，无缓存）。未配置时角色不存在，行为与旧版一致。
- **审计不变量**：写操作在中间件被拦 ⇒ 操作日志里的写操作必然出自管理员（无需 actor 列）。
- 新增 `GET /api/admin/me` 返回 `{ role }`（登录页/顶栏徽标用；仅展示，权限始终服务端强制）。
- **服务端抛错一律用 `fail()`（http-error.ts），别手写 createError**：手写只给 statusMessage 时
  body.message 是英文短语，errText 按「body.message → body.data.message」取值会把中文提示顶掉
  （登录失败曾显示「Unauthorized」，已修）。

## 空闲检测（2026-10-22 重做，别再退回消息过滤器）
- 现场症状：任务日志 `等待空闲（当前已空闲 0 分钟 < 阈值 N）` 分钟数**恒定 0**、任务永不执行。- **不要用 `IMessageFilter` 当空闲判据**：主界面是 WebView2，输入由 `msedgewebview2.exe` 子进程处理、
  宿主收不到；且 Chromium 为 hover 效果会**周期性回放 `WM_MOUSEMOVE`**，鼠标静止也刷新「最后输入」。
- 正确判据：`GetLastInputInfo`（会话级硬件输入），实现见 `src/Core/Services/IdleTracker.cs` +
  纯逻辑 `IdleLogic.cs`（可单测，15 个用例）。
- 空闲时长 = **min(启动至今, 系统空闲, 页面心跳至今)**。启动至今那条**不能删**：
  否则「机器空闲 3 小时 + 升级重启」会立刻执行待办 reboot → 重启循环。
- `GetLastInputInfo` 的 `TickCount - dwTime` 必须 `unchecked((uint)...)`，32 位计数 49.7 天回绕，
  int 直接相减会出负数、空闲瞬间归零。
- 页面心跳 `POST /kiosk/activity` 链路**目前无前端调用**（`publish/wwwroot` 里 grep 不到），别指望兜底。
- 若修完仍恒 0 ⇒ 真有持续硬件输入（触摸屏持续上报 / 无线鼠标漂移），用探针区分，不是判据问题。- **门控模型必须是电平语义，别改成"空闲达标→回调执行"**：边沿触发会漏掉「机器一直空闲、任务在空闲期间才下发」
  的场景（永远等不到新的达标瞬间）⇒ 任务永不执行，且表现为"人一碰屏幕就执行了"，比原 bug 更难查。
- 等空闲走 `src/PluginAbstractions/IdleWait.cs`（本地 2 秒轮询、不发请求），达标后 TaskService 的
  `CheckAndProcessAsync` 返回 true → RunLoop 把间隔置 0 **立刻重跑一轮**（重新拉任务 + 重走已失败/已完成守卫），
  延迟 30s→2s、后台压力不变。**不要改 `IPluginContext` 接口**——现场旧插件 DLL 混用会 TypeLoadException。
- 等待日志已节流（同任务首次 + 每 5 分钟），别退回每周期一条。
- **system / nginx 两个 TaskService 共用 `src/PluginAbstractions/IdleGatedTaskService.cs`**：
  检测循环、空闲门控（`IdleGateResult.Execute/Rerun/Cancelled`）、等待文案与日志节流都在基类里，
  两个插件只实现抽象成员 + `OnFirstLoopAsync` 首轮钩子。
  **别再各自写一份循环**（复制两份必然漂移：rerun 语义、节流阈值、异常退避只要一边漏改就出时序 bug）。
  基类依赖用 `InitIdleGate(...)` 注入（**基类构造函数不能引用 this**，传 lambda 会 CS0027）。
  回归：`tests/ThisDLL.Tests/IdleGatedTaskServiceTests.cs`（9 个用例）。
- 等待期间的状态文案靠 `WaitUntilAsync` 的 `onProgress`（默认 30 秒）刷新，
  否则「已空闲 X 分钟」会停在进入等待那一刻；回调异常必须被吞掉，不得影响等待。

## 不可逆操作（关机/系统重启）
- **二次令牌必须在服务端校验**：`POST /api/admin/system/publish-command` 的 `reboot`/`shutdown`
  要求请求头 `X-Confirm-Token`，服务端比对（`server/utils/admin-token.ts`，与中间件同一套解析）。
  前端 ElMessageBox 只是交互引导，绕过它直接打接口照样 403。
- **校验顺序：参数格式（400）→ 二次令牌（403）**。反了会让「scopeType 写错」报 403，
  调用方误以为令牌问题；`test-admin-api.mjs` 已按 400 锁定。
- 终端侧走 `IDangerousActionConfirmer`（可选接口）→ `DangerousActionCountdownForm`（右下角倒计时）。
  **取消必须 MarkFailed + 上报 fail**，不能静默跳过（否则后台永远 active、下一轮再次命中）。
- **确认窗倒计时用独立配置 `ConfirmCountdownSec`（默认 30）**，不要复用 `RebootDelaySec/ShutdownDelaySec`：
  后者语义是「留给终端上报的时间」（现场配的是 15），复用会让现场只有 15 秒反应。
- UI 版式踩过三次：竖排大数字（底部空 70px）→ 圆环包大数字（数字撑满、按钮直角）→ 竖条 + 大数字 + 圆角按钮。
  **大字号数字不要用 Label**：Label 按行高算 PreferredHeight 再垂直居中，控件高度不足会**上下裁切**
  （26pt 以上只剩一条弧）；改用自绘 `TextRenderer.DrawText` + `VerticalCenter | NoClipping`。
  WinForms 单 Label 混不了字号，倒计时数字与说明必须拆两个控件，数字框固定宽度防位数变化时文字左右跳。
- **任何终端窗口/弹窗都不许写死像素尺寸**：缩放一律 `CountdownLayout.ResolveScale(DeviceDpi)` =
  **DeviceDpi / 96**（clamp 1.0~2.5），窗口、圆角、边距同比例缩放；**字体 pt 例外、绝不乘**
  （pt 物理单位渲染自动随 DPI）。写死像素的后果是「2880 屏上只占 14.6%、1080p 上占 25%」。
  注意 SystemAware 下 `Screen.WorkingArea` 是**物理像素**，别再拿它当逻辑像素折算。
  `SSM_COUNTDOWN_SCALE` 环境变量供现场强制指定并排查。
- **缩放 ≠ 布局自适应**：scale 只管整体大小，**文字框宽度必须由 `TextRenderer.MeasureText` 实测推导**，
  否则长文案被 `AutoEllipsis` 切成省略号（用户会以为「没自适应」）。
  `TextRenderer`(GDI) 测量值用于 `Label`(GDI+) 时要放宽 8%+10px，否则长文案差几像素就补点。
  窗口宽度 = clamp(内容实测宽, 最小宽×scale, 工作区 85%)，按钮贴右、文字占剩余空间。
- **自定义缩放的窗体必须 `AutoScaleMode = None`**：WinForms 默认 `Font` 自动缩放会按 DPI
  **再缩一遍子控件**，而字体 pt 只按 DPI 走一次 ⇒ 双重缩放、比例失配、文字被裁。
  96 DPI 下自动缩放是恒等变换，**本地永远复现不出来**，只有现场 125%/150% 才现形。
  同理：大字号/多行文字**不要用 Label**（`PreferredHeight` 垂直居中在高度不足时必裁切），
  用 `TextRenderer.DrawText` 自绘，`VerticalCenter | NoClipping`，矩形高度按实测给足。
- **DPI 探针**：`C:\Users\LF202\.workbuddy\tmp\dpiprobe`（源码+可执行），拷到任何机器跑，
  输出 `dpi-probe.txt`（各屏 Bounds/DeviceDpi/A-B 两组布局对比与结论建议）。
  测尺寸的辅助程序**必须声明 `SetHighDpiMode(SystemAware)`**，否则被 DPI 虚拟化、测出来全是假的。

## 给插件加新能力的正确姿势（重要）
- **不要往 `IPluginContext` 加方法**：现场残留的旧插件 DLL 会因接口方法表不完整 TypeLoadException。
  改为新增**独立可选接口**，插件用 `ctx as IXxx` 能力探测，拿不到就退化到旧行为。
- **`AppPluginHost.ScopedContext` 必须显式实现/转发新接口**：插件拿到的是 ScopedContext
  （不是 PluginContextAdapter），漏了这层转发，能力探测永远是 null——表现为「代码写了但就是不生效」，
  且不报任何错。
  ⇒ 现在能力转发统一放在 `src/PluginAbstractions/PluginCapabilityBase.cs`：
  **新增可选接口只改这个基类一处**，两份上下文自动继承；
  `tests/ThisDLL.Tests/PluginCapabilityForwardingTests.cs` 会反射出契约里所有能力接口，
  少实现任何一边直接失败。

## 红外相机取数（实测确认，勿走弯路）
- 内置 Windows Hello 红外头在 `KSCATEGORY_SENSOR_CAMERA`（非 VIDEO_CAMERA）⇒ DirectShow/OpenCV/VideoCapture 全拿不到。
- 唯一路线：WinRT `MediaCapture`+`MediaFrameReader`（`plugins/cameras/uvc.winrt`），AQS `InterfaceClassGuid="{24E552D7-6523-47F7-A647-D3465BF1F5CA}"` 枚举，`SharedReadOnly` 与 Hello 共存。
- 实测 IR 640×360 Gray8 ~13-15fps；补光灯不闪（自动曝光收敛），NexiGo 去闪烁逻辑本机不需要。
- 独立单色 IR 传感器 + 固定带通滤光片；软件唯一可控是红外补光灯（`KSCAMERA_EXTENDEDPROP_FACEAUTH_MODE`）。

## 相机插件架构（plugins/cameras/**）
- SPI `ICameraProvider`（Enumerate/Open/ReadFrame/Close），设备 Id `providerId::physicalId`，主机直连匹配不回退。
- `SharedAssemblies` = abstractions/opencvsharp/winrt.runtime/microsoft.windows.sdk.net（后两者委托默认 ALC 防 ComWrappers 重复注册）。
- 本机 DSHOW moniker 枚举被系统拦截 ⇒ `Enumerate()` 恒走 WMI 回退（`Win32_PnPEntity` 只收 Camera/Image PNPClass，仅返 RGB MI_00）；IR 归 winrt(MI_02)。跨插件 PnP 去重（winrt 110 > dshow 100）为防御性安全网。

## 铁律（踩坑）
- GUID/IID 一律从 `C:\Program Files (x86)\Windows Kits\10\Include\<ver>\` 头文件取，绝不凭记忆。
- CsWinRT 投影对象不能用 `[ComImport]` 强转非投影接口；经 `((WinRT.IWinRTObject)obj).NativeObject.ThisPtr` → Marshal.QueryInterface → 手动 vtable。
- `.bat` 纯 ASCII+CRLF；中文首行 `chcp 65001 >nul` 且存 UTF-8。调系统工具用绝对路径（`%SystemRoot%\System32\`）。
- 别用 `>nul` 吞失败 xcopy 不查 errorlevel（已两次静默部署旧版）；`build_run.bat` 拷贝前先 taskkill 旧 ThisDLL.exe。
- **命令行的文本读写命令改中文源文件会变 mojibake/截断** —— 一律用 Edit/Write 工具或 git checkout 还原重做。
- 推送会触发 `.git/hooks/pre-push` → `scripts/verify.sh --fast`：棘轮（原生 confirm / useToast 出口 / 原生标签选择器）
  挂了就推不上去，别想着 `--no-verify`（`install-hooks.sh` 就是为这个装的）。
- **本机没有系统级 .NET SDK**。已装隔离 SDK：`C:\Users\LF202\.workbuddy\binaries\dotnet-sdk6`（6.0.428）。
  用前 `export PATH="/c/Users/LF202/.workbuddy/binaries/dotnet-sdk6:$PATH"`，否则 `verify.sh` 的 `[4]` 直接 FAIL。
  dotnet 的**中文输出是 GBK**：`iconv -f GBK -t UTF-8` 只能套在 dotnet 命令上，套到 `verify.sh`（UTF-8）会把日志搅成乱码并截断。
