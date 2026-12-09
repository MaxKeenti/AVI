using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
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
    ///     A muted browser microphone is still being captured. When a session becomes text-only the WebGL
    ///     transport releases the microphone instead, and says it is closed only once the browser let it go.
    /// </summary>
    /// <remarks>
    ///     What the two browser calls do to the capture track is tested against the bundled LiveKit client in
    ///     <c>WebGLMicrophoneReleaseLibraryTests</c>; here the browser is a fake that records which was made.
    /// </remarks>
    [TestFixture]
    public sealed class WebGLTransportMicrophoneReleaseTests
    {
        private const string Enable = "enable";
        private const string Mute = "mute";
        private const string Release = "release";

        private GameObject _runnerObject;
        private FakeMicrophone _microphone;
        private List<IEnumerator> _routines;
        private WebGLRealtimeTransport _transport;
        private TestLogSink _log;
        private bool _allowed;
        private bool _newestRoutineFirst;

        [SetUp]
        public void SetUp()
        {
            _runnerObject = new GameObject("WebGLTransportMicrophoneReleaseTests runner")
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            _microphone = new FakeMicrophone();
            _routines = new List<IEnumerator>();
            _allowed = true;
            _newestRoutineFirst = false;
            _transport = new WebGLRealtimeTransport(
                _runnerObject.AddComponent<WebGLHttpCoroutineRunner>(),
                () => _allowed,
                _microphone,
                routine =>
                {
                    _routines.Add(routine);
                    Step(routine);
                });
            Set(nameof(WebGLRealtimeTransport.State), TransportState.Connected);
            _log = new TestLogSink();
            ConvaiLogger.RegisterSink(_log);
        }

        [TearDown]
        public void TearDown()
        {
            ConvaiLogger.UnregisterSink(_log);
            Set(nameof(WebGLRealtimeTransport.State), TransportState.Disconnected);
            _transport.Dispose();
            if (_runnerObject != null)
                Object.DestroyImmediate(_runnerObject);
        }

        [Test]
        public void ASessionThatBecomesTextOnly_ReleasesTheMicrophone_AlsoOneTheRoomOpened()
        {
            // The room publishes through the participant, so the transport's own flag is false for it.
            Assert.That(_transport.IsMicrophoneEnabled, Is.False);
            _allowed = false;

            Task closing = _transport.CloseMicrophoneForTextOnlySessionAsync();

            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Release }),
                "Released, not muted: a muted microphone is still being captured.");
            Assert.That(closing.IsCompleted, Is.False, "Not closed before the browser has let it go.");

            _microphone.Complete();
            Pump();

            Assert.That(closing.Status, Is.EqualTo(TaskStatus.RanToCompletion));
        }

        [Test]
        public void ASessionThatBecomesTextOnly_ReportsTheTransportsOwnMicrophoneClosed_AfterTheRelease()
        {
            Set(nameof(WebGLRealtimeTransport.IsMicrophoneEnabled), true);
            Set(nameof(WebGLRealtimeTransport.IsMicrophoneMuted), true);
            var enabledChanges = new List<bool>();
            var muteChanges = new List<bool>();
            _transport.MicrophoneEnabledChanged += enabledChanges.Add;
            _transport.MicrophoneMuteChanged += muteChanges.Add;
            _allowed = false;

            Task closing = _transport.CloseMicrophoneForTextOnlySessionAsync();

            Assert.That(_transport.IsMicrophoneEnabled, Is.True, "Still open while the browser is letting go.");
            Assert.That(enabledChanges, Is.Empty);

            _microphone.Complete();
            Pump();

            Assert.That(closing.Status, Is.EqualTo(TaskStatus.RanToCompletion));
            Assert.That(_transport.IsMicrophoneEnabled, Is.False);
            Assert.That(_transport.IsMicrophoneMuted, Is.False);
            Assert.That(enabledChanges, Is.EqualTo(new[] { false }));
            Assert.That(muteChanges, Is.EqualTo(new[] { false }));
        }

        [Test]
        public void ACloseThatArrivesAfterTheMicrophoneWasAllowedAgain_ReleasesNothing()
        {
            // The close waits for the room to stop listening. A microphone allowed again meanwhile has been
            // reopened for the session, and this publication is that one.
            Set(nameof(WebGLRealtimeTransport.IsMicrophoneEnabled), true);

            Task closing = _transport.CloseMicrophoneForTextOnlySessionAsync();

            Assert.That(_microphone.Calls, Is.Empty);
            Assert.That(closing.Status, Is.EqualTo(TaskStatus.RanToCompletion));
            Assert.That(_transport.IsMicrophoneEnabled, Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void EnablingDuringARelease_WaitsThenOpensANewCapture(bool newestRoutineFirst)
        {
            _newestRoutineFirst = newestRoutineFirst;
            Task<bool> firstEnable = _transport.EnableMicrophoneAsync();
            _microphone.Complete();
            Pump();
            Assert.That(firstEnable.Result, Is.True);

            _allowed = false;
            Task closing = _transport.CloseMicrophoneForTextOnlySessionAsync();
            Assert.That(_microphone.IsCapturing, Is.False, "Release stops capture before its promise completes.");
            _allowed = true;
            Task<bool> enabling = _transport.EnableMicrophoneAsync();
            Pump();

            Assert.That(enabling.IsCompleted, Is.False, "The old enabled flag cannot satisfy a new request.");
            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Enable, Release }));

            _microphone.Complete();
            Pump();
            Assert.That(closing.IsCompleted, Is.True);
            Assert.That(enabling.IsCompleted, Is.False);
            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Enable, Release, Enable }));

            _microphone.Complete();
            Pump();
            Assert.That(enabling.Result, Is.True);
            Assert.That(_microphone.IsCapturing, Is.True);
            Assert.That(_transport.IsMicrophoneEnabled, Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ACanceledEnable_RetainsItsObserverAndReleasesItsLateCapture(bool becomesTextOnly)
        {
            using var cancellation = new CancellationTokenSource();
            Task<bool> enabling = _transport.EnableMicrophoneAsync(ct: cancellation.Token);
            cancellation.Cancel();
            Pump();
            Assert.That(enabling.IsCanceled, Is.True, "The caller need not wait for the browser prompt.");

            if (becomesTextOnly)
            {
                _allowed = false;
                Task closing = _transport.CloseMicrophoneForTextOnlySessionAsync();
                // No publication exists yet, so this first release finishes before the browser grants capture.
                _microphone.CompleteRelease();
                Pump();
                Assert.That(closing.IsCompleted, Is.True);
                Assert.That(_microphone.IsCapturing, Is.False);
            }

            _microphone.Complete();
            Pump();
            Assert.That(_microphone.IsCapturing, Is.False, "A canceled prompt's late capture must be stopped.");
            Assert.That(_microphone.Calls.Count(call => call == Release), Is.EqualTo(becomesTextOnly ? 2 : 1));

            _microphone.Complete();
            Pump();
            Assert.That(_routines, Is.Empty);
            Assert.That(enabling.IsCanceled, Is.True);
            Assert.That(_transport.IsMicrophoneEnabled, Is.False);
        }

        [Test]
        public void AnEnableAfterCancellation_WaitsForTheOldCaptureAndItsCleanup()
        {
            using var cancellation = new CancellationTokenSource();
            Task<bool> canceled = _transport.EnableMicrophoneAsync(ct: cancellation.Token);
            cancellation.Cancel();
            Task<bool> enabling = _transport.EnableMicrophoneAsync();
            Pump();
            Assert.That(canceled.IsCanceled, Is.True);
            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Enable }));

            _microphone.Complete();
            Pump();
            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Enable, Release }));
            Assert.That(enabling.IsCompleted, Is.False);

            _microphone.Complete();
            Pump();
            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Enable, Release, Enable }));
            _microphone.Complete();
            Pump();
            Assert.That(enabling.Result, Is.True);
            Assert.That(_microphone.IsCapturing, Is.True);
            Assert.That(_transport.IsMicrophoneEnabled, Is.True);
        }

        [Test]
        public void AnEnableInvalidatedByTextOnly_RemainsInvalidAfterThePolicyAllowsCaptureAgain()
        {
            Task<bool> oldEnable = _transport.EnableMicrophoneAsync();
            _allowed = false;
            _transport.CloseMicrophoneForTextOnlySessionAsync();
            _allowed = true;
            Task<bool> newEnable = _transport.EnableMicrophoneAsync();

            _microphone.Complete();
            Pump();
            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Enable, Release, Release }));
            Assert.That(_microphone.IsCapturing, Is.False);
            Assert.That(newEnable.IsCompleted, Is.False);

            _microphone.Complete();
            Pump();
            Assert.That(oldEnable.Result, Is.False);
            Assert.That(_microphone.Calls.Last(), Is.EqualTo(Enable));
            _microphone.Complete();
            Pump();
            Assert.That(newEnable.Result, Is.True);
            Assert.That(_microphone.IsCapturing, Is.True);
            Assert.That(_transport.IsMicrophoneEnabled, Is.True);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AnOldSessionsCompletion_CannotReleaseOrClearANewSessionsCapture(bool oldReleasePending)
        {
            _newestRoutineFirst = true;
            Task<bool> oldEnable = _transport.EnableMicrophoneAsync();
            Task oldClose = null;
            if (oldReleasePending)
            {
                _microphone.Complete();
                Pump();
                _allowed = false;
                oldClose = _transport.CloseMicrophoneForTextOnlySessionAsync();
            }

            // Replace the participant as ConnectCoroutine does, without a live browser room.
            var newMicrophone = new FakeMicrophone();
            typeof(WebGLRealtimeTransport).GetMethod("BeginMicrophoneSession",
                    BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(_transport, new object[] { newMicrophone });
            Set(nameof(WebGLRealtimeTransport.IsMicrophoneEnabled), false);
            _allowed = true;
            Task<bool> newEnable = _transport.EnableMicrophoneAsync();
            newMicrophone.Complete();
            Pump();
            Assert.That(newEnable.Result, Is.True);

            _microphone.Complete();
            Pump();

            Assert.That(oldReleasePending ? oldClose!.IsCompleted : !oldEnable.Result, Is.True);
            Assert.That(_microphone.IsCapturing, Is.False);
            Assert.That(newMicrophone.Calls, Is.EqualTo(new[] { Enable }));
            Assert.That(newMicrophone.IsCapturing, Is.True);
            Assert.That(_transport.IsMicrophoneEnabled, Is.True);
        }

        [Test]
        public void CancelingAfterTheBrowserOpenedButBeforeTheObserverRuns_StillReleasesCapture()
        {
            using var cancellation = new CancellationTokenSource();
            Task<bool> enabling = _transport.EnableMicrophoneAsync(ct: cancellation.Token);
            _microphone.Complete();
            cancellation.Cancel();
            Pump();
            Assert.That(enabling.IsCanceled, Is.True);
            Assert.That(_microphone.IsCapturing, Is.False);
            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Enable, Release }));
            _microphone.Complete();
            Pump();
            Assert.That(_routines, Is.Empty);
        }

        [Test]
        public void AnUnmuteQueuedDuringRelease_DoesNotReopenADisabledMicrophone()
        {
            Set(nameof(WebGLRealtimeTransport.IsMicrophoneEnabled), true);
            _allowed = false;
            Task closing = _transport.CloseMicrophoneForTextOnlySessionAsync();
            _allowed = true;
            _transport.SetMicrophoneMuted(false);
            _microphone.Complete();
            Pump();
            Assert.That(closing.IsCompleted, Is.True);
            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Release }));
            Assert.That(_microphone.IsCapturing, Is.False);
            Assert.That(_transport.IsMicrophoneEnabled, Is.False);
        }

        [Test]
        public void ATransientReconnect_DoesNotEndTheReleaseBeforeItsPromiseCompletes()
        {
            Set(nameof(WebGLRealtimeTransport.IsMicrophoneEnabled), true);
            _allowed = false;
            Task closing = _transport.CloseMicrophoneForTextOnlySessionAsync();
            Set(nameof(WebGLRealtimeTransport.State), TransportState.Reconnecting);
            Pump();
            Assert.That(closing.IsCompleted, Is.False);
            Set(nameof(WebGLRealtimeTransport.State), TransportState.Connected);
            _allowed = true;
            Task<bool> enabling = _transport.EnableMicrophoneAsync();
            Assert.That(enabling.IsCompleted, Is.False);
            _microphone.Complete();
            Pump();
            _microphone.Complete();
            Pump();
            Assert.That(enabling.Result, Is.True);
            Assert.That(_microphone.IsCapturing, Is.True);
            Assert.That(_transport.IsMicrophoneEnabled, Is.True);
        }

        [Test]
        public void ALateCaptureDuringANewConnection_CannotRestoreTheOldEnabledFlag()
        {
            Task<bool> enabling = _transport.EnableMicrophoneAsync();
            Set(nameof(WebGLRealtimeTransport.State), TransportState.Disconnected);
            Set(nameof(WebGLRealtimeTransport.State), TransportState.Connecting);
            _microphone.Complete();
            Pump();

            Assert.That(enabling.Result, Is.False);
            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Enable, Release }));
            Assert.That(_microphone.IsCapturing, Is.False);
            Assert.That(_transport.IsMicrophoneEnabled, Is.False);
        }

        [Test]
        public void APreCanceledEnable_DoesNotOpenTheBrowserMicrophone()
        {
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Task<bool> enabling = _transport.EnableMicrophoneAsync(ct: cancellation.Token);
            Assert.That(enabling.IsCanceled, Is.True);
            Assert.That(_microphone.Calls, Is.Empty);
        }

        [Test]
        public void ConcurrentEnables_ShareOneLiveCapture()
        {
            Task<bool> first = _transport.EnableMicrophoneAsync();
            Task<bool> second = _transport.EnableMicrophoneAsync();
            _microphone.Complete();
            Pump();
            Assert.That(first.Result && second.Result, Is.True);
            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Enable }));
            Assert.That(_microphone.IsCapturing, Is.True);
        }

        [Test]
        public void AMicrophoneThatOpensAfterTheSessionBecameTextOnly_IsReleased_BeforeTheRequestIsAnswered()
        {
            Task<bool> enabling = _transport.EnableMicrophoneAsync();
            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Enable }));

            _allowed = false;
            _microphone.Complete();
            Pump();

            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Enable, Release }));
            Assert.That(enabling.IsCompleted, Is.False, "Not answered before the browser has let it go.");

            _microphone.Complete();
            Pump();

            Assert.That(enabling.Status, Is.EqualTo(TaskStatus.RanToCompletion));
            Assert.That(enabling.Result, Is.False);
            Assert.That(_transport.IsMicrophoneEnabled, Is.False);
        }

        [Test]
        public void AMicrophoneThatOpensInASessionThatStillAllowsIt_StaysOpen()
        {
            // Control for the test above.
            Task<bool> enabling = _transport.EnableMicrophoneAsync();

            _microphone.Complete();
            Pump();

            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Enable }));
            Assert.That(enabling.Result, Is.True);
            Assert.That(_transport.IsMicrophoneEnabled, Is.True);
        }

        [Test]
        public void AnUnmuteThatFinishesAfterTheSessionBecameTextOnly_ReleasesTheMicrophone()
        {
            Set(nameof(WebGLRealtimeTransport.IsMicrophoneEnabled), true);
            Set(nameof(WebGLRealtimeTransport.IsMicrophoneMuted), true);

            _transport.SetMicrophoneMuted(false);
            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Enable }));

            _allowed = false;
            _microphone.Complete();
            Pump();

            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Enable, Release }));
            Assert.That(_transport.IsMicrophoneEnabled, Is.True, "Still open while the browser is letting go.");

            _microphone.Complete();
            Pump();

            Assert.That(_transport.IsMicrophoneEnabled, Is.False);
            Assert.That(_transport.IsMicrophoneMuted, Is.False);
            Assert.That(Warnings(), Has.Exactly(1).Contains("became text-only while it was unmuting"));
        }

        [Test]
        public void MutingAndDisabling_InASessionThatAllowsTheMicrophone_KeepTheCaptureTrack()
        {
            // Control: only a session that became text-only releases. A voice session's mute and disable keep
            // the device open, so the next unmute or enable does not ask the browser for it again.
            Set(nameof(WebGLRealtimeTransport.IsMicrophoneEnabled), true);

            _transport.SetMicrophoneMuted(true);
            _microphone.Complete();
            Pump();
            Task disabling = _transport.DisableMicrophoneAsync();
            _microphone.Complete();
            Pump();

            Assert.That(_microphone.Calls, Is.EqualTo(new[] { Mute, Mute }));
            Assert.That(disabling.Status, Is.EqualTo(TaskStatus.RanToCompletion));
            Assert.That(_transport.IsMicrophoneEnabled, Is.False);
        }

        [Test]
        public void ARoomThatEndsDuringTheRelease_EndsTheWait()
        {
            _allowed = false;
            Task closing = _transport.CloseMicrophoneForTextOnlySessionAsync();
            Assert.That(closing.IsCompleted, Is.False);

            // The room took the publication with it; the browser never answers for it.
            _microphone.IsAvailable = false;
            Pump();

            Assert.That(closing.Status, Is.EqualTo(TaskStatus.RanToCompletion));
        }

        [Test]
        public void AReleaseTheBrowserRefuses_IsReported_AndTheMicrophoneIsStillReportedClosed()
        {
            // The capture track is stopped before the room is asked to remove the publication, so a refused
            // removal does not leave the browser capturing.
            Set(nameof(WebGLRealtimeTransport.IsMicrophoneEnabled), true);
            _allowed = false;

            Task closing = _transport.CloseMicrophoneForTextOnlySessionAsync();
            _microphone.Complete("engine closed");
            Pump();

            Assert.That(closing.Status, Is.EqualTo(TaskStatus.RanToCompletion));
            Assert.That(Warnings(), Has.Exactly(1).Contains("engine closed"));
            Assert.That(_transport.IsMicrophoneEnabled, Is.False);
        }

        [Test]
        public void AReleaseThatThrows_FailsTheClose_InsteadOfLeavingItPending()
        {
            _allowed = false;
            _microphone.ReleaseFault = new InvalidOperationException("no bridge");

            Task closing = _transport.CloseMicrophoneForTextOnlySessionAsync();

            Assert.That(closing.Status, Is.EqualTo(TaskStatus.Faulted));
            Assert.That(closing.Exception!.GetBaseException().Message, Is.EqualTo("no bridge"));
        }

        [Test]
        public void AReleaseThatThrows_AfterALateOpen_StillAnswersTheRequest()
        {
            Task<bool> enabling = _transport.EnableMicrophoneAsync();
            _allowed = false;
            _microphone.ReleaseFault = new InvalidOperationException("no bridge");

            _microphone.Complete();
            Pump();

            Assert.That(enabling.Status, Is.EqualTo(TaskStatus.RanToCompletion));
            Assert.That(enabling.Result, Is.False);
            Assert.That(Warnings(), Has.Exactly(1).Contains("could not be released: no bridge"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Disposal_SettlesMicrophoneTasksBeforeTheBrowserAnswers(bool canceled)
        {
            using var cancellation = new CancellationTokenSource();
            Task<bool> enabling = _transport.EnableMicrophoneAsync(ct: cancellation.Token);
            if (canceled)
            {
                cancellation.Cancel();
                Pump();
            }
            Task disabling = _transport.DisableMicrophoneAsync();
            _allowed = false;
            Task closing = _transport.CloseMicrophoneForTextOnlySessionAsync();

            _transport.Dispose();

            Assert.That(enabling.Status, Is.EqualTo(canceled ? TaskStatus.Canceled : TaskStatus.Faulted));
            if (!canceled) Assert.That(enabling.Exception!.GetBaseException(), Is.TypeOf<ObjectDisposedException>());
            Assert.That(disabling.Status, Is.EqualTo(TaskStatus.Faulted));
            Assert.That(closing.Status, Is.EqualTo(TaskStatus.Faulted));
            Assert.That(disabling.Exception!.GetBaseException(), Is.TypeOf<ObjectDisposedException>());
            Assert.That(closing.Exception!.GetBaseException(), Is.TypeOf<ObjectDisposedException>());

            _microphone.Complete();
            Pump();
            Assert.That(_microphone.IsCapturing, Is.False, "Disposal must still clean up late capture.");
            Assert.That(_routines, Is.Empty);
        }

        [Test]
        public void TheProvider_ClosesItsTransportsMicrophoneByReleasingIt()
        {
            // A provider can only create a transport in Play Mode, so it is handed this one.
            WebGLTransportProvider provider = WebGLTransportProvider.Instance;
            FieldInfo transportField = typeof(WebGLTransportProvider)
                .GetField("_transport", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(transportField, Is.Not.Null);
            object previous = transportField.GetValue(provider);
            transportField.SetValue(provider, _transport);
            try
            {
                Set(nameof(WebGLRealtimeTransport.IsMicrophoneEnabled), true);
                _allowed = false;

                Task closing = ((IMicrophoneAccessGate)provider).CloseTransportMicrophoneAsync();
                _microphone.Complete();
                Pump();

                Assert.That(_microphone.Calls, Is.EqualTo(new[] { Release }));
                Assert.That(closing.Status, Is.EqualTo(TaskStatus.RanToCompletion));
            }
            finally
            {
                transportField.SetValue(provider, previous);
            }
        }

        private void Set(string property, object value) =>
            typeof(WebGLRealtimeTransport).GetProperty(property)!
                .GetSetMethod(true)
                .Invoke(_transport, new[] { value });

        private void Pump()
        {
            for (int frame = 0; frame < 10; frame++)
            {
                IEnumerator[] routines = _routines.ToArray();
                if (_newestRoutineFirst) Array.Reverse(routines);
                foreach (IEnumerator routine in routines) Step(routine);
            }
        }

        private void Step(IEnumerator routine)
        {
            if (!routine.MoveNext()) _routines.Remove(routine);
        }

        private string[] Warnings() =>
            _log.Entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message).ToArray();

        private sealed class FakeMicrophone : IWebGLMicrophoneControl
        {
            private readonly List<Request> _pending = new();

            public List<string> Calls { get; } = new();
            public Exception ReleaseFault { get; set; }
            public bool IsAvailable { get; set; } = true;
            public bool IsCapturing { get; private set; }

            public IWebGLMicrophoneRequest SetEnabled(bool enabled) => Begin(enabled ? Enable : Mute);

            public IWebGLMicrophoneRequest Release()
            {
                if (ReleaseFault != null) throw ReleaseFault;
                IsCapturing = false;
                return Begin(WebGLTransportMicrophoneReleaseTests.Release);
            }

            /// <summary>The browser answers every request made so far.</summary>
            public void Complete(string failure = null) => CompleteRequests(_ => true, failure);

            public void CompleteRelease() => CompleteRequests(request => request.Call == WebGLTransportMicrophoneReleaseTests.Release);

            private void CompleteRequests(Func<Request, bool> matches, string failure = null)
            {
                foreach (Request request in _pending.Where(matches).ToArray())
                {
                    request.FailureMessage = failure;
                    request.IsDone = true;
                    if (failure == null && request.Call == Enable) IsCapturing = true;
                    _pending.Remove(request);
                }
            }

            private Request Begin(string call)
            {
                Calls.Add(call);
                var request = new Request { Call = call };
                _pending.Add(request);
                return request;
            }

            private sealed class Request : IWebGLMicrophoneRequest
            {
                public bool IsDone { get; set; }
                public string Call { get; set; }
                public bool IsError => FailureMessage != null;
                public string FailureMessage { get; set; }
            }
        }
    }
}
