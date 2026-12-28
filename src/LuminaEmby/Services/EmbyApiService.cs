using System.Net.Http;
using System.Text;
using System.Text.Json;
using LuminaEmby.Models;

namespace LuminaEmby.Services;

public class EmbyApiService
{
    public const string DeviceId = "lumina-emby-winui3-mpv-v2";
    private const string ClientHeader = $"MediaBrowser Client=\"Lumina Emby\", Device=\"Windows Desktop\", DeviceId=\"{DeviceId}\", Version=\"2.0.0\"";

    private readonly HttpClient _http;

    public EmbyApiService()
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        };
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(18)
        };
    }

    private static string CleanUrl(string url) => (url ?? "").Trim().TrimEnd('/');

    private HttpRequestMessage CreateRequest(HttpMethod method, string fullUrl, string? token, object? jsonBody = null)
    {
        var req = new HttpRequestMessage(method, fullUrl);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        req.Headers.TryAddWithoutValidation("X-Emby-Authorization",
            string.IsNullOrEmpty(token) ? ClientHeader : $"{ClientHeader}, Token=\"{token}\"");
        if (!string.IsNullOrEmpty(token))
        {
            req.Headers.TryAddWithoutValidation("X-Emby-Token", token);
        }
        if (jsonBody != null)
        {
            req.Content = new StringContent(JsonSerializer.Serialize(jsonBody), Encoding.UTF8, "application/json");
        }
        return req;
    }

    public async Task<(bool Ok, EmbyServerConfig? Server, string Error)> LoginByPasswordAsync(string serverUrl, string username, string password)
    {
        string baseUrl = CleanUrl(serverUrl);
        foreach (string prefix in new[] { "/emby", "" })
        {
            try
            {
                using var req = CreateRequest(HttpMethod.Post, $"{baseUrl}{prefix}/Users/AuthenticateByName", null,
                    new { Username = username, Pw = password });
                using var res = await _http.SendAsync(req);
                if (!res.IsSuccessStatusCode) continue;

                string json = await res.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                string token = root.GetProperty("AccessToken").GetString() ?? "";
                var user = root.GetProperty("User");
                string userId = user.GetProperty("Id").GetString() ?? "";
                string userName = user.GetProperty("Name").GetString() ?? username;

                var srv = new EmbyServerConfig
                {
                    Id = "srv-" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    Name = Uri.TryCreate(baseUrl, UriKind.Absolute, out var u) ? u.Host : baseUrl,
                    Url = baseUrl,
                    Prefix = prefix,
                    Token = token,
                    UserId = userId,
                    UserName = userName
                };
                return (true, srv, "");
            }
            catch (Exception ex)
            {
                if (prefix == "") return (false, null, ex.Message);
            }
        }
        return (false, null, "账号密码错误或无法连接到 Emby 服务器");
    }

    public async Task<(bool Ok, EmbyServerConfig? Server, string Error)> LoginByApiKeyAsync(string serverUrl, string apiKey)
    {
        string baseUrl = CleanUrl(serverUrl);
        foreach (string prefix in new[] { "/emby", "" })
        {
            try
            {
                using var req = CreateRequest(HttpMethod.Get, $"{baseUrl}{prefix}/Users?api_key={Uri.EscapeDataString(apiKey)}", apiKey);
                using var res = await _http.SendAsync(req);
                if (!res.IsSuccessStatusCode) continue;

                string json = await res.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
                {
                    var u0 = doc.RootElement[0];
                    var srv = new EmbyServerConfig
                    {
                        Id = "srv-" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                        Name = Uri.TryCreate(baseUrl, UriKind.Absolute, out var u) ? u.Host : baseUrl,
                        Url = baseUrl,
                        Prefix = prefix,
                        Token = apiKey,
                        UserId = u0.GetProperty("Id").GetString() ?? "",
                        UserName = u0.GetProperty("Name").GetString() ?? "Emby User"
                    };
                    return (true, srv, "");
                }
            }
            catch (Exception ex)
            {
                if (prefix == "") return (false, null, ex.Message);
            }
        }
        return (false, null, "API Key 无效或服务器不可达");
    }

    private string ApiUrl(EmbyServerConfig s, string path)
    {
        string sep = path.Contains('?') ? "&" : "?";
        return $"{CleanUrl(s.Url)}{s.Prefix}{path}{sep}api_key={Uri.EscapeDataString(s.Token)}";
    }

    public string GetImageUrl(EmbyServerConfig s, string itemId, string imageType = "Primary", int maxWidth = 420)
    {
        if (string.IsNullOrEmpty(itemId)) return "";
        return $"{CleanUrl(s.Url)}{s.Prefix}/Items/{itemId}/Images/{imageType}?maxWidth={maxWidth}&quality=90&api_key={Uri.EscapeDataString(s.Token)}";
    }

    public async Task<List<EmbyLibraryView>> GetViewsAsync(EmbyServerConfig s)
    {
        var list = new List<EmbyLibraryView>();
        using var req = CreateRequest(HttpMethod.Get, ApiUrl(s, $"/Users/{s.UserId}/Views"), s.Token);
        using var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode) return list;

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        if (doc.RootElement.TryGetProperty("Items", out var items))
        {
            foreach (var el in items.EnumerateArray())
            {
                list.Add(new EmbyLibraryView
                {
                    Id = GetStr(el, "Id"),
                    Name = GetStr(el, "Name"),
                    CollectionType = GetStr(el, "CollectionType")
                });
            }
        }
        return list;
    }

    public async Task<List<EmbyItem>> GetResumeItemsAsync(EmbyServerConfig s)
    {
        using var req = CreateRequest(HttpMethod.Get,
            ApiUrl(s, $"/Users/{s.UserId}/Items/Resume?Limit=16&Recursive=true&Fields=Overview,PrimaryImageAspectRatio,UserData,Genres,MediaSources&ImageTypeLimit=1"),
            s.Token);
        using var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode) return new();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        return ParseItemList(s, doc.RootElement, "Items");
    }

    public async Task<List<EmbyItem>> GetLatestItemsAsync(EmbyServerConfig s, string parentId = "", int limit = 18)
    {
        string q = string.IsNullOrEmpty(parentId) ? "" : $"&ParentId={parentId}";
        using var req = CreateRequest(HttpMethod.Get,
            ApiUrl(s, $"/Users/{s.UserId}/Items/Latest?Limit={limit}&Fields=Overview,CommunityRating,ProductionYear,UserData,Genres{q}"),
            s.Token);
        using var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode) return new();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        return ParseItemArray(s, doc.RootElement);
    }

    public async Task<List<EmbyItem>> GetItemsAsync(EmbyServerConfig s, string parentId = "", string search = "", bool favoritesOnly = false, string sortBy = "DateCreated", string sortOrder = "Descending", int limit = 80)
    {
        var sb = new StringBuilder($"/Users/{s.UserId}/Items?Recursive=true&IncludeItemTypes=Movie,Series&Fields=Overview,CommunityRating,ProductionYear,RunTimeTicks,UserData,Genres&SortBy={sortBy}&SortOrder={sortOrder}&Limit={limit}");
        if (!string.IsNullOrEmpty(parentId)) sb.Append($"&ParentId={parentId}");
        if (!string.IsNullOrEmpty(search)) sb.Append($"&SearchTerm={Uri.EscapeDataString(search)}");
        if (favoritesOnly) sb.Append("&Filters=IsFavorite");

        using var req = CreateRequest(HttpMethod.Get, ApiUrl(s, sb.ToString()), s.Token);
        using var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode) return new();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        return ParseItemList(s, doc.RootElement, "Items");
    }

    public async Task<EmbyItem?> GetItemDetailAsync(EmbyServerConfig s, string itemId)
    {
        using var req = CreateRequest(HttpMethod.Get, ApiUrl(s, $"/Users/{s.UserId}/Items/{itemId}"), s.Token);
        using var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        return ParseItem(s, doc.RootElement);
    }

    public async Task<List<EmbyItem>> GetSeasonsAsync(EmbyServerConfig s, string seriesId)
    {
        using var req = CreateRequest(HttpMethod.Get, ApiUrl(s, $"/Shows/{seriesId}/Seasons?UserId={s.UserId}"), s.Token);
        using var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode) return new();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        return ParseItemList(s, doc.RootElement, "Items");
    }

    public async Task<List<EmbyItem>> GetEpisodesAsync(EmbyServerConfig s, string seriesId, string seasonId)
    {
        using var req = CreateRequest(HttpMethod.Get,
            ApiUrl(s, $"/Shows/{seriesId}/Episodes?SeasonId={seasonId}&UserId={s.UserId}&Fields=Overview,RunTimeTicks,UserData,MediaSources"),
            s.Token);
        using var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode) return new();
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        return ParseItemList(s, doc.RootElement, "Items");
    }

    public async Task<(List<EmbyMediaSource> Sources, string PlaySessionId)> GetPlaybackInfoAsync(EmbyServerConfig s, string itemId)
    {
        var body = new
        {
            DeviceProfile = new
            {
                MaxStreamingBitrate = 200000000,
                DirectPlayProfiles = new[]
                {
                    new { Type = "Video", Container = "mkv,mp4,m4v,webm,mov,ts,avi,flv", VideoCodec = "h264,hevc,vp9,av1,mpeg4", AudioCodec = "aac,ac3,eac3,dts,truehd,flac,opus,mp3,vorbis,pcm" }
                },
                SubtitleProfiles = new[]
                {
                    new { Format = "srt", Method = "External" },
                    new { Format = "ass", Method = "External" },
                    new { Format = "ssa", Method = "External" },
                    new { Format = "vtt", Method = "External" },
                    new { Format = "pgssub", Method = "Embed" },
                    new { Format = "dvdsub", Method = "Embed" }
                }
            }
        };

        using var req = CreateRequest(HttpMethod.Post, ApiUrl(s, $"/Items/{itemId}/PlaybackInfo?UserId={s.UserId}"), s.Token, body);
        using var res = await _http.SendAsync(req);
        if (!res.IsSuccessStatusCode) return (new(), Guid.NewGuid().ToString("N"));

        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        string playSession = GetStr(doc.RootElement, "PlaySessionId");
        if (string.IsNullOrEmpty(playSession)) playSession = Guid.NewGuid().ToString("N");

        var list = new List<EmbyMediaSource>();
        if (doc.RootElement.TryGetProperty("MediaSources", out var arr))
        {
            foreach (var msEl in arr.EnumerateArray())
            {
                list.Add(ParseMediaSource(msEl));
            }
        }
        return (list, playSession);
    }

    public string BuildStreamUrl(EmbyServerConfig s, string itemId, EmbyMediaSource ms, QualityProfile quality, string playSessionId, int? audioStreamIndex = null)
    {
        string baseUrl = CleanUrl(s.Url);
        string tk = Uri.EscapeDataString(s.Token);
        string msId = string.IsNullOrEmpty(ms.Id) ? itemId : ms.Id;

        if (quality.Id == "direct" || quality.VideoBitrate <= 0)
        {
            return $"{baseUrl}{s.Prefix}/Videos/{itemId}/stream?Static=true&MediaSourceId={msId}&DeviceId={DeviceId}&PlaySessionId={playSessionId}&api_key={tk}";
        }

        string audioQ = audioStreamIndex.HasValue ? $"&AudioStreamIndex={audioStreamIndex.Value}" : "";
        return $"{baseUrl}{s.Prefix}/Videos/{itemId}/master.m3u8?MediaSourceId={msId}&DeviceId={DeviceId}&PlaySessionId={playSessionId}&VideoCodec=h264&AudioCodec=aac&MaxWidth={quality.MaxWidth}&VideoBitrate={quality.VideoBitrate}&AudioBitrate=320000&TranscodingMaxAudioChannels=2&SegmentContainer=ts&MinSegments=1&BreakOnNonKeyFrames=true{audioQ}&api_key={tk}";
    }

    public string BuildSubtitleDownloadUrl(EmbyServerConfig s, string itemId, string mediaSourceId, EmbyMediaStream subStream, string? forceExt = null)
    {
        string baseUrl = CleanUrl(s.Url);
        string tk = Uri.EscapeDataString(s.Token);
        if (!string.IsNullOrWhiteSpace(subStream.DeliveryUrl) && string.IsNullOrEmpty(forceExt))
        {
            string du = subStream.DeliveryUrl;
            if (du.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || du.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return du.Contains("api_key=") ? du : $"{du}{(du.Contains('?') ? "&" : "?")}api_key={tk}";
            string path = du.StartsWith("/") ? du : "/" + du;
            if (!string.IsNullOrEmpty(s.Prefix) && !path.StartsWith(s.Prefix, StringComparison.OrdinalIgnoreCase))
                path = s.Prefix + path;
            return $"{baseUrl}{path}{(path.Contains('?') ? "&" : "?")}api_key={tk}";
        }

        string ext = forceExt ?? (subStream.Codec.ToLowerInvariant() switch
        {
            "ass" => "ass",
            "ssa" => "ssa",
            "vtt" or "webvtt" => "vtt",
            _ => "srt"
        });
        return $"{baseUrl}{s.Prefix}/Videos/{itemId}/{mediaSourceId}/Subtitles/{subStream.Index}/Stream.{ext}?api_key={tk}";
    }

    public async Task<byte[]?> DownloadBytesAsync(string url, string? token = null)
    {
        try
        {
            using var req = CreateRequest(HttpMethod.Get, url, token);
            using var res = await _http.SendAsync(req);
            if (!res.IsSuccessStatusCode) return null;
            return await res.Content.ReadAsByteArrayAsync();
        }
        catch { return null; }
    }

    public async Task<List<RemoteSubtitleOption>> SearchRemoteSubtitlesAsync(EmbyServerConfig s, string itemId, string lang = "chi")
    {
        var list = new List<RemoteSubtitleOption>();
        try
        {
            using var req = CreateRequest(HttpMethod.Get, ApiUrl(s, $"/Items/{itemId}/RemoteSearch/Subtitles/{lang}"), s.Token);
            using var res = await _http.SendAsync(req);
            if (!res.IsSuccessStatusCode) return list;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    list.Add(new RemoteSubtitleOption
                    {
                        Id = GetStr(el, "Id"),
                        Name = GetStr(el, "Name"),
                        Format = GetStr(el, "Format"),
                        ProviderName = GetStr(el, "ProviderName"),
                        DownloadCount = GetInt(el, "DownloadCount")
                    });
                }
            }
        }
        catch { }
        return list;
    }

    public async Task<bool> DownloadRemoteSubtitleAsync(EmbyServerConfig s, string itemId, string subtitleId)
    {
        try
        {
            using var req = CreateRequest(HttpMethod.Post, ApiUrl(s, $"/Items/{itemId}/RemoteSearch/Subtitles/{Uri.EscapeDataString(subtitleId)}"), s.Token);
            using var res = await _http.SendAsync(req);
            return res.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    public async Task<bool> ToggleFavoriteAsync(EmbyServerConfig s, string itemId, bool currentlyFav)
    {
        try
        {
            using var req = CreateRequest(currentlyFav ? HttpMethod.Delete : HttpMethod.Post,
                ApiUrl(s, $"/Users/{s.UserId}/FavoriteItems/{itemId}"), s.Token);
            using var res = await _http.SendAsync(req);
            return res.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    public async Task ReportProgressAsync(EmbyServerConfig s, string itemId, string mediaSourceId, string playSessionId, double positionSec, bool isPaused, bool isStopped = false)
    {
        try
        {
            string ep = isStopped ? "/Sessions/Playing/Stopped" : "/Sessions/Playing/Progress";
            var payload = new
            {
                ItemId = itemId,
                MediaSourceId = mediaSourceId,
                PlaySessionId = playSessionId,
                PositionTicks = (long)(Math.Max(0, positionSec) * 10000000),
                IsPaused = isPaused,
                PlayMethod = "DirectPlay"
            };
            using var req = CreateRequest(HttpMethod.Post, ApiUrl(s, ep), s.Token, payload);
            using var _ = await _http.SendAsync(req);
        }
        catch { }
    }

    private List<EmbyItem> ParseItemList(EmbyServerConfig s, JsonElement root, string prop)
    {
        if (root.TryGetProperty(prop, out var arr)) return ParseItemArray(s, arr);
        return new();
    }

    private List<EmbyItem> ParseItemArray(EmbyServerConfig s, JsonElement arr)
    {
        var list = new List<EmbyItem>();
        if (arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var el in arr.EnumerateArray())
        {
            list.Add(ParseItem(s, el));
        }
        return list;
    }

    private EmbyItem ParseItem(EmbyServerConfig s, JsonElement el)
    {
        string id = GetStr(el, "Id");
        string type = GetStr(el, "Type");
        string seriesId = GetStr(el, "SeriesId");
        var item = new EmbyItem
        {
            Id = id,
            Name = GetStr(el, "Name"),
            SeriesName = GetStr(el, "SeriesName"),
            SeriesId = seriesId,
            Type = type,
            Overview = GetStr(el, "Overview"),
            RunTimeTicks = GetLong(el, "RunTimeTicks"),
            PosterUrl = GetImageUrl(s, id, "Primary", 360),
            BackdropUrl = GetImageUrl(s, string.IsNullOrEmpty(seriesId) ? id : seriesId, "Backdrop", 1280),
            ThumbUrl = type == "Episode"
                ? GetImageUrl(s, id, "Primary", 480)
                : GetImageUrl(s, id, "Backdrop", 520)
        };

        if (el.TryGetProperty("ProductionYear", out var py) && py.TryGetInt32(out int yr)) item.ProductionYear = yr;
        if (el.TryGetProperty("IndexNumber", out var ix) && ix.TryGetInt32(out int epIdx)) item.IndexNumber = epIdx;
        if (el.TryGetProperty("ParentIndexNumber", out var pix) && pix.TryGetInt32(out int sIdx)) item.ParentIndexNumber = sIdx;
        if (el.TryGetProperty("CommunityRating", out var cr) && cr.TryGetDouble(out double rt)) item.CommunityRating = rt;

        if (el.TryGetProperty("Genres", out var genres) && genres.ValueKind == JsonValueKind.Array)
        {
            foreach (var g in genres.EnumerateArray())
            {
                var gs = g.GetString();
                if (!string.IsNullOrWhiteSpace(gs)) item.Genres.Add(gs);
            }
        }

        if (el.TryGetProperty("UserData", out var ud) && ud.ValueKind == JsonValueKind.Object)
        {
            item.PlaybackPositionTicks = GetLong(ud, "PlaybackPositionTicks");
            item.IsFavorite = GetBool(ud, "IsFavorite");
            item.Played = GetBool(ud, "Played");
            if (ud.TryGetProperty("PlayedPercentage", out var pp) && pp.TryGetDouble(out double pct))
                item.PlayedPercentage = pct;
            else if (item.RunTimeTicks > 0 && item.PlaybackPositionTicks > 0)
                item.PlayedPercentage = Math.Min(100, item.PlaybackPositionTicks * 100.0 / item.RunTimeTicks);
        }

        if (el.TryGetProperty("MediaSources", out var msArr) && msArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var msEl in msArr.EnumerateArray())
                item.MediaSources.Add(ParseMediaSource(msEl));
        }

        return item;
    }

    private static EmbyMediaSource ParseMediaSource(JsonElement msEl)
    {
        var ms = new EmbyMediaSource
        {
            Id = GetStr(msEl, "Id"),
            Name = GetStr(msEl, "Name"),
            Container = GetStr(msEl, "Container"),
            Bitrate = GetLong(msEl, "Bitrate"),
            RunTimeTicks = GetLong(msEl, "RunTimeTicks"),
            TranscodingUrl = GetStr(msEl, "TranscodingUrl")
        };

        if (msEl.TryGetProperty("MediaStreams", out var stArr) && stArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var st in stArr.EnumerateArray())
            {
                ms.MediaStreams.Add(new EmbyMediaStream
                {
                    Index = GetInt(st, "Index"),
                    Type = GetStr(st, "Type"),
                    Codec = GetStr(st, "Codec"),
                    Language = GetStr(st, "Language"),
                    DisplayTitle = GetStr(st, "DisplayTitle"),
                    Title = GetStr(st, "Title"),
                    IsExternal = GetBool(st, "IsExternal"),
                    IsDefault = GetBool(st, "IsDefault"),
                    IsTextSubtitleStream = GetBool(st, "IsTextSubtitleStream"),
                    DeliveryUrl = GetStr(st, "DeliveryUrl"),
                    Width = GetInt(st, "Width"),
                    Height = GetInt(st, "Height"),
                    Channels = GetInt(st, "Channels")
                });
            }
        }
        return ms;
    }

    private static string GetStr(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "") : "";
    private static int GetInt(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.TryGetInt32(out int n) ? n : 0;
    private static long GetLong(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.TryGetInt64(out long n) ? n : 0;
    private static bool GetBool(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.True;
}
