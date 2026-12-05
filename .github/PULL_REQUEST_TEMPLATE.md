## 这个 PR 做了什么

<!-- 一句话说明。关联 issue：Fixes #123 -->

## 涉及模块

- [ ] 终端（`src/`）
- [ ] 控制中心（`admin/`）
- [ ] 插件（`plugins/`）
- [ ] 构建 / 脚本 / 文档

## 自查清单

提交前请在本地跑一遍，与 CI 是同一套规则：

```bash
bash scripts/verify.sh --fast     # 审计：源码覆盖 / 凭据 / 静默 catch（约 1s）
bash scripts/verify.sh            # 全量：审计 + 终端构建 + 控制中心构建（约 35s）
```

- [ ] `scripts/verify.sh` 通过（或有说明为何跳过）
- [ ] 新增/修改的逻辑有对应单测（`tests/ThisDLL.Tests` 或 `admin/scripts/test-*.mjs`）
- [ ] 数据库 schema 变更**只**通过 `admin/server/utils/migrations.ts` 追加，未改历史项
- [ ] 没有提交 `admin/data/`、`releases/`、`logs/`、任何密钥或令牌
- [ ] 涉及用户可见行为时，已同步更新 `README.md` 或 `CHANGELOG.md`

## 影响的边界

<!-- 是否改变配置契约（configSchema.ts）、终端接口、升级协议？老版本终端/控制中心混跑会怎样？ -->

## 截图 / 日志

<!-- 终端行为改动请附实测截图或日志片段（已脱敏） -->
