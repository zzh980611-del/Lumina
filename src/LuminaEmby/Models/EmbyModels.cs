namespace LuminaEmby.Models;

public class EmbyLibraryView
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string CollectionType { get; set; } = string.Empty;
}

public class EmbyMediaStream
{
    public int Index { get; set; }
    public string Type { get; set; } = string.Empty; // Video | Audio | Subtitle
    public string Codec { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public string DisplayTitle { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public bool IsExternal { get; set; }
    public bool IsDefault { get; set; }
    public bool IsTextSubtitleStream { get; set; }
    public string DeliveryUrl { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    public int Channels { get; set; }

    public string FriendlyLabel =>
        !string.IsNullOrWhiteSpace(DisplayTitle)
            ? DisplayTitle
            : $"{(string.IsNullOrWhiteSpace(Title) ? (string.IsNullOrWhiteSpace(Language) ? "轨道" : Language.ToUpperInvariant()) : Title)} ({Codec.ToUpperInvariant()})";
}

public class EmbyMediaSource
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Container { get; set; } = string.Empty;
    public long Bitrate { get; set; }
    public long RunTimeTicks { get; set; }
    public string TranscodingUrl { get; set; } = string.Empty;
    public List<EmbyMediaStream> MediaStreams { get; set; } = new();

    public string SummaryLabel
    {
        get
        {
            var video = MediaStreams.FirstOrDefault(s => s.Type == "Video");
            string res = video != null && video.Height > 0 ? $"{video.Height}p {video.Codec.ToUpperInvariant()}" : Container.ToUpperInvariant();
            string mbps = Bitrate > 0 ? $" · {Bitrate / 1000000.0:F1} Mbps" : "";
            return $"{(string.IsNullOrWhiteSpace(Name) ? "默认版本" : Name)} ({res}{mbps})";
        }
    }
}

public class EmbyItem
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string SeriesName { get; set; } = string.Empty;
    public string SeriesId { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty; // Movie | Series | Episode | Season
    public int? ProductionYear { get; set; }
    public int? IndexNumber { get; set; }
    public int? ParentIndexNumber { get; set; }
    public double? CommunityRating { get; set; }
    public string Overview { get; set; } = string.Empty;
    public List<string> Genres { get; set; } = new();
    public long RunTimeTicks { get; set; }
    public long PlaybackPositionTicks { get; set; }
    public double PlayedPercentage { get; set; }
    public bool IsFavorite { get; set; }
    public bool Played { get; set; }
    public string PosterUrl { get; set; } = string.Empty;
    public string BackdropUrl { get; set; } = string.Empty;
    public string ThumbUrl { get; set; } = string.Empty;
    public List<EmbyMediaSource> MediaSources { get; set; } = new();

    public string DisplaySubtitle
    {
        get
        {
            if (Type == "Episode" && !string.IsNullOrEmpty(SeriesName))
                return $"{SeriesName} · S{ParentIndexNumber ?? 1:D2}E{IndexNumber ?? 1:D2}";
            var parts = new List<string>();
            if (ProductionYear.HasValue) parts.Add(ProductionYear.Value.ToString());
            if (Genres.Count > 0) parts.Add(string.Join(" / ", Genres.Take(2)));
            return string.Join(" · ", parts);
        }
    }

    public string RatingBadge => CommunityRating.HasValue ? $"★ {CommunityRating.Value:F1}" : string.Empty;
    public string TypeBadge => Type switch
    {
        "Series" => "剧集",
        "Episode" => $"E{IndexNumber ?? 1}",
        "Movie" => "电影",
        _ => Type
    };
}

public class RemoteSubtitleOption
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Format { get; set; } = string.Empty;
    public string ProviderName { get; set; } = string.Empty;
    public int DownloadCount { get; set; }
}

public class QualityProfile
{
    public string Id { get; set; } = "direct";
    public string Label { get; set; } = "原画直连 (Direct Play)";
    public int MaxWidth { get; set; } = 0;
    public int VideoBitrate { get; set; } = 0;

    public static List<QualityProfile> All => new()
    {
        new QualityProfile { Id = "direct", Label = "原画直连 (Direct Play)", MaxWidth = 0, VideoBitrate = 0 },
        new QualityProfile { Id = "4k40", Label = "4K · 40 Mbps (转码)", MaxWidth = 3840, VideoBitrate = 40000000 },
        new QualityProfile { Id = "1080p20", Label = "1080p · 20 Mbps", MaxWidth = 1920, VideoBitrate = 20000000 },
        new QualityProfile { Id = "1080p10", Label = "1080p · 10 Mbps", MaxWidth = 1920, VideoBitrate = 10000000 },
        new QualityProfile { Id = "1080p6", Label = "1080p · 6 Mbps", MaxWidth = 1920, VideoBitrate = 6000000 },
        new QualityProfile { Id = "720p4", Label = "720p · 4 Mbps", MaxWidth = 1280, VideoBitrate = 4000000 },
        new QualityProfile { Id = "480p1.5", Label = "480p · 1.5 Mbps (省流)", MaxWidth = 854, VideoBitrate = 1500000 }
    };

    public override string ToString() => Label;
}

public class MpvTrackInfo
{
    public int Id { get; set; }
    public string Type { get; set; } = string.Empty; // video | audio | sub
    public string Title { get; set; } = string.Empty;
    public string Lang { get; set; } = string.Empty;
    public string Codec { get; set; } = string.Empty;
    public bool Selected { get; set; }
    public bool External { get; set; }
    public string ExternalFilename { get; set; } = string.Empty;

    public string DisplayName
    {
        get
        {
            if (Id == 0) return "关闭";
            var name = !string.IsNullOrWhiteSpace(Title) ? Title : (!string.IsNullOrWhiteSpace(Lang) ? Lang.ToUpperInvariant() : $"轨道 #{Id}");
            var codecTag = !string.IsNullOrWhiteSpace(Codec) ? $" [{Codec.ToUpperInvariant()}]" : "";
            var extTag = External ? " (外挂)" : "";
            return $"#{Id} {name}{codecTag}{extTag}";
        }
    }

    public override string ToString() => DisplayName;
}

public class SubtitleCue
{
    public int Index { get; set; }
    public double StartSec { get; set; }
    public double EndSec { get; set; }
    public string Text { get; set; } = string.Empty;
    public string TimeLabel => TimeSpan.FromSeconds(Math.Max(0, StartSec)).ToString(@"hh\:mm\:ss");
}
