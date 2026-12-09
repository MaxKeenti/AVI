namespace Convai.Domain.Abstractions
{
    /// <summary>
    ///     What stands between the app and the player's microphone right now: the answer a microphone button or a
    ///     setup screen needs to choose what to show. Read it with
    ///     <see cref="IConvaiPermissionService.GetMicrophoneAccess" />.
    /// </summary>
    public enum MicrophoneAccess
    {
        /// <summary>
        ///     Not known yet, or this platform cannot say. A browser answers a moment after it is first asked, and
        ///     some browsers cannot be asked about the microphone at all. A request settles it.
        /// </summary>
        Unknown = 0,

        /// <summary>
        ///     The player has not decided: a browser says so itself, and on Android and iOS the permission is not
        ///     granted and this service has not asked for it before. A request normally shows the platform's
        ///     prompt; it may not where the player refused before this service kept count, or where a browser
        ///     refuses without asking.
        /// </summary>
        NotRequested = 1,

        /// <summary>The app may use the microphone.</summary>
        Granted = 2,

        /// <summary>
        ///     The last request did not end in a grant, or the platform reports a refusal. A request may still
        ///     show the platform's prompt (Android asks a second time, and again after a one-time grant has
        ///     expired; a browser that cannot be asked about the microphone asks every time), so request once
        ///     more before sending the player to the system's or the browser's settings. A page that may not
        ///     capture at all also reads as this, and no setting changes that.
        /// </summary>
        Denied = 3,

        /// <summary>No microphone is connected.</summary>
        NoMicrophone = 4,

        /// <summary>
        ///     The microphone could not be opened, for a reason that is neither a refusal nor a missing
        ///     microphone: often another application holds it. Browsers only, and found only by a request; see
        ///     <see cref="IConvaiPermissionService.GetMicrophoneAccess" /> for how long it is reported.
        /// </summary>
        Unavailable = 5
    }
}
