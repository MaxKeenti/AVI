using Convai.Runtime.Components;
using Convai.Runtime.Embodiment.Speech;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Embodiment
{
    public sealed class SpeechOutputTests
    {
        [TestCase(false, "audible", false)]
        [TestCase(true, "audible", false)]
        [TestCase(false, "outputMute", true)]
        [TestCase(true, "outputMute", true)]
        [TestCase(false, "outputZero", true)]
        [TestCase(true, "outputZero", true)]
        [TestCase(false, "outputThreshold", true)]
        [TestCase(true, "outputThreshold", true)]
        [TestCase(false, "outputAboveThreshold", false)]
        [TestCase(true, "outputAboveThreshold", false)]
        [TestCase(false, "sourceMute", true)]
        [TestCase(true, "sourceMute", true)]
        [TestCase(false, "listenerPause", true)]
        [TestCase(true, "listenerPause", false)]
        [TestCase(false, "listenerThreshold", true)]
        [TestCase(true, "listenerThreshold", false)]
        [TestCase(false, "missingOutput", false)]
        [TestCase(true, "missingOutput", false)]
        [TestCase(false, "missingOutputPausedListener", true)]
        [TestCase(true, "missingOutputPausedListener", false)]
        [TestCase(false, "destroyedOutput", false)]
        [TestCase(true, "destroyedOutput", false)]
        [TestCase(false, "destroyedOutputPausedListener", true)]
        [TestCase(true, "destroyedOutputPausedListener", false)]
        public void SilenceFollowsTheOutputAndOnlyTheNativeListener(bool browser, string condition, bool expected)
        {
            bool previousPause = AudioListener.pause;
            float previousVolume = AudioListener.volume;
            var go = new GameObject(nameof(SpeechOutputTests));
            try
            {
                AudioListener.pause = false;
                AudioListener.volume = 1f;
                ConvaiAudioOutput output = go.AddComponent<ConvaiAudioOutput>();
                // Edit Mode need not invoke Awake; bind the same source the component would find.
                typeof(ConvaiAudioOutput).GetProperty(nameof(ConvaiAudioOutput.AudioSource))!
                    .SetValue(output, go.GetComponent<AudioSource>());
                output.Volume = 1f;
                switch (condition)
                {
                    case "outputMute": output.IsMuted = true; break;
                    case "outputZero": output.Volume = 0f; break;
                    case "outputThreshold": output.Volume = 0.001f; break;
                    case "outputAboveThreshold": output.Volume = 0.0011f; break;
                    case "sourceMute": output.AudioSource.mute = true; break;
                    case "listenerPause": AudioListener.pause = true; break;
                    case "listenerThreshold": AudioListener.volume = 0.001f; break;
                    case "missingOutput": output = null; break;
                    case "missingOutputPausedListener": output = null; AudioListener.pause = true; break;
                    // A destroyed component is Unity's null, not a C# null: it must read as a missing output.
                    case "destroyedOutput": Object.DestroyImmediate(output); break;
                    case "destroyedOutputPausedListener": Object.DestroyImmediate(output); AudioListener.pause = true; break;
                }

                Assert.That(SpeechOutput.IsSilenced(output, browser), Is.EqualTo(expected));
            }
            finally
            {
                Object.DestroyImmediate(go);
                AudioListener.pause = previousPause;
                AudioListener.volume = previousVolume;
            }
        }
    }
}
