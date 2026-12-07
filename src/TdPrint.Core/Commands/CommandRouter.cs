using System.Text.Json;

namespace TdPrint.Core.Commands;

/// <summary>
/// 按命令名分发界面请求。命令名和参数名沿用旧版 Tauri（前端 api.ts 不用改）：
/// 参数是 JS 侧的 camelCase（如 printerName），返回值按 snake_case 序列化。
/// </summary>
public sealed class CommandRouter
{
    private readonly Dictionary<string, Func<CommandArgs, CancellationToken, Task<object?>>> _handlers = new(StringComparer.Ordinal);

    public void Register(string name, Func<CommandArgs, CancellationToken, Task<object?>> handler) => _handlers[name] = handler;

    public void Register(string name, Func<CommandArgs, object?> handler) =>
        _handlers[name] = (args, _) => Task.FromResult(handler(args));

    public IReadOnlyCollection<string> Names => _handlers.Keys;

    public async Task<object?> InvokeAsync(string name, JsonElement args, CancellationToken cancellationToken = default)
    {
        if (!_handlers.TryGetValue(name, out var handler))
        {
            throw new CommandException(CommandErrorKind.Unsupported, $"新版 TdPrint 尚未实现此功能（{name}）");
        }
        return await handler(new CommandArgs(args), cancellationToken);
    }
}

/// <summary>命令参数读取辅助。</summary>
public readonly struct CommandArgs(JsonElement root)
{
    public JsonElement Root => root;

    public T Get<T>(string name)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            throw new CommandException(CommandErrorKind.InvalidInput, $"missing argument: {name}");
        }
        try
        {
            return value.Deserialize<T>(TdJson.Options)
                ?? throw new CommandException(CommandErrorKind.InvalidInput, $"invalid argument: {name}");
        }
        catch (JsonException error)
        {
            throw new CommandException(CommandErrorKind.InvalidInput, $"invalid argument {name}: {error.Message}");
        }
    }

    public string GetString(string name) => Get<string>(name);
}
