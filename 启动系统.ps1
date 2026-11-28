<#
.SYNOPSIS
启动 Minecraft 物品物流演示（QueueBroker + API + Bot 模拟器）。
Fabric 服务端模组独立安装，不在此脚本中启动。
默认端口 8787/8788，本地演示账号 admin / Admin@123456。
#>
param(
    [switch]$NoBot,
    [switch]$NoBrowser,
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '演示进程管理.ps1')
$root = $PSScriptRoot
$runtime = Join-Path $root '网页后端\data\runtime'
$logDir = Join-Path $runtime 'logs'
$runDir = Join-Path $runtime 'run'
$pidFile = Join-Path $runDir 'pids.json'
$apiPort = 8787
$queuePort = 8788
$apiUrl = "http://127.0.0.1:$apiPort"
$queueUrl = "http://127.0.0.1:$queuePort"
$runId = [Guid]::NewGuid().ToString('N')
$services = [Collections.Generic.List[object]]::new()

function Start-DemoService {
    param([string]$Name, [string]$Dll, [hashtable]$EnvMap, [string]$Arguments = '')

    $outLog = Join-Path $logDir "$Name.out.log"
    $errLog = Join-Path $logDir "$Name.err.log"
    $previousEnvironment = @{}
    try {
        foreach ($key in $EnvMap.Keys) {
            $previousEnvironment[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
            [Environment]::SetEnvironmentVariable($key, $EnvMap[$key], 'Process')
        }
        $process = Start-Process -FilePath $dotnet -ArgumentList "`"$Dll`" $Arguments" -WorkingDirectory $root `
            -RedirectStandardOutput $outLog -RedirectStandardError $errLog -WindowStyle Hidden -PassThru
    } finally {
        foreach ($key in $previousEnvironment.Keys) {
            [Environment]::SetEnvironmentVariable($key, $previousEnvironment[$key], 'Process')
        }
    }

    try {
        $entry = [pscustomobject]@{
            name = $Name
            pid = $process.Id
            startedUtcTicks = [string]$process.StartTime.ToUniversalTime().Ticks
            runId = $runId
        }
    } catch {
        try {
            if (-not $process.HasExited) { $process.Kill() }
        } finally { $process.Dispose() }
        throw "$Name 启动后无法登记进程，请查看 $errLog。"
    }
    $service = [pscustomobject]@{ Entry = $entry; Process = $process; ErrorLog = $errLog }
    $services.Add($service)
    Write-DemoProcesses $pidFile @($services | ForEach-Object { $_.Entry })
    Write-Host ('      {0,-14} PID {1}' -f $Name, $entry.pid)
    return $service
}

function Wait-DemoService {
    param($Service, [string]$HealthUrl, [int]$Port)

    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt 30) {
        if ($Service.Process.HasExited) {
            throw "$($Service.Entry.name) 提前退出，请查看 $($Service.ErrorLog)。"
        }
        try { $health = Invoke-RestMethod -Uri $HealthUrl -TimeoutSec 2 }
        catch { $health = $null }
        if ($health.status -eq 'ok' -and (Get-NetTCPConnection -State Listen -LocalPort $Port `
                -OwningProcess $Service.Entry.pid -ErrorAction SilentlyContinue)) { return }
        Start-Sleep -Milliseconds 250
    }
    throw "$($Service.Entry.name) 未在预期时间内就绪，请查看 $($Service.ErrorLog)。"
}

function Clear-ThisDemoRun {
    if ($services.Count -eq 0) { return }
    $current = @(Read-DemoProcesses $pidFile)
    # A separate stop/start may have replaced the registry while this terminal was waiting.
    $otherRecords = @($current | Where-Object { $_.runId -ne $runId })
    $remaining = @(Stop-RecordedDemoProcesses @($services | ForEach-Object { $_.Entry }))
    Write-DemoProcesses $pidFile ($otherRecords + $remaining)
    if ($remaining.Count -gt 0) { Write-Warning "部分进程未退出，仍可使用停止脚本：$pidFile" }
}

try {
    Invoke-WithDemoProcessLock $pidFile {
        try {
            foreach ($entry in (Read-DemoProcesses $pidFile)) {
                $previousProcess = Get-OwnedDemoProcess $entry
                if ($null -ne $previousProcess) {
                    $previousProcess.Dispose()
                    throw '已有演示进程在运行，请先执行 .\停止系统.ps1。'
                }
            }
            Write-DemoProcesses $pidFile @()
            foreach ($port in @($apiPort, $queuePort)) {
                if (Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue) {
                    throw "端口 $port 已被占用。"
                }
            }
            New-Item -ItemType Directory -Force -Path $runtime, $logDir, $runDir | Out-Null

            $dotnetCommand = Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue
            if (-not $dotnetCommand) { throw '未找到 dotnet。请安装 .NET 10 SDK/Runtime。' }
            $dotnet = $dotnetCommand.Source
            if (-not $SkipBuild) {
                Write-Host '[1/5] 构建 Release ...' -ForegroundColor Cyan
                & $dotnet build (Join-Path $root 'LogisticsSystem.slnx') -c Release --nologo | Out-Host
                if ($LASTEXITCODE -ne 0) { throw '构建失败，已停止启动。' }
            }

            $apiDll = Join-Path $root '网页后端\src\Logistics.Api\bin\Release\net10.0\Logistics.Api.dll'
            $queueDll = Join-Path $root '网页后端\src\Logistics.QueueBroker\bin\Release\net10.0\Logistics.QueueBroker.dll'
            $botDll = Join-Path $root '网页后端\src\Logistics.BotSimulator\bin\Release\net10.0\Logistics.BotSimulator.dll'
            $requiredDlls = @($apiDll, $queueDll)
            if (-not $NoBot) { $requiredDlls += $botDll }
            foreach ($dll in $requiredDlls) {
                if (-not [IO.File]::Exists($dll)) { throw "缺少构建产物：$dll" }
            }

            Write-Host '[2/5] 启动并等待持久化消息队列 ...' -ForegroundColor Cyan
            $queue = Start-DemoService 'queue-broker' $queueDll @{
                QUEUE_PORT = [string]$queuePort
                QUEUE_DB_PATH = (Join-Path $runtime 'queue.db')
                QUEUE_SCHEMA_PATH = (Join-Path $root '网页后端\db\queue-schema.sql')
                QUEUE_INTERNAL_TOKEN = 'dev-queue-token'
                DOTNET_CLI_TELEMETRY_OPTOUT = '1'
            }
            Wait-DemoService $queue "$queueUrl/health" $queuePort

            Write-Host '[3/5] 启动 Web API ...' -ForegroundColor Cyan
            $api = Start-DemoService 'logistics-api' $apiDll @{
                APP_PORT = [string]$apiPort
                APP_SCHEMA_PATH = (Join-Path $root '网页后端\db\schema.sql')
                APP_DB_PATH = (Join-Path $runtime 'app.db')
                QUEUE_URL = $queueUrl
                QUEUE_INTERNAL_TOKEN = 'dev-queue-token'
                ADMIN_USERNAME = 'admin'
                ADMIN_PASSWORD = 'Admin@123456'
                GAME_SERVER_KEY = 'demo-game-key-2026'
                BOT_TOKEN = 'demo-bot-token-2026'
                DOTNET_CLI_TELEMETRY_OPTOUT = '1'
            }
            Write-Host '[4/5] 等待 API 健康检查 ...' -ForegroundColor Cyan
            Wait-DemoService $api "$apiUrl/api/health" $apiPort

            if (-not $NoBot) {
                Write-Host '[5/5] 启动 Bot 模拟器 ...' -ForegroundColor Cyan
                $bot = Start-DemoService 'bot-simulator' $botDll @{
                    BOT_BASE_URL = $apiUrl
                    BOT_TOKEN = 'demo-bot-token-2026'
                    DOTNET_CLI_TELEMETRY_OPTOUT = '1'
                } '--delay-ms 3500'
                if ($bot.Process.WaitForExit(300)) { throw "Bot 提前退出，请查看 $($bot.ErrorLog)。" }
            }
        } catch {
            Clear-ThisDemoRun
            throw
        }
    }

    Write-Host "演示已启动。申请人页面 $apiUrl/，管理后台 $apiUrl/admin" -ForegroundColor Green
    Write-Host "日志目录 $logDir。按 Ctrl+C 或执行 .\停止系统.ps1 可停止演示。"
    if (-not $NoBrowser) { Start-Process "$apiUrl/" | Out-Null }

    while ($true) {
        Start-Sleep -Seconds 1
        $exited = $services | Where-Object { $_.Process.HasExited } | Select-Object -First 1
        if ($null -eq $exited) { continue }
        Invoke-WithDemoProcessLock $pidFile {
            if (Read-DemoProcesses $pidFile | Where-Object { $_.runId -eq $runId }) {
                throw "$($exited.Entry.name) 意外退出，请查看 $($exited.ErrorLog)。"
            }
        }
        break
    }
} finally {
    try {
        if ($services.Count -gt 0) { Invoke-WithDemoProcessLock $pidFile { Clear-ThisDemoRun } }
    } finally {
        foreach ($service in $services) { $service.Process.Dispose() }
    }
}
