# 升级链路端到端测试（服务端 + 协议契约全验证）
# 用法：
#   1) 先确保 admin 后台正在运行（见 install-admin-task.ps1 或 start-admin.cmd）
#   2) powershell -ExecutionPolicy Bypass -File e2e-upgrade-test.ps1
#
# 它会在本地 :3000 上验证：上传合法 ZIP 升级包 → 发布强更任务（scope=deviceIds）
# → 终端 check 接口匹配到 2.1.2 → 包可下载 + SHA256 校验一致（含 Range 断点续传）
# → 上报 check/download/install/verify 四阶段 → 任务收敛为 success。
# 用「模拟终端」驱动真实 admin 接口，不依赖 .NET 终端二进制（无需 SDK），不动 publish/ 与配置。

$ErrorActionPreference = 'Stop'
$repo = 'D:\@Code\self-service-machine-assistant'
$adminDir = Join-Path $repo 'admin'
$base = 'http://localhost:3000'
$pub = Join-Path $repo 'publish'

# --- 0) 清理可能占用 3000 的残留 admin ---
Get-CimInstance Win32_Process -Filter "Name='node.exe'" -ErrorAction SilentlyContinue |
  Where-Object { $_.CommandLine -like '*index.mjs*' } |
  ForEach-Object { try { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue } catch {} }
Start-Sleep -Seconds 2

# --- 1) 启动 admin（本次测试内常驻；持久化请用 install-admin-task.ps1）---
$node = 'C:\Users\LF202\.workbuddy\binaries\node\versions\22.22.2-6\node.exe'
Start-Process -FilePath $node -ArgumentList '.output/server/index.mjs' -WorkingDirectory $adminDir -WindowStyle Hidden
$up = $false
for ($i = 0; $i -lt 20; $i++) {
  Start-Sleep -Seconds 2
  try { $t = [System.Net.Sockets.TcpClient]::new(); $t.Connect('127.0.0.1', 3000); $t.Close(); $up = $true; break } catch {}
}
if (-not $up) { Write-Host 'ADMIN_UP_FAIL'; exit 1 }
Write-Host '[1] admin up on :3000'

# --- 2) 管理令牌 ---
$tokenFile = Join-Path $adminDir 'data/admin-token'
$token = (Get-Content $tokenFile -Raw -ErrorAction Stop).Trim()
$headers = @{ Authorization = "Bearer $token" }
Write-Host "[2] token loaded (len=$($token.Length))"

# --- 3) 造一个合法的 2.1.2 升级包（取 publish 里真实文件，仅少量以加速测试）---
$pkg = Join-Path $env:TEMP 'ssm-upgrade-2.1.2.zip'
if (Test-Path $pkg) { Remove-Item $pkg -Force }
$seed = @('ThisDLL.exe', 'ThisDLL.dll', 'ThisDLL.Camera.Abstractions.dll') |
  ForEach-Object { Join-Path $pub $_ } | Where-Object { Test-Path $_ }
Compress-Archive -Path $seed -DestinationPath $pkg -Force
Write-Host "[3] package built: $([math]::Round((Get-Item $pkg).Length/1KB,1)) KB from $($seed.Count) real files"

# --- 4) 上传 ---
$curl = (Get-Command curl.exe -ErrorAction Stop).Source
$upJson = & $curl -s -F "file=@$pkg" -H "Authorization: Bearer $token" "$base/api/admin/upgrade/upload" | ConvertFrom-Json
if ($upJson.code -ne 0) { Write-Host ("UPLOAD_FAIL: " + ($upJson | ConvertTo-Json)); exit 1 }
Write-Host ("[4] upload ok: $($upJson.data.originalName) size=$($upJson.data.size) sha256=$($upJson.data.sha256.Substring(0,16))... url=$($upJson.data.packageUrl)")

# --- 5) 发布任务 ---
$taskBody = @{
  version       = '2.1.2'
  packageUrl    = $upJson.data.packageUrl
  sha256        = $upJson.data.sha256
  size          = $upJson.data.size
  scopeType     = 'deviceIds'
  deviceIds     = @('TESTDEVICE')
  forceUpgrade  = $true
} | ConvertTo-Json -Compress
$pubJson = Invoke-RestMethod -Uri "$base/api/admin/upgrade/publish" -Method Post -ContentType 'application/json' -Headers $headers -Body $taskBody
$taskId = $pubJson.data.id
Write-Host "[5] publish ok: taskId=$taskId version=2.1.2 scope=deviceIds(TESTDEVICE) forceUpgrade=true"

# --- 6) 终端 check（软模式免密钥）---
$chk = Invoke-RestMethod -Uri "$base/api/terminal/upgrade/check?deviceId=TESTDEVICE&currentVersion=2.1.1"
Write-Host ("[6] check: hasUpdate=$($chk.data.hasUpdate) version=$($chk.data.version) force=$($chk.data.forceUpgrade) packageUrl=$($chk.data.packageUrl)")

# --- 7) 下载 + SHA256 + Range 断点续传 ---
# check 端点已返回绝对 URL（origin + packageUrl），直接使用，勿再拼 $base
$pkgUrl = $chk.data.packageUrl
$dlPath = Join-Path $env:TEMP 'ssm-downloaded.zip'
Invoke-WebRequest -Uri $pkgUrl -OutFile $dlPath -UseBasicParsing
$shaGot = (Get-FileHash -Algorithm SHA256 -Path $dlPath).Hash.ToLower()
$shaOk = ($shaGot -eq $chk.data.sha256)
$dlLen = (Get-Item $dlPath).Length
Write-Host ("[7] download: bytes=$dlLen sha256match=$shaOk")
# Range 断点续传：请求前 100 字节应得 206
$wr = [System.Net.WebRequest]::Create($pkgUrl)
$wr.AddRange(0, 99); $wr.Method = 'GET'
$resp2 = $wr.GetResponse()
$buf = New-Object byte[] 100
$rs = $resp2.GetResponseStream()
$read = $rs.Read($buf, 0, 100)
$r2ok = ($resp2.StatusCode.value__ -eq 206 -and $read -eq 100)
$rs.Close(); $resp2.Close()
Write-Host ("[7b] range: http=$($resp2.StatusCode) bytes=$read expect206_100bytes=$r2ok")

# --- 8) 上报四阶段（模拟终端）---
function Report($stage, $result, $msg) {
  $b = @{ deviceId = 'TESTDEVICE'; taskId = $taskId; version = '2.1.2'; stage = $stage; result = $result; message = $msg } | ConvertTo-Json -Compress
  Invoke-RestMethod -Uri "$base/api/terminal/upgrade/report" -Method Post -ContentType 'application/json' -Body $b | Out-Null
}
Report 'check' 'success' 'version compared'
Report 'download' 'success' 'package downloaded + sha256 verified'
Report 'install' 'success' 'updater applied files'
Report 'verify' 'success' 'post-upgrade self-check passed'
Write-Host '[8] reports posted: check/download/install/verify -> success'

# --- 9) 任务应收敛为 success ---
Start-Sleep -Seconds 1
$tasks = Invoke-RestMethod -Uri "$base/api/admin/upgrade/tasks" -Headers $headers
$t = $tasks.data.tasks | Where-Object { $_.id -eq $taskId }
Write-Host ("[9] task status=$($t.status) reached=$($t.stats.reachedDevices) success=$($t.stats.successDevices) failed=$($t.stats.failedDevices)")

$pass = ($chk.data.hasUpdate -and $shaOk -and $r2ok -and $t.status -eq 'success')
Write-Host ("E2E_RESULT: $(if ($pass) { 'PASS' } else { 'FAIL' })")
exit $(if ($pass) { 0 } else { 1 })
