using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace DynamicIsland;

/// <summary>
/// 화면 캡처 미리보기: Win+Shift+S(캡처 도구) 등으로 화면을 찍으면 섬에 썸네일이 잠깐 뜬다.
/// 누르면 열고, 끌면 다른 창으로 옮기고, 저장하거나 선반에 담을 수 있다.
/// </summary>
public partial class IslandWindow
{
    /// <summary>클립보드에 이미지를 넣은 프로그램이 이 중 하나면 화면 캡처로 본다.</summary>
    static readonly string[] CaptureApps = { "screenclippinghost", "snippingtool", "screensketch", "sharex", "greenshot", "lightshot", "picpick" };

    static string ScreenshotsFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
    static string CaptureTemp => Path.Combine(Path.GetTempPath(), "DynamicIsland-captures");

    double captureLeft;
    string? captureFile;     // 끌기·열기에 쓰는 파일 (저장된 곳이 있으면 그 파일, 없으면 임시 파일)
    bool captureSaved;
    DateTime captureAt;
    Point capturePress;
    bool capturePressed;
    string clipOwner = "";

    [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    /// <summary>클립보드 변경 알림을 받은 순간의 주인 프로그램 이름 (나중에 읽으면 바뀌어 있을 수 있다).</summary>
    static string ClipboardOwnerName()
    {
        try
        {
            var owner = GetClipboardOwner();
            if (owner == IntPtr.Zero) return "";
            GetWindowThreadProcessId(owner, out uint pid);
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName.ToLowerInvariant();
        }
        catch { return ""; }
    }

    static bool IsCaptureApp(string owner) => CaptureApps.Any(owner.Contains);

    /// <summary>
    /// 방금 클립보드에 들어온 이미지가 화면 캡처인지. 윈도우 11 캡처 도구(Win+Shift+S)는 주인 창 없이 클립보드를 채우므로,
    /// 주인이 없을 땐 캡처 도구가 사진\Screenshots에 새 파일을 자동 저장하는지(기본 설정) 잠깐 지켜본다.
    /// </summary>
    static async Task<bool> IsScreenCaptureAsync(string owner)
    {
        if (IsCaptureApp(owner)) return true;
        if (owner.Length > 0) return false; // 다른 앱(브라우저 이미지 복사 등)이 넣은 그림
        var at = DateTime.Now;
        for (int i = 0; i < 8; i++)
        {
            if (RecentAutoSaved(at) != null) return true;
            await Task.Delay(250);
        }
        return false;
    }

    /// <summary>캡처 미리보기가 대신하는 캡처 도구의 "클립보드에 복사됨" 알림인지.</summary>
    public static bool IsSnipToast(IslandNotification n) =>
        ThemeStore.Settings.CapturePreview &&
        (n.App.Contains("캡처 도구") || n.App.Contains("Snipping", StringComparison.OrdinalIgnoreCase)) &&
        ((n.Title + n.Body).Contains("클립보드") || (n.Title + n.Body).Contains("clipboard", StringComparison.OrdinalIgnoreCase));

    static void CleanCaptureTemp()
    {
        try
        {
            if (!Directory.Exists(CaptureTemp)) return;
            foreach (var f in Directory.GetFiles(CaptureTemp))
                if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-1)) File.Delete(f);
        }
        catch { }
    }

    void ShowCapture(byte[] png, int width, int height)
    {
        try
        {
            // 캡처 도구가 사진 폴더에 이미 자동 저장했으면 그 파일을 쓴다
            captureAt = DateTime.Now;
            captureFile = RecentAutoSaved(captureAt);
            captureSaved = captureFile != null;
            if (captureFile == null)
            {
                CleanCaptureTemp(); // 하루 지난 임시 캡처는 지운다
                Directory.CreateDirectory(CaptureTemp);
                captureFile = Path.Combine(CaptureTemp, $"캡처 {DateTime.Now:yyyy-MM-dd HHmmss}.png");
                File.WriteAllBytes(captureFile, png);
            }

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 320;
            bmp.StreamSource = new MemoryStream(png);
            bmp.EndInit();
            bmp.Freeze();
            CaptureBrush.ImageSource = bmp;
            UpdateCaptureInfo(width, height);
            captureLeft = 6;
            Stage.React("hello");
        }
        catch (Exception ex) { App.Log(ex); }
    }

    void UpdateCaptureInfo(int width, int height)
    {
        CaptureInfo.Text = $"{width}×{height} · " + (captureSaved ? "복사·저장됨" : "클립보드에 복사됨");
        CaptureInfo.ToolTip = captureSaved ? "클립보드에 복사됐고, 사진\\Screenshots 폴더에 저장됐어요" : "클립보드에 복사됐어요. 저장을 누르면 사진\\Screenshots 폴더에 저장해요";
        CaptureSave.Content = captureSaved ? "폴더에서 보기" : "저장";
    }

    /// <summary>캡처 도구가 사진\Screenshots에 스스로 저장한 파일 (캡처 순간 앞뒤 몇 초 안에 생긴 것).</summary>
    static string? RecentAutoSaved(DateTime at)
    {
        try
        {
            if (!Directory.Exists(ScreenshotsFolder)) return null;
            var newest = new DirectoryInfo(ScreenshotsFolder).GetFiles("*.png").OrderByDescending(f => f.CreationTime).FirstOrDefault();
            return newest != null && newest.CreationTime > at.AddSeconds(-5) ? newest.FullName : null;
        }
        catch { return null; }
    }

    /// <summary>아직 임시 파일이면 사진\Screenshots로 옮겨 저장한다.</summary>
    string? SaveCapture()
    {
        if (captureFile == null) return null;
        if (captureSaved) return captureFile;
        if (RecentAutoSaved(captureAt) is string auto) // 캡처 도구가 조금 늦게 저장한 경우 — 같은 그림을 또 만들지 않는다
        {
            captureFile = auto;
            captureSaved = true;
            return auto;
        }
        try
        {
            Directory.CreateDirectory(ScreenshotsFolder);
            string target = Path.Combine(ScreenshotsFolder, Path.GetFileName(captureFile));
            File.Copy(captureFile, target, true);
            captureFile = target;
            captureSaved = true;
            return target;
        }
        catch (Exception ex) { App.Log(ex); return null; }
    }

    void CaptureSave_Click(object sender, RoutedEventArgs e)
    {
        bool wasSaved = captureSaved;
        var path = SaveCapture();
        if (path == null) return;
        if (wasSaved)
        {
            try { Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { }
            captureLeft = 0;
        }
        else
        {
            CaptureInfo.Text = "사진\\Screenshots에 저장했어요";
            CaptureInfo.ToolTip = null;
            CaptureSave.Content = "폴더에서 보기";
            captureLeft = Math.Max(captureLeft, 3);
        }
    }

    void CaptureShelf_Click(object sender, RoutedEventArgs e)
    {
        var path = SaveCapture();
        if (path == null) return;
        if (!shelf.Contains(path, StringComparer.OrdinalIgnoreCase)) shelf.Add(path);
        SaveShelf();
        captureLeft = 0;
        OpenTool("shelf");
    }

    void CaptureClose_Click(object sender, RoutedEventArgs e) => captureLeft = 0;

    void CaptureThumb_Down(object sender, MouseButtonEventArgs e)
    {
        capturePress = e.GetPosition(this);
        capturePressed = true;
        e.Handled = true;
    }

    void CaptureThumb_Move(object sender, MouseEventArgs e)
    {
        if (!capturePressed || e.LeftButton != MouseButtonState.Pressed || captureFile == null) return;
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - capturePress.X) < 5 && Math.Abs(p.Y - capturePress.Y) < 5) return;
        capturePressed = false;
        DragFileOut(captureFile);
        captureLeft = 0;
    }

    void CaptureThumb_Up(object sender, MouseButtonEventArgs e)
    {
        if (!capturePressed) return;
        capturePressed = false;
        if (captureFile == null) return;
        try { Process.Start(new ProcessStartInfo(captureFile) { UseShellExecute = true }); } catch (Exception ex) { App.Log(ex); }
        captureLeft = 0;
        e.Handled = true;
    }
}
