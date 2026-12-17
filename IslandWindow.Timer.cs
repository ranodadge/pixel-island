using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DynamicIsland;

/// <summary>타이머 · 스톱워치 · 뽀모도로. 시간은 실제 시계로 재서, 섬이 숨어 있어도(전체 화면) 정확하다.</summary>
public partial class IslandWindow
{
    enum TimerKind { Timer, Stopwatch, Pomodoro }

    static readonly double[] TimerPresetsMin = { 1, 3, 5, 10, 15, 30, 60 };
    static readonly (double focus, double rest)[] PomodoroPresets = { (25, 5), (50, 10), (15, 3) };

    TimerKind timerKind = TimerKind.Timer;
    bool timerOpen, timerRunning, pomodoroBreak;
    double timerTotal = 300, timerLeftAtPause = 300, timerEndAt; // 남은 시간은 (끝나는 시각 - 지금)으로 계산
    double stopwatchBase, stopwatchStartedAt;
    int pomodoroRound = 1;
    double timerHeight = 250, shakeLeft;
    string lastTimerText = "";
    readonly TranslateTransform shake = new();

    double Now => clock.Elapsed.TotalSeconds;

    /// <summary>음악이 나올 때 접힌 섬에서 타이머 글자가 차지하는 폭.</summary>
    double MediaTimerWidth => TimerActive ? (lastTimerText.Length > 5 && lastTimerText != "\0" ? 62 : 46) : 0;

    double TimerLeft => timerRunning ? Math.Max(0, timerEndAt - Now) : timerLeftAtPause;
    double StopwatchTime => stopwatchBase + (timerRunning && timerKind == TimerKind.Stopwatch ? Now - stopwatchStartedAt : 0);

    /// <summary>타이머가 돌고 있거나 멈춰 둔 채 진행 중이면 접힌 섬에 남은 시간을 보여 준다.</summary>
    bool TimerActive => timerKind == TimerKind.Stopwatch
        ? timerRunning || stopwatchBase > 0
        : timerRunning || timerLeftAtPause < timerTotal - 0.5;

    void TimerTile_Click(object sender, RoutedEventArgs e) => OpenTool("timer");

    void ToolBack_Click(object sender, RoutedEventArgs e) => CloseTools();

    void OpenTool(string which)
    {
        CloseList();
        CloseCalendar();
        timerOpen = which == "timer";
        shelfOpen = which == "shelf";
        clipOpen = which == "clip";
        launchOpen = which == "launch";
        historyOpen = which == "history";
        notesOpen = which == "notes";
        drivesOpen = which == "drives";
        weatherOpen = which == "weather";
        whatsNewOpen = which == "whatsnew";
        if (historyOpen) RenderHistory();
        if (notesOpen) RenderNotes();
        if (drivesOpen) RefreshDrives();
        if (weatherOpen) OpenWeather();
        showControl = expanded = true;
        if (launchOpen) RenderLaunch();
        if (timerOpen) RenderTimer();
        if (shelfOpen) RenderShelf();
        if (clipOpen) RenderClips();
    }

    void CloseTools()
    {
        if (launchOpen)
        {
            launchClosedAt = Now;
            if (LaunchInput.IsKeyboardFocusWithin) SetInputMode(false);
        }
        if ((notesOpen && NotesInput.IsKeyboardFocusWithin) || (weatherOpen && WeatherInput.IsKeyboardFocusWithin)) SetInputMode(false);
        timerOpen = shelfOpen = clipOpen = launchOpen = historyOpen = notesOpen = drivesOpen = weatherOpen = whatsNewOpen = false;
    }

    bool AnyToolOpen => timerOpen || shelfOpen || clipOpen || launchOpen || historyOpen || notesOpen || drivesOpen || weatherOpen || whatsNewOpen;

    // ───────────────────────── 동작 ─────────────────────────

    void SetTimerKind(TimerKind kind)
    {
        if (kind == timerKind) return;
        timerRunning = false;
        timerKind = kind;
        stopwatchBase = 0;
        pomodoroBreak = false;
        pomodoroRound = 1;
        timerTotal = kind == TimerKind.Pomodoro ? ThemeStore.Settings.FocusMinutes * 60 : timerTotal;
        if (kind == TimerKind.Timer && timerTotal <= 0) timerTotal = 300;
        timerLeftAtPause = timerTotal;
        RenderTimer();
    }

    void SetTimerMinutes(double minutes)
    {
        timerRunning = false;
        timerTotal = timerLeftAtPause = Math.Clamp(minutes, 1, 600) * 60;
        RenderTimer();
    }

    void TimerStart_Click(object sender, RoutedEventArgs e)
    {
        if (timerRunning)
        {
            // 일시정지
            if (timerKind == TimerKind.Stopwatch) stopwatchBase = StopwatchTime;
            else timerLeftAtPause = TimerLeft;
            timerRunning = false;
        }
        else
        {
            if (timerKind == TimerKind.Stopwatch) stopwatchStartedAt = Now;
            else
            {
                if (timerLeftAtPause <= 0.5) timerLeftAtPause = timerTotal;
                timerEndAt = Now + timerLeftAtPause;
            }
            timerRunning = true;
        }
        RenderTimer();
    }

    void TimerReset_Click(object sender, RoutedEventArgs e)
    {
        timerRunning = false;
        stopwatchBase = 0;
        if (timerKind == TimerKind.Pomodoro)
        {
            pomodoroBreak = false;
            pomodoroRound = 1;
            timerTotal = ThemeStore.Settings.FocusMinutes * 60;
        }
        timerLeftAtPause = timerTotal;
        RenderTimer();
    }

    void TimerSkip_Click(object sender, RoutedEventArgs e)
    {
        if (timerKind != TimerKind.Pomodoro) return;
        NextPomodoroPhase(false);
    }

    void TimerDigits_Wheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (timerKind != TimerKind.Timer || timerRunning) return;
        double minutes = Math.Round(timerTotal / 60) + (e.Delta > 0 ? 1 : -1);
        SetTimerMinutes(minutes);
    }

    void NextPomodoroPhase(bool keepRunning)
    {
        var s = ThemeStore.Settings;
        if (pomodoroBreak) pomodoroRound++;
        pomodoroBreak = !pomodoroBreak;
        timerTotal = (pomodoroBreak ? s.BreakMinutes : s.FocusMinutes) * 60;
        timerLeftAtPause = timerTotal;
        timerRunning = keepRunning;
        if (keepRunning) timerEndAt = Now + timerTotal;
        RenderTimer();
    }

    /// <summary>매 프레임(섬이 숨어 있어도) 불린다 — 끝났는지 확인하고 표시를 갱신한다.</summary>
    void TickTimer(double dt)
    {
        if (shakeLeft > 0)
        {
            shakeLeft = Math.Max(0, shakeLeft - dt);
            double t = 0.9 - shakeLeft;
            shake.X = Math.Sin(t * 42) * 7 * shakeLeft / 0.9;
        }
        else if (shake.X != 0) shake.X = 0;

        if (timerRunning && timerKind != TimerKind.Stopwatch && TimerLeft <= 0) FinishTimer();

        string text = TimerActive ? TimerText() : "";
        if (text == lastTimerText) return;
        lastTimerText = text;
        TimerChip.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        TimerChipText.Text = text;
        MediaTimerText.Text = text;
        TimerChipGlyph.Text = timerKind == TimerKind.Stopwatch ? "" : timerKind == TimerKind.Pomodoro ? (pomodoroBreak ? "" : "") : "";
        TimerChip.Opacity = timerRunning ? 1 : 0.55;
        TimerTileText.Text = text.Length > 0 ? text : "타이머";
        layoutDirty = true;
        if (timerOpen) RenderTimerDigits();
    }

    void FinishTimer()
    {
        timerRunning = false;
        timerLeftAtPause = 0;
        string title, body;
        if (timerKind == TimerKind.Pomodoro)
        {
            title = pomodoroBreak ? "휴식 끝!" : "집중 끝! 잠깐 쉬어요";
            body = pomodoroBreak ? $"{pomodoroRound + 1}번째 집중을 시작해요" : $"{ThemeStore.Settings.BreakMinutes:0}분 휴식이 바로 시작돼요";
            NextPomodoroPhase(true);
        }
        else
        {
            title = "타이머 끝";
            body = $"{FormatMinutes(timerTotal)} 타이머가 끝났어요";
            timerLeftAtPause = timerTotal;
        }
        Enqueue(new IslandNotification("타이머", title, body, null, 8));
        shakeLeft = 0.9;
        Stage.React("notify");
        PlayTimerSound();
        RenderTimer();
    }

    static void PlayTimerSound()
    {
        if (!ThemeStore.Settings.TimerSound) return;
        try
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Alarm01.wav");
            if (File.Exists(path)) new SoundPlayer(path).Play();
            else SystemSounds.Exclamation.Play();
        }
        catch { }
    }

    static string FormatMinutes(double seconds)
    {
        int m = (int)Math.Round(seconds / 60);
        return m >= 60 && m % 60 == 0 ? $"{m / 60}시간" : m >= 60 ? $"{m / 60}시간 {m % 60}분" : $"{m}분";
    }

    string TimerText()
    {
        double t = timerKind == TimerKind.Stopwatch ? StopwatchTime : Math.Ceiling(TimerLeft);
        var span = TimeSpan.FromSeconds(t);
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}" : $"{span.Minutes}:{span.Seconds:00}";
    }

    // ───────────────────────── 화면 ─────────────────────────

    Button Chip(string text, bool selected, Action click, string? name = null)
    {
        var b = new Button { Style = (Style)FindResource("ChipBtn"), Content = text };
        if (selected)
        {
            b.SetResourceReference(BackgroundProperty, "AccentBrush");
            b.SetResourceReference(ForegroundProperty, "OnAccentBrush");
        }
        System.Windows.Automation.AutomationProperties.SetName(b, name ?? text);
        b.Click += (_, _) => click();
        return b;
    }

    void RenderTimer()
    {
        TimerTabs.Children.Clear();
        TimerTabs.Children.Add(Chip("타이머", timerKind == TimerKind.Timer, () => SetTimerKind(TimerKind.Timer), "타이머 모드"));
        TimerTabs.Children.Add(Chip("스톱워치", timerKind == TimerKind.Stopwatch, () => SetTimerKind(TimerKind.Stopwatch), "스톱워치 모드"));
        TimerTabs.Children.Add(Chip("뽀모도로", timerKind == TimerKind.Pomodoro, () => SetTimerKind(TimerKind.Pomodoro), "뽀모도로 모드"));

        TimerPresets.Children.Clear();
        if (timerKind == TimerKind.Timer)
        {
            foreach (double m in TimerPresetsMin)
            {
                double minutes = m;
                var chip = Chip(m >= 60 ? $"{m / 60:0}시간" : $"{m:0}분", !timerRunning && Math.Abs(timerTotal - m * 60) < 1, () => SetTimerMinutes(minutes));
                chip.Margin = new Thickness(3, 0, 3, 6);
                TimerPresets.Children.Add(chip);
            }
        }
        else if (timerKind == TimerKind.Pomodoro)
        {
            var s = ThemeStore.Settings;
            foreach (var (focus, rest) in PomodoroPresets)
            {
                var chip = Chip($"집중 {focus:0} · 휴식 {rest:0}", Math.Abs(s.FocusMinutes - focus) < 0.1 && Math.Abs(s.BreakMinutes - rest) < 0.1, () =>
                {
                    s.FocusMinutes = focus;
                    s.BreakMinutes = rest;
                    ThemeStore.SaveSettings();
                    timerRunning = false;
                    pomodoroBreak = false;
                    pomodoroRound = 1;
                    timerTotal = timerLeftAtPause = focus * 60;
                    RenderTimer();
                });
                chip.Margin = new Thickness(3, 0, 3, 6);
                TimerPresets.Children.Add(chip);
            }
        }
        TimerPresets.Visibility = TimerPresets.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TimerMeter.Visibility = timerKind == TimerKind.Stopwatch ? Visibility.Collapsed : Visibility.Visible;
        TimerSkip.Visibility = timerKind == TimerKind.Pomodoro ? Visibility.Visible : Visibility.Hidden;

        bool started = timerKind == TimerKind.Stopwatch ? stopwatchBase > 0 : timerLeftAtPause < timerTotal - 0.5;
        TimerStart.Content = timerRunning ? "일시정지" : started ? "계속" : "시작";
        RenderTimerDigits();
        lastTimerText = "\0"; // 접힌 섬 표시도 바로 다시 그리게
    }

    void RenderTimerDigits()
    {
        TimerDigits.Text = TimerText();
        TimerMeter.Track = (Brush)Resources["TrackBrush"];
        TimerMeter.Fill = (Brush)Resources["AccentBrush"];
        TimerMeter.Value = timerTotal > 0 ? 1 - TimerLeft / timerTotal : 0;
        TimerMeter.InvalidateVisual();
        TimerPhase.Text = timerKind switch
        {
            TimerKind.Pomodoro => (pomodoroBreak ? "휴식 · " : "집중 · ") + $"{pomodoroRound}번째" +
                                  (timerRunning ? $" · {DateTime.Now.AddSeconds(TimerLeft).ToString("tt h:mm", Korean)}에 끝나요" : ""),
            TimerKind.Timer => timerRunning ? $"{DateTime.Now.AddSeconds(TimerLeft).ToString("tt h:mm", Korean)}에 끝나요" : "숫자 위에서 휠을 굴리면 1분씩 바뀌어요",
            _ => timerRunning ? "재는 중" : stopwatchBase > 0 ? "멈춤" : "",
        };
        TimerPhase.Visibility = TimerPhase.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void UpdateToolHeights()
    {
        if (TimerLayer.Visibility == Visibility.Visible && TimerBody.DesiredSize.Height > 0) timerHeight = Math.Clamp(TimerBody.DesiredSize.Height, 160, 380);
        if (ShelfLayer.Visibility == Visibility.Visible && ShelfBody.DesiredSize.Height > 0) shelfHeight = Math.Clamp(ShelfBody.DesiredSize.Height, 160, 380);
        if (ClipLayer.Visibility == Visibility.Visible && ClipBody.DesiredSize.Height > 0) clipHeight = Math.Clamp(ClipBody.DesiredSize.Height, 120, 380);
        if (LaunchLayer.Visibility == Visibility.Visible && LaunchBody.DesiredSize.Height > 0) launchHeight = Math.Clamp(LaunchBody.DesiredSize.Height, 160, 400);
        if (HistoryLayer.Visibility == Visibility.Visible && HistoryBody.DesiredSize.Height > 0) historyHeight = Math.Clamp(HistoryBody.DesiredSize.Height, 120, 420);
        if (NotesLayer.Visibility == Visibility.Visible && NotesBody.DesiredSize.Height > 0) notesHeight = Math.Clamp(NotesBody.DesiredSize.Height, 140, 420);
        if (DrivesLayer.Visibility == Visibility.Visible && DrivesBody.DesiredSize.Height > 0) drivesHeight = Math.Clamp(DrivesBody.DesiredSize.Height, 120, 420);
        if (WeatherLayer.Visibility == Visibility.Visible && WeatherBody.DesiredSize.Height > 0) weatherHeight = Math.Clamp(WeatherBody.DesiredSize.Height, 140, 440);
        if (WhatsNewLayer.Visibility == Visibility.Visible && WhatsNewBody.DesiredSize.Height > 0) whatsNewHeight = Math.Clamp(WhatsNewBody.DesiredSize.Height, 120, 420);
    }
}
