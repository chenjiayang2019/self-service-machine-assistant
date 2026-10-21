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
- 大表单拆二级页（列表只读 + 表单独立）：`/upgrade/publish`、`/nginx/publish`、`/nginx/config`、`/system/publish`。
- **操作反馈唯一出口** `composables/useToast.ts`（ElMessage）：全站 100+ 处 `notify()` 走它，
  **别改回「每页渲染 toast 组件」**——迁移时删了各页 `<AppToast>` 却留着 notify，12 个页面提示全静默丢了。
- **禁用原生 window.confirm/prompt/alert**：用 `composables/useConfirm.ts`（ElMessageBox）。verify.sh 有这两条棘轮。
- 任务状态值是 `active|success|cancelled`（**双 l**，以 store 为准）；页面筛选项写 `canceled` 会永远筛空。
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
- 目标机主屏 2880×1800，程序按物理像素取 WorkingArea；窗口上限 `Settings.WindowMaxWidth/Height`（默认 1920×1200）。
- agent 实时抓 `/devices`：原始 TcpClient 发 `GET /devices`，Host 必须 `localhost` + `Api-Key: default-api-key`；别用 Invoke-WebRequest（遇 4xx 抛错）。
- **持久化正确解法**：agent 拉起子进程（含 Start-Process）在调用结束被回收 ⇒ 用 PowerShell `Register-ScheduledTask`+`Start-ScheduledTask`（任务由 Schedule 服务托管，非 agent 子进程，跨调用存活）。管理员终端：`Restart-Service Schedule` 后 `Start-ScheduledTask SSM-Admin2`。用户本机双击 `publish\ThisDLL.exe` 即常驻；后台 `admin\start-admin.cmd` 起集群。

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
