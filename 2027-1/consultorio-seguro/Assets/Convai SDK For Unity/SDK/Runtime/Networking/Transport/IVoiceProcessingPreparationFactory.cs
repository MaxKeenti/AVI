using System;

namespace Convai.Runtime.Networking.Transport
{
    /// <summary>
    ///     Optional capability of an <see cref="IMicrophoneSourceFactory" /> whose platform voice processing takes time
    ///     to enter, so a room can start it while it connects instead of when the microphone is published.
    /// </summary>
    internal interface IVoiceProcessingPreparationFactory
    {
        /// <summary>
        ///     Starts entering the platform voice-processing session and holds it until the returned lease is disposed.
        ///     A microphone that starts capturing meanwhile takes over the session without switching it again.
        ///     Returns null where there is nothing to prepare. Call on the main thread.
        /// </summary>
        public IDisposable BeginVoiceProcessingPreparation();
    }
}
