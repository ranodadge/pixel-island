using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace DynamicIsland;

/// <summary>제어 센터의 빠른 설정(다크 모드·야간 조명·방해 금지·전원 모드)과 한/영·Caps Lock 표시.</summary>
public partial class IslandWindow
{
    readonly InputIndicator inputIndicator = new();
    bool dndOn;

    // ───────────────────────── 빠른 설정 ─────────────────────────

    void UpdateQuickTiles()
    {
        dndOn = QuickSettings.DoNotDisturb;
        var power = QuickSettings.PowerMode;
        Paint(DarkTile, QuickSettings.DarkMode);
        Paint(NightTile, QuickSettings.NightLight == true);
        Paint(DndTile, dndOn);
        Paint(PowerTile, power == QuickSettings.Performance);
        PowerTileText.Text = QuickSettings.PowerModeName(power);
        PowerTile.Opacity = power == null ? 0.45 : 1;
    }

    /// <summary>켜진 칸은 강조색, 꺼진 칸은 옅은 바탕.</summary>
    static void Paint(Button tile, bool on)
    {
        if (on)
        {
            tile.SetResourceReference(BackgroundProperty, "AccentBrush");
            tile.SetResourceReference(ForegroundProperty, "OnAccentBrush");
        }
        else
        {
            tile.SetResourceReference(BackgroundProperty, "TrackBrush");
            tile.SetResourceReference(ForegroundProperty, "TextBrush");
        }
    }

    static void OpenSettings(string page)
    {
        try { Process.Start(new ProcessStartInfo(page) { UseShellExecute = true }); }
        catch (Exception ex) { App.Log(ex); }
    }

    void DarkTile_Click(object sender, RoutedEventArgs e)
    {
        bool dark = !QuickSettings.DarkMode;
        if (!QuickSettings.SetDarkMode(dark)) { OpenSettings("ms-settings:colors"); return; }
        UpdateQuickTiles();
    }

    void NightTile_Click(object sender, RoutedEventArgs e)
    {
        bool? now = QuickSettings.NightLight;
        if (now == null || !QuickSettings.SetNightLight(!now.Value))
        {
            OpenSettings("ms-settings:nightlight"); // 이 윈도우 버전에서 직접 바꿀 수 없으면 설정 화면을 연다
            return;
        }
        UpdateQuickTiles();
    }

    void DndTile_Click(object sender, RoutedEventArgs e)
    {
        bool on = !QuickSettings.DoNotDisturb;
        if (!QuickSettings.SetDoNotDisturb(on)) { OpenSettings("ms-settings:notifications"); return; }
        UpdateQuickTiles();
        // 윈도우가 상태를 알리는 데 잠깐 걸려서, 조금 뒤에 한 번 더 읽는다
        Dispatcher.BeginInvoke(async () => { await Task.Delay(700); UpdateQuickTiles(); });
    }

    void PowerTile_Click(object sender, RoutedEventArgs e)
    {
        var now = QuickSettings.PowerMode;
        if (now == null) { OpenSettings("ms-settings:powersleep"); return; }
        var next = now == QuickSettings.Efficiency ? QuickSettings.Balanced
                 : now == QuickSettings.Balanced ? QuickSettings.Performance
                 : QuickSettings.Efficiency;
        if (!QuickSettings.SetPowerMode(next)) { OpenSettings("ms-settings:powersleep"); return; }
        UpdateQuickTiles();
    }

    // ───────────────────────── 한/영 · Caps Lock ─────────────────────────

    void StartInputIndicator()
    {
        dndOn = QuickSettings.DoNotDisturb;
        inputIndicator.Changed += state =>
        {
            if (!ThemeStore.Settings.InputToasts || current != null) return;
            switch (state)
            {
                case InputIndicator.State.Korean: ShowToast("한", "한글", "", null, seconds: 1.3, minWidth: 150); break;
                case InputIndicator.State.English: ShowToast("A", "영어", "", null, seconds: 1.3, minWidth: 150); break;
                case InputIndicator.State.CapsOn: ShowToast("A", "Caps Lock 켜짐", "", (Brush)Resources["AccentBrush"], seconds: 1.5, minWidth: 150); break;
                case InputIndicator.State.CapsOff: ShowToast("a", "Caps Lock 꺼짐", "", null, seconds: 1.3, minWidth: 150); break;
            }
        };
        inputIndicator.Start();
        Closed += (_, _) => inputIndicator.Stop();
    }

    // ───────────────────────── 새로운 기능 ─────────────────────────

    bool whatsNewOpen;
    double whatsNewHeight = 260;

    /// <summary>업데이트 뒤 이번 버전에서 바뀐 점을 보여 준다. peek초 동안 펼쳐 두고, 마우스를 올리면 계속 열려 있다.</summary>
    public async void ShowWhatsNew(double peekSeconds = 0)
    {
        WhatsNewSub.Text = Updater.CurrentText;
        WhatsNewItems.Children.Clear();
        WhatsNewItems.Children.Add(Line("불러오는 중…", sub: true));
        OpenTool("whatsnew");
        if (peekSeconds > 0) { peek = peekSeconds; peekControl = true; expanded = false; }

        string? notes = await Updater.NotesAsync(Updater.Current);
        WhatsNewItems.Children.Clear();
        var lines = WhatsNew.Parse(notes ?? "");
        if (lines.Count == 0)
        {
            WhatsNewItems.Children.Add(Line("바뀐 점을 불러오지 못했어요. 릴리스 페이지에서 볼 수 있어요.", sub: true));
            return;
        }
        foreach (var (kind, text) in lines)
            WhatsNewItems.Children.Add(kind switch
            {
                WhatsNew.Kind.Header => Line(text, header: true),
                WhatsNew.Kind.Bullet => Bullet(text),
                _ => Line(text, sub: true),
            });
    }

    TextBlock Line(string text, bool header = false, bool sub = false)
    {
        var t = new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap,
            FontSize = header ? 12.5 : 12, FontWeight = header ? FontWeights.SemiBold : FontWeights.Normal,
            Margin = new Thickness(2, header && WhatsNewItems.Children.Count > 0 ? 10 : 2, 2, 3),
        };
        t.SetResourceReference(TextBlock.ForegroundProperty, sub ? "SubBrush" : "TextBrush");
        return t;
    }

    FrameworkElement Bullet(string text)
    {
        var g = new Grid { Margin = new Thickness(2, 2, 2, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var dot = new System.Windows.Shapes.Ellipse { Width = 4, Height = 4, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(3, 7, 0, 0) };
        dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
        g.Children.Add(dot);
        var t = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        Grid.SetColumn(t, 1);
        g.Children.Add(t);
        return g;
    }

    void WhatsNewClose_Click(object sender, RoutedEventArgs e)
    {
        peek = 0;
        expanded = false;
        showControl = false;
        CloseTools();
    }

    void WhatsNewPage_Click(object sender, RoutedEventArgs e) => OpenUri($"{Updater.ReleasesPage}/tag/{Updater.CurrentText}");
}

/// <summary>릴리스 메모(마크다운)에서 "새로운 기능"으로 보여 줄 줄만 뽑는다 (설치 방법·개인 정보 같은 절은 뺀다).</summary>
public static class WhatsNew
{
    public enum Kind { Header, Bullet, Text }

    static readonly string[] SkipSections = { "설치", "개인 정보", "개인정보", "Install", "Privacy" };

    public static List<(Kind, string)> Parse(string markdown)
    {
        var result = new List<(Kind, string)>();
        bool skipping = false;
        foreach (var raw in markdown.Replace("\r", "").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('#'))
            {
                string title = Clean(line.TrimStart('#'));
                skipping = SkipSections.Any(s => title.Contains(s, StringComparison.OrdinalIgnoreCase));
                if (!skipping && title.Length > 0) result.Add((Kind.Header, title));
                continue;
            }
            if (skipping || line.StartsWith('>')) continue;
            if (line.StartsWith("- ") || line.StartsWith("* ")) result.Add((Kind.Bullet, Clean(line[2..])));
            else if (line.StartsWith("**") && line.Contains("**", StringComparison.Ordinal)) result.Add((Kind.Header, Clean(line)));
            else result.Add((Kind.Text, Clean(line)));
            if (result.Count >= 40) break;
        }
        return result;
    }

    static string Clean(string s) => s.Replace("**", "").Replace("`", "").Trim();
}
