using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Interop;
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
/// 窗口高度跟随界面内容（见 web/src/window-fit.ts）；用户手动拖动改过大小后就不再自动调整。
/// </summary>
public partial class MainWindow : Window
{
    private const string VirtualHost = "tdprint.local";

    private const int WmEnterSizeMove = 0x0231;
    private const int WmExitSizeMove = 0x0232;

    private WebBridge? _bridge;
    private Size _sizeBeforeDrag;
    private bool _userResized;
    private bool _fitted;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await InitializeWebViewAsync();
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WndProc);
    }

    /// <summary>把窗口高度调到刚好放下界面内容（CSS 像素，WebView2 缩放为 1 时等于 WPF 的设备无关单位）。</summary>
    public void FitContentHeight(double contentHeight)
    {
        if (_userResized || WindowState != WindowState.Normal || WebView.ActualHeight <= 0 || contentHeight <= 0)
        {
            return;
        }
        var chrome = ActualHeight - WebView.ActualHeight;
        var workArea = SystemParameters.WorkArea;
        var height = Math.Clamp(contentHeight * WebView.ZoomFactor + chrome, MinHeight, workArea.Height);
        if (Math.Abs(height - ActualHeight) >= 1)
        {
            Height = height;
        }
        if (!_fitted)
        {
            // 第一次贴合内容时重新垂直居中（启动时按默认高度居中的）。
            _fitted = true;
            Top = workArea.Top + (workArea.Height - height) / 2;
        }
        else if (Top + height > workArea.Bottom)
        {
            // 变高后底部超出屏幕就往上挪。
            Top = Math.Max(workArea.Top, workArea.Bottom - height);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmEnterSizeMove)
        {
            _sizeBeforeDrag = RenderSize;
        }
        else if (msg == WmExitSizeMove && RenderSize != _sizeBeforeDrag)
        {
            _userResized = true;
        }
        return IntPtr.Zero;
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
