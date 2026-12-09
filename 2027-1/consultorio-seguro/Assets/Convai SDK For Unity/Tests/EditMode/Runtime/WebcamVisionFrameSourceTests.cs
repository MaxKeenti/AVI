using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Errors;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Vision.Sources;
using Convai.Runtime.Vision.Sources.Internal;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    [TestFixture]
    public sealed class WebcamVisionFrameSourceTests
    {
        private GameObject _gameObject;
        private WebcamVisionFrameSource _source;

        [SetUp]
        public void SetUp()
        {
            _gameObject = new GameObject("WebcamVisionFrameSourceTests");
            _source = _gameObject.AddComponent<WebcamVisionFrameSource>();
        }

        [TearDown]
        public void TearDown()
        {
            if (_gameObject != null)
                Object.DestroyImmediate(_gameObject);
        }

        [Test]
        public void StopCapture_CancelsPendingStartupAndKeepsStoppedState()
        {
            using var startupCancellation = new CancellationTokenSource();
            SetPrivateField("_startupCancellation", startupCancellation);
            SetPrivateField("_isInitializing", true);

            _source.StopCapture();

            Assert.That(startupCancellation.IsCancellationRequested, Is.True);
            Assert.That(GetPrivateField("_startupCancellation"), Is.Null);
            Assert.That(GetPrivateField("_isInitializing"), Is.False);
            Assert.That(_source.State, Is.EqualTo(VisionSourceState.Stopped));
            Assert.That(_source.IsCapturing, Is.False);
        }

        [Test]
        public async Task StartupWait_ObservesCancellationBeforeReadingWebcamState()
        {
            using var startupCancellation = new CancellationTokenSource();
            startupCancellation.Cancel();

            MethodInfo waitForStartup = typeof(WebcamVisionFrameSource).GetMethod(
                "WaitForWebcamToStartAsync",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(waitForStartup, Is.Not.Null);

            var wait = (Task)waitForStartup.Invoke(
                _source,
                new object[] { startupCancellation.Token });

            try
            {
                await wait;
                Assert.Fail("A cancelled webcam startup must not continue into texture access.");
            }
            catch (OperationCanceledException)
            {
                Assert.Pass();
            }
        }

        [Test]
        public async Task StartupWait_RechecksCancellationAfterCompletedPollDelay()
        {
            using var startupCancellation = new CancellationTokenSource();
            SetPrivateField("_startupCancellation", startupCancellation);
            SetPrivateField("_isInitializing", true);
            int readinessChecks = 0;

            var queuedContext = new QueuedSynchronizationContext();
            SynchronizationContext previousContext = SynchronizationContext.Current;
            Task wait;
            try
            {
                SynchronizationContext.SetSynchronizationContext(queuedContext);
                wait = WebcamVisionFrameSource.WaitForFirstFrameAsync(
                    () => { readinessChecks++; return false; }, startupCancellation.Token);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }

            for (int attempt = 0; attempt < 20 && queuedContext.PendingCount == 0; attempt++)
                await Task.Delay(25);

            Assert.That(queuedContext.PendingCount, Is.GreaterThan(0),
                "The completed delay should have queued the webcam polling continuation.");

            _source.StopCapture();
            queuedContext.RunAll();

            await AsyncTestDeadline.ThrowsWithinAsync<OperationCanceledException>(wait,
                "A cancellation seen after the poll delay must end the startup wait.");
            Assert.That(readinessChecks, Is.EqualTo(1),
                "Cancellation must be checked before the next hardware readiness read.");
            Assert.That(_source.State, Is.EqualTo(VisionSourceState.Stopped));
        }

        [TestCase("Denied", "Camera permission was denied.")]
        [TestCase("DeniedAndDontAskAgain", "Allow the camera for this app in the system settings.")]
        [TestCase("Dismissed", "dismissed without an answer")]
        public async Task PermissionRefused_FailsWithPermissionDenied_AndSaysHowItWasRefused(
            string answerName, string expectedMessage)
        {
            var requester = new FakePermissionRequester();
            _source.PermissionRequester = requester;

            _source.StartCapture();
            Assert.That(_source.State, Is.EqualTo(VisionSourceState.AwaitingPermission));
            Assert.That(requester.RequestCount, Is.EqualTo(1));

            // The refusal is logged as an error by design; it is checked here instead of reaching the console.
            using (QuietConsole quiet = QuietConsole.HideAll())
            {
                requester.Answer((CameraPermissionAnswer)Enum.Parse(typeof(CameraPermissionAnswer), answerName));
                await YieldUntilAsync(() => _source.State != VisionSourceState.AwaitingPermission);
                Assert.That(quiet.Contains(LogType.Error, expectedMessage), Is.True,
                    "the refusal must be logged as an error");
            }

            Assert.That(_source.State, Is.EqualTo(VisionSourceState.Failed));
            Assert.That(_source.ErrorKind, Is.EqualTo(VisionSourceErrorKind.PermissionDenied));
            Assert.That(_source.StatusMessage, Does.Contain(expectedMessage));
            Assert.That(_source.LastErrorCode, Is.EqualTo(SessionErrorCodes.VisionPermissionDenied));
            Assert.That(_source.IsCapturing, Is.False);
            Assert.That(GetPrivateField("_webCamTexture"), Is.Null, "a refused permission must not open the device");
        }

        /// <summary>
        ///     The old Android path read the permission 500 ms after asking, so a user who took longer to tap
        ///     Allow was reported as having denied it. The source now waits for the answer itself.
        /// </summary>
        [Test]
        public async Task PermissionGrantedLate_IsWaitedFor_AndStartupContinues()
        {
            var requester = new FakePermissionRequester();
            _source.PermissionRequester = requester;
            var states = new List<VisionSourceState>();
            _source.StatusChanged += () =>
            {
                states.Add(_source.State);
                // Stop as soon as startup continues, so the test opens no real webcam.
                if (_source.State == VisionSourceState.Starting && states.Contains(VisionSourceState.AwaitingPermission))
                    _source.StopCapture();
            };

            _source.StartCapture();
            for (int frame = 0; frame < 10; frame++)
                await Task.Yield();
            Assert.That(_source.State, Is.EqualTo(VisionSourceState.AwaitingPermission),
                "nothing but the user's answer may end the permission wait");

            requester.Answer(CameraPermissionAnswer.Granted);
            await YieldUntilAsync(() => _source.State == VisionSourceState.Stopped);

            Assert.That(states, Is.EqualTo(new[]
            {
                VisionSourceState.Starting, VisionSourceState.AwaitingPermission,
                VisionSourceState.Starting, VisionSourceState.Stopped
            }));
            Assert.That(_source.ErrorKind, Is.EqualTo(VisionSourceErrorKind.None));
            Assert.That(_source.LastErrorCode, Is.Null);
            Assert.That(requester.RequestCount, Is.EqualTo(1));
            Assert.That(GetPrivateField("_webCamTexture"), Is.Null);
        }

        [Test]
        public async Task StopCapture_WhilePermissionIsPending_EndsStopped_AndIgnoresTheLateAnswer()
        {
            var requester = new FakePermissionRequester();
            _source.PermissionRequester = requester;

            _source.StartCapture();
            Assert.That(_source.State, Is.EqualTo(VisionSourceState.AwaitingPermission));

            _source.StopCapture();
            Assert.That(_source.State, Is.EqualTo(VisionSourceState.Stopped));
            Assert.That(GetPrivateField("_isInitializing"), Is.False);

            // The platform dialog cannot be withdrawn; its answer arrives after the stop.
            requester.Answer(CameraPermissionAnswer.Granted);
            for (int frame = 0; frame < 10; frame++)
                await Task.Yield();

            Assert.That(_source.State, Is.EqualTo(VisionSourceState.Stopped));
            Assert.That(_source.IsCapturing, Is.False);
            Assert.That(_source.LastErrorCode, Is.Null);
            Assert.That(GetPrivateField("_webCamTexture"), Is.Null, "a late grant must not open the device");

            // A new start asks again rather than reusing the abandoned request.
            _source.StartCapture();
            Assert.That(requester.RequestCount, Is.EqualTo(2));
            _source.StopCapture();
        }

        private static async Task YieldUntilAsync(Func<bool> condition)
        {
            for (int frame = 0; frame < 100 && !condition(); frame++)
                await Task.Yield();

            Assert.That(condition(), Is.True, "the source did not reach the expected state");
        }

        // Answers on cue, as a user would at the platform dialog.
        private sealed class FakePermissionRequester : ICameraPermissionRequester
        {
            private Action<CameraPermissionAnswer> _answer;

            public bool IsGranted => false;
            public int RequestCount { get; private set; }

            public void Request(Action<CameraPermissionAnswer> answer)
            {
                RequestCount++;
                _answer = answer;
            }

            public void Answer(CameraPermissionAnswer answer) => _answer?.Invoke(answer);
        }

        private object GetPrivateField(string fieldName)
        {
            FieldInfo field = typeof(WebcamVisionFrameSource).GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            return field.GetValue(_source);
        }

        private void SetPrivateField(string fieldName, object value)
        {
            FieldInfo field = typeof(WebcamVisionFrameSource).GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null);
            field.SetValue(_source, value);
        }

        private sealed class QueuedSynchronizationContext : SynchronizationContext
        {
            private readonly Queue<(SendOrPostCallback Callback, object State)> _callbacks = new();

            public int PendingCount
            {
                get
                {
                    lock (_callbacks)
                        return _callbacks.Count;
                }
            }

            public override void Post(SendOrPostCallback callback, object state)
            {
                lock (_callbacks)
                    _callbacks.Enqueue((callback, state));
            }

            public void RunAll()
            {
                while (true)
                {
                    (SendOrPostCallback Callback, object State) work;
                    lock (_callbacks)
                    {
                        if (_callbacks.Count == 0)
                            return;

                        work = _callbacks.Dequeue();
                    }

                    work.Callback(work.State);
                }
            }
        }
    }
}
