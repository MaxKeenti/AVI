using Convai.Domain.Embodiment.Semantics;

namespace Convai.Domain.Embodiment.Interfaces
{
    /// <summary>
    ///     The emotion detection mode a character requests on connect. Implemented by
    ///     <c>Convai.Modules.Emotion</c>, which registers it only while enabled; with no source
    ///     registered the character requests <see cref="EmotionDetectionMode.Off" />.
    /// </summary>
    internal interface IEmotionDetectionModeSource
    {
        /// <summary>The emotion detection mode authored on this component.</summary>
        EmotionDetectionMode EmotionDetectionMode { get; }
    }
}
