using System.Net.Http;
using System.Text.Json;

namespace DynamicIsland;

/// <summary>
/// 테마 갤러리: GitHub 저장소의 gallery 폴더에 모아 둔 테마를 앱 안에서 받아 쓴다.
/// 공유는 GitHub 이슈로 받는다 (테마 JSON을 붙여 올리면 확인한 뒤 갤러리에 넣는다).
/// </summary>
public static class ThemeGallery
{
    public const string Repo = "ranodadge/pixel-island";
    // 개발·확인용: 환경 변수 DYNAMICISLAND_GALLERY 로 다른 주소(예: 로컬 서버)의 갤러리를 쓸 수 있다
    static readonly string RawRoot = Environment.GetEnvironmentVariable("DYNAMICISLAND_GALLERY") ?? "https://raw.githubusercontent.com/" + Repo + "/main/gallery/";
    public const string FolderPage = "https://github.com/" + Repo + "/tree/main/gallery";

    public sealed class Entry
    {
        public string File { get; set; } = "";
        public string Name { get; set; } = "";
        public string Author { get; set; } = "";
        public string Description { get; set; } = "";
        public Theme? Preview { get; set; }
    }

    static readonly HttpClient http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("PixelIsland-Gallery");
        return c;
    }

    /// <summary>갤러리 목록과 각 테마를 받아 온다 (미리보기 색을 보여 주려고 테마 내용까지 함께).</summary>
    public static async Task<List<Entry>> FetchAsync()
    {
        string index = await http.GetStringAsync(RawRoot + "index.json?t=" + DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute);
        var entries = JsonSerializer.Deserialize<List<Entry>>(index, Json.Options) ?? new();
        entries = entries.Where(e => SafeFile(e.File)).Take(100).ToList();
        await Task.WhenAll(entries.Select(async e =>
        {
            try { e.Preview = Parse(await http.GetStringAsync(RawRoot + Uri.EscapeDataString(e.File))); }
            catch { e.Preview = null; }
        }));
        return entries.Where(e => e.Preview != null).ToList();
    }

    /// <summary>갤러리 파일 이름은 gallery 폴더 안의 .json 만 허용한다.</summary>
    static bool SafeFile(string f) =>
        f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && f.IndexOfAny(new[] { '/', '\\', ':', '?', '#' }) < 0 && !f.Contains("..");

    /// <summary>받아 온 테마를 쓸 수 있게 다듬는다: 새 ID, 이 PC에 없는 이미지 캐릭터는 뺀다.</summary>
    public static Theme? Parse(string json)
    {
        var t = JsonSerializer.Deserialize<Theme>(json, Json.Options);
        if (t == null) return null;
        t.Id = Guid.NewGuid().ToString("N");
        t.Characters.RemoveAll(c => c.Kind == "Image");
        if (t.Characters.Count > 8) t.Characters.RemoveRange(8, t.Characters.Count - 8);
        if (string.IsNullOrWhiteSpace(t.Name)) t.Name = "갤러리 테마";
        if (t.Name.Length > 40) t.Name = t.Name[..40];
        return t;
    }

    /// <summary>공유용 JSON: 사진으로 만든 캐릭터(이 PC의 이미지 파일을 가리킴)는 빼고 내보낸다.</summary>
    public static (string json, int skipped) ShareJson(Theme theme)
    {
        var copy = theme.Clone();
        int skipped = copy.Characters.RemoveAll(c => c.Kind == "Image");
        foreach (var c in copy.Characters) c.ImagePath = null;
        return (JsonSerializer.Serialize(copy, Json.Options), skipped);
    }

    public static string ShareIssueUrl(string themeName) =>
        $"https://github.com/{Repo}/issues/new?labels=theme&title=" + Uri.EscapeDataString("테마 공유: " + themeName) +
        "&body=" + Uri.EscapeDataString(
            "갤러리에 올리고 싶은 테마예요.\n\n" +
            "- 테마 이름: " + themeName + "\n" +
            "- 만든 사람(표시될 이름): \n" +
            "- 한 줄 소개: \n\n" +
            "테마 내용 (앱이 클립보드에 복사해 두었어요. 아래 칸 안에 Ctrl+V로 붙여 넣어 주세요):\n\n```json\n\n```\n");
}
