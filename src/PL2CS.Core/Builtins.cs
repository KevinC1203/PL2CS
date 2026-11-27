namespace PL2CS.Core;

public static class Builtins
{
    public static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "average", "avg", "stddev", "standarddev", "avgtruerange", "atr",
        "highest", "lowest", "keltnerchannel", "maxlist", "minlist", "iff",
        "mod", "month", "dayofmonth", "year", "dayofweek",
        "highd", "lowd", "closed", "opend",
        "ohlcperiodsago", "ohlcperiodsago2",
        "exitstoday", "positionprofit", "openpositionprofit",
        "abs", "intportion", "round", "sign", "sgn", "square", "squareroot",
        "summation", "xaverage", "truerange", "typicalprice",
        "marketposition", "entryprice", "currentbar", "currentdate",
        "setstoploss", "setprofittarget", "setstopposition", "setstopcontract", "setexitonclose",
        "bollingerband", "absvalue", "intportion",
        "totaltrades", "barssinceentry", "barssinceexit", "entriestoday", "entriesToday",
        "exitdate", "currentcontracts", "bigpointvalue", "pricescale", "minmove",
        "highd2", "lowd2", "opend2", "ld", "ifflogic",
        "openpositionprofit",
    };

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
