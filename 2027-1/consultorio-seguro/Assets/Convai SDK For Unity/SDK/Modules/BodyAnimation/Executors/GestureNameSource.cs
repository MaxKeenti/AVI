namespace Convai.Modules.BodyAnimation.Executors
{
    /// <summary>
    ///     Where <see cref="ConvaiPlayGestureActionExecutor" /> took a gesture name from. Messages
    ///     about a gesture that does not exist name the source, because the fix depends on it.
    /// </summary>
    internal enum GestureNameSource
    {
        /// <summary>No gesture name could be worked out.</summary>
        None = 0,

        /// <summary>The action's <c>gesture</c> parameter, as sent or as authored choices.</summary>
        Parameter = 1,

        /// <summary>The behavior's Default Gesture, used because the action has no <c>gesture</c> parameter.</summary>
        DefaultGesture = 2,

        /// <summary>
        ///     The action's own name, used because the action has no <c>gesture</c> parameter and the
        ///     behavior has no Default Gesture.
        /// </summary>
        ActionName = 3
    }
}
