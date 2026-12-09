using System;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Transport;
using UnityEngine.Scripting;

namespace Convai.Transport.Native
{
    /// <summary>
    ///     Native platform transport provider for desktop and mobile platforms.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Singleton</b>: Access via <see cref="Instance" />.
    ///     </para>
    ///     <para>
    ///         <b>Platform Support</b>: Windows, macOS, Linux, iOS, Android.
    ///         Uses LiveKit native SDK for real-time communication.
    ///     </para>
    ///     <para>
    ///         <b>IL2CPP Safety</b>: Uses [Preserve] attribute to prevent stripping.
    ///     </para>
    /// </remarks>
    [Preserve]
    public sealed class NativeTransportProvider : ITransportProvider, IDisposable
    {
        private readonly object _lock = new();
        private LiveKitRoomBackend _backend;
        private NativeRealtimeTransport _transport;

        private NativeTransportProvider()
        {
        }

        /// <summary>
        ///     Gets the singleton instance of the native transport provider.
        /// </summary>
        public static NativeTransportProvider Instance { get; } = new();

        /// <summary>
        ///     Releases the current transport resources while keeping the singleton reusable.
        /// </summary>
        public void Dispose()
        {
            lock (_lock)
                DisposeTransport();
        }

        /// <inheritdoc />
        public TransportCapabilities Capabilities => TransportCapabilities.Native();

        /// <inheritdoc />
        public IRealtimeTransport CreateTransport()
        {
            lock (_lock)
            {
                // Dispose any existing transport
                DisposeTransport();

                // Create new transport
                _backend = new LiveKitRoomBackend(ConvaiLogger.Instance);
                _transport = new NativeRealtimeTransport(_backend, ConvaiLogger.Instance);

                return _transport;
            }
        }

        /// <inheritdoc />
        public IMicrophoneSourceFactory CreateMicrophoneFactory() => new NativeMicrophoneSourceFactory();

        /// <inheritdoc />
        public IAudioStreamFactory CreateAudioStreamFactory() => new NativeAudioStreamFactory();

        /// <inheritdoc />
        public IVideoSourceFactory CreateVideoSourceFactory() => new NativeVideoSourceFactory();

        /// <inheritdoc />
        public IConvaiRoomControllerFactory CreateRoomControllerFactory() =>
            new NativeRoomControllerFactory(() => CreateTransport());

        private void DisposeTransport()
        {
            _transport?.Dispose();
            _transport = null;

            _backend?.Dispose();
            _backend = null;
        }
    }
}
