<#
.SYNOPSIS
  构建 TdPrint 发布包：publish\TdPrint-{版本}-win-x64.zip 和同内容的 publish\TdPrint-win-x64.zip（解压后是 TdPrint 文件夹）。

.DESCRIPTION
  程序内「检查更新」读 bcdws/print-bridge 的 latest release，下载其中的 TdPrint-{版本}-win-x64.zip
  （src/TdPrint.Core/Updates/GitHubUpdater.cs）；不带版本号的 TdPrint-win-x64.zip 给 ERP 做固定下载链接
  https://github.com/bcdws/print-bridge/releases/latest/download/TdPrint-win-x64.zip。

  发版不在本机做：改 Directory.Build.props 的 Version，提交到 dotnet 分支，推送 tag tdprint-v{版本}，
  由 .github/workflows/release.yml 构建并创建 release（令牌从仓库 Secret 注入）。

.PARAMETER RequireTokens
  缺少 TDPRINT_AUTH_TOKEN 或 TDPRINT_LOG_UPLOAD_TOKEN 时直接失败（CI 发版用）。不加时只警告，适合本机测试。
#>
param([switch]$RequireTokens)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw '读不到 Directory.Build.props 里的 Version' }

$missing = @('TDPRINT_AUTH_TOKEN', 'TDPRINT_LOG_UPLOAD_TOKEN') | Where-Object { -not [Environment]::GetEnvironmentVariable($_) }
if ($missing) {
    if ($RequireTokens) { throw "发布版本必须设置环境变量：$($missing -join '、')" }
    Write-Warning "没有设置 $($missing -join '、')：本机测试可以，但这个包里对应功能不可用（固定令牌校验 / 上传日志）"
}

pnpm --dir web build
if ($LASTEXITCODE -ne 0) { throw '界面构建失败' }

$output = Join-Path $root 'publish\TdPrint'
if (Test-Path $output) { Remove-Item $output -Recurse -Force }
dotnet publish src\TdPrint.App -c Release -o $output
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish 失败' }

$zip = Join-Path $root "publish\TdPrint-$version-win-x64.zip"
$stable = Join-Path $root 'publish\TdPrint-win-x64.zip'
Remove-Item $zip, $stable -Force -ErrorAction SilentlyContinue
Compress-Archive -Path $output -DestinationPath $zip
Copy-Item $zip $stable
Write-Host "已生成 $zip"
