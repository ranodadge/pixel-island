using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DynamicIsland;

/// <summary>색 고르기(스포이드), 인터넷 끊김 알림, 선반 파일 묶기·이미지 줄이기.</summary>
public partial class IslandWindow
{
    // ───────────────────────── 색 고르기 ─────────────────────────

    bool picking;

    async void PickColor_Click(object sender, RoutedEventArgs e)
    {
        if (picking) return;
        picking = true;
        expanded = false;
        showControl = false;
        CloseTools();
        await Task.Delay(220); // 섬이 접히는 동안 기다렸다가
        var picker = new ColorPickerWindow();
        picker.Closed += (_, _) =>
        {
            picking = false;
            hover = PillHost.IsMouseOver;
            if (picker.Picked is not Color c) return;
            string hex = ColorPickerWindow.Hex(c);
            try { Clipboard.SetText(hex); } catch (Exception ex) { App.Log(ex); }
            ShowToast("\uE91F", hex, $"복사됨 · {c.R}, {c.G}, {c.B}", new SolidColorBrush(c), seconds: 3.2);
        };
        picker.Show();
    }

    // ───────────────────────── 인터넷 끊김 ─────────────────────────

    readonly InternetWatcher internet = new();

    void StartInternetWatch()
    {
        internet.Changed += (online, name) =>
        {
            if (!ThemeStore.Settings.NetworkToasts) return;
            if (online) ShowToast("\uE774", "인터넷 다시 연결됨", name, ChargeBrush, seconds: 3);
            else ShowToast("\uE7BA", "인터넷 연결 끊김", "", LowBatteryBrush, seconds: 4);
        };
        internet.Start();
        Closed += (_, _) => internet.Stop();
    }

    // ───────────────────────── 선반: 묶기·줄이기 ─────────────────────────

    /// <summary>선반에서 만든 파일(zip, 줄인 이미지)을 두는 곳. 선반에서 빠지면 지운다.</summary>
    static string ShelfMadeDir => Path.Combine(ThemeStore.Root, "shelf-files");

    static readonly HashSet<string> Shrinkable = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".webp", ".heic" };

    bool shelfBusy;

    /// <summary>줄일 수 있는 사진인지 (이미 선반이 줄여 만든 파일은 빼서 같은 사진을 거듭 압축하지 않는다).</summary>
    static bool CanShrink(string p) =>
        File.Exists(p) && Shrinkable.Contains(Path.GetExtension(p)) &&
        !p.StartsWith(ShelfMadeDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>선반에서 빠진, 선반이 만든 파일은 지운다 (원래 파일은 건드리지 않는다).</summary>
    void CleanShelfMade()
    {
        try
        {
            if (!Directory.Exists(ShelfMadeDir)) return;
            var keep = new HashSet<string>(shelf, StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.GetFiles(ShelfMadeDir))
                if (!keep.Contains(f)) File.Delete(f);
        }
        catch (Exception ex) { App.Log(ex); }
    }

    void UpdateShelfActions()
    {
        var existing = shelf.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
        ShelfZipBtn.Visibility = existing.Count > 0 && !(existing.Count == 1 && existing[0].EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            ? Visibility.Visible : Visibility.Collapsed;
        ShelfShrinkBtn.Visibility = existing.Any(CanShrink) ? Visibility.Visible : Visibility.Collapsed;
        ShelfActions.Visibility = ShelfZipBtn.Visibility == Visibility.Visible || ShelfShrinkBtn.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
    }

    static string UniquePath(string folder, string name)
    {
        string path = Path.Combine(folder, name);
        string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{stem} ({i}){ext}");
        return path;
    }

    static string SafeName(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    static string Size(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024:0.0}MB" : $"{Math.Max(1, bytes / 1024)}KB";

    async void ShelfZip_Click(object sender, RoutedEventArgs e)
    {
        if (shelfBusy) return;
        var items = shelf.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
        if (items.Count == 0) return;
        shelfBusy = true;
        ShelfSub.Text = "묶는 중…";
        string name = items.Count == 1
            ? SafeName(Path.GetFileNameWithoutExtension(items[0].TrimEnd('\\'))) + ".zip"
            : $"선반 묶음 {DateTime.Now:yyyy-MM-dd HHmmss}.zip";
        string? zip = null;
        try
        {
            zip = await Task.Run(() =>
            {
                Directory.CreateDirectory(ShelfMadeDir);
                string target = UniquePath(ShelfMadeDir, name);
                using var archive = ZipFile.Open(target, ZipArchiveMode.Create);
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string Entry(string n)
                {
                    string stem = Path.GetFileNameWithoutExtension(n), ext = Path.GetExtension(n), result = n;
                    for (int i = 2; !used.Add(result); i++) result = $"{stem} ({i}){ext}";
                    return result;
                }
                foreach (var item in items)
                {
                    if (File.Exists(item))
                        archive.CreateEntryFromFile(item, Entry(Path.GetFileName(item)), CompressionLevel.Optimal);
                    else
                    {
                        string root = Entry(Path.GetFileName(item.TrimEnd('\\')));
                        foreach (var f in Directory.EnumerateFiles(item, "*", SearchOption.AllDirectories))
                            archive.CreateEntryFromFile(f, root + "/" + Path.GetRelativePath(item, f).Replace('\\', '/'), CompressionLevel.Optimal);
                    }
                }
                return target;
            });
        }
        catch (Exception ex) { App.Log(ex); }
        shelfBusy = false;
        if (zip == null || !File.Exists(zip))
        {
            ShelfSub.Text = "묶지 못했어요";
            return;
        }
        shelf.Add(zip);
        SaveShelf();
        RenderShelf();
        ShelfSub.Text = $"{Path.GetFileName(zip)} · {Size(new FileInfo(zip).Length)}";
        Stage.React("hello");
    }

    async void ShelfShrink_Click(object sender, RoutedEventArgs e)
    {
        if (shelfBusy) return;
        var images = shelf.Where(CanShrink).ToList();
        if (images.Count == 0) return;
        shelfBusy = true;
        ShelfSub.Text = "줄이는 중…";
        var results = await Task.Run(() => images.Select(p => (from: p, to: ShrinkImage(p))).ToList());
        shelfBusy = false;

        long before = 0, after = 0;
        int done = 0;
        foreach (var (from, to) in results)
        {
            if (to == null) continue;
            int at = shelf.FindIndex(p => string.Equals(p, from, StringComparison.OrdinalIgnoreCase));
            if (at < 0) continue;
            shelf[at] = to; // 원본 파일은 그대로 두고, 선반에는 줄인 파일을 담는다
            before += new FileInfo(from).Length;
            after += new FileInfo(to).Length;
            done++;
        }
        SaveShelf();
        RenderShelf();
        ShelfSub.Text = done > 0 ? $"{done}개 줄임 · {Size(before)} → {Size(after)}" : "이미 충분히 작아요";
    }

    /// <summary>긴 변 1920px 이하로 줄이고 JPEG(투명한 PNG는 PNG)로 다시 저장한다. 더 작아지지 않으면 null.</summary>
    static string? ShrinkImage(string path)
    {
        try
        {
            const int MaxSide = 1920;
            BitmapSource src;
            using (var fs = File.OpenRead(path))
            {
                var frame = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                src = frame;
            }
            double scale = Math.Min(1.0, (double)MaxSide / Math.Max(src.PixelWidth, src.PixelHeight));
            BitmapSource output = scale < 1 ? new TransformedBitmap(src, new ScaleTransform(scale, scale)) : src;

            bool alpha = src.Format.Masks.Count == 4 || src.Format == PixelFormats.Bgra32 || src.Format == PixelFormats.Pbgra32 || src.Format == PixelFormats.Rgba64;
            bool png = alpha && Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase);
            BitmapEncoder encoder = png ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 85 };
            if (!png && output.Format != PixelFormats.Bgr24 && output.Format != PixelFormats.Bgr32)
                output = new FormatConvertedBitmap(output, PixelFormats.Bgr24, null, 0);
            encoder.Frames.Add(BitmapFrame.Create(output));

            Directory.CreateDirectory(ShelfMadeDir);
            string target = UniquePath(ShelfMadeDir, $"{SafeName(Path.GetFileNameWithoutExtension(path))} (작게){(png ? ".png" : ".jpg")}");
            using (var outFs = File.Create(target)) encoder.Save(outFs);
            if (new FileInfo(target).Length >= new FileInfo(path).Length)
            {
                File.Delete(target);
                return null;
            }
            return target;
        }
        catch (Exception ex) { App.Log(ex); return null; }
    }
}
