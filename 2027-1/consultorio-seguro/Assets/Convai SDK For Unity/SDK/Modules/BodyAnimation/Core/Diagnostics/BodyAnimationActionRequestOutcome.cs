namespace Convai.Modules.BodyAnimation.Core.Diagnostics
{
    /// <summary>
    ///     What became of a by-name action request made through
    ///     <c>ConvaiBodyAnimationController.PlayAction</c> or <c>PlayActionAt</c>.
    /// </summary>
    internal enum BodyAnimationActionRequestOutcome
    {
        /// <summary>No action has been requested by name since the runtime was built.</summary>
        None = 0,

        /// <summary>
        ///     The name resolved to an action and the action layer took it: it is playing, or it is
        ///     queued behind the fade-out a mask change needs.
        /// </summary>
        Accepted = 1,

        /// <summary>
        ///     Requested before the animation graph was built. The request sits in the single
        ///     deferred slot and is replayed when the graph is built.
        /// </summary>
        Deferred = 2,

        /// <summary>The character has no Animation Set, so no name can resolve.</summary>
        NoAnimationSet = 3,

        /// <summary>The Animation Set has no action whose name or alias matches.</summary>
        NotInAnimationSet = 4,

        /// <summary>The action was found, but a non-interruptible action is still playing.</summary>
        BlockedByActiveAction = 5,

        /// <summary><c>PlayActionAt</c> was given no anchor to walk to.</summary>
        MissingAnchor = 6,

        /// <summary><c>PlayActionAt</c> was called on a character without a locomotion controller.</summary>
        NoLocomotion = 7,

        /// <summary>
        ///     <c>PlayActionAt</c> resolved the action and the character is walking to the anchor.
        ///     The action layer decides on arrival, which records the request again as
        ///     <see cref="Accepted" /> or <see cref="BlockedByActiveAction" />.
        /// </summary>
        Approaching = 8,

        /// <summary>
        ///     A <see cref="Deferred" /> request was dropped because the graph was not built within
        ///     the deferred timeout.
        /// </summary>
        Expired = 9,

        /// <summary>The approach was cancelled before the action could play.</summary>
        ApproachCanceled = 10
    }
}
