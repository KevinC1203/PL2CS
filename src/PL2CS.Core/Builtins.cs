namespace PL2CS.Core;

/// <summary>
/// Signature of a built-in ported from MultiCharts' function library. <c>Kinds</c> has one letter
/// per argument: S = numericseries (bar series, variable, or expression), N = numeric value,
/// R = numericref output. <c>Property</c> functions take no arguments. MaxBarsBack needs the sum of
/// the constant arguments at <c>LengthArgs</c> plus <c>Extra</c>.
/// </summary>
public sealed record BuiltinSig(string Method, string Kinds, int[] LengthArgs, int Extra = 0, bool Property = false);

public static class Builtins
{
    public static readonly Dictionary<string, BuiltinSig> Sigs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["xaverageorig"] = new("XAverageOrig", "SN", [], 1),
        ["smoothedaverage"] = new("SmoothedAverage", "SN", [1], 1),
        ["summationfc"] = new("SummationFC", "SN", [1]),
        ["averagefc"] = new("AverageFC", "SN", [1]),
        ["priceoscillator"] = new("PriceOscillator", "SNN", [2]),
        ["macd"] = new("MACD", "SNN", [], 1),
        ["waverage"] = new("WAverage", "SN", [1]),
        ["triaverage"] = new("TriAverage", "SN", [1]),
        ["trix"] = new("TRIX", "SN", [], 1),
        ["cum"] = new("Cum", "S", []),
        ["obv"] = new("OBV", "", [], 1),
        ["accumdist"] = new("AccumDist", "S", []),
        ["momentum"] = new("Momentum", "SN", [1]),
        ["rateofchange"] = new("RateOfChange", "SN", [1]),
        ["rsi"] = new("RSI", "SN", [1]),
        ["cci"] = new("CCI", "N", [0]),
        ["avgdeviation"] = new("AvgDeviation", "SN", [1]),
        ["percentr"] = new("PercentR", "N", [0]),
        ["highestbar"] = new("HighestBar", "SN", [1]),
        ["lowestbar"] = new("LowestBar", "SN", [1]),
        ["extremes"] = new("Extremes", "SNNRR", [1]),
        ["extremesfc"] = new("ExtremesFC", "SNNRR", [1]),
        ["highestfc"] = new("HighestFC", "SN", [1]),
        ["lowestfc"] = new("LowestFC", "SN", [1]),
        ["linearreg"] = new("LinearReg", "SNNRRRR", [1]),
        ["linearregvalue"] = new("LinearRegValue", "SNN", [1]),
        ["linearregslope"] = new("LinearRegSlope", "SN", [1]),
        ["linearregangle"] = new("LinearRegAngle", "SN", [1]),
        ["fastkcustom"] = new("FastKCustom", "SSSN", [3]),
        ["fastkcustomorig"] = new("FastKCustomOrig", "SSSN", [3]),
        ["fastkcustomeasy"] = new("FastKCustomEasy", "SN", [1]),
        ["fastk"] = new("FastK", "N", [0]),
        ["stochasticexp"] = new("StochasticExp", "SSSNNNRR", [3]),
        ["fastdcustom"] = new("FastDCustom", "SSSN", [3]),
        ["slowkcustom"] = new("SlowKCustom", "SSSN", [3]),
        ["slowdcustom"] = new("SlowDCustom", "SSSN", [3]),
        ["fastd"] = new("FastD", "N", [0]),
        ["slowk"] = new("SlowK", "N", [0]),
        ["slowd"] = new("SlowD", "N", [0]),
        ["fastdcustomorig"] = new("FastDCustomOrig", "SSSNN", [3, 4]),
        ["slowkcustomorig"] = new("SlowKCustomOrig", "SSSNN", [3, 4]),
        ["slowdcustomorig"] = new("SlowDCustomOrig", "SSSNNN", [3, 4, 5]),
        ["fastdclassic"] = new("FastDClassic", "N", [0], 3),
        ["slowkclassic"] = new("SlowKClassic", "NN", [0, 1]),
        ["slowdclassic"] = new("SlowDClassic", "NN", [0, 1], 3),
        ["stochastic"] = new("Stochastic", "SSSNNNNRRRR", [3]),
        ["dirmovement"] = new("DirMovement", "SSSNRRRRRR", [3], 1),
        ["adx"] = new("ADX", "N", [0], 1),
        ["adxr"] = new("ADXR", "N", [0], 1),
        ["dmi"] = new("DMI", "N", [0], 1),
        ["dmiplus"] = new("DMIPlus", "N", [0], 1),
        ["dmiminus"] = new("DMIMinus", "N", [0], 1),
        ["adxcustom"] = new("ADXCustom", "SSSN", [3], 1),
        ["adxrcustom"] = new("ADXRCustom", "SSSN", [3], 1),
        ["dmicustom"] = new("DMICustom", "SSSN", [3], 1),
        ["dmipluscustom"] = new("DMIPlusCustom", "SSSN", [3], 1),
        ["dmiminuscustom"] = new("DMIMinusCustom", "SSSN", [3], 1),
        ["parabolicsar"] = new("ParabolicSAR", "NNRRRR", [], 1),
        ["parabolic"] = new("Parabolic", "N", [], 1),
        ["typicalprice"] = new("TypicalPrice", "", [], 0, true),
        ["medianprice"] = new("MedianPrice", "", [], 0, true),
        ["avgprice"] = new("AvgPrice", "", [], 0, true),
        ["weightedclose"] = new("WeightedClose", "", [], 0, true),
        ["range"] = new("Range", "", [], 0, true),
        ["truehigh"] = new("TrueHigh", "", [], 1, true),
        ["truelow"] = new("TrueLow", "", [], 1, true),
        // Reserved-word math and date functions (compiled into MultiCharts, no PowerLanguage source).
        ["round"] = new("Round", "NN", []),
        ["sign"] = new("Sign", "N", []),
        ["sgn"] = new("Sign", "N", []),
        ["square"] = new("Square", "N", []),
        ["squareroot"] = new("SquareRoot", "N", []),
        ["power"] = new("Power", "NN", []),
        ["log"] = new("Log", "N", []),
        ["expvalue"] = new("ExpValue", "N", []),
        ["ceiling"] = new("Ceiling", "N", []),
        ["floor"] = new("Floor", "N", []),
        ["fracportion"] = new("FracPortion", "N", []),
        ["neg"] = new("Neg", "N", []),
        ["sine"] = new("Sine", "N", []),
        ["cosine"] = new("Cosine", "N", []),
        ["tangent"] = new("Tangent", "N", []),
        ["arctangent"] = new("ArcTangent", "N", []),
        ["year"] = new("Year", "N", []),
        ["dayofmonth"] = new("DayOfMonth", "N", []),
        ["dayofweek"] = new("DayOfWeek", "N", []),
        ["getusername"] = new("GetUserName", "", [], 0, true),
    };

    /// <summary>Built-ins with a dedicated code path in the generator (verified against the MC samples).</summary>
    public static readonly HashSet<string> Core = new(StringComparer.OrdinalIgnoreCase)
    {
        "average", "avg", "stddev", "standarddev", "avgtruerange", "atr",
        "highest", "lowest", "keltnerchannel", "maxlist", "minlist", "iff",
        "mod", "month",
        "highd", "lowd", "closed", "opend",
        "ohlcperiodsago", "ohlcperiodsago2",
        "exitstoday", "positionprofit", "openpositionprofit",
        "abs", "intportion",
        "summation", "xaverage", "truerange",
        "marketposition", "entryprice", "currentbar", "currentdate",
        "setstoploss", "setprofittarget", "setstopposition", "setstopcontract", "setexitonclose",
        "bollingerband", "absvalue", "intportion",
        "totaltrades", "barssinceentry", "barssinceexit", "entriestoday", "entriesToday",
        "exitdate", "entrydate", "getusername", "currentcontracts", "bigpointvalue", "pricescale", "minmove",
        "highd2", "lowd2", "opend2", "ld", "ltd", "ifflogic",
        "openpositionprofit",
        "getappinfo",
        "plot1", "plot2", "plot3", "plot4", "plot", "print", "alert",
        "arw_new", "arw_newself", "tl_new", "text_new", "rectangle_new",
        "setcustomfitnessvalue",
        "aiapplicationtype", "airealtimecalc", "aioptimizing", "aihighestdispvalue", "ailowestdispvalue",
        "airightdispdatetime", "aileftdispdatetime", "aiplatform", "aibacktesting", "aistrategyauto",
        "aiintrabarorder", "aimacroenabled", "aispacetoright", "aibarspacing",
    };

    /// <summary>Every name the analyzer accepts as a built-in. Each one has an implementation.</summary>
    public static readonly HashSet<string> Names = BuildNames();

    private static HashSet<string> BuildNames()
    {
        var set = new HashSet<string>(Core, StringComparer.OrdinalIgnoreCase);
        foreach (var k in Sigs.Keys) set.Add(k);
        return set;
    }

    public static bool IsStubBuiltin(string name) =>
        StrategyStubs.IsGetAppInfo(name) || StrategyStubs.IsVoidCall(name)
        || StrategyStubs.IsDrawingIdCall(name) || StrategyStubs.IsAppInfoCode(name);

    /// <summary>Argument index that is a price series, or -1.</summary>
    public static int SeriesArg(string name) => name.ToLowerInvariant() switch
    {
        "average" or "avg" or "stddev" or "standarddev" or "highest" or "lowest"
            or "summation" or "xaverage" or "keltnerchannel" or "bollingerband" => 0,
        _ => -1
    };

    /// <summary>Argument index of the length, used for MaxBarsBack.</summary>
    public static int LengthArg(string name) => name.ToLowerInvariant() switch
    {
        "average" or "avg" or "stddev" or "standarddev" or "highest" or "lowest"
            or "summation" or "xaverage" or "keltnerchannel" => 1,
        "avgtruerange" or "atr" => 0,
        "bollingerband" => 1,
        _ => -1
    };

    public static bool IsRefBuiltin(string name, int argIndex) =>
        name.Equals("OHLCPeriodsAgo", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("OHLCPeriodsAgo2", StringComparison.OrdinalIgnoreCase)
            ? argIndex >= 2
            : false;

    public static bool IsValueName(string name)
    {
        if (name.Length > 5 && name.StartsWith("value", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(name.AsSpan(5), out var n) && n is >= 1 and <= 99) return true;
        if (name.Length > 9 && name.StartsWith("condition", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(name.AsSpan(9), out var c) && c is >= 1 and <= 99) return true;
        return false;
    }
}
