<#
.SYNOPSIS
将已打包的 Linux Demo 上传到云服务器并安装（含 fail2ban）。
用法：powershell -ExecutionPolicy Bypass -File .\部署到服务器.ps1
#>
param(
    [string]$ServerHost = "your-server.example.com",
    [string]$User = "root",
    [int]$Port = 22,
    [string]$AdminPassword = "Admin@123456"
)
$ErrorActionPreference = "Stop"
$Root = $PSScriptRoot
$Archive = Join-Path $Root "artifacts\mc-logistics-linux.tar.gz"
if (-not (Test-Path $Archive)) {
    throw "未找到 $Archive。请先在 Linux 构建环境执行 网页后端/deploy/linux/publish.sh，或使用已生成的 artifacts。"
}
$inputHost = Read-Host "云服务器地址 (当前 $ServerHost)"
if ($inputHost) { $ServerHost = $inputHost }
$inputPort = Read-Host "SSH 端口 (当前 $Port)"
if ($inputPort) { $Port = [int]$inputPort }
$inputUser = Read-Host "SSH 用户 (当前 $User)"
if ($inputUser) { $User = $inputUser }
$secure = Read-Host "SSH 密码" -AsSecureString
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
try { $plainPassword = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
if (-not $plainPassword) { throw "密码不能为空。" }

$python = Join-Path $env:DSH_HOME "dsh-runtimes\dsh-primary-runtime\dependencies\python\python.exe"
if (-not (Test-Path $python)) {
    $cmd = Get-Command python -ErrorAction SilentlyContinue
    if (-not $cmd) { throw "未找到 Python。请安装 Python 或直接使用 ssh/scp 手工部署。" }
    $python = $cmd.Source
}
& $python (Join-Path $Root "网页后端\deploy\linux\deploy_remote.py") `
    --host $ServerHost --port $Port --user $User --password $plainPassword `
    --archive $Archive --admin-password $AdminPassword
if ($LASTEXITCODE -ne 0) { throw "远程部署失败。" }
Write-Host "部署完成：http://$ServerHost/  管理员 admin / $AdminPassword" -ForegroundColor Green
