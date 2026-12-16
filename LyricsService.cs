using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DynamicIsland;

/// <summary>
/// 재생 중인 곡의 시간 맞춤 가사(LRC)를 lrclib.net(무료 공개 가사 데이터베이스)에서 찾아 온다.
/// 보내는 것은 곡 제목과 가수 이름뿐이고, 한 번 찾은 결과는 앱을 끌 때까지 기억해 둔다.
/// </summary>
public static class LyricsService
{
    public sealed record Line(double Time, string Text);

    static readonly HttpClient http = CreateClient();
    static readonly Dictionary<string, List<Line>?> cache = new();
    static readonly Regex Stamp = new(@"\[(\d+):(\d+(?:[.:]\d+)?)\]", RegexOptions.Compiled);
    static readonly Regex Noise = new(@"\s*[\(\[【]([^\)\]】]*(official|video|audio|lyrics?|lyric video|m/?v|mv|visualizer|가사|performance|live clip|teaser)[^\)\]】]*)[\)\]】]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"PixelIsland/{Updater.CurrentText.TrimStart('v')} (+https://github.com/ranodadge/pixel-island)");
        return c;
    }

    /// <summary>
    /// 찾아볼 (제목, 가수) 후보들. 유튜브 등에서는 "가수 - 제목 (Official Video)"처럼 오고 가수 칸엔 채널 이름이 들어 있어서,
    /// 표기를 정리한 뒤 "-" 앞뒤를 나눈 조합도 함께 시도한다.
    /// </summary>
    public static List<(string title, string artist)> Candidates(string title, string artist)
    {
        title = Noise.Replace(title, "").Trim();
        title = Regex.Replace(title, @"\s+-\s+[^-]*(remaster|version|live|mono|stereo|edit|mix|ver\.)[^-]*$", "", RegexOptions.IgnoreCase).Trim();
        title = Regex.Replace(title, @"\s*[\(\[]?(feat\.|ft\.)[^\)\]]*[\)\]]?", "", RegexOptions.IgnoreCase).Trim();
        artist = Regex.Replace(artist, @"\s*-\s*Topic$|VEVO$|\s+Official$", "", RegexOptions.IgnoreCase).Trim();

        var list = new List<(string, string)>();
        // "노래 제목 (원곡 가수) Cover" → 원곡 가사로 찾아본다
        var cover = Regex.Match(title, @"^(?:.*?\s-\s)?(.+?)\s*[\(\[]([^\)\]]+)[\)\]]\s*(?:cover|커버)$", RegexOptions.IgnoreCase);
        if (cover.Success) list.Add((cover.Groups[1].Value.Trim(), cover.Groups[2].Value.Trim()));
        title = Regex.Replace(title, @"\s*(cover|커버)$", "", RegexOptions.IgnoreCase).Trim();
        int dash = title.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0)
        {
            string before = title[..dash].Trim(), after = title[(dash + 3)..].Trim();
            list.Add((after, before));       // "가수 - 제목"
            list.Add((before, artist));      // "제목 - 부제"
        }
        list.Insert(cover.Success ? 1 : 0, (title, artist));
        return list.Where(c => c.Item1.Length > 0).Distinct().Take(3).ToList();
    }

    public static async Task<List<Line>?> FindAsync(string rawTitle, string rawArtist, double durationSeconds)
    {
        string key = (rawArtist + "|" + rawTitle).ToLowerInvariant();
        lock (cache) if (cache.TryGetValue(key, out var hit)) return hit;

        List<Line>? found = null;
        try
        {
            foreach (var (title, artist) in Candidates(rawTitle, rawArtist))
            {
                string url = "https://lrclib.net/api/search?track_name=" + Uri.EscapeDataString(title) +
                             (artist.Length > 0 ? "&artist_name=" + Uri.EscapeDataString(artist) : "");
                found = Pick(await http.GetStringAsync(url), durationSeconds);
                if (found != null) break;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null; // 인터넷 문제는 기억하지 않고 다음에 다시 찾아본다
        }
        catch (Exception ex) { App.Log(ex); }
        lock (cache) cache[key] = found;
        return found;
    }
    /// <summary>검색 결과 중 시간 맞춤 가사가 있고 곡 길이가 가장 가까운 것을 고른다.</summary>
    static List<Line>? Pick(string json, double duration)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
        string? best = null;
        double bestDiff = double.MaxValue;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (!e.TryGetProperty("syncedLyrics", out var s) || s.ValueKind != JsonValueKind.String) continue;
            double d = e.TryGetProperty("duration", out var dur) && dur.ValueKind == JsonValueKind.Number ? dur.GetDouble() : 0;
            double diff = duration > 1 && d > 0 ? Math.Abs(d - duration) : 1000;
            if (duration > 1 && d > 0 && diff > 8) continue; // 길이가 많이 다르면 다른 버전이다
            if (diff < bestDiff) { bestDiff = diff; best = s.GetString(); }
        }
        return best == null ? null : Parse(best);
    }

    public static List<Line> Parse(string lrc)
    {
        var lines = new List<Line>();
        foreach (var raw in lrc.Split('\n'))
        {
            var matches = Stamp.Matches(raw);
            if (matches.Count == 0) continue;
            string text = Stamp.Replace(raw, "").Trim();
            foreach (Match m in matches)
            {
                double sec = int.Parse(m.Groups[1].Value) * 60 + double.Parse(m.Groups[2].Value.Replace(':', '.'), CultureInfo.InvariantCulture);
                lines.Add(new Line(sec, text));
            }
        }
        lines.Sort((a, b) => a.Time.CompareTo(b.Time));
        return lines;
    }
}
