using System.Reflection;

namespace TdPrint.App;

internal static class AppInfo
{
    /// <summary>界面显示的版本号（Directory.Build.props 的 Version）。</summary>
    public static string Version { get; } =
        (Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0")
            .Split('+')[0];

#if DEBUG
    public const bool IsDebugBuild = true;
#else
    public const bool IsDebugBuild = false;
#endif
}
