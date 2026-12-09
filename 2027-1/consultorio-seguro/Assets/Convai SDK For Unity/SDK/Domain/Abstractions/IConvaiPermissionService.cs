using System;

namespace Convai.Domain.Abstractions
{
    /// <summary>
    ///     Platform-agnostic permission service for audio and related capabilities.
    /// </summary>
    /// <remarks>
    ///     This interface lives in Convai.Domain so Convai.Runtime and Convai.Modules.* can share it
    ///     without depending on each other.
    /// </remarks>
    public interface IConvaiPermissionService
    {
        /// <summary>
        ///     What stands between the app and the player's microphone: not known, not asked yet, granted,
        ///     refused, no microphone, or one that could not be opened. Use it to choose what a microphone
        ///     button or a setup screen shows; it never prompts and never opens the microphone.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Android, iOS and macOS only say whether the permission is granted. The service tells "not asked
        ///         yet" from "refused" by noting in <c>PlayerPrefs</c>
        ///         (<c>convai.microphone_permission_requested</c>) that it asked, so a permission the app
        ///         requested some other way reads as <see cref="MicrophoneAccess.NotRequested" /> until it is
        ///         requested here once, and a note that outlives the system's decision (a reinstall that
        ///         restores the app's data) reads as <see cref="MicrophoneAccess.Denied" /> where the system
        ///         would prompt again.
        ///     </para>
        ///     <para>
        ///         Windows and Linux players do not read the operating system's microphone privacy setting. They report
        ///         <see cref="MicrophoneAccess.Granted" /> or <see cref="MicrophoneAccess.NoMicrophone" />
        ///         also where the system keeps the microphone from the application.
        ///     </para>
        ///     <para>
        ///         A browser reports the page's permission a moment after it is first asked, and not at all
        ///         where it cannot be asked about the microphone: until then, or until a request, the answer is
        ///         <see cref="MicrophoneAccess.Unknown" />. A page that may not capture at all (one outside a
        ///         secure context, or a web view without media capture) reads
        ///         <see cref="MicrophoneAccess.Denied" />. A browser cannot say whether a
        ///         microphone is connected before a request, so <see cref="MicrophoneAccess.NoMicrophone" />
        ///         and <see cref="MicrophoneAccess.Unavailable" /> appear there only once a request has found
        ///         it so, and are then reported until a request succeeds, a request is refused, or the player
        ///         changes the page's permission.
        ///     </para>
        ///     <para>
        ///         The read is not free. An Android, iOS or macOS player asks the system for the permission, and
        ///         those and a desktop player list the microphones once it is granted, which allocates; iOS
        ///         can list none for a moment after the app resumes, which reads as
        ///         <see cref="MicrophoneAccess.NoMicrophone" />.
        ///         Read it when a screen opens or at a UI's pace, not every frame.
        ///     </para>
        /// </remarks>
        public MicrophoneAccess GetMicrophoneAccess();

        /// <summary>
        ///     Requests the microphone from the player and reports the access that results. Shows the
        ///     platform's prompt where the platform still offers one: normally while the access is
        ///     <see cref="MicrophoneAccess.NotRequested" />, and often while it is
        ///     <see cref="MicrophoneAccess.Unknown" /> or <see cref="MicrophoneAccess.Denied" /> too.
        /// </summary>
        /// <param name="callback">
        ///     Invoked once, on the main thread, with the access after the request. On Windows and Linux, and
        ///     on a page that may not capture, that is before this call returns; elsewhere it may be
        ///     later, when the platform has answered.
        /// </param>
        /// <remarks>
        ///     In a browser the request opens the microphone for an instant and closes it again, which is how
        ///     a missing microphone, or one that cannot be opened, is found. A player who closes the browser's
        ///     prompt without choosing leaves the access <see cref="MicrophoneAccess.NotRequested" /> where the
        ///     browser reports the page's permission, and <see cref="MicrophoneAccess.Denied" /> where it does
        ///     not. An Android, iOS or macOS player lists the microphones for its answer the moment the system's
        ///     prompt closes, when iOS may still list none: read <see cref="GetMicrophoneAccess" /> again
        ///     before telling the player that no microphone is connected.
        /// </remarks>
        public void RequestMicrophoneAccess(Action<MicrophoneAccess> callback);
    }
}
