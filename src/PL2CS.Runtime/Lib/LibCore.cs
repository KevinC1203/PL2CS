using System.Globalization;

namespace PL2CS.Runtime.Lib;

/// <summary>Price fields a library function can read from a data stream.</summary>
public enum PF { Open, High, Low, Close, Volume, Ticks, OpenInt, Date, Time, TimeS, DateTime, UpTicks, DownTicks }

/// <summary>A numeric series: [0] is the current bar, [k] is k bars ago.</summary>
public interface ISeries { double this[int ago] { get; } }
/// <summary>A true/false series.</summary>
public interface IBSeries { bool this[int ago] { get; } }
/// <summary>A numericref argument: the callee reads and writes the caller's storage.</summary>
public interface IRef { double Value { get; set; } }

/// <summary>Raised by RaiseRunTimeError and by PowerLanguage runtime faults (array bounds, bad inputs).</summary>
public sealed class PLRuntimeException(string message) : Exception(message);

/// <summary>Common shape of per-instance PowerLanguage variables (they keep one value per bar).</summary>
public abstract class VarBase
{
    public bool IntrabarPersist { get; init; }
    internal abstract void Push();
    internal abstract void Rollback();
}

/// <summary>A numeric variable with bar history (also the function's own return value).</summary>
public sealed class Num : VarBase, ISeries, IRef
{
    private readonly List<double> _h = [];
    private double _init;
    public Num(double init = 0) { _init = init; }
    /// <summary>Sets the declared initial value (evaluated once, when the function first runs).</summary>
    public void Init(double v) { _init = v; if (_h.Count == 0) _h.Add(v); else _h[^1] = v; }
    public double Value
    {
        get => _h.Count == 0 ? _init : _h[^1];
        set { if (_h.Count == 0) _h.Add(value); else _h[^1] = value; }
    }
    public double this[int ago]
    {
        get
        {
            if (ago <= 0) return Value;
            int k = _h.Count - 1 - ago;
            return k >= 0 ? _h[k] : _init;
        }
    }
    internal override void Push() => _h.Add(_h.Count == 0 ? _init : _h[^1]);
    internal override void Rollback() { if (_h.Count > 0) _h[^1] = _h.Count > 1 ? _h[^2] : _init; }
}

/// <summary>A true/false variable with bar history.</summary>
public sealed class Flag : VarBase, IBSeries
{
    private readonly List<bool> _h = [];
    private bool _init;
    public Flag(bool init = false) { _init = init; }
    public void Init(bool v) { _init = v; if (_h.Count == 0) _h.Add(v); else _h[^1] = v; }
    public bool Value
    {
        get => _h.Count == 0 ? _init : _h[^1];
        set { if (_h.Count == 0) _h.Add(value); else _h[^1] = value; }
    }
    public bool this[int ago]
    {
        get
        {
            if (ago <= 0) return Value;
            int k = _h.Count - 1 - ago;
            return k >= 0 ? _h[k] : _init;
        }
    }
    internal override void Push() => _h.Add(_h.Count == 0 ? _init : _h[^1]);
    internal override void Rollback() { if (_h.Count > 0) _h[^1] = _h.Count > 1 ? _h[^2] : _init; }
}

/// <summary>A string variable with bar history.</summary>
public sealed class Str : VarBase
{
    private readonly List<string> _h = [];
    private string _init;
    public Str(string init = "") { _init = init; }
    public void Init(string v) { _init = v; if (_h.Count == 0) _h.Add(v); else _h[^1] = v; }
    public string Value
    {
        get => _h.Count == 0 ? _init : _h[^1];
        set { if (_h.Count == 0) _h.Add(value); else _h[^1] = value; }
    }
    public string this[int ago]
    {
        get
        {
            if (ago <= 0) return Value;
            int k = _h.Count - 1 - ago;
            return k >= 0 ? _h[k] : _init;
        }
    }
    internal override void Push() => _h.Add(_h.Count == 0 ? _init : _h[^1]);
    internal override void Rollback() { if (_h.Count > 0) _h[^1] = _h.Count > 1 ? _h[^2] : _init; }
}

/// <summary>
/// The history of an expression passed as a numericseries argument. It records one value per
/// bar (keyed by the host bar index); bars before the first record read the first value (as the
/// strategy-level call-site buffer does), and a
/// bar the call did not run on repeats the last value before it.
/// </summary>
public sealed class ArgBuf : ISeries
{
    private readonly List<double> _v = [];
    private int _first = -1;
    private LibHost? _h;
    public ISeries Set(LibHost h, double value)
    {
        _h = h;
        int b = h.BarIndex;
        if (_first < 0) { _first = b; _v.Add(value); return this; }
        int k = b - _first;
        if (k < 0) { return this; }
        while (_v.Count <= k) _v.Add(_v[^1]);
        _v[k] = value;
        return this;
    }
    public double this[int ago]
    {
        get
        {
            if (_first < 0 || _h == null) return 0;
            int k = _h.BarIndex - _first - Math.Max(0, ago);
            if (k < 0) return _v[0];
            if (k >= _v.Count) return _v[^1];
            return _v[k];
        }
    }
}

/// <summary>Boolean counterpart of <see cref="ArgBuf"/>.</summary>
public sealed class BArgBuf : IBSeries
{
    private readonly List<bool> _v = [];
    private int _first = -1;
    private LibHost? _h;
    public IBSeries Set(LibHost h, bool value)
    {
        _h = h;
        int b = h.BarIndex;
        if (_first < 0) { _first = b; _v.Add(value); return this; }
        int k = b - _first;
        if (k < 0) return this;
        while (_v.Count <= k) _v.Add(_v[^1]);
        _v[k] = value;
        return this;
    }
    public bool this[int ago]
    {
        get
        {
            if (_first < 0 || _h == null) return false;
            int k = _h.BarIndex - _first - Math.Max(0, ago);
            if (k < 0) return _v[0];
            if (k >= _v.Count) return _v[^1];
            return _v[k];
        }
    }
}

/// <summary>A constant used where a series is required.</summary>
public sealed class ConstSeries(double v) : ISeries
{
    public double this[int ago] => v;
}

/// <summary>A numericref to a plain value (used when the caller passes a non-variable).</summary>
public sealed class BoxRef(double v) : IRef
{
    public double Value { get; set; } = v;
}

/// <summary>A numericref to one array element.</summary>
public sealed class ElemRef(PLArray a, int i, int j = -1, int k = -1) : IRef
{
    public double Value { get => a.Get(i, j, k); set => a.Set(value, i, j, k); }
}

/// <summary>A numericref backed by getter/setter delegates (strategy variables, inputs).</summary>
public sealed class FuncRef(Func<double> get, Action<double> set) : IRef
{
    public double Value { get => get(); set => set(value); }
}

/// <summary>
/// A PowerLanguage numeric array. Declared bounds are upper indices (a[10] holds 0..10).
/// Arrays have no bar history. Out-of-range access is a runtime error, as in MultiCharts.
/// </summary>
public sealed class PLArray
{
    private double[] _d;
    private int[] _ub;
    private readonly double _init;
    public bool Dynamic { get; }

    public PLArray(double init, params int[] upper)
    {
        _init = init;
        Dynamic = upper.Length == 0;
        _ub = Dynamic ? [0] : upper.Select(u => Math.Max(0, u)).ToArray();
        _d = new double[Size()];
        Array.Fill(_d, init);
    }

    private int Size() { int n = 1; foreach (var u in _ub) n *= u + 1; return n; }
    public int Rank => _ub.Length;
    /// <summary>Upper index of dimension <paramref name="dim"/> (the value an input's [MaxSize] name reads).</summary>
    public int Upper(int dim = 0) => dim < _ub.Length ? _ub[dim] : 0;

    private int Offset(int i, int j, int k)
    {
        int[] ix = _ub.Length switch { 1 => [i], 2 => [i, j], _ => [i, j, k] };
        int off = 0;
        for (int d = 0; d < _ub.Length; d++)
        {
            int x = d < ix.Length ? ix[d] : 0;
            if (x < 0 || x > _ub[d]) throw new PLRuntimeException($"Array bounds. Wrong index value: {x}");
            off = off * (_ub[d] + 1) + x;
        }
        return off;
    }

    public double Get(int i, int j = -1, int k = -1) => _d[Offset(i, j < 0 ? 0 : j, k < 0 ? 0 : k)];
    public void Set(double v, int i, int j = -1, int k = -1) => _d[Offset(i, j < 0 ? 0 : j, k < 0 ? 0 : k)] = v;
    public double this[double i] { get => Get(Ix(i)); set => Set(value, Ix(i)); }
    public double this[double i, double j] { get => Get(Ix(i), Ix(j)); set => Set(value, Ix(i), Ix(j)); }
    public double this[double i, double j, double k] { get => Get(Ix(i), Ix(j), Ix(k)); set => Set(value, Ix(i), Ix(j), Ix(k)); }
    private static int Ix(double x) => (int)Math.Truncate(x);

    /// <summary>Array_SetMaxIndex: resizes a one-dimensional (dynamic) array, keeping values.</summary>
    public bool SetMaxIndex(double max)
    {
        int m = (int)Math.Truncate(max);
        if (m < 0 || _ub.Length != 1) return false;
        var n = new double[m + 1];
        Array.Fill(n, _init);
        Array.Copy(_d, n, Math.Min(_d.Length, n.Length));
        _d = n;
        _ub = [m];
        return true;
    }
    public int MaxIndex => _ub[0];
}

/// <summary>
/// Base class of a ported MultiCharts library function. One instance exists per call site
/// (per caller instance), so each call site keeps its own variables and history.
/// A series function advances on every calculated bar: a caller runs any series child it did
/// not call on a bar at the end of that bar (see <see cref="FlushChildren"/>).
/// </summary>
public abstract class LibFunction
{
    protected readonly LibHost H;
    private readonly List<VarBase> _vars = [];
    private int _bar = int.MinValue;
    private long _pass = -1;
    private bool _initialized;
    public bool IsSeries { get; }

    protected LibFunction(LibHost host, bool isSeries)
    {
        H = host;
        IsSeries = isSeries;
    }

    protected T Var<T>(T v) where T : VarBase { _vars.Add(v); return v; }

    /// <summary>True once the function has run during the host's current bar and pass.</summary>
    public bool CalledThisPass => _bar == H.BarIndex && _pass == H.Pass;

    /// <summary>Starts one execution: a new bar pushes history; a new pass on the same bar rolls back non-IntrabarPersist variables.</summary>
    protected bool Enter()
    {
        if (_bar != H.BarIndex)
        {
            foreach (var v in _vars) v.Push();
            _bar = H.BarIndex;
            _pass = H.Pass;
        }
        else if (_pass != H.Pass)
        {
            foreach (var v in _vars) if (!v.IntrabarPersist) v.Rollback();
            _pass = H.Pass;
        }
        if (!_initialized) { _initialized = true; return true; }
        return false;
    }

    /// <summary>Runs series children that were not called this bar (MultiCharts series-function rule).</summary>
    protected virtual void FlushChildren() { }

    protected static double B(bool b) => b ? 1 : 0;
    /// <summary><c>ref[k]</c>: the history of the variable a numericref is bound to (its value when it has none).</summary>
    protected static double RH(IRef r, int ago) => ago > 0 && r is ISeries s ? s[ago] : r.Value;

    /// <summary>Loop iterations allowed per function per bar before the run is stopped as an endless loop.</summary>
    public static long MaxLoopIterations { get; set; } = 50_000_000;
    private long _loops;
    private int _loopBar = int.MinValue;
    /// <summary>Stops a runaway loop (MultiCharts aborts a study that loops without end).</summary>
    protected void LoopGuard()
    {
        if (_loopBar != H.BarIndex) { _loopBar = H.BarIndex; _loops = 0; }
        if (++_loops > MaxLoopIterations) throw new PLRuntimeException($"{GetType().Name}: infinite loop detected");
    }
    protected double Out(string line) { H.Print(line); return 0; }
    protected double AlertOut(string text) { H.Alert(text); return 0; }
    protected double Fitness(double v) { H.SetCustomFitnessValue(v); return 0; }
}

/// <summary>A series read <c>k</c> bars further back (an argument like <c>Close[1]</c>).</summary>
public sealed class Shifted(ISeries s, int k) : ISeries
{
    public double this[int ago] => s[ago + k];
}

/// <summary>
/// A series computed from prices on demand: <c>this[k]</c> evaluates the expression k bars back.
/// Used for price-only expressions passed as numericseries (for example <c>AbsValue(C - C[1])</c>),
/// so a function sees real values on bars before its first call.
/// </summary>
public sealed class FnSeries(Func<int, double> f) : ISeries
{
    public double this[int ago] => f(Math.Max(0, ago));
}

/// <summary>
/// A view of a host <see cref="Offset"/> bars in the past. A price-only function passed as a
/// numericseries argument is evaluated through it on earlier bars, including bars before its
/// call site first ran (bars before CurrentBar 1 too).
/// </summary>
public sealed class ShiftHost(LibHost host, ShiftHost? parent = null) : LibHost
{
    private readonly LibHost b = (LibHost?)parent ?? host;
    public int Offset;
    /// <summary>Bars back from the host of the function that created this view (offsets of nested views add up).</summary>
    public int Rel => Offset + (parent?.Rel ?? 0);
    public override int BarIndex => b.BarIndex - Offset;
    public override long Pass => b.Pass;
    public override int CurrentBar(int stream = 1) => b.CurrentBar(stream) - Offset;
    public override double Price(PF field, int stream, int ago) => b.Price(field, stream, ago + Offset);
    public override int BarsAvailable(int stream) => Math.Max(0, b.BarsAvailable(stream) - Offset);
    public override int BarType(int stream = 1) => b.BarType(stream);
    public override double BarInterval(int stream = 1) => b.BarInterval(stream);
    public override int DataCompression(int stream = 1) => b.DataCompression(stream);
    public override double BigPointValue => b.BigPointValue;
    public override double PriceScale => b.PriceScale;
    public override double MinMove => b.MinMove;
    public override int MaxBarsBack => b.MaxBarsBack;
    public override int ExecOffset => Offset + b.ExecOffset;
}
