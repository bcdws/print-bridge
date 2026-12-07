using System.Windows;
using Microsoft.Extensions.Logging;
using Forms = System.Windows.Forms;

namespace TdPrint.App;

/// <summary>托盘图标：双击打开主窗口，菜单有打开、测试打印、退出。</summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;

    public TrayIcon(App app)
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开 TdPrint", null, (_, _) => app.ShowMainWindow());
        menu.Items.Add("测试打印", null, async (_, _) =>
        {
            try
            {
                await app.Runtime.Printing.PrintCalibrationPageAsync(app.Runtime.Config.Current);
                ShowBalloon("测试打印已提交", Forms.ToolTipIcon.Info);
            }
            catch (Exception error)
            {
                app.Logger.LogError(error, "Tray test print failed");
                ShowBalloon("测试打印失败：" + error.Message, Forms.ToolTipIcon.Error);
            }
        });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => app.ExitApplication());

        var iconStream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/tdprint.ico"))!.Stream;
        _icon = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(iconStream),
            Text = "TdPrint",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => app.ShowMainWindow();
    }

    private void ShowBalloon(string text, Forms.ToolTipIcon icon) => _icon.ShowBalloonTip(3000, "TdPrint", text, icon);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
