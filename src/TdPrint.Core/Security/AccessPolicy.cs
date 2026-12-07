using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using TdPrint.Core.Config;

namespace TdPrint.Core.Security;

/// <summary>
/// WebSocket 访问控制，规则与旧版一致（server.rs、ip_whitelist.rs、tdprint_auth.rs）：
/// <list type="bullet">
/// <item>IP：回环地址始终放行，其余按 IP 白名单（单个 IP 或 CIDR）。</item>
/// <item>Origin：精确匹配配置白名单或内置白名单；没有 Origin 的请求拒绝。</item>
/// <item>固定令牌（构建时注入）：令牌正确时跳过 IP 白名单；Origin 为空或指向本机时也跳过 Origin 白名单。</item>
/// </list>
/// </summary>
public static class AccessPolicyRules
{
    public const string TokenQueryParam = "token";

    /// <summary>内置网站白名单，始终放行（前端 web/src/tdprint.ts 的 TDPRINT_BUILTIN_ORIGINS 同步维护）。</summary>
    public static readonly IReadOnlyList<string> BuiltinOrigins =
    [
        "https://oms.tongdacdsc.com",
        "https://pt.kuasuda.com",
    ];

    /// <summary>构建时注入的固定令牌；未注入时令牌认证关闭。</summary>
    public static string? BuiltinToken { get; } = ReadBuiltinToken();

    public static bool IsClientIpAllowed(IPAddress client, IEnumerable<string> entries)
    {
        if (client.IsIPv4MappedToIPv6)
        {
            client = client.MapToIPv4();
        }
        if (IPAddress.IsLoopback(client))
        {
            return true;
        }
        foreach (var entry in entries.Select(entry => entry.Trim()))
        {
            if (IPAddress.TryParse(entry, out var ip) && ip.Equals(client))
            {
                return true;
            }
            if (entry.Contains('/') && IPNetwork.TryParse(entry, out var network) && network.Contains(client))
            {
                return true;
            }
        }
        return false;
    }

    public static bool IsOriginAllowed(string? origin, AgentConfig config) =>
        origin is not null && (BuiltinOrigins.Contains(origin) || config.Security.AllowedOrigins.Contains(origin));

    /// <summary>Origin 为空或指向 localhost / 回环地址（含 PDA 内嵌页面常见的 capacitor://localhost）。</summary>
    public static bool IsLocalOrigin(string? origin)
    {
        if (origin is null)
        {
            return true;
        }
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "capacitor"))
        {
            return false;
        }
        return uri.HostNameType == UriHostNameType.Dns
            ? string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            : IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip);
    }

    /// <summary>请求携带的令牌（查询参数 token 或 Authorization: Bearer）是否正确。</summary>
    public static bool IsTokenValid(IEnumerable<string?> providedTokens, string? expected = null)
    {
        expected ??= BuiltinToken;
        if (string.IsNullOrEmpty(expected))
        {
            return false;
        }
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        return providedTokens.Any(token => token is not null
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token.Trim()), expectedBytes));
    }

    /// <summary>白名单 Origin 必须是规范的 scheme://host[:port]，不带路径和结尾斜杠。</summary>
    public static bool IsValidOrigin(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return false;
        }
        return string.Equals(uri.GetLeftPart(UriPartial.Authority), value, StringComparison.Ordinal);
    }

    /// <summary>返回错误信息；合法时返回 null。禁止 0.0.0.0、::、/0 这类任意地址。</summary>
    public static string? ValidateIpEntry(string entry)
    {
        entry = entry.Trim();
        if (entry.Length == 0)
        {
            return "IP 白名单不能为空";
        }
        if (entry is "0.0.0.0" or "::" or "0.0.0.0/0" or "::/0")
        {
            return "不能使用任意地址作为 IP 白名单项";
        }
        if (entry.Contains('/'))
        {
            if (!IPNetwork.TryParse(entry, out var network))
            {
                return $"IP 或网段无效: {entry}";
            }
            return network.PrefixLength == 0 ? "不能使用任意地址作为 IP 白名单项" : null;
        }
        return IPAddress.TryParse(entry, out _) ? null : $"IP 或网段无效: {entry}";
    }

    private static string? ReadBuiltinToken()
    {
        var value = typeof(AccessPolicyRules).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "TdPrintAuthToken")?.Value?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
