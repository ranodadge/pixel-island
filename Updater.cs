using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace DynamicIsland;

/// <summary>
/// GitHub 릴리스에서 새 버전을 확인하고, 있으면 설치파일을 내려받아 조용히 설치한다.
///  · 앱이 켜질 때마다 한 번, 켜 둔 채로 하루가 지나면 또 한 번 확인한다.
///  · 내려받은 설치파일은 GitHub가 알려 준 크기와 SHA-256 값이 맞을 때만 실행한다.
///  · 설치파일이 지금 앱을 끄고, 새 버전으로 바꾼 뒤, 다시 켠다 (Installer.RunInstall).
/// 보내는 것은 GitHub에 "최신 릴리스가 뭐냐"는 요청뿐이고, 사용자 정보는 보내지 않는다.
/// </summary>
public static class Updater
{
    const string Repo = "ranodadge/pixel-island";
    const string AssetName = "DynamicIslandSetup.exe";
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases";

    public sealed record Release(Version Version, string Tag, string Url, long Size, string? Sha256, string Notes);

    static readonly HttpClient http = CreateClient();
    static int busy;

    /// <summary>개발·확인용: --pretend-version 0.9.0 으로 "지금 버전"을 낮춰서 업데이트 과정을 시험한다.</summary>
    public static Version? Pretend;

    public static Version Current
    {
        get
        {
            if (Pretend != null) return Pretend;
            var v = typeof(Updater).Assembly.GetName().Version ?? new Version(1, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    public static string CurrentText => $"v{Current.ToString(3)}";

    /// <summary>편집기에 보여 줄 마지막 확인 결과.</summary>
    public static string Status { get; private set; } = "";
    /// <summary>찾아 둔 새 버전 (없으면 null).</summary>
    public static Release? Available { get; private set; }
    public static event Action? StatusChanged;

    /// <summary>새 버전을 찾았을 때(자동 업데이트가 꺼져 있으면 알리기만 한다).</summary>
    public static event Action<Release>? Found;
    /// <summary>설치를 시작하기 직전 — 섬에서 "업데이트 중" 알림을 보여 줄 시간을 준다.</summary>
    public static event Action<Release>? Installing;

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("DynamicIsland-Updater");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    static void SetStatus(string text)
    {
        Status = text;
        StatusChanged?.Invoke();
    }

    /// <summary>하루가 지났으면 확인한다.</summary>
    public static bool Due =>
        ThemeStore.Settings.LastUpdateCheck is not DateTime last || DateTime.Now - last > TimeSpan.FromHours(23);

    /// <summary>
    /// 최신 릴리스를 확인한다. install=true면 새 버전을 내려받아 설치까지 한다
    /// (설치가 시작되면 이 앱은 곧 꺼지고 새 버전이 켜진다).
    /// </summary>
    public static async Task<Release?> CheckAsync(bool install, Func<bool>? canRestartNow = null)
    {
        if (Interlocked.Exchange(ref busy, 1) == 1) return null;
        try
        {
            SetStatus("확인 중…");
            var latest = await FetchLatestAsync();
            ThemeStore.Settings.LastUpdateCheck = DateTime.Now;
            ThemeStore.SaveSettings();

            if (latest == null) { SetStatus("아직 올라온 릴리스가 없어요"); return null; }
            if (latest.Version <= Current) { Available = null; SetStatus($"최신 버전이에요 ({CurrentText}) · {DateTime.Now:M/d HH:mm} 확인"); return null; }

            Available = latest;
            SetStatus($"새 버전 v{latest.Version.ToString(3)}이 있어요");
            Found?.Invoke(latest);
            if (!install) return latest;

            // 사용자가 섬을 쓰는 중이면(입력·연결 중 등) 끝날 때까지 기다렸다가 다시 켠다
            for (int i = 0; canRestartNow != null && !canRestartNow() && i < 60; i++)
                await Task.Delay(TimeSpan.FromSeconds(10));

            SetStatus($"v{latest.Version.ToString(3)} 내려받는 중…");
            string setup = await DownloadAsync(latest);
            try { File.WriteAllText(Path.Combine(ThemeStore.Root, "release-notes.md"), $"v{latest.Version.ToString(3)}\n{latest.Notes}"); } catch { }
            SetStatus($"v{latest.Version.ToString(3)} 설치 중…");
            Installing?.Invoke(latest);
            await Task.Delay(TimeSpan.FromSeconds(2.5)); // "업데이트 중" 알림이 보이도록
            Process.Start(new ProcessStartInfo(setup, $"--install --quiet --updated")
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(setup)!,
            });
            return latest;
        }
        catch (Exception ex)
        {
            App.Log(ex);
            SetStatus(ex is HttpRequestException or TaskCanceledException
                ? "인터넷에 연결할 수 없어 확인하지 못했어요"
                : "업데이트하지 못했어요: " + ex.Message);
            return null;
        }
        finally { Interlocked.Exchange(ref busy, 0); }
    }

    /// <summary>그 버전의 릴리스 메모(마크다운). 업데이트 전에 받아 둔 것이 있으면 그것을, 없으면 GitHub에서 받는다.</summary>
    public static async Task<string?> NotesAsync(Version version)
    {
        string saved = Path.Combine(ThemeStore.Root, "release-notes.md");
        try
        {
            if (File.Exists(saved))
            {
                var lines = await File.ReadAllLinesAsync(saved);
                if (lines.Length > 0 && lines[0] == "v" + version.ToString(3)) return string.Join("\n", lines.Skip(1));
            }
        }
        catch { }
        try
        {
            using var response = await http.GetAsync($"https://api.github.com/repos/{Repo}/releases/tags/v{version.ToString(3)}");
            if (!response.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            string body = doc.RootElement.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            try { await File.WriteAllTextAsync(saved, $"v{version.ToString(3)}\n{body}"); } catch { }
            return body;
        }
        catch (Exception ex) { App.Log(ex); return null; }
    }

    static async Task<Release?> FetchLatestAsync()
    {
        using var response = await http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) return null;

        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return null;
        version = new Version(version.Major, version.Minor, Math.Max(0, version.Build));

        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != AssetName) continue;
            string? sha = asset.TryGetProperty("digest", out var d) && d.GetString() is string s && s.StartsWith("sha256:")
                ? s["sha256:".Length..] : null;
            return new Release(version, tag,
                asset.GetProperty("browser_download_url").GetString()!,
                asset.GetProperty("size").GetInt64(), sha,
                root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "");
        }
        return null; // 설치파일이 아직 안 붙은 릴리스
    }

    static async Task<string> DownloadAsync(Release r)
    {
        // 이름에 Setup이 들어가야 설치파일로 동작한다. 지난번 업데이트 때 남은 파일은 이때 치운다.
        string folder = Path.Combine(Path.GetTempPath(), "DynamicIsland-update");
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch { }
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, AssetName);

        using (var response = await http.GetAsync(r.Url, HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            await using var file = File.Create(path);
            await response.Content.CopyToAsync(file);
        }

        var info = new FileInfo(path);
        if (info.Length != r.Size) throw new InvalidDataException("내려받은 파일 크기가 맞지 않아요");
        if (r.Sha256 != null)
        {
            await using var check = File.OpenRead(path);
            string actual = Convert.ToHexString(await SHA256.HashDataAsync(check));
            if (!actual.Equals(r.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(path);
                throw new InvalidDataException("내려받은 파일이 올라온 파일과 달라요 (SHA-256 불일치)");
            }
        }
        return path;
    }

    /// <summary>예전 업데이트 때 내려받은 설치파일을 치운다 (업데이트로 새로 켜진 뒤에 부른다).</summary>
    public static void CleanUp()
    {
        try
        {
            string folder = Path.Combine(Path.GetTempPath(), "DynamicIsland-update");
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
        catch { } // 설치파일이 아직 끝나지 않았으면 다음에 지운다
    }
}
