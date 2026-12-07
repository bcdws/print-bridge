<#
.SYNOPSIS
  构建 TdPrint 发布包 publish\TdPrint-{版本}-win-x64.zip（解压后是 TdPrint 文件夹），可选发布到 GitHub Releases。

.DESCRIPTION
  程序内「检查更新」读 bcdws/print-bridge 的 latest release，下载其中的 TdPrint-{版本}-win-x64.zip
  （见 src/TdPrint.Core/Updates/GitHubUpdater.cs）。发新版本的步骤：
    1. 改 Directory.Build.props 的 Version；
    2. 设置环境变量 TDPRINT_AUTH_TOKEN（固定访问令牌）和 TDPRINT_LOG_UPLOAD_TOKEN（日志仓库令牌）；
    3. .\scripts\publish.ps1 -Release

  注意：ERP 的「下载打印插件」链接是 releases/latest/download/TdPrint_x64-setup.exe，
  新 release 里没有这个文件时该链接会失效，发版前确认 ERP 已改链接或补上安装包。

.PARAMETER Release
  构建后用 gh 创建 release v{版本} 并上传压缩包。缺少任一令牌时拒绝发布。
#>
param([switch]$Release)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = ($props.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw '读不到 Directory.Build.props 里的 Version' }

$missing = @('TDPRINT_AUTH_TOKEN', 'TDPRINT_LOG_UPLOAD_TOKEN') | Where-Object { -not [Environment]::GetEnvironmentVariable($_) }
if ($missing) {
    if ($Release) { throw "发布版本必须设置环境变量：$($missing -join '、')" }
    Write-Warning "没有设置 $($missing -join '、')：本地测试可以，但对应功能（令牌校验 / 上传日志）在这个包里不可用"
}

pnpm --dir web build
if ($LASTEXITCODE -ne 0) { throw '界面构建失败' }

$output = Join-Path $root 'publish\TdPrint'
if (Test-Path $output) { Remove-Item $output -Recurse -Force }
dotnet publish src\TdPrint.App -c Release -o $output
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish 失败' }

$zip = Join-Path $root "publish\TdPrint-$version-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $output -DestinationPath $zip
Write-Host "已生成 $zip"

if ($Release) {
    gh release create "v$version" $zip --repo bcdws/print-bridge --title "TdPrint $version" --generate-notes
    if ($LASTEXITCODE -ne 0) { throw 'gh release create 失败' }
}
