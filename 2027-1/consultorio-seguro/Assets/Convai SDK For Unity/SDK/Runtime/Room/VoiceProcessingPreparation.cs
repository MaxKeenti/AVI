using System;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Transport;

namespace Convai.Runtime.Room
{
    /// <summary>
    ///     Enters the platform voice-processing session while a room connects, for sessions that will open an
    ///     echo-cancelled microphone on their own once connected.
    /// </summary>
    /// <remarks>
    ///     On Android, entering communication mode takes the audio service ~650 ms (Xiaomi Redmi Note 12, Android 15),
    ///     and the microphone cannot open until it has. Started when the connection's turn-taking options are known,
    ///     that switch overlaps room creation and the transport handshake instead of delaying the microphone after the
    ///     character is ready. The mode is device-wide state, so the lease is held no longer than the connection
    ///     needs it: until the automatic microphone start finishes, gives up, or the connection ends.
    /// </remarks>
    internal sealed class VoiceProcessingPreparation : IDisposable
    {
        private readonly Func<IMicrophoneSourceFactory> _microphoneSourceFactoryProvider;
        private IDisposable _lease;

        public VoiceProcessingPreparation(Func<IMicrophoneSourceFactory> microphoneSourceFactoryProvider)
        {
            _microphoneSourceFactoryProvider = microphoneSourceFactoryProvider ??
                                               throw new ArgumentNullException(nameof(microphoneSourceFactoryProvider));
        }

        public bool IsHeld => _lease != null;

        /// <summary>
        ///     Identifies the current lease. Work that outlives its connection releases through
        ///     <see cref="Release(int)" /> so it can never release the lease of a later connection.
        /// </summary>
        public int Generation { get; private set; }

        /// <summary>
        ///     Releases any lease from an earlier connection, then takes a new one when <paramref name="options" />
        ///     open an echo-cancelled microphone automatically after connecting. A session that opens the microphone
        ///     only on a push-to-talk press gets none: holding communication mode through an idle session would keep
        ///     the device's call audio routing for nothing. A text-only session, which may not open the microphone
        ///     at all, gets none for the same reason.
        /// </summary>
        public void Begin(ResolvedTurnTakingOptions options)
        {
            Release();
            Generation++;
            if (options == null ||
                !options.ShouldAutoStartMicrophoneAfterConnect ||
                !options.EnableAcousticEchoCancellation)
                return;

            if (_microphoneSourceFactoryProvider() is not IVoiceProcessingPreparationFactory factory)
                return;

            try
            {
                _lease = factory.BeginVoiceProcessingPreparation();
            }
            catch (Exception exception)
            {
                // The microphone still enters the session itself when it is published, only later.
                ConvaiLogger.Warning(
                    $"Voice processing could not be prepared while connecting ({exception.GetType().Name}): " +
                    exception.Message,
                    LogCategory.Audio);
            }
        }

        /// <summary>Gives the lease back if it is still the one <paramref name="generation" /> named.</summary>
        public void Release(int generation)
        {
            if (generation == Generation)
                Release();
        }

        /// <summary>Gives the lease back. Idempotent.</summary>
        public void Release()
        {
            IDisposable lease = _lease;
            _lease = null;
            if (lease == null)
                return;

            try
            {
                lease.Dispose();
            }
            catch (Exception exception)
            {
                ConvaiLogger.Warning(
                    $"Voice-processing preparation could not be released ({exception.GetType().Name}): " +
                    exception.Message,
                    LogCategory.Audio);
            }
        }

        public void Dispose() => Release();
    }
}
