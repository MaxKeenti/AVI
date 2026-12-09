using System;
using System.Threading.Tasks;

namespace Convai.Runtime.Networking.Transport
{
    /// <summary>
    ///     Optional capability of an <see cref="ITransportProvider" /> whose transports hold a microphone
    ///     session of their own (the WebGL transport), so a room can keep a text-only session from reaching the
    ///     platform microphone through them.
    /// </summary>
    internal interface IMicrophoneAccessGate
    {
        /// <summary>
        ///     Asked on the main thread before a transport opens or reopens the microphone. Null, the default,
        ///     allows it. The room that sets it clears it again when it is destroyed.
        /// </summary>
        public Func<bool> MicrophoneAllowedProvider { get; set; }

        /// <summary>
        ///     Closes a microphone the provider's current transport opened itself. Completes at once when there
        ///     is none. Called when the room's session becomes text-only, after the room has stopped listening.
        /// </summary>
        /// <remarks>
        ///     In a browser the room's microphone and the transport's are one publication, and stopping to
        ///     listen only mutes it. There this call is what ends the capture, for either of them.
        /// </remarks>
        public Task CloseTransportMicrophoneAsync();
    }
}
