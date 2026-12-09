using System;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Errors;
using Convai.Domain.Logging;
using Convai.Modules.Vision;
using Convai.Runtime.Components;
using Convai.Runtime.Core;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Vision.Sources;
using Convai.Runtime.Vision.Sources.Internal;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Runtime
{
    // Pause and resume, camera permission answers that arrive during a pause, and stalled capture.
    public partial class ConvaiVisionPublisherModuleTests
    {
        private const string StallWarning = "delivered no frame for 3 s";

        [Test]
        public async Task Pause_DuringOwnedStartup_CancelsTheAttemptAndStopsTheSource_AndResumeStartsItAgain()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(false);
            var texture = new RenderTexture(32, 32, 0);
            var source = new PermissionPromptFrameSource { PermissionGranted = true, CurrentRenderTexture = texture };
            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                Assert.That(source.State, Is.EqualTo(VisionSourceState.Starting));

                await rig.Coordinator.SetPausedAsync(true);
                Assert.That(source.StopCaptureCount, Is.EqualTo(1));
                Assert.That(source.State, Is.EqualTo(VisionSourceState.Stopped));

                source.DeliverFrame(); // the stopped startup delivers nothing
                rig.Connection.RaiseConnected();
                await Task.Yield();
                Assert.That(rig.Participant.PublishVideoCallCount, Is.Zero);

                await rig.Coordinator.SetPausedAsync(false);
                await WaitForConditionAsync(() => source.StartCaptureCount == 2);
                source.DeliverFrame();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);
                Assert.That(rig.Coordinator.IsPublishing, Is.True);
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public async Task Pause_WhilePublishing_UnpublishesButLeavesABorrowedSourceRunning_AndResumeRepublishes()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(false);
            var go = new GameObject("borrowed-source");
            var source = go.AddComponent<FakeVisionFrameSource>();
            var texture = new RenderTexture(32, 32, 0);
            try
            {
                source.CurrentRenderTexture = texture;
                source.StartCapture(); // the application's own camera
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                await rig.Coordinator.SetPausedAsync(true);
                Assert.That(rig.Participant.UnpublishCallCount, Is.EqualTo(1));
                Assert.That(rig.Coordinator.IsPublishing, Is.False);

                // Neither a frame nor a reconnect publishes while paused.
                source.MarkFrameReady();
                rig.Connection.RaiseConnected();
                await Task.Yield();
                Assert.That(rig.Participant.PublishVideoCallCount, Is.EqualTo(1));

                await rig.Coordinator.SetPausedAsync(false);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);
                Assert.That(rig.Coordinator.IsPublishing, Is.True);
                Assert.That(source.IsCapturing, Is.True);
                Assert.That(source.StopCaptureCount, Is.Zero, "a pause stopped a camera the application owns");
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        /// <summary>
        ///     The Android permission dialog takes the focus and, on some devices, pauses the application. Cancelling
        ///     the request then would leave the user answering a dialog nobody waits for.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public async Task Pause_WhilePermissionIsPending_KeepsTheRequest(bool answeredDuringPause)
        {
            PageCanvasRig rig = CreateConnectedCoordinator(false);
            var texture = new RenderTexture(32, 32, 0);
            var source = new PermissionPromptFrameSource { CurrentRenderTexture = texture };
            try
            {
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                Assert.That(source.State, Is.EqualTo(VisionSourceState.AwaitingPermission));

                await rig.Coordinator.SetPausedAsync(true);
                Assert.That(source.StopCaptureCount, Is.Zero);
                Assert.That(source.State, Is.EqualTo(VisionSourceState.AwaitingPermission));

                if (answeredDuringPause)
                {
                    // Granted while still paused: the camera it would open is stopped until the pause ends.
                    source.Grant();
                    Assert.That(source.StopCaptureCount, Is.EqualTo(1));
                    Assert.That(source.State, Is.EqualTo(VisionSourceState.Stopped));
                }

                await rig.Coordinator.SetPausedAsync(false);
                if (answeredDuringPause)
                    await WaitForConditionAsync(() => source.StartCaptureCount == 2);
                else
                    source.Grant();
                source.DeliverFrame();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                Assert.That(source.StartCaptureCount, Is.EqualTo(answeredDuringPause ? 2 : 1));
                Assert.That(source.StopCaptureCount, Is.EqualTo(answeredDuringPause ? 1 : 0));
                Assert.That(rig.Coordinator.IsPublishing, Is.True);
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public async Task PauseThenPermissionDenialThenResume_NeitherAsksAgainNorPublishes()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(false);
            var go = new GameObject("webcam");
            var webcam = go.AddComponent<WebcamVisionFrameSource>();
            var permission = new PromptPermissionRequester();
            webcam.PermissionRequester = permission;
            try
            {
                rig.Coordinator.SetFrameSource(webcam);
                await rig.Coordinator.StartAsync();
                Assert.That(webcam.State, Is.EqualTo(VisionSourceState.AwaitingPermission));

                await rig.Coordinator.SetPausedAsync(true);
                // The refusal is checked on this fixture's own sink; the console copy is kept out.
                using (QuietConsole.HideAll())
                {
                    permission.Answer(CameraPermissionAnswer.Denied);
                    await WaitForConditionAsync(() => webcam.State == VisionSourceState.Failed);
                }
                Assert.That(_globalSink.Entries.Exists(entry =>
                        entry.Level == LogLevel.Error && entry.Message.Contains("Camera permission was denied.")),
                    Is.True);

                await rig.Coordinator.SetPausedAsync(false);
                await WaitForConditionAsync(() => webcam.State == VisionSourceState.Stopped);
                await Task.Yield();

                // Asking again on resume would loop on devices whose permission dialog pauses the application.
                Assert.That(permission.RequestCount, Is.EqualTo(1));
                Assert.That(rig.Participant.PublishVideoCallCount, Is.Zero);
                Assert.That(webcam.IsCapturing, Is.False);
                Assert.That(webcam.LastErrorCode, Is.EqualTo(SessionErrorCodes.VisionPermissionDenied));
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task Stall_UnpublishesWithoutStoppingTheSource_ReportsOnce_AndTheNextFrameRepublishes(bool borrowed)
        {
            PageCanvasRig rig = CreateConnectedCoordinator(false);
            var go = new GameObject("frame-source");
            var source = go.AddComponent<FakeVisionFrameSource>();
            var texture = new RenderTexture(32, 32, 0);
            try
            {
                source.CurrentRenderTexture = texture;
                if (borrowed) source.StartCapture();
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                TickFor(rig, TimeSpan.FromSeconds(2.75));
                Assert.That(rig.Coordinator.IsStalled, Is.False);
                Assert.That(rig.Coordinator.IsPublishing, Is.True);

                TickFor(rig, TimeSpan.FromSeconds(0.5));
                Assert.That(rig.Coordinator.IsStalled, Is.True);
                await WaitForConditionAsync(() => rig.Participant.UnpublishCallCount == 1);
                Assert.That(rig.Coordinator.IsPublishing, Is.False);

                // The stalled picture stays unpublished, whatever else asks for a publication.
                TickFor(rig, TimeSpan.FromSeconds(5));
                rig.Connection.RaiseConnected();
                await Task.Yield();
                Assert.That(rig.Participant.PublishVideoCallCount, Is.EqualTo(1));
                Assert.That(rig.Participant.UnpublishCallCount, Is.EqualTo(1));
                Assert.That(LoggedCount(LogLevel.Warning, StallWarning), Is.EqualTo(1));
                Assert.That(source.IsCapturing, Is.True);
                Assert.That(source.StopCaptureCount, Is.Zero, "a stall must not stop the source");

                source.MarkFrameReady();
                Assert.That(rig.Coordinator.IsStalled, Is.False);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);
                Assert.That(rig.Coordinator.IsPublishing, Is.True);
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public async Task StallDuringPause_TakesNoAction_AndResumeWaitsQuietlyForAFreshFrame()
        {
            PageCanvasRig rig = CreateConnectedCoordinator(false);
            var go = new GameObject("borrowed-source");
            var source = go.AddComponent<FakeVisionFrameSource>();
            var texture = new RenderTexture(32, 32, 0);
            try
            {
                source.CurrentRenderTexture = texture;
                source.StartCapture();
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                await rig.Coordinator.SetPausedAsync(true);
                TickFor(rig, TimeSpan.FromSeconds(10));
                Assert.That(rig.Coordinator.IsStalled, Is.False);
                Assert.That(LoggedCount(LogLevel.Warning, StallWarning), Is.Zero);
                Assert.That(rig.Participant.UnpublishCallCount, Is.EqualTo(1));

                // The last frame is ten seconds old: resuming must not send it as if it were live. The pause
                // stopped the frames, so waiting for the next one is not a stall yet.
                await rig.Coordinator.SetPausedAsync(false);
                await WaitForConditionAsync(() => rig.Coordinator.IsStalled);
                TickFor(rig, TimeSpan.FromSeconds(2.75));
                Assert.That(LoggedCount(LogLevel.Warning, StallWarning), Is.Zero);
                Assert.That(rig.Participant.PublishVideoCallCount, Is.EqualTo(1));

                // No frame within the window after the resume is a stall, reported once and unpublished no more.
                TickFor(rig, TimeSpan.FromSeconds(5));
                Assert.That(rig.Participant.PublishVideoCallCount, Is.EqualTo(1));
                Assert.That(rig.Participant.UnpublishCallCount, Is.EqualTo(1));
                Assert.That(LoggedCount(LogLevel.Warning, StallWarning), Is.EqualTo(1));

                source.MarkFrameReady();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);
                Assert.That(rig.Coordinator.IsStalled, Is.False);
                Assert.That(source.StopCaptureCount, Is.Zero);
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        /// <summary>
        ///     A stopped publisher (OnDisable) no longer watches frames, so enabling publishing again publishes the
        ///     source's picture as it did before stall detection, and Tick reports no stall it cannot see.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public async Task EnablePublishing_AfterStop_PublishesWithoutAStall(bool borrowed)
        {
            PageCanvasRig rig = CreateConnectedCoordinator(false);
            var go = new GameObject("frame-source");
            var source = go.AddComponent<FakeVisionFrameSource>();
            var texture = new RenderTexture(32, 32, 0);
            try
            {
                source.CurrentRenderTexture = texture;
                if (borrowed) source.StartCapture();
                rig.Coordinator.SetFrameSource(source);
                await rig.Coordinator.StartAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                await rig.Coordinator.StopAsync();
                Assert.That(rig.Participant.UnpublishCallCount, Is.EqualTo(1));
                rig.Advance(TimeSpan.FromSeconds(10));

                rig.Coordinator.SetPublishingEnabled(true);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);
                TickFor(rig, TimeSpan.FromSeconds(10));

                Assert.That(rig.Coordinator.IsStalled, Is.False);
                Assert.That(rig.Coordinator.IsPublishing, Is.True);
                Assert.That(rig.Participant.UnpublishCallCount, Is.EqualTo(1));
                Assert.That(LoggedCount(LogLevel.Warning, StallWarning), Is.Zero);
            }
            finally
            {
                rig.Coordinator.Dispose();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        /// <summary>
        ///     Default policy: focus loss alone (a permission dialog, a system overlay) keeps Vision publishing;
        ///     the application in the background or an explicit pause stops it until both have ended.
        /// </summary>
        [Test]
        public async Task Publisher_PausesForBackgroundAndRuntimePause_ButNotForFocusLossAlone()
        {
            var go = new GameObject("publisher");
            ConvaiVisionPublisher publisher = CreatePublisher(go);
            PageCanvasRig rig = CreateConnectedRoom();
            var texture = new RenderTexture(32, 32, 0);
            try
            {
                var source = go.AddComponent<FakeVisionFrameSource>();
                source.CurrentRenderTexture = texture;
                source.StartCapture();
                FakeModuleContext context = CreateRoomContext(rig);
                await publisher.RegisterAsync(context);
                await publisher.StartAsync(context);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                await publisher.PauseAsync(RuntimePauseReason.ApplicationFocusLost);
                Assert.That(publisher.IsPublishing, Is.True);

                SendApplicationPause(publisher, true);
                await WaitForConditionAsync(() => rig.Participant.UnpublishCallCount == 1);
                await publisher.PauseAsync(RuntimePauseReason.UserRequested);

                SendApplicationPause(publisher, false);
                await Task.Yield();
                Assert.That(publisher.IsPublishing, Is.False, "the runtime pause still holds");

                // A fresh frame, so the result does not depend on how long the test took (the real clock).
                source.MarkFrameReady();
                await publisher.ResumeAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);
                Assert.That(source.StopCaptureCount, Is.Zero);
            }
            finally
            {
                await publisher.StopAsync();
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        /// <summary>
        ///     The runtime passes only the first of overlapping pauses to its modules. A manager pause made while
        ///     focus loss holds still pauses Vision, and ending it resumes Vision while the focus is still lost.
        /// </summary>
        [Test]
        public async Task ManagerPause_WhileFocusIsLost_PausesVision_AndItsResumeRepublishesBeforeFocusReturns()
        {
            var managerObject = new GameObject("manager");
            ConvaiManager manager = managerObject.AddComponent<ConvaiManager>();
            var services = new ConvaiSceneServices(manager);
            ConvaiSceneComponents.Attach(services);
            var go = new GameObject("publisher");
            ConvaiVisionPublisher publisher = CreatePublisher(go);
            PageCanvasRig rig = CreateConnectedRoom();
            var texture = new RenderTexture(32, 32, 0);
            try
            {
                var source = go.AddComponent<FakeVisionFrameSource>();
                source.CurrentRenderTexture = texture;
                source.StartCapture();
                FakeModuleContext context = CreateRoomContext(rig);
                await publisher.RegisterAsync(context);
                await publisher.StartAsync(context);
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 1);

                // Focus loss is the first pause, so the runtime passes it on.
                await SetFocusLost(manager, true);
                await publisher.PauseAsync(RuntimePauseReason.ApplicationFocusLost);
                Assert.That(publisher.IsPublishing, Is.True);

                // The runtime is already paused and passes nothing on; only the manager's reasons reach Vision.
                await manager.PauseAsync();
                await WaitForConditionAsync(() => rig.Participant.UnpublishCallCount == 1);
                Assert.That(publisher.IsPublishing, Is.False);

                source.MarkFrameReady();
                await manager.ResumeAsync();
                await WaitForConditionAsync(() => rig.Participant.PublishVideoCallCount == 2);
                Assert.That(publisher.IsPublishing, Is.True, "focus loss alone does not pause Vision");

                // The last pause ends, so the runtime resumes its modules; Vision is already publishing.
                await SetFocusLost(manager, false);
                await publisher.ResumeAsync();
                await Task.Yield();
                Assert.That(publisher.IsPublishing, Is.True);
                Assert.That(rig.Participant.PublishVideoCallCount, Is.EqualTo(2));
                Assert.That(rig.Participant.UnpublishCallCount, Is.EqualTo(1));
                Assert.That(source.StopCaptureCount, Is.Zero);
            }
            finally
            {
                await publisher.StopAsync();
                ConvaiSceneComponents.Unregister(publisher);
                ConvaiSceneComponents.Detach(services);
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(managerObject);
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        // What ConvaiManager.OnApplicationFocus applies when a player loses or regains the focus.
        private static Task SetFocusLost(ConvaiManager manager, bool lost) =>
            (Task)typeof(ConvaiManager)
                .GetMethod("ApplyApplicationBackgroundStateAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(manager, new object[] { lost, RuntimePauseReason.ApplicationFocusLost, CancellationToken.None });

        // Steps the injected clock in quarter seconds, ticking as the publisher's Update would.
        private static void TickFor(PageCanvasRig rig, TimeSpan duration)
        {
            for (TimeSpan elapsed = TimeSpan.Zero; elapsed < duration; elapsed += TimeSpan.FromSeconds(0.25))
            {
                rig.Advance(TimeSpan.FromSeconds(0.25));
                rig.Coordinator.Tick();
            }
        }

        private static void SendApplicationPause(ConvaiVisionPublisher publisher, bool paused) =>
            typeof(ConvaiVisionPublisher)
                .GetMethod("OnApplicationPause", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(publisher, new object[] { paused });

        // Like a mobile webcam: starting asks for the camera unless it is granted, then waits for a first frame.
        private sealed class PermissionPromptFrameSource : IVisionFrameSource, IVisionFrameSourceStatusProvider
        {
            public bool PermissionGranted { get; set; }
            public int StartCaptureCount { get; private set; }
            public int StopCaptureCount { get; private set; }
            public bool IsCapturing { get; private set; }
            public bool IsFrameReady { get; private set; }
            public long FrameCount => 0;
            public (int Width, int Height) FrameDimensions => (32, 32);
            public float TargetFrameRate => 15f;
            public string SourceId => "prompting-camera";
            public RenderTexture CurrentRenderTexture { get; set; }
            public VisionSourceState State { get; private set; } = VisionSourceState.Idle;
            public VisionSourceErrorKind ErrorKind => VisionSourceErrorKind.None;
            public string StatusMessage => null;
            public bool HasUsableFrame => IsFrameReady;
            public event Action FrameReady;
            public event Action StatusChanged;

            public void StartCapture()
            {
                StartCaptureCount++;
                SetState(PermissionGranted ? VisionSourceState.Starting : VisionSourceState.AwaitingPermission);
            }

            public void StopCapture()
            {
                StopCaptureCount++;
                IsCapturing = false;
                IsFrameReady = false;
                SetState(VisionSourceState.Stopped);
            }

            public void Grant()
            {
                PermissionGranted = true;
                if (State == VisionSourceState.AwaitingPermission)
                    SetState(VisionSourceState.Starting);
            }

            // A startup that was stopped never delivers.
            public void DeliverFrame()
            {
                if (State != VisionSourceState.Starting && State != VisionSourceState.Ready)
                    return;

                IsCapturing = true;
                IsFrameReady = true;
                State = VisionSourceState.Ready;
                FrameReady?.Invoke();
                StatusChanged?.Invoke();
            }

            private void SetState(VisionSourceState state)
            {
                State = state;
                StatusChanged?.Invoke();
            }
        }

        private sealed class PromptPermissionRequester : ICameraPermissionRequester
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
    }
}
