using System.Reflection;

namespace TdPrint.App;

internal static class AppInfo
{
    /// <summary>界面显示的版本号（Directory.Build.props 的 Version）。</summary>
    public static string Version { get; } =
        (Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0")
            .Split('+')[0];

    /// <summary>已安装的 WebView2 运行时版本，没装时返回 null。</summary>
    public static string? WebViewVersion()
    {
        try
        {
            return Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException)
        {
            return null;
        }
    }

#if DEBUG
    public const bool IsDebugBuild = true;
#else
    public const bool IsDebugBuild = false;
#endif
}
