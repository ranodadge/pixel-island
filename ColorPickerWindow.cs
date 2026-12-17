using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace DynamicIsland;

/// <summary>
/// 화면 색 고르기(스포이드). 모든 모니터를 덮는 거의 투명한 창을 띄우고, 마우스 아래를 확대해 보여 준다.
/// 누르면 그 픽셀 색을 돌려주고, Esc나 오른쪽 클릭이면 취소한다. 이 창은 화면 캡처에서 빠지도록 해서 고른 색에 섞이지 않는다.
/// </summary>
public sealed class ColorPickerWindow : Window
{
    const int Grab = 11;                 // 확대해 보여 줄 픽셀 수 (가로·세로)
    const double Cell = 10;              // 픽셀 하나를 그릴 크기

    readonly Canvas canvas = new();
    readonly Border loupe;
    readonly Image zoom = new() { Width = Grab * Cell, Height = Grab * Cell, Stretch = Stretch.Fill };
    readonly TextBlock hexText = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, FontFamily = new FontFamily("Consolas, Segoe UI") };
    readonly Border swatch = new() { Width = 14, Height = 14, CornerRadius = new CornerRadius(4), BorderBrush = Brushes.White, BorderThickness = new Thickness(1) };
    Color current;
    bool done;

    /// <summary>고른 색 (취소하면 null).</summary>
    public Color? Picked { get; private set; }

    public ColorPickerWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)); // 완전 투명이면 마우스를 못 받는다
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Cursor = Cursors.Cross;
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        RenderOptions.SetBitmapScalingMode(zoom, BitmapScalingMode.NearestNeighbor);
        var grid = new Grid { Width = Grab * Cell, Height = Grab * Cell, ClipToBounds = true };
        grid.Children.Add(zoom);
        grid.Children.Add(new Rectangle // 가운데 칸 표시
        {
            Width = Cell + 2, Height = Cell + 2, Stroke = Brushes.White, StrokeThickness = 1.5,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 2, ShadowDepth = 0, Opacity = 1 },
        });
        var info = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 6, 2, 1) };
        info.Children.Add(swatch);
        hexText.Margin = new Thickness(7, 0, 0, 0);
        info.Children.Add(hexText);
        var stack = new StackPanel();
        stack.Children.Add(new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = grid });
        stack.Children.Add(info);
        var hint = new TextBlock { Text = "클릭: 복사 · Esc: 취소", FontSize = 10, Foreground = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255)), Margin = new Thickness(2, 1, 2, 0) };
        stack.Children.Add(hint);
        loupe = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(235, 24, 24, 28)), CornerRadius = new CornerRadius(12), Padding = new Thickness(7),
            BorderBrush = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), BorderThickness = new Thickness(1), Child = stack,
            IsHitTestVisible = false,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.45 },
        };
        canvas.Children.Add(loupe);
        Content = canvas;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE); // 이 창(돋보기 포함)은 색을 읽을 때 보이지 않게
        };
        Loaded += (_, _) =>
        {
            Activate();
            Focus();
            Sample(Mouse.GetPosition(canvas));
        };
        MouseMove += (_, e) => Sample(e.GetPosition(canvas));
        MouseLeftButtonUp += (_, _) => Finish(true);
        MouseRightButtonUp += (_, _) => Finish(false);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Finish(false);
            else if (e.Key is Key.Enter or Key.Space) Finish(true);
        };
        Deactivated += (_, _) => Finish(false);
    }

    void Finish(bool pick)
    {
        if (done) return;
        done = true;
        if (pick) Picked = current;
        Close();
    }

    void Sample(Point at)
    {
        var pixels = Capture(out int cx, out int cy);
        if (pixels != null)
        {
            var bmp = BitmapSource.Create(Grab, Grab, 96, 96, PixelFormats.Bgra32, null, pixels, Grab * 4);
            bmp.Freeze();
            zoom.Source = bmp;
            int i = (Grab / 2 * Grab + Grab / 2) * 4;
            current = Color.FromRgb(pixels[i + 2], pixels[i + 1], pixels[i]);
            hexText.Text = Hex(current);
            swatch.Background = new SolidColorBrush(current);
        }

        // 돋보기는 커서 오른쪽 아래에, 화면 끝에 닿으면 반대편에
        loupe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = loupe.DesiredSize.Width, h = loupe.DesiredSize.Height;
        double x = at.X + 22, y = at.Y + 22;
        if (x + w > ActualWidth) x = at.X - 22 - w;
        if (y + h > ActualHeight) y = at.Y - 22 - h;
        Canvas.SetLeft(loupe, x);
        Canvas.SetTop(loupe, y);
    }

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>커서 둘레 Grab×Grab 픽셀 (BGRA). 모니터마다 배율이 달라도 실제 픽셀을 읽도록 그동안만 DPI 인식 방식을 바꾼다.</summary>
    static byte[]? Capture(out int cx, out int cy)
    {
        cx = cy = 0;
        IntPtr old = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        IntPtr screen = IntPtr.Zero, mem = IntPtr.Zero, bmp = IntPtr.Zero, prev = IntPtr.Zero;
        try
        {
            if (!GetCursorPos(out var p)) return null;
            cx = p.X;
            cy = p.Y;
            screen = GetDC(IntPtr.Zero);
            mem = CreateCompatibleDC(screen);
            bmp = CreateCompatibleBitmap(screen, Grab, Grab);
            prev = SelectObject(mem, bmp);
            BitBlt(mem, 0, 0, Grab, Grab, screen, p.X - Grab / 2, p.Y - Grab / 2, SRCCOPY | CAPTUREBLT);
            var info = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = Grab, biHeight = -Grab, biPlanes = 1, biBitCount = 32 };
            var pixels = new byte[Grab * Grab * 4];
            SelectObject(mem, prev);
            prev = IntPtr.Zero;
            if (GetDIBits(mem, bmp, 0, Grab, pixels, ref info, 0) == 0) return null;
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            return pixels;
        }
        catch { return null; }
        finally
        {
            if (prev != IntPtr.Zero) SelectObject(mem, prev);
            if (bmp != IntPtr.Zero) DeleteObject(bmp);
            if (mem != IntPtr.Zero) DeleteDC(mem);
            if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
            if (old != IntPtr.Zero) SetThreadDpiAwarenessContext(old);
        }
    }

    const uint WDA_EXCLUDEFROMCAPTURE = 0x11, SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;
    static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER info, uint usage);
}
