using System;
using Convai.Domain.Abstractions;

namespace Convai.Runtime.Permissions
{
    /// <summary>
    ///     How the platform's facts about the microphone become a <see cref="MicrophoneAccess" />, apart from the
    ///     platform calls that gather them, so that the decision is tested without a device.
    /// </summary>
    internal static class MicrophoneAccessRules
    {
        // What the WebGL bridge reports (ConvaiWebGLMicrophonePermission_State and _Access, and the request's
        // answer): the values of MicrophoneAccess. The permission alone is one of the first four.
        internal const int BrowserUnknown = 0;
        internal const int BrowserNotRequested = 1;
        internal const int BrowserGranted = 2;
        internal const int BrowserDenied = 3;
        internal const int BrowserNoMicrophone = 4;
        internal const int BrowserUnavailable = 5;

        /// <summary>
        ///     The access on a platform with a system permission (Android, iOS) or with none that is read
        ///     (desktop). The system only says whether the permission is granted, so "not asked yet" and
        ///     "refused" are told apart by whether this app has asked before.
        /// </summary>
        /// <param name="granted">The system reports the permission as granted, or the platform's is not read.</param>
        /// <param name="requestedBefore">The app has asked for the permission before.</param>
        /// <param name="hasMicrophone">
        ///     Whether a microphone is connected. Asked only when the permission is granted: listing the
        ///     microphones costs an allocation, and a phone lists none until then.
        /// </param>
        public static MicrophoneAccess Resolve(bool granted, bool requestedBefore, Func<bool> hasMicrophone)
        {
            if (!granted) return requestedBefore ? MicrophoneAccess.Denied : MicrophoneAccess.NotRequested;
            return hasMicrophone() ? MicrophoneAccess.Granted : MicrophoneAccess.NoMicrophone;
        }

        /// <summary>
        ///     Whether the permission no longer stands in the way of opening the microphone. A missing or busy
        ///     microphone is left for the capture itself to report; every other answer calls for a request.
        /// </summary>
        public static bool AllowsCapture(MicrophoneAccess access) =>
            access is MicrophoneAccess.Granted or MicrophoneAccess.NoMicrophone or MicrophoneAccess.Unavailable;

        /// <summary>The access a browser reports. A code this SDK does not know reads as not known.</summary>
        public static MicrophoneAccess FromBrowser(int state) => state switch
        {
            BrowserNotRequested => MicrophoneAccess.NotRequested,
            BrowserGranted => MicrophoneAccess.Granted,
            BrowserDenied => MicrophoneAccess.Denied,
            BrowserNoMicrophone => MicrophoneAccess.NoMicrophone,
            BrowserUnavailable => MicrophoneAccess.Unavailable,
            _ => MicrophoneAccess.Unknown
        };
    }
}
