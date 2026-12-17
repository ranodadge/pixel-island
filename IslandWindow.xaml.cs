using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace DynamicIsland;

public partial class IslandWindow : Window
{
    enum Mode { CompactIdle, CompactMedia, Media, Control, List, Calendar, Timer, Shelf, Clip, Launch, History, Notes, Drives, Weather, WhatsNew, Capture, Toast, Unlock, Notif }

    const double UnlockSeconds = 2.4;

    static readonly CultureInfo Korean = CultureInfo.GetCultureInfo("ko-KR");

    readonly MediaService media;
    readonly AudioLevelService audio;
    readonly SystemControlService system;
    readonly WifiService wifi = new();
    readonly BluetoothService bluetooth = new();
    readonly AudioOutputService outputs = new();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Spring width = new(), height = new(), radius = new(), top = new();
    readonly float[] levels = new float[8], raw = new float[8];
    readonly Queue<IslandNotification> queue = new();
    readonly DispatcherTimer housekeeping = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer idleTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };

    Theme theme = new();
    IntPtr hwnd;
    Mode mode = Mode.CompactIdle;
    bool hover, expanded, showControl, peekControl, wasPlaying, layoutDirty = true, hooked;
    double last, hoverIn, hoverOut, peek, notifLeft, topOffset = 8, audioIdle = 10, controlRefresh, unlockLeft;
    double appliedW, appliedH, appliedR, appliedTop;
    int lastMinute = -1;
    TimeSpan lastRenderTime;
    bool transitioning, privacyShown = true;

    /// <summary>화면(층) 하나가 나타나고 사라지는 진행 상태 — 흐림·크기·투명도를 함께 움직인다.</summary>
    sealed class LayerAnim
    {
        public double P, Wait;
        public bool On;
        public readonly ScaleTransform Scale = new();
        public readonly BlurEffect Blur = new() { Radius = 0, RenderingBias = RenderingBias.Performance };
        // 바뀌는 동안에는 화면을 그림 한 장으로 저장해 두고 흐림·크기만 바꾼다 (글자·아이콘을 프레임마다 다시 그리지 않도록)
        public readonly BitmapCache Cache = new() { RenderAtScale = 1 };
    }
    readonly Dictionary<FrameworkElement, LayerAnim> layerAnims = new();

    /// <summary>사용자가 섬을 만지고 있는지 (자동 업데이트로 앱을 다시 켜기 전에 확인한다).</summary>
    public bool IsInteracting => hover || expanded || inputMode || listBusy || current != null || peek > 0;
    IslandNotification? current;
    bool notifPressed;
    Point notifPress;

    public event Action? OpenEditorRequested;

    public IslandWindow(MediaService media, NotificationService notifications, AudioLevelService audio, SystemControlService system)
    {
        InitializeComponent();
        SmoothScroll.AttachAll(this);
        this.media = media;
        this.audio = audio;
        this.system = system;

        CompactVis.Levels = BigVis.Levels = Stage.Levels = levels;

        media.Changed += OnMediaChanged;
        system.Changed += UpdateControl;
        notifications.Received += n =>
        {
            if (!ThemeStore.Settings.ShowNotifications) return;
            // 윈도우 "방해 금지"가 켜져 있으면 섬도 띄우지 않고 알림 기록에만 남긴다
            if (dndOn) RememberNotification(n);
            else Enqueue(n);
        };

        PillHost.MouseEnter += (_, _) => hover = true;
        PillHost.MouseLeave += (_, _) => hover = false;
        PillHost.MouseLeftButtonDown += (_, e) =>
        {
            if (captureLeft > 0) return;          // 캡처 미리보기는 자기 버튼으로 다룬다
            if (current?.OnClick is Action click) // 눌러서 화면을 여는 알림 (새로운 기능, USB 연결 등)
            {
                notifLeft = 0;
                click();
                return;
            }
            if (current?.OpenPath != null)        // 파일 알림(다운로드): 누르면 열고, 끌면 옮긴다
            {
                notifPress = e.GetPosition(this);
                notifPressed = true;
                return;
            }
            if (current != null) notifLeft = 0;   // 알림은 눌러서 닫기
            else expanded = true;
            toastLeft = 0;
        };
        PillHost.MouseMove += (_, e) =>
        {
            if (!notifPressed || e.LeftButton != MouseButtonState.Pressed || current?.OpenPath is not string path) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - notifPress.X) < 5 && Math.Abs(p.Y - notifPress.Y) < 5) return;
            notifPressed = false;
            DragFileOut(path);
            notifLeft = 0;
        };
        PillHost.MouseLeftButtonUp += (_, _) =>
        {
            if (!notifPressed) return;
            notifPressed = false;
            if (current?.OpenPath is string path)
            {
                try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch (Exception ex) { App.Log(ex); }
                notifLeft = 0;
            }
        };
        // 오른쪽 클릭: 음악이 나오는 중에도 바로 제어 센터로
        PillHost.MouseRightButtonUp += (_, e) =>
        {
            if (current?.OpenPath is string file)
            {
                try { Process.Start("explorer.exe", $"/select,\"{file}\""); } catch { }
                notifLeft = 0;
                e.Handled = true;
                return;
            }
            if (current != null || captureLeft > 0) return;
            showControl = !showControl || !expanded;
            expanded = true;
            e.Handled = true;
        };
        // 섬 위에서 휠을 굴리면 볼륨 조절
        PillHost.MouseWheel += (_, e) =>
        {
            if (current != null || listPage != ListPage.None || calendarOpen || AnyToolOpen || captureLeft > 0) return;
            system.SetVolume(system.Volume + e.Delta / 120.0 * 0.02);
            showControl = expanded = true;
            UpdateControl();
            e.Handled = true;
        };

        VolumeSlider.ValueChanged += v =>
        {
            system.SetVolume(v);
            UpdateVolumeText();
        };
        BrightSlider.ValueChanged += v =>
        {
            system.SetBrightness(v);
            BrightText.Text = $"{v * 100:0}";
        };

        ApplyTheme(ThemeStore.Active);
        width.Snap(140);
        height.Snap(34);
        radius.Snap(17);
        top.Snap(topOffset);
        UpdateClock();

        // 다른 창을 누르면 비밀번호 입력을 위해 잠깐 받았던 포커스를 돌려준다
        Deactivated += (_, _) => { if (inputMode) SetInputMode(false); };

        PillHost.RenderTransform = shake; // 타이머가 끝나면 섬이 좌우로 흔들린다
        UpdateShelfTile();
        StartDeviceEvents();
        StartInternetWatch();
        StartInputIndicator();
        StartDrives();
        StartWeather();
        NotesStore.Load();
        RenderNoteChip();
        Closed += (_, _) => StopDeviceEvents();

        idleTimer.Tick += OnFrame;
        SetLively(true);
        housekeeping.Tick += (_, _) => Housekeeping();
        housekeeping.Start();
        _ = system.RefreshAsync();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        hwnd = new WindowInteropHelper(this).Handle;
        // 작업 표시줄/Alt+Tab에 안 나오고, 눌러도 지금 쓰던 창의 포커스를 뺏지 않게
        long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
        StartClipboardWatch();
        Reposition();
    }

    /// <summary>섬을 고른 모니터의 위쪽 가운데에 붙인다 (모니터마다 배율이 달라도 맞도록 실제 화소 단위로 놓는다).</summary>
    void Reposition()
    {
        if (hwnd == IntPtr.Zero) return;
        var mon = TargetMonitor();
        var m = mon.Bounds;
        uint dpi = Native.MonitorDpi(mon.Handle);
        int w = (int)Math.Round(Width * dpi / 96.0);
        int x = m.Left + (m.Right - m.Left - w) / 2, y = m.Top;
        if (Native.GetWindowRect(hwnd, out var r) && r.Left == x && r.Top == y) return;
        Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOZORDER);
    }

    /// <summary>설정에 따라 섬을 띄울 모니터: 주 모니터, 마우스가 있는 모니터, 또는 고른 모니터 (없어졌으면 주 모니터).</summary>
    Native.Monitor TargetMonitor()
    {
        var all = Native.Monitors();
        string pick = ThemeStore.Settings.Monitor;
        Native.Monitor? found = null;
        if (pick == "Mouse")
        {
            // 섬을 쓰는 중에는 따라가지 않는다 (펼쳐 둔 채 다른 모니터로 마우스를 옮겨도 섬이 도망가지 않게)
            if (expanded || hover || inputMode || current != null || peek > 0) found = all.FirstOrDefault(x => x.Handle == lastMonitor);
            else if (Native.GetCursorPos(out var p)) found = all.FirstOrDefault(x => x.Handle == Native.MonitorFromPoint(p, 2));
        }
        else if (pick != "Primary") found = all.FirstOrDefault(x => x.Name == pick);
        found ??= all.FirstOrDefault(x => x.Primary) ?? all.FirstOrDefault();
        var result = found ?? new Native.Monitor(IntPtr.Zero, "", true, new Native.RECT { Right = (int)SystemParameters.PrimaryScreenWidth, Bottom = (int)SystemParameters.PrimaryScreenHeight });
        lastMonitor = result.Handle;
        return result;
    }

    IntPtr lastMonitor;

    void Housekeeping()
    {
        bool hide = ThemeStore.Settings.HideOnFullscreen && Native.IsFullscreenAppActive(hwnd, lastMonitor);
        if (hide && IsVisible) Hide();
        else if (!hide && !IsVisible) Show();
        if (privacyShown != ThemeStore.Settings.PrivacyIndicators)
        {
            privacyShown = ThemeStore.Settings.PrivacyIndicators;
            UpdatePrivacyDots();
        }
        CheckDrives();
        if (!IsVisible) return;
        Reposition();
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    // ───────────────────────── 테마 ─────────────────────────

    public void ApplyTheme(Theme t)
    {
        theme = t;
        if (IsLoaded) // "날씨 표시" 설정이 바뀌었을 수 있다
        {
            RenderWeatherChip();
            if (ThemeStore.Settings.ShowWeather && weather == null && HasWeatherPlace) _ = LoadWeather();
        }
        var bg = Util.ParseColor(t.Background, Colors.Black);
        Pill.Background = t.UseGradient
            ? new LinearGradientBrush(bg, Util.ParseColor(t.Background2, bg), new Point(0, 0), new Point(1, 1))
            : Util.Brush(bg);
        Pill.BorderBrush = Util.Brush(t.Border);
        Pill.BorderThickness = new Thickness(Math.Max(0, t.BorderThickness));
        PillHost.Opacity = Math.Clamp(t.Opacity, 0.2, 1);
        Glow.Visibility = t.Glow ? Visibility.Visible : Visibility.Collapsed;
        Glow.Background = Util.Brush(t.GlowColor);

        var text = Util.ParseColor(t.Text, Colors.White);
        Resources["TextBrush"] = Util.Brush(text);
        Resources["SubBrush"] = Util.Brush(Util.WithAlpha(text, 0.62));
        Resources["TrackBrush"] = Util.Brush(Util.WithAlpha(text, 0.18));
        Resources["FillBrush"] = Util.Brush(Util.WithAlpha(text, 0.42));
        VolumeSlider.Track = BrightSlider.Track = (Brush)Resources["TrackBrush"];
        VolumeSlider.Fill = BrightSlider.Fill = (Brush)Resources["FillBrush"];
        VolumeSlider.InvalidateVisual();
        BrightSlider.InvalidateVisual();
        UpdateAccent();

        CompactVis.Mode = BigVis.Mode = t.Visualizer;
        Particles.Configure(t.Particles, Util.ParseColor(t.ParticleColor, Colors.White));
        Stage.ApplyTheme(t);
        topOffset = t.Stage == "Inside" || t.Characters.Count == 0 ? 8 : Stage.Headroom + 3;
        layoutDirty = true;
    }

    void UpdateAccent()
    {
        var accent = Util.ParseColor(theme.Accent, Colors.HotPink);
        if (theme.UseAlbumColor && media.HasSession && media.ArtColor is Color album)
        {
            // 앨범 색이 배경에 묻히지 않게 밝기/채도를 조금 끌어올린다
            var (h, s, v) = Util.ToHsv(album);
            bool darkBg = Util.Luminance(Util.ParseColor(theme.Background, Colors.Black)) < 0.5;
            accent = darkBg
                ? Util.FromHsv(h, Math.Clamp(s, 0.35, 0.85), Math.Max(v, 0.85))
                : Util.FromHsv(h, Math.Max(s, 0.5), Math.Min(v, 0.6));
        }
        var brush = Util.Brush(accent);
        Resources["AccentBrush"] = brush;
        Resources["OnAccentBrush"] = Util.Luminance(accent) > 0.6 ? Brushes.Black : Brushes.White;
        CompactVis.Fill = BigVis.Fill = brush;
        Stage.EmoteBrush = brush;
        UpdateControl();
    }

    // ───────────────────────── 음악 ─────────────────────────

    void OnMediaChanged()
    {
        TitleText.Text = media.Title;
        ArtistText.Text = media.Artist;
        ArtistText.Visibility = media.Artist.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RequestLyrics();
        ArtBrush.ImageSource = media.Art;
        CompactThumbBrush.ImageSource = media.Art;
        CompactThumb.Background = media.Art != null ? CompactThumbBrush : (Brush)Resources["TrackBrush"];
        PlayBtn.Content = media.IsPlaying ? "" : "";
        UpdateAccent();

        bool playing = media.HasSession && media.IsPlaying;
        if (playing && !wasPlaying) Stage.React("music");
        wasPlaying = playing;
        layoutDirty = true;
    }

    void Prev_Click(object sender, RoutedEventArgs e) => media.Previous();
    void Play_Click(object sender, RoutedEventArgs e) => media.Toggle();
    void Next_Click(object sender, RoutedEventArgs e) => media.Next();
    void Gear_Click(object sender, RoutedEventArgs e) => OpenEditorRequested?.Invoke();

    void Track_Click(object sender, MouseButtonEventArgs e)
    {
        var dur = media.Duration;
        if (dur.TotalSeconds <= 1 || Track.ActualWidth <= 0) return;
        double ratio = Math.Clamp(e.GetPosition(Track).X / Track.ActualWidth, 0, 1);
        media.Seek(TimeSpan.FromTicks((long)(dur.Ticks * ratio)));
        e.Handled = true;
    }

    static string Fmt(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

    // ───────────────────────── 제어 센터 ─────────────────────────

    bool HasMedia => media.HasSession && media.Title.Length > 0;

    double controlHeight = 360;

    /// <summary>제어 센터 높이: 보이는 동안에는 실제 내용 높이를 재고, 숨어 있으면 마지막으로 잰 값.</summary>
    double ControlHeight
    {
        get
        {
            if (ControlLayer.Visibility == Visibility.Visible && ControlBody.DesiredSize.Height > 0)
                controlHeight = Math.Clamp(ControlBody.DesiredSize.Height, 200, 470);
            return controlHeight;
        }
    }

    void OpenControl_Click(object sender, RoutedEventArgs e) => showControl = true;
    void BackToMusic_Click(object sender, RoutedEventArgs e) => showControl = peekControl = false;
    void Mute_Click(object sender, RoutedEventArgs e) => system.ToggleMute();

    void WifiTile_Click(object sender, MouseButtonEventArgs e)
    {
        if (system.WifiAvailable) _ = system.SetWifiAsync(!system.WifiOn);
    }

    void BluetoothTile_Click(object sender, MouseButtonEventArgs e)
    {
        if (system.BluetoothAvailable) _ = system.SetBluetoothAsync(!system.BluetoothOn);
    }

    static void OpenUri(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { App.Log(ex); }
    }

    void UpdateControl()
    {
        var accent = (Brush)Resources["AccentBrush"];
        var onAccent = (Brush)Resources["OnAccentBrush"];
        var text = (Brush)Resources["TextBrush"];
        var track = (Brush)Resources["TrackBrush"];

        void Tile(Border tile, Button more, bool available, bool on)
        {
            tile.Background = on ? accent : track;
            var fg = on ? onAccent : text;
            TextElement.SetForeground(tile, fg);
            more.Foreground = fg;
            tile.Opacity = available ? 1 : 0.45;
        }

        Tile(WifiTile, WifiMore, system.WifiAvailable, system.WifiOn);
        WifiStatus.Text = system.RadioNote.Length > 0 && !system.WifiAvailable ? "권한 필요"
            : !system.WifiAvailable ? "사용할 수 없음"
            : !system.WifiOn ? "꺼짐"
            : system.NetworkIsWifi && system.NetworkName.Length > 0 ? system.NetworkName
            : "켜짐 · 연결 안 됨";

        Tile(BluetoothTile, BluetoothMore, system.BluetoothAvailable, system.BluetoothOn);
        BluetoothStatus.Text = system.RadioNote.Length > 0 && !system.BluetoothAvailable ? "권한 필요"
            : !system.BluetoothAvailable ? "사용할 수 없음"
            : !system.BluetoothOn ? "꺼짐"
            : system.BluetoothDevices.Length > 0 ? system.BluetoothDevices
            : "켜짐";

        VolumeSlider.Value = system.Volume;
        UpdateVolumeText();

        BrightRow.Visibility = system.BrightnessAvailable ? Visibility.Visible : Visibility.Collapsed;
        BrightSlider.Value = system.Brightness;
        BrightText.Text = $"{BrightSlider.Value * 100:0}";

        bool hasMedia = HasMedia;
        BackToMusicBtn.Visibility = hasMedia ? Visibility.Visible : Visibility.Collapsed;
        MiniPlayer.Visibility = hasMedia ? Visibility.Visible : Visibility.Collapsed;
        MiniTitle.Text = media.Artist.Length > 0 ? $"{media.Title} · {media.Artist}" : media.Title;
        MiniThumbBrush.ImageSource = media.Art;
        MiniPlayBtn.Content = media.IsPlaying ? "" : "";
    }

    void UpdateVolumeText()
    {
        bool silent = system.Muted || system.Volume < 0.005;
        MuteBtn.Content = silent ? "" : "";
        VolumeText.Text = system.Muted ? "음소거" : $"{system.Volume * 100:0}";
    }

    // ───────────────────────── 알림 ─────────────────────────

    public void Enqueue(IslandNotification n)
    {
        if (IsSnipToast(n)) return;
        RememberNotification(n);
        if (queue.Count > 8) return;
        queue.Enqueue(n);
        if (current == null) NextNotification();
    }

    public void ShowTestNotification() =>
        Enqueue(new IslandNotification("Dynamic Island", "알림이 도착했어요 ✨", "윈도우 알림이 오면 이렇게 섬이 펼쳐져요. 눌러서 닫을 수 있어요.", null));

    /// <summary>편집기에서 "펼쳐 보기" — 잠깐 펼친 모습을 보여 준다.</summary>
    public void Peek(double seconds = 4)
    {
        peek = seconds;
        peekControl = false;
    }

    /// <summary>편집기에서 "제어 센터 보기".</summary>
    public void PeekControl(double seconds = 6)
    {
        peek = seconds;
        peekControl = true;
    }

    /// <summary>
    /// 윈도우 잠금이 풀렸을 때(또는 로그인 직후 앱이 켜졌을 때) Face ID 풍으로 자물쇠가 열리는 연출.
    /// 실제 얼굴 인식과 잠금 해제는 윈도우(Windows Hello)가 하고, 섬은 그 결과를 보여 줄 뿐이다.
    /// </summary>
    public void PlayUnlock(string text = "잠금 해제됨")
    {
        UnlockText.Text = text;
        UnlockGlyph.Text = "";
        unlockLeft = UnlockSeconds;
    }

    void UpdateUnlock()
    {
        double t = UnlockSeconds - unlockLeft;
        const double open = 0.55;
        bool opened = t >= open;
        string glyph = opened ? "" : "";
        if (UnlockGlyph.Text != glyph)
        {
            UnlockGlyph.Text = glyph;
            Stage.React("hello");
        }
        double pop = opened ? 1 + 0.45 * Math.Exp(-(t - open) * 7) : 1 - 0.08 * Math.Sin(t / open * Math.PI);
        UnlockScale.ScaleX = UnlockScale.ScaleY = pop;
        UnlockRing.Opacity = opened ? Math.Max(0.25, 1 - (t - open) * 1.2) : 0.35 + 0.65 * (t / open);
    }

    void NextNotification()
    {
        if (queue.Count == 0)
        {
            current = null;
            return;
        }
        current = queue.Dequeue();
        NotifApp.Text = current.App;
        NotifApp.Visibility = current.App.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        NotifTitle.Text = current.Title;
        NotifBody.Text = current.Body;
        NotifBody.Visibility = current.Body.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        NotifIconBrush.ImageSource = current.Icon;
        string source = current.App.Length > 0 ? current.App : current.Title;
        NotifInitial.Text = current.Icon == null && source.Length > 0 ? source[..1].ToUpperInvariant() : "";
        notifLeft = current.Seconds ?? Math.Clamp(ThemeStore.Settings.NotificationSeconds, 2, 15);
        Stage.React("notify");
    }

    // ───────────────────────── 매 프레임 ─────────────────────────

    /// <summary>
    /// 섬이 움직이거나 마우스가 올라와 있을 땐 화면 주사율에 맞춰 부드럽게 그리고,
    /// 평소엔 타이머로 느긋하게(초당 20여 번) 그려서 CPU를 아낀다.
    /// </summary>
    void SetLively(bool on)
    {
        if (on == hooked) return;
        hooked = on;
        lastRenderTime = TimeSpan.Zero;
        if (on)
        {
            idleTimer.Stop();
            CompositionTarget.Rendering += OnFrame;
        }
        else
        {
            CompositionTarget.Rendering -= OnFrame;
            idleTimer.Start();
        }
    }

    void OnFrame(object? sender, EventArgs e)
    {
        double now = clock.Elapsed.TotalSeconds;
        double dt;
        if (e is RenderingEventArgs frame)
        {
            // 화면이 실제로 그려지는 시각(수직 동기)을 기준으로 움직여야 프레임마다 이동 거리가 고르게 나온다
            if (frame.RenderingTime == lastRenderTime) return; // 한 프레임에 두 번 불리는 경우
            dt = lastRenderTime > TimeSpan.Zero ? (frame.RenderingTime - lastRenderTime).TotalSeconds : now - last;
            lastRenderTime = frame.RenderingTime;
        }
        else dt = now - last;
        dt = Math.Clamp(dt, 0, 0.05);
        last = now;
        long perfStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try { FrameCore(now, dt); }
        finally
        {
            if (PerfLog != null)
                PerfLog.WriteLine($"{now:0.0000}\t{dt * 1000:0.00}\t{System.Diagnostics.Stopwatch.GetElapsedTime(perfStart).TotalMilliseconds:0.00}\t{mode}\t{width.Value:0.0}\t{height.Value:0.0}");
        }
    }

    /// <summary>개발·확인용: 환경 변수 DYNAMICISLAND_PERF에 파일 경로를 주면 프레임마다 (시각, 간격, 계산 시간, 모드, 크기)를 적는다.</summary>
    static readonly System.IO.StreamWriter? PerfLog = Environment.GetEnvironmentVariable("DYNAMICISLAND_PERF") is { Length: > 0 } p
        ? new System.IO.StreamWriter(p, false) { AutoFlush = true } : null;

    void FrameCore(double now, double dt)
    {
        TickTimer(dt); // 섬이 숨어 있어도(전체 화면) 타이머는 끝나야 한다
        if (!IsVisible) return;

        var settings = ThemeStore.Settings;
        if (picking) hover = false; // 색을 고르는 동안은 섬을 접어 둔다 (덮인 섬은 마우스가 나간 걸 모를 수 있다)
        if (hover)
        {
            hoverIn += dt;
            hoverOut = 0;
            if (settings.ExpandOnHover && hoverIn > 0.12) expanded = true;
        }
        else
        {
            hoverIn = 0;
            hoverOut += dt;
            // 슬라이더를 끄는 중, 비밀번호를 입력하는 중, 연결을 시도하는 중에는 마우스가 나가도 접지 않는다.
            // (비밀번호를 다른 창에서 복사해 올 수 있도록 입력 칸은 1분 동안은 열어 둔다)
            bool dragging = Mouse.Captured is IslandSlider;
            bool typing = PasswordPanel.Visibility == Visibility.Visible;
            pinIdle = typing ? pinIdle + dt : 0;
            bool pinned = dragging || listBusy || inputMode || (typing && pinIdle < 60) || DragHovering || launchPicking; // 파일을 끌고 오는 중에도
            if (!pinned && hoverOut > (settings.ExpandOnHover ? 0.3 : 1.0))
            {
                expanded = false;
                if (peek <= 0)
                {
                    showControl = false;
                    CloseList();
                    CloseCalendar();
                    CloseTools();
                }
            }
        }
        if (hover) pinIdle = 0;
        if (peek > 0)
        {
            peek -= dt;
            if (peek <= 0)
            {
                peekControl = false;
                if (!expanded)
                {
                    showControl = false;
                    CloseList();
                    CloseCalendar();
                    CloseTools();
                }
            }
        }
        if (unlockLeft > 0)
        {
            unlockLeft -= dt;
            UpdateUnlock();
        }

        if (toastLeft > 0) toastLeft -= dt;
        if (captureLeft > 0 && !hover) captureLeft -= dt; // 마우스를 올려 두면 기다린다
        if (current != null)
        {
            if (!hover) notifLeft -= dt;
            if (notifLeft <= 0) NextNotification();
        }

        bool hasMedia = HasMedia;
        bool playing = hasMedia && media.IsPlaying;
        bool inside = theme.Stage == "Inside";
        bool open = expanded || peek > 0;
        bool control = !hasMedia || showControl || (peek > 0 && peekControl);

        Mode m = current != null ? Mode.Notif
            : unlockLeft > 0 ? Mode.Unlock
            : captureLeft > 0 && !DragHovering ? Mode.Capture
            : open ? (!control ? Mode.Media : listPage != ListPage.None ? Mode.List : calendarOpen ? Mode.Calendar
                      : timerOpen ? Mode.Timer : shelfOpen ? Mode.Shelf : clipOpen ? Mode.Clip : launchOpen ? Mode.Launch : historyOpen ? Mode.History
                      : notesOpen ? Mode.Notes : drivesOpen ? Mode.Drives : weatherOpen ? Mode.Weather : whatsNewOpen ? Mode.WhatsNew : Mode.Control)
            : toastLeft > 0 ? Mode.Toast
            : hasMedia ? Mode.CompactMedia : Mode.CompactIdle;

        if (m != mode || layoutDirty)
        {
            if (m == Mode.Control && mode != Mode.Control)
            {
                controlRefresh = 0;
                UpdateControl();
                UpdateQuickTiles();
            }
            mode = m;
            layoutDirty = false;
            UpdateCompact(hasMedia, inside);
        }

        TickStats(dt);
        if (m == Mode.List) TickList(dt);
        if (m == Mode.Calendar) UpdateCalendarHeight();
        if (m is Mode.Timer or Mode.Shelf or Mode.Clip or Mode.Launch or Mode.History or Mode.Notes or Mode.Drives or Mode.Weather or Mode.WhatsNew) UpdateToolHeights();
        TickLyrics();

        // 기본 상태의 폭은 내용(시계 + 리소스 + 배터리)에 맞춘다. "섬 안" 모드는 캐릭터가 놀 자리를 더 준다.
        double idleContent = IdleRow.DesiredSize.Width;
        double inset = PrivacyInset;
        double idleWidth = Math.Clamp(idleContent + 30 + inset, 110, 520);
        (double w, double h) = m switch
        {
            Mode.CompactIdle => inside ? (Math.Min(idleWidth + 96, 520), 36.0) : (idleWidth, 34.0),
            Mode.CompactMedia => inside ? (250.0 + inset + MediaTimerWidth, 36.0) : (220.0 + inset + MediaTimerWidth, 36.0),
            Mode.Media => (380.0, MediaHeight),
            Mode.Timer => (380.0, timerHeight),
            Mode.Shelf => (380.0, shelfHeight),
            Mode.Clip => (380.0, clipHeight),
            Mode.Launch => (380.0, launchHeight),
            Mode.History => (380.0, historyHeight),
            Mode.Notes => (380.0, notesHeight),
            Mode.Drives => (380.0, drivesHeight),
            Mode.Weather => (380.0, weatherHeight),
            Mode.WhatsNew => (380.0, whatsNewHeight),
            Mode.Capture => (380.0, 132.0),
            Mode.Toast => (toastWidth, 40.0),
            Mode.Control => (380.0, ControlHeight),
            Mode.List => (380.0, listHeight),
            Mode.Calendar => (380.0, calendarHeight),
            Mode.Unlock => (200.0, 58.0),
            _ => (380.0, 92.0),
        };
        bool compact = m is Mode.CompactIdle or Mode.CompactMedia;
        // 마우스를 올리면 접힌 섬이 살짝 부풀어 "누를 수 있다"는 느낌을 준다 (Mac 노치 앱처럼)
        if (compact && hover) { w += 10; h += 3; }

        // 펼칠 땐 살짝 튕기며 커지고, 접을 땐 튕김 없이 차분하게 (iOS 다이내믹 아일랜드의 스프링 값과 비슷하게)
        if (compact) { width.Configure(0.42, 0.9); height.Configure(0.42, 0.9); radius.Configure(0.42, 0.9); }
        else { width.Configure(0.5, 0.74); height.Configure(0.5, 0.76); radius.Configure(0.5, 0.8); }
        top.Configure(0.5, 1);
        width.Target = w;
        height.Target = h;
        radius.Target = Math.Max(3, theme.Roundness * Math.Min(h / 2, 40));
        top.Target = topOffset;
        width.Step(dt);
        height.Step(dt);
        radius.Step(dt);
        top.Step(dt);
        ApplyGeometry();

        transitioning = false;
        Transition(CompactLayer, compact, dt, true);
        Transition(MediaLayer, m == Mode.Media, dt);
        Transition(ControlLayer, m == Mode.Control, dt);
        Transition(ListLayer, m == Mode.List, dt);
        Transition(CalendarLayer, m == Mode.Calendar, dt);
        Transition(UnlockLayer, m == Mode.Unlock, dt);
        Transition(NotifLayer, m == Mode.Notif, dt);
        Transition(TimerLayer, m == Mode.Timer, dt);
        Transition(ShelfLayer, m == Mode.Shelf, dt);
        Transition(ClipLayer, m == Mode.Clip, dt);
        Transition(LaunchLayer, m == Mode.Launch, dt);
        Transition(HistoryLayer, m == Mode.History, dt);
        Transition(NotesLayer, m == Mode.Notes, dt);
        Transition(DrivesLayer, m == Mode.Drives, dt);
        Transition(WeatherLayer, m == Mode.Weather, dt);
        Transition(WhatsNewLayer, m == Mode.WhatsNew, dt);
        Transition(CaptureLayer, m == Mode.Capture, dt);
        Transition(ToastLayer, m == Mode.Toast, dt, true);
        PrivacyDots.Opacity = CompactLayer.Opacity;

        // 움직이는 것이 있으면 화면 주사율에 맞춰 그린다. 절약 모드일 때만 접힌 섬의 캐릭터·장식을 느긋하게 그린다.
        bool saving = settings.PowerSaving == "Always" ||
                      (settings.PowerSaving == "OnBattery" && SystemStats.HasBattery && !SystemStats.PluggedIn);
        bool alive = Stage.HasActors || Particles.Active || playing;
        SetLively(hover || !compact || transitioning || Moving(width) || Moving(height) || Moving(radius) || Moving(top) || (alive && !saving));

        int minute = DateTime.Now.Minute;
        if (minute != lastMinute)
        {
            lastMinute = minute;
            UpdateClock();
        }

        if (m == Mode.Media) UpdateProgress();
        if (m == Mode.Control)
        {
            // 열려 있는 동안에는 몇 초마다 상태(연결된 네트워크, 블루투스 기기 등)를 다시 읽는다
            controlRefresh -= dt;
            if (controlRefresh <= 0)
            {
                controlRefresh = 3;
                _ = system.RefreshAsync();
                UpdateQuickTiles();
            }
        }

        UpdateLevels(dt, now, playing);
        if (hasMedia)
        {
            if (compact) CompactVis.InvalidateVisual();
            else if (m == Mode.Media) BigVis.InvalidateVisual();
        }

        Stage.PillRect = new Rect((ActualWidth - appliedW) / 2, appliedTop, appliedW, appliedH);
        Stage.PillRadius = appliedR;
        Stage.Inside = inside;
        Stage.ActorsVisible = !inside || compact;
        Stage.MusicPlaying = playing;
        if (inside)
        {
            Stage.InsetL = hasMedia ? 36 : 10;
            Stage.InsetR = (hasMedia ? 42 + MediaTimerWidth : idleContent + 22) + inset; // 오른쪽에 붙은 시계·리소스 표시를 피해서
        }
        else Stage.InsetL = Stage.InsetR = 0;
        Stage.Tick(dt);
        Particles.Tick(dt);
    }

    static bool Moving(Spring s) => Math.Abs(s.Value - s.Target) > 0.05 || Math.Abs(s.Velocity) > 0.5;

    void UpdateCompact(bool hasMedia, bool inside)
    {
        var show = Visibility.Visible;
        var gone = Visibility.Collapsed;
        IdleRow.Visibility = hasMedia ? gone : show;
        IdleRow.HorizontalAlignment = inside ? HorizontalAlignment.Right : HorizontalAlignment.Center;
        double inset = PrivacyInset;
        IdleRow.Margin = inside ? new Thickness(0, 0, 13 + inset, 0) : new Thickness(0, 0, inset, 0);
        double timerExtra = MediaTimerWidth;
        CompactVis.Margin = new Thickness(0, 0, 12 + inset, 0);
        MediaTimerText.Margin = new Thickness(0, 0, 44 + inset, 0);
        MediaTimerText.Visibility = hasMedia && timerExtra > 0 ? show : gone;
        CompactTitle.Margin = new Thickness(38, 0, 44 + inset + timerExtra, 0);
        CompactThumb.Visibility = hasMedia ? show : gone;
        CompactVis.Visibility = hasMedia ? show : gone;
        CompactTitle.Visibility = hasMedia && !inside ? show : gone; // "섬 안" 모드에선 가운데가 캐릭터 자리
    }

    void ApplyGeometry()
    {
        double w = Math.Max(24, width.Value), h = Math.Max(16, height.Value);
        double r = Math.Clamp(radius.Value, 0, h / 2), t = Math.Max(0, top.Value);
        if (Math.Abs(w - appliedW) < 0.05 && Math.Abs(h - appliedH) < 0.05 &&
            Math.Abs(r - appliedR) < 0.05 && Math.Abs(t - appliedTop) < 0.05) return;

        appliedW = w; appliedH = h; appliedR = r; appliedTop = t;
        PillHost.Width = w;
        PillHost.Height = h;
        PillHost.Margin = new Thickness(0, t, 0, 0);
        Pill.CornerRadius = Glow.CornerRadius = new CornerRadius(r);
        double bt = Pill.BorderThickness.Left;
        PillContent.Clip = new RectangleGeometry(
            new Rect(0, 0, Math.Max(0, w - 2 * bt), Math.Max(0, h - 2 * bt)),
            Math.Max(0, r - bt), Math.Max(0, r - bt));
    }

    /// <summary>
    /// 화면 전환: 새 화면은 섬이 커지기 시작한 직후 흐릿하고 약간 작은 상태에서 또렷하게 떠오르고,
    /// 이전 화면은 빠르게 흐려지며 사라진다. 접힌 화면은 반대로 조금 큰 상태에서 제자리로 내려앉는다.
    /// </summary>
    void Transition(FrameworkElement el, bool on, double dt, bool compactLayer = false)
    {
        if (!layerAnims.TryGetValue(el, out var a))
        {
            a = new LayerAnim { P = el.Opacity, On = el.Opacity > 0.5 };
            layerAnims[el] = a;
            el.RenderTransform = a.Scale;
            el.RenderTransformOrigin = new Point(0.5, compactLayer ? 0.5 : 0.3);
        }

        if (on != a.On)
        {
            // 방향이 바뀌는 순간 보이는 값이 튀지 않도록 진행도를 다시 맞춘다
            double shown = Shown(a);
            a.On = on;
            a.P = on ? 1 - Math.Cbrt(1 - shown) : Math.Sqrt(shown);
            a.Wait = on && shown < 0.05 ? (compactLayer ? 0.06 : 0.09) : 0;
        }
        if (a.Wait > 0) a.Wait -= dt;
        else a.P = on ? Math.Min(1, a.P + dt / 0.34) : Math.Max(0, a.P - dt / 0.16);

        double v = Shown(a);
        el.Opacity = v;
        double s = compactLayer ? 1 + 0.12 * (1 - v) : 0.9 + 0.1 * v;
        a.Scale.ScaleX = a.Scale.ScaleY = s;
        bool settled = v <= 0.001 || v >= 0.999;
        if (settled)
        {
            if (el.Effect != null) el.Effect = null;
            if (el.CacheMode != null) el.CacheMode = null; // 멈춘 뒤에는 원래 선명도로 그린다
        }
        else
        {
            a.Blur.Radius = 12 * (1 - v);
            if (el.Effect == null) el.Effect = a.Blur;
            if (el.CacheMode == null) el.CacheMode = a.Cache;
        }
        if (!settled || a.Wait > 0) transitioning = true;

        el.IsHitTestVisible = on;
        var vis = !on && v < 0.001 ? Visibility.Collapsed : Visibility.Visible;
        if (el.Visibility != vis) el.Visibility = vis;
    }

    /// <summary>나타날 땐 빠르게 떠올랐다 천천히 자리 잡고(ease-out), 사라질 땐 처음부터 빠르게.</summary>
    static double Shown(LayerAnim a) => a.On ? 1 - Math.Pow(1 - a.P, 3) : a.P * a.P;

    void UpdateClock()
    {
        var now = DateTime.Now;
        ClockText.Text = now.ToString("tt h:mm", Korean);
        CtrlClock.Text = now.ToString("H:mm");
        CtrlDate.Text = now.ToString("M월 d일 dddd", Korean);
    }

    void UpdateProgress()
    {
        var dur = media.Duration;
        if (dur.TotalSeconds > 1)
        {
            var pos = media.CurrentPosition;
            TrackFill.Width = Math.Max(0, Track.ActualWidth * Math.Clamp(pos.TotalSeconds / dur.TotalSeconds, 0, 1));
            PosText.Text = Fmt(pos);
            DurText.Text = Fmt(dur);
        }
        else
        {
            TrackFill.Width = 0;
            PosText.Text = DurText.Text = "";
        }
    }

    void UpdateLevels(double dt, double now, bool playing)
    {
        // 실제 소리 분석은 음악이 재생 중일 때만 켠다
        // (켜고 끄는 일 자체는 AudioLevelService가 백그라운드에서 한다 — 여기서는 원하는 상태만 알려 준다)
        bool want = playing && ThemeStore.Settings.AudioReactive;
        audioIdle = want ? 0 : audioIdle + dt;
        audio.SetWanted(want || audioIdle < 3);

        bool fresh = want && audio.Read(raw);
        for (int i = 0; i < levels.Length; i++)
        {
            double target = 0;
            if (playing)
            {
                // 소리를 읽을 수 없으면(음소거, 다른 출력 장치) 그럴듯한 움직임으로 대신한다
                target = fresh
                    ? raw[i]
                    : 0.2 + 0.6 * Math.Abs(Math.Sin(now * (3 + i * 0.7) + i * 1.3)) * Math.Abs(Math.Sin(now * 1.7 + i));
            }
            double cur = levels[i];
            cur = target > cur ? cur + (target - cur) * Math.Min(1, dt * 30) : Math.Max(target, cur - dt * 2.4);
            levels[i] = (float)cur;
        }
    }
}
