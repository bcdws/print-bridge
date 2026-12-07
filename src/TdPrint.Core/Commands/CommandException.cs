namespace TdPrint.Core.Commands;

/// <summary>与旧版 CommandErrorKind 一致的错误分类，序列化为 snake_case。</summary>
public enum CommandErrorKind
{
    InvalidInput,
    NotRunning,
    PermissionDenied,
    Conflict,
    Runtime,
    Unsupported,
}

/// <summary>命令失败。界面收到 <c>{ kind, message }</c>，由 <c>errorText</c> 显示为「兜底文案：message」。</summary>
public sealed class CommandException(CommandErrorKind kind, string message) : Exception(message)
{
    public CommandErrorKind Kind { get; } = kind;

    public string KindName => Kind switch
    {
        CommandErrorKind.InvalidInput => "invalid_input",
        CommandErrorKind.NotRunning => "not_running",
        CommandErrorKind.PermissionDenied => "permission_denied",
        CommandErrorKind.Conflict => "conflict",
        CommandErrorKind.Unsupported => "unsupported",
        _ => "runtime",
    };
}
