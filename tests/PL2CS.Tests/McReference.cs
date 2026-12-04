namespace PL2CS.Tests;

/// <summary>
/// An independent, array-based restatement of MultiCharts' function definitions, written from the
/// semantics of the PowerLanguage library (not from PL2CS's runtime). Index F is the study's
/// CurrentBar 1. A function's own history before F is its initial value (0). Values before F are NaN.
/// </summary>
internal sealed class McReference
{
    public readonly double[] O, H, L, C, V;
    public readonly DateTime[] T;
    public readonly int F;
    public int N => C.Length;

    public McReference(IReadOnlyList<PL2CS.Runtime.Bar> bars, int first)
    {
        O = bars.Select(b => b.Open).ToArray();
        H = bars.Select(b => b.High).ToArray();
        L = bars.Select(b => b.Low).ToArray();
        C = bars.Select(b => b.Close).ToArray();
        V = bars.Select(b => b.Volume).ToArray();
        T = bars.Select(b => b.Time).ToArray();
        F = first;
    }

    private double[] New() { var a = new double[N]; Array.Fill(a, double.NaN); return a; }
    private static double At(double[] a, int i) => i >= 0 && i < a.Length && !double.IsNaN(a[i]) ? a[i] : 0;
    private static double Px(double[] a, int i) => i >= 0 && i < a.Length ? a[i] : 0;

    public static double Sum(double[] p, int i, int len) { double s = 0; for (int k = 0; k < len; k++) s += Px(p, i - k); return s; }
    public static double Avg(double[] p, int i, int len) => Sum(p, i, len) / len;
    public static double Hi(double[] p, int i, int len) { double m = Px(p, i); for (int k = 1; k < len; k++) if (Px(p, i - k) > m) m = Px(p, i - k); return m; }
    public static double Lo(double[] p, int i, int len) { double m = Px(p, i); for (int k = 1; k < len; k++) if (Px(p, i - k) < m) m = Px(p, i - k); return m; }

    public double[] Map(Func<int, double> f) { var r = New(); for (int i = F; i < N; i++) r[i] = f(i); return r; }

    public double[] XAverage(double[] p, double len, double factor)
    {
        var r = New();
        for (int i = F; i < N; i++) r[i] = i == F ? p[i] : r[i - 1] + factor * (p[i] - r[i - 1]);
        return r;
    }

    public double[] Rsi(double[] p, int len)
    {
        var r = New();
        double net = 0, tot = 0;
        for (int i = F; i < N; i++)
        {
            if (i == F)
            {
                net = (p[i] - Px(p, i - len)) / len;
                double s = 0;
                for (int k = 0; k < len; k++) s += Math.Abs(Px(p, i - k) - Px(p, i - k - 1));
                tot = s / len;
            }
            else
            {
                double ch = p[i] - p[i - 1];
                net += (1.0 / len) * (ch - net);
                tot += (1.0 / len) * (Math.Abs(ch) - tot);
            }
            r[i] = 50 * ((tot != 0 ? net / tot : 0) + 1);
        }
        return r;
    }

    public double[] Smoothed(double[] p, int len)
    {
        var r = New();
        for (int i = F; i < N; i++) r[i] = i == F ? Avg(p, i, len) : (Sum(p, i, len + 1) - r[i - 1]) / len;
        return r;
    }

    public double[] SumFC(double[] p, int len)
    {
        var r = New();
        for (int i = F; i < N; i++) r[i] = i == F ? Sum(p, i, len) : r[i - 1] + p[i] - Px(p, i - len);
        return r;
    }

    public double[] Trix(double[] p, int len)
    {
        var lg = p.Select(x => Math.Log(x)).ToArray();
        double a = 2.0 / (len + 1);
        var x1 = XAverage(lg, len, a);
        var x2 = XAverage(x1, len, a);
        var x3 = XAverage(x2, len, a);
        return Map(i => i == F ? 0 : (x3[i] - x3[i - 1]) * 10000);
    }

    public double[] Cum(double[] p) { var r = New(); double s = 0; for (int i = F; i < N; i++) { s += p[i]; r[i] = s; } return r; }

    public double[] Obv()
    {
        var r = New(); double s = 0;
        for (int i = F; i < N; i++) { double pc = Px(C, i - 1); if (C[i] > pc) s += V[i]; else if (C[i] < pc) s -= V[i]; r[i] = s; }
        return r;
    }

    public double[] AccumDist()
    {
        var r = New(); double s = 0;
        for (int i = F; i < N; i++) { double rg = H[i] - L[i]; s += rg > 0 ? (C[i] - O[i]) / rg * V[i] : 0; r[i] = s; }
        return r;
    }

    public double[] FastK(int len, out double[] num, out double[] den)
    {
        var r = New(); num = New(); den = New();
        for (int i = 0; i < N; i++)
        {
            double lo = Lo(L, i, len), hi = Hi(H, i, len);
            num[i] = C[i] - lo; den[i] = hi - lo;
            r[i] = den[i] > 0 ? num[i] / den[i] * 100 : 0;
        }
        return r;
    }

    /// <summary>Stochastic SmoothingType 1: averaged numerator/denominator padded with the CurrentBar-1 value.</summary>
    public (double[] fastD, double[] slowD) StochOrig(int sl, int l1, int l2)
    {
        FastK(sl, out var num, out var den);
        var fd = New(); var sd = New();
        double cn = 0, cd = 0, cf = 0;
        for (int i = F; i < N; i++)
        {
            int cb = i - F + 1;
            cn += num[i]; cd += den[i];
            double a4, a5;
            if (l1 - cb > 0) { a4 = (cn + (l1 - cb) * num[F]) / l1; a5 = (cd + (l1 - cb) * den[F]) / l1; }
            else { a4 = 0; a5 = 0; for (int k = 0; k < l1; k++) { a4 += num[i - k]; a5 += den[i - k]; } a4 /= l1; a5 /= l1; }
            fd[i] = a5 > 0 ? a4 / a5 * 100 : 0;
            cf += fd[i];
            if (l2 - cb > 0) sd[i] = (cf + (l2 - cb) * fd[F]) / l2;
            else { double s = 0; for (int k = 0; k < l2; k++) s += fd[i - k]; sd[i] = s / l2; }
        }
        return (fd, sd);
    }

    public (double[] fastD, double[] slowD) StochExp(int sl, int l1, int l2)
    {
        var k = FastK(sl, out _, out _);
        var kk = Map(i => k[i]);
        var fd = XAverage(kk, l1, 2.0 / (l1 + 1));
        var sd = XAverage(fd, l2, 1.0 / l2);
        return (fd, sd);
    }

    public double[] FastDOrig(int sl, int smooth)
    {
        // Pure price functions passed as series inputs are evaluated on their own past bars,
        // including bars before CurrentBar 1 (PL2CS's documented assumption).
        FastK(sl, out var num, out var den);
        var r = new double[N];
        for (int i = 0; i < N; i++) { double a = Avg(num, i, smooth), b = Avg(den, i, smooth); r[i] = b > 0 ? a / b * 100 : 0; }
        return r;
    }

    public (double[] plus, double[] minus, double[] dmi, double[] adx, double[] adxr) Dir(int len)
    {
        double TRc(int i) { double hi = Px(H, i), lo = Px(L, i), pc = Px(C, i - 1); if (pc > hi) hi = pc; else if (pc < lo) lo = pc; return hi - lo; }
        (double p, double m) Dm(int i)
        {
            double up = Px(H, i) - Px(H, i - 1), dn = Px(L, i - 1) - Px(L, i);
            if (up > dn && up > 0) return (up, 0);
            if (dn > up && dn > 0) return (0, dn);
            return (0, 0);
        }
        var pl = New(); var mi = New(); var dx = New(); var ax = New(); var axr = New();
        double sp = 0, sm = 0, vol = 0, cum = 0, a = 1.0 / len;
        for (int i = F; i < N; i++)
        {
            int cb = i - F + 1;
            if (cb == 1)
            {
                double s1 = 0, s2 = 0, s3 = 0;
                for (int k = 0; k < len; k++) { var d = Dm(i - k); s1 += d.p; s2 += d.m; s3 += TRc(i - k); }
                sp = s1 / len; sm = s2 / len; vol = s3 / len;
            }
            else
            {
                var d = Dm(i);
                sp += a * (d.p - sp); sm += a * (d.m - sm); vol += a * (TRc(i) - vol);
            }
            pl[i] = vol > 0 ? 100 * sp / vol : 0;
            mi[i] = vol > 0 ? 100 * sm / vol : 0;
            double t = pl[i] + mi[i];
            dx[i] = t > 0 ? 100 * Math.Abs(pl[i] - mi[i]) / t : 0;
            cum += dx[i];
            if (cb <= len) { ax[i] = cum / cb; axr[i] = (ax[i] + ax[F]) * .5; }
            else { ax[i] = ax[i - 1] + a * (dx[i] - ax[i - 1]); axr[i] = (ax[i] + ax[i - (len - 1)]) * .5; }
        }
        return (pl, mi, dx, ax, axr);
    }

    /// <summary>ParabolicSAR: returns the stop for the next bar (oParOp) and the position.</summary>
    public (double[] op, double[] pos) Sar(double step, double limit)
    {
        var rop = New(); var rpos = New();
        double hi = 0, lo = 0, af = 0, op = 0, pos = 0, cl = 0;
        for (int i = F; i < N; i++)
        {
            double hiPrev = hi, loPrev = lo;
            if (i == F) { op = H[i]; pos = -1; hi = H[i]; lo = L[i]; hiPrev = 0; loPrev = 0; }
            if (H[i] > hi) hi = H[i];
            if (L[i] < lo) lo = L[i];
            double h1 = Px(H, i - 1), l1 = Px(L, i - 1);
            if (pos == 1)
            {
                if (L[i] <= op) { pos = -1; cl = hi; hi = H[i]; lo = L[i]; af = step; op = cl + af * (lo - cl); op = Math.Max(op, Math.Max(H[i], h1)); }
                else { cl = op; if (hi > hiPrev && af < limit) af = Math.Min(af + step, limit); op = cl + af * (hi - cl); op = Math.Min(op, Math.Min(L[i], l1)); }
            }
            else
            {
                if (H[i] >= op) { pos = 1; cl = lo; hi = H[i]; lo = L[i]; af = step; op = cl + af * (hi - cl); op = Math.Min(op, Math.Min(L[i], l1)); }
                else { cl = op; if (lo < loPrev && af < limit) af = Math.Min(af + step, limit); op = cl + af * (lo - cl); op = Math.Max(op, Math.Max(H[i], h1)); }
            }
            rop[i] = op; rpos[i] = pos;
        }
        return (rop, rpos);
    }

    public (double value, double slope) LinReg(double[] p, int i, int len, double tgt)
    {
        double sx = len * (len - 1) * .5, sx2 = len * (len - 1) * (2.0 * len - 1) / 6, dv = sx * sx - len * sx2;
        double sxy = 0; for (int k = 0; k < len; k++) sxy += k * Px(p, i - k);
        double sy = Sum(p, i, len);
        double slope = (len * sxy - sx * sy) / dv;
        double icpt = (sy - slope * sx) / len;
        return (icpt + slope * (len - 1 - tgt), slope);
    }

    /// <summary>Daily OHLC as MultiCharts' OHLCPeriodsAgo builds it: periods open at F and on each date change; unseen = -1.</summary>
    public double[] Daily(int ago, char which)
    {
        var r = New();
        var per = new List<(double o, double h, double l, double c)>();
        for (int i = F; i < N; i++)
        {
            if (i == F || T[i].Date != T[i - 1].Date) per.Add((O[i], H[i], L[i], C[i]));
            else { var x = per[^1]; per[^1] = (x.o, Math.Max(x.h, H[i]), Math.Min(x.l, L[i]), C[i]); }
            int k = per.Count - 1 - ago;
            if (k < 0) { r[i] = -1; continue; }
            var d = per[k];
            r[i] = which switch { 'O' => d.o, 'H' => d.h, 'L' => d.l, _ => d.c };
        }
        return r;
    }
}
