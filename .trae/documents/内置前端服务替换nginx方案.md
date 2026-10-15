# 内置前端服务替换 nginx 实施方案

## Context（为什么要做）

nginx 这条路在本机连续暴露三个坑：

1. **Windows 版 nginx 不 daemon 化**：它前台常驻（master + worker），而 [NginxManager.RunNginx()](file:///d:/@Code/self-service-machine-assistant/plugins/apps/nginx/NginxManager.cs#L310-L330) 是按「启动进程会立刻退出」写的——`StandardError.ReadToEnd()` 先于 `WaitForExit` 执行，管道不关闭就永久阻塞，于是 `Start()` 卡死、既无成功日志也无失败日志，8082 实际未监听。
2. **必须随包携带二进制**：6.6MB 的 `nginx.exe` + `conf`，还要处理 `-p` 前缀的 `temp` 缓冲目录（已单独修过一次）。
3. **运维界面不友好**：接口转发只能靠手写原始 `nginx.conf`。

用户已确认改走**进程内自研 C# 服务**：静态托管 + 由配置文件（nginx 风格语法）驱动的接口转发。目标是**只换引擎，插件 id 与全部后台契约保持不变**。

## 已确认决策

| 决策项 | 结论 |
| --- | --- |
| 技术路线 | Plugin 内自研 C# HTTP 服务，零外部二进制、零新增 NuGet |
| 引擎底座 | **`TcpListener` + 最小 HTTP/1.1**（修正：不走 `HttpListener`） |
| 配置来源与形式 | 管理端仍下发 **nginx 风格文本**；终端自研解析器取代 `nginx -t` 校验 |
| 契约 | 插件 id `nginx`、`/api/terminal/nginx/*`、任务类型/动作、状态模块名与 detail 键、私有配置键 **全部不变** |
| 阶段范围 | 先静态托管；转发由同一配置文件驱动（前缀匹配 → 上游） |

> **底座修正说明**：之前给你的选项里写的是 `HttpListener`。计划阶段发现它在 Windows 上走 http.sys，绑定 `http://+:8082/`（即 `listen 8082;` 的全接口语义，主程序 `HttpServer` 也只敢绑 `localhost`）**需要预先 `netsh http add urlacl` 或管理员权限**；而 `TcpListener` 绑定 `0.0.0.0:port` 无需任何特权。Range/HEAD/流式转发这些本来都要手写，`HttpListener` 也省不掉，因此改用 `TcpListener`。若你更倾向 `HttpListener`（只绑 `127.0.0.1`、放弃外接访问），可以在实施前告诉我。

## 实施步骤

### P0 — 清理 nginx 二进制遗留（回到干净基线）

- 删除仓库根 `nginx\`（`nginx.exe`、`conf\`、`html\`、`logs\`、`temp\`）。
- [ThisDLL.csproj](file:///d:/@Code/self-service-machine-assistant/ThisDLL.csproj)：删除 `DeployNginxRuntime` Target（含注释块）。
- [build_run.bat](file:///d:/@Code/self-service-machine-assistant/build_run.bat)：删除 `if exist nginx ... xcopy ...` 三行。
- [.gitignore](file:///d:/@Code/self-service-machine-assistant/.gitignore)：删除 `nginx/` 忽略规则（该规则会误伤任意名为 nginx 的目录）。
- 删除陈旧产物：`bin\Debug\net6.0-windows\win-x64\nginx\` 与 `nginx-runtime\`。
- [NginxManager.cs](file:///d:/@Code/self-service-machine-assistant/plugins/apps/nginx/NginxManager.cs)：删除 `EnsureTempDirs()` 及其调用（专为 nginx `-p` 前缀所需，内置服务不需要）。

### P1 — 配置 DSL：词法/语法/模型（新增 3 个文件）

新增 `plugins/apps/nginx/Conf/` 下：`NginxConfLexer.cs`（`WORD/STRING/{/}/;/#` 分词，带行列号）、`NginxConfParser.cs`（递归下降 + 花括号配对）、`NginxConfModel.cs`（模型与 `Diagnostic`）。

**支持的指令子集**：顶层 `worker_processes`（忽略语义）、`events`（跳过）、`http`；`http` 内 `include`（忽略+warning）、`default_type`、`keepalive_timeout`（映射连接空闲超时）、`client_max_body_size`（映射请求体上限，支持 k/m/g）；`server` 内 `listen [host]:port`、`server_name`（忽略）、`root`、`index`、`location`；`location` 内 `proxy_pass`、`try_files`、`expires`、`add_header`、`root`、`proxy_set_header`。

**location 规格**：`= /path`（精确）、`/prefix`（前缀）、`^~ /prefix`（前缀且跳过正则）、`~*`/`~ regex`。已知限制：正则内含 `{}`（如 `{1,3}`）会破坏花括号配对，记为 warning 不予支持。

**容错与报错**：未知指令只记 warning 不中断；结构性错误（缺 `}`/缺 `;`、端口非法、`proxy_pass` 非绝对 http(s) 地址、正则编译失败）记 error 并中止解析。`Validate(text, out model, out message)` 汇总前若干条 error 生成人读文案（含行列），**取代 `nginx -t`**，错误文案原样走 [NginxTaskService](file:///d:/@Code/self-service-machine-assistant/plugins/apps/nginx/NginxTaskService.cs) 的上报 `message`（该链路无需改动）。

**默认配置模板**：仍产出 nginx 风格文本（后台照旧推送/回显），但去掉 `include mime.types;`；注释里给出一条 `location /api/ { proxy_pass ...; }` 示例，便于运维照抄。

### P2 — HTTP 引擎（新增 `HttpFrontendServer.cs`）

**IN**：HTTP/1.0 与 1.1；GET/HEAD/POST/PUT/DELETE/PATCH/OPTIONS；keep-alive（含最大请求数与空闲超时）；`Content-Length` 与 `chunked` 请求体；静态 `Range`/`206`；`HEAD`；目录 `index`；SPA `try_files` 兜底；双向流式（不整包驻留）；`502/504` 映射；优雅关闭（drain 3s）。

**OUT（明确不支持，写进设置页说明）**：HTTPS/TLS、HTTP/2、gzip/brotli、WebSocket 升级转发、`upstream` 负载均衡/重试、`rewrite`/`return`/`if`/`auth_basic`/`deny`、fastcgi/CGI、Trailer。命中这些指令 → warning「已忽略」。

**绑定语义**：`listen 8082;` / `0.0.0.0:8082` / `*:8082` → `IPAddress.Any`；`127.0.0.1:8082` / `localhost:8082` → 回环。**端口占用**是唯一需降级的情形：捕获 `SocketException(AddressAlreadyInUse)` → 返回 false 并输出可操作提示（改插件 `port`、改 conf `listen`、或释放端口）。

**并发**：单 accept 循环 + 每连接任务（并发上限信号量 64），路由表用 `volatile` + `Interlocked.Exchange` 原子替换。

### P3 — 静态服务（新增 `StaticFileHandler.cs` + `MimeTypes.cs`）

- 路径解析：Unescape 后逐段拒绝 `.`/`..`/空段/盘符冒号/反斜杠起始，`Path.GetFullPath` 必须仍在 `root` 内（防目录穿越）。
- 目录：命中 `index` 列表 → 返回文件；否则 404（不列目录）。
- SPA 兜底：按 `try_files` 近语义实现（`$uri` 存在 → 用；否则末项如 `/index.html` 内部重定向，状态 200）。
- 缓存头：命中 `location` 的 `expires`/`add_header` → 追加 `Expires` 与 `Cache-Control`。
- MIME：内置扩展名表（js/mjs/css/wasm/woff2/svg/json/map/图片/字体等），未知回落 `application/octet-stream`。
- `Range` 单段支持（`bytes=a-b|a-|-n`），多段回落 200 全量。

### P4 — 转发（新增 `ProxyHandler.cs`）

- **location 选择优先级**：`=` 精确 → 正则（首个命中）→ 前缀（最长优先）；`^~` 命中即跳过正则。
- **`proxy_pass` 语义**：无路径（`http://host:port` 或仅 `/`）→ 原样转发原始 URI+query；含路径（`http://host:port/base/`）→ 用 `base` 替换命中的 location 前缀（注意尾斜杠）。
- **请求**：方法原样；复制端到端头并剥除 hop-by-hop（`Connection/Keep-Alive/TE/Trailer/Transfer-Encoding/Upgrade/Proxy-*`）；重写 `Host`；追加 `X-Forwarded-For`/`X-Forwarded-Proto`/`X-Real-IP`；应用 `proxy_set_header`；body 流式（长度已知带 `Content-Length`，否则分块）。
- **响应**：`ResponseHeadersRead` 流式回写；剥 hop-by-hop；已知长度回 `Content-Length`，未知回 `Transfer-Encoding: chunked`（服务端重新分块）；`Content-Type`/`Set-Cookie`/`Cache-Control` 原样保留。
- **错误映射**：连接失败 → `502`；超时 → `504`；上游 4xx/5xx 原样透传。
- 命中含 `proxy_pass` 的 location 一律走上游（即使本地同名文件存在）。

### P5 — 门面改造（`NginxManager` 公开面不变）

- 保留 `Start/Stop/Restart/Reload/ApplyConfig/IsRunning/RootDir/ConfPath/GetVersion/EnsureRuntime`，内部实现换为引擎；保留 `HasBinary`（恒 true）与 `MissingBinaryHint`，使 `NginxTaskService.FailureMessage` 无需改动。
- `RuntimeDir` 仍为 `<主程序目录>\nginx-runtime`（不再放插件目录，因已无二进制需要随包），`ConfPath`/`LogsDir` 形态不变，`detail.confPath` 与后台展示不受影响。
- `Start()`：`EnsureRuntime()` → 解析 conf（有 error 则日志 + false）→ 引擎绑定；已在运行直接 true。
- `Reload()`：**先解析**，失败则完全不触碰运行中的服务；`listen` 未变 → `SwapConfig`（原子换路由表、不停服），变了 → Stop+Start 重绑（短暂瞬断，日志标注）。
- `ApplyConfig()`：**先校验后落盘**（失败时磁盘仍是上一份好配置，`confText` 不被非法内容污染）；通过后再 Reload/等待启动。
- `IsRunning()`：语义变为「监听器已绑定」。`GetVersion()` 返回引擎版本串（保证 `detail.version` 非空）。
- 线程安全：`Start/Stop/Restart/Reload/ApplyConfig` 共用同一把锁（任务线程与状态采集线程可能并发）。

### P6 — 设置页文案微调（可选、不动键名）

[settings.html](file:///d:/@Code/self-service-machine-assistant/plugins/apps/nginx/settings.html) 把「nginx 可执行文件路径」改为只读并标注「已弃用：内置服务无需二进制」；`confPath` 保持可用。私有配置键与 [configSchema.ts](file:///d:/@Code/self-service-machine-assistant/admin/server/utils/configSchema.ts) 均不改。

## 验证计划（本机，终端 8080/8081、管理端 3000、内置服务 8082）

1. **静态**：`GET /` → 200 `text/html`；`GET /assets/*.js` → 200 + `Cache-Control: public, immutable` + `Expires` + 正确 `Content-Type`；`GET /some/spa/route` → 200 返回 `index.html`；`GET /missing.png` → 404；`HEAD` 无 body 且 `Content-Length` 正确；`Range: bytes=0-99` → 206 + `Content-Range`。
2. **转发**：用 `TcpListener` 手写一个本机上流回显程序（避免用 `HttpListener` 起上游再次踩 urlacl），配置 `location /api/ { proxy_pass http://127.0.0.1:9000/; }` 验证前缀剥离、再验证无路径版原样透传；核对方法、`Host` 重写、`X-Forwarded-For`、POST body、响应状态/头/体、上游关闭 → 502、上游超时 → 504。
3. **热重载不重启**：下发 config 任务改 `location` → `IsRunning` 仍 true、端口不变、行为即时生效。
4. **非法配置上报**：下发缺 `}` 的 conf → 任务 result=fail 且 message 含行列与原因，运行中的服务继续正常响应、`confText` 仍为旧文本。
5. **端口占用**：先在 8082 起占位监听 → Start 返回 false + 可操作提示 + `running=false`；释放后再 Start → true。
6. **端到端**：`npm run dev`（注意 `npm run preview` 以 cwd=.output 运行，SQLite 与令牌都是另一份）→ 管理端发布 web 任务 → 终端空闲后差分部署 → 启动/热加载 → 上报 success → 设备详情模块 `nginx` 为 online 且 detail 键齐全；再走 config 与 command 的 start/stop/restart/reload。
7. **回归**：`dotnet build ThisDLL.csproj` 0 错误 0 警告；管理端 `npm run build` 通过（无契约改动，预期不受影响）。

## 风险与明确不做

- **手写 HTTP 的易错点**：keep-alive 帧边界、chunked 请求解码、大文件流式、并发连接数——一律以「读满 `Content-Length` / 读到 chunked 终止块」为准，禁止按行读 body。
- **正则 location 含 `{}`** 不支持（记 warning）；`rewrite/return/if` 等语义类指令静默忽略会让人误判配置生效，warning 文案必须点明。
- **路径安全**：URL 解码后必须做根目录 containment 校验（含 `%2e%2e`、反斜杠、盘符冒号）。
- **端口变更**：conf 改 `listen` 需重绑，有短暂瞬断；纯路由/静态规则变更不停服。
- **契约回归点**：`detail.version` 从 `nginx -v` 文本变为内置版本串；管理端目前只透传 detail，预期无影响，验证时确认一次。
- **既有缺口（本次不改，列入待办）**：[build_run.bat](file:///d:/@Code/self-service-machine-assistant/build_run.bat) 的 publish 步骤只拷根目录文件，**从不复制 `plugins\`**，因此从 `publish\` 启动时插件根本不会被加载；建议后续补一行 `xcopy /Y /Q /E "%OUTDIR%\plugins" publish\plugins\ >nul`。
