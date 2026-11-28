# Shared process registry for the Windows demo scripts.
function Invoke-WithDemoProcessLock {
    param([string]$PidFile, [scriptblock]$Action)

    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes([IO.Path]::GetFullPath($PidFile).ToUpperInvariant())
        $key = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '')
    } finally { $sha.Dispose() }

    $mutex = [Threading.Mutex]::new($false, "Local\LogisticsDemo_$key")
    $locked = $false
    try {
        try { $locked = $mutex.WaitOne([TimeSpan]::FromSeconds(30)) }
        catch [Threading.AbandonedMutexException] { $locked = $true }
        if (-not $locked) { throw "另一条启动或停止命令正在运行，请等其完成。" }
        & $Action
    } finally {
        if ($locked) { $mutex.ReleaseMutex() }
        $mutex.Dispose()
    }
}

function Read-DemoProcesses {
    param([string]$PidFile)

    if ([IO.File]::Exists($PidFile)) {
        $raw = [IO.File]::ReadAllText($PidFile)
        if ([string]::IsNullOrWhiteSpace($raw)) { throw "PID 文件为空：$PidFile" }
        $entries = ConvertFrom-Json -InputObject $raw -ErrorAction Stop
        if ($null -eq $entries -and $raw.Trim() -ne '[]') { throw "PID 文件格式无效：$PidFile" }
        $entries
    }
}

function Write-DemoProcesses {
    param([string]$PidFile, [object[]]$Entries)

    if ($Entries.Count -eq 0) {
        if ([IO.File]::Exists($PidFile)) { [IO.File]::Delete($PidFile) }
        return
    }

    $tempFile = "$PidFile.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        $json = ConvertTo-Json -InputObject $Entries -Compress
        [IO.File]::WriteAllText($tempFile, $json, [Text.UTF8Encoding]::new($false))
        if ([IO.File]::Exists($PidFile)) {
            [IO.File]::Replace($tempFile, $PidFile, [NullString]::Value)
        } else {
            [IO.File]::Move($tempFile, $PidFile)
        }
    } finally { [IO.File]::Delete($tempFile) }
}

function Get-OwnedDemoProcess {
    param($Entry)

    $processId = 0
    if (-not [int]::TryParse([string]$Entry.pid, [ref]$processId) -or $processId -le 0) {
        throw 'PID 文件包含无效进程号。'
    }

    try { $process = [Diagnostics.Process]::GetProcessById($processId) }
    catch [ArgumentException] { return }

    $owned = $false
    try {
        # Keep an OS handle so Kill cannot resolve a recycled PID to another process.
        $null = $process.Handle
        if ($process.HasExited) { return }
        if ([string]::IsNullOrWhiteSpace($Entry.startedUtcTicks)) {
            throw "旧 PID 记录缺少可验证的启动时间：$($Entry.name) (PID $processId)。"
        }
        if ([string]$process.StartTime.ToUniversalTime().Ticks -ne [string]$Entry.startedUtcTicks) { return }
        $owned = $true
        $process
    } catch {
        # The process may exit between GetProcessById and acquisition of the OS handle.
        if (Get-Process -Id $processId -ErrorAction SilentlyContinue) { throw }
    } finally {
        if (-not $owned) { $process.Dispose() }
    }
}

function Stop-RecordedDemoProcesses {
    param([object[]]$Entries)

    for ($index = $Entries.Count - 1; $index -ge 0; $index--) {
        $entry = $Entries[$index]
        $process = $null
        try {
            $process = Get-OwnedDemoProcess $entry
            if ($null -eq $process) { continue }
            if (-not $process.HasExited) {
                try { $process.Kill() }
                catch [InvalidOperationException] { if (-not $process.HasExited) { throw } }
            }
            if (-not $process.WaitForExit(5000)) { throw '等待进程退出超时。' }
            Write-Host "已停止 $($entry.name) (PID $($entry.pid))"
        } catch {
            Write-Warning "无法停止 $($entry.name) (PID $($entry.pid))。$($_.Exception.Message)"
            $entry
        } finally {
            if ($null -ne $process) { $process.Dispose() }
        }
    }
}
