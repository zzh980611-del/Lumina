using System.IO;
using System.Text.Json;
using LuminaEmby.Models;

namespace LuminaEmby.Services;

public static class ConfigService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static string ConfigPath
    {
        get
        {
            string appDir = AppDomain.CurrentDomain.BaseDirectory;
            if (File.Exists(Path.Combine(appDir, "portable.flag")))
            {
                string portableData = Path.Combine(appDir, "data");
                Directory.CreateDirectory(portableData);
                return Path.Combine(portableData, "lumina-config.json");
            }
            string roaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LuminaEmby");
            Directory.CreateDirectory(roaming);
            return Path.Combine(roaming, "lumina-config.json");
        }
    }

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                string raw = File.ReadAllText(ConfigPath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(raw, JsonOpts);
                if (cfg != null)
                {
                    cfg.Servers ??= new();
                    cfg.Playback ??= new();
                    cfg.Subtitles ??= new();
                    cfg.RecentLocal ??= new();
                    return cfg;
                }
            }
        }
        catch { }
        return new AppConfig();
    }

    public static void Save(AppConfig cfg)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(cfg, JsonOpts));
        }
        catch { }
    }
}
