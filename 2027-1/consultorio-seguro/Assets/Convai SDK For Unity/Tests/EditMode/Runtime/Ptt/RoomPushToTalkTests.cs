using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.EventSystem;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    public sealed class RoomPushToTalkTests
    {
        private GameObject _object;
        private ConvaiRoomManager _room;
        private PttTestRoom _fixture;

        [SetUp]
        public void SetUp()
        {
            _object = new GameObject("Room push-to-talk");
            _room = _object.AddComponent<ConvaiRoomManager>();
            var options = TurnTakingOptions.CreatePushToTalkDefault();
            _fixture = PttTestRoom.Connect(_room, options);
            _room.UpdateConnectedSessionTurnTakingState(options, TurnTakingOptionsResolver.ResolveFromSource(options));
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_object);

        [Test]
        public void PreparationVisitsEveryControllerAndUsesTheRegistrationSnapshot()
        {
            var calls = new List<string>();
            RecordingPttController second = null, added = null;
            RecordingPttController first = RecordingPttController.Register(_room, (_, reason) =>
            {
                calls.Add("first:" + reason);
                _room.PushToTalk.UnregisterController(second);
                added ??= RecordingPttController.Register(_room, (_, nextReason) => { calls.Add("added:" + nextReason); return true; });
                return false;
            });
            second = RecordingPttController.Register(_room, (_, reason) => { calls.Add("second:" + reason); return true; });
            _room.PushToTalk.RegisterController(first);

            Assert.That(_room.PushToTalk.PrepareControllersForDisconnect(), Is.False);
            Assert.That(calls, Is.EqualTo(new[] { "first:explicit-disconnect", "second:explicit-disconnect" }));
            calls.Clear();
            Assert.That(_room.PushToTalk.PrepareControllersForDisconnect(), Is.False);
            Assert.That(calls, Is.EqualTo(new[] { "first:explicit-disconnect", "added:explicit-disconnect" }));
        }

        [Test]
        public void RoutingAndHoldKeepTheirArgumentsAndTargetCommitWaitsForConfirmation()
        {
            var calls = new List<string>();
            RecordingPttController controller = RecordingPttController.Register(_room,
                (_, reason) => { calls.Add("prepare:" + reason); return true; });
            controller.Routing = (reason, preserves) => calls.Add("route:" + reason + ":" + preserves);
            controller.Commit = reason => calls.Add("commit:" + reason);

            _room.PushToTalk.PrepareControllersForConversationTargetRouting(false);
            _room.PushToTalk.PrepareControllersForPlayerSpeechHold();
            _room.PushToTalk.PrepareControllersForMicrophoneAllowedChange();
            Assert.That(calls, Is.EqualTo(new[]
            {
                "route:conversation-target-routing:False", "prepare:conversation-target-routing",
                "route:player-speech-hold:True", "prepare:player-speech-hold", "prepare:microphone-allowed-changed"
            }));
            _room.PushToTalk.CommitControllersForConversationTargetChange();
            Assert.That(calls.Last(), Is.EqualTo("commit:conversation-target-confirmed"));

            var handsFree = TurnTakingOptions.CreateHandsFreeDefault();
            _room.UpdateConnectedSessionTurnTakingState(handsFree, TurnTakingOptionsResolver.ResolveFromSource(handsFree));
            calls.Clear();
            _room.PushToTalk.PrepareControllersForPlayerSpeechHold();
            _room.PushToTalk.CommitControllersForConversationTargetChange();
            _room.PushToTalk.PrepareControllersForMicrophoneAllowedChange();
            Assert.That(calls, Is.EqualTo(new[] { "prepare:microphone-allowed-changed" }));
        }

        [Test]
        public void RoutingHoldAndMicrophoneChangePrepareEveryControllerAfterOneRefuses_AndWarnOnceEach()
        {
            var logger = new TestLogger();
            _fixture.Host.Log = logger;
            var calls = new List<string>();
            RecordingPttController.Register(_room, (_, reason) => { calls.Add("first:" + reason); return false; });
            RecordingPttController.Register(_room, (_, reason) => { calls.Add("second:" + reason); return true; });

            _room.PushToTalk.PrepareControllersForConversationTargetRouting(preservesCurrentTurnBoundary: true);
            _room.PushToTalk.PrepareControllersForPlayerSpeechHold();
            _room.PushToTalk.PrepareControllersForMicrophoneAllowedChange();

            Assert.That(calls, Is.EqualTo(new[]
            {
                "first:conversation-target-routing", "second:conversation-target-routing",
                "first:player-speech-hold", "second:player-speech-hold",
                "first:microphone-allowed-changed", "second:microphone-allowed-changed"
            }));
            Assert.That(logger.Entries.Select(entry => $"{entry.Level}|{entry.Category}|{entry.Message}"), Is.EqualTo(new[]
            {
                "Warning|SDK|Push-to-talk capture could not close cleanly before conversation routing. " +
                "The microphone remains force-muted for the routing window.",
                "Warning|SDK|Push-to-talk capture could not close cleanly before the player's speech was held. " +
                "The microphone remains force-muted for the hold.",
                "Warning|SDK|Push-to-talk capture could not close cleanly when the microphone setting changed. " +
                "A forbidden microphone is unpublished regardless."
            }));
        }

        [TestCase((int)CaptureDrainMode.Untracked, true, false)]
        [TestCase((int)CaptureDrainMode.ReleaseTail, false, false)]
        [TestCase((int)CaptureDrainMode.SenderDrain, false, true)]
        public async Task PressAndReleaseUseTheCurrentCaptureCapability(int mode, bool starts, bool drains)
        {
            _fixture.Host.DrainMode = (CaptureDrainMode)mode;
            int tail = _room.CurrentResolvedTurnTakingOptions.ReleaseTailMs;
            _fixture.Reset(delay: (ms, ct) => ms == tail ? Task.CompletedTask : Task.Delay(Timeout.Infinite, ct));
            _fixture.Host.Calls.Clear();

            Assert.That(_fixture.Press(), Is.True);
            PttCommitResult result = await _fixture.ReleaseAsync();

            Assert.That(result.Status, Is.EqualTo(PttCommitStatus.Committed));
            Assert.That(_fixture.Host.Calls.Contains("start"), Is.EqualTo(starts));
            Assert.That(_fixture.Host.Calls.Contains("drain"), Is.EqualTo(drains));
            Assert.That(_fixture.Host.Calls.Contains("mute:True"), Is.EqualTo(!drains));
            Assert.That(_fixture.Host.Calls, Does.Not.Contain("stop"));
        }

        [Test]
        public void CaptureFailureCleansUpBeforeReportingErrorAndResetPreservesTheErrorNotification()
        {
            _fixture.Host.DrainMode = CaptureDrainMode.Untracked;
            _fixture.Host.StartFailure = new InvalidOperationException("no microphone");
            _fixture.Host.Calls.Clear();
            var states = new List<PttState>();
            string[] cleanupAtError = null;
            _room.PttStateChanged += state =>
            {
                states.Add(state);
                if (state == PttState.Error) cleanupAtError = _fixture.Host.Calls.ToArray();
            };

            Assert.That(_fixture.Press(), Is.False);
            Assert.That(cleanupAtError, Is.EqualTo(new[] { "mute:False", "start", "mute:True", "stop", "refresh-protection" }));
            Assert.That(_room.PttError, Is.EqualTo("ptt_capture_start_failed"));
            _room.PushToTalk.ResetPttSession();
            Assert.That(states, Is.EqualTo(new[] { PttState.Preparing, PttState.Error, PttState.Idle }));
            Assert.That(_room.PttError, Is.Empty);
        }
    }
}
