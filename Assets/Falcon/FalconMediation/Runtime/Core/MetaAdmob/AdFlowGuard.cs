namespace Falcon.Admob
{
    using UnityEngine;

    public static class AdFlowGuard
    {
        private static int _adFlowDepth;
        private static float _adFlowDepthSinceRealtime;
        private static float _lastAdEndRealtime = -999f;

        private const float _MAX_AD_FLOW_SECONDS = 600f;

        public static void BeginAdFlow()
        {
            if (_adFlowDepth == 0) _adFlowDepthSinceRealtime = Time.realtimeSinceStartup;
            _adFlowDepth++;
        }

        public static void EndAdFlow()
        {
            if (_adFlowDepth > 0) _adFlowDepth--;
            if (_adFlowDepth == 0) _lastAdEndRealtime = Time.realtimeSinceStartup;
        }

        public static bool ShouldSuppressAppOpen(float guardSeconds = 2f)
        {
            if (_adFlowDepth > 0 && Time.realtimeSinceStartup - _adFlowDepthSinceRealtime < _MAX_AD_FLOW_SECONDS)
                return true;
            return Time.realtimeSinceStartup - _lastAdEndRealtime < guardSeconds;
        }
    }
}
