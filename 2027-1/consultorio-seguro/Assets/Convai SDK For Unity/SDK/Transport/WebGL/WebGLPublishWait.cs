using System;
using System.Collections;
using System.Threading;

namespace Convai.Transport.WebGL
{
    /// <summary>
    ///     Waits for the browser to settle a <c>publishTrack</c> call that its caller may cancel.
    /// </summary>
    /// <remarks>
    ///     The browser cannot be told to stop publishing. A cancelled caller is answered at once, and the wait goes
    ///     on: if the browser then publishes the track, nothing on the C# side owns it, so it is unpublished here.
    ///     Without that it stays in the room, next to the track of the next publication.
    /// </remarks>
    internal static class WebGLPublishWait
    {
        /// <summary>Returns the wait as a routine for the player loop: one poll each frame.</summary>
        /// <param name="outcome">
        ///     Polls the publication: null while the browser is publishing, true once it published, false if it
        ///     refused.
        /// </param>
        /// <param name="ct">The caller's cancellation.</param>
        /// <param name="onSettled">
        ///     Called once with whether the browser published, unless the caller was cancelled first: the caller
        ///     owns the track from here.
        /// </param>
        /// <param name="onCancelled">
        ///     Called once, on the first poll that finds the caller cancelled and the browser still publishing.
        ///     A publication that settles on that same poll is the caller's, as it was before.
        /// </param>
        /// <param name="retireLatePublication">
        ///     Unpublishes the track the browser published after <paramref name="onCancelled" /> was called.
        /// </param>
        internal static IEnumerator Run(
            Func<bool?> outcome,
            CancellationToken ct,
            Action<bool> onSettled,
            Action onCancelled,
            Action retireLatePublication)
        {
            if (outcome == null) throw new ArgumentNullException(nameof(outcome));
            if (onSettled == null) throw new ArgumentNullException(nameof(onSettled));
            if (onCancelled == null) throw new ArgumentNullException(nameof(onCancelled));
            if (retireLatePublication == null) throw new ArgumentNullException(nameof(retireLatePublication));

            return Wait(outcome, ct, onSettled, onCancelled, retireLatePublication);
        }

        private static IEnumerator Wait(
            Func<bool?> outcome,
            CancellationToken ct,
            Action<bool> onSettled,
            Action onCancelled,
            Action retireLatePublication)
        {
            bool cancelled = false;
            bool? published;
            while ((published = outcome()) == null)
            {
                if (!cancelled && ct.IsCancellationRequested)
                {
                    cancelled = true;
                    onCancelled();
                }

                yield return null;
            }

            if (!cancelled) onSettled(published == true);
            else if (published == true) retireLatePublication();
        }
    }
}
