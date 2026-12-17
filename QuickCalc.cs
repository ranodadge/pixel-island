using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DynamicIsland;

/// <summary>
/// 섬의 입력 칸에서 쓰는 빠른 계산·변환.
/// "12*3.5", "200*15%", "(3+4)^2" 같은 계산, "5km", "70kg 파운드", "30도" 같은 단위 변환,
/// "100달러", "5만원 엔" 같은 환율 변환(유럽중앙은행 환율, frankfurter.app)을 한다.
/// </summary>
public static class QuickCalc
{
    public sealed record Result(string Display, string Copy, string? Note = null);

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ───────────────────────── 입구 ─────────────────────────

    /// <summary>계산이나 단위 변환이면 결과, 아니면 null. 환율은 여기서 하지 않는다(<see cref="CurrencyAsync"/>).</summary>
    public static Result? Evaluate(string input)
    {
        string s = Normalize(input);
        if (s.Length == 0) return null;
        return Unit(s) ?? Arithmetic(s);
    }

    static string Normalize(string input)
    {
        string s = input.Trim().Replace('×', '*').Replace('÷', '/').Replace('，', ',').Replace('−', '-');
        s = Regex.Replace(s, @"(?<=\d),(?=\d{3}(\D|$))", ""); // 1,000 → 1000
        s = Regex.Replace(s, @"(?<=\d)\s*[xX]\s*(?=[\d(])", "*"); // 3x4 → 3*4
        return s;
    }

    static string Format(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return "계산할 수 없어요";
        double a = Math.Abs(v);
        if (a != 0 && (a >= 1e15 || a < 1e-6)) return v.ToString("0.######E+0", Inv);
        return v.ToString(a >= 100 ? "#,##0.##" : "#,##0.######", Inv);
    }

    static string Plain(double v) => v.ToString(Math.Abs(v) >= 100 ? "0.##" : "0.######", Inv);

    // ───────────────────────── 계산 ─────────────────────────

    static Result? Arithmetic(string s)
    {
        // 연산자나 함수가 하나도 없으면(그냥 숫자, 웹 주소 등) 계산으로 보지 않는다
        if (!Regex.IsMatch(s, @"^[\d\s.+\-*/^%()√]+$|sqrt|pi|π", RegexOptions.IgnoreCase)) return null;
        if (!Regex.IsMatch(s, @"[+\-*/^%√]|sqrt", RegexOptions.IgnoreCase) || Regex.IsMatch(s, @"^-?[\d.]+$")) return null;
        try
        {
            var p = new Parser(s);
            double v = p.Run();
            return new Result("= " + Format(v), Plain(v));
        }
        catch { return null; }
    }

    /// <summary>+ - * / ^ % ( ) √ sqrt pi 를 아는 작은 계산기. %는 앞 숫자를 100으로 나눈다(200*15% = 30).</summary>
    sealed class Parser
    {
        readonly string s;
        int i;
        public Parser(string text) => s = text.Replace(" ", "");

        public double Run()
        {
            double v = Sum();
            if (i != s.Length) throw new FormatException();
            return v;
        }

        bool Eat(char c)
        {
            if (i < s.Length && s[i] == c) { i++; return true; }
            return false;
        }

        double Sum()
        {
            double v = Product();
            while (true)
            {
                if (Eat('+')) v += Product();
                else if (Eat('-')) v -= Product();
                else return v;
            }
        }

        double Product()
        {
            double v = Power();
            while (true)
            {
                if (Eat('*')) v *= Power();
                else if (Eat('/')) v /= Power();
                else if (i < s.Length && (s[i] == '(' || char.IsDigit(s[i]) || s[i] == '√')) v *= Power(); // 2(3+4)
                else return v;
            }
        }

        double Power()
        {
            double v = Unary();
            if (Eat('^')) v = Math.Pow(v, Power()); // 오른쪽부터
            return v;
        }

        double Unary()
        {
            if (Eat('-')) return -Unary();
            if (Eat('+')) return Unary();
            double v = Atom();
            while (Eat('%')) v /= 100;
            return v;
        }

        double Atom()
        {
            if (Eat('('))
            {
                double v = Sum();
                if (!Eat(')')) throw new FormatException();
                return v;
            }
            if (Eat('√')) return Math.Sqrt(Unary());
            if (Word("sqrt")) return Math.Sqrt(Atom());
            if (Word("pi") || Eat('π')) return Math.PI;
            int start = i;
            while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
            if (start == i) throw new FormatException();
            return double.Parse(s[start..i], Inv);
        }

        bool Word(string w)
        {
            if (string.Compare(s, i, w, 0, w.Length, StringComparison.OrdinalIgnoreCase) != 0) return false;
            i += w.Length;
            return true;
        }
    }

    // ───────────────────────── 단위 ─────────────────────────

    sealed record UnitDef(string Kind, double Factor, string Label, string Default);

    static readonly Dictionary<string, UnitDef> Units = BuildUnits();

    static Dictionary<string, UnitDef> BuildUnits()
    {
        var d = new Dictionary<string, UnitDef>(StringComparer.OrdinalIgnoreCase);
        void Add(UnitDef u, params string[] names) { foreach (var n in names) d[n] = u; }
        // 길이 (m)
        Add(new("len", 0.001, "mm", "in"), "mm", "밀리미터", "밀리");
        Add(new("len", 0.01, "cm", "in"), "cm", "센티미터", "센티", "센치");
        Add(new("len", 1, "m", "ft"), "m", "미터");
        Add(new("len", 1000, "km", "mi"), "km", "킬로미터", "키로");
        Add(new("len", 0.0254, "in", "cm"), "in", "inch", "inches", "인치", "\"");
        Add(new("len", 0.3048, "ft", "cm"), "ft", "feet", "foot", "피트", "'");
        Add(new("len", 0.9144, "yd", "m"), "yd", "yard", "yards", "야드");
        Add(new("len", 1609.344, "mi", "km"), "mi", "mile", "miles", "마일");
        // 무게 (kg)
        Add(new("mass", 0.000001, "mg", "g"), "mg", "밀리그램");
        Add(new("mass", 0.001, "g", "oz"), "g", "그램");
        Add(new("mass", 1, "kg", "lb"), "kg", "킬로그램", "키로그램");
        Add(new("mass", 1000, "t", "kg"), "t", "톤");
        Add(new("mass", 0.45359237, "lb", "kg"), "lb", "lbs", "파운드");
        Add(new("mass", 0.028349523125, "oz", "g"), "oz", "온스");
        Add(new("mass", 0.6, "근", "kg"), "근");
        // 부피 (L)
        Add(new("vol", 0.001, "mL", "oz"), "ml", "밀리리터");
        Add(new("vol", 1, "L", "gal"), "l", "리터");
        Add(new("vol", 3.785411784, "gal", "L"), "gal", "gallon", "갤런");
        Add(new("vol", 0.0295735, "fl oz", "mL"), "floz", "fl.oz");
        // 넓이 (m²)
        Add(new("area", 1, "m²", "평"), "m2", "m²", "㎡", "제곱미터");
        Add(new("area", 3.305785, "평", "m²"), "평");
        // 데이터 (바이트, 1024)
        Add(new("data", 1, "B", "KB"), "b", "byte", "bytes", "바이트");
        Add(new("data", 1024, "KB", "MB"), "kb", "kib");
        Add(new("data", 1024d * 1024, "MB", "GB"), "mb", "mib", "메가");
        Add(new("data", 1024d * 1024 * 1024, "GB", "MB"), "gb", "gib", "기가");
        Add(new("data", 1024d * 1024 * 1024 * 1024, "TB", "GB"), "tb", "tib", "테라");
        // 온도 (따로 계산)
        Add(new("temp", 0, "°C", "°F"), "c", "°c", "℃", "도", "섭씨");
        Add(new("temp", 1, "°F", "°C"), "f", "°f", "℉", "화씨");
        Add(new("temp", 2, "K", "°C"), "k", "켈빈");
        // 시간 (초)
        Add(new("time", 1, "초", "분"), "s", "sec", "초");
        Add(new("time", 60, "분", "시간"), "min", "분");
        Add(new("time", 3600, "시간", "분"), "h", "hr", "hour", "hours", "시간");
        Add(new("time", 86400, "일", "시간"), "day", "days", "일");
        return d;
    }

    static readonly Regex UnitPattern = new(
        @"^(?<num>-?\d+(?:\.\d+)?)\s*(?<mul>만|천|억)?\s*(?<from>[a-zA-Z가-힣°℃℉㎡²""'.]+)\s*(?:(?:to|in|->|→|=|은|는|을|를|으로|로)\s*)?(?<to>[a-zA-Z가-힣°℃℉㎡².]+)?\s*(?:로|으로)?$",
        RegexOptions.IgnoreCase);

    static double Multiplier(string m) => m switch { "천" => 1e3, "만" => 1e4, "억" => 1e8, _ => 1 };

    static Result? Unit(string s)
    {
        var m = UnitPattern.Match(s);
        if (!m.Success || !Units.TryGetValue(m.Groups["from"].Value, out var from)) return null;
        double value = double.Parse(m.Groups["num"].Value, Inv) * Multiplier(m.Groups["mul"].Value);
        string toName = m.Groups["to"].Success ? m.Groups["to"].Value : from.Default;
        if (!Units.TryGetValue(toName, out var to) || to.Kind != from.Kind)
        {
            // "70kg 파운드"처럼 대상이 다른 종류(예: 통화 '파운드')면 기본 대상으로
            if (m.Groups["to"].Success) return null;
            to = Units[from.Default];
        }
        if (to.Label == from.Label) to = Units[from.Default];

        double result;
        if (from.Kind == "temp")
        {
            double c = from.Factor switch { 0 => value, 1 => (value - 32) * 5 / 9, _ => value - 273.15 };
            result = to.Factor switch { 0 => c, 1 => c * 9 / 5 + 32, _ => c + 273.15 };
        }
        else result = value * from.Factor / to.Factor;

        string shown = $"{Format(value)} {from.Label} = {Format(result)} {to.Label}";
        return new Result(shown, Plain(result));
    }

    // ───────────────────────── 환율 ─────────────────────────

    static readonly Dictionary<string, string> CurrencyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["원"] = "KRW", ["krw"] = "KRW", ["₩"] = "KRW", ["won"] = "KRW",
        ["달러"] = "USD", ["불"] = "USD", ["usd"] = "USD", ["$"] = "USD", ["dollar"] = "USD", ["미국달러"] = "USD",
        ["엔"] = "JPY", ["엔화"] = "JPY", ["jpy"] = "JPY", ["¥"] = "JPY", ["円"] = "JPY", ["yen"] = "JPY",
        ["유로"] = "EUR", ["eur"] = "EUR", ["€"] = "EUR", ["euro"] = "EUR",
        ["위안"] = "CNY", ["위안화"] = "CNY", ["cny"] = "CNY", ["元"] = "CNY", ["rmb"] = "CNY",
        ["영국파운드"] = "GBP", ["gbp"] = "GBP", ["£"] = "GBP",
        ["홍콩달러"] = "HKD", ["hkd"] = "HKD", ["대만달러"] = "TWD", ["twd"] = "TWD",
        ["캐나다달러"] = "CAD", ["cad"] = "CAD", ["호주달러"] = "AUD", ["aud"] = "AUD",
        ["싱가포르달러"] = "SGD", ["sgd"] = "SGD", ["스위스프랑"] = "CHF", ["chf"] = "CHF", ["프랑"] = "CHF",
        ["바트"] = "THB", ["thb"] = "THB", ["동"] = "VND", ["vnd"] = "VND", ["페소"] = "PHP", ["php"] = "PHP",
        ["루피"] = "INR", ["inr"] = "INR",
    };

    static readonly Dictionary<string, string> CurrencyLabel = new()
    {
        ["KRW"] = "원", ["USD"] = "달러", ["JPY"] = "엔", ["EUR"] = "유로", ["CNY"] = "위안", ["GBP"] = "파운드",
        ["HKD"] = "홍콩달러", ["TWD"] = "대만달러", ["CAD"] = "캐나다달러", ["AUD"] = "호주달러", ["SGD"] = "싱가포르달러",
        ["CHF"] = "스위스프랑", ["THB"] = "바트", ["VND"] = "동", ["PHP"] = "페소", ["INR"] = "루피",
    };

    static readonly Regex CurrencyPattern = new(
        @"^(?<pre>[$€¥£₩])?\s*(?<num>\d+(?:\.\d+)?)\s*(?<mul>만|천|억)?\s*(?<from>[a-zA-Z가-힣$€¥£₩円元]+)?\s*(?:(?:to|in|->|→|=|은|는|을|를|으로|로)\s*)?(?<to>[a-zA-Z가-힣$€¥£₩円元]+)?\s*(?:로|으로)?$",
        RegexOptions.IgnoreCase);

    /// <summary>환율 변환처럼 보이는 입력인지 (보이면 <see cref="CurrencyAsync"/>로 계산).</summary>
    public static bool LooksLikeCurrency(string input, out string from, out string to, out double amount)
    {
        from = to = "";
        amount = 0;
        var m = CurrencyPattern.Match(Normalize(input));
        if (!m.Success) return false;
        string fromName = m.Groups["pre"].Success ? m.Groups["pre"].Value : m.Groups["from"].Value;
        if (fromName.Length == 0 || !CurrencyNames.TryGetValue(fromName, out var f)) return false;
        // "파운드"는 무게로, "5분"·"3일"은 시간으로 먼저 본다 (Unit이 먼저 처리)
        string t;
        if (m.Groups["to"].Success)
        {
            if (!CurrencyNames.TryGetValue(m.Groups["to"].Value, out var tt)) return false;
            t = tt;
        }
        else if (m.Groups["pre"].Success && m.Groups["from"].Success)
        {
            if (!CurrencyNames.TryGetValue(m.Groups["from"].Value, out var tt)) return false;
            t = tt; // "$100 엔"
        }
        else t = f == "KRW" ? "USD" : "KRW";
        if (t == f) t = f == "KRW" ? "USD" : "KRW";
        from = f;
        to = t;
        amount = double.Parse(m.Groups["num"].Value, Inv) * Multiplier(m.Groups["mul"].Value);
        return true;
    }

    static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(8) };
    static readonly Dictionary<string, (DateTime fetched, string date, Dictionary<string, double> rates)> rateCache = new();

    /// <summary>유럽중앙은행 기준 환율(frankfurter.app, 영업일마다 갱신)로 바꾼다. 받아 온 환율은 6시간 동안 다시 쓰고, 실패하면 null.</summary>
    public static async Task<Result?> CurrencyAsync(string from, string to, double amount)
    {
        try
        {
            if (!rateCache.TryGetValue(from, out var cached) || DateTime.Now - cached.fetched > TimeSpan.FromHours(6))
            {
                if (http.DefaultRequestHeaders.UserAgent.Count == 0)
                    http.DefaultRequestHeaders.UserAgent.ParseAdd($"PixelIsland/{Updater.CurrentText.TrimStart('v')} (+https://github.com/ranodadge/pixel-island)");
                using var doc = JsonDocument.Parse(await http.GetStringAsync($"https://api.frankfurter.app/latest?from={from}"));
                var rates = new Dictionary<string, double>();
                foreach (var p in doc.RootElement.GetProperty("rates").EnumerateObject()) rates[p.Name] = p.Value.GetDouble();
                string date = doc.RootElement.TryGetProperty("date", out var d) ? d.GetString() ?? "" : "";
                cached = (DateTime.Now, date, rates);
                rateCache[from] = cached;
            }
            if (!cached.rates.TryGetValue(to, out double rate)) return null;
            double v = amount * rate;
            string Money(double x, string code) =>
                (code is "KRW" or "JPY" or "VND" ? x.ToString("#,##0", Inv) : x.ToString("#,##0.##", Inv)) + (CurrencyLabel.TryGetValue(code, out var l) ? l : " " + code);
            string note = DateTime.TryParse(cached.date, Inv, DateTimeStyles.None, out var day)
                ? $"{day:M월 d일} 유럽중앙은행 환율 기준" : "유럽중앙은행 환율 기준";
            return new Result($"{Money(amount, from)} ≈ {Money(v, to)}",
                (to is "KRW" or "JPY" or "VND" ? Math.Round(v) : Math.Round(v, 2)).ToString(Inv), note);
        }
        catch { return null; }
    }
}
