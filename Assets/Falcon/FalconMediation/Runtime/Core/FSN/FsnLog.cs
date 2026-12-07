using System;
using System.Diagnostics;

/// <summary>Log dùng chung cho toàn package FalconMediation (FSN + Meta AdMob).</summary>
internal static class FsnLog
{
    public const string Symbol = "ENABLE_DEBUG_LOG";

    [Conditional(Symbol)]
    public static void Log(object message) => UnityEngine.Debug.Log(message);

    [Conditional(Symbol)]
    public static void Warning(object message) => UnityEngine.Debug.LogWarning(message);

    [Conditional(Symbol)]
    public static void Error(object message) => UnityEngine.Debug.LogError(message);

    // KHÔNG gate: log exception luôn in kể cả bản release.
    public static void Exception(Exception exception) => UnityEngine.Debug.LogException(exception);

    // KHÔNG gate: lỗi bắt được trong catch. Truyền Exception thì in kèm stack trace.
    public static void CaughtError(object error)
    {
        if (error is Exception e) UnityEngine.Debug.LogException(e);
        else UnityEngine.Debug.LogError(error);
    }
}
