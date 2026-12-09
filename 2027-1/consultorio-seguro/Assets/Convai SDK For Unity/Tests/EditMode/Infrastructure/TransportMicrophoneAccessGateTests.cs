using System;
using System.Linq;
using System.Threading.Tasks;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Transport;
using Convai.Tests.EditMode.Fixtures;
using Convai.Transport.WebGL;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     The WebGL transport can open the microphone by itself through
    ///     <see cref="WebGLRealtimeTransport.EnableMicrophoneAsync" />, which in a browser is a permission
    ///     prompt. It asks first, and a text-only session opens nothing.
    /// </summary>
    [TestFixture]
    public sealed class TransportMicrophoneAccessGateTests
    {
        private const string RefusalText = "text-only";

        private GameObject _runnerObject;
        private MonoBehaviour _runner;
        private TestLogSink _log;

        [SetUp]
        public void SetUp()
        {
            _runnerObject = new GameObject("TransportMicrophoneAccessGateTests runner")
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            _runner = _runnerObject.AddComponent<WebGLHttpCoroutineRunner>();
            _log = new TestLogSink();
            ConvaiLogger.RegisterSink(_log);
        }

        [TearDown]
        public void TearDown()
        {
            ConvaiLogger.UnregisterSink(_log);
            if (_runnerObject != null)
                Object.DestroyImmediate(_runnerObject);
        }

        [Test]
        public void WebGLTransport_InATextOnlySession_RefusesToEnableTheMicrophone()
        {
            int asked = 0;
            using var transport = new WebGLRealtimeTransport(_runner, () =>
            {
                asked++;
                return false;
            });

            Task<bool> enabled = transport.EnableMicrophoneAsync();

            Assert.That(asked, Is.EqualTo(1), "The transport asks before it reaches the browser.");
            Assert.That(enabled.IsCompleted, Is.True, "A refusal is immediate.");
            Assert.That(enabled.Result, Is.False);
            Assert.That(transport.IsMicrophoneEnabled, Is.False);
            Assert.That(Warnings(), Has.Exactly(1).Contains(RefusalText),
                "The refusal says why, and nothing after it ran.");
            Assert.That(Warnings(), Has.Length.EqualTo(1));
        }

        [Test]
        public void WebGLTransport_WhenTheMicrophoneIsAllowed_GoesOnToTheRoom()
        {
            // Control for the test above: allowed, the request passes the gate and is stopped only by
            // there being no room, which is a different answer.
            int asked = 0;
            using var transport = new WebGLRealtimeTransport(_runner, () =>
            {
                asked++;
                return true;
            });

            transport.EnableMicrophoneAsync();

            Assert.That(asked, Is.EqualTo(1));
            Assert.That(Warnings(), Has.None.Contains(RefusalText));
            Assert.That(Warnings(), Has.Exactly(1).Contains("Room not connected"));
        }

        [Test]
        public void WebGLTransport_WithNobodyToAsk_IsNotGated()
        {
            // Transports made outside a room behave as they always have.
            using var transport = new WebGLRealtimeTransport(_runner);

            transport.EnableMicrophoneAsync();

            Assert.That(Warnings(), Has.None.Contains(RefusalText));
            Assert.That(Warnings(), Has.Exactly(1).Contains("Room not connected"));
        }

        [Test]
        public void WebGLTransport_InATextOnlySession_DoesNotReopenTheMicrophoneByUnmuting()
        {
            // On WebGL unmuting enables the browser microphone again, which is a new permission request.
            int asked = 0;
            using var transport = new WebGLRealtimeTransport(_runner, () =>
            {
                asked++;
                return false;
            });
            // As after a microphone that was enabled before the session became text-only.
            typeof(WebGLRealtimeTransport)
                .GetProperty(nameof(WebGLRealtimeTransport.IsMicrophoneEnabled))!
                .GetSetMethod(true)
                .Invoke(transport, new object[] { true });

            transport.SetMicrophoneMuted(true);
            Assert.That(asked, Is.Zero, "Muting closes the microphone and is never refused.");
            Assert.That(Warnings(), Is.Empty);

            transport.SetMicrophoneMuted(false);
            Assert.That(asked, Is.EqualTo(1));
            Assert.That(Warnings(), Has.Exactly(1).Contains(RefusalText));
        }

        [Test]
        public void WebGLTransport_InATextOnlySession_SaysTheMicrophoneCannotBeEnabled()
        {
            // CanEnableMicrophone promises that enabling is likely to succeed; in a text-only session it cannot.
            bool allowed = true;
            using var webgl = new WebGLRealtimeTransport(_runner, () => allowed);
            SetState(webgl, TransportState.Connected);
            try
            {
                Assert.That(webgl.CanEnableMicrophone(), Is.True);

                allowed = false;

                Assert.That(webgl.CanEnableMicrophone(), Is.False);
            }
            finally
            {
                SetState(webgl, TransportState.Disconnected);
            }
        }

        private static void SetState(IRealtimeTransport transport, TransportState state) =>
            transport.GetType().GetProperty(nameof(IRealtimeTransport.State))!
                .GetSetMethod(true)
                .Invoke(transport, new object[] { state });

        [Test]
        public void WebGLProvider_AnswersItsTransportsWithTheRoomsAnswer()
        {
            WebGLTransportProvider provider = WebGLTransportProvider.Instance;
            AssertProviderRelaysTheRoomsAnswer(provider, () => provider.IsMicrophoneAllowed);
        }

        // A provider can only create a transport in Play Mode, so what it hands each one is read directly.
        private static void AssertProviderRelaysTheRoomsAnswer(ITransportProvider provider, Func<bool> transportsAnswer)
        {
            var gate = provider as IMicrophoneAccessGate;
            Assert.That(gate, Is.Not.Null, "The provider lets a room answer for its transports.");
            Func<bool> previous = gate.MicrophoneAllowedProvider;
            try
            {
                gate.MicrophoneAllowedProvider = null;
                Assert.That(transportsAnswer(), Is.True, "With no room attached the microphone is allowed.");

                bool allowed = false;
                gate.MicrophoneAllowedProvider = () => allowed;
                Assert.That(transportsAnswer(), Is.False);

                allowed = true;
                Assert.That(transportsAnswer(), Is.True, "The answer is read each time, not copied once.");
            }
            finally
            {
                gate.MicrophoneAllowedProvider = previous;
            }
        }

        private string[] Warnings() =>
            _log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message).ToArray();
    }
}
