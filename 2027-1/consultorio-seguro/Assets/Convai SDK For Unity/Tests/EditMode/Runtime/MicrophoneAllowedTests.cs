using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Runtime;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     A text-only session: <see cref="LocalAudioPolicy.AllowMicrophone" /> and
    ///     <see cref="ConvaiRoomManager.SetMicrophoneAllowed" /> keep the SDK from opening the microphone,
    ///     so an application whose player has not granted microphone permission can still hold a typed
    ///     conversation.
    /// </summary>
    [TestFixture]
    public class MicrophoneAllowedTests
    {
        private readonly List<Object> _createdObjects = new();
        private readonly List<IDisposable> _disposables = new();

        [TearDown]
        public void TearDown()
        {
            foreach (Object created in _createdObjects)
                if (created != null)
                    Object.DestroyImmediate(created);
            _createdObjects.Clear();

            foreach (IDisposable disposable in _disposables)
                disposable.Dispose();
            _disposables.Clear();

            UnityScheduler.Shutdown();
        }

        #region Policy and resolution

        [Test]
        public void TheMicrophone_IsAllowedByDefault()
        {
            Assert.That(LocalAudioPolicy.CreateDefault().AllowMicrophone, Is.True);
            Assert.That(TurnTakingOptionsResolver.Resolve(null, null).MicrophoneAllowed, Is.True);
            Assert.That(ResolvedTurnTakingOptions.DefaultHandsFree.ShouldAutoStartMicrophoneAfterConnect, Is.True);
        }

        [Test]
        public void AllowMicrophone_SurvivesClone()
        {
            var policy = new LocalAudioPolicy { AllowMicrophone = false };

            Assert.That(policy.Clone().AllowMicrophone, Is.False);
        }

        [TestCase(ConversationInputMode.HandsFree)]
        [TestCase(ConversationInputMode.PushToTalk)]
        public void ATextOnlyPolicy_ResolvesAsNotAllowed_AndNeverOpensTheMicrophoneByItself(
            ConversationInputMode mode)
        {
            ResolvedTurnTakingOptions allowed = TurnTakingOptionsResolver.ResolveFromSource(Source(mode, true));
            ResolvedTurnTakingOptions textOnly = TurnTakingOptionsResolver.ResolveFromSource(Source(mode, false));

            Assert.That(allowed.ShouldAutoStartMicrophoneAfterConnect, Is.True,
                "Both default policies open the microphone after connecting when it is allowed.");
            Assert.That(textOnly.MicrophoneAllowed, Is.False);
            Assert.That(textOnly.ShouldAutoStartMicrophoneAfterConnect, Is.False);
            Assert.That(textOnly.Mode, Is.EqualTo(mode), "The mode is kept for when the microphone is allowed.");
        }

        [Test]
        public void WithMicrophoneAllowed_ChangesThatAnswerAndNothingElse()
        {
            var original = new ResolvedTurnTakingOptions(
                ConversationInputMode.PushToTalk,
                new SmartTurnSettings { StopSecs = 1.5f, PreSpeechMs = 20, MaxDurationSecs = 4f },
                true,
                true,
                PushToTalkMicStartupMode.PrewarmMuted,
                false,
                false,
                1234,
                321,
                true,
                false,
                0.2f,
                ClientBargeInMode.Silero,
                false,
                true);

            ResolvedTurnTakingOptions changed = original.WithMicrophoneAllowed(false);

            Assert.That(changed.MicrophoneAllowed, Is.False);
            Assert.That(original.MicrophoneAllowed, Is.True, "The original is immutable.");
            Assert.That(original.WithMicrophoneAllowed(true), Is.SameAs(original));

            int compared = 0;
            foreach (PropertyInfo property in typeof(ResolvedTurnTakingOptions).GetProperties(
                         BindingFlags.Instance | BindingFlags.Public))
            {
                if (property.Name is nameof(ResolvedTurnTakingOptions.MicrophoneAllowed)
                    or nameof(ResolvedTurnTakingOptions.ShouldAutoStartMicrophoneAfterConnect))
                    continue;

                object before = property.GetValue(original);
                object after = property.GetValue(changed);
                if (property.PropertyType == typeof(SmartTurnSettings))
                {
                    before = JsonUtility.ToJson(before);
                    after = JsonUtility.ToJson(after);
                }

                Assert.That(after, Is.EqualTo(before), property.Name);
                compared++;
            }

            Assert.That(compared, Is.GreaterThanOrEqualTo(17), "Every other resolved value was compared.");
        }

        #endregion

        #region Publishing

        [Test]
        public async Task ATextOnlySession_ExplicitStartListening_FailsWithoutLookingForADevice()
        {
            AudioRig rig = CreateAudioRig(() => TextOnly(ConversationInputMode.HandsFree));

            ConvaiOperationException refusal = await AsyncTestDeadline.ThrowsWithinAsync<ConvaiOperationException>(
                rig.Adapter.StartListeningAsync(CancellationToken.None),
                "An explicit request for a microphone the session may not open is answered with a failure.");

            Assert.That(refusal.Code, Is.EqualTo(SessionErrorCodes.AudioMicNotAllowed));
            Assert.That(rig.Factory.DeviceQueries, Is.Zero, "Not even a device is looked for.");
            Assert.That(rig.Factory.Sources, Is.Empty);
            Assert.That(rig.Participant.PublishCount, Is.Zero);
        }

        [Test]
        public async Task AnAllowedSession_PublishesTheMicrophone()
        {
            AudioRig rig = CreateAudioRig(() => ResolvedTurnTakingOptions.DefaultHandsFree);

            await AsyncTestDeadline.WithinAsync(
                rig.Adapter.StartListeningAsync(CancellationToken.None),
                "An allowed session publishes its microphone.");

            Assert.That(rig.Factory.Sources, Has.Count.EqualTo(1));
            Assert.That(rig.Participant.PublishCount, Is.EqualTo(1));
            Assert.That(rig.Manager.IsPublishing, Is.True);
        }

        [Test]
        public async Task ATextOnlySession_AnInputModeSwitch_PublishesNothingAndDoesNotFail()
        {
            // SetConversationInputModeAsync publishes through this path; the switch itself must still work.
            AudioRig rig = CreateAudioRig(() => TextOnly(ConversationInputMode.HandsFree));

            await AsyncTestDeadline.WithinAsync(
                rig.Adapter.EnsurePublishedMicrophoneAsync(false, CancellationToken.None),
                "A mode switch in a text-only session skips the microphone without failing.");

            Assert.That(rig.Factory.DeviceQueries, Is.Zero);
            Assert.That(rig.Factory.Sources, Is.Empty);
            Assert.That(rig.Participant.PublishCount, Is.Zero);
        }

        [Test]
        public async Task ADeviceChange_WhileTextOnly_DoesNotReopenTheMicrophone()
        {
            bool allowed = true;
            AudioRig rig = CreateAudioRig(() => allowed
                ? ResolvedTurnTakingOptions.DefaultHandsFree
                : TextOnly(ConversationInputMode.HandsFree));
            await AsyncTestDeadline.WithinAsync(
                rig.Adapter.StartListeningAsync(CancellationToken.None), "The microphone opens.");

            // Positive control: with the microphone allowed, a device change republishes it.
            rig.Factory.Sources[0].Invalidate(MicrophoneSessionInvalidationReason.DeviceChanged);
            await rig.WaitForMicrophoneRecoveryAsync();
            Assert.That(rig.Factory.Sources, Has.Count.EqualTo(2), "An allowed session recovers its microphone.");

            // The session becomes text-only with the microphone still published, as it is for the moment
            // between the choice and the unpublish. A device change in that moment must open nothing.
            allowed = false;
            int deviceQueries = rig.Factory.DeviceQueries;
            rig.Factory.Sources[1].Invalidate(MicrophoneSessionInvalidationReason.DeviceChanged);
            await rig.WaitForMicrophoneRecoveryAsync();

            Assert.That(rig.Factory.Sources, Has.Count.EqualTo(2), "No new microphone was opened.");
            Assert.That(rig.Participant.PublishCount, Is.EqualTo(2));
            Assert.That(rig.Factory.DeviceQueries, Is.EqualTo(deviceQueries + 1),
                "Only the recovery's own device lookup ran; the publish stopped before looking for one.");
        }

        #endregion

        #region Room manager state

        [Test]
        public void WithNoSession_TheRoomReportsItsConfiguredPolicy()
        {
            ConvaiRoomManager room = CreateRoom();
            Assert.That(room.IsMicrophoneAllowed, Is.True, "The default policy allows the microphone.");

            TurnTakingOptions configured = Source(ConversationInputMode.HandsFree, false);
            SetField(room, "_turnTakingOptions", configured);

            Assert.That(room.IsMicrophoneAllowed, Is.False, "A text-only room says so before it connects.");
        }

        [Test]
        public void TheRoom_FollowsTheSessionPolicy_UntilToldOtherwise()
        {
            ConvaiRoomManager room = CreateRoom();
            Prepare(room, Source(ConversationInputMode.HandsFree, false));
            Assert.That(room.IsMicrophoneAllowed, Is.False, "The session's policy.");
            Assert.That(room.CurrentResolvedTurnTakingOptions.ShouldAutoStartMicrophoneAfterConnect, Is.False);

            room.SetMicrophoneAllowed(true);
            Assert.That(room.IsMicrophoneAllowed, Is.True, "Granted at runtime.");
            Assert.That(room.CurrentResolvedTurnTakingOptions.ShouldAutoStartMicrophoneAfterConnect, Is.True,
                "The automatic start reads the same answer, or allowing would never reopen the microphone.");

            room.SetMicrophoneAllowed(false);
            Assert.That(room.IsMicrophoneAllowed, Is.False);
            Assert.That(room.CurrentResolvedTurnTakingOptions.MicrophoneAllowed, Is.False);
        }

        [Test]
        public void ARuntimeChoice_EndsWithItsSession()
        {
            ConvaiRoomManager room = CreateRoom();
            TurnTakingOptions allowedPolicy = Source(ConversationInputMode.HandsFree, true);
            Prepare(room, allowedPolicy);
            room.SetMicrophoneAllowed(false);
            Assert.That(room.IsMicrophoneAllowed, Is.False);

            room.ConnectionRuntime.ClearActiveSessionTurnTakingState();
            Assert.That(room.IsMicrophoneAllowed, Is.True, "With no session the configured policy answers again.");

            Prepare(room, allowedPolicy);
            Assert.That(room.IsMicrophoneAllowed, Is.True, "The next session starts from its own policy.");
            Assert.That(room.CurrentResolvedTurnTakingOptions.ShouldAutoStartMicrophoneAfterConnect, Is.True);
        }

        [Test]
        public void AChoiceMadeBeforeConnecting_AppliesToTheSessionThatStartsNext()
        {
            ConvaiRoomManager room = CreateRoom();
            room.SetMicrophoneAllowed(false);
            Assert.That(room.IsMicrophoneAllowed, Is.False);

            TurnTakingOptions allowedPolicy = Source(ConversationInputMode.HandsFree, true);
            ResolvedTurnTakingOptions resolved = TurnTakingOptionsResolver.ResolveFromSource(allowedPolicy);
            room.PrepareSessionTurnTakingState(allowedPolicy, resolved);
            // The connection sets the resolved options once more right after preparing them.
            room.SetCurrentResolvedTurnTakingOptions(resolved);

            Assert.That(room.IsMicrophoneAllowed, Is.False);
            Assert.That(room.CurrentResolvedTurnTakingOptions.MicrophoneAllowed, Is.False);
            Assert.That(room.CurrentResolvedTurnTakingOptions.ShouldAutoStartMicrophoneAfterConnect, Is.False);
        }

        [Test]
        public void AChoiceMadeBeforeConnecting_IsStillThereAfterAFailedRoomIsCleared()
        {
            // Connecting from the error state first clears the failed session. The choice was made for the
            // session that has not started yet, and clearing a session that does not exist must not take it.
            ConvaiRoomManager room = CreateRoom();
            room.SetMicrophoneAllowed(false);

            room.ConnectionRuntime.ClearActiveSessionTurnTakingState();
            Assert.That(room.IsMicrophoneAllowed, Is.False);
            Assert.That(room.CurrentResolvedTurnTakingOptions.MicrophoneAllowed, Is.False,
                "What the room reports and what its gates read stay one answer.");

            Prepare(room, Source(ConversationInputMode.HandsFree, true));
            Assert.That(room.IsMicrophoneAllowed, Is.False);
            Assert.That(room.CurrentResolvedTurnTakingOptions.ShouldAutoStartMicrophoneAfterConnect, Is.False);

            room.ConnectionRuntime.ClearActiveSessionTurnTakingState();
            Assert.That(room.IsMicrophoneAllowed, Is.True, "It ends with the session it was made for.");
        }

        [TestCase(ConversationInputMode.HandsFree, ConversationInputMode.PushToTalk)]
        [TestCase(ConversationInputMode.PushToTalk, ConversationInputMode.HandsFree)]
        public void ARuntimeChoice_SurvivesAnInputModeSwitch(ConversationInputMode from, ConversationInputMode to)
        {
            // Allowed at runtime in a session whose policy is text-only: the switch re-resolves the options
            // from that policy, and must not take the microphone away again.
            ConvaiRoomManager room = CreateRoom();
            Prepare(room, Source(from, false));
            room.SetMicrophoneAllowed(true);

            TurnTakingOptions switched = Source(to, false);
            room.UpdateConnectedSessionTurnTakingState(switched, TurnTakingOptionsResolver.ResolveFromSource(switched));

            Assert.That(room.ActiveConversationInputMode, Is.EqualTo(to));
            Assert.That(room.IsMicrophoneAllowed, Is.True);
            Assert.That(room.CurrentResolvedTurnTakingOptions.ShouldAutoStartMicrophoneAfterConnect, Is.True);

            // And the other way round: forbidden at runtime in a session whose policy allows it.
            room.SetMicrophoneAllowed(false);
            TurnTakingOptions back = Source(from, true);
            room.UpdateConnectedSessionTurnTakingState(back, TurnTakingOptionsResolver.ResolveFromSource(back));

            Assert.That(room.ActiveConversationInputMode, Is.EqualTo(from));
            Assert.That(room.IsMicrophoneAllowed, Is.False);
            Assert.That(room.CurrentResolvedTurnTakingOptions.ShouldAutoStartMicrophoneAfterConnect, Is.False);
        }

        [Test]
        public void MicrophoneAllowedChanged_IsRaisedOnceForEachChangeOfTheAnswer()
        {
            ConvaiRoomManager room = CreateRoom();
            var changes = new List<bool>();
            room.MicrophoneAllowedChanged += changes.Add;

            Prepare(room, Source(ConversationInputMode.HandsFree, false));
            Assert.That(changes, Is.EqualTo(new[] { false }), "A session that starts text-only says so.");

            room.SetMicrophoneAllowed(false);
            Assert.That(changes, Is.EqualTo(new[] { false }), "Repeating the answer in force raises nothing.");

            room.SetMicrophoneAllowed(true);
            Assert.That(changes, Is.EqualTo(new[] { false, true }));

            room.ConnectionRuntime.ClearActiveSessionTurnTakingState();
            Assert.That(changes, Is.EqualTo(new[] { false, true }),
                "The session ended on the answer the configured policy gives as well.");

            Prepare(room, Source(ConversationInputMode.HandsFree, true));
            room.SetMicrophoneAllowed(false);
            room.ConnectionRuntime.ClearActiveSessionTurnTakingState();
            Assert.That(changes, Is.EqualTo(new[] { false, true, false, true }),
                "A choice that ends with its session is reported as a change.");
        }

        #endregion

        #region Room manager microphone

        [Test]
        public async Task ForbiddingWhileConnected_StopsListeningAndUnpublishesTheMicrophone()
        {
            RoomRig rig = CreateRoomRig(Source(ConversationInputMode.HandsFree, true));
            await AsyncTestDeadline.WithinAsync(rig.Room.StartListeningAsync().AsTask(), "The microphone opens.");
            Assert.That(rig.Audio.Manager.IsPublishing, Is.True);
            Assert.That(rig.Room.IsListening, Is.True);

            rig.Room.SetMicrophoneAllowed(false);
            await AsyncTestDeadline.WaitUntilAsync(() => !rig.Audio.Manager.IsPublishing, because: "The microphone is unpublished.");

            Assert.That(rig.Audio.Participant.UnpublishCount, Is.EqualTo(1));
            Assert.That(rig.Audio.Factory.Sources[0].DisposeCount, Is.EqualTo(1), "The capture device is released.");
            Assert.That(rig.Room.IsListening, Is.False);

            ConvaiOperationException refusal = await AsyncTestDeadline.ThrowsWithinAsync<ConvaiOperationException>(
                rig.Room.StartListeningAsync().AsTask(),
                "Starting to listen in a text-only session fails instead of opening the microphone.");
            Assert.That(refusal.Code, Is.EqualTo(SessionErrorCodes.AudioMicNotAllowed));
            Assert.That(rig.Room.IsListening, Is.False, "A refused start must not report listening.");
            Assert.That(rig.Audio.Factory.Sources, Has.Count.EqualTo(1), "No second microphone was opened.");
        }

        [Test]
        public async Task AllowingWhileConnected_ReopensTheMicrophoneTheWayConnectingDoes()
        {
            RoomRig rig = CreateRoomRig(Source(ConversationInputMode.HandsFree, false));

            // Control: while the session is text-only, the automatic start opens nothing.
            RunAutoStartMicrophone(rig.Room);
            Assert.That(rig.Audio.Factory.Sources, Is.Empty);
            Assert.That(rig.Audio.Factory.DeviceQueries, Is.Zero);

            rig.Room.SetMicrophoneAllowed(true);
            Assert.That(GetField<bool>(rig.Room, "_autoStartMicrophonePending"), Is.True,
                "Allowing the microphone on a connected session schedules its automatic start.");

            // An EditMode run has no player loop to resume the scheduled coroutine, so it is stopped and
            // the same request is run to its end here.
            rig.Room.StopAllCoroutines();
            RunAutoStartMicrophone(rig.Room);
            await AsyncTestDeadline.WaitUntilAsync(() => rig.Audio.Manager.IsPublishing, because: "The microphone is published.");

            Assert.That(rig.Audio.Factory.Sources, Has.Count.EqualTo(1));
            Assert.That(rig.Audio.Participant.PublishCount, Is.EqualTo(1));
        }

        [Test]
        public void AllowingWhileNotConnected_SchedulesNoMicrophoneStart()
        {
            RoomRig rig = CreateRoomRig(Source(ConversationInputMode.HandsFree, false));
            rig.Controller.IsConnectedToRoom = false;

            rig.Room.SetMicrophoneAllowed(true);

            Assert.That(GetField<bool>(rig.Room, "_autoStartMicrophonePending"), Is.False,
                "Connecting starts the microphone itself once the session is up.");
        }

        [Test]
        public void EnableAudioAndStartListening_InATextOnlySession_DoesNotAskForTheMicrophone()
        {
            // The WebGL scene click that unlocks the character's voice goes through this call.
            ConvaiRoomManager room = CreateRoom();
            var requests = new RecordingAudioRuntimeAdapter();
            SetField(room, "_audioRuntime", requests);
            Prepare(room, Source(ConversationInputMode.HandsFree, false));

            room.EnableAudioAndStartListening();
            Assert.That(requests.StartRequests, Is.Zero);

            room.SetMicrophoneAllowed(true);
            room.EnableAudioAndStartListening();
            Assert.That(requests.StartRequests, Is.EqualTo(1), "An allowed session still starts the microphone.");
        }

        [Test]
        public async Task ForbiddingDuringACorrelatedPushToTalkRelease_StopsListeningOnlyAfterItsDrain()
        {
            // The release drains the capture it ends. A stop that ran first would take the source from under
            // the drain and leave push-to-talk in an error only a reconnect clears.
            ConvaiRoomManager room = CreateRoom();
            var requests = new RecordingAudioRuntimeAdapter();
            SetField(room, "_audioRuntime", requests);
            Prepare(room, Source(ConversationInputMode.PushToTalk, true));
            var drained = new TaskCompletionSource<bool>();
            PttTestRoom release = PttTestRoom.Connect(room, null);
            release.Host.Drain = ct => drained.Task;
            Assert.That(release.Press(), Is.True);

            room.SetMicrophoneAllowed(false);
            await AsyncTestDeadline.WaitUntilAsync(() => release.State == PttState.Draining, because: "The held press is released.");
            for (int i = 0; i < 50; i++) await Task.Yield();
            Assert.That(requests.StopRequests, Is.Zero, "The stop waits for the drain.");

            drained.SetResult(true);
            await AsyncTestDeadline.WaitUntilAsync(() => requests.StopRequests == 1, because: "Listening stops once the capture has drained.");
            Assert.That(release.State, Is.Not.EqualTo(PttState.Error));
        }

        [Test]
        public async Task AllowingAgainBeforeAReleaseHasCommitted_DoesNotCloseTheReopenedMicrophone()
        {
            ConvaiRoomManager room = CreateRoom();
            var requests = new RecordingAudioRuntimeAdapter();
            SetField(room, "_audioRuntime", requests);
            Prepare(room, Source(ConversationInputMode.PushToTalk, true));
            var drained = new TaskCompletionSource<bool>();
            PttTestRoom release = PttTestRoom.Connect(room, null);
            release.Host.Drain = ct => drained.Task;
            Assert.That(release.Press(), Is.True);

            room.SetMicrophoneAllowed(false);
            await AsyncTestDeadline.WaitUntilAsync(() => release.State == PttState.Draining, because: "The held press is released.");
            room.SetMicrophoneAllowed(true);
            drained.SetResult(true);
            await AsyncTestDeadline.WaitUntilAsync(() => !release.IsBusy, because: "The release finishes.");
            for (int i = 0; i < 50; i++) await Task.Yield();

            Assert.That(requests.StopRequests, Is.Zero,
                "The stop that waited for the release belongs to an answer that no longer holds.");
        }

        [TestCase(SessionState.Connecting, false)]
        [TestCase(SessionState.Reconnecting, false)]
        [TestCase(SessionState.Connected, false)]
        [TestCase(SessionState.Connecting, true)]
        public async Task HandsFreeAutoStart_RestoresThePlayersMuteAfterAConnectionBoundary(
            SessionState stateAtStart, bool playerMuted)
        {
            RoomRig rig = CreateRoomRigAtConnectionBoundary(ConversationInputMode.HandsFree, stateAtStart, playerMuted);

            RunAutoStartMicrophone(rig.Room);
            await AsyncTestDeadline.WaitUntilAsync(() => rig.Audio.Manager.IsPublishing,
                because: "The new connection publishes a microphone.");

            Assert.That(rig.Audio.Factory.Sources, Has.Count.EqualTo(1));
            Assert.That(rig.Audio.Manager.IsMicMuted, Is.EqualTo(playerMuted));
            Assert.That(rig.Audio.Factory.Sources[0].IsMuted, Is.EqualTo(playerMuted),
                "The new microphone must carry the player's choice, not the prior connection's teardown mute.");
        }

        [Test]
        public async Task HandsFreeAutoStart_KeepsAnExistingSpeechHoldUntilReleased()
        {
            RoomRig rig = CreateRoomRigAtConnectionBoundary(
                ConversationInputMode.HandsFree, SessionState.Connecting, playerMuted: false);

            using (rig.Room.HoldPlayerSpeech())
            {
                RunAutoStartMicrophone(rig.Room);
                await AsyncTestDeadline.WaitUntilAsync(() => rig.Audio.Manager.IsPublishing,
                    because: "The new connection publishes a microphone under the hold.");
                Assert.That(rig.Audio.Factory.Sources[0].IsMuted, Is.True);
            }

            Assert.That(rig.Audio.Factory.Sources[0].IsMuted, Is.False,
                "Releasing the hold restores the previously unmuted preference.");
        }

        [Test]
        public async Task PushToTalkAutoStart_StillPrewarmsMutedAfterAConnectionBoundary()
        {
            RoomRig rig = CreateRoomRigAtConnectionBoundary(
                ConversationInputMode.PushToTalk, SessionState.Connecting, playerMuted: false);

            RunAutoStartMicrophone(rig.Room);
            await AsyncTestDeadline.WaitUntilAsync(() => rig.Audio.Manager.IsPublishing,
                because: "Prewarmed push-to-talk publishes a muted microphone.");

            Assert.That(rig.Audio.Factory.Sources[0].IsMuted, Is.True);
        }

        [TestCase(SessionState.Connected, false)]
        [TestCase(SessionState.Disconnecting, true)]
        public async Task ListeningStart_DoesNotReapplyUnmutedIntentWithoutAnActiveTransport(
            SessionState stateAtStart, bool transportConnected)
        {
            RoomRig rig = CreateRoomRigAtConnectionBoundary(
                ConversationInputMode.HandsFree, stateAtStart, playerMuted: false);
            rig.Controller.IsConnectedToRoom = transportConnected;
            var transport = new RecordingAudioRuntimeAdapter();
            transport.SetMicMuted(true);
            SetField(rig.Room, "_audioRuntime", transport);

            await AsyncTestDeadline.WithinAsync(rig.Room.StartListeningAsync().AsTask(),
                "The listening start reaches the audio adapter.");

            Assert.That(transport.StartRequests, Is.EqualTo(1));
            Assert.That(transport.IsMicMuted, Is.True, "Startup must not undo the old connection's teardown mute.");
        }

        [Test]
        public async Task ForbiddingThenAllowing_AfterTheAutomaticStartHadCompleted_StartsTheMicrophoneAgain()
        {
            RoomRig rig = CreateRoomRig(Source(ConversationInputMode.HandsFree, true));
            RunAutoStartMicrophone(rig.Room);
            await AsyncTestDeadline.WaitUntilAsync(() => rig.Audio.Manager.IsPublishing, because: "Connecting opens the microphone.");
            Assert.That(GetField<bool>(rig.Room, "_autoStartMicrophoneCompleted"), Is.True);

            rig.Room.SetMicrophoneAllowed(false);
            await AsyncTestDeadline.WaitUntilAsync(() => !rig.Audio.Manager.IsPublishing, because: "Forbidding closes it.");

            rig.Room.SetMicrophoneAllowed(true);
            Assert.That(GetField<bool>(rig.Room, "_autoStartMicrophonePending"), Is.True,
                "A start that already ran for this connection must not stop the next one from being scheduled.");
            rig.Room.StopAllCoroutines();
            RunAutoStartMicrophone(rig.Room);
            await AsyncTestDeadline.WaitUntilAsync(() => rig.Audio.Manager.IsPublishing, because: "Allowing opens it again.");
            Assert.That(rig.Audio.Factory.Sources, Has.Count.EqualTo(2));
        }

        [Test]
        public async Task APushToTalkControllerThatFails_DoesNotKeepTheForbiddenMicrophoneOpen()
        {
            ConvaiRoomManager room = CreateRoom();
            var requests = new RecordingAudioRuntimeAdapter();
            SetField(room, "_audioRuntime", requests);
            Prepare(room, Source(ConversationInputMode.HandsFree, true));
            RecordingPttController.Register(room, (_, _) => throw new InvalidOperationException("controller failed"));
            var changes = new List<bool>();
            room.MicrophoneAllowedChanged += changes.Add;

            Assert.DoesNotThrow(() => room.SetMicrophoneAllowed(false));

            await AsyncTestDeadline.WaitUntilAsync(() => requests.StopRequests == 1, because: "Listening still stops.");
            Assert.That(changes, Is.EqualTo(new[] { false }), "The change is still announced.");
        }

        [Test]
        public async Task ATextOnlySession_SwitchesItsInputMode_WithoutAskingForTheMicrophone()
        {
            ConvaiRoomManager room = CreateRoom();
            var requests = new RecordingAudioRuntimeAdapter();
            SetField(room, "_audioRuntime", requests);
            room.BindConnection(new TestRoomController(null));
            var stateMachine = new SessionStateMachine(new FakeEventHub());
            Assert.That(stateMachine.TryTransition(SessionState.Connecting), Is.True);
            Assert.That(stateMachine.TryTransition(SessionState.Connected), Is.True);
            room.InjectDependencies(TestRoomManagerDependencies.Create(new FakeEventHub(), sessionStateMachine: stateMachine));
            room.BindConnection(new TestRoomController(null));
            SetField(room, "_audioRuntime", requests);
            TurnTakingOptions source = Source(ConversationInputMode.PushToTalk, false);
            room.UpdateConnectedSessionTurnTakingState(source, TurnTakingOptionsResolver.ResolveFromSource(source));
            room.ConversationInputModeSetMicMutedOverrideForTests = _ => { };
            room.ConversationInputModeForceStopOverrideForTests = () => true;
            room.ConversationInputModeSetSttMutedOverrideForTests = _ => true;

            await AsyncTestDeadline.WithinAsync(
                room.SetConversationInputModeAsync(ConversationInputMode.HandsFree).AsTask(),
                "The input mode of a text-only session can be switched.");

            Assert.That(room.ActiveConversationInputMode, Is.EqualTo(ConversationInputMode.HandsFree));
            Assert.That(room.IsMicrophoneAllowed, Is.False);
            Assert.That(requests.StartRequests, Is.Zero, "The switch did not ask for the microphone.");
        }

        [Test]
        public async Task AStartRefusedBecauseTheSessionBecameTextOnly_IsNotLoggedAsAnError()
        {
            // An automatic start that was already under way when the microphone was forbidden is refused.
            // That is the application's own choice taking effect, not a failure to report.
            RoomRig rig = CreateRoomRig(Source(ConversationInputMode.HandsFree, true));
            var requests = new RecordingAudioRuntimeAdapter();
            SetField(rig.Room, "_audioRuntime", requests);
            var log = new TestLogSink();
            Convai.Runtime.Logging.ConvaiLogger.RegisterSink(log);
            // The control failure is an error on purpose; the sink above asserts on it.
            QuietConsole quiet = QuietConsole.HideAll();
            try
            {
                // Control: any other failure of the automatic start is an error, and is seen by this sink.
                requests.StartFault = new InvalidOperationException("no device");
                RunAutoStartMicrophone(rig.Room);
                int controlYields = 0;
                for (; controlYields < 1000 && StartFailures(log) != 1; controlYields++)
                    await Task.Yield();
                Assert.That(StartFailures(log), Is.EqualTo(1), "A real failure is reported.");

                InvokePrivate(rig.Room, "ResetAutoStartMicrophoneState");
                requests.StartFault = new ConvaiOperationException(SessionErrorCodes.AudioMicNotAllowed, "text-only");
                RunAutoStartMicrophone(rig.Room);
                Assert.That(requests.StartRequests, Is.EqualTo(2), "The second start ran and was refused.");
                // The refusal takes the same path as the control, so twice the control's wait is enough
                // for an error it logged to have arrived.
                for (int i = 0; i < controlYields * 2 + 2; i++) await Task.Yield();

                Assert.That(StartFailures(log), Is.EqualTo(1), "The refusal added no error.");
            }
            finally
            {
                quiet.Dispose();
                Convai.Runtime.Logging.ConvaiLogger.UnregisterSink(log);
            }
        }

        private static int StartFailures(TestLogSink log)
        {
            int count = 0;
            foreach (Convai.Domain.Logging.LogEntry entry in log.Entries.ToArray())
                if (entry.Level == Convai.Domain.Logging.LogLevel.Error &&
                    entry.Message.Contains("StartListeningAsync failed"))
                    count++;
            return count;
        }

        // The release's timeouts never run out, so a slow editor cannot fail the press while the test holds its drain.
        private static Task NoTimeout(int milliseconds, CancellationToken token) =>
            Task.Delay(Timeout.Infinite, token);

        #endregion

        #region Transport provider

        [Test]
        public void TheRoom_AnswersItsTransportProvider_UntilItIsDestroyed()
        {
            ConvaiRoomManager room = CreateRoom();
            var provider = new GatedTransportProvider();
            room.InjectDependencies(Dependencies(provider));
            Func<bool> ask = provider.MicrophoneAllowedProvider;
            Assert.That(ask, Is.Not.Null, "The room tells its provider's transports whether they may open the microphone.");

            Prepare(room, Source(ConversationInputMode.HandsFree, false));
            Assert.That(ask(), Is.False);
            room.SetMicrophoneAllowed(true);
            Assert.That(ask(), Is.True);

            InvokePrivate(room, "OnDestroy");
            Assert.That(provider.MicrophoneAllowedProvider, Is.Null,
                "A provider outlives the room and must not keep asking a destroyed one.");
        }

        [Test]
        public async Task Forbidding_AlsoClosesAMicrophoneTheTransportOpenedItself()
        {
            // In a browser the room's microphone is one publication with the WebGL transport's own session, and
            // the room's own stop only mutes it; the gate is what releases the capture.
            ConvaiRoomManager room = CreateRoom();
            var provider = new GatedTransportProvider();
            room.InjectDependencies(Dependencies(provider));
            Prepare(room, Source(ConversationInputMode.HandsFree, true));

            room.SetMicrophoneAllowed(true);
            Assert.That(provider.CloseRequests, Is.Zero);

            room.SetMicrophoneAllowed(false);
            await AsyncTestDeadline.WaitUntilAsync(() => provider.CloseRequests == 1, because: "The transport's microphone is closed too.");
        }

        [Test]
        public void TheRoomsMicrophoneOff_IsAFloorThatConnectOptionsCannotRaise()
        {
            // Connect options replace the room's turn-taking settings as a whole and carry defaults even when
            // the caller only named the player. That must not give a text-only room its microphone back.
            TurnTakingOptions roomOff = Source(ConversationInputMode.PushToTalk, false);
            var namedPlayerOnly = new RoomSessionConnectOptions { EndUserName = "Ada" };

            TurnTakingOptions source = TurnTakingOptionsResolver.ResolveSourceOptions(roomOff, namedPlayerOnly);

            Assert.That(source.LocalAudioPolicy.AllowMicrophone, Is.False,
                "The session's source options carry it, so an input mode switch keeps it.");
            Assert.That(source.Mode, Is.EqualTo(ConversationInputMode.HandsFree),
                "Every other setting still comes from the connect options, as before.");
            Assert.That(TurnTakingOptionsResolver.Resolve(roomOff, namedPlayerOnly).MicrophoneAllowed, Is.False);
            Assert.That(namedPlayerOnly.TurnTaking.LocalAudioPolicy.AllowMicrophone, Is.True,
                "The caller's options are not changed.");

            TurnTakingOptions roomOn = Source(ConversationInputMode.HandsFree, true);
            var connectOff = new RoomSessionConnectOptions { TurnTaking = Source(ConversationInputMode.HandsFree, false) };
            Assert.That(TurnTakingOptionsResolver.Resolve(roomOn, connectOff).MicrophoneAllowed, Is.False,
                "Connect options can still turn it off for one session.");
            Assert.That(TurnTakingOptionsResolver.Resolve(roomOn, namedPlayerOnly).MicrophoneAllowed, Is.True);
            Assert.That(TurnTakingOptionsResolver.Resolve(roomOff, null).MicrophoneAllowed, Is.False);
        }

        [Test]
        public void ARoomWithTheMicrophoneOff_IsOpenedByTheRuntimeChoice_NotByConnectOptions()
        {
            ConvaiRoomManager room = CreateRoom();
            TurnTakingOptions roomOff = Source(ConversationInputMode.HandsFree, false);
            TurnTakingOptions source = TurnTakingOptionsResolver.ResolveSourceOptions(
                roomOff, new RoomSessionConnectOptions { TurnTaking = Source(ConversationInputMode.HandsFree, true) });
            Prepare(room, source);
            Assert.That(room.IsMicrophoneAllowed, Is.False);

            room.SetMicrophoneAllowed(true);

            Assert.That(room.IsMicrophoneAllowed, Is.True);
            Assert.That(room.CurrentResolvedTurnTakingOptions.ShouldAutoStartMicrophoneAfterConnect, Is.True);
        }

        [Test]
        public void ADestroyedRoom_LeavesAnotherRoomsAnswerInPlace()
        {
            var provider = new GatedTransportProvider();
            ConvaiRoomManager first = CreateRoom();
            first.InjectDependencies(Dependencies(provider));
            ConvaiRoomManager second = CreateRoom();
            second.InjectDependencies(Dependencies(provider));
            Func<bool> secondsAnswer = provider.MicrophoneAllowedProvider;

            InvokePrivate(first, "OnDestroy");

            Assert.That(provider.MicrophoneAllowedProvider, Is.SameAs(secondsAnswer));
        }

        #endregion

        #region Helpers

        private static TurnTakingOptions Source(ConversationInputMode mode, bool allowMicrophone)
        {
            TurnTakingOptions options = mode == ConversationInputMode.HandsFree
                ? TurnTakingOptions.CreateHandsFreeDefault()
                : TurnTakingOptions.CreatePushToTalkDefault();
            options.LocalAudioPolicy.AllowMicrophone = allowMicrophone;
            return options;
        }

        private static ResolvedTurnTakingOptions TextOnly(ConversationInputMode mode) =>
            TurnTakingOptionsResolver.ResolveFromSource(Source(mode, false));

        private static ConvaiRoomManagerDependencies Dependencies(ITransportProvider provider) =>
            TestRoomManagerDependencies.Create(new FakeEventHub(), transportProvider: provider);

        private static void Prepare(ConvaiRoomManager room, TurnTakingOptions source) =>
            room.PrepareSessionTurnTakingState(source, TurnTakingOptionsResolver.ResolveFromSource(source));

        private ConvaiRoomManager CreateRoom()
        {
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            return go.AddComponent<ConvaiRoomManager>();
        }

        private AudioRig CreateAudioRig(Func<ResolvedTurnTakingOptions> options, TestRoomController controller = null)
        {
            _ = UnityScheduler.Instance;
            var rig = new AudioRig(options, controller ?? new TestRoomController(null));
            _disposables.Add(rig.Manager);
            return rig;
        }

        // A bare manager composes no room, so what a connect would build is placed directly: a connected
        // controller, and the real audio adapter reading this room's resolved options.
        private RoomRig CreateRoomRig(TurnTakingOptions source, IConvaiRoomManagerDependencies dependencies = null)
        {
            ConvaiRoomManager room = CreateRoom();
            if (dependencies != null)
                room.InjectDependencies(dependencies);
            var controller = new TestRoomController(null);
            AudioRig audio = CreateAudioRig(() => room.CurrentResolvedTurnTakingOptions, controller);
            room.BindConnection(controller);
            SetField(room, "_audioRuntime", audio.Adapter);
            Prepare(room, source);
            return new RoomRig(room, controller, audio);
        }

        private RoomRig CreateRoomRigAtConnectionBoundary(
            ConversationInputMode mode, SessionState stateAtStart, bool playerMuted)
        {
            var events = new FakeEventHub();
            var stateMachine = new SessionStateMachine(events);
            Assert.That(stateMachine.TryTransition(SessionState.Connecting), Is.True);
            if (stateAtStart != SessionState.Connecting)
                Assert.That(stateMachine.TryTransition(SessionState.Connected), Is.True);
            if (stateAtStart == SessionState.Reconnecting)
                Assert.That(stateMachine.TryTransition(SessionState.Reconnecting), Is.True);
            if (stateAtStart == SessionState.Disconnecting)
                Assert.That(stateMachine.TryTransition(SessionState.Disconnecting), Is.True);

            RoomRig rig = CreateRoomRig(Source(mode, true),
                TestRoomManagerDependencies.Create(events, sessionStateMachine: stateMachine));
            Assert.That(rig.Room.CurrentState, Is.EqualTo(stateAtStart));
            Assert.That(rig.Room.IsConnected, Is.True);

            rig.Room.SetMicMuted(playerMuted);
            rig.Audio.Manager.ResetForConnectionBoundary();
            InvokePrivate(rig.Room, "ResetConversationTargetRoutingState");
            Assert.That(rig.Audio.Manager.IsMicMuted, Is.True, "Teardown leaves the transport muted.");
            return rig;
        }

        /// <summary>
        ///     Runs the room's automatic microphone start for its current request to the end, the way the
        ///     player loop would. No character has to become ready in a room with no multi-character session.
        /// </summary>
        private static void RunAutoStartMicrophone(ConvaiRoomManager room)
        {
            MethodInfo method = typeof(ConvaiRoomManager).GetMethod("AutoStartMicrophoneCoroutine",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, "ConvaiRoomManager no longer starts its microphone in this coroutine.");
            var routine = (IEnumerator)method.Invoke(room,
                new object[] { GetField<int>(room, "_autoStartMicrophoneRequestId") });

            int steps = 0;
            while (routine.MoveNext())
                Assert.That(++steps, Is.LessThan(100), "The automatic microphone start is waiting for something.");
        }

        private static void InvokePrivate(ConvaiRoomManager target, string methodName)
        {
            MethodInfo method = typeof(ConvaiRoomManager).GetMethod(methodName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, $"Missing private method {methodName}.");
            method.Invoke(target, null);
        }

        private static void SetField(ConvaiRoomManager target, string fieldName, object value) =>
            Field(fieldName).SetValue(target, value);

        private static T GetField<T>(ConvaiRoomManager target, string fieldName) =>
            (T)Field(fieldName).GetValue(target);

        private static FieldInfo Field(string fieldName)
        {
            FieldInfo field = typeof(ConvaiRoomManager).GetField(fieldName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"Missing private field {fieldName}.");
            return field;
        }

        private sealed class RoomRig
        {
            public RoomRig(ConvaiRoomManager room, TestRoomController controller, AudioRig audio)
            {
                Room = room;
                Controller = controller;
                Audio = audio;
            }

            public ConvaiRoomManager Room { get; }
            public TestRoomController Controller { get; }
            public AudioRig Audio { get; }
        }

        private sealed class AudioRig
        {
            public AudioRig(Func<ResolvedTurnTakingOptions> options, TestRoomController controller)
            {
                var room = new TestRoomFacade("room") { LocalParticipant = Participant };
                Manager = new AudioTrackManager(() => room, new MockAgentRegistry(), null);
                Adapter = new RoomAudioRuntimeAdapter(() => Manager, () => controller,
                    () => Factory, _ => { }, () => null,
                    options, () => null, () => null, () => null, () => null,
                    () => false, permissionService: new MockPermissionService());
            }

            public LocalParticipant Participant { get; } = new();
            public TestMicrophoneSourceFactory<Microphone> Factory { get; } = new(_ => new Microphone());
            public AudioTrackManager Manager { get; }
            public RoomAudioRuntimeAdapter Adapter { get; }

            /// <summary>
            ///     Returns once a recovery started by an invalidated microphone has finished: the recovery
            ///     holds the adapter's microphone gate, and this call takes the same gate after it.
            /// </summary>
            public Task WaitForMicrophoneRecoveryAsync() =>
                AsyncTestDeadline.WithinAsync(
                    Adapter.EnsurePublishedMicrophoneAsync(false, CancellationToken.None),
                    "The microphone recovery finishes.");
        }

        private sealed class Microphone : IMicrophoneSource
        {
            public int DisposeCount { get; private set; }
            public string Name => "Test microphone";
            public string DeviceName => Name;
            public int DeviceIndex => 0;
            public bool IsCapturing { get; private set; }
            public bool IsMuted { get; set; }
            public bool EnableAcousticEchoCancellation { get; set; }
            public event Action<IMicrophoneSource, MicrophoneSessionInvalidationReason> SessionInvalidated;

            public void Invalidate(MicrophoneSessionInvalidationReason reason) =>
                SessionInvalidated?.Invoke(this, reason);

            public void StartCapture() => IsCapturing = true;
            public void StopCapture() => IsCapturing = false;
            public void Dispose() => DisposeCount++;
        }

        private sealed class LocalParticipant : ILocalParticipant
        {
            public int PublishCount { get; private set; }
            public int UnpublishCount { get; private set; }
            public string Sid => "local";
            public string Identity => Sid;
            public string Name => Sid;
            public ParticipantMetadata Metadata => default;
            public IReadOnlyList<ILocalTrack> LocalTracks => Array.Empty<ILocalTrack>();
            public event Action<ILocalTrack> TrackPublished { add { } remove { } }
            public event Action<ILocalTrack> TrackUnpublished { add { } remove { } }

            public Task<ILocalAudioTrack> PublishAudioTrackAsync(IAudioSource source,
                AudioPublishOptions options = default, CancellationToken ct = default)
            {
                PublishCount++;
                return Task.FromResult<ILocalAudioTrack>(new AudioTrack(source));
            }

            public Task<ILocalVideoTrack> PublishVideoTrackAsync(IVideoSource source,
                VideoPublishOptions options = default, CancellationToken ct = default) =>
                throw new NotSupportedException();

            public Task UnpublishTrackAsync(ILocalTrack track, CancellationToken ct = default)
            {
                UnpublishCount++;
                return Task.CompletedTask;
            }

            public void SetAudioMuted(bool muted) { }
            public void SetVideoMuted(bool muted) { }
        }

        private sealed class AudioTrack : ILocalAudioTrack
        {
            public AudioTrack(IAudioSource source) => Source = source;
            public string Sid => "audio";
            public string Name => Sid;
            public TrackKind Kind => TrackKind.Audio;
            public bool IsMuted { get; private set; }
            public bool IsPublished => true;
            public IAudioSource Source { get; }
            public event Action<bool> MuteChanged { add { } remove { } }
            public void SetMuted(bool muted) => IsMuted = muted;
        }

        /// <summary>A transport provider whose transports ask before opening the microphone themselves.</summary>
        private sealed class GatedTransportProvider : ITransportProvider, IMicrophoneAccessGate
        {
            public Func<bool> MicrophoneAllowedProvider { get; set; }
            public int CloseRequests { get; private set; }

            public Task CloseTransportMicrophoneAsync()
            {
                CloseRequests++;
                return Task.CompletedTask;
            }

            public TransportCapabilities Capabilities => TransportCapabilities.WebGL();
            public IRealtimeTransport CreateTransport() => null;
            public IMicrophoneSourceFactory CreateMicrophoneFactory() => null;
            public IAudioStreamFactory CreateAudioStreamFactory() => null;
            public IVideoSourceFactory CreateVideoSourceFactory() => null;
            public IConvaiRoomControllerFactory CreateRoomControllerFactory() => null;
        }

        #endregion
    }
}
