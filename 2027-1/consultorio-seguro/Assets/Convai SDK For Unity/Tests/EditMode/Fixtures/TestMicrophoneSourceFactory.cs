using System;
using System.Collections.Generic;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Room;
using UnityEngine;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>
    ///     Configurable <see cref="IMicrophoneSourceFactory" /> that records what the code under test asked for.
    ///     Without <see cref="CreateSource" />, opening a microphone fails the test.
    /// </summary>
    public class TestMicrophoneSourceFactory<TSource> : IMicrophoneSourceFactory, IMicrophoneCaptureDrainFactory
        where TSource : class, IMicrophoneSource
    {
        private readonly Func<string, TSource> _createSource;

        public TestMicrophoneSourceFactory(Func<string, TSource> createSource = null) => _createSource = createSource;

        public string[] Devices { get; set; } = { "Test microphone" };
        public bool SupportsCaptureDrain { get; set; }
        public List<TSource> Sources { get; } = new();
        public List<string> RequestedDevices { get; } = new();
        public int DeviceQueries { get; private set; }

        public string[] GetAvailableDevices()
        {
            DeviceQueries++;
            return Devices;
        }

        public IMicrophoneSource Create(string deviceName, int deviceIndex = 0, GameObject hostObject = null)
        {
            RequestedDevices.Add(deviceName);
            if (_createSource == null)
                throw new NotSupportedException("This test never opens the microphone.");

            TSource source = _createSource(deviceName);
            if (source != null) Sources.Add(source);
            return source;
        }
    }
}
