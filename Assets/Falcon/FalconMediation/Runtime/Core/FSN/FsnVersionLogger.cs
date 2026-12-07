// Chỉ compile khi có define ENABLE_DEBUG_LOG.
// Không có define thì class này không tồn tại nên cũng không tự khởi tạo.
#if ENABLE_DEBUG_LOG
using UnityEngine;

internal static class FsnVersionLogger
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void LogVersion()
    {
        Debug.Log($"[FSN] Version: {FsnVersion.Version}");
    }
}
#endif
