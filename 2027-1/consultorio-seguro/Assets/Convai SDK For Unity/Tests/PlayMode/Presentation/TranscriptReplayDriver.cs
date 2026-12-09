#if UNITY_EDITOR
using System;
using Unity.Profiling;
using UnityEngine;
namespace Convai.Tests.PlayMode.Presentation
{
    public sealed class TranscriptReplayDriver : MonoBehaviour
    {
        internal const string UpdateScope = "Convai.Tests.TranscriptReplay.Update";
        internal const string LateScope = "Convai.Tests.TranscriptReplay.LateUpdate";
        private static readonly ProfilerMarker UpdateMarker = new(UpdateScope);
        private static readonly ProfilerMarker LateMarker = new(LateScope);
        internal Action Step, Present;
        private void LateUpdate()
        {
            using (UpdateMarker.Auto()) Step?.Invoke();
            using (LateMarker.Auto()) Present?.Invoke();
        }
    }
}
#endif
