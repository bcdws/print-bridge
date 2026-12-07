using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using TdPrint.Core.Config;

namespace TdPrint.App;

/// <summary>
/// 主窗口只有一个 WebView2：
/// <list type="bullet">
/// <item>正式运行加载随包的 wwwroot（虚拟主机 https://tdprint.local/）。</item>
/// <item>开发时设环境变量 TDPRINT_DEV_URL=http://localhost:1420，加载 Vite 开发服务器（热更新）。</item>
/// </list>
/// 关闭窗口只隐藏到托盘，退出走托盘菜单。
/// </summary>
public partial class MainWindow : Window
{
    private const string VirtualHost = "tdprint.local";

    private WebBridge? _bridge;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await InitializeWebViewAsync();
    }

    private async Task InitializeWebViewAsync()
    {
        var app = App.Current;
        try
        {
            var userData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                ConfigStore.AppDirName, "webview");
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: userData);
            await WebView.EnsureCoreWebView2Async(environment);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show("缺少 Microsoft Edge WebView2 运行时，请安装后重试。", "TdPrint", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var core = WebView.CoreWebView2;
        core.Settings.AreDevToolsEnabled = AppInfo.IsDebugBuild;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = AppInfo.IsDebugBuild;

        var devUrl = Environment.GetEnvironmentVariable("TDPRINT_DEV_URL");
        string startUrl;
        if (!string.IsNullOrWhiteSpace(devUrl))
        {
            startUrl = devUrl;
        }
        else
        {
            var root = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            core.SetVirtualHostNameToFolderMapping(VirtualHost, root, CoreWebView2HostResourceAccessKind.DenyCors);
            startUrl = $"https://{VirtualHost}/index.html";
        }

        _bridge = new WebBridge(core, new Uri(startUrl).GetLeftPart(UriPartial.Authority), app, this);
        app.Logger.LogInformation("Loading UI from {Url}", startUrl);
        core.Navigate(startUrl);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!App.Current.IsExiting)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }
}
