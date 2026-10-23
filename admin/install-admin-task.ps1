# 以「管理员身份」运行本脚本：注册控制中心（:3000）的常驻计划任务。
# 作用：开机 + 登录时自动启动；进程由任务计划服务（svchost）托管，跨 agent 调用 / 会话存活；
#       崩溃后每 1 分钟自动重启，最多 3 次；无执行时限（不会 72h 后被杀）；
#       电池供电也照常启动（曾因默认 DisallowStartIfOnBatteries 卡在 Queued）。
#
# 路径与任务名**自动探测**（此前硬编码另一台机器的路径，换机必挂）：
#   - node.exe：PATH 上的 node，或 ~/.workbuddy/binaries/node 下的 node
#   - admin 目录：本脚本所在目录
#   - 任务名：默认 SSM-Admin-Console（可用 -TaskName 覆盖）
#
# 用法：在管理员 PowerShell 里执行本脚本（可加 -TaskName 覆盖默认任务名）。
#
# 附带建议（可分开执行）：
#   每日备份挂每日任务跑 admin\scripts\backup-admin-db.mjs 即可，
#   参考 SSM-Admin-DBBackup（每日 03:30，VACUUM INTO 快照，保留 14 份）。

param(
    [string]$TaskName = 'SSM-Admin-Console'
)

$ErrorActionPreference = 'Stop'
$adminDir = Split-Path -Parent $MyInvocation.MyCommand.Path

function Resolve-NodeExe {
    $fromPath = (Get-Command node -ErrorAction SilentlyContinue).Source
    if ($fromPath) { return $fromPath }
    $candidates = Get-ChildItem "$env:USERPROFILE\.workbuddy\binaries\node" -Recurse -Filter node.exe -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match 'versions' } |
        Select-Object -ExpandProperty FullName
    if ($candidates) { return $candidates[0] }
    throw '找不到 node.exe（PATH 与 .workbuddy binaries 都没有）'
}

$node = Resolve-NodeExe
if (-not (Test-Path (Join-Path $adminDir '.output/server/index.mjs'))) {
    Write-Error "找不到构建产物：$adminDir\.output\server\index.mjs（请先 pnpm build）"
    exit 1
}

Write-Host "node   = $node"
Write-Host "admin  = $adminDir"
Write-Host "task   = $TaskName"

$action = New-ScheduledTaskAction -Execute $node -Argument '.output/server/index.mjs' -WorkingDirectory $adminDir
$triggers = @(
    (New-ScheduledTaskTrigger -AtStartup),
    (New-ScheduledTaskTrigger -AtLogOn)
)
$settings = New-ScheduledTaskSettingsSet `
    -RestartCount 3 `
    -RestartInterval (New-TimeSpan -Minutes 1) `
    -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries `
    -MultipleInstances IgnoreNew
# 去掉默认的 72h 执行时限（设为无限制，后台需长期运行）
$settings.ExecutionTimeLimit = [TimeSpan]::Zero

$principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Limited

Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction SilentlyContinue
Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger $triggers -Settings $settings -Principal $principal

Start-ScheduledTask -TaskName $TaskName
Start-Sleep -Seconds 3
$ok = $false
for ($i = 0; $i -lt 10; $i++) {
    try { $t = New-Object System.Net.Sockets.TcpClient; $t.Connect([System.Net.IPAddress]::Loopback, 3000); $t.Close(); $ok = $true; break } catch { Start-Sleep -Seconds 2 }
}
if ($ok) { Write-Host "$TaskName 已注册并启动，http://localhost:3000 可达" }
else { Write-Warning "任务已注册但 :3000 暂不可达，请检查构建产物与端口占用" }
