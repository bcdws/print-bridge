using Velopack;

namespace TdPrint.App;

/// <summary>
/// 程序入口。Velopack 的安装、更新、卸载会带特殊参数启动 TdPrint.exe，
/// 必须在 WPF 启动之前交给 <see cref="VelopackApp"/> 处理（处理完它会直接退出进程）。
/// </summary>
internal static class Program
{
    [STAThread]
    public static void Main()
    {
        VelopackApp.Build()
            // 卸载时去掉开机自启，否则注册表里留下指向已删除程序的启动项。
            .OnBeforeUninstallFastCallback(_ => Autostart.Apply(false))
            .Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
