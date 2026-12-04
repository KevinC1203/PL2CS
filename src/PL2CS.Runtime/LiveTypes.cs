using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PL2CS.Runtime;

/// <summary>Decimal strings and exchange-local timestamps for the live-trading contract.</summary>
public static class LiveJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    public static string Dec(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return "0";
        return v.ToString("G17", CultureInfo.InvariantCulture);
    }

    public static double Num(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    /// <summary>Integer canonical form, such as <c>"1"</c> or <c>"-2"</c>.</summary>
    public static string Whole(long n) => n.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Parses a wire quantity. <paramref name="whole"/> is true when the value has no fraction.
    /// Returns false for text that is not a decimal string. Never throws.
    /// </summary>
    public static bool TryQty(string? text, out decimal value, out bool whole)
    {
        value = 0;
        whole = false;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
        whole = value == decimal.Truncate(value);
        return true;
    }

    /// <summary>Whole values use the integer canonical form. Other values keep a plain decimal.</summary>
    public static string CanonicalQty(decimal value)
    {
        if (value == decimal.Truncate(value) && value <= long.MaxValue && value >= long.MinValue)
            return decimal.ToInt64(value).ToString(CultureInfo.InvariantCulture);
        return value.ToString(CultureInfo.InvariantCulture);
    }
}

public static class LiveClock
{
    public static TimeSpan Offset(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text is "Z" or "z" or "+00:00" or "+0000") return TimeSpan.Zero;
        var s = text.StartsWith('+') ? text[1..] : text;
        if (!TimeSpan.TryParse(s, CultureInfo.InvariantCulture, out var ts))
            throw new FormatException($"Time offset '{text}' is not +HH:MM or -HH:MM.");
        return text.StartsWith('-') && ts > TimeSpan.Zero ? -ts : ts;
    }

    public static string Format(DateTime time, string? offsetText, string? timeZoneId = null)
    {
        if (TryZoneOffset(time, timeZoneId, out var zoneOffset))
        {
            var wall = DateTime.SpecifyKind(time, DateTimeKind.Unspecified);
            return new DateTimeOffset(wall, zoneOffset).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        }
        var dto = new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Unspecified), Offset(offsetText));
        return dto.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
    }

    /// <summary>Offset of an IANA zone for a wall-clock time. Unknown or ambiguous zones return false.</summary>
    public static bool TryZoneOffset(DateTime time, string? timeZoneId, out TimeSpan offset)
    {
        offset = default;
        if (string.IsNullOrWhiteSpace(timeZoneId)) return false;
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); }
        catch (TimeZoneNotFoundException) { return false; }
        catch (InvalidTimeZoneException) { return false; }
        var wall = DateTime.SpecifyKind(time, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(wall) || zone.IsAmbiguousTime(wall)) return false;
        try
        {
            var utc = TimeZoneInfo.ConvertTimeToUtc(wall, zone);
            offset = wall - utc;
            return true;
        }
        catch (ArgumentException) { return false; }
    }

    public static DateTime Parse(string text)
    {
        var dto = DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        return DateTime.SpecifyKind(dto.DateTime, DateTimeKind.Unspecified);
    }

    /// <summary>Clock-aligned bucket start for a tick. <paramref name="interval"/> is minutes, <c>D</c>, or <c>W</c>.</summary>
    public static DateTime Bucket(DateTime time, string interval)
    {
        if (interval is "D") return time.Date;
        if (interval is "W")
        {
            int back = ((int)time.DayOfWeek + 6) % 7;
            return time.Date.AddDays(-back);
        }
        if (!int.TryParse(interval, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) || minutes < 1)
            minutes = 1;
        var midnight = time.Date;
        int slot = (int)(time.TimeOfDay.TotalMinutes / minutes) * minutes;
        return midnight.AddMinutes(slot);
    }
}

public sealed class SeriesSpec
{
    public string Id { get; init; } = "Data1";
    public string Interval { get; init; } = "1";
    public string Symbol { get; init; } = "";

    public SeriesSpec() { }

    public SeriesSpec(string id, string interval, string symbol = "")
    {
        Id = id;
        Interval = interval;
        Symbol = symbol;
    }
}

/// <summary>Initialize payload. Required members are the shared v1 config; the rest are engine settings.</summary>
public sealed class LiveConfig
{
    public string StrategyId { get; init; } = "strategy";
    public List<string> Symbols { get; init; } = [];
    public List<SeriesSpec> Series { get; init; } = [];
    public string Mode { get; init; } = "BarClose";
    public int MaxBarsBack { get; init; }
    public string PointValue { get; init; } = "1";
    public string SessionTemplateId { get; init; } = "calendar-day";
    public string StopMode { get; init; } = "Local";
    public string TimeOffset { get; init; } = "+00:00";
    public string TickSize { get; init; } = "1";
    public string CommissionPerFill { get; init; } = "0";
    public string PriceScale { get; init; } = "1";
    public string MinMove { get; init; } = "1";
    public int MinBarsBack { get; init; }
    public int? SpecifiedMaxBarsBack { get; init; }
    public int MaxEntriesPerDirection { get; init; } = 1;
    public bool RecalculateOnData2Close { get; init; }
    /// <summary>Per-order stop mode, keyed by order name. Missing names use <see cref="StopMode"/>.</summary>
    public Dictionary<string, string>? StopModes { get; init; }
    /// <summary>IANA zone for the offset written on exchange-local timestamps. Omitted means <see cref="TimeOffset"/>.</summary>
    public string? Timezone { get; init; }
    /// <summary>Accepted and stored. The fill engine does not size positions from it.</summary>
    public string? InitialCapital { get; init; }
    /// <summary>Accepted and stored. The fill engine has no margin model.</summary>
    public string? MarginLong { get; init; }
    /// <summary>Accepted and stored. The fill engine has no margin model.</summary>
    public string? MarginShort { get; init; }

    public string IntervalOf(string seriesId)
    {
        var row = Series.FirstOrDefault(s => string.Equals(s.Id, seriesId, StringComparison.OrdinalIgnoreCase));
        return string.IsNullOrWhiteSpace(row?.Interval) ? "1" : row!.Interval;
    }

    public Instrument ToInstrument() => new()
    {
        Symbol = Symbols.FirstOrDefault(s => !string.IsNullOrEmpty(s)) ?? "",
        TickSize = LiveJson.Num(TickSize),
        PointValue = LiveJson.Num(PointValue),
        CommissionPerFill = LiveJson.Num(CommissionPerFill),
        PriceScale = LiveJson.Num(PriceScale),
        MinMove = LiveJson.Num(MinMove),
        MinBarsBack = MinBarsBack,
        SpecifiedMaxBarsBack = SpecifiedMaxBarsBack ?? (MaxBarsBack > 0 ? MaxBarsBack : null),
        MaxEntriesPerDirection = MaxEntriesPerDirection <= 0 ? 1 : MaxEntriesPerDirection,
        RecalculateOnData2Close = RecalculateOnData2Close
    };

    public static LiveConfig FromInstrument(Instrument inst, bool includeData2, string mode = "BarClose", string stopMode = "Local")
    {
        var symbol = inst.Symbol ?? "";
        var series = new List<SeriesSpec> { new("Data1", "1", symbol) };
        if (includeData2) series.Add(new SeriesSpec("Data2", "1", symbol));
        return new LiveConfig
        {
            StrategyId = string.IsNullOrEmpty(symbol) ? "strategy" : symbol,
            Symbols = string.IsNullOrEmpty(symbol) ? [] : [symbol],
            Series = series,
            Mode = mode,
            MaxBarsBack = inst.SpecifiedMaxBarsBack ?? 0,
            PointValue = LiveJson.Dec(inst.PointValue),
            SessionTemplateId = "calendar-day",
            StopMode = stopMode,
            TickSize = LiveJson.Dec(inst.TickSize),
            CommissionPerFill = LiveJson.Dec(inst.CommissionPerFill),
            PriceScale = LiveJson.Dec(inst.PriceScale),
            MinMove = LiveJson.Dec(inst.MinMove),
            MinBarsBack = inst.MinBarsBack,
            SpecifiedMaxBarsBack = inst.SpecifiedMaxBarsBack,
            MaxEntriesPerDirection = inst.MaxEntriesPerDirection,
            RecalculateOnData2Close = inst.RecalculateOnData2Close
        };
    }
}

public sealed class LiveBar
{
    public string Time { get; init; } = "";
    public string Open { get; init; } = "0";
    public string High { get; init; } = "0";
    public string Low { get; init; } = "0";
    public string Close { get; init; } = "0";
    public string Volume { get; init; } = "0";

    public static LiveBar From(Bar bar, string? offset, string? timeZoneId = null) => new()
    {
        Time = LiveClock.Format(bar.Time, offset, timeZoneId),
        Open = LiveJson.Dec(bar.Open),
        High = LiveJson.Dec(bar.High),
        Low = LiveJson.Dec(bar.Low),
        Close = LiveJson.Dec(bar.Close),
        Volume = LiveJson.Dec(bar.Volume)
    };

    public Bar ToBar() => new(LiveClock.Parse(Time), LiveJson.Num(Open), LiveJson.Num(High), LiveJson.Num(Low), LiveJson.Num(Close), LiveJson.Num(Volume));
}

public sealed class LiveTick
{
    public string Time { get; init; } = "";
    public string Price { get; init; } = "0";
    public string? Volume { get; init; }
}

public abstract class LiveIntent
{
    public string Kind { get; init; } = "";
    public string IntentId { get; init; } = "";
}

public sealed class OrderIntent : LiveIntent
{
    public string Action { get; init; } = "";
    public string Qty { get; init; } = "1";
    public string OrderType { get; init; } = "";
    public string Price { get; init; } = "0";
    public string StopPrice { get; init; } = "0";
    public string Timing { get; init; } = "";
    public string StopMode { get; init; } = "Local";
    public string OrderName { get; init; } = "";
    public string FromEntry { get; init; } = "";
    public string OcoGroup { get; init; } = "";
    public string Validity { get; init; } = "OneBar";
    public string ReplacesIntentId { get; init; } = "";
}

public sealed class CancelIntent : LiveIntent
{
    public CancelIntent() => Kind = "cancel";
}

public sealed class FillReport
{
    public string IntentId { get; init; } = "";
    public string Price { get; init; } = "0";
    public string Qty { get; init; } = "0";
    public string Time { get; init; } = "";
}

public sealed class BrokerPositionSnapshot
{
    public string Symbol { get; init; } = "";
    public string Qty { get; init; } = "0";
    public string? AvgPrice { get; init; }
    public string? Time { get; init; }
}

public sealed class ReconcileReport
{
    public string TheoreticalQty { get; init; } = "0";
    public string BrokerQty { get; init; } = "0";
    public string Drift { get; init; } = "0";
    public string SuggestedAction { get; init; } = "None";
}

public sealed class LivePosition
{
    public string Qty { get; init; } = "0";
    public string AvgEntry { get; init; } = "0";
    public List<string> OpenEntries { get; init; } = [];
    public string MarketPosition { get; init; } = "Flat";
}

public sealed class LiveEvent
{
    public string Type { get; init; } = "";
    public string? SeriesId { get; init; }
    public LiveBar? Bar { get; init; }
    public LiveTick? Tick { get; init; }
    public FillReport? Fill { get; init; }
    public Dictionary<string, List<LiveBar>>? Historical { get; init; }
}

public sealed class LiveState
{
    public int Version { get; init; } = 1;
    public string Engine { get; init; } = "pl2cs";
    public LiveConfig? Config { get; init; }
    public List<LiveEvent> Events { get; init; } = [];
    public bool Sealed { get; init; }
}

/// <summary>Incremental session a host wraps. Batch backtests are a warmup of this session.</summary>
public interface ILiveStrategy
{
    void Initialize(LiveConfig config);
    void Warmup(IReadOnlyDictionary<string, IReadOnlyList<LiveBar>> historical);
    IReadOnlyList<LiveIntent> OnBar(string seriesId, LiveBar bar);
    IReadOnlyList<LiveIntent> OnTick(string seriesId, LiveTick tick);
    void OnFill(FillReport fill);
    ReconcileReport Reconcile(BrokerPositionSnapshot snapshot);
    string SaveState();
    void RestoreState(string blob);
    IReadOnlyList<LiveIntent> Complete();
    LivePosition Position { get; }
}
