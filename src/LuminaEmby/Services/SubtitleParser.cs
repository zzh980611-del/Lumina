using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LuminaEmby.Models;

namespace LuminaEmby.Services;

public static class SubtitleParser
{
    public static string DecodeSmart(byte[] bytes, string codepage = "auto")
    {
        if (bytes == null || bytes.Length == 0) return "";
        if (!string.Equals(codepage, "auto", StringComparison.OrdinalIgnoreCase))
        {
            try { return Encoding.GetEncoding(codepage).GetString(bytes); }
            catch { }
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch
        {
            try { return Encoding.GetEncoding("GB18030").GetString(bytes); }
            catch { return Encoding.UTF8.GetString(bytes); }
        }
    }

    private static double ParseTime(string raw)
    {
        var parts = raw.Trim().Replace(',', '.').Split(':');
        if (parts.Length == 3 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double h) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double m) &&
            double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double s))
            return h * 3600 + m * 60 + s;
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double m2) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double s2))
            return m2 * 60 + s2;
        return 0;
    }

    private static string CleanText(string text)
    {
        text = Regex.Replace(text, @"<[^>]+>", "");
        text = Regex.Replace(text, @"\{\\[^}]*\}", "");
        text = text.Replace(@"\N", "\n").Replace(@"\n", "\n").Replace(@"\h", " ");
        return text.Trim();
    }

    public static List<SubtitleCue> Parse(string rawText, string filenameHint = "")
    {
        if (string.IsNullOrWhiteSpace(rawText)) return new();
        string norm = rawText.Replace("\r\n", "\n").Replace("\r", "\n");
        string lower = filenameHint.ToLowerInvariant();

        if (lower.EndsWith(".ass") || lower.EndsWith(".ssa") || norm.Contains("[Events]"))
            return ParseAss(norm);
        return ParseSrtOrVtt(norm);
    }

    private static List<SubtitleCue> ParseSrtOrVtt(string norm)
    {
        var cues = new List<SubtitleCue>();
        var blocks = Regex.Split(norm, @"\n{2,}");
        var timeRe = new Regex(@"(\d{1,2}:?\d{2}:\d{2}[.,]\d{1,3})\s*-->\s*(\d{1,2}:?\d{2}:\d{2}[.,]\d{1,3})");

        foreach (var block in blocks)
        {
            var lines = block.Trim().Split('\n');
            int idx = Array.FindIndex(lines, l => l.Contains("-->"));
            if (idx < 0) continue;
            var m = timeRe.Match(lines[idx]);
            if (!m.Success) continue;
            string body = CleanText(string.Join("\n", lines.Skip(idx + 1)));
            if (string.IsNullOrWhiteSpace(body)) continue;
            cues.Add(new SubtitleCue
            {
                StartSec = ParseTime(m.Groups[1].Value),
                EndSec = ParseTime(m.Groups[2].Value),
                Text = body
            });
        }
        cues.Sort((a, b) => a.StartSec.CompareTo(b.StartSec));
        for (int i = 0; i < cues.Count; i++) cues[i].Index = i;
        return cues;
    }

    private static List<SubtitleCue> ParseAss(string norm)
    {
        var cues = new List<SubtitleCue>();
        string[] cols = { "Layer", "Start", "End", "Style", "Name", "MarginL", "MarginR", "MarginV", "Effect", "Text" };
        foreach (var rawLine in norm.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("Format:") && line.Contains("Text"))
            {
                cols = line.Substring(7).Split(',').Select(s => s.Trim()).ToArray();
            }
            else if (line.StartsWith("Dialogue:"))
            {
                string rest = line.Substring(9).Trim();
                var parts = new List<string>();
                int cur = 0;
                for (int i = 0; i < cols.Length - 1; i++)
                {
                    int comma = rest.IndexOf(',', cur);
                    if (comma < 0) break;
                    parts.Add(rest.Substring(cur, comma - cur).Trim());
                    cur = comma + 1;
                }
                parts.Add(rest.Substring(cur));

                int sIdx = Array.IndexOf(cols, "Start");
                int eIdx = Array.IndexOf(cols, "End");
                int tIdx = Array.IndexOf(cols, "Text");
                if (sIdx < 0 || eIdx < 0 || tIdx < 0 || tIdx >= parts.Count) continue;

                string body = CleanText(parts[tIdx]);
                if (string.IsNullOrWhiteSpace(body)) continue;
                cues.Add(new SubtitleCue
                {
                    StartSec = ParseTime(parts[sIdx]),
                    EndSec = ParseTime(parts[eIdx]),
                    Text = body
                });
            }
        }
        cues.Sort((a, b) => a.StartSec.CompareTo(b.StartSec));
        for (int i = 0; i < cues.Count; i++) cues[i].Index = i;
        return cues;
    }
}
