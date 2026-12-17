using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DynamicIsland;

public sealed record WeatherPlace(string Name, string Detail, double Lat, double Lon);
public sealed record WeatherNow(double Temp, double Feels, int Humidity, double Wind, int Code, bool Day);
public sealed record WeatherHour(DateTime Time, double Temp, int Code, int Rain, bool Day);
public sealed record WeatherDay(DateTime Date, int Code, double Min, double Max, int Rain);
public sealed record WeatherReport(WeatherNow Now, List<WeatherHour> Hours, List<WeatherDay> Days, DateTime Fetched);

/// <summary>
/// 날씨는 무료 날씨 서비스 Open-Meteo(open-meteo.com)에서 받는다. API 키나 계정이 필요 없고,
/// 보내는 것은 고른 지역의 좌표(소수 둘째 자리까지, 1km 정도로 뭉갠 값)와 지역을 찾을 때 입력한 이름뿐이다.
/// </summary>
public static class WeatherService
{
    static readonly HttpClient http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"DynamicIsland/{Updater.CurrentText.TrimStart('v')} (+https://github.com/ranodadge/pixel-island)");
        return c;
    }

    static string F(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    public static async Task<WeatherReport> FetchAsync(double lat, double lon)
    {
        string url = $"https://api.open-meteo.com/v1/forecast?latitude={F(lat)}&longitude={F(lon)}" +
                     "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,is_day" +
                     "&hourly=temperature_2m,weather_code,precipitation_probability,is_day" +
                     "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max" +
                     "&timezone=auto&forecast_days=7&wind_speed_unit=ms";
        using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
        var root = doc.RootElement;

        var c = root.GetProperty("current");
        var now = new WeatherNow(
            Num(c, "temperature_2m"), Num(c, "apparent_temperature"), (int)Math.Round(Num(c, "relative_humidity_2m")),
            Num(c, "wind_speed_10m"), (int)Num(c, "weather_code"), Num(c, "is_day") > 0.5);
        DateTime nowTime = Time(c.GetProperty("time").GetString());

        var h = root.GetProperty("hourly");
        var times = h.GetProperty("time").EnumerateArray().Select(x => Time(x.GetString())).ToList();
        var temps = Array(h, "temperature_2m");
        var codes = Array(h, "weather_code");
        var rains = Array(h, "precipitation_probability");
        var days = Array(h, "is_day");
        var hours = new List<WeatherHour>();
        var thisHour = new DateTime(nowTime.Year, nowTime.Month, nowTime.Day, nowTime.Hour, 0, 0);
        for (int i = 0; i < times.Count && hours.Count < 24; i++)
        {
            if (times[i] < thisHour) continue;
            hours.Add(new WeatherHour(times[i], At(temps, i), (int)At(codes, i), (int)Math.Round(At(rains, i)), At(days, i) > 0.5));
        }

        var d = root.GetProperty("daily");
        var dates = d.GetProperty("time").EnumerateArray().Select(x => DateTime.ParseExact(x.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList();
        var dCodes = Array(d, "weather_code");
        var maxs = Array(d, "temperature_2m_max");
        var mins = Array(d, "temperature_2m_min");
        var dRains = Array(d, "precipitation_probability_max");
        var dayList = new List<WeatherDay>();
        for (int i = 0; i < dates.Count; i++)
            dayList.Add(new WeatherDay(dates[i], (int)At(dCodes, i), At(mins, i), At(maxs, i), (int)Math.Round(At(dRains, i))));

        return new WeatherReport(now, hours, dayList, DateTime.Now);
    }

    static DateTime Time(string? s) => DateTime.ParseExact(s ?? "", "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
    static double Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    static List<double?> Array(JsonElement e, string name) =>
        e.TryGetProperty(name, out var arr) ? arr.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? x.GetDouble() : (double?)null).ToList() : new();
    static double At(List<double?> list, int i) => i < list.Count ? list[i] ?? 0 : 0;

    /// <summary>
    /// 도시 이름으로 지역을 찾는다 (한국어 이름으로 돌려받는다). 이 서비스는 "서울", "부산"처럼 짧은 한글 이름을 잘 못 찾아서
    /// "서울특별시", "부산광역시", "수원시"처럼 행정 구역 이름을 붙인 것도 같이 찾고, 인구가 많은 곳부터 보여 준다.
    /// </summary>
    public static async Task<List<WeatherPlace>> SearchAsync(string name)
    {
        name = name.Trim();
        var queries = new List<string> { name };
        bool hangul = name.Any(ch => ch is >= '\uAC00' and <= '\uD7A3');
        if (hangul && !"시도구군읍면".Contains(name[^1]))
            foreach (var suffix in new[] { "시", "특별시", "광역시", "특별자치시", "특별자치도", "구", "군" }) queries.Add(name + suffix);

        var all = await Task.WhenAll(queries.Select(async q =>
        {
            try { return await SearchOnceAsync(q); }
            catch (Exception) when (q != name) { return new List<(WeatherPlace, long)>(); }
        }));
        return all.SelectMany(x => x)
            .GroupBy(x => (Math.Round(x.Item1.Lat, 1), Math.Round(x.Item1.Lon, 1), x.Item1.Name))
            .Select(g => g.OrderByDescending(x => x.Item2).First())
            .OrderByDescending(x => x.Item1.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(x => x.Item2)
            .Take(6)
            .Select(x => x.Item1)
            .ToList();
    }

    static async Task<List<(WeatherPlace, long)>> SearchOnceAsync(string name)
    {
        string url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(name)}&count=6&language=ko&format=json";
        using var doc = JsonDocument.Parse(await http.GetStringAsync(url));
        var list = new List<(WeatherPlace, long)>();
        if (!doc.RootElement.TryGetProperty("results", out var results)) return list;
        foreach (var r in results.EnumerateArray())
        {
            string n = r.TryGetProperty("name", out var nn) ? nn.GetString() ?? "" : "";
            if (n.Length == 0 || !r.TryGetProperty("latitude", out var lat) || !r.TryGetProperty("longitude", out var lon)) continue;
            var detail = new[] { "admin1", "country" }
                .Select(k => r.TryGetProperty(k, out var v) ? v.GetString() : null)
                .Where(s => !string.IsNullOrEmpty(s) && s != n).Distinct();
            long population = r.TryGetProperty("population", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt64() : 0;
            list.Add((new WeatherPlace(n, string.Join(", ", detail), lat.GetDouble(), lon.GetDouble()), population));
        }
        return list;
    }
    /// <summary>윈도우 위치 서비스로 지금 있는 곳 (설정 > 개인 정보 > 위치에서 데스크톱 앱 허용이 켜져 있어야 한다).</summary>
    public static async Task<WeatherPlace?> HereAsync()
    {
        try
        {
            var access = await Windows.Devices.Geolocation.Geolocator.RequestAccessAsync();
            if (access != Windows.Devices.Geolocation.GeolocationAccessStatus.Allowed) return null;
            var locator = new Windows.Devices.Geolocation.Geolocator { DesiredAccuracy = Windows.Devices.Geolocation.PositionAccuracy.Default };
            var pos = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(10));
            var p = pos.Coordinate.Point.Position;
            return new WeatherPlace("현재 위치", "", Math.Round(p.Latitude, 2), Math.Round(p.Longitude, 2));
        }
        catch (Exception ex) { App.Log(ex); return null; }
    }

    // ───────────────────────── 날씨 설명 ─────────────────────────

    public static string Describe(int code) => code switch
    {
        0 => "맑음",
        1 => "대체로 맑음",
        2 => "구름 조금",
        3 => "흐림",
        45 or 48 => "안개",
        51 or 53 or 55 => "이슬비",
        56 or 57 => "어는 이슬비",
        61 => "약한 비",
        63 => "비",
        65 => "강한 비",
        66 or 67 => "어는 비",
        71 => "약한 눈",
        73 => "눈",
        75 => "많은 눈",
        77 => "싸락눈",
        80 or 81 => "소나기",
        82 => "강한 소나기",
        85 or 86 => "소낙눈",
        95 => "뇌우",
        96 or 99 => "우박 동반 뇌우",
        _ => "",
    };

    /// <summary>비(이슬비·소나기·뇌우 포함)가 오는지 — 캐릭터가 우산을 쓴다.</summary>
    public static bool IsRain(int code) => code is >= 51 and <= 67 or >= 80 and <= 82 or >= 95;
    public static bool IsSnow(int code) => code is >= 71 and <= 77 or 85 or 86;
}

/// <summary>날씨 도트 아이콘 (16×16). 섬의 도트 캐릭터와 어울리도록 직접 찍는다.</summary>
public static class WeatherIcons
{
    public enum Kind { Clear, PartlyCloudy, Cloudy, Fog, Drizzle, Rain, Snow, Thunder }

    static readonly Dictionary<(Kind, bool), BitmapSource> cache = new();

    public static Kind KindOf(int code) => code switch
    {
        0 => Kind.Clear,
        1 or 2 => Kind.PartlyCloudy,
        3 => Kind.Cloudy,
        45 or 48 => Kind.Fog,
        >= 51 and <= 57 => Kind.Drizzle,
        >= 61 and <= 67 or >= 80 and <= 82 => Kind.Rain,
        >= 71 and <= 77 or 85 or 86 => Kind.Snow,
        >= 95 => Kind.Thunder,
        _ => Kind.Cloudy,
    };

    public static BitmapSource For(int code, bool day = true)
    {
        var kind = KindOf(code);
        bool night = !day && kind is Kind.Clear or Kind.PartlyCloudy;
        if (cache.TryGetValue((kind, night), out var bmp)) return bmp;
        bmp = Draw(kind, night);
        cache[(kind, night)] = bmp;
        return bmp;
    }

    const int N = 16;
    static readonly Color Sun = Color.FromRgb(0xFF, 0xD6, 0x0A), SunEdge = Color.FromRgb(0xFF, 0x9F, 0x0A),
        Moon = Color.FromRgb(0xFF, 0xE8, 0x9C), Cloud = Color.FromRgb(0xF2, 0xF3, 0xF7), CloudShade = Color.FromRgb(0xA9, 0xB1, 0xC2),
        DarkCloud = Color.FromRgb(0xC5, 0xCA, 0xD6), DarkShade = Color.FromRgb(0x84, 0x8C, 0x9E),
        Drop = Color.FromRgb(0x5A, 0xC8, 0xFA), Flake = Color.FromRgb(0xFF, 0xFF, 0xFF), Bolt = Color.FromRgb(0xFF, 0xD6, 0x0A),
        Mist = Color.FromRgb(0xC7, 0xCB, 0xD6);

    static BitmapSource Draw(Kind kind, bool night)
    {
        var px = new Color?[N, N];
        void Set(int x, int y, Color c) { if (x is >= 0 and < N && y is >= 0 and < N) px[x, y] = c; }

        void SunAt(double cx, double cy, double r, bool rays)
        {
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    double d = Math.Sqrt(Math.Pow(x + 0.5 - cx, 2) + Math.Pow(y + 0.5 - cy, 2));
                    if (d <= r - 0.9) Set(x, y, Sun);
                    else if (d <= r) Set(x, y, SunEdge);
                }
            if (!rays) return;
            for (int k = 0; k < 8; k++)
            {
                double a = k * Math.PI / 4;
                for (double t = r + 1.6; t <= r + 2.8; t += 0.6)
                    Set((int)Math.Floor(cx + Math.Cos(a) * t), (int)Math.Floor(cy + Math.Sin(a) * t), SunEdge);
            }
        }

        void MoonAt(double cx, double cy, double r)
        {
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    double d = Math.Sqrt(Math.Pow(x + 0.5 - cx, 2) + Math.Pow(y + 0.5 - cy, 2));
                    double cut = Math.Sqrt(Math.Pow(x + 0.5 - cx - r * 0.55, 2) + Math.Pow(y + 0.5 - cy + r * 0.35, 2));
                    if (d <= r && cut > r * 0.82) Set(x, y, Moon);
                }
        }

        // 뭉게구름: 동그라미 세 개 + 평평한 밑면. 아래쪽 두 줄은 그림자 색.
        void CloudAt(double ox, double oy, double s, Color fill, Color shade)
        {
            (double x, double y, double r)[] blobs = { (4.6, 9.6, 2.9), (8.6, 7.4, 3.9), (12.2, 9.8, 2.7) };
            int bottom = (int)Math.Floor(oy + 12.4 * s);
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    double fx = (x + 0.5 - ox) / s, fy = (y + 0.5 - oy) / s;
                    bool inside = blobs.Any(b => Math.Pow(fx - b.x, 2) + Math.Pow(fy - b.y, 2) <= b.r * b.r)
                                  || (fx >= 3.2 && fx <= 13.6 && fy >= 9.6 && fy <= 12.4);
                    if (!inside) continue;
                    Set(x, y, y >= bottom - 1 ? shade : fill);
                }
        }

        switch (kind)
        {
            case Kind.Clear:
                if (night) MoonAt(8, 8, 5.6);
                else SunAt(8, 8, 4.2, true);
                break;
            case Kind.PartlyCloudy:
                if (night) MoonAt(5.6, 5.4, 4.2);
                else SunAt(5.6, 5.6, 3.2, true);
                CloudAt(2.2, 2.6, 0.85, Cloud, CloudShade);
                break;
            case Kind.Cloudy:
                CloudAt(-0.3, 0.2, 1.0, Cloud, CloudShade);
                break;
            case Kind.Fog:
                CloudAt(-0.3, -2.6, 1.0, Cloud, CloudShade);
                foreach (var (y, x0, x1) in new[] { (11, 2, 13), (13, 4, 15), (15, 1, 11) })
                    for (int x = x0; x <= x1; x++) Set(x, y, Mist);
                break;
            case Kind.Drizzle:
            case Kind.Rain:
                CloudAt(-0.3, -2.8, 1.0, DarkCloud, DarkShade);
                bool heavy = kind == Kind.Rain;
                foreach (var (x, y) in heavy ? new[] { (4, 11), (8, 11), (12, 11), (3, 13), (7, 13), (11, 13) } : new[] { (5, 12), (10, 12), (7, 14) })
                {
                    Set(x, y, Drop);
                    if (heavy) Set(x, y + 1, Drop);
                }
                break;
            case Kind.Snow:
                CloudAt(-0.3, -2.8, 1.0, Cloud, CloudShade);
                foreach (var (x, y) in new[] { (4, 12), (9, 11), (13, 13), (6, 14), (11, 15) })
                {
                    Set(x, y, Flake);
                    if ((x + y) % 2 == 0) { Set(x - 1, y, Drop); Set(x + 1, y, Drop); }
                }
                break;
            case Kind.Thunder:
                CloudAt(-0.3, -3.0, 1.0, DarkCloud, DarkShade);
                foreach (var (x, y) in new[] { (9, 10), (8, 11), (7, 12), (8, 12), (9, 12), (8, 13), (7, 14), (6, 15) }) Set(x, y, Bolt);
                Set(4, 12, Drop); Set(4, 13, Drop); Set(12, 12, Drop); Set(12, 13, Drop);
                break;
        }

        var bytes = new byte[N * N * 4];
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                if (px[x, y] is not Color c) continue;
                int o = (y * N + x) * 4;
                bytes[o] = c.B; bytes[o + 1] = c.G; bytes[o + 2] = c.R; bytes[o + 3] = 255;
            }
        var bmp = BitmapSource.Create(N, N, 96, 96, PixelFormats.Bgra32, null, bytes, N * 4);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>개발·확인용: 아이콘을 모두 한 장의 PNG로 저장한다.</summary>
    public static void SaveSheet(string path)
    {
        int[] codes = { 0, 2, 3, 45, 53, 63, 73, 95 };
        const int Scale = 4, Cell = N * Scale + 8;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Black, null, new System.Windows.Rect(0, 0, Cell * codes.Length, Cell * 2));
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.NearestNeighbor);
            for (int i = 0; i < codes.Length; i++)
                for (int row = 0; row < 2; row++)
                    dc.DrawImage(For(codes[i], row == 0), new System.Windows.Rect(i * Cell + 4, row * Cell + 4, N * Scale, N * Scale));
        }
        var rtb = new RenderTargetBitmap(Cell * codes.Length, Cell * 2, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = System.IO.File.Create(path);
        enc.Save(fs);
    }
}
