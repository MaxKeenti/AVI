using System;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using UnityEngine;

namespace Convai.Transport.Native
{
    /// <summary>
    ///     Creates <see cref="NativeAudioClipMicrophoneSource" /> instances backed by a prerecorded clip.
    /// </summary>
    internal sealed class NativeAudioClipMicrophoneSourceFactory : IMicrophoneSourceFactory
    {
        private readonly AudioClip _clip;
        private readonly string _deviceName;

        public NativeAudioClipMicrophoneSourceFactory(AudioClip clip, string deviceName = null)
        {
            _clip = clip ?? throw new ArgumentNullException(nameof(clip));
            _deviceName = string.IsNullOrWhiteSpace(deviceName) ? clip.name : deviceName.Trim();
        }

        internal int CreatedSourceCount { get; private set; }

        public IMicrophoneSource Create(string deviceName, int deviceIndex = 0, GameObject hostObject = null)
        {
            CreatedSourceCount++;
            return new NativeAudioClipMicrophoneSource(_clip, hostObject, _deviceName);
        }

        public string[] GetAvailableDevices() => new[] { _deviceName };
    }
}
