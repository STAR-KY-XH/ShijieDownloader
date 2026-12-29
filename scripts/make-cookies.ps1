# 视界下载器 · YouTube Cookie 导出工具
# 用途：完全退出 Edge 后，从 Edge(Profile 1) 导出 YouTube 登录态到 cookies.txt
#       下载器（DafeiyuTube）会自动读取 ..\cookies.txt，从此不再受 "Sign in to confirm you're not a bot" 影响
# 用法：右键「使用 PowerShell 运行」，或在 pwsh 里执行  .\make-cookies.ps1

$ErrorActionPreference = 'Stop'
$root   = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe    = Join-Path $root 'DafeiyuTube\tools\yt-dlp.exe'
$out    = Join-Path $root 'cookies.txt'
$db     = 'C:\Users\STAR-KY-XH\AppData\Local\Microsoft\Edge\User Data\Profile 1\Network\Cookies'
$testUrl = 'https://www.youtube.com/watch?v=MR76Lhnan1s'

Write-Host '=== 视界下载器 · YouTube Cookie 导出 ===' -ForegroundColor Cyan

if (-not (Test-Path $exe)) { Write-Host "找不到 yt-dlp.exe：$exe" -ForegroundColor Red; exit 1 }

# 1. 等 Edge 完全退出（cookie 数据库被独占锁住时无法复制）
for ($i = 0; $i -lt 60; $i++) {
    $running = @(Get-Process msedge -ErrorAction SilentlyContinue).Count
    $locked = $true
    try { $fs = [System.IO.File]::Open($db, 'Open', 'Read', 'ReadWrite'); $fs.Close(); $locked = $false } catch { }
    if (-not $locked) { Write-Host "Edge 已退出，开始导出…" -ForegroundColor Green; break }
    if ($i -eq 0) { Write-Host '请完全退出 Edge（右上角 X 之后，托盘里也退出 / 任务管理器结束所有 msedge.exe）…' -ForegroundColor Yellow }
    Start-Sleep -Seconds 5
}
$locked = $true
try { $fs = [System.IO.File]::Open($db, 'Open', 'Read', 'ReadWrite'); $fs.Close(); $locked = $false } catch { }
if ($locked) { Write-Host '等待超时：Edge 还在运行，cookie 库被锁。请关掉 Edge 后再运行本脚本。' -ForegroundColor Red; exit 1 }

# 2. 导出
Write-Host "导出到：$out" -ForegroundColor Cyan
$env:PYTHONUNBUFFERED = '1'
& $exe --proxy http://127.0.0.1:7890 --cookies-from-browser "edge:Profile 1" --cookies $out --skip-download --print "%(title)s" $testUrl
if ($LASTEXITCODE -ne 0) {
    Write-Host '' -ForegroundColor Red
    Write-Host '导出失败。常见原因：新版 Edge 的 cookie 加密（App-Bound Encryption）解不开。' -ForegroundColor Red
    Write-Host '替代方案：在 Edge 装扩展 “Get cookies.txt LOCALLY”，登录 YouTube 后导出，' -ForegroundColor Yellow
    Write-Host "把文件保存为：$out" -ForegroundColor Yellow
    exit 1
}
Write-Host ''
Write-Host "完成：$(Get-Item $out | Select-Object -ExpandProperty Length) 字节" -ForegroundColor Green
Write-Host '现在打开下载器，直接下载即可（它会自动用这份 cookies.txt）。' -ForegroundColor Green
