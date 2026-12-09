using System;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Room;
using UnityEngine;

namespace Convai.Transport.Native
{
    /// <summary>
    ///     Native (LiveKit) implementation of <see cref="IMicrophoneSourceFactory" />.
    ///     Creates microphone sources that wrap LiveKit's MicrophoneSource.
    /// </summary>
    internal sealed class NativeMicrophoneSourceFactory : IMicrophoneSourceFactory, IMicrophoneCaptureDrainFactory,
        IVoiceProcessingPreparationFactory
    {
        public bool SupportsCaptureDrain => IsDirectCaptureFormat(AudioSettings.outputSampleRate);

        internal static bool IsDirectCaptureFormat(int sampleRate) => sampleRate >= 100 && sampleRate % 100 == 0;
        /// <inheritdoc />
        public IMicrophoneSource Create(string deviceName, int deviceIndex = 0, GameObject hostObject = null) =>
            new NativeMicrophoneSource(deviceName, deviceIndex, hostObject);

        /// <inheritdoc />
        public string[] GetAvailableDevices() => Microphone.devices;

        /// <inheritdoc />
        public IDisposable BeginVoiceProcessingPreparation() => NativeVoiceProcessingSession.BeginPreparation();
    }
}
