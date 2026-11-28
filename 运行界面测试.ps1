<#
.SYNOPSIS
  用真实浏览器（Microsoft Edge + CDP）跑一遍申请人端 / 管理端 / 假人配送的完整界面链路。

.DESCRIPTION
  前置条件：
    1. 已运行 .\启动系统.ps1（API 监听 8787，QueueBroker 监听 8788，Bot 模拟器在线）；
    2. 本机安装 Node.js 18+ 与 Microsoft Edge。

  脚本会：
    - 探测 http://127.0.0.1:8787/api/health，未启动则提示先启动系统并退出；
    - 以无头模式启动 Edge（独立临时用户目录、独立调试端口），不污染日常浏览器配置；
    - 打开申请人端，验证物品目录 / 图标 / 分类筛选 / 搜索 / 显示更多 / 卡片回填；
    - 提交一条物流申请，验证单号与「我的申请」列表；
    - 登录管理后台（含 CSRF 校验），审批该申请，验证自动下发；
    - 等待假人（Bot 模拟器）完成配送，验证申请变为已完成；
    - 额外验证「源容器库存不足」时审批给出明确提示且申请保持已批准；
    - 全过程关键节点截图写入 artifacts\shots。

.PARAMETER BaseUrl
  API 基地址，默认 http://127.0.0.1:8787

.PARAMETER EdgePath
  Edge 可执行文件路径，默认自动探测常见安装位置。

.PARAMETER ShotDir
  截图输出目录，默认 artifacts\shots
#>
[CmdletBinding()]
param(
    [string]$BaseUrl = "http://127.0.0.1:8787",
    [string]$EdgePath = "",
    [string]$ShotDir = "artifacts\shots"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

function Write-Step([string]$text) { Write-Host "`n$text" -ForegroundColor Cyan }

Write-Step "== 检查依赖 =="

$node = Get-Command node -ErrorAction SilentlyContinue
if (-not $node) { throw "未找到 Node.js，请先安装 Node.js 18+。" }
Write-Host "Node: $(& node --version)" -ForegroundColor DarkGray

if (-not $EdgePath) {
    $candidates = @(
        "C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
        "C:\Program Files\Microsoft\Edge\Application\msedge.exe"
    )
    $EdgePath = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $EdgePath -or -not (Test-Path $EdgePath)) { throw "未找到 Microsoft Edge，请用 -EdgePath 指定。" }
Write-Host "Edge: $EdgePath" -ForegroundColor DarkGray

Write-Step "== 检查系统是否已启动 =="
$healthOk = $false
try {
    $health = Invoke-RestMethod -Uri "$BaseUrl/api/health" -TimeoutSec 5
    $healthOk = ($health.status -eq "ok")
} catch {
    $healthOk = $false
}
if (-not $healthOk) {
    Write-Host "API 未就绪（$BaseUrl/api/health 无响应）。" -ForegroundColor Yellow
    Write-Host "请先执行：powershell -ExecutionPolicy Bypass -File .\启动系统.ps1" -ForegroundColor Yellow
    exit 1
}
Write-Host "API 正常：$BaseUrl" -ForegroundColor Green

Write-Step "== 运行界面冒烟测试 =="
$env:SMOKE_BASE = $BaseUrl
$env:SMOKE_EDGE = $EdgePath
& node "tools\ui-smoke.mjs" $ShotDir
$code = $LASTEXITCODE

if ($code -eq 0) {
    Write-Host "`n界面冒烟测试全部通过。截图见 $ShotDir" -ForegroundColor Green
} else {
    Write-Host "`n界面冒烟测试存在失败项，请查看上方日志。" -ForegroundColor Red
}
exit $code