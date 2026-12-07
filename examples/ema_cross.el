{ Public sample. Fast EMA cross with an ATR trail. Not a researched strategy. }
Inputs: FastLen(9), SlowLen(21), ATRLen(14), TrailMult(2.0);
Variables: fastMA(0), slowMA(0), atrVal(0), trailStop(0);
fastMA = XAverage(Close, FastLen);
slowMA = XAverage(Close, SlowLen);
atrVal = AvgTrueRange(ATRLen);
If fastMA Crosses Over slowMA Then Buy ("EMA Cross") Next Bar at Market;
If fastMA Crosses Under slowMA Then Sell ("EMA Exit") Next Bar at Market;
If MarketPosition = 1 Then Begin
    trailStop = Highest(High, 10) - TrailMult * atrVal;
    Sell ("Trail") Next Bar at trailStop Stop;
End;
