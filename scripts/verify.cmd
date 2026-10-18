@echo off
rem ============================================================================
rem  scripts/verify.cmd —— Windows 下的便捷入口，等价于 bash scripts/verify.sh
rem  用法：scripts\verify.cmd            全量校验
rem        scripts\verify.cmd --fast     仅审计（约 1 秒）
rem        scripts\verify.cmd --no-admin 跳过控制中心构建
rem ============================================================================
setlocal
cd /d "%~dp0.."

where bash >nul 2>nul
if errorlevel 1 (
    echo [verify] 未找到 bash，请安装 Git for Windows 后从 Git Bash 中运行：
    echo          bash scripts/verify.sh %*
    exit /b 2
)

bash scripts/verify.sh %*
exit /b %ERRORLEVEL%
