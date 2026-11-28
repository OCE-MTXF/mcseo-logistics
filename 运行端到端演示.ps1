<#
.SYNOPSIS
运行 4 个端到端业务场景：普通配送、变更、终止回收挂账、失败回滚。
#>
param([switch]$SkipBuild)
$ErrorActionPreference = "Stop"
$Root = $PSScriptRoot
if (-not $SkipBuild) {
    dotnet build (Join-Path $Root "LogisticsSystem.slnx") -c Release --nologo | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "构建失败。" }
}
dotnet run --project (Join-Path $Root "网页后端\tests\Logistics.E2E\Logistics.E2E.csproj") -c Release --no-build
if ($LASTEXITCODE -ne 0) { throw "端到端演示失败。" }
Write-Host "`n端到端演示全部通过。" -ForegroundColor Green
