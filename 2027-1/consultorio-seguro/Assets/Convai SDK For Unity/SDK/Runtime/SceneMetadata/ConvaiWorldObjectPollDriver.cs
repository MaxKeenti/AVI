using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using UnityEngine;

namespace Convai.Runtime.SceneMetadata
{
    /// <summary>
    ///     Shared poll clock for the spatial facts of <see cref="ConvaiWorldObject" /> world objects.
    ///     Started when the first world object registers and stopped when the last unregisters.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("")]
    internal sealed class ConvaiWorldObjectPollDriver : MonoBehaviour
    {
        private const float DefaultPollIntervalSeconds = 0.25f;

        private static ConvaiWorldObjectPollDriver _instance;
        private float _nextPollTime = -1f;
        private readonly ConvaiSpatialContextProducer _spatial = new();

        internal static void EnsureStarted()
        {
            if (_instance == null)
            {
                ConvaiManager manager = ConvaiSceneComponents.Services?.Manager;
                if (manager == null) return;

                _instance = manager.gameObject.GetComponent<ConvaiWorldObjectPollDriver>();
                if (_instance == null)
                    _instance = manager.gameObject.AddComponent<ConvaiWorldObjectPollDriver>();
            }

            _instance.enabled = true;
        }

        // Disabled rather than destroyed: a deferred Destroy could null the instance after a
        // same-frame registration had already reused it, silently stopping the poll.
        internal static void StopIfIdle()
        {
            if (_instance == null || ConvaiWorldObjectRegistry.Count > 0) return;

            _instance.enabled = false;
        }

        private void OnDisable() => _spatial.Clear();

        private void OnDestroy()
        {
            if (_instance == this)
                _instance = null;
        }

        private void Update()
        {
            if (ConvaiWorldObjectRegistry.Count == 0)
            {
                enabled = false;
                return;
            }

            float now = Time.unscaledTime;
            if (now < _nextPollTime) return;
            _nextPollTime = now + DefaultPollIntervalSeconds;

            _spatial.Poll(ConvaiWorldObjectUtility.ResolveAgentRegistry());
        }
    }
}
