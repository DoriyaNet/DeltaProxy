using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeltaProxy.Core;

public enum ProxyType { Socks5, Http }

public static class AppPaths
{
    private static int _legacyMigrated;

    public static string DataDirectory
    {
        get
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var dir = Path.Combine(appData, "DeltaProxy");
            Directory.CreateDirectory(dir);

            if (Interlocked.Exchange(ref _legacyMigrated, 1) == 0)
                TryMigrateLegacyData(Path.Combine(appData, "HarnessProxy"), dir);

            return dir;
        }
    }

    private static void TryMigrateLegacyData(string legacyDir, string newDir)
    {
        try
        {
            if (!Directory.Exists(legacyDir))
                return;

            var legacyConfig = Path.Combine(legacyDir, "config.json");
            var newConfig = Path.Combine(newDir, "config.json");
            if (File.Exists(legacyConfig) && !File.Exists(newConfig))
                File.Copy(legacyConfig, newConfig);

            var legacyDat = Path.Combine(legacyDir, "dlc.dat");
            var newDat = Path.Combine(newDir, "dlc.dat");
            if (File.Exists(legacyDat) && !File.Exists(newDat))
                File.Copy(legacyDat, newDat);
        }
        catch
        {
            // 迁移旧配置失败不影响默认启动
        }
    }

    public static string ConfigFile => Path.Combine(DataDirectory, "config.json");
    public static string GeoSiteCacheFile => Path.Combine(DataDirectory, "dlc.dat");
}

public sealed class UserGroupConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Glyph { get; set; } = "\uE774";
    public string Color { get; set; } = "#3B82F6";
    public bool DefaultEnabled { get; set; } = true;
    public List<string> Hosts { get; set; } = new();

    public DomainGroupDefinition ToDefinition() =>
        new(Id, Name, Description, Glyph, Color, DefaultEnabled, Hosts);
}

public sealed class UserServiceConfig
{
    public string Id { get; set; } = "";
    public string SourceTag { get; set; } = "";
    public string CategoryId { get; set; } = "community";
    public string Name { get; set; } = "";
    public string Badge { get; set; } = "GeoSite";
    public string Description { get; set; } = "";
    public string Glyph { get; set; } = "\uE8F1";
    public string Color { get; set; } = "#3B82F6";
    public List<UserGroupConfig> Groups { get; set; } = new();

    public DomainServiceDefinition ToDefinition() =>
        new(Id, CategoryId, Name, Badge, Description, Glyph, Color, DefaultExpanded: false,
            Groups.Select(g => g.ToDefinition()).ToList());
}

public sealed class ProxySettings
{
    public ProxyType Type { get; set; } = ProxyType.Socks5;
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 7890;
    public string? Username { get; set; }
    public string? Password { get; set; }

    [JsonIgnore]
    public bool HasCredentials => !string.IsNullOrEmpty(Username);

    public ProxySettings Clone() => (ProxySettings)MemberwiseClone();

    public string Display => $"{(Type == ProxyType.Socks5 ? "SOCKS5" : "HTTP")} {Host}:{Port}";

    /// <summary>用于环境变量的 URL，例如 socks5://user:pass@127.0.0.1:7890</summary>
    public string ToUrl(bool includeCredentials = true)
    {
        var scheme = Type == ProxyType.Socks5 ? "socks5" : "http";
        var auth = includeCredentials && HasCredentials
            ? $"{Uri.EscapeDataString(Username!)}:{Uri.EscapeDataString(Password ?? "")}@"
            : "";
        return $"{scheme}://{auth}{Host}:{Port}";
    }
}

public sealed class AppConfig
{
    public ProxySettings Proxy { get; set; } = new();

    /// <summary>域名分组 Id -> 是否启用</summary>
    public Dictionary<string, bool> Groups { get; set; } = new();

    public bool CustomEnabled { get; set; } = true;
    public List<string> CustomHosts { get; set; } = new();
    public List<UserServiceConfig> UserServices { get; set; } = new();

    public bool AutoStartOnBoot { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool AutoAccelerateOnStart { get; set; }
    public bool StartMinimized { get; set; }
    public bool ShowWindowOnManualLaunch { get; set; } = true;
    public bool EnableHttpPort80 { get; set; } = true;
    public string? AntigravityPath { get; set; }
    public string Theme { get; set; } = "dark";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(AppPaths.ConfigFile))
            {
                var json = File.ReadAllText(AppPaths.ConfigFile);
                return JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? new AppConfig();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"读取配置失败，已使用默认配置：{ex.Message}");
        }
        return new AppConfig();
    }

    public void Save()
    {
        try
        {
            var tmp = AppPaths.ConfigFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(tmp, AppPaths.ConfigFile, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error($"保存配置失败：{ex.Message}");
        }
    }
}
