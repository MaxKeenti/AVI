using System;
using System.Collections;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Transport;
using UnityEngine;
using UnityEngine.Scripting;
using Object = UnityEngine.Object;

namespace Convai.Transport.WebGL
{
    /// <summary>
    ///     WebGL platform transport provider for browser-based builds.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Singleton</b>: Access via <see cref="Instance" />.
    ///     </para>
    ///     <para>
    ///         <b>Platform Support</b>: WebGL builds only.
    ///         Uses LiveKit WebGL SDK for real-time communication.
    ///     </para>
    ///     <para>
    ///         <b>WebGL Constraints</b>:
    ///         <list type="bullet">
    ///             <item>Requires user gesture for audio/microphone</item>
    ///             <item>Audio plays through browser elements (not Unity AudioSource)</item>
    ///             <item>Microphone device selection is browser-controlled</item>
    ///         </list>
    ///     </para>
    ///     <para>
    ///         <b>IL2CPP Safety</b>: Uses [Preserve] attribute to prevent stripping.
    ///     </para>
    /// </remarks>
    [Preserve]
    public sealed class WebGLTransportProvider : ITransportProvider, IMicrophoneAccessGate, IDisposable
    {
        private readonly object _lock = new();
        private MonoBehaviour _coroutineRunner;
        private WebGLRealtimeTransport _transport;

        private WebGLTransportProvider()
        {
        }

        /// <inheritdoc />
        Func<bool> IMicrophoneAccessGate.MicrophoneAllowedProvider { get; set; }

        /// <inheritdoc />
        System.Threading.Tasks.Task IMicrophoneAccessGate.CloseTransportMicrophoneAsync()
        {
            // Not DisableMicrophoneAsync: that mutes, and a muted browser microphone is still being captured.
            lock (_lock)
                return _transport?.CloseMicrophoneForTextOnlySessionAsync() ??
                       System.Threading.Tasks.Task.CompletedTask;
        }

        // What each transport created here asks before it opens the microphone. Read at call time, so a
        // transport created before a room attached its answer still gets it.
        internal bool IsMicrophoneAllowed =>
            ((IMicrophoneAccessGate)this).MicrophoneAllowedProvider?.Invoke() ?? true;

        /// <summary>
        ///     Gets the singleton instance of the WebGL transport provider.
        /// </summary>
        public static WebGLTransportProvider Instance { get; } = new();

        /// <summary>
        ///     Releases the current transport resources while keeping the singleton reusable.
        /// </summary>
        public void Dispose()
        {
            lock (_lock)
                DisposeTransport();
        }

        /// <inheritdoc />
        public TransportCapabilities Capabilities => TransportCapabilities.WebGL();

        /// <inheritdoc />
        public IRealtimeTransport CreateTransport()
        {
            lock (_lock)
            {
                // Dispose any existing transport
                DisposeTransport();

                // Create coroutine runner for WebGL async operations
                _coroutineRunner = GetOrCreateCoroutineRunner();
                _transport = new WebGLRealtimeTransport(_coroutineRunner, () => IsMicrophoneAllowed);

                return _transport;
            }
        }

        /// <inheritdoc />
        public IMicrophoneSourceFactory CreateMicrophoneFactory() => new WebGLMicrophoneSourceFactory();

        /// <inheritdoc />
        public IAudioStreamFactory CreateAudioStreamFactory() => new WebGLAudioStreamFactory();

        /// <inheritdoc />
        public IVideoSourceFactory CreateVideoSourceFactory() => new WebGLVideoSourceFactory();

        /// <inheritdoc />
        public IConvaiRoomControllerFactory CreateRoomControllerFactory() =>
            new WebGLRoomControllerFactory(() => CreateTransport());

        private void DisposeTransport()
        {
            WebGLRealtimeTransport transport = _transport;
            MonoBehaviour runner = _coroutineRunner;
            _transport = null;
            _coroutineRunner = null;
            transport?.Dispose();

            // The browser cannot cancel a permission/capture request. Keep its old observer alive after
            // replacement or disposal so a late success is released without touching the new transport.
            if (runner != null && transport != null && transport.HasPendingMicrophoneOperations)
                runner.StartCoroutine(DestroyCoroutineRunnerWhenIdle(runner, transport));
            else
                DestroyCoroutineRunner(runner);
        }

        private MonoBehaviour GetOrCreateCoroutineRunner()
        {
            if (_coroutineRunner != null && _coroutineRunner) return _coroutineRunner;

            var holder = new GameObject("[Convai] WebGL Transport Coroutine Runner");
            holder.hideFlags = HideFlags.HideAndDontSave;
            Object.DontDestroyOnLoad(holder);

            return holder.AddComponent<WebGLCoroutineRunner>();
        }

        private static IEnumerator DestroyCoroutineRunnerWhenIdle(MonoBehaviour runner, WebGLRealtimeTransport transport)
        {
            while (transport.HasPendingMicrophoneOperations) yield return null;
            DestroyCoroutineRunner(runner);
        }

        private static void DestroyCoroutineRunner(MonoBehaviour runner)
        {
            if (runner == null || runner.gameObject == null) return;
            if (UnityEngine.Application.isPlaying)
                Object.Destroy(runner.gameObject);
            else
                Object.DestroyImmediate(runner.gameObject);
        }

        /// <summary>
        ///     Internal coroutine runner component for WebGL async operations.
        /// </summary>
        private sealed class WebGLCoroutineRunner : MonoBehaviour
        {
        }
    }
}
