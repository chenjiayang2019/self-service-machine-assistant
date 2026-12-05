# 参与贡献

感谢你愿意花时间。这个项目的目标很具体：**让一批无人值守的终端设备，在内网或 NAT 之后也能被集中管起来**。所以贡献也从这里出发——能解决真实部署问题的改动，优先级永远高于"更优雅"的重构。

## 环境准备

| 依赖 | 版本 | 说明 |
| --- | --- | --- |
| .NET SDK | 6.0.x | 终端目标框架是 `net6.0-windows10.0.26100.0`，**必须是 Windows** |
| Node.js | 22.x 或更高 | 控制中心（Nuxt 3）与 `admin/scripts/*.mjs` 回归脚本 |
| Git for Windows | 任意较新版本 | 提供 `bash`，`scripts/verify.sh` 依赖它 |
| WebView2 Runtime | Evergreen 或固定版 | 终端全屏浏览器控件，缺失时终端白屏 |

## 跑起来

**终端**（首次会比较久，要还原 WinRT 投影）：

```bash
dotnet restore ThisDLL.csproj
dotnet build ThisDLL.csproj -c Release
```

日常开发直接用仓库根目录的 `build_run.bat`：它会构建、把产物同步到 `publish\`、然后启动程序。注意它会在启动前 `taskkill` 掉正在运行的 `ThisDLL.exe`——程序运行时会锁住自己的文件，不先关掉会导致 xcopy 静默失败、`publish\` 里一直是旧构建。

**控制中心**：

```bash
cd admin
pnpm install      # 以 pnpm-lock.yaml 为准，不要用 npm ci
pnpm dev          # http://localhost:3000
```

首次启动会自动生成 `admin/data/admin.db` 与 `admin/data/admin-token`。**这两个文件不会也不该入库**（`verify.sh` 会拦）。

## 提交前必跑

```bash
bash scripts/verify.sh --fast     # 仅审计，约 1s
bash scripts/verify.sh            # 全量：审计 + 两端构建，约 35s
```

建议装一次推送钩子，之后 `git push` 前自动跑 `--fast`：

```bash
bash scripts/install-hooks.sh
```

CI（`.github/workflows/ci.yml`）跑的是同一套规则，本地过了 CI 基本不会挂。

`verify.sh` 拦的三类问题都不是洁癖，是真实踩过的：

1. **源码被 .gitignore 静默吞掉**——Windows 下 `core.ignorecase=true`，裸写 `logs/` 会把 `src/Infrastructure/Logs/` 一起忽略，结果推送了编译不过的 HEAD；
2. **凭据误入库**——`admin/data/` 下的 SQLite 与 `admin-token`；
3. **`catch { }` 数量上涨**——无人值守终端上，被吞掉的异常等于"功能悄悄失效"，所以设了棘轮，只许降不许升。

## 代码约定

- **语言**：注释、日志、提交信息、文档一律中文。
- **提交信息**：Conventional Commits + 中文描述，形如 `fix(terminal): 配置拉取失败时不再无限重试`。常用 scope：`terminal`、`admin`、`plugin`、`build`、`docs`、`repo`。
- **一个提交一件事**：便于 `git bisect` 和回滚。
- **不要绕过 `configSchema.ts`**：配置契约是单一来源，控制中心据此渲染表单、终端据此校验，直接改下游字段会造成两端漂移。
- **数据库 schema 只走 `admin/server/utils/migrations.ts`**：往数组末尾追加 `{ version, name, sql }`，**不要修改历史项**。老库里已经手工加过的列，加 `isAlreadyApplied` 守卫。
- **新增逻辑要能测**：终端侧放 `tests/ThisDLL.Tests`（xunit），控制中心侧放 `admin/scripts/test-*.mjs`（无需额外依赖，`node --experimental-strip-types` 直接跑）。

## 插件

终端的能力扩展走插件：`plugins/cameras`、`plugins/apps/nginx`、`plugins/apps/system`。

- 公共契约在 `src/PluginAbstractions` / `plugins/cameras/_contracts`，改动即视为破坏性变更，需要在 PR 描述里说明影响面；
- 插件与宿主必须使用**同一个 TFM**（`net6.0-windows10.0.26100.0`），否则 `AssemblyLoadContext` 回退到宿主共享框架时会因 `Microsoft.Windows.SDK.NET` 版本不一致而加载失败；
- 新插件请附带一个可用的默认配置与最小可运行示例。

## 提 PR

- 先开 issue 对齐方案，避免写完才发现方向不对（小的修复可以直接提）。
- 按 PR 模板填自查清单，尤其是「是否改变配置契约 / 终端接口 / 升级协议」这一栏——**老版本终端与新版本控制中心混跑是常态**，破坏兼容性的改动要显式说明。
- 终端行为类改动请附实测截图或日志（脱敏后）。

## 报告问题

用 issue 模板填写，务必**移除 `X-Terminal-Key`、`admin-token`、内网地址与真实单位名称**。使用类问题请走 [Discussions](https://github.com/chenjiayang2019/self-service-machine-assistant/discussions)。

## 许可证

贡献即表示同意以 [Mulan PSL v2](LICENSE) 授权。
