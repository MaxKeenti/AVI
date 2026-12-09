using Convai.Modules.BodyAnimation.Executors;

namespace Convai.Modules.BodyAnimation.Editor
{
    /// <summary>
    ///     A Convai Action handled by <see cref="ConvaiPlayGestureActionExecutor" /> that asks for a
    ///     gesture the character's Animation Set does not have, so performing it plays nothing.
    /// </summary>
    internal readonly struct BodyAnimationGestureActionIssue
    {
        internal BodyAnimationGestureActionIssue(string actionName, string gesture, GestureNameSource source)
        {
            ActionName = actionName ?? string.Empty;
            Gesture = gesture ?? string.Empty;
            Source = source;
        }

        /// <summary>The action as authored on the character's Convai Actions component.</summary>
        internal string ActionName { get; }

        /// <summary>The gesture name the action would ask the Animation Set for.</summary>
        internal string Gesture { get; }

        /// <summary>Where <see cref="Gesture" /> comes from, which decides the fix.</summary>
        internal GestureNameSource Source { get; }
    }
}
