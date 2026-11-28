<#
.SYNOPSIS
停止由“启动系统.ps1”启动的演示进程。
#>
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '演示进程管理.ps1')
$pidFile = Join-Path $PSScriptRoot '网页后端\data\runtime\run\pids.json'

Invoke-WithDemoProcessLock $pidFile {
    $entries = @(Read-DemoProcesses $pidFile)
    if ($entries.Count -eq 0) {
        Write-Host '没有找到运行记录，演示服务可能未启动。'
        return
    }

    $remaining = @(Stop-RecordedDemoProcesses $entries)
    Write-DemoProcesses $pidFile $remaining
    if ($remaining.Count -gt 0) {
        throw "仍有 $($remaining.Count) 条进程记录需要处理，记录已保留在 $pidFile。"
    }
    Write-Host '演示服务已停止。'
}
