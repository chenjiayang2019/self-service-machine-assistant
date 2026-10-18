#!/usr/bin/env bash
# ============================================================================
# 安装 git 钩子：推送前跑 scripts/verify.sh --fast（约 1 秒）
#
# 为什么是 pre-push 而不是 pre-commit：
#   待提交的源码是否被 .gitignore 忽略，在「提交前」就能查；
#   但完整构建太慢，不适合每次提交都跑 —— 折中放在推送前，且只跑快速审计。
#   需要强制跳过时：git push --no-verify
# ============================================================================
set -euo pipefail

cd "$(dirname "$0")/.."
REPO_ROOT=$(git rev-parse --show-toplevel 2>/dev/null) || {
  echo "不在 git 仓库内，无法安装钩子"; exit 2
}
HOOK="$REPO_ROOT/.git/hooks/pre-push"

if [ ! -x "$REPO_ROOT/scripts/verify.sh" ]; then
  chmod +x "$REPO_ROOT/scripts/verify.sh" 2>/dev/null || true
fi

mkdir -p "$REPO_ROOT/.git/hooks"
cat > "$HOOK" <<'HOOK_BODY'
#!/usr/bin/env bash
# 由 scripts/install-hooks.sh 生成
# 用 bash 显式调用：Windows 下 core.filemode 可能为 false，脚本的可执行位不一定被保留
exec bash "$(git rev-parse --show-toplevel)/scripts/verify.sh" --fast
HOOK_BODY
chmod +x "$HOOK"

echo "已安装 pre-push 钩子：$HOOK"
echo "推送前将自动执行 scripts/verify.sh --fast（可用 git push --no-verify 跳过）"
