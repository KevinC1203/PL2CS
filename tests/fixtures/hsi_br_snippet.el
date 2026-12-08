{ Synthetic fragment: Bollinger hedge + stops (no license once block). }
inputs: L1(60), N1(1.5), L2(60), N2(1.5);
variables: BD1(0), BU1(0);
vars: MP(0), v1(0);
BD1 = BollingerBand(Close, L2, -N2);
BU1 = BollingerBand(Close, L1, N1);
MP = marketposition;
if CurrentBar > 1 and Close crosses over BD1 and MP >= 0 then
    buy("Hedge_LE") next bar at market;
if CurrentBar > 1 and Close crosses under BU1 and MP > 0 then
    sell this bar on close;
setstopcontract;
if MP > 0 then begin
    setprofittarget(100);
    setstoploss(50);
end;
if MP > 0 and EntryDate(0) > 0 and date - entrydate > 2 then
    sell next bar at v1 stop;