namespace PL2CS.Runtime.Lib;

/// <summary>
/// What a library function can see: bars, environment, and strategy/broker state.
/// Backtest defaults (documented in docs/library.md) are used for anything a historical
/// backtest has no source for: drawing objects, broker accounts, quotes, application info.
/// </summary>
public abstract class LibHost
{
    /// <summary>Absolute index of the current data1 bar.</summary>
    public abstract int BarIndex { get; }
    /// <summary>Increments for every calculation pass (a recalculation of the same bar is a new pass).</summary>
    public abstract long Pass { get; }
    /// <summary>CurrentBar of data stream <paramref name="stream"/> (1 = first calculated bar).</summary>
    public abstract int CurrentBar(int stream = 1);
    /// <summary>A price field of stream <paramref name="stream"/>, <paramref name="ago"/> bars back; 0 when out of range.</summary>
    public abstract double Price(PF field, int stream, int ago);
    /// <summary>Number of bars of a stream up to and including the current one.</summary>
    public abstract int BarsAvailable(int stream);

    private readonly Dictionary<(PF, int), ISeries> _series = [];
    /// <summary>A price field as a series argument.</summary>
    public ISeries S(PF f, int stream = 1)
    {
        if (!_series.TryGetValue((f, stream), out var s)) _series[(f, stream)] = s = new PriceSeries(this, f, stream);
        return s;
    }
    private sealed class PriceSeries(LibHost h, PF f, int stream) : ISeries
    {
        public double this[int ago] => h.Price(f, stream, ago);
    }
    public double P(PF f, int stream = 1, int ago = 0) => Price(f, stream, ago);

    // ---- symbol and chart environment
    /// <summary>0 tick, 1 intraday (minute/second), 2 daily, 3 weekly, 4 monthly, ...</summary>
    public virtual int BarType(int stream = 1) => 1;
    public virtual double BarInterval(int stream = 1) => 1;
    /// <summary>MultiCharts DataCompression: 0 ticks, 1 intraday, 2 daily, 3 weekly, 4 monthly.</summary>
    public virtual int DataCompression(int stream = 1) => BarType(stream);
    public virtual double BigPointValue => 1;
    public virtual double PriceScale => 1;
    public virtual double MinMove => 1;
    public virtual int MaxBarsBack => 0;
    /// <summary>ExecOffset: bars back a function is being evaluated at when called as <c>F(...)[k]</c> (offsets add up).</summary>
    public virtual int ExecOffset => 0;
    public virtual bool IsLastBar => false;
    /// <summary>Backtests see completed bars only: BarStatus is 2 (closing tick).</summary>
    public virtual int BarStatus(int stream = 1) => 2;
    public virtual string SymbolCurrencyCode => "";
    public virtual string PortfolioCurrencyCode => "";
    public virtual double DailyLimit => 0;
    /// <summary>Default exchange session: one session per calendar day, 00:00 to 24:00 (2400), unless the host knows better.</summary>
    public virtual int SessionCount(int type) => 1;
    public virtual double SessionStartTime(int type, int n) => 0;
    public virtual double SessionEndTime(int type, int n) => 2400;
    public virtual double SessionStartDay(int type, int n) => DayOfWeekNow();
    public virtual double SessionEndDay(int type, int n) => DayOfWeekNow();
    public virtual bool SessionLastBar
    {
        get
        {
            double d = Price(PF.Date, 1, 0);
            return IsLastBar || NextBarDate() != d;
        }
    }
    /// <summary>Date (YYYMMDD) of the next data1 bar, or 0 if there is none.</summary>
    public virtual double NextBarDate() => 0;
    private double DayOfWeekNow() => W.DayOfWeek(Price(PF.Date, 1, 0));

    // ---- strategy state (an indicator host returns flat/zero)
    public virtual int MarketPosition(int ago = 0) => 0;
    public virtual double CurrentContracts => 0;
    public virtual double EntryPrice(int n = 0) => 0;
    public virtual double EntryDate(int n = 0) => 0;
    public virtual double ExitDate(int n = 0) => 0;
    public virtual double PositionProfit(int n = 0) => 0;
    public virtual double OpenPositionProfit => 0;
    public virtual double NetProfit => 0;
    public virtual double InitialCapital => 100000;
    public virtual double PortfolioNetProfit => NetProfit;
    public virtual double PortfolioOpenPositionProfit => OpenPositionProfit;

    // ---- application / real-time information (historical backtest values)
    public virtual double GetAppInfo(int code) => code switch
    {
        W.aiHighestDispValue => Price(PF.High, 1, 0),
        W.aiLowestDispValue => Price(PF.Low, 1, 0),
        W.aiRightDispDateTime => Price(PF.DateTime, 1, 0),
        W.aiLeftDispDateTime => Price(PF.DateTime, 1, 0),
        W.aiPlatform => 1,
        _ => 0,
    };
    public virtual double InsideAsk => Price(PF.Close, 1, 0);
    public virtual double InsideBid => Price(PF.Close, 1, 0);
    /// <summary>Date-time (OLE automation days) at which the current bar is calculated: the bar's own time in a backtest.</summary>
    public virtual double CalcDateTime => Price(PF.DateTime, 1, 0);
    public virtual double ComputerDateTime => DateTime.Now.ToOADate();
    public virtual double LastCalcDateTime => CalcDateTime;

    // ---- output, alerts and optimisation (no-ops in a backtest; text collected for inspection)
    public List<string> Output { get; } = [];
    public virtual void Print(string line) => Output.Add(line);
    public virtual void Alert(string text) { }
    public virtual void SetCustomFitnessValue(double v) { }

    // ---- drawing objects: ids are handed out so callers can keep them; nothing is drawn
    private int _drawId;
    public virtual int NewDrawingId() => ++_drawId;
}
