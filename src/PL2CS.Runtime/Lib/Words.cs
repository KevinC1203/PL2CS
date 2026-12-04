using System.Globalization;

namespace PL2CS.Runtime.Lib;

/// <summary>
/// PowerLanguage reserved words that are compiled into MultiCharts (they have no function
/// source). Math, dates, strings and colors are exact; environment words live on <see cref="LibHost"/>.
/// </summary>
public static class W
{
    // ---- GetAppInfo codes (values are PL2CS's own; only identity matters)
    public const int aiApplicationType = 1, aiRealTimeCalc = 2, aiOptimizing = 3, aiHighestDispValue = 4,
        aiLowestDispValue = 5, aiRightDispDateTime = 6, aiLeftDispDateTime = 7, aiPlatform = 8, aiBacktesting = 9,
        aiStrategyAuto = 10, aiIntrabarOrder = 11, aiMacroEnabled = 12, aiSpaceToRight = 13, aiBarSpacing = 14;

    // ---- option type words used by the options functions
    /// <summary>Option type codes as MultiCharts defines them (OptionsComplex accepts 2 = put, 3 = call).</summary>
    public const double Call = 3, Put = 2;

    public static double MaxList(params double[] xs) { double m = xs[0]; for (int i = 1; i < xs.Length; i++) if (xs[i] > m) m = xs[i]; return m; }
    public static double MinList(params double[] xs) { double m = xs[0]; for (int i = 1; i < xs.Length; i++) if (xs[i] < m) m = xs[i]; return m; }
    public static double AbsValue(double x) => Math.Abs(x);
    public static double IntPortion(double x) => Math.Truncate(x);
    public static double FracPortion(double x) => x - Math.Truncate(x);
    /// <summary>Remainder with the sign of the divisor (as PL2CS's strategy Mod); 0 for a zero divisor.</summary>
    public static double Mod(double a, double b) => b == 0 ? 0 : a - b * Math.Floor(a / b);
    public static double Round(double x, double precision) => Math.Round(x, Math.Clamp((int)precision, 0, 15), MidpointRounding.AwayFromZero);
    public static double Sign(double x) => x > 0 ? 1 : x < 0 ? -1 : 0;
    public static double Square(double x) => x * x;
    public static double SquareRoot(double x) => x >= 0 ? Math.Sqrt(x) : 0;
    public static double Power(double b, double e) => Math.Pow(b, e);
    public static double Log(double x) => Math.Log(x);
    public static double ExpValue(double x) => Math.Exp(x);
    public static double Ceiling(double x) => Math.Ceiling(x);
    public static double Floor(double x) => Math.Floor(x);
    public static double Neg(double x) => -Math.Abs(x);
    public static double Sine(double deg) => Math.Sin(deg * Math.PI / 180);
    public static double Cosine(double deg) => Math.Cos(deg * Math.PI / 180);
    public static double Tangent(double deg) => Math.Tan(deg * Math.PI / 180);
    public static double ArcTangent(double x) => Math.Atan(x) * 180 / Math.PI;
    public static double Truncate(double x) => Math.Truncate(x);
    public static double Div(double a, double b) => a / b;

    // ---- dates: EasyLanguage dates are YYYMMDD (year - 1900); "Julian" dates are OLE automation days
    public static DateTime? ToDate(double el)
    {
        int n = (int)Math.Truncate(el);
        int y = 1900 + n / 10000, m = n / 100 % 100, d = n % 100;
        if (m is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(Math.Clamp(y, 1, 9999), m)) return null;
        return new DateTime(y, m, d);
    }
    public static double FromDate(DateTime d) => (d.Year - 1900) * 10000 + d.Month * 100 + d.Day;
    public static double Year(double el) => Math.Abs((int)Math.Truncate(el)) / 10000;
    public static double Month(double el) => Math.Abs((int)Math.Truncate(el)) / 100 % 100;
    public static double DayOfMonth(double el) => Math.Abs((int)Math.Truncate(el)) % 100;
    /// <summary>0 = Sunday ... 6 = Saturday; -1 for an invalid date.</summary>
    public static double DayOfWeek(double el) => ToDate(el) is { } d ? (int)d.DayOfWeek : -1;
    /// <summary>Days since 1899-12-30 (DateToJulian(1080101) = 39448).</summary>
    public static double DateToJulian(double el) => ToDate(el) is { } d ? Math.Round(d.ToOADate()) : 0;
    public static double JulianToDate(double jul)
    {
        double j = Math.Floor(jul);
        if (j < -657434 || j > 2958465) return 0;
        return FromDate(DateTime.FromOADate(j));
    }
    public static double ElDateToDateTime(double el) => DateToJulian(el);
    /// <summary>HHMMSS to a fraction of a day.</summary>
    public static double ElTimeToDateTimeS(double t)
    {
        int n = (int)Math.Truncate(t);
        return (n / 10000 * 3600 + n / 100 % 100 * 60 + n % 100) / 86400.0;
    }
    public static double ElTimeToDateTime(double t)
    {
        int n = (int)Math.Truncate(t);
        return (n / 100 * 60 + n % 100) / 1440.0;
    }
    /// <summary>The time of day of an OLE date-time as HHMMSS.</summary>
    public static double DateTime2ElTimeS(double dt)
    {
        double frac = dt - Math.Floor(dt);
        int sec = (int)Math.Round(frac * 86400);
        if (sec >= 86400) sec = 86399;
        return sec / 3600 * 10000 + sec / 60 % 60 * 100 + sec % 60;
    }
    public static double DateTime2ElTime(double dt) => Math.Floor(DateTime2ElTimeS(dt) / 100);
    public static double GetTotalMilliseconds(double days) => days * 86400000.0;

    // ---- strings
    public static string NumToStr(double x, double dec)
    {
        int d = Math.Clamp((int)dec, 0, 15);
        return x.ToString("F" + d, CultureInfo.InvariantCulture);
    }
    public static double StrToNum(string s) =>
        double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    /// <summary>MidStr(s, start, len): start is 1-based.</summary>
    public static string MidStr(string s, double start, double len)
    {
        int b = Math.Max(1, (int)start) - 1, n = Math.Max(0, (int)len);
        if (b >= s.Length) return "";
        return s.Substring(b, Math.Min(n, s.Length - b));
    }
    public static string LeftStr(string s, double n) => s[..Math.Clamp((int)n, 0, s.Length)];
    public static string RightStr(string s, double n) { int k = Math.Clamp((int)n, 0, s.Length); return s[(s.Length - k)..]; }
    public static string UpperStr(string s) => s.ToUpperInvariant();
    public static string LowerStr(string s) => s.ToLowerInvariant();
    public static double StrLen(string s) => s.Length;
    public static string NewLine => "\r\n";
    /// <summary>Value with an optional ":width:decimals" format, as Print/Text render it.</summary>
    public static string Fmt(double x, double width, double dec = 2)
    {
        var s = NumToStr(x, dec);
        int w = (int)width;
        return w > s.Length ? s.PadLeft(w) : s;
    }
    public static string Fmt(double x) => x.ToString("0.00", CultureInfo.InvariantCulture);
    public static string Fmt(string s) => s;
    public static string Fmt(bool b) => b ? "TRUE" : "FALSE";

    // ---- colors (RGB = r + 256 g + 65536 b)
    public static double RGB(double r, double g, double b) => Math.Clamp((int)r, 0, 255) + Math.Clamp((int)g, 0, 255) * 256 + Math.Clamp((int)b, 0, 255) * 65536;
    public static double GetRValue(double c) => (int)c & 0xFF;
    public static double GetGValue(double c) => ((int)c >> 8) & 0xFF;
    public static double GetBValue(double c) => ((int)c >> 16) & 0xFF;
    /// <summary>The 16 legacy EasyLanguage colors as RGB, index 1..16.</summary>
    private static readonly double[] LegacyRgb =
    [
        0,
        RGB(0, 0, 0), RGB(0, 0, 255), RGB(0, 255, 255), RGB(0, 255, 0), RGB(255, 0, 255), RGB(255, 0, 0),
        RGB(255, 255, 0), RGB(255, 255, 255), RGB(0, 0, 128), RGB(0, 128, 128), RGB(0, 128, 0), RGB(128, 0, 128),
        RGB(128, 0, 0), RGB(128, 128, 0), RGB(128, 128, 128), RGB(192, 192, 192),
    ];
    public static double LegacyColorToRGB(double legacy) { int k = (int)legacy; return k is >= 1 and <= 16 ? LegacyRgb[k] : 0; }
    public static double RGBToLegacyColor(double rgb)
    {
        int best = 1; double bd = double.MaxValue;
        for (int k = 1; k <= 16; k++)
        {
            double dr = GetRValue(rgb) - GetRValue(LegacyRgb[k]), dg = GetGValue(rgb) - GetGValue(LegacyRgb[k]), db = GetBValue(rgb) - GetBValue(LegacyRgb[k]);
            double d = dr * dr + dg * dg + db * db;
            if (d < bd) { bd = d; best = k; }
        }
        return best;
    }
    public static double GradientColor(double v, double min, double max, double startColor, double endColor)
    {
        double f = max == min ? 0 : Math.Clamp((v - min) / (max - min), 0, 1);
        double Mix(double a, double b) => Math.Round(a + (b - a) * f);
        return RGB(Mix(GetRValue(startColor), GetRValue(endColor)), Mix(GetGValue(startColor), GetGValue(endColor)), Mix(GetBValue(startColor), GetBValue(endColor)));
    }
    public static readonly double Black = RGB(0, 0, 0), White = RGB(255, 255, 255), Red = RGB(255, 0, 0), Green = RGB(0, 255, 0),
        Blue = RGB(0, 0, 255), Yellow = RGB(255, 255, 0), Cyan = RGB(0, 255, 255), Magenta = RGB(255, 0, 255),
        DarkGray = RGB(128, 128, 128), LightGray = RGB(192, 192, 192);

    public static double RaiseRunTimeError(string message) => throw new PLRuntimeException(message);
}
