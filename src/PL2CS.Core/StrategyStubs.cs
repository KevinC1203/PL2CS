namespace PL2CS.Core;

/// <summary>PowerLanguage names stubbed for compile/backtest (drawing, alerts, environment).</summary>
internal static class StrategyStubs
{
    private static readonly HashSet<string> AppInfoCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "aiapplicationtype", "airealtimecalc", "aioptimizing", "aihighestdispvalue", "ailowestdispvalue",
        "airightdispdatetime", "aileftdispdatetime", "aiplatform", "aibacktesting", "aistrategyauto",
        "aiintrabarorder", "aimacroenabled", "aispacetoright", "aibarspacing",
    };

    private static readonly HashSet<string> VoidCalls = new(StringComparer.OrdinalIgnoreCase)
    {
        "plot1", "plot2", "plot3", "plot4", "plot", "print", "alert", "setcustomfitnessvalue",
    };

    private static readonly HashSet<string> DrawingIdCalls = new(StringComparer.OrdinalIgnoreCase)
    {
        "arw_new", "arw_newself", "tl_new", "text_new", "rectangle_new",
    };

    public static bool IsAppInfoCode(string name) => AppInfoCodes.Contains(name);

    public static bool IsVoidCall(string name) => VoidCalls.Contains(name);

    public static bool IsDrawingIdCall(string name) => DrawingIdCalls.Contains(name);

    public static bool IsGetAppInfo(string name) =>
        name.Equals("getappinfo", StringComparison.OrdinalIgnoreCase);

    public static string EmitAppInfoCode(string name) => name.ToLowerInvariant() switch
    {
        "aiapplicationtype" => "PL2CS.Runtime.Lib.W.aiApplicationType",
        "airealtimecalc" => "PL2CS.Runtime.Lib.W.aiRealTimeCalc",
        "aioptimizing" => "PL2CS.Runtime.Lib.W.aiOptimizing",
        "aihighestdispvalue" => "PL2CS.Runtime.Lib.W.aiHighestDispValue",
        "ailowestdispvalue" => "PL2CS.Runtime.Lib.W.aiLowestDispValue",
        "airightdispdatetime" => "PL2CS.Runtime.Lib.W.aiRightDispDateTime",
        "aileftdispdatetime" => "PL2CS.Runtime.Lib.W.aiLeftDispDateTime",
        "aiplatform" => "PL2CS.Runtime.Lib.W.aiPlatform",
        "aibacktesting" => "PL2CS.Runtime.Lib.W.aiBacktesting",
        "aistrategyauto" => "PL2CS.Runtime.Lib.W.aiStrategyAuto",
        "aiintrabarorder" => "PL2CS.Runtime.Lib.W.aiIntrabarOrder",
        "aimacroenabled" => "PL2CS.Runtime.Lib.W.aiMacroEnabled",
        "aispacetoright" => "PL2CS.Runtime.Lib.W.aiSpaceToRight",
        "aibarspacing" => "PL2CS.Runtime.Lib.W.aiBarSpacing",
        _ => "0",
    };
}