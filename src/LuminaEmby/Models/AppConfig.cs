namespace LuminaEmby.Models;

public class EmbyServerConfig
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Prefix { get; set; } = "/emby";
    public string Token { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
}

public class LocalHistoryItem
{
    public string Path { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
}

public class SubtitleSettings
{
    public double Scale { get; set; } = 1.0;
    public int Pos { get; set; } = 96;
    public string Font { get; set; } = "Microsoft YaHei UI";
    public string Color { get; set; } = "#FFFFFFFF";
    public double BorderSize { get; set; } = 2.5;
    public double BackOpacity { get; set; } = 0.0;
    public string AssOverride { get; set; } = "no"; // no | yes | force
    public string Codepage { get; set; } = "auto";
}

public class PlaybackSettings
{
    public int Volume { get; set; } = 90;
    public string DefaultQualityId { get; set; } = "direct";
    public bool HardwareDecode { get; set; } = true;
}

public class AppConfig
{
    public string Theme { get; set; } = "dark"; // dark | light | system
    public List<EmbyServerConfig> Servers { get; set; } = new();
    public string? ActiveServerId { get; set; }
    public PlaybackSettings Playback { get; set; } = new();
    public SubtitleSettings Subtitles { get; set; } = new();
    public List<LocalHistoryItem> RecentLocal { get; set; } = new();
}
