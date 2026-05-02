using System;
using System.IO;
using System.Text.Json;

namespace VideoHoverPreview.Configuration;

public class AppConfig
{
    public string StoragePath { get; set; } = string.Empty;
    public int ClipIntervalMinutes { get; set; } = 5;
    public int ClipDurationSeconds { get; set; } = 2;
    public int FrameWidth { get; set; } = 480;
    public int SkipStartPercent { get; set; } = 5;
    public int SkipEndPercent { get; set; } = 5;

    public static AppConfig Load(string programDataPath)
    {
        var dir = Path.Combine(programDataPath, "plugins", "configurations");
        var filePath = Path.Combine(dir, "VideoHoverPreview.json");

        if (File.Exists(filePath))
        {
            var json = File.ReadAllText(filePath);
            var cfg = TryDeserialize(json);
            if (cfg != null) return cfg;

            // If that failed, try fixing unescaped backslashes in Windows paths
            json = System.Text.RegularExpressions.Regex.Replace(
                json, @"(?<!\\)\\(?![""\\/bfnrtu])", @"\\");
            cfg = TryDeserialize(json);
            if (cfg != null) return cfg;
        }
        else
        {
            var defaults = new AppConfig
            {
                StoragePath = @"D:\embyserver-win-x64-4.8.11.0\preView"
            };
            try
            {
                Directory.CreateDirectory(dir);
                var json = JsonSerializer.Serialize(defaults, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(filePath, json);
            }
            catch { }
            return defaults;
        }

        return new AppConfig
        {
            StoragePath = @"D:\embyserver-win-x64-4.8.11.0\preView"
        };
    }

    private static AppConfig? TryDeserialize(string json)
    {
        try
        {
            var cfg = JsonSerializer.Deserialize<AppConfig>(json);
            if (cfg != null && !string.IsNullOrWhiteSpace(cfg.StoragePath))
            {
                cfg.StoragePath = cfg.StoragePath.Replace('/', '\\');
            }
            return cfg;
        }
        catch { return null; }
    }
}
