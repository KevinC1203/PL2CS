{ golden_export.el - PL2CS Phase 1 golden export (MultiCharts indicator).

  Purpose: print, for every calculated bar, the value MultiCharts' own built-in functions
  return, so PL2CS's ports can be compared bar by bar:

      pl2cs golden golden_export.el --data <bars.txt> --mc <golden.csv> --maxbarsback 40

  How to use in MultiCharts / PowerLanguage Editor:
    1. New Indicator named PL2CS_GoldenExport, paste this file, compile.
    2. Insert it on any chart (e.g. TX 5 or 15 minutes). Format Study > Properties:
       Max number of bars study will reference = User Specified 40 (must match --maxbarsback).
       Leave "Update on every tick" off; only historical bars are needed.
    3. Set the OutFile input to a writable path. The file is rewritten on each recalculation.
    4. Export the same chart's bars (Date, Time, Open, High, Low, Close, Volume) with
       File > Export Data, and pass that file as --data.
  The lines between GOLDEN-PRINT-BEGIN and GOLDEN-PRINT-END are MultiCharts-only (file output);
  "pl2cs golden" removes them and runs the rest, which is identical to the unit-test probe. }

{GOLDEN-PRINT-BEGIN}
inputs: OutFile("C:\PL2CS\golden.csv");
{GOLDEN-PRINT-END}
vars: pxa(0), pxao(0), psma(0), prsi(0), pmacd(0), ptrix(0), pcum(0), pobv(0), pad(0),
      psfc(0), pafc(0), ppo(0), phfc(0), plfc(0), phi(0), plo(0), pmom(0), proc(0),
      plrv(0), plrs(0), pcci(0), pavd(0), ppr(0), pwa(0), pta(0), phb(0), plb(0),
      pfk(0), pfd(0), psk(0), psd(0), pfdo(0), psdo(0), pfdc(0), pskc(0), psdc(0),
      pst(0), pk1(0), pd1(0), pk1s(0), pd1s(0), pk2(0), pd2(0), pk2s(0), pd2s(0),
      padx(0), padxr(0), pdmi(0), pdp(0), pdm(0),
      pcl(0), pop(0), ppos(0), ptr(0), phd0(0), phd1(0), pld2(0), pod1(0), pcd3(0),
      pchg(0), pxv(0), pavgx(0), psum(0), psds(0), pxcond(0), pxall(0);
pxa = XAverage(Close, 10);
pxao = XAverageOrig(Close, 10);
psma = SmoothedAverage(Close, 9);
prsi = RSI(Close, 14);
pmacd = MACD(Close, 12, 26);
ptrix = TRIX(Close, 9);
pcum = Cum(Volume);
pobv = OBV;
pad = AccumDist(Volume);
psfc = SummationFC(Close, 10);
pafc = AverageFC(Close, 10);
ppo = PriceOscillator(Close, 5, 20);
phfc = HighestFC(High, 7);
plfc = LowestFC(Low, 7);
phi = Highest(High, 7);
plo = Lowest(Low, 7);
pmom = Momentum(Close, 5);
proc = RateOfChange(Close, 5);
plrv = LinearRegValue(Close, 8, 0);
plrs = LinearRegSlope(Close, 8);
pcci = CCI(14);
pavd = AvgDeviation(Close, 10);
ppr = PercentR(14);
pwa = WAverage(Close, 6);
pta = TriAverage(Close, 7);
phb = HighestBar(High, 9);
plb = LowestBar(Low, 9);
pfk = FastK(14);
pfd = FastD(14);
psk = SlowK(14);
psd = SlowD(14);
pfdo = FastDCustomOrig(High, Low, Close, 14, 3);
psdo = SlowDCustomOrig(High, Low, Close, 14, 3, 3);
pfdc = FastDClassic(14);
pskc = SlowKClassic(14, 3);
psdc = SlowDClassic(14, 3);
pst = Stochastic(High, Low, Close, 14, 3, 3, 1, pk1, pd1, pk1s, pd1s);
Value1 = Stochastic(High, Low, Close, 14, 3, 3, 2, pk2, pd2, pk2s, pd2s);
padx = ADX(14);
padxr = ADXR(14);
pdmi = DMI(14);
pdp = DMIPlus(14);
pdm = DMIMinus(14);
Value2 = ParabolicSAR(0.02, 0.2, pcl, pop, ppos, ptr);
phd0 = HighD(0);
phd1 = HighD(1);
pld2 = LowD(2);
pod1 = OpenD(1);
pcd3 = CloseD(3);
pchg = Close - Close[1];
pxv = XAverage(pchg, 5);
pavgx = Average(Close - Open, 5);
psum = Summation(Close, 6);
psds = StandardDev(Close, 10, 2);
if Mod(CurrentBar, 3) = 0 then pxcond = XAverage(High, 6);
pxall = XAverage(High, 6);

{GOLDEN-PRINT-BEGIN}
if CurrentBar = 1 then begin
    FileDelete(OutFile);
    Print(File(OutFile), "Date,Time,CurrentBar,Open,High,Low,Close,Volume,pxa,pxao,psma,prsi,pmacd,ptrix,pcum,pobv,pad,psfc,pafc,ppo,phfc,plfc,phi,plo,pmom,proc,plrv,plrs,pcci,pavd,ppr,pwa,pta,phb,plb,pfk,pfd,psk,psd,pfdo,psdo,pfdc,pskc,psdc,pst,pk1,pd1,pk1s,pd1s,pk2,pd2,pk2s,pd2s,padx,padxr,pdmi,pdp,pdm,pcl,pop,ppos,ptr,phd0,phd1,pld2,pod1,pcd3,pchg,pxv,pavgx,psum,psds,pxcond,pxall");
end;
Print(File(OutFile),
        NumToStr(Date, 0),
        ",", NumToStr(Time, 0),
        ",", NumToStr(CurrentBar, 0),
        ",", NumToStr(Open, 10),
        ",", NumToStr(High, 10),
        ",", NumToStr(Low, 10),
        ",", NumToStr(Close, 10),
        ",", NumToStr(Volume, 10),
        ",", NumToStr(pxa, 10),
        ",", NumToStr(pxao, 10),
        ",", NumToStr(psma, 10),
        ",", NumToStr(prsi, 10),
        ",", NumToStr(pmacd, 10),
        ",", NumToStr(ptrix, 10),
        ",", NumToStr(pcum, 10),
        ",", NumToStr(pobv, 10),
        ",", NumToStr(pad, 10),
        ",", NumToStr(psfc, 10),
        ",", NumToStr(pafc, 10),
        ",", NumToStr(ppo, 10),
        ",", NumToStr(phfc, 10),
        ",", NumToStr(plfc, 10),
        ",", NumToStr(phi, 10),
        ",", NumToStr(plo, 10),
        ",", NumToStr(pmom, 10),
        ",", NumToStr(proc, 10),
        ",", NumToStr(plrv, 10),
        ",", NumToStr(plrs, 10),
        ",", NumToStr(pcci, 10),
        ",", NumToStr(pavd, 10),
        ",", NumToStr(ppr, 10),
        ",", NumToStr(pwa, 10),
        ",", NumToStr(pta, 10),
        ",", NumToStr(phb, 10),
        ",", NumToStr(plb, 10),
        ",", NumToStr(pfk, 10),
        ",", NumToStr(pfd, 10),
        ",", NumToStr(psk, 10),
        ",", NumToStr(psd, 10),
        ",", NumToStr(pfdo, 10),
        ",", NumToStr(psdo, 10),
        ",", NumToStr(pfdc, 10),
        ",", NumToStr(pskc, 10),
        ",", NumToStr(psdc, 10),
        ",", NumToStr(pst, 10),
        ",", NumToStr(pk1, 10),
        ",", NumToStr(pd1, 10),
        ",", NumToStr(pk1s, 10),
        ",", NumToStr(pd1s, 10),
        ",", NumToStr(pk2, 10),
        ",", NumToStr(pd2, 10),
        ",", NumToStr(pk2s, 10),
        ",", NumToStr(pd2s, 10),
        ",", NumToStr(padx, 10),
        ",", NumToStr(padxr, 10),
        ",", NumToStr(pdmi, 10),
        ",", NumToStr(pdp, 10),
        ",", NumToStr(pdm, 10),
        ",", NumToStr(pcl, 10),
        ",", NumToStr(pop, 10),
        ",", NumToStr(ppos, 10),
        ",", NumToStr(ptr, 10),
        ",", NumToStr(phd0, 10),
        ",", NumToStr(phd1, 10),
        ",", NumToStr(pld2, 10),
        ",", NumToStr(pod1, 10),
        ",", NumToStr(pcd3, 10),
        ",", NumToStr(pchg, 10),
        ",", NumToStr(pxv, 10),
        ",", NumToStr(pavgx, 10),
        ",", NumToStr(psum, 10),
        ",", NumToStr(psds, 10),
        ",", NumToStr(pxcond, 10),
        ",", NumToStr(pxall, 10));
{GOLDEN-PRINT-END}
