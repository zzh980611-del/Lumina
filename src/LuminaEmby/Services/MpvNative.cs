using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using LuminaEmby.Models;

namespace LuminaEmby.Services;

public sealed class MpvEngine : IDisposable
{
    private const string DllName = "libmpv-2.dll";

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mpv_create();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_initialize(IntPtr ctx);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void mpv_terminate_destroy(IntPtr ctx);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_option_string(IntPtr ctx, byte[] name, byte[] data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_set_property_string(IntPtr ctx, byte[] name, byte[] data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mpv_get_property_string(IntPtr ctx, byte[] name);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void mpv_free(IntPtr data);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int mpv_command(IntPtr ctx, IntPtr[] args);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);

    private IntPtr _ctx = IntPtr.Zero;
    private readonly object _lock = new();
    public bool IsInitialized => _ctx != IntPtr.Zero;

    public event Action? FileLoaded;
    public event Action? FileEnded;

    private static byte[] ToUtf8Z(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s ?? "");
        var res = new byte[bytes.Length + 1];
        Buffer.BlockCopy(bytes, 0, res, 0, bytes.Length);
        return res;
    }

    public static bool IsLibraryPresent()
    {
        string dllPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, DllName);
        return File.Exists(dllPath);
    }

    public bool Initialize(IntPtr hwnd, bool hardwareDecode, SubtitleSettings subSettings, int volume)
    {
        lock (_lock)
        {
            if (_ctx != IntPtr.Zero) return true;
            _ctx = mpv_create();
            if (_ctx == IntPtr.Zero) return false;

            SetOption("wid", hwnd.ToInt64().ToString(CultureInfo.InvariantCulture));
            SetOption("vo", "gpu");
            SetOption("hwdec", hardwareDecode ? "auto-safe" : "no");
            SetOption("keep-open", "yes");
            SetOption("idle", "yes");
            SetOption("force-window", "no");
            SetOption("input-default-bindings", "no");
            SetOption("input-vo-keyboard", "no");
            SetOption("osd-level", "1");
            SetOption("osd-duration", "1600");
            SetOption("tls-verify", "no");
            SetOption("cache", "yes");
            SetOption("demuxer-max-bytes", "150MiB");
            SetOption("demuxer-readahead-secs", "30");
            SetOption("sub-auto", "fuzzy");
            SetOption("slang", "zh,chi,zho,chs,cht,zh-cn,zh-hans,en,eng");
            SetOption("alang", "zh,chi,zho,jpn,en,eng");
            SetOption("volume", Math.Clamp(volume, 0, 100).ToString(CultureInfo.InvariantCulture));
            SetOption("volume-max", "150");

            // Apply saved subtitle defaults
            SetOption("sub-scale", subSettings.Scale.ToString("0.00", CultureInfo.InvariantCulture));
            SetOption("sub-pos", subSettings.Pos.ToString(CultureInfo.InvariantCulture));
            SetOption("sub-font", subSettings.Font);
            SetOption("sub-color", subSettings.Color);
            SetOption("sub-border-size", subSettings.BorderSize.ToString("0.0", CultureInfo.InvariantCulture));
            SetOption("sub-ass-override", subSettings.AssOverride);
            SetOption("sub-codepage", subSettings.Codepage);

            int err = mpv_initialize(_ctx);
            if (err < 0)
            {
                mpv_terminate_destroy(_ctx);
                _ctx = IntPtr.Zero;
                return false;
            }
            return true;
        }
    }

    public void SetOption(string name, string value)
    {
        if (_ctx == IntPtr.Zero) return;
        mpv_set_option_string(_ctx, ToUtf8Z(name), ToUtf8Z(value));
    }

    public void SetProperty(string name, string value)
    {
        lock (_lock)
        {
            if (_ctx == IntPtr.Zero) return;
            mpv_set_property_string(_ctx, ToUtf8Z(name), ToUtf8Z(value));
        }
    }

    public string? GetProperty(string name)
    {
        lock (_lock)
        {
            if (_ctx == IntPtr.Zero) return null;
            IntPtr ptr = mpv_get_property_string(_ctx, ToUtf8Z(name));
            if (ptr == IntPtr.Zero) return null;
            try
            {
                return Marshal.PtrToStringUTF8(ptr);
            }
            finally
            {
                mpv_free(ptr);
            }
        }
    }

    public double GetDouble(string name, double fallback = 0)
    {
        var s = GetProperty(name);
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;
    }

    public bool GetBool(string name) => GetProperty(name) == "yes";

    public int Command(params string[] args)
    {
        lock (_lock)
        {
            if (_ctx == IntPtr.Zero) return -1;
            var ptrs = new IntPtr[args.Length + 1];
            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    byte[] utf8 = ToUtf8Z(args[i]);
                    IntPtr mem = Marshal.AllocHGlobal(utf8.Length);
                    Marshal.Copy(utf8, 0, mem, utf8.Length);
                    ptrs[i] = mem;
                }
                ptrs[args.Length] = IntPtr.Zero;
                return mpv_command(_ctx, ptrs);
            }
            finally
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (ptrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(ptrs[i]);
                }
            }
        }
    }

    public void LoadFile(string urlOrPath, double startSeconds = 0)
    {
        SetProperty("pause", "no");
        if (startSeconds > 2)
        {
            // mpv 0.38+ loadfile syntax: loadfile <url> replace -1 <options>
            // Using start option before loadfile works universally across all libmpv 2.x versions!
            SetProperty("start", "+" + startSeconds.ToString("0.##", CultureInfo.InvariantCulture));
        }
        else
        {
            SetProperty("start", "none");
        }
        Command("loadfile", urlOrPath, "replace");
    }

    public void Stop() => Command("stop");

    public void SeekAbsolute(double seconds) =>
        Command("seek", Math.Max(0, seconds).ToString("0.###", CultureInfo.InvariantCulture), "absolute");

    public void SeekRelative(double deltaSeconds) =>
        Command("seek", deltaSeconds.ToString("0.###", CultureInfo.InvariantCulture), "relative");

    public void AddSubtitle(string urlOrPath, string flag = "auto", string title = "", string lang = "")
    {
        if (!string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(lang))
            Command("sub-add", urlOrPath, flag, title, lang);
        else if (!string.IsNullOrWhiteSpace(title))
            Command("sub-add", urlOrPath, flag, title);
        else
            Command("sub-add", urlOrPath, flag);
    }

    public void ScreenshotToFile(string filePath) => Command("screenshot-to-file", filePath, "subtitles");

    public List<MpvTrackInfo> GetTracks()
    {
        var list = new List<MpvTrackInfo>();
        string? json = GetProperty("track-list");
        if (string.IsNullOrWhiteSpace(json)) return list;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                list.Add(new MpvTrackInfo
                {
                    Id = el.TryGetProperty("id", out var idP) && idP.TryGetInt32(out int id) ? id : 0,
                    Type = el.TryGetProperty("type", out var tP) ? (tP.GetString() ?? "") : "",
                    Title = el.TryGetProperty("title", out var ttP) ? (ttP.GetString() ?? "") : "",
                    Lang = el.TryGetProperty("lang", out var lP) ? (lP.GetString() ?? "") : "",
                    Codec = el.TryGetProperty("codec", out var cP) ? (cP.GetString() ?? "") : "",
                    Selected = el.TryGetProperty("selected", out var sP) && sP.ValueKind == JsonValueKind.True,
                    External = el.TryGetProperty("external", out var eP) && eP.ValueKind == JsonValueKind.True,
                    ExternalFilename = el.TryGetProperty("external-filename", out var efP) ? (efP.GetString() ?? "") : ""
                });
            }
        }
        catch { }
        return list;
    }

    public void DrainEvents()
    {
        if (_ctx == IntPtr.Zero) return;
        for (int i = 0; i < 64; i++)
        {
            IntPtr evtPtr;
            lock (_lock)
            {
                if (_ctx == IntPtr.Zero) return;
                evtPtr = mpv_wait_event(_ctx, 0);
            }
            if (evtPtr == IntPtr.Zero) break;
            int eventId = Marshal.ReadInt32(evtPtr);
            if (eventId == 0) break; // MPV_EVENT_NONE
            if (eventId == 8) FileLoaded?.Invoke(); // MPV_EVENT_FILE_LOADED
            else if (eventId == 7) FileEnded?.Invoke(); // MPV_EVENT_END_FILE
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_ctx != IntPtr.Zero)
            {
                mpv_terminate_destroy(_ctx);
                _ctx = IntPtr.Zero;
            }
        }
    }
}
