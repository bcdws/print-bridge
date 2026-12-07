using System.Text.Json;
using TdPrint.Core;
using TdPrint.Core.Commands;
using TdPrint.Core.Config;

namespace TdPrint.Core.Tests;

public class ConfigTests
{
    /// <summary>旧版 Tauri 写下的 config.json（字段 snake_case）。</summary>
    private const string LegacyConfig = """
        {
          "service": { "host": "0.0.0.0", "port": 17890 },
          "security": { "allowed_origins": ["https://erp.example.com"], "allowed_ips": ["192.168.1.0/24", "127.0.0.1"] },
          "printing": { "default_printer": "LABEL", "default_paper": { "width_mm": 76.0, "height_mm": 130.0 }, "default_copies": 1 },
          "limits": { "max_file_size_mb": 20, "max_batch_jobs": 20, "max_copies": 100, "download_timeout_seconds": 30 },
          "app": { "autostart": true, "language": "zh-CN" },
          "remote": { "enabled": false, "endpoint_url": null, "bearer_token": null, "device_id": null, "device_name": null,
                      "poll_interval_seconds": 10, "max_report_retries": 10, "history_retention_days": 3 }
        }
        """;

    [Fact]
    public void ReadsLegacyConfigAndNormalizes()
    {
        var path = WriteTemp(LegacyConfig);
        var config = ConfigStore.Load(path);

        Assert.Equal("127.0.0.1", config.Service.Host);
        Assert.Equal(["127.0.0.1", "192.168.1.0/24"], config.Security.AllowedIps);
        Assert.Equal("LABEL", config.Printing.DefaultPrinter);
        Assert.Equal(new EffectivePaper(76, 130), config.Printing.DefaultPaper);
        Assert.True(config.App.Autostart);
    }

    [Fact]
    public void ConfigWithoutRemoteSectionUsesDefaults()
    {
        var withoutRemote = JsonSerializer.Deserialize<JsonElement>(LegacyConfig);
        var json = JsonSerializer.Serialize(withoutRemote.EnumerateObject()
            .Where(property => property.Name != "remote")
            .ToDictionary(property => property.Name, property => property.Value));
        var config = ConfigStore.Load(WriteTemp(json));
        Assert.Equal(10, config.Remote.PollIntervalSeconds);
    }

    [Fact]
    public void SaveWritesSnakeCaseAndRoundTrips()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tdprint-test-{Guid.NewGuid():N}", "config.json");
        var store = new ConfigStore(path);
        var config = store.Current;
        config.Printing.DefaultPaper = new EffectivePaper(100, 150);
        store.Save(config);

        var text = File.ReadAllText(path);
        Assert.Contains("\"default_paper\"", text);
        Assert.Contains("\"width_mm\": 100", text);
        Assert.Equal(new EffectivePaper(100, 150), new ConfigStore(path).Current.Printing.DefaultPaper);
    }

    [Theory]
    [InlineData(80)]
    [InlineData(70000)]
    public void SaveRejectsPortsOutOfRange(int port)
    {
        var store = new ConfigStore(Path.Combine(Path.GetTempPath(), $"tdprint-test-{Guid.NewGuid():N}", "config.json"));
        var config = store.Current;
        config.Service.Port = port;
        var error = Assert.Throws<CommandException>(() => store.Save(config));
        Assert.Equal(CommandErrorKind.InvalidInput, error.Kind);
    }

    [Fact]
    public void CurrentReturnsACopy()
    {
        var store = new ConfigStore(Path.Combine(Path.GetTempPath(), $"tdprint-test-{Guid.NewGuid():N}", "config.json"));
        store.Current.Printing.DefaultPrinter = "changed";
        Assert.Null(store.Current.Printing.DefaultPrinter);
    }

    private static string WriteTemp(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"tdprint-test-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, content);
        return path;
    }
}
