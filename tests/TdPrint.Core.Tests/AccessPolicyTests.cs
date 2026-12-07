using System.Net;
using TdPrint.Core.Config;
using TdPrint.Core.Security;

namespace TdPrint.Core.Tests;

public class AccessPolicyTests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("192.168.1.20", true)]
    [InlineData("192.168.2.20", false)]
    [InlineData("10.0.0.5", true)]
    public void ClientIpWhitelist(string ip, bool expected)
    {
        string[] entries = ["127.0.0.1", "192.168.1.0/24", "10.0.0.5"];
        Assert.Equal(expected, AccessPolicyRules.IsClientIpAllowed(IPAddress.Parse(ip), entries));
    }

    [Fact]
    public void Ipv4MappedAddressesMatchIpv4Entries()
    {
        var mapped = IPAddress.Parse("192.168.1.20").MapToIPv6();
        Assert.True(AccessPolicyRules.IsClientIpAllowed(mapped, ["192.168.1.0/24"]));
    }

    [Fact]
    public void OriginsMatchExactlyAndBuiltinsAlwaysAllowed()
    {
        var config = new AgentConfig();
        config.Security.AllowedOrigins.Add("https://erp.example.com");
        Assert.True(AccessPolicyRules.IsOriginAllowed("https://erp.example.com", config));
        Assert.False(AccessPolicyRules.IsOriginAllowed("https://erp.example.com/", config));
        Assert.True(AccessPolicyRules.IsOriginAllowed("https://oms.tongdacdsc.com", config));
        Assert.False(AccessPolicyRules.IsOriginAllowed(null, config));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("http://localhost", true)]
    [InlineData("http://localhost:8080", true)]
    [InlineData("capacitor://localhost", true)]
    [InlineData("http://127.0.0.1:5173", true)]
    [InlineData("http://[::1]:5173", true)]
    [InlineData("https://evil.example.com", false)]
    [InlineData("http://192.168.1.20", false)]
    public void LocalOrigins(string? origin, bool expected) =>
        Assert.Equal(expected, AccessPolicyRules.IsLocalOrigin(origin));

    [Fact]
    public void TokenComparison()
    {
        Assert.True(AccessPolicyRules.IsTokenValid(["wrong", " secret "], "secret"));
        Assert.False(AccessPolicyRules.IsTokenValid(["wrong"], "secret"));
        Assert.False(AccessPolicyRules.IsTokenValid(["anything"], ""));
    }

    [Theory]
    [InlineData("https://erp.example.com", true)]
    [InlineData("http://localhost:8080", true)]
    [InlineData("https://erp.example.com/", false)]
    [InlineData("https://erp.example.com/path", false)]
    [InlineData("ftp://erp.example.com", false)]
    public void OriginValidation(string origin, bool expected) =>
        Assert.Equal(expected, AccessPolicyRules.IsValidOrigin(origin));

    [Theory]
    [InlineData("192.168.1.10", null)]
    [InlineData("192.168.1.0/24", null)]
    [InlineData("0.0.0.0", "不能使用任意地址作为 IP 白名单项")]
    [InlineData("0.0.0.0/0", "不能使用任意地址作为 IP 白名单项")]
    [InlineData("not-an-ip", "IP 或网段无效: not-an-ip")]
    public void IpEntryValidation(string entry, string? expected) =>
        Assert.Equal(expected, AccessPolicyRules.ValidateIpEntry(entry));
}
