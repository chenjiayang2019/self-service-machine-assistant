# 自助机助手 二期开发规划方案

| 项目 | 内容 |
|------|------|
| 文档版本 | v1.1（两系统架构已确认，待评审） |
| 编制日期 | 2026-10-12 |
| 适用范围 | 系统 A：SSR 后台管理系统（新建）；系统 B：自助机主体程序（ThisDLL，.NET 6 WinForms） |
| 一期基线 | v1.0.0（视频流、人脸/运动/二维码检测、全屏 Kiosk、HTTP/WebSocket 服务） |
| 二期目标版本 | v2.0.0（分阶段发布：v2.0.1 → v2.1.0 → v2.2.0 → v3.0.0） |

---

## 1. 项目背景与二期目标

### 1.1 现状摘要（代码级）

| 需求方向 | 现状 | 主要差距 |
|---------|------|---------|
| 远程升级 | 无任何在线升级能力；`setup.iss` 仅提供首次安装 | 缺版本管理、发布、检测、下载、静默应用、校验/回滚全链路 |
| 摄像头模块化 | `CameraDeviceHandler.cs`（1062 行）单体类：采集 + 30 余种图像处理 + 检测 + 绘制 + 编码；`CreateOptimizedCapture(0)` 硬编码摄像头索引 0、硬编码 DSHOW 后端与 640x480@30；`CVModuleManager`（6 个模块）已实现但**未接入**取流链路，检测逻辑在 `CameraDeviceHandler` 中重复实现 | 设备与算法未解耦、无插件契约、新硬件适配需改主程序 |
| 退出机制 | `MainForm` 退出按钮直达 `Application.Exit()`；托盘菜单"退出"直达 `Application.Exit()`；全屏窗口 ESC / 双击即关闭；主窗体 `[X]` 仅最小化到托盘 | 无防护、无管理员密码闸门、无审计 |
| 状态上报 | 无主动上报，仅本地 REST `/system/info` 被动查询 | 缺上报协议、采集器、调度器、离线缓存 |
| 服务器配置 | `settings.xml` 无服务器地址项；本地管理页（`config/index.html`）无系统配置标签 | 缺内/外网地址配置、连通性验证、验证后保存约束 |

### 1.2 二期目标

1. **远程升级**：管理端可发布升级包（版本号、升级范围、升级时间），终端自动检测、后台静默下载、断点续传、静默应用、完成校验，失败自动回滚，全程不中断自助机业务。
2. **摄像头插件化**：摄像头与主程序彻底解耦，建立标准插件契约（SPI），新摄像头硬件适配仅需交付插件 DLL + 清单，主程序零改动。
3. **退出机制改造**：屏蔽所有默认退出入口（快捷键与按钮），仅当设置页特定按钮连续点击指定次数后弹出管理员密码框，验证通过方可退出。
4. **状态上报**：按协议定时上报系统与硬件（摄像头、打印机、读卡器等）实时状态，上报频率可配置、支持断网缓存补传。
5. **服务器配置**：本地管理页新增内网/外网服务器地址配置，支持一键连通性验证，验证通过后才允许保存。

### 1.3 总体原则

- **模块独立**：五大功能各自独立开发、独立测试、独立开关、独立发版，互不阻塞。
- **向后兼容**：现有 REST API（`/devices`、`/device/start`、`/device/stop`、`/stream/*`、`/stream/options/*`、`/stream/detection`、`/system/*`）、WebSocket 推送、`settings.xml` 旧字段结构与语义不变。
- **渐进灰度**：新能力均有配置开关（见 §3.3），可按机器灰度启用，默认关闭升级/上报等高影响能力，验证后逐批放开。
- **失败可控**：升级/插件/上报均具备失败隔离、自动降级与回滚路径；摄像头插件异常不影响主程序与其它摄像头。

### 1.4 交付系统构成（两系统 + 契约交互）

| 系统 | 定位 | 职责范围（二期） | 交付形态 |
|------|------|----------------|---------|
| **系统 A：SSR 后台管理系统**（管理端） | 集中管理平台 | 终端设备台账与在线状态；升级包发布（版本号/升级范围/升级时间）与任务看板；状态上报接收、存储与展示；面向终端的 API 服务（升级 check/report、状态上报、`/api/health`） | **Nuxt 3（SSR）+ SQLite（Node 内置 node:sqlite，单文件库）**，位于本仓库 `admin/` 目录；升级包存储于 `admin/data/packages/`；**内网、外网双入口部署** |
| **系统 B：自助机主体程序**（终端） | 现场终端程序 | 现有 ThisDLL 演进：Kiosk 业务、取流与检测、远程升级客户端、摄像头插件化、退出防护、状态上报客户端、服务器配置、内置本地管理页 | .NET 6 WinForms 单程序（含内置 `localhost` 管理页与独立 Updater 进程） |

- **边界原则**：两系统仅通过 HTTP(S) REST 契约交互（§4.1.2 升级契约、§4.4.1 上报契约、§4.5.2 连通性探测、升级包下载），无其它耦合；建议管理端后端子路由与 SSR 页面同仓实现，保证契约一致。
- **内网/外网双地址**（§4.5.3）：对应管理端在内网、外网的部署入口（同一应用、双通道可达），终端"内网优先、外网兜底"接入。
- **终端本地管理页**（`config/index.html`，`localhost:{HttpPort}`）属于系统 B 内置运维组件，不构成第三套系统。
- **升级包分发**：由系统 A 的包存储/文件服务提供，需支持 HTTP `Range`（断点续传前提）。
- **交付物**：同一仓库两项目 —— 系统 A 为 `admin/`（Nuxt 3 + SQLite，`npm run dev` 端口 3000）；系统 B 为根目录现有 .NET 工程。

---

## 2. 需求拆解与任务分解（WBS）

### WS1 远程升级（管理端 + 终端）

| 任务ID | 任务 | 交付物 | 依赖 | 工作量(人日) |
|--------|------|--------|------|------------|
| WS1-T1 | 升级协议与数据模型设计（版本、范围、时间窗、包元数据、结果状态机） | 接口契约文档 + `UpgradeModels.cs` | WS5-T1 | 2 |
| WS1-T2 | 管理端（SSR 系统 A）：升级包发布模块（上传/关联版本/范围选择/时间窗/强更标记） | 发布页面 + `POST /api/admin/upgrade/publish` + 包存储 | WS1-T1 | 5 |
| WS1-T3 | 管理端（SSR 系统 A）：升级任务查询与执行结果看板（按终端/批次统计成功率） | 列表页 + `GET /api/admin/upgrade/tasks`、`GET /api/admin/upgrade/records` | WS1-T2 | 3 |
| WS1-T4 | 终端：版本检测服务（启动延迟检测 + 周期轮询 + 本地页面手动触发） | `UpgradeCheckService.cs` + `GET /upgrade/status`、`POST /upgrade/check-now` | WS5-T2（基地址解析） | 2 |
| WS1-T5 | 终端：后台静默下载器（HTTP Range 断点续传、限速、重试退避、SHA-256 校验） | `UpgradeDownloader.cs`；断电/重启后自动续传 | WS1-T4 | 5 |
| WS1-T6 | 终端：升级应用器（独立进程 Updater：等待退出→备份→替换→拉起→自检，失败回滚） | `src/Updater/ThisDLL.Updater.csproj` + `UpgradeApplier.cs` | WS1-T5 | 6 |
| WS1-T7 | 终端：升级结果上报与状态机（下载/安装/校验各阶段结果上报，回滚事件） | `POST /api/terminal/upgrade/report` 客户端 + 本地状态持久化 | WS1-T6 | 3 |
| WS1-T8 | 端到端联调 + 升级中断/断电/回滚专项测试 | 测试报告（含故障注入用例） | WS1-T3/T7 | 4 |

### WS2 摄像头模块化重构（插件化）

| 任务ID | 任务 | 交付物 | 依赖 | 工作量(人日) |
|--------|------|--------|------|------------|
| WS2-T1 | 插件契约设计：`ICameraProvider` SPI + 插件清单规范 + 契约版本策略 | `Abstractions/ICameraProvider.cs` 等 + 契约文档 | 无 | 3 |
| WS2-T2 | 插件加载器：目录扫描、`AssemblyLoadContext` 隔离、依赖解析、失败隔离、重扫 | `Plugin/CameraPluginLoader.cs` | WS2-T1 | 4 |
| WS2-T3 | 引擎拆分：`CameraDeviceHandler` 拆为 SessionManager / CaptureEngine / FramePipeline / DetectionService / FrameEncoder（保持门面 API 兼容） | `Engine/*.cs`，旧类保留为兼容门面 | 无 | 6 |
| WS2-T4 | 内置默认插件：将现有 DSHOW/UVC 实现平移为 `UvcDshowProvider` 插件，修正硬编码索引问题（按设备映射） | `Providers/UvcDshowProvider.cs` + manifest | WS2-T2/T3 | 4 |
| WS2-T5 | 处理管线与检测阶段化：人脸/运动/二维码/图像处理迁入可插拔阶段（复用 `CVModuleManager`，消除重复实现） | `FramePipeline` 阶段接口 + 模块适配器 | WS2-T3 | 5 |
| WS2-T6 | 插件模板与适配示例（第三方厂商 SDK 接入模板、调试手册） | `plugins/cameras/` 模板工程 + README | WS2-T4 | 2 |
| WS2-T7 | 回归与性能对比（API 全量回归、FPS/CPU/内存基线对比） | 回归报告（对比一期基线） | WS2-T5 | 4 |

### WS3 退出机制改造

| 任务ID | 任务 | 交付物 | 依赖 | 工作量(人日) |
|--------|------|--------|------|------------|
| WS3-T1 | 退出入口封堵：主界面退出按钮移除、托盘退出项移除、全屏窗口 ESC/双击/Alt+F4 屏蔽、`[X]` 关闭保持仅最小化 | 修改 `MainForm.cs`、`TrayIconManager.cs`、`FullscreenBrowserForm.cs` | 无 | 2 |
| WS3-T2 | 隐蔽退出入口：设置页版本号/指定按钮连续点击 N 次（默认 5 次/3 秒窗口）触发密码框 | `SettingsForm.cs` 改造 + `AdminPasswordDialog.cs` | WS3-T3 | 3 |
| WS3-T3 | 管理员密码服务：PBKDF2-SHA256 哈希存储、试错锁定、首次初始化、CLI 重置工具 | `AdminAuthService.cs` + `--reset-admin-password` 参数 | WS5-T1 | 3 |
| WS3-T4 | 优雅退出流程与审计：授权后停 HTTP/WS → 停相机 → 落盘日志 → 退出；触发/失败审计日志 | `ExitGuard`（集中在 Program/服务层） | WS3-T2 | 2 |
| WS3-T5 | 系统停机例外与专项测试：关机/注销放行（`CloseReason.WindowsShutDown/WindowsLogOff`） | 测试用例 + 报告 | WS3-T4 | 2 |

### WS4 状态上报

| 任务ID | 任务 | 交付物 | 依赖 | 工作量(人日) |
|--------|------|--------|------|------------|
| WS4-T1 | 上报协议 v1 设计与模型（系统状态、硬件模块状态、序号/时间戳/协议版本） | `ReportModels.cs` + 协议文档 | WS5-T1 | 2 |
| WS4-T2 | 硬件状态采集器 SPI 与实现：摄像头、打印机（WMI `Win32_Printer`）、读卡器/指纹（PnP 枚举）、网络、系统资源 | `Reporting/Hardware/*.cs` | WS4-T1（摄像头状态经 `CameraDeviceHandler` 门面获取，WS2 重构保持门面兼容） | 5 |
| WS4-T3 | 上报调度器：可配间隔、超时重试+指数退避、离线队列（JSONL 上限 1000 条）、恢复补传 | `StatusReportService.cs`、`ReportScheduler.cs` | WS4-T1 | 4 |
| WS4-T4 | 上报频率配置与热更新（本地页面 + `settings.xml`，保存即生效无需重启） | 配置项 + API + 页面联动 | WS4-T3、WS5-T3 | 2 |
| WS4-T5 | 管理端（SSR 系统 A）：上报接收接口与数据存储、终端状态/硬件状态展示页；联调与上报质量验证（丢包/乱序/断网恢复） | 接收 API + 存储 + 状态页 + 联调报告 | WS4-T1 | 6 |

### WS5 本地管理页面服务器配置

| 任务ID | 任务 | 交付物 | 依赖 | 工作量(人日) |
|--------|------|--------|------|------------|
| WS5-T1 | `Settings` 模型扩展：`ServerConfig`（内网/外网地址、通道策略）、`Reporting`、`Upgrade`、`Security` 配置段 + 兼容旧 `settings.xml` | `Settings.cs` 改造 | 无 | 1 |
| WS5-T2 | 后端 API：配置读取、连通性验证（返回一次性 verifyToken）、验证通过才可保存（服务端强制） | `ServerConfigService.cs` + `HttpServer` 路由 | WS5-T1 | 3 |
| WS5-T3 | 本地管理页新增"系统配置"标签：内/外网地址输入、一键连通性验证（耗时/错误信息、分别验证）、验证通过后保存按钮才可用、上报频率设置 | `config/index.html` 改造 | WS5-T2 | 3 |
| WS5-T4 | 联动机制：配置变更事件 + 基地址解析器（内网优先/外网兜底），供上报/升级服务订阅；保存后立即触发一次连通性自检 | `ServerConfigService` 事件与解析器 | WS5-T3 | 1 |

---

## 3. 优先级排序与实施策略

### 3.1 排序原则

1. **依赖优先**：服务器地址配置（WS5）是上报与升级的前置基础，最先落地。
2. **低风险快收益优先**：退出机制（WS3）与现有业务零耦合，独立交付、独立发版。
3. **价值/成本比**：状态上报（WS4）投入小、运维价值高，先于升级实施。
4. **高风险后置但并行**：摄像头插件化（WS2）为深层次重构，设计先行、实施与其它模块并行，最后灰度上线。

### 3.2 优先级总表

| 优先级 | 工作流 | 理由 | 排期 |
|--------|--------|------|------|
| P0 | WS5 服务器配置 | 升级/上报的公共基础；独立性强、风险低 | 第 1–2 周 |
| P0 | WS3 退出机制 | 与其它模块无依赖；安全需求明确；可最快见效 | 第 1–2 周 |
| P1 | WS4 状态上报 | 依赖 WS5；运维刚需；实现路径清晰 | 第 3–5 周 |
| P1 | WS1 远程升级 | 依赖 WS5；管理端需并行开发；端到端链路较长 | 第 3–7 周 |
| P2 | WS2 摄像头插件化 | 重构风险最高，需充分回归；设计先行 | 设计第 3–4 周，实施第 5–9 周 |

### 3.3 模块独立开关与灰度策略

所有二期能力通过 `settings.xml` 开关控制，默认值保证"与一期行为一致"，从而支持单机灰度与问题止损：

```xml
<ServerConfig>
  <IntranetUrl></IntranetUrl>
  <ExtranetUrl></ExtranetUrl>
  <Channel>auto</Channel>            <!-- auto | intranet | extranet，auto=内网优先外网兜底 -->
</ServerConfig>
<Reporting>
  <Enabled>false</Enabled>           <!-- 默认关闭，灰度开启 -->
  <IntervalSec>60</IntervalSec>      <!-- 上报频率，可热更新 -->
  <TimeoutMs>5000</TimeoutMs>
  <OfflineQueueMax>1000</OfflineQueueMax>
</Reporting>
<Upgrade>
  <Enabled>false</Enabled>           <!-- 默认关闭，灰度开启 -->
  <CheckIntervalMin>30</CheckIntervalMin>
  <DownloadSpeedLimitKBps>0</DownloadSpeedLimitKBps>  <!-- 0=不限速 -->
</Upgrade>
<Security>
  <ExitGestureCount>5</ExitGestureCount>          <!-- 连击次数 -->
  <ExitGestureWindowMs>3000</ExitGestureWindowMs> <!-- 连击时间窗 -->
  <AdminPasswordHash></AdminPasswordHash>         <!-- PBKDF2 格式，安装时初始化 -->
  <MaxPasswordAttempts>5</MaxPasswordAttempts>
  <LockoutMinutes>10</LockoutMinutes>
</Security>
<CameraEngine>Legacy</CameraEngine>   <!-- Legacy | Plugin，插件引擎灰度开关 -->
```

---

## 4. 技术实现方案

### 4.1 WS1 远程升级

#### 4.1.1 总体架构

```
管理端                         终端（自助机）                              独立升级进程
┌──────────────────┐  ①检测   ┌───────────────────────────────┐   ⑤退出等待  ┌─────────────────┐
│ 升级包发布模块    │◄─────────│ UpgradeCheckService(定时轮询)  │             │ ThisDLL.Updater │
│ 版本/范围/时间窗  │  ②下发   │   │                            │             │  备份/替换/拉起  │
│ 包存储+元数据     │─────────►│ UpgradeDownloader(断点续传)    │────────────►│  自检/回滚       │
│ 任务与结果看板    │  ④结果   │   │ updates/{taskId}/*.part    │   包+脚本    └─────────────────┘
│                  │◄─────────│   │ SHA-256 校验                │
└──────────────────┘  ⑥上报   │ UpgradeApplier(窗口期应用)     │
                              └───────────────────────────────┘
```

#### 4.1.2 管理端设计（升级包发布）

- **发布模型**：`{ version(语义化版本), packageFile/URL, sha256, size, scope, window, forceUpgrade, minCurrentVersion, releaseNote }`。
- **升级范围（scope）**：`all` | `groups[]`（终端分组，若管理端已有分组体系）| `deviceIds[]`（精确到机器）；再由 `minCurrentVersion` 做版本区间约束。
- **升级时间（window）**：`{ start, end }` 时间窗，终端**下载不限时段**（后台静默），**应用仅在窗口期内执行**；`forceUpgrade=true` 时忽略窗口立即应用（仅限紧急修复，需二次确认）。
- **包存储**：对象存储/文件服务；发布时服务端计算并记录 SHA-256，包下载地址支持 `Range` 请求（断点续传前提）。
- **发布 API（契约，管理端实现）**：

```jsonc
// 发布
POST /api/admin/upgrade/publish
{ "version":"2.1.0", "packageUrl":"https://.../2.1.0.zip", "sha256":"…",
  "scope": { "type":"groups", "groups":["G01"], "minCurrentVersion":"2.0.0" },
  "window": { "start":"2026-10-12T02:00:00+08:00", "end":"2026-10-12T04:00:00+08:00" },
  "forceUpgrade": false, "releaseNote":"…" }

// 终端检测（终端轮询调用）
GET /api/terminal/upgrade/check?deviceId=SM-0001&currentVersion=2.0.1&osVersion=10.0.19045
→ { "code":0, "data": { "hasUpdate":true, "taskId":"UP20261012-001", "version":"2.1.0",
    "packageUrl":"https://…/2.1.0.zip", "sha256":"…", "size":81234567,
    "window":{…}, "forceUpgrade":false } }

// 终端结果上报（阶段：check/download/install/verify/rollback）
POST /api/terminal/upgrade/report
{ "deviceId":"SM-0001", "taskId":"UP20261012-001", "version":"2.1.0", "stage":"install",
  "result":"success", "errorCode":null, "message":null, "durationMs":48210 }
```

#### 4.1.3 终端设计

**（1）自动检测 `UpgradeCheckService`**
- 触发时机：启动后延迟 5 分钟首次检测（避开启机风暴）；之后每 `CheckIntervalMin`（默认 30 分钟）轮询；本地页面/运维提供手动触发 `POST /upgrade/check-now`。
- 通道选择：按 `ServerConfig.Channel` 策略（内网优先、外网兜底），基地址取自 WS5 配置。
- 检测结果本地持久化（`updates/state.json`）：`taskId / version / 阶段 / 已下载字节 / 校验结果`，供重启后续传与上报。

**（2）后台静默下载 `UpgradeDownloader`**
- 下载路径：`updates/{taskId}/package.zip.part` → 完成后改名为 `package.zip` 并落盘元数据。
- **断点续传**：请求头 `Range: bytes={received}-`；校验 `Content-Range` 起始偏移是否连续；若服务端返回 `200`（不支持 Range）则降级为整包重下；进程退出/断电重启后扫描 `.part` 文件按记录字节数自动续传。
- **限速与静默**：可配限速（默认不限速，建议灰度期配 2048KB/s）；下载线程独立、低优先级，不影响取流与 Kiosk 页面。
- **完整性校验**：下载完成即校验文件 SHA-256 与包元数据一致，不一致删除并重试（最多 3 次），失败上报 `download/fail`。

**（3）静默应用与自检 `UpgradeApplier` + `ThisDLL.Updater`**
- 应用条件：当前时间处于 `window` 内，或 `forceUpgrade=true`；否则保持"已就绪待应用"状态。
- 应用流程（独立进程 `ThisDLL.Updater.exe`，避免单文件主程序自替换锁定问题）：
  1. 主程序将包路径与参数交给 Updater，随后正常退出（复用 WS3 优雅退出流程）；
  2. Updater 等待主进程退出（超时 60s，超时放弃本轮并重启主程序）；
  3. 备份当前程序目录至 `backups/{oldVersion}/`（含配置）；
  4. 解压替换（幂等：重复执行可继续）；
  5. 拉起 `ThisDLL.exe --post-upgrade-verify={taskId}`；
  6. 主程序启动自检：HTTP 服务可用 + 版本号匹配 + 摄像头初始化 + 一次状态上报自检；成功则上报 `verify/success` 并清除回滚点；
  7. 自检失败或 60s 内未收到成功信号 → Updater 回滚备份并拉起旧版本，上报 `rollback`。
- **业务影响控制**：全程仅"应用切换"需要进程重启，目标停机窗口 ≤ 30 秒；下载与校验阶段对业务零感知。

**（4）关键文件**

| 动作 | 文件 |
|------|------|
| 新增 | `src/Core/Models/UpgradeModels.cs`、`src/Core/Services/Upgrade/UpgradeCheckService.cs`、`UpgradeDownloader.cs`、`UpgradeApplier.cs`、`VersionComparer.cs` |
| 新增 | `src/Updater/ThisDLL.Updater.csproj`（net6.0 控制台，随安装包分发） |
| 修改 | `Program.cs`（启动参数 `--post-upgrade-verify`）、`HttpServer.cs`（`/upgrade/status`、`/upgrade/check-now`）、`ThisDLL.csproj`、`setup.iss`、`build_run.bat` |

### 4.2 WS2 摄像头模块化重构（插件化）

#### 4.2.1 现状问题定位

- `CameraDeviceHandler`（1062 行）同时承担：设备控制、采集线程、30+ 图像处理、三类检测、叠加绘制、JPEG 编码——任何一处改动都可能影响取流稳定性。
- `CreateOptimizedCapture(0)` 硬编码摄像头索引 0（`CameraDeviceHandler.cs` 约 276 行处），无法按设备 ID 映射物理摄像头；`VideoCaptureAPIs.DSHOW` 与 640x480@30 硬编码。
- `CVModuleManager` + `ICVModule`（6 个模块）已成体系但未接入，检测逻辑在 `CameraDeviceHandler` 内重复实现（如 `RunFaceDetection` 与 `FaceRecognitionModule`）。
- 构造函数依赖 9 个共享字典与 `HttpServer` 强耦合，不利于独立测试。

#### 4.2.2 目标架构

```
主程序（零改动适配新硬件）
┌────────────────────────────────────────────────────────────┐
│ HttpServer / WebSocketServer  ←── 兼容既有 API/推送         │
│        │                                                   │
│ CameraSessionManager  ── 多设备会话/生命周期/状态           │
│        ├── CaptureEngine ── 采集线程/帧节流/断流重连         │
│        ├── FramePipeline ── 可插拔处理阶段(图像处理/检测)     │
│        └── FrameEncoder  ── JPEG 编码/帧缓存                │
│        │                                                   │
│ CameraPluginHost                                          │
│   ├── CameraPluginLoader（目录扫描 + ALC 隔离 + 契约校验）   │
│   └── ICameraProvider  ←── 插件契约（SPI，独立于主程序）     │
└────────────────────────────────────────────────────────────┘
        ▲                                   ▲
plugins/cameras/uvc.dshow/            plugins/cameras/hik.mv/
（内置默认插件：UVC/DirectShow）        （第三方厂商 SDK 适配插件，交付即用）
```

#### 4.2.3 插件契约（SPI）

```csharp
namespace ThisDLL.Infrastructure.Camera.Abstractions
{
    // 契约版本：主程序做兼容校验，高版本主程序向后兼容低版本插件
    public interface ICameraProvider : IDisposable
    {
        string ProviderId { get; }                 // 唯一标识，如 "uvc.dshow"
        string DisplayName { get; }                // 展示名
        Version ContractVersion { get; }           // 插件实现的契约版本（当前 1.0）
        CameraCapabilities GetCapabilities();      // 支持的分辨率/帧率/后端/是否支持枚举
        IReadOnlyList<CameraDeviceDescriptor> Enumerate();   // 物理设备枚举
        bool Open(string deviceId, CameraOpenOptions options); // 按设备ID打开（修正索引0问题）
        bool ReadFrame(out VideoFrame frame, int timeoutMs);   // 取帧
        void Close();
    }

    public sealed class CameraOpenOptions { public int Width, Height, Fps; public string Backend; }
    public sealed class CameraCapabilities { public IReadOnlyList<string> Resolutions; public int[] FpsOptions; }
}
```

- **帧数据结构 `VideoFrame`**：v1 契约内部封装 OpenCvSharp `Mat` + 时间戳（复用现有依赖、降低改造风险）；帧格式统一为 BGR24，由 CaptureEngine 做归一化。
- **设备 ID 规范**：`providerId::physicalId`（如 `uvc.dshow::0`、`hik.mv::MV-001`），主程序与 API 层只透传，不解析——新硬件语义由插件自行解释。

#### 4.2.4 插件清单与加载

```jsonc
// plugins/cameras/uvc.dshow/manifest.json
{ "id":"uvc.dshow", "name":"USB UVC 摄像头(DirectShow)", "contractVersion":"1.0",
  "assembly":"UvcDshowProvider.dll", "type":"ThisDLL.Camera.UvcDshowProvider",
  "matchHardwareIds":["USB\\VID_*"], "priority":100, "enabled":true }
```

- **加载器要点**：扫描 `plugins/cameras/*/manifest.json` → 独立 `AssemblyLoadContext` 加载（`isCollectible=true`）→ 契约版本校验（不满足则跳过并记日志）→ 失败隔离（单个插件加载异常不影响其它插件与主程序）。
- **共享依赖解析**：System.*、OpenCvSharp 委托默认上下文解析，确保 `Mat` 等类型跨上下文一致；插件私有依赖由 ALC 自身解析。
- **单文件发布注意**：`ThisDLL.csproj` 保持 `PublishSingleFile`，但 `plugins/` 目录为松散文件不参与捆绑；`setup.iss` 增加 `plugins\*` 分发项。
- **热重扫**：提供 `POST /camera/plugins/reload`（运维接口，Api-Key 保护），无需重启主程序即可加载新插件。

#### 4.2.5 重构拆分映射（行为保持）

| 现有（`CameraDeviceHandler`） | 拆分后 |
|------|------|
| 构造函数 9 个共享字典 + 设备控制 | `CameraSessionManager`（内部持有会话状态，暴露与现有一致的方法签名） |
| `CaptureLoop` / `CreateOptimizedCapture` | `CaptureEngine` + `ICameraProvider`（采集后端下沉插件） |
| `ProcessFrame` 及 30+ `Apply*` 方法 | `FramePipeline` 阶段链（`IFrameStage`，由 `StreamOptions` 开关驱动） |
| `RunFaceDetection` / `RunMotionDetection` / `RunQrCodeDetection` | `DetectionService`，底层接入 `CVModuleManager` 现有模块，删除重复实现 |
| `EncodeFrame` / `_latestFrames` | `FrameEncoder` |
| `/stream/*` 全部 HTTP 行为 | 不变（门面层签名与输出保持一致） |

- **兼容策略**：保留 `CameraDeviceHandler` 类名与方法签名作为门面（内部委托至新引擎），`HttpServer`/`WebSocketServer` 调用方零改动；`CameraEngine=Plugin` 时启用插件引擎，`=Legacy` 回退旧实现，作为灰度与止损开关。

### 4.3 WS3 退出机制改造

#### 4.3.1 退出入口封堵清单

| 入口 | 现状 | 二期处理 |
|------|------|---------|
| 主界面"退出"按钮 | `MainForm.ExitButton_Click` → `Application.Exit()` | **移除按钮** |
| 托盘菜单"退出" | `TrayIconManager.ExitApplication` → `Application.Exit()` | **移除菜单项**（保留"显示主窗口/设置"） |
| 全屏窗口 ESC / 双击 | 直接 `Close()` | **屏蔽**（不再关闭窗口；Kiosk 页面内部按键由页面自行处理） |
| 全屏/主窗体 Alt+F4 | 主窗体已拦截为最小化；全屏窗体未拦截 | 全屏窗体增加 `FormClosing` 拦截（`e.Cancel=true`）；主窗体维持仅隐藏 |
| 主窗体 `[X]` 关闭按钮 | 已拦截为最小化到托盘 | 保持 |
| 任务管理器结束进程 | 无法可靠拦截 | 尽力拦截 `CloseReason.TaskManagerClosing` 并记审计；残余风险见 §8（可选看门狗） |
| Ctrl+Alt+Del / Win 键等系统快捷键 | 应用层不可拦截（系统安全序列） | 环境级加固建议清单（组策略禁用任务管理器等），随部署文档交付 |

#### 4.3.2 隐蔽退出流程

```
设置页指定按钮（版本号/关于）连击 N 次（默认5次，3秒窗口，超时或间隔超窗归零）
        │
        ▼
管理员密码对话框（掩码输入，错误累计 ≥5 次锁定 10 分钟，审计记录每次尝试）
        │ 验证通过
        ▼
ExitGuard.RequestAuthorizedExit()
        │
        ▼
优雅退出：HTTP/WS 服务 Stop → 相机 StopAll → 日志落盘 → Application.Exit()
```

- 连击实现：按钮 `Click` 事件维护计数器，`N` 与窗口毫秒均可配（`Security.ExitGestureCount/WindowMs`）；计数仅在时间窗内累计，触发后清零。
- 密码服务 `AdminAuthService`：PBKDF2-SHA256（16B 盐、10 万次迭代）存 `settings.xml`；初始密码由安装部署初始化；提供 CLI 重置：`ThisDLL.exe --reset-admin-password`（需本机管理员权限，物理接触才能执行）。
- 系统停机例外：`CloseReason.WindowsShutDown / WindowsLogOff` 放行优雅退出，避免妨碍正常关机；`TaskManagerClosing` 尝试取消并记录。

#### 4.3.3 关键文件

| 动作 | 文件 |
|------|------|
| 新增 | `src/Core/Security/AdminAuthService.cs`、`src/Core/Security/ExitGuard.cs`、`src/UI/Forms/AdminPasswordDialog.cs` |
| 修改 | `MainForm.cs`、`SettingsForm.cs`（连击入口）、`TrayIconManager.cs`、`FullscreenBrowserForm.cs`、`Program.cs`（CLI 重置/退出闸门注入） |

### 4.4 WS4 状态上报

#### 4.4.1 上报协议 v1（终端 → 管理端）

```jsonc
POST {baseUrl}/api/terminal/status/report        // 鉴权：DeviceKey/签名头
{
  "protocolVersion": "1.0",
  "deviceId": "SM-0001",                          // 终端唯一标识（机器码：主板序列号+MAC 哈希）
  "appVersion": "2.0.0",
  "timestamp": "2026-10-12T10:00:00+08:00",
  "seq": 1823,                                     // 自增序号，用于丢失/乱序检测
  "system": { "cpuUsage": 12.5, "memUsage": 46.2, "diskFreeGB": 120.5,
              "uptimeSec": 86400, "osVersion": "10.0.19045", "ips": ["192.168.1.10"] },
  "modules": [
    { "name": "camera",     "status": "online",  "detail": { "deviceId":"uvc.dshow::0", "fps":25.2, "resolution":"640x480", "lastFrameAgeMs":120 } },
    { "name": "printer",    "status": "warning", "detail": { "printerName":"HP LaserJet", "printerStatus":3, "detectedErrorState":4, "workOffline":false } },
    { "name": "cardReader", "status": "online",  "detail": { "deviceCount":1 } },
    { "name": "network",    "status": "online",  "detail": { "gateway":"192.168.1.1", "latencyMs":8 } }
  ]
}
→ { "code":0, "nextIntervalSec": 60 }              // 管理端可下发频率覆盖（可选）
```

- `status` 枚举：`online | offline | warning | error`；`detail` 为各模块自定义扩展字段（协议向前兼容：未知字段忽略）。
- **协议适配层**：若管理端已有"指定协议"文档，仅需替换 `IReportSerializer` 实现，采集与调度逻辑不动（上报契约与业务解耦）。

#### 4.4.2 采集器 SPI

```csharp
public interface IHardwareStatusProvider
{
    string ModuleName { get; }                 // camera/printer/cardReader/network/system…
    HardwareStatus Collect();                  // 超时 ≤2s，异常内部消化并返回 error 状态
}
```

| 采集器 | 数据源 | 关键状态 |
|--------|--------|---------|
| `CameraStatusProvider` | `CameraSessionManager`（WS2 拆分后） | 在线/离线、FPS、分辨率、最后帧时间 |
| `PrinterStatusProvider` | WMI `Win32_Printer` | 打印机状态码、错误状态、离线标记、队列数 |
| `CardReaderStatusProvider` | WMI `Win32_PnPEntity`（复用 `DeviceManager` 枚举） | 设备数、启用/禁用、异常码 |
| `SystemStatusProvider` | `SystemInfoProvider` 复用 + 性能计数器 | CPU/内存/磁盘/网络/运行时长 |

#### 4.4.3 调度、重试与离线缓存

- 定时器间隔 = `Reporting.IntervalSec`（默认 60s，可热更新，管理端响应可临时覆盖）。
- 失败重试：指数退避 5s → 15s → 60s，连续失败后恢复常规周期。
- 离线缓存：本地 JSONL 队列（`data/report-queue.jsonl`，上限 `OfflineQueueMax=1000` 条/约 20MB，超限丢弃最旧并记录）；网络恢复后按序补传，携带原始 `timestamp/seq`。
- 可观测：`GET /report/status` 返回最近成功时间、队列长度、连续失败次数（便于测试与运维）。

### 4.5 WS5 本地管理页面服务器配置

#### 4.5.1 配置与保存约束（服务端强制）

- **一键连通性验证**：`POST /system/server-config/verify`，对内/外网地址分别探测（`GET {url}/api/health`，超时 5s，重试 1 次），返回每个地址的 `reachable / latencyMs / httpStatus / error`。
- **验证通过才可保存（防绕过）**：验证成功返回一次性 `verifyToken`（GUID，绑定地址组合，5 分钟有效）；保存接口校验 token 与地址一致性，不一致/过期 → `400`。前端"保存"按钮仅在校验通过后启用（双重保障）。
- **热生效**：保存成功后写 `settings.xml`，同步推送至上报/升级服务（基地址切换），并立即触发一次连通性自检与状态上报。

#### 4.5.2 接口契约（终端侧新增）

```jsonc
GET  /system/server-config                 // 读配置（Api-Key 鉴权）
POST /system/server-config/verify          // 验证：{ intranetUrl, extranetUrl }
→ { "code":0, "data":{ "intranet":{ "reachable":true, "latencyMs":23, "httpStatus":200 },
                       "extranet":{ "reachable":false, "error":"timeout" }, "verifyToken":"…" } }
POST /system/server-config                 // 保存：{ intranetUrl, extranetUrl, reportIntervalSec, verifyToken }
→ 200 保存成功 / 400 未验证或地址不一致
```

#### 4.5.3 页面改造（`config/index.html`）

- 顶部标签栏（现为 设备列表/视频流/流配置/接口文档）新增 **"系统配置"**。
- 表单：内网服务器地址、外网服务器地址（格式校验：http/https + 主机/端口）、上报频率（秒）；每个地址行尾"测试"按钮 + 全局"验证并保存"按钮。
- 交互：验证结果以行内状态展示（成功=绿色含耗时、失败=红色含错误信息）；未通过验证时"保存"置灰；保存成功后提示并回显当前生效基地址。

---

## 5. 验收标准

### 5.1 通用验收（所有模块）

| 编号 | 验收项 | 方法 | 通过标准 |
|------|--------|------|---------|
| G-1 | 既有 API 回归 | 冒烟脚本调用 `/devices`、`/device/start|stop`、`/stream/*`、`/stream/options/*`、`/stream/detection`、WebSocket | 行为与一期 100% 一致 |
| G-2 | 配置兼容 | 使用一期 `settings.xml` 启动 | 正常启动，新配置项取默认值，旧字段不丢失 |
| G-3 | 稳定性 | 连续运行 72h（含取流与上报） | 无崩溃、无句柄/内存持续增长（内存回归 ≤5%） |
| G-4 | 性能基线 | 与一期对比 CPU/内存/流延迟 | 劣化不超过 10% |
| G-5 | 开关独立性 | 每个模块开关关闭时 | 行为等同一期；开启仅影响本模块 |

### 5.2 分模块验收

| 模块 | 编号 | 验收项 | 通过标准 |
|------|------|--------|---------|
| WS1 升级 | U-1 | 自动检测 | 管理端发布后，终端在 1 个检测周期内识别新版本并上报 `check` 事件 |
| | U-2 | 断点续传 | 下载中杀进程/断网，恢复后从已下载字节续传（抓包/日志验证 Range 偏移连续） |
| | U-3 | 完整性校验 | 篡改包/哈希不符时拒绝安装并重试（≤3 次）后上报失败 |
| | U-4 | 时间窗与范围 | 范围外终端不收到升级；窗口外仅下载待应用，窗口内执行应用 |
| | U-5 | 静默与应用 | 下载期间 Kiosk 页面正常可用；应用停机窗口 ≤30s |
| | U-6 | 校验与回滚 | 自检失败自动回滚至旧版本并恢复业务，上报 `rollback` |
| | U-7 | 业务不中断 | 升级全流程（除应用窗口）自助业务功能连续可用（页面无刷新丢弃、取流不中断） |
| | U-8 | 管理端（系统 A） | 发布页可配置版本/范围/时间并生效；范围内终端可检出、范围外不可检出；执行结果看板按批次统计正确 |
| WS2 插件化 | C-1 | 零改动适配 | 交付一个主程序代码中不存在的插件（新硬件/模拟插件），仅部署 `plugins/` 后即可枚举与出流 |
| | C-2 | 契约版本校验 | 低版本主程序加载高版本契约插件时跳过并记日志，不崩溃 |
| | C-3 | 失败隔离 | 单插件加载异常/取帧异常不影响其它摄像头与主程序 |
| | C-4 | 行为保持 | `/stream/*`、检测接口输出与一期一致；FPS ≥ 基线 95% |
| | C-5 | 多设备映射 | 按设备 ID 精确打开指定摄像头（修正索引 0 硬编码），多摄像头并行可用 |
| WS3 退出 | E-1 | 入口封堵 | ESC/双击/Alt+F4/托盘/主界面均无法退出；`[X]` 仅最小化 |
| | E-2 | 连击触发 | 设置页按钮连击 5 次（3s 内）弹出密码框；非连击不触发 |
| | E-3 | 密码校验 | 错误密码不退出且计数累计，5 次错误锁定 10 分钟；正确密码优雅退出 |
| | E-4 | 关机例外 | 系统关机/注销可正常结束进程，不被拦截 |
| | E-5 | 审计 | 触发、失败尝试、成功退出均有日志记录 |
| WS4 上报 | R-1 | 协议一致性 | 上报 JSON 通过协议 schema 校验，字段齐全 |
| | R-2 | 频率可配 | 修改上报频率保存后立即生效（无需重启），实测周期误差 ≤±5s |
| | R-3 | 状态真实性 | 插拔摄像头/断开打印机，30s 内上报状态由 online 变为 offline 并恢复 |
| | R-4 | 断网补传 | 断网期间数据入队，恢复后按序补传且 `seq` 连续，无丢失 |
| WS5 配置 | S-1 | 内外网独立配置 | 两个地址分别保存、分别验证、互不影响 |
| | S-2 | 验证门禁 | 未验证/验证失败无法保存（前端置灰 + 服务端 400 双重验证） |
| | S-3 | 连通性反馈 | 验证结果展示连通/超时/HTTP 错误及耗时 |
| | S-4 | 持久化与热生效 | 保存后重启保持；上报/升级服务基地址即时切换 |

---

## 6. 时间节点规划

### 6.1 人力假设

| 角色 | 人数 | 职责 |
|------|------|------|
| 终端开发 | 2 | 工作流 WS3/WS4/WS5/WS1 终端侧/WS2 |
| 管理端开发 | 1 | WS1 管理端发布模块与接收接口（若既有平台，则转为契约对接） |
| 测试 | 1 | 全流程测试、故障注入、灰度验证 |

### 6.2 里程碑与周排期

| 工作流 | W1 | W2 | W3 | W4 | W5 | W6 | W7 | W8 | W9 | W10 |
|--------|----|----|----|----|----|----|----|----|----|-----|
| WS5 服务器配置 | ● | ● | | | | | | | | |
| WS3 退出机制 | ● | ● | | | | | | | | |
| WS4 状态上报 | | | ● | ● | ● | | | | | |
| WS1 管理端（SSR：发布/看板） | | | ● | ● | ● | ● | ● | | | |
| WS4 管理端（SSR：上报接收/状态页） | | | ● | ● | ● | | | | | |
| WS1 终端（检测/下载/应用/上报） | | | ● | ● | ● | ● | ● | | | |
| WS2 摄像头插件化 | | | ▲设计 | ▲设计 | ●实施 | ●实施 | ●实施 | ●实施 | ●实施 | |
| 整体回归 / 灰度扩面 | | | | | | | | | ◐ | ◐ |

> 标记说明：● 开发实施；▲ 设计阶段；◐ 回归与灰度。M1=W2 末、M2=W5 末、M3=W7 末、M4=W9 末、M5=W10 末。

| 里程碑 | 时点 | 内容 | 发布版本 | 出口标准 |
|--------|------|------|---------|---------|
| M1 | 第 2 周末 | WS5 服务器配置 + WS3 退出机制完成并测试通过 | v2.0.1 | §5.2 S-1~S-4、E-1~E-5 全部通过 |
| M2 | 第 5 周末 | WS4 状态上报完成并与管理端联调通过 | v2.1.0 | R-1~R-4 全部通过 |
| M3 | 第 7 周末 | WS1 升级端到端联调通过（含回滚专项） | v2.2.0 | U-1~U-7 全部通过 |
| M4 | 第 9 周末 | WS2 摄像头插件化完成回归与性能对比 | v2.2.x 灰度 | C-1~C-5 全部通过 |
| M5 | 第 10 周末 | 全量功能合并回归，试点机灰度扩面 | v3.0.0 | G-1~G-5 全部通过 |

> 说明：各工作流均含独立开关，里程碑互不阻塞——M1/M2/M3 可独立发版灰度；WS2 以 `CameraEngine` 开关灰度，发现问题一键回退 Legacy。

### 6.3 发布与灰度策略

1. **内测机**（1–2 台，全开开关）→ 功能验证与故障注入；
2. **试点**（5–10 台，含不同批次硬件/网络环境）→ 观察 1 周稳定性与上报质量；
3. **扩面**（按 30% → 100%）→ 每批观察 3 天，异常即回退开关或版本回滚。

---

## 7. 测试与上线方案

### 7.1 测试策略

| 层级 | 范围 | 要点 |
|------|------|------|
| 单元测试 | 版本比较、密码哈希/锁定、断点续传偏移计算、协议序列化、连击计数 | 覆盖边界：非法版本号、盐/迭代、Range 越界、时钟跳变 |
| 集成测试 | Mock 管理端（升级 check/report、上报接收、server-config 验证） | 模拟 200/400/超时/不支持 Range 等场景 |
| 端到端 | 真机：摄像头插拔、断网/断电、升级中断、密码锁定、关机 | 故障注入后自动恢复能力 |
| 回归 | 一期全量 API + Kiosk 业务流 | G-1/G-2 必测 |

### 7.2 上线方案（不影响现有业务）

- 每里程碑按 §6.3 灰度；升级自身能力（WS1）**最后开启**，先用 v2.2.0 手动升级方式覆盖试点机，再由管理端下发验证远程升级。
- 上线窗口：应用切换类操作（WS2 引擎切换、版本升级）安排在营业低峰/夜间窗口，提前备份 `settings.xml` 与程序目录。
- 上线检查单：开关配置核对 → 连通性验证通过 → 上报到达管理端 → 运行 24h 观察 → 结论归档。

### 7.3 回滚方案

| 场景 | 回滚动作 | 时效 |
|------|---------|------|
| 功能异常（上报/插件/退出） | 关闭对应开关（配置热载或重启生效） | ≤5 分钟 |
| 升级后自检失败 | Updater 自动回滚至备份版本 | 自动，≤5 分钟 |
| 严重缺陷 | 恢复 `backups/{version}` 目录 + `settings.xml` 备份 | ≤15 分钟 |

---

## 8. 风险与应对

| 编号 | 风险 | 影响 | 应对 |
|------|------|------|------|
| R1 | 单文件发布与自更新冲突（运行中文件锁定） | 升级失败 | Updater 独立进程在主程序退出后替换；`plugins/` 等松散文件不捆绑 |
| R2 | 插件 ALC 与 OpenCvSharp 类型加载不一致 | 插件加载失败 | 共享依赖委托默认上下文解析；契约自检用例覆盖 |
| R3 | 服务器不支持 HTTP Range | 断点续传失效 | 检测到 `200` 响应自动降级整包重下并重试 |
| R4 | 上报"指定协议"未冻结 | 返工 | 协议适配层 `IReportSerializer`，协议就绪后仅替换序列化实现 |
| R5 | 管理端排期依赖 | 端到端延期 | 契约先行 + Mock Server 并行开发，终端侧不被阻塞 |
| R6 | 任务管理器强杀/断电绕过退出机制 | 退出防护被绕过 | `CloseReason` 尽力拦截 + 审计；可选看门狗进程（P2 增强）；组策略环境级加固 |
| R7 | 摄像头厂商 SDK 授权/驱动差异 | 新硬件适配延期 | 优先 UVC 通用插件；厂商插件按需交付，启用 `matchHardwareIds` 自动路由 |
| R8 | 升级过程中断电导致不可用 | 业务中断 | Updater 幂等（可重复执行）+ 备份回滚 + 状态持久化续做 |
| R9 | 管理员密码遗忘 | 无法退出维护 | CLI 重置工具（本机管理员权限）+ 部署初始化记录 |
| R10 | 上报频率过高导致管理端压力 | 服务端过载 | 默认 60s、支持管理端下发 `nextIntervalSec`、离线队列限流 |

---

## 9. 待确认事项（需业务/管理端确认）

| 编号 | 事项 | 本方案假设 | 影响 |
|------|------|-----------|------|
| Q1 | SSR 后台管理系统（系统 A）的框架选型与范围边界 | 已确认：Nuxt 3 + SQLite（node:sqlite），位于本仓库 `admin/`；二期范围含升级发布/看板、上报接收/展示、终端台账与升级包上传分发；是否接入既有账号体系待定（当前管理页未做登录鉴权） | 管理端实现细节与工作量 |
| Q2 | 上报"指定协议"是否有既定文档 | 先按 §4.4.1 v1 协议实现，预留 `IReportSerializer` 适配层 | 是否需协议改造 |
| Q3 | "本地管理页面"范围 | 以本地 Web 管理页（`config/index.html`）为准，WinForms 设置页同步关键项 | 前端工作量 |
| Q4 | 终端的身份标识（deviceId）来源 | 机器码（主板序列号+MAC 哈希）自动生成并首次注册 | 上报/升级范围匹配 |
| Q5 | 管理员初始密码来源 | 安装部署时初始化（安装参数或首次配置） | 部署流程 |
| Q6 | 连击次数/时间窗、上报默认频率 | 5 次/3 秒、60 秒（均可配） | 默认值确认 |
| Q7 | 是否需要看门狗防强杀（R6 增强） | 本期列为 P2 可选，不默认实施 | 可选工作量 |
| Q8 | 升级包签名（防篡改）要求 | 本期 SHA-256 校验；如需 RSA 签名验证另行增加 | 安全性等级 |

---

## 10. 附录

### 10.1 新增/修改文件清单汇总

| 工作流 | 新增 | 修改 |
|--------|------|------|
| WS1 | `Core/Models/UpgradeModels.cs`、`Core/Services/Upgrade/*.cs`、`src/Updater/*` | `Program.cs`、`HttpServer.cs`、`ThisDLL.csproj`、`setup.iss`、`build_run.bat` |
| WS2 | `Infrastructure/Camera/Abstractions/*`、`Plugin/*`、`Engine/*`、`Providers/*`、`plugins/cameras/*` | `CameraDeviceHandler.cs`（门面化）、`HttpServer.cs`（插件重扫路由）、`ThisDLL.csproj`、`setup.iss` |
| WS3 | `Core/Security/AdminAuthService.cs`、`ExitGuard.cs`、`UI/Forms/AdminPasswordDialog.cs` | `MainForm.cs`、`SettingsForm.cs`、`TrayIconManager.cs`、`FullscreenBrowserForm.cs`、`Program.cs` |
| WS4 | `Core/Models/ReportModels.cs`、`Infrastructure/Reporting/*` | `HttpServer.cs`（`/report/status`）、`Program.cs` |
| WS5 | `Core/Services/ServerConfigService.cs` | `Settings.cs`、`HttpServer.cs`（3 个路由）、`config/index.html`、`settings.xml`（模板） |

> 系统 A（SSR 后台管理系统）位于独立仓库，其文件清单在对应仓库维护；本表仅覆盖系统 B（本仓库）。管理端交付内容：升级发布模块与任务看板（WS1-T2/T3）、上报接收/存储/展示（WS4-T5）、`/api/health` 与升级/上报契约服务端实现。

### 10.2 配置项新增汇总

见 §3.3（`ServerConfig` / `Reporting` / `Upgrade` / `Security` / `CameraEngine` 配置段），全部向后兼容：一期 `settings.xml` 无需修改即可运行。

### 10.3 终端侧新增 API 汇总（Api-Key 鉴权，兼容既有风格）

| 方法 | 路径 | 用途 |
|------|------|------|
| GET | `/system/server-config` | 读取服务器配置 |
| POST | `/system/server-config/verify` | 连通性验证（返回 verifyToken） |
| POST | `/system/server-config` | 保存配置（强制校验 verifyToken） |
| GET | `/upgrade/status` | 升级状态（阶段/版本/进度/结果） |
| POST | `/upgrade/check-now` | 手动触发版本检测 |
| GET | `/report/status` | 上报状态（最近成功时间/队列长度/失败次数） |
| POST | `/camera/plugins/reload` | 摄像头插件热重扫 |

---

*文档结束。评审通过后，按 §2 WBS 拆分至迭代看板，并按 §6 里程碑推进。*