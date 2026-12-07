using System.Reflection;

namespace TdPrint.Core;

/// <summary>桌面壳提供的运行环境，供诊断日志和自动更新使用。</summary>
/// <param name="AppVersion">程序版本（Directory.Build.props 的 Version）。</param>
/// <param name="InstallDirectory">TdPrint.exe 所在目录，更新时整体替换。</param>
/// <param name="LogFilePath">当前日志文件 TdPrint.log 的完整路径，归档在同一目录。</param>
/// <param name="DataDirectory">本机数据目录 %LOCALAPPDATA%\com.td.printbridge，更新包下载到这里。</param>
/// <param name="WebViewVersion">WebView2 运行时版本，取不到时为 null。</param>
public sealed record AgentEnvironment(
    string AppVersion,
    string InstallDirectory,
    string LogFilePath,
    string DataDirectory,
    string? WebViewVersion);

/// <summary>构建时注入的密钥（csproj 的 AssemblyMetadata，值来自构建环境变量），源码里永远不写真实值。</summary>
internal static class BuildSecrets
{
    public static string? Read(string key)
    {
        var value = typeof(BuildSecrets).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == key)?.Value?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
