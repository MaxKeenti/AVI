using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Types;
using Convai.Runtime;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Context;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;
using RtviSceneMetadata = Convai.Runtime.Protocol.Messages.SceneMetadata;

namespace Convai.Tests.PlayMode.Runtime
{
    /// <summary>
    ///     A dynamic-context batch pending when a character is disabled waits, and goes out once after the
    ///     character is enabled again.
    /// </summary>
    /// <remarks>
    ///     Play Mode, because the defect is in Unity's coroutine lifecycle: deactivating the GameObject kills the
    ///     batching coroutine, while disabling only the component leaves it running. Edit Mode runs neither.
    /// </remarks>
    public sealed class DynamicContextDisableLifecycleTests
    {
        private const string CharacterId = "dynamic-context-lifecycle-character";

        private GameObject _characterObject;
        private ConvaiCharacter _character;
        private ContextRoom _room;

        [TearDown]
        public void TearDown()
        {
            if (_characterObject != null) Object.DestroyImmediate(_characterObject);
        }

        [UnityTest]
        public IEnumerator BatchPendingAtDisable_IsSentOnceAfterReenable([Values(true, false)] bool deactivateObject)
        {
            yield return CreateReadyCharacter();
            _character.DynamicContext.SetState("Health", "100");
            yield return null;

            SetEnabled(false, deactivateObject);
            _character.DynamicContext.Flush();
            yield return WaitPastBatchWindow();
            Assert.That(_room.Sent, Is.Empty, "a disabled character sends nothing");

            SetEnabled(true, deactivateObject);
            yield return WaitUntilSent(1);
            Assert.That(_room.Sent.Count, Is.EqualTo(1), "the kept batch goes out once after re-enable");
            Assert.That(_room.Sent[0].Text, Is.EqualTo("Health is 100"));

            _character.DynamicContext.SetState("Health", "90");
            yield return WaitUntilSent(2);
            Assert.That(_room.Sent.Count, Is.EqualTo(2), "a later change is scheduled and sent on its own");
            // A silent change sends the current state only; the "changed from" line is for non-silent reactions.
            Assert.That(_room.Sent[1].Text, Is.EqualTo("Health is 90"));
        }

        private IEnumerator CreateReadyCharacter()
        {
            _characterObject = new GameObject(nameof(DynamicContextDisableLifecycleTests));
            // A bare test scene has no ConvaiManager; the waking character reports that and nothing else.
            using (QuietConsole quiet = QuietConsole.HideAll())
            {
                _character = _characterObject.AddComponent<ConvaiCharacter>();
                Assert.That(quiet.Contains(LogType.Error, "Convai SDK Setup Error"), Is.True,
                    "expected the missing-manager setup error");
                Assert.That(quiet.Entries.Count(e => e.Type != LogType.Log && e.Type != LogType.Warning), Is.EqualTo(1),
                    "unexpected error while the character woke: " + string.Join("\n", quiet.Entries.Select(e => e.Message)));
            }
            _character.Configure(CharacterId, "Lifecycle");

            var eventHub = new EventHub(new ImmediateUnityScheduler());
            _room = new ContextRoom();
            // The ready signal is matched to the character through the agent registry.
            _character.InjectDependencies(new ConvaiCharacterDependencies(eventHub, _room, null, new AgentRegistry()));
            yield return null;

            _room.Connect();
            eventHub.Publish(CharacterReady.Create(CharacterId, "participant-" + CharacterId));
            Assert.That(_character.IsInConversation, Is.True);
            Assert.That(_room.Sent, Is.Empty);
        }

        private void SetEnabled(bool value, bool viaGameObject)
        {
            if (viaGameObject) _characterObject.SetActive(value);
            else _character.enabled = value;
        }

        private static IEnumerator WaitPastBatchWindow()
        {
            float until = Time.unscaledTime + ConvaiCharacter.DynamicContextBatchDelaySeconds + 0.25f;
            while (Time.unscaledTime < until) yield return null;
        }

        // Waits for an expected send with a bound well past the batch window, so a slow editor frame cannot
        // fail the test.
        private IEnumerator WaitUntilSent(int count)
        {
            float until = Time.unscaledTime + 3f;
            while (_room.Sent.Count < count && Time.unscaledTime < until) yield return null;
        }

        /// <summary>A connected room that records the dynamic-context updates it is asked to send.</summary>
        private sealed class ContextRoom : IRoomSessionEvents, IConvaiDynamicContextTransport
        {
            public List<ConvaiDynamicContextUpdate> Sent { get; } = new();

            public SessionState CurrentState { get; private set; } = SessionState.Disconnected;
            public bool IsConnected => CurrentState == SessionState.Connected;
            public ConvaiConnectionType ConnectionType => ConvaiConnectionType.Audio;
            public bool HasRoomDetails => IsConnected;
            public bool HasPendingOwnershipReconnect => false;
            public ConversationInputMode ActiveConversationInputMode => ConversationInputMode.HandsFree;
            public IRoomFacade CurrentRoom => null;
            public MultiCharacterRoomSession CurrentMultiCharacterSession => null;

            public event Action<SessionStateChanged> OnSessionStateChanged;
            public event Action Connected { add { } remove { } }
            public event Action<ConversationInputMode> ConversationInputModeChanged { add { } remove { } }

            public void Connect()
            {
                CurrentState = SessionState.Connected;
                OnSessionStateChanged?.Invoke(
                    SessionStateChanged.Create(SessionState.Disconnected, CurrentState, "lifecycle-session"));
            }

            IConvaiOperation<ServerCommandResult> IConvaiDynamicContextTransport.SendDynamicContext(
                IConvaiCharacterAgent character, ConvaiDynamicContextUpdate update)
            {
                Sent.Add(update);
                return SentResult;
            }

            public IConvaiOperation<RoomSession> ConnectAsync(CancellationToken cancellationToken = default) =>
                ConvaiOperation<RoomSession>.Canceled();

            public IConvaiOperation<RoomSession> ConnectAsync(RoomSessionConnectOptions options,
                CancellationToken cancellationToken = default) => ConvaiOperation<RoomSession>.Canceled();

            public IConvaiOperation<CharacterRosterUpdateResult> AddCharacterAsync(IConvaiCharacterAgent character,
                string characterSessionId = null, CancellationToken cancellationToken = default) =>
                ConvaiOperation<CharacterRosterUpdateResult>.Canceled();

            public IConvaiOperation<CharacterRosterUpdateResult> RemoveCharacterAsync(string membershipId,
                string replacementTargetMembershipId = null, CancellationToken cancellationToken = default) =>
                ConvaiOperation<CharacterRosterUpdateResult>.Canceled();

            public IConvaiOperation<CharacterRosterUpdateResult> RemoveCharacterAsync(IConvaiCharacterAgent character,
                string replacementTargetMembershipId = null, CancellationToken cancellationToken = default) =>
                ConvaiOperation<CharacterRosterUpdateResult>.Canceled();

            public IConvaiOperation<Unit> DisconnectAsync(CancellationToken cancellationToken = default) =>
                ConvaiOperation<Unit>.Succeeded(Unit.Value);

            public IConvaiOperation<Unit> SetConversationInputModeAsync(ConversationInputMode mode,
                CancellationToken cancellationToken = default) => ConvaiOperation<Unit>.Succeeded(Unit.Value);

            public IConvaiOperation<ServerCommandResult> SendNarrativeTrigger(IConvaiCharacterAgent character,
                ConvaiNarrativeTriggerRequest request) => SentResult;

            public IConvaiOperation<ServerCommandResult> UpdateSceneMetadata(IConvaiCharacterAgent character,
                IReadOnlyList<RtviSceneMetadata> sceneMetadata) => SentResult;

            public IConvaiOperation<ServerCommandResult> UpdateTemplateKeys(IConvaiCharacterAgent character,
                Dictionary<string, string> templateKeys) => SentResult;

            public IConvaiOperation<ServerCommandResult> SetTtsEnabled(bool ttsEnabled) => SentResult;
            public IConvaiOperation<ServerCommandResult> InterruptBot() => SentResult;
            public IConvaiOperation<ServerCommandResult> ResetIdleTimer() => SentResult;
            public IConvaiOperation<ServerCommandResult> RequestVisionStatusAsync(string updateId = null) =>
                SentResult;

            public IConvaiOperation<ServerCommandResult> TriggerVisionAsync(ConvaiVisionTriggerRequest request) =>
                SentResult;

            public IConvaiOperation<ServerCommandResult> UpdateRespondModeAsync(ConvaiRespondModeLane lane,
                ConvaiRespondMode mode, string updateId = null) =>
                SentResult;

            // Built by reflection: the constructor takes a Newtonsoft type this test assembly does not reference.
            private static readonly IConvaiOperation<ServerCommandResult> SentResult =
                ConvaiOperation<ServerCommandResult>.Succeeded((ServerCommandResult)Activator.CreateInstance(
                    typeof(ServerCommandResult), "command", ServerCommandStatus.Succeeded, null, null, null, null));
        }
    }
}
