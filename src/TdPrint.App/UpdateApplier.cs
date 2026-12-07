using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Extensions.Logging;
using TdPrint.Core;

namespace TdPrint.App;

/// <summary>
/// 替换安装目录的文件：程序运行时自己的文件被占用，所以写一个 PowerShell 脚本，
/// 等 TdPrint 退出后用 robocopy 把暂存目录复制到安装目录，再启动 TdPrint。
/// 复制失败也会启动（旧版本或部分更新），原因写在 %LOCALAPPDATA%\com.td.printbridge\updates\update.log。
/// </summary>
internal static class UpdateApplier
{
    private const string Script = """
        param([int]$ProcessId, [string]$Source, [string]$Target, [string]$Log)
        function Write-Log([string]$Text) {
            Add-Content -LiteralPath $Log -Encoding UTF8 -Value ("{0:yyyy-MM-dd HH:mm:ss} {1}" -f (Get-Date), $Text)
        }
        try {
            Wait-Process -Id $ProcessId -Timeout 60 -ErrorAction SilentlyContinue
            Write-Log "开始更新：$Source -> $Target"
            # /E 含子目录，/R /W 文件被占用时重试；退出码小于 8 表示成功。
            robocopy $Source $Target /E /R:10 /W:2 /NP /NFL /NDL | Out-Null
            if ($LASTEXITCODE -lt 8) {
                Write-Log "更新完成（robocopy $LASTEXITCODE）"
            } else {
                Write-Log "更新失败（robocopy $LASTEXITCODE）：可能安装目录没有写入权限或文件被占用，请重新安装 TdPrint"
            }
        } catch {
            Write-Log "更新出错：$($_.Exception.Message)"
        }
        Start-Process -FilePath (Join-Path $Target 'TdPrint.exe')
        """;

    public static void Start(string stagedDirectory, AgentEnvironment environment, ILogger logger)
    {
        var updatesDirectory = Path.Combine(environment.DataDirectory, "updates");
        var scriptPath = Path.Combine(updatesDirectory, "apply-update.ps1");
        var logPath = Path.Combine(updatesDirectory, "update.log");
        try
        {
            // Windows PowerShell 5.1 按 BOM 识别 UTF-8，脚本里有中文。
            File.WriteAllText(scriptPath, Script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            var start = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            foreach (var argument in new[]
            {
                "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden",
                "-File", scriptPath,
                "-ProcessId", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "-Source", stagedDirectory,
                "-Target", environment.InstallDirectory,
                "-Log", logPath,
            })
            {
                start.ArgumentList.Add(argument);
            }
            Process.Start(start);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            logger.LogError(error, "Failed to start update script");
            throw new InvalidOperationException($"启动更新失败：{error.Message}。可以重新下载 TdPrint 安装", error);
        }
    }
}
