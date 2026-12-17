using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DynamicIsland;

/// <summary>
/// 파일 선반: 파일을 섬으로 끌어오면 잠시 담아 두고, 다른 창으로 끌어가면 꺼낸다.
/// 파일 자체는 옮기지 않고 위치만 기억한다 (%AppData%\DynamicIsland\shelf.json).
/// </summary>
public partial class IslandWindow
{
    static string ShelfPath => Path.Combine(ThemeStore.Root, "shelf.json");
    static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico", ".tif", ".tiff" };

    readonly List<string> shelf = LoadShelf();
    readonly Dictionary<string, ImageSource?> shelfIcons = new();
    bool shelfOpen, draggingOut;
    double shelfHeight = 200, dragSeenAt = -10;
    Point dragStart;

    bool DragHovering => Now - dragSeenAt < 1.0;

    static List<string> LoadShelf()
    {
        try { return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(ShelfPath)) ?? new(); }
        catch { return new(); }
    }

    void SaveShelf()
    {
        try { File.WriteAllText(ShelfPath, JsonSerializer.Serialize(shelf)); } catch { }
        CleanShelfMade();
        UpdateShelfTile();
    }

    void UpdateShelfTile() => ShelfTileText.Text = shelf.Count > 0 ? $"선반 {shelf.Count}" : "선반";

    void ShelfTile_Click(object sender, RoutedEventArgs e) => OpenTool("shelf");

    void ShelfClear_Click(object sender, RoutedEventArgs e)
    {
        shelf.Clear();
        SaveShelf();
        RenderShelf();
    }

    // ───────────────────────── 끌어다 놓기 ─────────────────────────

    /// <summary>
    /// 즐겨찾기에 추가하려고 탐색기에서 파일을 집으러 가면 섬이 접히며 즐겨찾기 화면이 닫힌다.
    /// 그래서 즐겨찾기를 닫은 지 얼마 안 됐으면, 끌어온 것을 선반 대신 즐겨찾기로 받는다.
    /// </summary>
    bool DropToLaunch => launchOpen || Now - launchClosedAt < 30;

    bool HasFiles(DragEventArgs e) => e.Data.GetDataPresent(DataFormats.FileDrop) ||
        (DropToLaunch && e.Data.GetDataPresent(DataFormats.UnicodeText)); // 즐겨찾기엔 브라우저 주소도 끌어 놓을 수 있다

    void Pill_DragEnter(object sender, DragEventArgs e)
    {
        if (draggingOut || !HasFiles(e)) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        dragSeenAt = Now;
        if (DropToLaunch) { if (!launchOpen || !expanded) OpenTool("launch"); }
        else if (!shelfOpen || !expanded) OpenTool("shelf");
        LaunchDash.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
        LaunchDash.Visibility = Visibility.Visible;
        e.Effects = DragDropEffects.Copy;
        ShelfDash.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
        e.Handled = true;
    }

    void Pill_DragOver(object sender, DragEventArgs e)
    {
        if (draggingOut || !HasFiles(e)) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        dragSeenAt = Now;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    void Pill_DragLeave(object sender, DragEventArgs e)
    {
        ShelfDash.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "FillBrush");
        LaunchDash.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "FillBrush");
        LaunchDash.Visibility = ThemeStore.Settings.Favorites.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void Pill_Drop(object sender, DragEventArgs e)
    {
        ShelfDash.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "FillBrush");
        LaunchDash.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "FillBrush");
        if (!draggingOut && launchOpen && e.Data.GetData(DataFormats.FileDrop) is not string[] && e.Data.GetData(DataFormats.UnicodeText) is string url)
        {
            AddFavorites(new[] { url.Trim() });
            dragSeenAt = Now;
            e.Handled = true;
            return;
        }
        if (draggingOut || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        if (launchOpen)
        {
            AddFavorites(files);
            dragSeenAt = Now;
            hoverOut = 0;
            e.Handled = true;
            return;
        }
        int added = 0;
        foreach (var f in files)
        {
            if (shelf.Contains(f, StringComparer.OrdinalIgnoreCase)) continue;
            shelf.Add(f);
            added++;
        }
        if (shelf.Count > 60) shelf.RemoveRange(0, shelf.Count - 60);
        SaveShelf();
        dragSeenAt = Now; // 놓은 뒤에도 잠깐 열어 둬서 담긴 걸 보여 준다
        hoverOut = 0;
        OpenTool("shelf");
        if (added > 0) Stage.React("hello");
        e.Handled = true;
    }

    // ───────────────────────── 화면 ─────────────────────────

    void RenderShelf()
    {
        ShelfItems.Children.Clear();
        foreach (var path in shelf.ToList()) ShelfItems.Children.Add(ShelfTileFor(path));
        ShelfEmpty.Visibility = shelf.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShelfSub.Text = shelf.Count > 0 ? $"{shelf.Count}개" : "";
        UpdateShelfActions();
        UpdateShelfTile();
    }

    FrameworkElement ShelfTileFor(string path)
    {
        bool exists = File.Exists(path) || Directory.Exists(path);
        string name = Path.GetFileName(path.TrimEnd('\\'));
        if (name.Length == 0) name = path;

        var icon = new Image { Width = 40, Height = 40, Source = IconFor(path), Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        var label = new TextBlock
        {
            Text = name, FontSize = 10.5, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 28, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 4, 2, 0),
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var stack = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        stack.Children.Add(icon);
        stack.Children.Add(label);

        var remove = new Button
        {
            Style = (Style)FindResource("IconBtn"), Content = "", FontSize = 8, Width = 18, Height = 18, Margin = new Thickness(0, 2, 2, 0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Opacity = 0, ToolTip = "선반에서 빼기",
        };
        System.Windows.Automation.AutomationProperties.SetName(remove, "선반에서 빼기: " + name);
        remove.Click += (_, _) =>
        {
            shelf.Remove(path);
            SaveShelf();
            RenderShelf();
        };

        var tile = new Grid
        {
            Width = 84, Height = 84, Margin = new Thickness(2), Background = Brushes.Transparent, Cursor = Cursors.Hand,
            Opacity = exists ? 1 : 0.4, ToolTip = exists ? path : "파일을 찾을 수 없어요\n" + path,
        };
        var hoverBg = new Border { CornerRadius = new CornerRadius(12), Opacity = 0 };
        hoverBg.SetResourceReference(Border.BackgroundProperty, "TrackBrush");
        tile.Children.Add(hoverBg);
        tile.Children.Add(stack);
        tile.Children.Add(remove);
        tile.MouseEnter += (_, _) => hoverBg.Opacity = remove.Opacity = 1;
        tile.MouseLeave += (_, _) => { hoverBg.Opacity = 0; remove.Opacity = 0; };

        tile.PreviewMouseLeftButtonDown += (_, e) => { dragStart = e.GetPosition(this); };
        tile.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || !exists || draggingOut) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - dragStart.X) < 5 && Math.Abs(p.Y - dragStart.Y) < 5) return;
            DragOut(path);
        };
        tile.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && IsInside(d, remove)) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - dragStart.X) >= 5 || Math.Abs(p.Y - dragStart.Y) >= 5) return;
            if (!exists) return;
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception ex) { App.Log(ex); }
        };
        return tile;
    }

    static bool IsInside(DependencyObject d, DependencyObject parent)
    {
        for (var x = d; x != null; x = VisualTreeHelper.GetParent(x))
            if (x == parent) return true;
        return false;
    }

    void DragOut(string path)
    {
        var result = DragFileOut(path);
        // 다른 곳으로 옮겨져 원래 자리에 없으면 선반에서도 뺀다
        if (result == DragDropEffects.Move || (!File.Exists(path) && !Directory.Exists(path)))
        {
            shelf.Remove(path);
            SaveShelf();
            RenderShelf();
        }
    }

    /// <summary>파일 하나를 다른 창(탐색기, 메신저, 브라우저 등)으로 끌어 놓게 한다.</summary>
    DragDropEffects DragFileOut(string path)
    {
        draggingOut = true;
        try
        {
            var data = new DataObject(DataFormats.FileDrop, new[] { path });
            return DragDrop.DoDragDrop(this, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        }
        catch (Exception ex) { App.Log(ex); return DragDropEffects.None; }
        finally { draggingOut = false; }
    }

    // ───────────────────────── 아이콘 ─────────────────────────

    ImageSource? IconFor(string path)
    {
        if (shelfIcons.TryGetValue(path, out var cached)) return cached;
        ImageSource? img = null;
        try
        {
            if (ImageExt.Contains(Path.GetExtension(path)) && File.Exists(path) && new FileInfo(path).Length < 40_000_000)
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 96;
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                bmp.Freeze();
                img = bmp;
            }
        }
        catch { img = null; }
        img ??= ShellIcon(path);
        shelfIcons[path] = img;
        return img;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr icon);

    static ImageSource? ShellIcon(string path)
    {
        const uint SHGFI_ICON = 0x100, SHGFI_LARGEICON = 0x0, SHGFI_USEFILEATTRIBUTES = 0x10;
        var info = new SHFILEINFO();
        bool exists = File.Exists(path) || Directory.Exists(path);
        uint flags = SHGFI_ICON | SHGFI_LARGEICON | (exists ? 0 : SHGFI_USEFILEATTRIBUTES);
        if (SHGetFileInfo(path, 0x80, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags) == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
        try
        {
            var src = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        catch { return null; }
        finally { DestroyIcon(info.hIcon); }
    }
}
