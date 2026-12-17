using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace DynamicIsland;

/// <summary>날씨 화면(지금 · 시간별 · 날짜별)과 접힌 섬의 기온 표시. 30분마다 새로 받는다.</summary>
public partial class IslandWindow
{
    bool weatherOpen, weatherSearching, weatherLoading;
    double weatherHeight = 320;
    WeatherReport? weather;
    string weatherError = "";
    readonly DispatcherTimer weatherTimer = new() { Interval = TimeSpan.FromMinutes(30) };

    bool HasWeatherPlace => ThemeStore.Settings.WeatherLat != null && ThemeStore.Settings.WeatherLon != null;

    void WeatherTile_Click(object sender, RoutedEventArgs e) => OpenTool("weather");

    void StartWeather()
    {
        weatherTimer.Tick += (_, _) => { if (ThemeStore.Settings.ShowWeather || weatherOpen) _ = LoadWeather(); }; // 꺼 두면 날씨 화면을 열 때만 받는다
        weatherTimer.Start();
        if (HasWeatherPlace && ThemeStore.Settings.ShowWeather)
        {
            // 켜자마자 인터넷이 아직 안 잡혔을 수 있어 조금 뒤에 받는다
            var first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            first.Tick += (_, _) => { first.Stop(); _ = LoadWeather(); };
            first.Start();
        }
        RenderWeatherChip();
    }

    void OpenWeather()
    {
        weatherSearching = !HasWeatherPlace;
        RenderWeather();
        // 오래된 날씨(20분 넘게 지남)면 열 때 새로 받는다
        if (HasWeatherPlace && (weather == null || DateTime.Now - weather.Fetched > TimeSpan.FromMinutes(20))) _ = LoadWeather();
    }

    async Task LoadWeather()
    {
        var s = ThemeStore.Settings;
        if (s.WeatherLat is not double lat || s.WeatherLon is not double lon || weatherLoading) return;
        weatherLoading = true;
        if (weatherOpen) WeatherSub.Text = "불러오는 중…";
        try
        {
            weather = await WeatherService.FetchAsync(lat, lon);
            weatherError = "";
        }
        catch (Exception ex)
        {
            if (ex is not (System.Net.Http.HttpRequestException or TaskCanceledException)) App.Log(ex);
            weatherError = "날씨를 불러오지 못했어요. 인터넷 연결을 확인해 주세요.";
        }
        finally { weatherLoading = false; }
        RenderWeatherChip();
        if (weatherOpen) RenderWeather();
    }

    // ───────────────────────── 접힌 섬 · 타일 ─────────────────────────

    void RenderWeatherChip()
    {
        bool show = ThemeStore.Settings.ShowWeather && weather != null && HasWeatherPlace;
        if (WeatherChip.Visibility != (show ? Visibility.Visible : Visibility.Collapsed))
        {
            WeatherChip.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            layoutDirty = true;
        }
        if (weather != null)
        {
            var icon = WeatherIcons.For(weather.Now.Code, weather.Now.Day);
            WeatherChipIcon.Source = icon;
            WeatherChipText.Text = $"{Math.Round(weather.Now.Temp):0}°";
            WeatherChip.ToolTip = $"{ThemeStore.Settings.WeatherPlace} · {WeatherService.Describe(weather.Now.Code)}";
            WeatherTileIcon.Source = icon;
            WeatherTileGlyph.Visibility = Visibility.Collapsed;
            WeatherTileText.Text = $"{Math.Round(weather.Now.Temp):0}° {ShortDescribe(weather.Now.Code)}";
        }
        else
        {
            WeatherTileIcon.Source = null;
            WeatherTileGlyph.Visibility = Visibility.Visible;
            WeatherTileText.Text = "날씨";
        }
        // 비가 오면 캐릭터가 우산을 쓴다
        Stage.Raining = (weather != null && HasWeatherPlace && WeatherService.IsRain(weather.Now.Code))
                        || Environment.GetEnvironmentVariable("DYNAMICISLAND_TEST_RAIN") == "1"; // 개발 중 우산 확인용
    }

    static string ShortDescribe(int code)
    {
        string d = WeatherService.Describe(code);
        return d.Length > 4 ? d.Split(' ').Last() : d;
    }

    // ───────────────────────── 날씨 화면 ─────────────────────────

    void RenderWeather()
    {
        var s = ThemeStore.Settings;
        WeatherTitle.Text = HasWeatherPlace && s.WeatherPlace is { Length: > 0 } place ? place : "날씨";
        WeatherSearchPanel.Visibility = weatherSearching ? Visibility.Visible : Visibility.Collapsed;
        bool hasReport = weather != null && HasWeatherPlace;
        WeatherReportPanel.Visibility = hasReport && !weatherSearching ? Visibility.Visible : Visibility.Collapsed;
        WeatherSub.Text = weatherLoading ? "불러오는 중…" : weather != null ? $"{weather.Fetched:H:mm} 기준" : "";

        WeatherNote.Text = weatherSearching
            ? "날씨는 Open-Meteo(open-meteo.com)에서 받아요. 고른 지역의 대략적인 좌표만 보내요."
            : weatherError.Length > 0 ? weatherError
            : !HasWeatherPlace ? "지역을 골라 주세요" : "";
        WeatherNote.Visibility = WeatherNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (!hasReport) return;
        var w = weather!;
        WeatherBigIcon.Source = WeatherIcons.For(w.Now.Code, w.Now.Day);
        WeatherTemp.Text = $"{Math.Round(w.Now.Temp):0}°";
        WeatherDesc.Text = WeatherService.Describe(w.Now.Code);
        var today = w.Days.FirstOrDefault();
        WeatherHiLo.Text = today != null ? $"최고 {Math.Round(today.Max):0}° · 최저 {Math.Round(today.Min):0}°" : "";
        WeatherFeels.Text = $"체감 {Math.Round(w.Now.Feels):0}° · 습도 {w.Now.Humidity}%";
        WeatherMore.Text = $"바람 {w.Now.Wind:0.#}m/s" + (today != null && today.Rain > 0 ? $" · 오늘 비 {today.Rain}%" : "");

        // 시간별: 앞으로 2시간 간격 6칸
        WeatherHours.Children.Clear();
        foreach (var h in w.Hours.Where((_, i) => i % 2 == 0).Take(6))
        {
            var cell = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var time = new TextBlock
            {
                Text = h == w.Hours[0] ? "지금" : h.Time.ToString(h.Time.Hour == 0 ? "M/d" : "H시", Korean),
                FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center,
            };
            time.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
            var icon = new Image { Source = WeatherIcons.For(h.Code, h.Day), Width = 24, Height = 24, Margin = new Thickness(0, 3, 0, 2) };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.NearestNeighbor);
            var temp = new TextBlock { Text = $"{Math.Round(h.Temp):0}°", FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            temp.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            cell.Children.Add(time);
            cell.Children.Add(icon);
            cell.Children.Add(temp);
            if (h.Rain >= 30)
            {
                var rain = new TextBlock { Text = $"{h.Rain}%", FontSize = 9.5, HorizontalAlignment = HorizontalAlignment.Center, Foreground = RainBrush };
                cell.Children.Add(rain);
            }
            WeatherHours.Children.Add(cell);
        }

        // 날짜별: 5일, 최저~최고 막대
        WeatherDays.Children.Clear();
        var days = w.Days.Take(5).ToList();
        if (days.Count == 0) return;
        double lo = days.Min(d => d.Min), hi = Math.Max(days.Max(d => d.Max), lo + 1);
        foreach (var d in days)
        {
            var row = new Grid { Height = 25 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });

            var name = new TextBlock
            {
                Text = d.Date == w.Days[0].Date ? "오늘" : d.Date.ToString("ddd", Korean),
                FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                Foreground = d.Date.DayOfWeek == DayOfWeek.Sunday || CalendarStore.Holiday(d.Date) != null ? SundayBrush
                           : d.Date.DayOfWeek == DayOfWeek.Saturday ? SaturdayBrush : null,
            };
            if (name.Foreground == null) name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            row.Children.Add(name);

            var icon = new Image { Source = WeatherIcons.For(d.Code), Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.NearestNeighbor);
            Grid.SetColumn(icon, 1);
            row.Children.Add(icon);

            var rain = new TextBlock { Text = d.Rain >= 20 ? $"{d.Rain}%" : "", FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, Foreground = RainBrush, Margin = new Thickness(4, 0, 0, 0) };
            Grid.SetColumn(rain, 2);
            row.Children.Add(rain);

            var min = new TextBlock { Text = $"{Math.Round(d.Min):0}°", FontSize = 12, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            min.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
            Grid.SetColumn(min, 3);
            row.Children.Add(min);

            // 이번 5일 중 가장 추운~더운 범위 안에서 그날의 최저~최고를 막대로
            var bar = new Grid { Height = 5, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            var track = new Border { CornerRadius = new CornerRadius(2.5) };
            track.SetResourceReference(Border.BackgroundProperty, "TrackBrush");
            bar.Children.Add(track);
            var fill = new Border { CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left };
            fill.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            bar.Children.Add(fill);
            double from = (d.Min - lo) / (hi - lo), to = (d.Max - lo) / (hi - lo);
            bar.SizeChanged += (_, _) =>
            {
                fill.Margin = new Thickness(bar.ActualWidth * from, 0, 0, 0);
                fill.Width = Math.Max(5, bar.ActualWidth * (to - from));
            };
            Grid.SetColumn(bar, 4);
            row.Children.Add(bar);

            var max = new TextBlock { Text = $"{Math.Round(d.Max):0}°", FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            max.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            Grid.SetColumn(max, 5);
            row.Children.Add(max);
            WeatherDays.Children.Add(row);
        }
    }

    static readonly Brush RainBrush = Util.Brush("#5AC8FA");

    void WeatherRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (!HasWeatherPlace) { weatherSearching = true; RenderWeather(); return; }
        _ = LoadWeather();
    }

    void WeatherSearch_Click(object sender, RoutedEventArgs e)
    {
        weatherSearching = !weatherSearching || !HasWeatherPlace;
        WeatherResults.Children.Clear();
        RenderWeather();
        if (weatherSearching) SetInputMode(true, WeatherInput);
        else if (WeatherInput.IsKeyboardFocusWithin) SetInputMode(false);
    }

    // ───────────────────────── 지역 고르기 ─────────────────────────

    void WeatherInput_MouseDown(object sender, MouseButtonEventArgs e) => SetInputMode(true, WeatherInput);

    void WeatherInput_Changed(object sender, TextChangedEventArgs e) =>
        WeatherPlaceholder.Visibility = WeatherInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    void WeatherInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { _ = FindPlaces(); e.Handled = true; }
        else if (e.Key == Key.Escape)
        {
            WeatherInput.Clear();
            SetInputMode(false);
            if (HasWeatherPlace) { weatherSearching = false; RenderWeather(); }
            e.Handled = true;
        }
    }

    void WeatherFind_Click(object sender, RoutedEventArgs e) => _ = FindPlaces();

    async Task FindPlaces()
    {
        string query = WeatherInput.Text.Trim();
        if (query.Length == 0) { SetInputMode(true, WeatherInput); return; }
        WeatherResults.Children.Clear();
        WeatherResults.Children.Add(PlaceNote("찾는 중…"));
        List<WeatherPlace> places;
        try { places = await WeatherService.SearchAsync(query); }
        catch
        {
            WeatherResults.Children.Clear();
            WeatherResults.Children.Add(PlaceNote("찾지 못했어요. 인터넷 연결을 확인해 주세요."));
            return;
        }
        WeatherResults.Children.Clear();
        if (places.Count == 0) { WeatherResults.Children.Add(PlaceNote($"'{query}'을(를) 찾지 못했어요. 다른 이름으로 찾아보세요.")); return; }
        foreach (var p in places) WeatherResults.Children.Add(PlaceRow(p));
    }

    async void WeatherHere_Click(object sender, RoutedEventArgs e)
    {
        WeatherResults.Children.Clear();
        WeatherResults.Children.Add(PlaceNote("위치를 확인하는 중…"));
        var here = await WeatherService.HereAsync();
        WeatherResults.Children.Clear();
        if (here == null)
        {
            WeatherResults.Children.Add(PlaceNote("위치를 알 수 없어요. 윈도우 설정 > 개인 정보 및 보안 > 위치에서 '데스크톱 앱이 위치에 액세스하도록 허용'을 켜거나, 도시 이름으로 찾아 주세요."));
            return;
        }
        UsePlace(here);
    }

    TextBlock PlaceNote(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 4, 4, 2) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
        return t;
    }

    FrameworkElement PlaceRow(WeatherPlace p)
    {
        var row = new Grid { Height = 32, Background = Brushes.Transparent, Cursor = Cursors.Hand };
        var bg = new Border { CornerRadius = new CornerRadius(9), Opacity = 0 };
        bg.SetResourceReference(Border.BackgroundProperty, "TrackBrush");
        row.Children.Add(bg);
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        var name = new System.Windows.Documents.Run(p.Name) { FontSize = 12.5, FontWeight = FontWeights.SemiBold };
        name.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextBrush");
        var detail = new System.Windows.Documents.Run(p.Detail.Length > 0 ? "  " + p.Detail : "") { FontSize = 11 };
        detail.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "SubBrush");
        text.Inlines.Add(name);
        text.Inlines.Add(detail);
        row.Children.Add(text);
        row.MouseEnter += (_, _) => bg.Opacity = 1;
        row.MouseLeave += (_, _) => bg.Opacity = 0;
        row.MouseLeftButtonUp += (_, _) => UsePlace(p);
        System.Windows.Automation.AutomationProperties.SetName(row, $"지역 고르기: {p.Name} {p.Detail}");
        return row;
    }

    void UsePlace(WeatherPlace p)
    {
        var s = ThemeStore.Settings;
        s.WeatherPlace = p.Name;
        s.WeatherLat = Math.Round(p.Lat, 2);
        s.WeatherLon = Math.Round(p.Lon, 2);
        ThemeStore.SaveSettings();
        WeatherInput.Clear();
        WeatherResults.Children.Clear();
        if (WeatherInput.IsKeyboardFocusWithin) SetInputMode(false);
        weatherSearching = false;
        weather = null;
        RenderWeather();
        _ = LoadWeather();
    }
}
