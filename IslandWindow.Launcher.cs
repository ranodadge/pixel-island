using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DynamicIsland;

/// <summary>즐겨찾기: 자주 여는 앱·폴더·파일·웹사이트를 섬에 고정해 두고 한 번에 연다.</summary>
public partial class IslandWindow
{
    bool launchOpen;
    double launchClosedAt = -100;
    bool launchPicking;
    double launchHeight = 220;

    void LaunchTile_Click(object sender, RoutedEventArgs e) => OpenTool("launch");

    static bool IsUrl(string s) => s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>"youtube.com" 같은 입력을 https 주소로. 주소처럼 보이지 않으면 null.</summary>
    static string? NormalizeUrl(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || text.Contains(' ')) return null;
        if (!IsUrl(text))
        {
            if (!text.Contains('.')) return null;
            text = "https://" + text;
        }
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Host.Contains('.') && uri.Host.Any(char.IsLetter) ? uri.ToString() : null;
    }

    void AddFavorites(IEnumerable<string> items)
    {
        var list = ThemeStore.Settings.Favorites;
        int added = 0;
        foreach (var raw in items)
        {
            string item = raw.Trim();
            if (!File.Exists(item) && !Directory.Exists(item))
            {
                item = NormalizeUrl(item) ?? "";
                if (item.Length == 0) continue;
            }
            if (list.Contains(item, StringComparer.OrdinalIgnoreCase)) continue;
            list.Add(item);
            added++;
        }
        if (list.Count > 40) list.RemoveRange(0, list.Count - 40);
        if (added > 0)
        {
            ThemeStore.SaveSettings();
            Stage.React("hello");
        }
        RenderLaunch();
    }

    void LaunchAdd_Click(object sender, RoutedEventArgs e)
    {
        if (calcResult != null) CopyCalc();
        else AddTypedFavorite();
    }

    // ───────────────────────── 빠른 계산·변환 ─────────────────────────

    QuickCalc.Result? calcResult;
    int calcVersion;

    void CalcRow_Click(object sender, MouseButtonEventArgs e) => CopyCalc();

    void CopyCalc()
    {
        if (calcResult == null) return;
        try { Clipboard.SetText(calcResult.Copy); } catch (Exception ex) { App.Log(ex); return; }
        CalcHint.Text = "복사했어요";
    }

    void ShowCalc(QuickCalc.Result? r, string? waiting = null)
    {
        calcResult = r;
        CalcRow.Visibility = r != null || waiting != null ? Visibility.Visible : Visibility.Collapsed;
        CalcText.Text = r?.Display ?? waiting ?? "";
        CalcText.Opacity = r != null ? 1 : 0.6;
        CalcNote.Text = r?.Note ?? "";
        CalcNote.Visibility = r?.Note != null ? Visibility.Visible : Visibility.Collapsed;
        CalcHint.Text = r != null ? "Enter · 복사" : "";
        LaunchAddBtn.Content = r != null ? "복사" : "추가";
        System.Windows.Automation.AutomationProperties.SetName(LaunchAddBtn, r != null ? "계산 결과 복사" : "웹사이트 추가");
    }

    async void UpdateCalc()
    {
        int v = ++calcVersion;
        string text = LaunchInput.Text;
        var r = QuickCalc.Evaluate(text);
        if (r != null || !QuickCalc.LooksLikeCurrency(text, out var from, out var to, out double amount))
        {
            ShowCalc(r);
            return;
        }
        ShowCalc(null, "환율 불러오는 중…");
        await Task.Delay(250); // 다 칠 때까지 잠깐 기다린다
        if (v != calcVersion) return;
        var money = await QuickCalc.CurrencyAsync(from, to, amount);
        if (v != calcVersion) return;
        if (money != null) ShowCalc(money);
        else ShowCalc(null, "환율을 불러오지 못했어요");
    }

    /// <summary>파일 고르기 창으로 앱·파일 추가. 바로가기(.lnk)는 바로가기 그대로 담는다.</summary>
    void LaunchPick_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "즐겨찾기에 추가할 앱이나 파일", Multiselect = true, DereferenceLinks = false,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu) + "\\Programs",
            Filter = "앱과 바로가기|*.exe;*.lnk;*.url;*.appref-ms|모든 파일|*.*",
        };
        launchPicking = true; // 고르는 동안 섬이 접히지 않게
        try
        {
            if (dialog.ShowDialog(this) == true) AddFavorites(dialog.FileNames);
        }
        finally { launchPicking = false; }
        OpenTool("launch");
    }

    void LaunchPickFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "즐겨찾기에 추가할 폴더", Multiselect = true };
        launchPicking = true;
        try
        {
            if (dialog.ShowDialog(this) == true) AddFavorites(dialog.FolderNames);
        }
        finally { launchPicking = false; }
        OpenTool("launch");
    }

    void LaunchInput_MouseDown(object sender, MouseButtonEventArgs e) => SetInputMode(true, LaunchInput);

    void LaunchInput_Changed(object sender, TextChangedEventArgs e)
    {
        LaunchPlaceholder.Visibility = LaunchInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateCalc();
    }

    void LaunchInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (calcResult != null) CopyCalc();
            else AddTypedFavorite();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape) { LaunchInput.Clear(); SetInputMode(false); e.Handled = true; }
    }

    void AddTypedFavorite()
    {
        string text = LaunchInput.Text.Trim();
        if (text.Length == 0) { SetInputMode(true, LaunchInput); return; }
        if (NormalizeUrl(text) == null)
        {
            LaunchSub.Text = "주소를 확인해 주세요";
            return;
        }
        LaunchInput.Clear();
        AddFavorites(new[] { text });
    }

    static string FavoriteName(string item)
    {
        if (IsUrl(item))
        {
            try
            {
                string host = new Uri(item).Host;
                return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
            }
            catch { return item; }
        }
        if (Directory.Exists(item)) return Path.GetFileName(item.TrimEnd('\\')) is { Length: > 0 } n ? n : item;
        if (item.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var desc = FileVersionInfo.GetVersionInfo(item).FileDescription?.Trim();
                if (!string.IsNullOrEmpty(desc) && desc.Length <= 30) return desc;
            }
            catch { }
        }
        return Path.GetFileNameWithoutExtension(item);
    }

    void RenderLaunch()
    {
        var list = ThemeStore.Settings.Favorites;
        LaunchItems.Children.Clear();
        foreach (var item in list.ToList()) LaunchItems.Children.Add(FavoriteTile(item));
        LaunchEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LaunchDash.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LaunchSub.Text = list.Count > 0 ? $"{list.Count}개" : "";
    }

    FrameworkElement FavoriteTile(string item)
    {
        bool url = IsUrl(item);
        bool exists = url || File.Exists(item) || Directory.Exists(item);
        string name = FavoriteName(item);

        FrameworkElement icon;
        if (url)
        {
            // 웹사이트는 첫 글자 동그라미 (사이트 아이콘을 받으려고 외부에 요청하지 않는다)
            var circle = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), HorizontalAlignment = HorizontalAlignment.Center };
            circle.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            var letter = new TextBlock
            {
                Text = name.Length > 0 ? name[..1].ToUpperInvariant() : "?", FontSize = 15, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            letter.SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
            circle.Child = letter;
            icon = circle;
        }
        else
        {
            var img = new Image { Width = 34, Height = 34, Source = IconFor(item), Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            icon = img;
        }

        var label = new TextBlock
        {
            Text = name, FontSize = 10.5, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(2, 5, 2, 0),
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var stack = new StackPanel { Margin = new Thickness(0, 9, 0, 0) };
        stack.Children.Add(icon);
        stack.Children.Add(label);

        var remove = new Button
        {
            Style = (Style)FindResource("IconBtn"), Content = "", FontSize = 8, Width = 18, Height = 18, Margin = new Thickness(0, 2, 2, 0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Opacity = 0, ToolTip = "즐겨찾기에서 빼기",
        };
        System.Windows.Automation.AutomationProperties.SetName(remove, "즐겨찾기에서 빼기: " + name);
        remove.Click += (_, _) =>
        {
            ThemeStore.Settings.Favorites.Remove(item);
            ThemeStore.SaveSettings();
            RenderLaunch();
        };

        var tile = new Grid
        {
            Width = 70, Height = 74, Margin = new Thickness(1), Background = Brushes.Transparent, Cursor = Cursors.Hand,
            Opacity = exists ? 1 : 0.4, ToolTip = exists ? item : "찾을 수 없어요\n" + item,
        };
        var hoverBg = new Border { CornerRadius = new CornerRadius(12), Opacity = 0 };
        hoverBg.SetResourceReference(Border.BackgroundProperty, "TrackBrush");
        tile.Children.Add(hoverBg);
        tile.Children.Add(stack);
        tile.Children.Add(remove);
        tile.MouseEnter += (_, _) => hoverBg.Opacity = remove.Opacity = 1;
        tile.MouseLeave += (_, _) => { hoverBg.Opacity = 0; remove.Opacity = 0; };
        tile.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && IsInside(d, remove)) return;
            if (!exists) return;
            try { Process.Start(new ProcessStartInfo(item) { UseShellExecute = true }); }
            catch (Exception ex) { App.Log(ex); return; }
            // 열고 나면 섬을 접는다
            expanded = false;
            showControl = false;
            CloseTools();
        };
        System.Windows.Automation.AutomationProperties.SetName(tile, "열기: " + name);
        return tile;
    }
}
