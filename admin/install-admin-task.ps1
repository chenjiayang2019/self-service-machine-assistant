# 以「管理员身份」运行本脚本：注册 SSM-Admin2 计划任务，使 admin 后台（:3000）常驻。
# 作用：开机 + 登录时自动启动；进程由任务计划服务（svchost）托管，跨 agent 调用 / 会话存活；
#       崩溃后每 1 分钟自动重启，最多 3 次；无执行时限（不会 72h 后被杀）。
#
# 用法（二选一）：
#   1) 资源管理器里右键本文件 →「使用 PowerShell 运行」→ 若提示权限，选「以管理员身份运行」；
#   2) 管理员 PowerShell 里执行：
#      powershell -ExecutionPolicy Bypass -File "D:\@Code\self-service-machine-assistant\admin\install-admin-task.ps1"

$node = 'C:\Users\LF202\.workbuddy\binaries\node\versions\22.22.2-6\node.exe'
$adminDir = 'D:\@Code\self-service-machine-assistant\admin'

if (-not (Test-Path $node)) { Write-Error "找不到 node：$node"; exit 1 }
if (-not (Test-Path (Join-Path $adminDir '.output/server/index.mjs'))) { Write-Error "找不到构建产物：$adminDir\.output\server\index.mjs（请先 pnpm build）"; exit 1 }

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

Unregister-ScheduledTask -TaskName 'SSM-Admin2' -Confirm:$false -ErrorAction SilentlyContinue
Register-ScheduledTask -TaskName 'SSM-Admin2' -Action $action -Trigger $triggers -Settings $settings -Principal $principal

Start-ScheduledTask -TaskName 'SSM-Admin2'
Start-Sleep -Seconds 3
$ok = $false
for ($i = 0; $i -lt 10; $i++) {
  try { $t = New-Object System.Net.Sockets.TcpClient; $t.Connect([System.Net.IPAddress]::Loopback, 3000); $t.Close(); $ok = $true; break } catch { Start-Sleep -Seconds 2 }
}
if ($ok) { Write-Host 'SSM-Admin2 已注册并启动，http://localhost:3000 可达' }
else { Write-Warning '任务已注册但 :3000 暂不可达，请检查构建产物与端口占用' }
