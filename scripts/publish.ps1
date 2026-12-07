<#
.SYNOPSIS
  构建 TdPrint 发布包：安装器（Velopack）和便携版 zip。

.DESCRIPTION
  输出：
    publish\installer\                  Velopack 安装器 TdPrintApp-win-Setup.exe、更新包 nupkg、releases.win.json
    publish\TdPrint-{版本}-win-x64.zip  便携版（解压后是 TdPrint 文件夹），便携版「检查更新」下载它
    publish\TdPrint-win-x64.zip         同上，不带版本号，作固定下载链接

  安装版装在 %LOCALAPPDATA%\TdPrintApp，普通用户权限就能安装和更新（src/TdPrint.App/VelopackUpdater.cs）；
  便携版的更新见 src/TdPrint.Core/Updates/GitHubUpdater.cs。

  发版不在本机做：改 Directory.Build.props 的 Version，写 docs/releases/{版本}.md，提交到 dotnet 分支，
  推送 tag tdprint-v{版本}，由 .github/workflows/release.yml 构建并创建 release（令牌从仓库 Secret 注入）。

.PARAMETER RequireTokens
  缺少 TDPRINT_AUTH_TOKEN 或 TDPRINT_LOG_UPLOAD_TOKEN 时直接失败（CI 发版用）。不加时只警告，适合本机测试。

.PARAMETER DeltaFromGitHub
  先下载 GitHub 上最新的安装版更新包，用来生成增量包（CI 发版用；还没有安装版 release 时只生成完整包）。
#>
param([switch]$RequireTokens, [switch]$DeltaFromGitHub)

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

# 便携版
$zip = Join-Path $root "publish\TdPrint-$version-win-x64.zip"
$stable = Join-Path $root 'publish\TdPrint-win-x64.zip'
Remove-Item $zip, $stable -Force -ErrorAction SilentlyContinue
Compress-Archive -Path $output -DestinationPath $zip
Copy-Item $zip $stable
Write-Host "已生成便携版 $zip"

# 安装器：Velopack（vpk 版本固定在 dotnet-tools.json，与 Velopack NuGet 包一致）。
$installer = Join-Path $root 'publish\installer'
if (Test-Path $installer) { Remove-Item $installer -Recurse -Force }
dotnet tool restore | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'dotnet tool restore 失败' }
if ($DeltaFromGitHub) {
    dotnet vpk download github --repoUrl https://github.com/bcdws/print-bridge -o $installer
    if ($LASTEXITCODE -ne 0) { Write-Warning '没有下载到上一个安装版，这次只生成完整包' }
}
$packArgs = @(
    'vpk', 'pack',
    '--packId', 'TdPrintApp',
    '--packVersion', $version,
    '--packDir', $output,
    '--mainExe', 'TdPrint.exe',
    '--packTitle', 'TdPrint',
    '--packAuthors', 'TdPrint',
    '--icon', (Join-Path $root 'src\TdPrint.App\Assets\tdprint.ico'),
    '--outputDir', $installer
)
$notes = Join-Path $root "docs\releases\$version.md"
if (Test-Path $notes) { $packArgs += @('--releaseNotes', $notes) }
dotnet @packArgs
if ($LASTEXITCODE -ne 0) { throw 'vpk pack 失败' }
Write-Host "已生成安装器 $installer\TdPrintApp-win-Setup.exe"
