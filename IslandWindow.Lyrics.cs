using System.Windows;

namespace DynamicIsland;

/// <summary>재생 중인 곡의 가사를 찾아, 지금 부르는 한 줄을 접힌 섬과 음악 화면에 보여 준다.</summary>
public partial class IslandWindow
{
    List<LyricsService.Line>? lyrics;
    string lyricsKey = "", lyricLine = "", compactTitle = "";
    int lyricsVersion;

    bool HasLyrics => lyrics is { Count: > 0 } && ThemeStore.Settings.ShowLyrics;
    double MediaHeight => HasLyrics ? 180 : 156;

    async void RequestLyrics()
    {
        string key = media.Title + "|" + media.Artist;
        if (key == lyricsKey) return;
        lyricsKey = key;
        lyrics = null;
        lyricLine = "";
        int v = ++lyricsVersion;
        layoutDirty = true;
        if (!ThemeStore.Settings.ShowLyrics || media.Title.Length == 0) return;

        await Task.Delay(400); // 곡 길이 정보가 조금 늦게 오는 앱이 있다
        if (v != lyricsVersion) return;
        var found = await LyricsService.FindAsync(media.Title, media.Artist, media.Duration.TotalSeconds);
        if (v != lyricsVersion) return;
        lyrics = found;
        layoutDirty = true;
    }

    /// <summary>매 프레임: 지금 재생 위치에 맞는 가사 줄과 접힌 섬 제목을 고른다.</summary>
    void TickLyrics()
    {
        string line = "";
        if (HasLyrics && HasMedia)
        {
            double pos = media.CurrentPosition.TotalSeconds + 0.2;
            var list = lyrics!;
            int lo = 0, hi = list.Count - 1, found = -1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (list[mid].Time <= pos) { found = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            if (found >= 0) line = list[found].Text.Length > 0 ? list[found].Text : "♪";
        }
        if (line != lyricLine)
        {
            lyricLine = line;
            LyricText.Text = line;
        }
        var lyricVis = HasLyrics ? Visibility.Visible : Visibility.Collapsed;
        if (LyricText.Visibility != lyricVis)
        {
            LyricText.Visibility = lyricVis;
            MediaLayer.Height = MediaHeight;
        }

        // 접힌 섬: 가사가 있으면 지금 부르는 줄, 아니면 곡 제목
        string title = media.IsPlaying && lyricLine.Length > 0 ? lyricLine : media.Title;
        if (title != compactTitle)
        {
            compactTitle = title;
            CompactTitle.Text = title;
        }
    }
}
