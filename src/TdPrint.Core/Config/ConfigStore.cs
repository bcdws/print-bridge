using System.Text.Json;
using TdPrint.Core.Commands;
using TdPrint.Core.Security;

namespace TdPrint.Core.Config;

/// <summary>读写 config.json。目录沿用旧版 Tauri 的 <c>%APPDATA%\com.td.printbridge</c>，老用户升级后配置不丢。</summary>
public sealed class ConfigStore
{
    public const string AppDirName = "com.td.printbridge";
    public const string FileName = "config.json";

    private readonly object _gate = new();
    private AgentConfig _current;

    public ConfigStore(string path)
    {
        Path = path;
        _current = Load(path);
    }

    public string Path { get; }

    /// <summary>默认配置文件路径；环境变量 PRINT_BRIDGE_CONFIG_PATH 可覆盖（与旧版一致，便于调试）。</summary>
    public static string DefaultPath()
    {
        var overridePath = Environment.GetEnvironmentVariable("PRINT_BRIDGE_CONFIG_PATH");
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return overridePath;
        }
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return System.IO.Path.Combine(appData, AppDirName, FileName);
    }

    /// <summary>返回当前配置的副本，调用方修改不会影响已保存的配置。</summary>
    public AgentConfig Current
    {
        get
        {
            lock (_gate)
            {
                return Clone(_current);
            }
        }
    }

    /// <summary>校验、规范化并原子写入配置，返回保存后的配置。</summary>
    public AgentConfig Save(AgentConfig config)
    {
        var normalized = Clone(config).Normalized();
        Validate(normalized);
        lock (_gate)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var temp = Path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(normalized, TdJson.Indented));
            File.Move(temp, Path, overwrite: true);
            _current = normalized;
            return Clone(normalized);
        }
    }

    public static AgentConfig Load(string path)
    {
        if (!File.Exists(path))
        {
            return new AgentConfig().Normalized();
        }
        var config = JsonSerializer.Deserialize<AgentConfig>(File.ReadAllText(path), TdJson.Options)
            ?? throw new InvalidDataException("config.json is empty");
        return config.Normalized();
    }

    public static void Validate(AgentConfig config)
    {
        if (config.Service.Port is < AgentConfig.MinServicePort or > 65535)
        {
            throw new CommandException(CommandErrorKind.InvalidInput,
                $"port must be between {AgentConfig.MinServicePort} and 65535");
        }
        foreach (var origin in config.Security.AllowedOrigins)
        {
            if (!AccessPolicyRules.IsValidOrigin(origin))
            {
                throw new CommandException(CommandErrorKind.InvalidInput, $"invalid origin: {origin}");
            }
        }
        foreach (var entry in config.Security.AllowedIps)
        {
            var error = AccessPolicyRules.ValidateIpEntry(entry);
            if (error is not null)
            {
                throw new CommandException(CommandErrorKind.InvalidInput, error);
            }
        }
        if (config.Printing.DefaultPaper is { IsValid: false })
        {
            throw new CommandException(CommandErrorKind.InvalidInput, "paper dimensions must be positive");
        }
        if (config.Printing.DefaultCopies < 1)
        {
            throw new CommandException(CommandErrorKind.InvalidInput, "copies must be at least 1");
        }
    }

    private static AgentConfig Clone(AgentConfig config) =>
        JsonSerializer.Deserialize<AgentConfig>(JsonSerializer.Serialize(config, TdJson.Options), TdJson.Options)!;
}
