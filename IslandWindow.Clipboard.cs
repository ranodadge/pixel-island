using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DynamicIsland;

/// <summary>
/// 클립보드 기록: 복사한 글·이미지·파일을 최근 것부터 기억해 두고, 누르면 다시 복사한다.
/// 메모리에만 두며 파일로 저장하지 않는다. 비밀번호 관리자처럼 "기록하지 말라"고 표시한 내용은 건너뛴다.
/// </summary>
public partial class IslandWindow
{
    const int WM_CLIPBOARDUPDATE = 0x031D, MaxClips = 25, MaxImageClips = 4;

    sealed class ClipItem
    {
        public string Kind = "Text";      // Text, Image, Files
        public string Text = "";
        public byte[]? Png;               // 이미지 원본(압축해서 보관)
        public ImageSource? Thumb;
        public int Width, Height;
        public string[] Files = Array.Empty<string>();
        public DateTime Time = DateTime.Now;
        public string Key => Kind == "Image" ? "img:" + Png?.Length + ":" + Text : Kind + ":" + Text;
    }

    readonly List<ClipItem> clips = new();
    bool clipOpen, clipReading;
    long ignoreClipboardUntil;
    double clipHeight = 220;

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    void StartClipboardWatch()
    {
        HwndSource.FromHwnd(hwnd)?.AddHook(ClipboardHook);
        AddClipboardFormatListener(hwnd);
        Closed += (_, _) => RemoveClipboardFormatListener(hwnd);
    }

    IntPtr ClipboardHook(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE && (ThemeStore.Settings.ClipboardHistory || ThemeStore.Settings.CapturePreview) &&
            Environment.TickCount64 > ignoreClipboardUntil && !clipReading)
        {
            clipReading = true;
            clipOwner = ClipboardOwnerName(); // 누가 넣었는지는 지금 읽어야 정확하다
            // 복사한 앱이 클립보드를 다 채울 시간을 조금 준 뒤에 읽는다
            Dispatcher.BeginInvoke(DispatcherPriority.Background, ReadClipboard);
        }
        return IntPtr.Zero;
    }

    async void ReadClipboard()
    {
        try
        {
            await Task.Delay(60);
            ClipItem? item = null;
            for (int attempt = 0; attempt < 4 && item == null; attempt++)
            {
                try { item = Capture(); break; }
                catch (COMException) { await Task.Delay(80); } // 다른 앱이 클립보드를 잡고 있음
            }
            if (item == null) return;
            if (item.Kind == "Image" && item.Png != null && ThemeStore.Settings.CapturePreview && await IsScreenCaptureAsync(clipOwner))
                ShowCapture(item.Png, item.Width, item.Height);
            if (!ThemeStore.Settings.ClipboardHistory) return;
            clips.RemoveAll(c => c.Key == item.Key);
            clips.Insert(0, item);
            while (clips.Count > MaxClips) clips.RemoveAt(clips.Count - 1);
            var images = clips.Where(c => c.Kind == "Image").Skip(MaxImageClips).ToList();
            foreach (var old in images) clips.Remove(old);
            UpdateClipTile();
            if (clipOpen) RenderClips();
        }
        catch (Exception ex) { App.Log(ex); }
        finally { clipReading = false; }
    }

    static ClipItem? Capture()
    {
        var data = Clipboard.GetDataObject();
        if (data == null) return null;

        // 기록하지 말아 달라는 표시 (비밀번호 관리자, 윈도우 클립보드 기록 제외 등)
        if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") || data.GetDataPresent("Clipboard Viewer Ignore")) return null;
        if (data.GetDataPresent("CanIncludeInClipboardHistory") && data.GetData("CanIncludeInClipboardHistory") is MemoryStream ms &&
            ms.Length >= 4 && BitConverter.ToInt32(ms.ToArray(), 0) == 0) return null;

        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            return new ClipItem
            {
                Kind = "Files", Files = files,
                Text = files.Length == 1 ? Path.GetFileName(files[0]) : $"파일 {files.Length}개: " + string.Join(", ", files.Take(3).Select(Path.GetFileName)),
            };

        if (data.GetDataPresent(DataFormats.UnicodeText) && data.GetData(DataFormats.UnicodeText) is string text && text.Trim().Length > 0)
            return new ClipItem { Kind = "Text", Text = text.Length > 200_000 ? text[..200_000] : text };

        if (data.GetDataPresent(DataFormats.Bitmap) && Clipboard.GetImage() is BitmapSource bmp && bmp.PixelWidth * bmp.PixelHeight <= 8000 * 8000)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var png = new MemoryStream();
            encoder.Save(png);
            double scale = Math.Min(1, 120.0 / Math.Max(bmp.PixelWidth, bmp.PixelHeight));
            var thumb = new TransformedBitmap(bmp, new ScaleTransform(scale, scale));
            var frozen = new WriteableBitmap(thumb);
            frozen.Freeze();
            return new ClipItem { Kind = "Image", Png = png.ToArray(), Thumb = frozen, Text = $"이미지 {bmp.PixelWidth}×{bmp.PixelHeight}", Width = bmp.PixelWidth, Height = bmp.PixelHeight };
        }
        return null;
    }

    void ClipTile_Click(object sender, RoutedEventArgs e) => OpenTool("clip");

    void ClipClear_Click(object sender, RoutedEventArgs e)
    {
        clips.Clear();
        UpdateClipTile();
        RenderClips();
    }

    void UpdateClipTile() => ClipTileText.Text = clips.Count > 0 ? $"클립보드 {clips.Count}" : "클립보드";

    void CopyBack(ClipItem item)
    {
        ignoreClipboardUntil = Environment.TickCount64 + 600; // 우리가 넣은 건 다시 기록하지 않는다
        try
        {
            switch (item.Kind)
            {
                case "Files":
                    var list = new System.Collections.Specialized.StringCollection();
                    list.AddRange(item.Files);
                    Clipboard.SetFileDropList(list);
                    break;
                case "Image" when item.Png != null:
                    var decoder = new PngBitmapDecoder(new MemoryStream(item.Png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    Clipboard.SetImage(decoder.Frames[0]);
                    break;
                default:
                    Clipboard.SetText(item.Text);
                    break;
            }
            item.Time = DateTime.Now;
            clips.Remove(item);
            clips.Insert(0, item);
            RenderClips();
            ClipNote.Text = "복사했어요. 붙여넣기(Ctrl+V) 하면 돼요.";
        }
        catch (Exception ex)
        {
            App.Log(ex);
            ClipNote.Text = "다른 앱이 클립보드를 쓰고 있어요. 잠시 뒤 다시 눌러 주세요.";
        }
    }

    static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        return d.TotalSeconds < 60 ? "방금" : d.TotalMinutes < 60 ? $"{(int)d.TotalMinutes}분 전" : d.TotalHours < 24 ? $"{(int)d.TotalHours}시간 전" : t.ToString("M/d");
    }

    void RenderClips()
    {
        ClipItems.Children.Clear();
        foreach (var item in clips.ToList())
        {
            var row = new Grid { MinHeight = 40, Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 1, 0, 1) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var bg = new Border { CornerRadius = new CornerRadius(10), Opacity = 0 };
            bg.SetResourceReference(Border.BackgroundProperty, "TrackBrush");
            Grid.SetColumnSpan(bg, 4);
            row.Children.Add(bg);

            FrameworkElement lead;
            if (item.Kind == "Image" && item.Thumb != null)
                lead = new Border
                {
                    Width = 32, Height = 26, CornerRadius = new CornerRadius(5),
                    Background = new ImageBrush(item.Thumb) { Stretch = Stretch.UniformToFill },
                };
            else
            {
                var glyph = new TextBlock
                {
                    Text = item.Kind == "Files" ? "" : "", FontFamily = IconFont, FontSize = 14,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                };
                glyph.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
                lead = glyph;
            }
            lead.HorizontalAlignment = HorizontalAlignment.Center;
            lead.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(lead);

            string preview = string.Join(" ", item.Text.Split(new[] { '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
            if (preview.Length > 240) preview = preview[..240];
            var text = new TextBlock
            {
                Text = preview, FontSize = 12, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 34, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 4, 8, 4),
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            var when = new TextBlock { Text = Ago(item.Time), FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            when.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
            Grid.SetColumn(when, 2);
            row.Children.Add(when);

            var remove = new Button
            {
                Style = (Style)FindResource("IconBtn"), Content = "", FontSize = 8, Width = 22, Height = 22, Margin = new Thickness(0, 0, 4, 0),
                ToolTip = "기록에서 지우기",
            };
            System.Windows.Automation.AutomationProperties.SetName(remove, "클립보드 기록에서 지우기");
            var captured = item;
            remove.Click += (_, e) =>
            {
                clips.Remove(captured);
                UpdateClipTile();
                RenderClips();
                e.Handled = true;
            };
            Grid.SetColumn(remove, 3);
            row.Children.Add(remove);

            row.MouseEnter += (_, _) => bg.Opacity = 1;
            row.MouseLeave += (_, _) => bg.Opacity = 0;
            row.MouseLeftButtonUp += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject d && IsInside(d, remove)) return;
                CopyBack(captured);
            };
            System.Windows.Automation.AutomationProperties.SetName(row, "다시 복사: " + (preview.Length > 40 ? preview[..40] : preview));
            ClipItems.Children.Add(row);
        }

        bool on = ThemeStore.Settings.ClipboardHistory;
        if (clips.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = on ? "아직 복사한 게 없어요. Ctrl+C로 복사하면 여기에 쌓여요." : "클립보드 기록이 꺼져 있어요 (꾸미기 → 앱 설정에서 켤 수 있어요).",
                FontSize = 12, Margin = new Thickness(6, 14, 6, 14), TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center,
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
            ClipItems.Children.Add(empty);
        }
        ClipSub.Text = clips.Count > 0 ? $"{clips.Count}개" : "";
        ClipNote.Text = "누르면 다시 복사돼요. 기록은 메모리에만 있어서 앱을 끄면 사라져요.";
        ClipScroll.ScrollToTop();
    }
}
