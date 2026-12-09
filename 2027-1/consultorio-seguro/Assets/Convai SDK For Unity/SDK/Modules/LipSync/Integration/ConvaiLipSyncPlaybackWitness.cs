using Convai.Runtime.Embodiment.Speech;
using Convai.Runtime.Embodiment;
using UnityEngine;

namespace Convai.Modules.LipSync
{
    /// <summary>
    ///     Publishes where the character's lip-synced response ends (<see cref="ISpeechPlaybackWitness" />) on
    ///     the parent <see cref="EmbodimentContext" />, so Body Animation and Gaze can wind a performance down
    ///     with the voice. It registers in <see cref="OnEnable" /> and withdraws in <see cref="OnDisable" />.
    ///     <see cref="ConvaiLipSyncPlaybackWitnessInstaller" /> adds it on demand.
    /// </summary>
    [AddComponentMenu("")]
    [DisallowMultipleComponent]
    public sealed class ConvaiLipSyncPlaybackWitness : MonoBehaviour, ISpeechPlaybackWitness
    {
        private ConvaiLipSyncComponent _lipSync;
        private EmbodimentContext _context;
        private CharacterServiceRegistry.ServiceToken _token;

        SpeechPlaybackReading ISpeechPlaybackWitness.Current =>
            _lipSync != null ? _lipSync.GetSpeechPlaybackReading() : SpeechPlaybackReading.None;

        private void OnEnable()
        {
            if (_context != null || !ResolveLipSync()) return;
            if (!EmbodimentContext.TryResolve(this, out _context)) return;

            _token = _context.Provide<ISpeechPlaybackWitness>(this);
        }

        private void OnDisable()
        {
            if (_context == null) return;

            _token.Release();
            _token = default;
            _context = null;
        }

        private bool ResolveLipSync()
        {
            if (_lipSync != null) return true;

            _lipSync = GetComponentInParent<ConvaiLipSyncComponent>(true);
            if (_lipSync == null)
                _lipSync = GetComponentInChildren<ConvaiLipSyncComponent>(true);
            return _lipSync != null;
        }
    }
}
