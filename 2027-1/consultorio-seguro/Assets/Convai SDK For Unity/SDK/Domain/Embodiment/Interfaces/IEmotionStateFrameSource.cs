using Convai.Domain.Embodiment.Readings;

namespace Convai.Domain.Embodiment.Interfaces
{
    /// <summary>
    ///     Authoritative view of the character's current emotion state. Implemented by
    ///     <c>Convai.Modules.Emotion</c>; consumers read <see cref="EmotionStateFrame.Neutral" />
    ///     when no source is registered.
    /// </summary>
    /// <remarks>
    ///     The source is the single point of truth for emotion scores; other modules MUST NOT
    ///     re-derive emotion from <c>IEventHub</c> because that bypasses smoothing,
    ///     micro-expressions, and taxonomy resolution.
    /// </remarks>
    internal interface IEmotionStateFrameSource
    {
        /// <summary>Latest composed emotion frame sampled at the start of the current frame.</summary>
        EmotionStateFrame CurrentFrame { get; }
    }
}
