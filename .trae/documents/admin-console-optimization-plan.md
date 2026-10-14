# 终端控制台 + admin 管理端 优化计划

## Context

上一阶段（nginx 插件化 P0–P6）已完成并冒烟通过。本次是用户提出的 6 条体验/功能优化，横跨三段代码：

- 终端 Web 控制台：单文件 `config/index.html`（由 HttpServer :8080 同源提供，Api-Key 鉴权）
- 终端后端：.NET 6，`src/Infrastructure/Http/HttpServer.cs`（路由表）+ `src/Core/Services/*`
- 管理端：Nuxt3，`admin/`（改源码后必须 `npm run build` 才生效，运行的是 `.output/server/index.mjs`）

目标：把接口文档收进系统设置、把「系统配置」改造为「连接配置」（含系统信息与上报名称）、约束 `/upgrade/status` 轮询频率、让 admin 更好用（分页日志、台账下发升级/nginx 命令、整体交互与视觉打磨）。

已确认的决策（用户答复）：
1. 「上报名称」= **终端显示名称**，需随状态上报发送给管理端（不改数据库结构，存在 `latest_report` JSON 里）。
2. admin 优化范围 = **全部四项**：抽公共组件/统一加载·错误·空状态、导航与信息架构调整、列表交互增强、视觉细节打磨。
3. 台账升级下发 = **从「已有的进行中升级任务」里选一个，推给所选设备**（不新建完整表单）。
4. 设备详情历史日志 = **保持每设备 200 条不变，仅做分页**（20 条/页）。

---

## P0 终端：接口文档收进「系统设置」的独立子 tab

文件：[index.html](file:///d:/@Code/self-service-machine-assistant/config/index.html)

- 顶层导航 `nav.nav-tabs`（L553–585）删除 `api` 按钮（L562–565）；`TAB_TITLES`（L1137–1145）删除 `api` 条目。
- 把 `api` 文档区块（L779–1121，`<div id="api" class="tab-content">` … 含 `基础接口/流配置/检测结果/WebSocket/响应格式/参数传递/使用示例/流配置参数` 全部静态 HTML）**原样搬进** `#settings` 内部。
- 在 `#settings`（L731–777）顶部加一层子导航：`showSettingsTab('basic' | 'apidoc')`，两个容器 `#settingsBasic`（原服务/启动显示/设备类型三段）与 `#settingsApiDoc`（搬来的接口文档）。
- 关键约束：子 tab 容器**不能**用 `.tab-content` 类 —— `showTab()`（L1149–1171）会清空所有 `.tab-content` 的 `active`。子 tab 用独立类（如 `.sub-tab-content`）。
- `showTab('settings')` 时默认落到 `basic`；CSS 新增少量 `.subnav/.sub-tab` 样式，视觉对齐现有 `.nav-tab`（不要美化成另一套风格）。

## P1 终端：系统配置 → 连接配置（系统信息 + 上报名称）

文件：[index.html](file:///d:/@Code/self-service-machine-assistant/config/index.html) L577–580 导航标签「系统配置」→「连接配置」，`TAB_TITLES.sysconfig` 同步改。

在 `#sysconfig`（L660–689）现有「服务器配置」卡片之外新增两块：

1. **常见系统信息**（只读展示）——复用**已存在**的 `GET /system/info`（[HttpServer.cs](file:///d:/@Code/self-service-machine-assistant/src/Infrastructure/Http/HttpServer.cs#L1301-L1331) → [SystemInfoProvider.cs](file:///d:/@Code/self-service-machine-assistant/src/Infrastructure/Http/SystemInfoProvider.cs)）。注意其 `GetInfo` 支持 `|` 分隔多字段（L51），一次请求即可取全：
   `computerName|osVersion|OSArchitecture|processorCount|memoryInfo|localTimeZone|systemUptime|currentTime|Manufacturer|SerialNumber`
   以 key-value 网格渲染，附「刷新」按钮；再叠加上报状态 `GET /report/status`（是否已启用/上次成功/队列长度）。
2. **上报名称** —— 输入框 + 保存按钮，走**新端点** `POST /system/report-name`（只校验 Api-Key，**不**复用 server-config 的 verifyToken 门禁，避免为了改个名字还得先做连通性验证）。

后端改动：
- [Settings.cs](file:///d:/@Code/self-service-machine-assistant/src/Core/Services/Settings.cs#L12-L19)：`ReportingSettings` 增加 `DeviceName`（默认 `""`）。
- [ServerConfigService.cs](file:///d:/@Code/self-service-machine-assistant/src/Core/Services/ServerConfigService.cs#L60-L70)：`ServerConfigDto` 增加 `DeviceName`，`GetConfig()` 一并返回（让连接配置页随 `GET /system/server-config` 一次拿到）；新增 `SaveReportName(string)`，写 `_settings.Reporting.DeviceName` + `_settings.Save()`。
- [HttpServer.cs](file:///d:/@Code/self-service-machine-assistant/src/Infrastructure/Http/HttpServer.cs#L184-L203)：路由表新增 `POST:/system/report-name` → `HandleReportNameSaveAsync`（照 `HandleServerConfigSaveAsync` L722 的写法）；保存成功后调用 `_reportService?.TriggerNow()`，让管理端立刻看到新名称。

## P2 终端：`/upgrade/status` 轮询限频（默认 5 分钟，最快 1 分钟）

文件：[index.html](file:///d:/@Code/self-service-machine-assistant/config/index.html) L1785–1810。

- 现状：`startUpgradeStatusPolling()` 里 `setInterval(loadUpgradeStatus, 3000)`，每 3 秒一次。
- 改为：常量 `UPGRADE_STATUS_POLL_MS = 5 * 60 * 1000`、`UPGRADE_STATUS_MIN_GAP_MS = 60 * 1000`。
- 在 `loadUpgradeStatus()` 内加**时间戳节流**（`lastUpgradeStatusAt`），距上次不足 60s 直接 return —— 这样即使反复切到「系统升级」tab，也严格满足「每分钟最多 1 次」。
- `checkUpgradeNow()`（L1836）主动触发的刷新传 `force` 参数绕过节流。
- 该接口仅 `config/index.html` 一处在轮询（已全仓确认），后端不涉及。

## P3 上报名称贯通到上报体（终端 → 管理端展示）

- [ReportModels.cs](file:///d:/@Code/self-service-machine-assistant/src/Core/Models/ReportModels.cs#L28-L38)：`StatusReport` 增加顶层 `DeviceName`。
- [StatusReportService.cs](file:///d:/@Code/self-service-machine-assistant/src/Infrastructure/Reporting/StatusReportService.cs#L164-L172)：`BuildReport()` 里填 `DeviceName = _settings.Reporting?.DeviceName`（该类已有 `_settings`；序列化已为 camelCase，L24–28）。
- 管理端无需迁移数据库：`recordStatusReport`（[store.ts](file:///d:/@Code/self-service-machine-assistant/admin/server/utils/store.ts#L183-L203)）已把整个 payload 存进 `devices.latest_report`，页面读 `data.latest.deviceName` 即可。
- 展示位置：概览页表格、设备台账表格（新增「名称」列，无名称回退设备 ID 短码）、设备详情基本信息。

## P4 管理端：设备详情历史日志分页

- [store.ts](file:///d:/@Code/self-service-machine-assistant/admin/server/utils/store.ts#L240-L267)：新增 `listDeviceReports(deviceId, page, pageSize)`，SQL `COUNT(*)` + `ORDER BY id DESC LIMIT ? OFFSET ?`，返回 `{ items, total, page, pageSize, totalPages }`（保留 `REPORT_HISTORY_LIMIT = 200` 不变）。
- 新增接口 `admin/server/api/admin/devices/[id]/reports.get.ts`（`page`/`pageSize` query，默认 1/20，pageSize 上限 100），沿用现有 `{ code, data }` 信封。
- 页面：现在有 **两个** 设备详情页 —— `devices/[deviceId].vue`（只有分组编辑）与 `devices/[id].vue`（有基本信息+历史，且 route 参数 `id` 与 API `[id].get.ts` 一致）。**保留 `[id].vue`、删除 `[deviceId].vue`**（死代码，Nuxt 动态路由重名且台账链接 `/devices/{id}` 两者都能匹配）。台账链接无需改动。
- `[id].vue` 去掉 `history.slice(0, 50)` 本地截断，改为请求分页接口 + 上一页/下一页/页码/总数控件（复用 P6 的分页组件）。

## P5 管理端：设备台账下发升级 / nginx 命令

文件：[devices/index.vue](file:///d:/@Code/self-service-machine-assistant/admin/pages/devices/index.vue)（现有 `selected` 选中集合与批量栏 L50–56 可直接复用）。

- **nginx 命令**：批量栏加按钮组 `热加载/重启/启动/停止` → `POST /api/admin/nginx/publish-command`，body `{ action, scopeType: 'deviceIds', deviceIds: [...selected] }`；`stop`/`restart` 二次确认（对齐 [nginx/index.vue](file:///d:/@Code/self-service-machine-assistant/admin/pages/nginx/index.vue#L185-L208) 的 `runCommand` 做法）。该接口已支持 `deviceIds` 范围（[publish-command.post.ts](file:///d:/@Code/self-service-machine-assistant/admin/server/api/admin/nginx/publish-command.post.ts#L17-L26)）。
- **升级下发**：批量栏加下拉，选项来自 `GET /api/admin/upgrade/tasks`（[tasks.get.ts](file:///d:/@Code/self-service-machine-assistant/admin/server/api/admin/upgrade/tasks.get.ts)）中 `status === 'active'` 的任务；选中后 `POST /api/admin/upgrade/publish`，body 复用该任务的 `version/packageUrl/sha256/size/forceUpgrade` 并把范围换成 `{ scopeType: 'deviceIds', deviceIds: [...selected] }`（[publish.post.ts](file:///d:/@Code/self-service-machine-assistant/admin/server/api/admin/upgrade/publish.post.ts#L33-L68) 已支持）。无可选任务时提示「请先在升级管理页发布任务」。
- 反馈统一走 P6 的 toast。

## P6 管理端：整体优化

四项都要做（用户已选全选），但遵守「功能优先、不做过度美化」的既有约定。

1. **抽公共组件 + 统一状态**：新建 `admin/components/`
   - `AppToast.vue` + `admin/composables/useToast.ts`：替换各页各自的 `toast` reactive（upgrade/nginx 页已有 per-page 实现）。
   - `AppModal.vue`：统一弹窗（升级/nginx 页现有内联 modal 改为复用）。
   - `AppPagination.vue`：P4/P6 共用。
   - `StatusBadge.vue` + `admin/composables/useFormat.ts`：统一 `statusBadge/statusText/fmtTime/fmtBytes`，消掉 [index.vue](file:///d:/@Code/self-service-machine-assistant/admin/pages/index.vue#L7-L10)、`[id].vue`、`upgrade/index.vue` 里重复定义的副本。
   - 各页 `loading / error / empty` 三态统一（共用 class，见 `admin/assets/css/main.css` 既有 `.empty/.muted`）。
2. **导航与信息架构**：[default.vue](file:///d:/@Code/self-service-machine-assistant/admin/layouts/default.vue) 从顶栏改为**侧边栏**导航（品牌 + 概览/设备台账/升级管理/nginx 管理 + 退出登录在底部），沿用 `main.css` 的 CSS 变量，不引入新配色。
3. **列表交互增强**：台账加「设备ID/名称/分组」搜索、在线状态筛选、按最近上报排序、分页；升级/nginx 任务列表加状态筛选与分页。数据量小，采用**前端过滤+分页**（不改 `devices.get.ts` 契约），台账设备历史走 P4 的服务端分页。
4. **视觉细节打磨**：统一时间本地化与相对时间、字节/百分比格式化、空状态文案；把各页重复的 scoped `.btn/.msg/.input` 上移到 `main.css`；`main.css` 增加 `@media (max-width: 900px)`（侧边栏收窄、表格横向滚动）。
5. 顺带修已知遗留：`admin/server/api/admin/nginx/config.get.ts` 兜底默认端口仍为 **8081**，改为 **8082**（与终端插件默认端口一致，避免与主程序 WebSocket 8081 冲突）；[nginx/index.vue](file:///d:/@Code/self-service-machine-assistant/admin/pages/nginx/index.vue#L150-L152) 的「插入 server 块」模板同步。

---

## 实施顺序

P0/P1/P2（终端控制台三件）+ P3（上报名称贯通）→ 一次 dotnet build 验证；
P4/P5 → admin 接口与页面；
P6 → admin 组件/导航/样式重构（放在最后，避免与 P4/P5 的页面改动冲突打架）。

## 验证

终端：
1. `Stop-Process -Name ThisDLL -Force`（占用 DLL 会导致重建失败）→ `& "C:\Users\LF202\.dotnet\dotnet.exe" build ThisDLL.csproj -c Debug`，要求 0 错 0 警。
2. 启动后打开 `http://localhost:8080`（Api-Key 已由服务端注入）：
   - 左侧导航**没有**「接口文档」顶层项；进入「系统设置」后可见「常规 / 接口文档」子 tab，接口文档内容完整（基础接口/WebSocket/使用示例等段落齐全）。
   - 「连接配置」tab 显示常见系统信息（主机名/OS/CPU 核数/内存/IP/运行时长…），修改「上报名称」并保存后，`bin\Debug\net6.0-windows\win-x64\settings.xml` 中 `Reporting.DeviceName` 落库。
   - 「系统升级」tab 打开后，浏览器 Network 面板观察 `/upgrade/status` 调用 **≥60s 间隔**（默认 300s）；反复切 tab 不产生密集请求。
3. 回归：插件页仍能列出 nginx/摄像头插件，`/report/status` 正常。

管理端（在 `admin/` 目录）：
1. `npm run build` 成功，重启 `.output/server/index.mjs`（:3000）。
2. 登录后：
   - 设备详情页历史日志可翻页（20 条/页，显示总数/页码），不再只有 50 条。
   - 台账勾选多台设备 →「nginx 命令」下发成功、`nginx_tasks` 落库（`scope_type='deviceIds'`）；→「升级」下拉可选进行中任务并下发成功、`upgrade_tasks` 落库。
   - 新上报的终端在台账/概览显示其「上报名称」。
   - 侧边栏导航正常、各页 toast/弹窗/分页交互一致、窄屏（<900px）不破版。
3. 回归：升级管理页发布/上传、nginx 管理页配置发布仍可用。
