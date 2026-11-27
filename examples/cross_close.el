{ Tiny strategy used by the README. Buys the next bar when close crosses above the prior close. }
vars: armed(0);
if close cross over close[1] then
    buy("Go") 1 contracts next bar at market;
if marketposition = 1 and close < open then
    sell("Out") this bar on close;
