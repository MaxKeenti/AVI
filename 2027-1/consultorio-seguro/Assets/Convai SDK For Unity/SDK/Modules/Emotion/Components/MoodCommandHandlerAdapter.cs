using UnityEngine;

namespace Convai.Modules.Emotion.Components
{
    /// <summary>
    ///     Empty placeholder that keeps this script guid resolvable while GroupConversationSample.unity
    ///     and LipSync Sample.unity still serialize the component. Delete it with its .meta once
    ///     those two scenes no longer reference it.
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class MoodCommandHandlerAdapter : MonoBehaviour
    {
    }
}
