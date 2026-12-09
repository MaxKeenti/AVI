using Convai.Runtime.Components;
using UnityEngine;

namespace Convai.Runtime.Embodiment.Speech
{
    /// <summary>When a measured voice level cannot describe the character's speech.</summary>
    internal static class SpeechOutput
    {
        internal const float MinAudibleVolume = 0.001f;

        // Read live at the caller's observation point. Browser playback does not use the
        // Unity listener; the caller supplies its existing platform choice or test override.
        internal static bool IsSilenced(ConvaiAudioOutput output, bool browserPlayback) =>
            output != null && (output.IsMuted || output.Volume <= MinAudibleVolume ||
                               output.AudioSource != null && output.AudioSource.mute) ||
            !browserPlayback && (AudioListener.pause || AudioListener.volume <= MinAudibleVolume);
    }
}
