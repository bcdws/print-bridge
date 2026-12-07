using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using TdPrint.Core;
using TdPrint.Core.Commands;
using TdPrint.Core.Config;

namespace TdPrint.App;

/// <summary>
/// 界面与后端的通道，替代 Tauri 的 invoke。
/// 前端 <c>web/src/shims/tauri-core.ts</c> 发 <c>{ id, cmd, args }</c>，这里回 <c>{ id, ok, data }</c>
/// 或 <c>{ id, ok: false, error: { kind, message } }</c>（与旧版 CommandError 一致）。
/// 只接受来自本程序界面（start origin）的消息；管理功能不经过网络端口暴露。
/// </summary>
internal sealed class WebBridge
{
    private readonly CoreWebView2 _core;
    private readonly string _allowedOrigin;
    private readonly App _app;
    private readonly Window _window;
    private readonly CommandRouter _commands;

    public WebBridge(CoreWebView2 core, string allowedOrigin, App app, Window window)
    {
        _core = core;
        _allowedOrigin = allowedOrigin;
        _app = app;
        _window = window;
        _commands = app.Runtime.Commands;
        RegisterShellCommands();
        core.WebMessageReceived += OnWebMessageReceived;
        app.Runtime.Notification += OnNotification;
    }

    /// <summary>需要窗口或系统外壳的命令（对话框、打开链接、重启、版本号、开机自启、窗口贴合内容）。</summary>
    private void RegisterShellCommands()
    {
        var runtime = _app.Runtime;
        _commands.Register("app_version", _ => AppInfo.Version);
        _commands.Register("is_debug_build", _ => AppInfo.IsDebugBuild);
        _commands.Register("open_url", args =>
        {
            var url = args.GetString("url");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            {
                throw new CommandException(CommandErrorKind.InvalidInput, "only http(s) urls can be opened");
            }
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return null;
        });
        _commands.Register("relaunch", async (_, _) =>
        {
            await _app.RelaunchAsync();
            return null;
        });
        _commands.Register("window_fit_content", args =>
        {
            if (_window is MainWindow main)
            {
                var root = args.Root;
                main.FitContentHeight(root.ValueKind == JsonValueKind.Object && root.TryGetProperty("height", out var height) && height.TryGetDouble(out var value) ? value : 0);
            }
            return null;
        });
        _commands.Register("dialog_open", args => ShowFileDialog(new OpenFileDialog(), args));
        _commands.Register("dialog_save", args => ShowFileDialog(new SaveFileDialog(), args));
        // 保存配置后同步开机自启（旧版由 Tauri autostart 插件处理）。
        _commands.Register("save_config", args =>
        {
            var saved = runtime.Config.Save(args.Get<AgentConfig>("config"));
            Autostart.Apply(saved.App.Autostart);
            return saved;
        });
    }

    private string? ShowFileDialog(FileDialog dialog, CommandArgs args)
    {
        var options = args.Root.TryGetProperty("options", out var value) ? value : default;
        if (options.ValueKind == JsonValueKind.Object)
        {
            if (options.TryGetProperty("defaultPath", out var defaultPath) && defaultPath.ValueKind == JsonValueKind.String)
            {
                dialog.FileName = defaultPath.GetString();
            }
            if (options.TryGetProperty("filters", out var filters) && filters.ValueKind == JsonValueKind.Array)
            {
                dialog.Filter = string.Join("|", filters.EnumerateArray().Select(filter =>
                {
                    var name = filter.GetProperty("name").GetString();
                    var patterns = string.Join(";", filter.GetProperty("extensions").EnumerateArray().Select(ext => "*." + ext.GetString()));
                    return $"{name} ({patterns})|{patterns}";
                }));
            }
        }
        return dialog.ShowDialog(_window) == true ? dialog.FileName : null;
    }

    /// <summary>后端事件推给界面：<c>{ event, payload }</c>（前端 listenBridgeEvent 订阅）。</summary>
    private void OnNotification(string name, object payload)
    {
        var message = new JsonObject
        {
            ["event"] = name,
            ["payload"] = JsonSerializer.SerializeToNode(payload, TdJson.Options),
        }.ToJsonString();
        _window.Dispatcher.BeginInvoke(() => _core.PostWebMessageAsJson(message));
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(_allowedOrigin, StringComparison.OrdinalIgnoreCase))
        {
            _app.Logger.LogWarning("Ignored web message from {Source}", e.Source);
            return;
        }

        JsonElement request;
        try
        {
            request = JsonDocument.Parse(e.WebMessageAsJson).RootElement;
        }
        catch (JsonException)
        {
            return;
        }
        if (!request.TryGetProperty("id", out var id) || !request.TryGetProperty("cmd", out var cmd))
        {
            return;
        }
        var args = request.TryGetProperty("args", out var value) ? value : default;

        var reply = new JsonObject { ["id"] = JsonNode.Parse(id.GetRawText()) };
        try
        {
            var result = await _commands.InvokeAsync(cmd.GetString() ?? "", args);
            reply["ok"] = true;
            reply["data"] = JsonSerializer.SerializeToNode(result, TdJson.Options);
        }
        catch (Exception error)
        {
            var (kind, message) = error is CommandException command ? (command.KindName, command.Message) : ("runtime", error.Message);
            // 每个失败都记日志：预期内的错误（CommandException）只记原因，意外异常带堆栈。
            if (error is CommandException)
            {
                _app.Logger.LogWarning("Command {Command} failed: {Kind} {Message}", cmd.GetString(), kind, message);
            }
            else
            {
                _app.Logger.LogError(error, "Command {Command} failed", cmd.GetString());
            }
            reply["ok"] = false;
            reply["error"] = new JsonObject { ["kind"] = kind, ["message"] = message };
        }
        _core.PostWebMessageAsJson(reply.ToJsonString());
    }
}
