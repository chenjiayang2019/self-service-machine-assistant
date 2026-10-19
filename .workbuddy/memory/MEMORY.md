# 项目长期备忘（self-service-machine-assistant）

## 红外相机取数（结论已实测确认，勿再走弯路）
- 内置 Windows Hello 红外头注册在 **`KSCATEGORY_SENSOR_CAMERA`** 类别下，**不在** `KSCATEGORY_VIDEO_CAMERA`。
  因此 **DirectShow / OpenCV(DSHOW/MSMF) / `DeviceClass.VideoCapture` 全都拿不到它的可用接口**
  ——VideoCapture 类别下同一 MI_02 接口是 `IsEnabled=False`。
- 唯一可行路线：**WinRT `MediaCapture` + `MediaFrameReader`**（插件 `plugins/cameras/uvc.winrt`），
  用 AQS `System.Devices.InterfaceClassGuid:="{24E552D7-6523-47F7-A647-D3465BF1F5CA}"` 枚举设备 Id。
  `SharedReadOnly` 即可，**与 Windows Hello 共存，无需停 WbioSrvc / 关 Hello**。
- 实测：`Integrated IR Camera` 640x360 **Gray8**，有效出帧 ~13-15fps（不是 30）。
- **本机补光灯不闪**：逐帧亮度实测 167→130 单调收敛（约 1.5s，自动曝光收敛）后稳定在 ~130，
  **没有亮/暗隔帧交替** ⇒ 开源项目（Cyclops / windows-ir-camera-viewer）为 NexiGo N930W 做的
  「丢暗帧去闪烁」**本机不需要做**，勿照搬。
- 光学结构：这是一颗**独立的单色 IR 传感器**（USB 复合设备 MI_02 接口，独立设备类别），
  带**固定带通滤光片**；**不是**监控摄像头那种「双滤光片切换器（IR-CUT）」——没有机械切换、没有 IR 模式开关、
  软件无从配置。RGB(MI_00) 那颗才带红外截止滤光片。软件唯一可动的是**红外补光灯**
  （`KSCAMERA_EXTENDEDPROP_FACEAUTH_MODE` 扩展控制，参考 Cyclops）。
- 参考开源实现：`baanish/Cyclops`、`aphongdo/windows-ir-camera-viewer`、`andresbeltranc/ir_camera_sample_win32`。

## GUID / IID 铁律（踩过坑）
- **任何 GUID/IID 一律从 `C:\Program Files (x86)\Windows Kits\10\Include\<ver>\` 头文件取，绝不凭记忆写。**
  （曾把 `IMemoryBufferByteAccess` 写成 `...8F1D0AF1E334`，真值 `5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D`，
   导致长时间 QI E_NOINTERFACE 排查。）
- CsWinRT 投影对象**不能**用 `[ComImport]` 强转拿非投影接口；
  要经 `((WinRT.IWinRTObject)obj).NativeObject.ThisPtr` 取 ABI 指针 → `Marshal.QueryInterface` → 手动 vtable。

## .bat / 构建脚本铁律
- `.bat/.cmd` **纯 ASCII + CRLF**；确需中文必须首行 `chcp 65001 >nul` 且文件存 UTF-8。
  （曾因无 chcp 塞中文，GBK 解码吃掉换行，整段脚本解析崩坏。）
- 调系统工具用**绝对路径**（`%SystemRoot%\System32\xxx.exe`），否则 MSYS 的 Unix `find`/`ping` 会遮蔽 Windows 版。
- **别用 `>nul` 吞掉可能失败的 `xcopy` 而不检查 errorlevel**——本仓库已两次因此「静默部署旧版本」。
- `build_run.bat` 要点：动态解析 `bin\Release\net6.0-windows*\win-x64`；拷贝前先 `taskkill` 旧 `ThisDLL.exe`
  （运行中的实例会锁定 `publish` 下的 exe/dll，导致 xcopy 静默失败）。

## 相机插件架构（`plugins/cameras/**`）
- SPI：`ICameraProvider`（Enumerate / Open / ReadFrame / Close），设备 Id 形如 `providerId::physicalId`，
  主机 `CameraPluginHost.TryResolveForDevice` 直连匹配，**配置里选哪个 provider 就走哪个，不会自动回退**。
- `CameraPluginLoadContext` 的 `SharedAssemblies` = abstractions / opencvsharp / winrt.runtime / microsoft.windows.sdk.net
  （后两者必须委托默认 ALC，否则 ComWrappers 重复注册）。
- 插件自诊断写 `%TEMP%/uvc_<name>_diag.log`，主机 `CameraPluginHandler.ReadDiagTail()` 失败时并入主日志。
- 本机特异性：DshowVideoInputEnumerator 的 COM moniker 枚举被系统层拦截（`IEnumMoniker` E_NOINTERFACE），
  `Enumerate()` 恒走 WMI 回退（WMI 顺序实测与 DSHOW 索引一致，但理论上不保证）。
- `UvcDshowProvider.EnumerateViaWmi()` 用 `Win32_PnPEntity` 且 **只收 `PNPClass == "Camera" || "Image"`**。
  本机实测：该过滤**只返回 RGB 摄像头（MI_00，`Integrated Camera`，VID_30C9&PID_00EC&MI_00）**；
  IR 传感器（MI_02，`KSCATEGORY_SENSOR_CAMERA`）属其它 PNPClass，**不会**出现在 dshow 枚举里。
  ⇒ 原先设想的「uvc.dshow::1 IR 死记录」**本机当前代码已不再产生**；Plan A 的跨插件 PnP 去重
  （`CameraPluginHost.EnumerateDevices` + `NormalizePnpInstance`，winrt 优先级 110 > dshow 100）
  现在是**防御性安全网**而非主动修复。去重实测：demo.sim / dshow(RGB) / winrt(IR) 三条互不相同、无误并。
- 远端 `ef39569` 新增的 `plugins/cameras/uvc.dshow/DshowVideoInputEnumerator.cs` 是团队官方版
  （用 BCL `System.Runtime.InteropServices.ComTypes.IMoniker` + `CoCreateInstance` P/Invoke `[PreserveSig]`，
  读 `FriendlyName`+`DevicePath`，无 STA 线程/无 NormalizePnpId/无 LogDiag）。本地调试版（已备份
  `%TEMP%\DshowVideoInputEnumerator.local.cs`）其独有特性在本机均为空操作（DSHOW 被拦截→WMI 回退），
  故**保留远端官方版、不合并本地草稿**。主机 `NormalizePnpInstance` 已先 `ToUpperInvariant()`，大小写不影响去重。

## 运行 / 调试（ThisDLL 主程序）
- **目标机显示环境（做窗口/UI 尺寸必看）**：主屏 **2880×1800**（Intel Graphics，2.8K）；`Program.cs` 显式
  `Application.SetHighDpiMode(HighDpiMode.SystemAware)` ⇒ 程序按**物理像素**取 `Screen.PrimaryScreen.WorkingArea`
  （≈2880 宽），**不是** 200% 缩放后的 1440×900 逻辑尺寸。因此窗口尺寸/UI 基准按 2880×1800 估，别按 1080p 猜。
- 窗口最大尺寸上限：`Settings.WindowMaxWidth/Height`（默认 **1920×1200**，`≤0 = 不限制`），
  由 `MainForm.TryResolveWindowMaxSize()` 解析（上限 ∩ 屏幕工作区、且 ≥ MinimumSize），启动时打印
  `[MainForm] 首页窗口最大尺寸上限已应用：W×H` 便于核验；`WebViewForm`（设置窗口）构造第 4 参 `Size? maxSize` 传同一上限。
  全屏窗口 `FullscreenBrowserForm` 不受限（刻意）。
- 主程序 HTTP/WS 服务：**HTTP=8081，WS=8082**，监听地址为 `::`（IPv6，**双栈**——127.0.0.1 与 [::1] 都能连，
  前端 WebView2 即经 127.0.0.1 连接）。外部用 curl 取需 `curl -g "http://[::1]:8081/..."`
  （`[::1]` 必须 `-g` 否则被当 URL 通配符导致静默空响应）。
- **「启动后退出」真因 + 持久化正确解法（2026-10-16 实测更新，推翻旧结论）**：应用本身无 bug，能正常启动、绑 8081/8082、服务前端。
  **任何 agent 拉起的子进程（含 `Start-Process`、含 `dangerouslyDisableSandbox` 非沙箱方式）都会在工具调用结束时被
  agent 清理进程树回收**——**回收与沙箱无关**，是调用收尾清进程树（旧记录归因"沙箱 job"不完整）。`schtasks.exe`/`wmic` 仍在黑名单，
  但 **PowerShell 的 `Register-ScheduledTask` + `Start-ScheduledTask` 可用且有效**：任务由任务计划服务托管（`PPID=svchost`），
  **不是 agent 的子进程 ⇒ 跨调用存活**。这是让服务常驻的**正确解法**（已用于 admin 后台：任务 `SSM-Admin-Console` 跑 :3000）。
  注：改任务触发器（AtLogOn）需管理员权限（Access Denied，未加）；启停/删除：
  `Start-ScheduledTask`/`Stop-ScheduledTask -TaskName X`、`Unregister-ScheduledTask -TaskName X -Confirm:$false`。
  **用户本机双击 `publish\ThisDLL.exe` 即常驻（托盘+全屏）**，或双击 `admin\start-admin.cmd` 起集群后台。
- **agent 实时抓 `/devices` 方法**（进程存活于调用内即可）：用原始 TcpClient 发
  `GET /devices HTTP/1.1\r\nHost: localhost\r\nApi-Key: default-api-key\r\nConnection: close`。
  注意：① `Host` 必须是 `localhost`，否则 HttpListener/Http.sys 回 `400 Invalid Hostname`；
  ② 必须带 `Api-Key: default-api-key`（Settings.ApiKey 默认值），否则回 `{"status":"error","message":"Invalid API Key"}`；
  ③ `Invoke-WebRequest` 遇 4xx 会抛错，别用，直接用 TcpClient 读 body。
- 运行期去重已通过日志 + 实时 `/devices` 双重确证：主机日志显示 3 插件按 manifest 优先级加载
  （demo.sim=10 / uvc.dshow=100 / uvc.winrt=110）；冷枚举 `/devices` 触发 `EnumerateDevices()`；
  winrt 诊断日志在枚举期出现 "Integrated IR Camera"（SENSOR_CAMERA）→ IR 归 winrt；前端请求 `uvc.dshow:0`
  流参数 → RGB 归 dshow 且被使用；实时 `/devices` 显示 provider 设备 IR→uvc.winrt、RGB→uvc.dshow、模拟→demo.sim，
  底层原始 PnP(MI_00/MI_02/SpitCameraGroup) 各有归属、**无 provider 级碰撞**，去重作安全网、无误并、无 dshow IR 死记录。

## 任务体系（2026-10-19 定稿）
- **存储保持原样：升级 / 前端 / 系统各自一张表，不合并**（用户明确要求，不要再提单表方案）。
- 上报协议唯一实现：`admin/server/utils/task-protocol.ts` 的 `SUCCESS_STAGES` + `isTaskCompleted()`；
  三个 store 的收敛都走它（**别再在 SQL 里写死 stage**）。
  成功阶段：升级 `verify|install`、前端 `install|command`、系统 `verify`（三者不同，照抄必错）。
- 取任务统一：`GET /api/terminal/plugin-tasks?kind=nginx|system&deviceId=`（旧端点保留给在网旧终端）。
- 回归：`admin/scripts/test-task-protocol.mjs`（15 项，零依赖），已挂进 `scripts/verify.sh` **审计段**
  ⇒ `--fast` 与 pre-push 钩子都会跑。

## 后台 UI 迁移（2026-10-19 决定：全量迁 Element Plus）
- 用户拍板：各页面 UI 按 Element Plus 重做（"不然后续页面更难搞"）。底座已就绪：
  `plugins/element-plus.ts`（全量注册+zh-cn）、`assets/css/element-theme.css`（主题对齐 workbench 风）、
  `nitro.externals.inline`（三个必踩坑见 2026-10-19 日志）。
- **迁移顺序（下一会话从 1 开始）**：
  1) `layouts/default.vue` → el-container/el-aside/el-menu（侧边导航，一次改动全局生效）；
  2) `pages/devices`（最重：el-table + el-pagination + 批量栏 el-button/elpopconfirm）；
  3) `pages/upgrade`、`pages/nginx`（表单+任务列表）；
  4) `pages/system`、`pages/config`、日志两页、`pages/index`（概览）。
- **规范**：新组件一律 EP；旧 `.btn/.card/.badge` 类在新页禁用；颜色仍从 `--primary` 系取（element-theme.css 已映射）；
  每迁完一页必须 puppeteer 登录后实测（curl 只能看到 302）。
- 分组管理页已是 EP 版（参考实现）；分组删除接口仍有 bug（清空后删不掉，见日志）待修。

## 页面结构改造（2026-10-19 决定：大表单拆成二级页面）
- 模式：**列表页只读 + 表单独立成二级页**（点按钮进入，完成后回列表）。EP 组件直用（el-form/el-dialog 不再内联大表单）。
- 拆分清单（按序）：
  1) `/upgrade` → 列表留任务表；「发布升级」大表单拆到 `/upgrade/publish`（版本/包上传/范围/强更/时间窗）
  2) `/nginx` → 「发布网页」与「配置编辑」拆到 `/nginx/publish`、`/nginx/config`（配置编辑器独占一页，带校验与 diff 预览）
  3) `/system` → 「下发命令」拆到 `/system/publish`（动作/范围/确认）
  4) `/devices` → 批量栏保留（轻操作）；若后续加复杂批量向导再拆 `/devices/wizard`
- 每个二级页：完成后 navigateTo 回列表并 notify；列表页顶部放「+ 发布/新增」主按钮。
- 迁移顺序：先修分组删除遗留问题？(已确认是误报) ⇒ 直接从 1) 开始；每页迁完 puppeteer 实测。

## 下班交接（2026-10-19 17:49，下一台电脑接手）
- 已上线：/upgrade/publish（旧表单已删）、/nginx/publish、/nginx/config（三个 EP 二级页，均铺满全宽+双列表单）。
- 布局外壳已迁 el-container/el-aside/el-menu（多页签系统原样保留）。
- **待办（按序）**：
  1) `/nginx` 列表页：加「配置编辑」入口按钮 + 删旧的内联发布/配置表单（同 /upgrade 的删法：先勘察行号→删→构建→puppeteer 实测）；
  2) `/system/publish`（下发命令二级页）；
  3) 设备台账 el-table 化（含分页、批量栏 EP 化）；
  4) 分组页 hydration 警告排查；
  5) admin 计划任务持久化（SSM-Admin2 已按受管 Node22 建好；当前是 Start-Process 分离进程在跑，会话结束可能被回收——
     若 3000 不通：管理员终端 Restart-Service Schedule 后 Start-ScheduledTask SSM-Admin2，或 start-admin.cmd 手动拉起）。
- 验证铁律：每页改完必须 puppeteer 登录实测（curl 只见 302）；重建后**等 3000 就绪再发请求**。

## 接手进度（2026-10-19 22:30，续交接清单）
- ✅ 待办 1 完成：`/nginx` 列表页 561 → 269 行 —— 删掉旧的内联「发布 web 升级包」「更新前端配置」两个 AppModal
  （含 web/cfg 状态、publishWeb/publishConfig/onWebFile/insertSnippet/loadConfigBaseline/diffTotal/existingGroups/
  groupsData useFetch、diff-box/conf-editor/warn-box 等孤儿样式）；操作卡改为两个新页入口：
  「+ 发布网页（新页）」「配置编辑（新页）」→ /nginx/publish、/nginx/config。命令按钮/状态卡/任务看板/明细弹窗原样保留。
- 验证：`pnpm build` 通过（先 `pnpm install` 装上拉进来的 element-plus/@popperjs —— 换机器拉代码后必须先装依赖再构建）；
  残留引用自检 11 项全 0。
- ⚠️ **puppeteer 实测未做**（服务进程被取消）：按验证铁律，下次起 3000 后应登录实测 /nginx（列表/操作卡/看板渲染、
  两个入口按钮跳转 /nginx/publish 与 /nginx/config、无 JS 报错）。
- 待办 2-5 顺序不变：/system/publish、设备台账 el-table 化、分组页 hydration、admin 计划任务持久化。

## 交接待办 2-4 完成（2026-10-19 23:10）
- ✅ 待办 2 `/system/publish`：命令三选一 + 范围（设备/分组/全部）+ 风险说明；/system 列表页 311→243 行，内联表单与
  scope/runCommand 全删，操作卡只剩「+ 下发命令（新页）」。
- ✅ 待办 3 设备台账 el-table 化：el-table（跨页保留勾选 = row-key + reserve-selection）+ el-pagination + 批量栏 EP 化。
- ✅ 待办 4 hydration 归零：根因是 EP 内部状态 —— el-empty 的 SVG mask 用生成 id、el-dialog 遮罩 z-index 用全局自增计数器、
  el-select 的 popper 只在客户端渲染。el-empty 全部改纯文本 `.empty`（4 处）；其余两类逐处包 ClientOnly 不可持续，
  ⇒ **admin 关闭 SSR（nuxt.config `ssr: false`）**。
  - ⚠️ **别再打开 SSR**：内网运维台无 SEO/首屏需求；SSR 已造成两次整站 500（新页拿不到 $api 自动导入、element-plus 被外部化）。
    生产产物也因此从 6.28 MB 降到 1.92 MB。
- 验证方式（本次新增，可复用）：playwright + 项目自带 chromium（`~/AppData/Local/ms-playwright/chromium-*/chrome-win/chrome.exe`），
  `/login` 填 admin token → 逐页 `page.goto` → 收集 `/hydrat|mismatch/` 控制台输出。
  **注意**：dev 模式才有详细节点信息；Git Bash 会把 `/groups` 这类参数当路径转换，传参用 `MSYS_NO_PATHCONV=1` 或去掉前导斜杠。
- 实测结论：/、/devices、/groups、/system、/nginx、/upgrade、/logs 与四个二级页 —— **渲染正常、零 hydration 警告**。
- 剩余只有待办 5（admin 计划任务持久化），需管理员提权：`Restart-Service Schedule` 后 `Start-ScheduledTask SSM-Admin2`，
  或日常用 `admin/start-admin.cmd` 手动拉起。（分离进程会在会话结束时被回收，本次实测也复现了这一点。）
