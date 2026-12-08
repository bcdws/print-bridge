namespace TdPrint.Core.Config;

/// <summary>
/// 本地 Agent 的持久化配置。字段与旧版 Rust <c>crates/core/src/config.rs</c> 和前端 <c>web/src/types.ts</c>
/// 一一对应，旧版写下的 config.json 可以直接读取。
/// </summary>
public sealed class AgentConfig
{
    public const int DefaultPort = 17890;
    public const int MinServicePort = 10000;
    public const string LoopbackIp = "127.0.0.1";

    public ServiceConfig Service { get; set; } = new();
    public SecurityConfig Security { get; set; } = new();
    public PrintingConfig Printing { get; set; } = new();
    public LimitsConfig Limits { get; set; } = new();
    public AppSettings App { get; set; } = new();
    public RemoteConfig Remote { get; set; } = new();

    /// <summary>与旧版 normalized() 一致：host 固定 127.0.0.1，IP 白名单去重并保留回环地址。</summary>
    public AgentConfig Normalized()
    {
        Service.Host = LoopbackIp;
        Security.AllowedOrigins = Security.AllowedOrigins
            .Select(origin => origin.Trim())
            .Where(origin => origin.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var ips = new List<string> { LoopbackIp };
        foreach (var entry in Security.AllowedIps.Select(entry => entry.Trim()))
        {
            if (entry.Length > 0 && !ips.Contains(entry))
            {
                ips.Add(entry);
            }
        }
        Security.AllowedIps = ips;
        return this;
    }
}

public sealed class ServiceConfig
{
    public string Host { get; set; } = AgentConfig.LoopbackIp;
    public int Port { get; set; } = AgentConfig.DefaultPort;
}

public sealed class SecurityConfig
{
    public List<string> AllowedOrigins { get; set; } = [];
    public List<string> AllowedIps { get; set; } = [AgentConfig.LoopbackIp];
}

public sealed class PrintingConfig
{
    public string? DefaultPrinter { get; set; }
    public EffectivePaper? DefaultPaper { get; set; }
    public int DefaultCopies { get; set; } = 1;
}

/// <summary>任务或配置里给出的实际纸张尺寸（毫米）。</summary>
public sealed record EffectivePaper(double WidthMm, double HeightMm)
{
    public bool IsValid => WidthMm > 0 && HeightMm > 0 && double.IsFinite(WidthMm) && double.IsFinite(HeightMm);
}

public sealed class LimitsConfig
{
    public long MaxFileSizeMb { get; set; } = 20;
    public int MaxBatchJobs { get; set; } = 20;
    public int MaxCopies { get; set; } = 100;
    public long DownloadTimeoutSeconds { get; set; } = 30;
}

public sealed class AppSettings
{
    public bool Autostart { get; set; }

    /// <summary>"zh-CN" 或 "en"。</summary>
    public string Language { get; set; } = "zh-CN";
}

/// <summary>旧版的远程任务配置。TdPrint 不做远程任务，只保留字段，读写旧配置时原样保存。</summary>
public sealed class RemoteConfig
{
    public bool Enabled { get; set; }
    public string? EndpointUrl { get; set; }
    public string? BearerToken { get; set; }
    public string? DeviceId { get; set; }
    public string? DeviceName { get; set; }
    public long PollIntervalSeconds { get; set; } = 10;
    public int MaxReportRetries { get; set; } = 10;
    public int HistoryRetentionDays { get; set; } = 3;
}
