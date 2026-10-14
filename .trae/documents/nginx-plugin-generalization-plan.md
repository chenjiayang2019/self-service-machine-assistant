# nginx 插件化改造方案（插件体系泛化）

## Context（背景与目标）

用户原始需求是「新增 **nginx 运行插件**」，在 Nuxt 后台管理 nginx 配置、发布 web 升级包、控制 nginx 进程。上一轮我把 nginx 实现成了**主程序内硬编码模块**（`src/Core/Services/Nginx/*`、`src/Infrastructure/Nginx/*`、`NginxStatusProvider`、`Settings.Nginx` + Nuxt 后台页面），**不是插件**，与项目硬约束「新能力走插件化、零侵入主程序」不符。

用户已确认方向：
- **泛化插件体系**，nginx 作为**真正的可插拔插件**加载；
- **Nuxt 后台保持现状**（`admin/` 的 nginx 页面与 `/api/terminal/nginx/*` 契约已实现并验证通过，本次**不改**）。

预期结果：nginx 能力可从 `plugins/` 目录整体启停/移除，主程序只保留**通用**插件宿主与接线，新增能力无需再改主程序。

## 范围决定（重要）

1. **摄像头插件体系保持独立、零改动**。摄像头是「按设备实例化 + 探测实例缓存 + hardwareId 通配路由 + per-device 会话」模型，nginx 是「单例常驻」模型；强行合并需重写 `TryResolveForDevice/EnumerateDevices/probe` 生命周期，回归风险远大于去重收益。本次新增**独立通用宿主**，摄像头那份代码**绝不触碰**。
2. **终端本地控制台 `config/index.html` 不做插件列表/菜单改造**（用户的「后台管理」= Nuxt 后台）。仅提供插件自带 `settings.html` 与通用配置读写 REST，供本机高级配置。
3. Nuxt 后台 `admin/` **零改动**；终端→后台拉取模型与 `nginx` 模块上报 detail 键**冻结不变**（后台 `getDeviceNginxInfo` 依赖）。

## 现状关键事实（已核实）

- 抽象契约：`src/CameraAbstractions/ThisDLL.Camera.Abstractions.csproj`（net6.0，仅依赖 OpenCvSharp4）。
- 加载/宿主：`src/Infrastructure/Camera/Plugin/CameraPluginLoader.cs`（manifest→契约校验→`CameraPluginLoadContext` 可卸载 ALC→校验 `ICameraProvider`；共享白名单 `thisdll.camera.abstractions`、`opencvsharp` 回退默认上下文）、`CameraPluginHost.cs`（根目录 `plugins/cameras`、菜单/设置页/私有 config/静态文件）。
- 插件工程范式：`plugins/cameras/demo.sim/DemoSimProvider.csproj`（net6.0-windows，`OutputPath` 落自身目录，`ProjectReference` 抽象工程）。
- 主工程 `ThisDLL.csproj`：`EnableDefaultCompileItems=false` 逐目录 glob；插件工程用 `ProjectReference ReferenceOutputAssembly="false" Private="false"` 仅纳入构建链；`DeployCameraPlugins` Target 复制 `plugins/cameras/**` 运行时资产到输出目录。
- 上报 SPI：`IHardwareStatusProvider{ModuleName; Collect()→ReportModuleStatus{Name,Status,Detail}}`，`StatusReportService` 构造收 `IEnumerable<IHardwareStatusProvider>`，周期上报 `/api/terminal/status/report`。
- 主窗体接线：`MainForm.cs` 持有 `_idleTracker`（`Application.AddMessageFilter` 注册）、`_nginxManager/_nginxService`、`_fullscreenForm`；`ReloadKioskPage()`→`_fullscreenForm?.Reload()`。
- 待抽出模块：`NginxService`（任务轮询/空闲门控/web/config/command/上报/`_failedTasks` 防重试）、`IdleTracker`（跨线程安全，lock 保护）、`NginxManager`（进程/配置/`ApplyConfig`=`nginx -t` 后 reload/`Restart`）、`WebContentDeployer`（内容哈希差分 + Zip Slip 防护）、`Settings.Nginx`（`NginxSettings`）。

## 实施步骤

### P0 抽象层（新增，无依赖）
- 新增 `src/PluginAbstractions/ThisDLL.Plugin.Abstractions.csproj`：`net6.0`，`AssemblyName=ThisDLL.Plugin.Abstractions`，**不依赖** WinForms/OpenCvSharp。
- 新增 `src/PluginAbstractions/IPluginAbstractions.cs`：
  - `IPlugin{ string Id; string Name; void OnStart(IPluginContext ctx); void OnStop(); }`
  - `IPluginContext{ IPluginLogger Logger; string PluginDirectory; string DeviceId; string ServerBaseUrl; string AppBaseDirectory; bool IsUserIdle(int minutes); int IdleMinutesElapsed(); void ReloadKioskPage(); string GetConfigJson(); void SaveConfigJson(string json); }`
  - `IPluginLogger{ Info/Warning/Error/Debug(string) }`
  - `IPluginStatusProvider{ string Name; PluginModuleStatus Collect(); }`，`PluginModuleStatus{ Name; Status; Dictionary<string,object> Detail }`
- 新增 `src/PluginAbstractions/ThisDLL.PluginContract.cs`：`SupportedMajor=1; SupportedMinor=0; IsCompatible(Version)`（仿 `CameraContract`）。

### P1 通用插件宿主（新增，依赖 P0）
- `src/Infrastructure/Plugin/AppPluginManifest.cs`：`{Id,Name,ContractVersion,Assembly,Type,Enabled,Priority,SettingsPage,Menu[]}`（剔除摄像头专有 `matchHardwareIds`；`Menu` 复用 `Id/Title/Page/Order` 结构）。
- `src/Infrastructure/Plugin/AppPluginLoader.cs`：`TryLoad(dir,logger,out result)` 沿用 `CameraPluginLoader` 的写法（manifest 解析→契约版本校验→可卸载 ALC 加载→校验实现 `IPlugin`），共享白名单加 `thisdll.plugin.abstractions`；失败仅日志 + `Unload`（失败隔离）。
- `src/Infrastructure/Plugin/AppPluginHost.cs`：根目录 `AppContext.BaseDirectory/plugins/apps`；**单例生命周期**（每插件一个实例，区别于摄像头 `CreateInstance`）；方法：`Load/Reload/GetInfos/StartAll(ctx)/StopAll/GetStatusProviders/GetMenuItems/GetSettingsPage/TryGetPluginFile(防路径穿越)/GetPluginConfigJson/SavePluginConfigJson`。`Reload()` = `StopAll`→`Unload`→`Load`。
- `src/Infrastructure/Plugin/PluginStatusProviderAdapter.cs`：把插件 `IPluginStatusProvider` 适配为宿主 `IHardwareStatusProvider`（适配器在主程序内，插件不感知 `ReportModuleStatus`）。

### P2 nginx 插件工程（新增，依赖 P0）
- 新增 `plugins/apps/nginx/NginxPlugin.csproj`：`net6.0-windows`，`OutputPath` 落自身目录，`ProjectReference` 抽象工程；**禁止**引用主程序 `ThisDLL`。
- 搬迁并改命名空间（`ThisDLL.Plugin.Nginx`），逐类替换宿主依赖：
  - `NginxManager.cs`：`NginxSettings`→插件自有 `NginxConfig`；`Logger`→`IPluginLogger`；`AppContext.BaseDirectory`→`ctx.AppBaseDirectory`。
  - `WebContentDeployer.cs`：仅去掉 `Logger` 类型依赖。
  - `NginxTaskService.cs`（原 `NginxService`）：`Settings.Nginx`→`NginxConfig`；`ServerConfigService.ResolveBaseUrl()`→`ctx.ServerBaseUrl`；`MachineId.Get()`→`ctx.DeviceId`；`IdleTracker`→`ctx.IsUserIdle/IdleMinutesElapsed`；`_reloadPage`→`ctx.ReloadKioskPage`。**状态机与 `_failedTasks` 防重试逻辑整段照抄**（idle/waiting/executing/downloading/deploying/configuring/failed）。
- 新增 `NginxPlugin.cs`：实现 `IPlugin`+`IPluginStatusProvider`；`Name="nginx"`，`Detail` 键**保留全部** `enabled/port/rootDir/running/confPath/version/confText`（与 Nuxt 契约逐键对齐）。
- 新增 `NginxConfig.cs`（原 `NginxSettings` 字段：`Enabled/Port/RootDir/ExecutablePath/ConfPath/IdleMinutes/AutoReloadPage/CheckIntervalSec`）、`manifest.json`（`Id=nginx`、`contractVersion=1.0`、`settingsPage=settings.html`、`enabled=true`）、`settings.html`（端口/目录/二进制路径/空闲阈值/开关）、`config.json`（默认值，`Enabled=false`）。

### P3 主程序通用接线（依赖 P1）
- `src/Application/Program.cs`：删除 `NginxManager`/`NginxStatusProvider` 装配；改为 `AppPluginHost`、`host.Load()`；`StatusReportService` 用内置 providers **`Concat(host.GetStatusProviders())`** 构造（**不改 `StatusReportService` 签名**，比加 `AddProvider` 更少改动）；把 `host` 传给 `HttpServer` 与 `MainForm`；关闭时 `host.StopAll()`。
- `src/UI/Forms/MainForm.cs`：删 `_nginxManager/_nginxService` 字段与 `NginxService` 属性；**保留** `_idleTracker` 与 `AddMessageFilter`；新增 `_pluginHost`；构造 `PluginContext`（包装 `Logger/_idleTracker/ReloadKioskPage/DeviceId/ServerBaseUrl/AppBaseDirectory` + 插件目录）后 `host.StartAll(ctx)`（放到后台线程，避免阻塞 UI）。
  - **修复既有缺陷**：`ReloadKioskPage()` 需做 `InvokeRequired → BeginInvoke` 跨线程封送（原实现从后台线程直接调 `_fullscreenForm.Reload()`，WebView2 操作必须在 UI 线程）。
- `src/Infrastructure/Http/HttpServer.cs`：
  - 构造函数新增**可选** `AppPluginHost appPluginHost = null`；
  - `/plugins/{id}/{file}` 静态服务：先试摄像头 host，失败再试 app host（**不新增路由**，摄像头分支完全不进）；
  - 新增通用私有配置读写 `GET|POST /plugins/{id}/config`（复用摄像头同款实现），供插件 `settings.html` 使用。
- `src/Core/Services/Settings.cs`：删除 `NginxSettings` 与 `Nginx` 属性（配置改由插件 `config.json` 承载；旧的 `settings.xml` 中 `Nginx` 节点自然被忽略）。
- `src/Core/Services/IdleTracker.cs`：从 `src/Core/Services/Nginx/` 移到 `src/Core/Services/`，命名空间改为 `ThisDLL.Core.Services`（**保留在主程序**，仅通过 context 暴露能力）。

### P4 构建/部署（依赖 P2）
- 改 `ThisDLL.csproj`：
  - `ProjectReference` 加 `src\PluginAbstractions\ThisDLL.Plugin.Abstractions.csproj`（**正常复制**，非 `Private=false`——抽象 DLL 必须随主程序发布到 exe 根目录，否则插件加载必失败）；
  - `ProjectReference` 加 `plugins\apps\nginx\NginxPlugin.csproj`（`ReferenceOutputAssembly="false" Private="false"`）；
  - `Compile Include` 增 `src\Infrastructure\Plugin\*.cs`；删除 `src\Infrastructure\Nginx\*.cs`、`src\Core\Services\Nginx\*.cs` 两行 glob；
  - 新增 Target `DeployAppPlugins AfterTargets="Build"`：把 `plugins\apps\**\{dll,deps.json,runtimeconfig.json,manifest.json,config.json,settings.html}`（排除 `obj/bin`）复制到 `$(OutputPath)plugins\apps`（照抄 `DeployCameraPlugins` 写法）。

### P5 删除（依赖 P3 接线完成）
- 删 `src/Core/Services/Nginx/NginxService.cs`、`src/Infrastructure/Nginx/NginxManager.cs`、`src/Infrastructure/Nginx/WebContentDeployer.cs`、`src/Infrastructure/Reporting/Hardware/NginxStatusProvider.cs`（内容已在 P2 迁入插件工程）。

## 复用与一致性要点

- **ALC 跨上下文类型身份**：抽象程序集名必须进插件 ALC 共享白名单（前缀匹配），命中即 `return null` 回退默认上下文，`typeof(IPlugin).IsAssignableFrom(pluginType)` 才成立；插件工程把抽象 DLL 复制进自身目录不影响（被白名单拦截）。
- **禁止跨边界传 main 类型**：一切经 `IPluginLogger`/`IPluginContext` 包装；插件编译期不得引用 `ThisDLL`。
- **契约兼容/失败隔离/可卸载热重扫**：全部沿用 `CameraPluginLoader` 既有写法（`Version.TryParse` + `IsCompatible`；`TryLoad` 全 try/catch + `Unload`；`OnStart/OnStop` 逐个 try/catch）。
- **Nuxt 契约冻结**：插件轮询 `/api/terminal/nginx/tasks`、上报 `/api/terminal/nginx/report`；状态模块名 `nginx` 与 detail 键不变。

## 风险与回退

| 风险 | 缓解/回退 |
|---|---|
| 抽象 DLL 未随主程序发布 | 用正常 `ProjectReference`（非 `Private=false`）；构建后校验 exe 根目录存在 `ThisDLL.Plugin.Abstractions.dll` |
| 插件加载失败导致后台 nginx 状态断流 | `manifest.enabled=true` 恒加载，仅用 `config.json.Enabled` 门控「是否轮询/拉起」；provider 恒上报 `name=nginx`，未启用时 status=offline（与旧行为逐键一致） |
| 无 `nginx.exe` | `ResolveBinary/Start` 已容错（返回 false 不崩），状态照报 |
| 需要彻底关闭 | ① `config.json` `Enabled=false`（无轮询/无进程控制，仅离线上报）②移走 `plugins/apps/nginx/`（模块消失）③ revert 提交回内置（旧 4 文件在 git 历史） |
| 摄像头回归 | 摄像头相关文件**一行不动**；`HttpServer` 仅在 `/plugins/{id}/{file}` 加一处「先试 camera 再试 app」回退分支 |
| 跨线程刷新页面崩溃（既有缺陷） | `ReloadKioskPage` 加 `InvokeRequired→BeginInvoke` |

## 验证（端到端）

1. 构建：`& "C:\Users\LF202\.dotnet\dotnet.exe" build ThisDLL.csproj -c Debug`（0 错 0 警）；校验输出 `plugins\apps\nginx\{NginxPlugin.dll,deps.json,runtimeconfig.json,manifest.json,config.json,ThisDLL.Plugin.Abstractions.dll}` 与 exe 根目录 `ThisDLL.Plugin.Abstractions.dll`。
2. 插件加载与上报（**无 nginx.exe**）：`config.json Enabled=true` → 日志见「已加载 nginx.service」；`/api/terminal/status/report` 的 modules 含 `nginx`；Nuxt nginx 页显示该设备 `running=false`、`confText=默认模板`。
3. 任务链：Nuxt 发布 `web`（差分 +N/~N/-N → 热加载 → 抛错前刷新全屏页）、`config`（`nginx -t` 失败→上报 fail 且不重试）、`command`（start/stop/restart/reload）。
4. 空闲门控：持续键鼠输入 → 任务停在 `waiting`；静置 ≥ `IdleMinutes` → 执行。
5. 摄像头回归：`GET /camera/plugins`、`POST /camera/plugins/reload`、设备预览/开关正常。
6. 热重扫：`host.Reload()` 后插件仍可 `StartAll`（ALC 已卸载重建）。
7. 一键回退：`config.json Enabled=false` → 无进程控制、仅离线上报；移走插件目录 → 模块消失。
