using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Errors;
using Convai.Domain.EventSystem;
using Convai.Runtime;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Convai.Runtime.Settings;
using Convai.Runtime.Vision.Context;
using Convai.Runtime.Vision.Publishing;
using Convai.Runtime.Vision.Sources;
using Convai.Sample.UI.Settings;
using Convai.Domain.Types;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using DomainSessionState = Convai.Domain.DomainEvents.Session.SessionState;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    public class ConfigurationOwnershipTests
    {
        private readonly List<Object> _createdObjects = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _createdObjects.Count; i++)
                if (_createdObjects[i] != null)
                    Object.DestroyImmediate(_createdObjects[i]);
            _createdObjects.Clear();
        }

        [Test]
        public void RoomManager_UsesItsInlineSettings()
        {
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            var roomManager = go.AddComponent<ConvaiRoomManager>();

            SetAutoProperty(roomManager, "ServerEndpoint", ConvaiServerEndpoint.Connect);
            SetAutoProperty(roomManager, "ConnectOnStart", true);
            SetPrivateField(roomManager, "_roomRejoinTtlSeconds", 90f);

            Assert.AreEqual(ConvaiConnectionType.Audio, roomManager.EffectiveConnectionType);
            Assert.AreEqual(VideoPublishOptions.Default.TrackName, roomManager.EffectiveVideoTrackName,
                "without a registered vision publisher the connect request names the default track");
            Assert.AreEqual(ConvaiServerEndpoint.Connect, roomManager.ServerEndpoint);
            Assert.IsTrue(roomManager.ConnectOnStart);
            Assert.That(roomManager.EffectiveReconnectPolicyDescription, Does.Contain("TTL=90"));
        }

        [Test]
        public void RoomManager_ProjectSettingsServerUrl_UpdatesImmediately()
        {
            var settings = ScriptableObject.CreateInstance<ConvaiSettings>();
            _createdObjects.Add(settings);
            SetPrivateField(settings, "_apiEnvironment", ConvaiApiEnvironment.Custom);
            settings.SetApiKey("test-api-key");
            settings.SetServerUrl("http://127.0.0.1:8000");

            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            var roomManager = go.AddComponent<ConvaiRoomManager>();
            SetPrivateField(roomManager, "_credentialProvider", new ProjectSettingsCredentialProvider(settings));
            SetAutoProperty(roomManager, "ServerEndpoint", ConvaiServerEndpoint.Connect);

            Assert.That(roomManager.CoreServerURL, Is.EqualTo("http://127.0.0.1:8000/connect"));

            settings.SetServerUrl("http://127.0.0.1:9000");

            Assert.That(roomManager.CoreServerURL, Is.EqualTo("http://127.0.0.1:9000/connect"));
        }

        [Test]
        public void RoomManager_VisionOff_StaysAudio_EvenWhenChildVisionPublisherExists()
        {
            // Off must never upgrade an Audio room on its own: enabling vision changes what the
            // backend bills per turn, so a mere publisher component in the hierarchy is not consent.
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            var roomManager = go.AddComponent<ConvaiRoomManager>();
            SetPrivateField(roomManager, "_visionContextMode", ConvaiVisionContextMode.Off);

            var visionGo = new GameObject("VisionPublisher");
            _createdObjects.Add(visionGo);
            visionGo.transform.SetParent(go.transform);
            visionGo.AddComponent<TestVisionPublisher>();

            Assert.That(roomManager.EffectiveVisionContextMode, Is.EqualTo(ConvaiVisionContextMode.Off));
            Assert.That(roomManager.EffectiveVisionContextEnabled, Is.False);
            Assert.That(roomManager.EffectiveConnectionType, Is.EqualTo(ConvaiConnectionType.Audio));
            Assert.IsNull(roomManager.CreateEffectiveVisionInputConfig());
        }

        [Test]
        public void RoomManager_VisionOn_ConnectsWithVideoAndSendsVisionConfig()
        {
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            var roomManager = go.AddComponent<ConvaiRoomManager>();
            SetPrivateField(roomManager, "_visionContextMode", ConvaiVisionContextMode.On);

            Assert.That(roomManager.EffectiveVisionContextEnabled, Is.True);
            Assert.That(roomManager.EffectiveConnectionType, Is.EqualTo(ConvaiConnectionType.Video));
            Assert.IsNotNull(roomManager.CreateEffectiveVisionInputConfig());
        }

        [Test]
        public void RoomManager_RetiredVisionModeValue_ReadsAsOff()
        {
            // Scenes saved before the vision switches were collapsed can still store 2 (the old Disabled).
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            var roomManager = go.AddComponent<ConvaiRoomManager>();
            SetPrivateField(roomManager, "_visionContextMode", (ConvaiVisionContextMode)2);

            Assert.That(roomManager.EffectiveVisionContextMode, Is.EqualTo(ConvaiVisionContextMode.Off));
            Assert.That(roomManager.EffectiveVisionContextEnabled, Is.False);
            Assert.That(roomManager.EffectiveConnectionType, Is.EqualTo(ConvaiConnectionType.Audio));
        }

        [Test]
        public void RoomManager_RespondModes_AreSentEvenWhenDynamicVisionIsDisabled()
        {
            // The context_update / trigger / scene_metadata lanes govern plain dynamic-context
            // features, so the lane policy must reach the backend regardless of the vision mode.
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            var roomManager = go.AddComponent<ConvaiRoomManager>();
            SetPrivateField(roomManager, "_visionContextMode", ConvaiVisionContextMode.Off);

            Assert.IsNull(roomManager.CreateEffectiveVisionInputConfig(),
                "vision_input_config must be omitted while dynamic vision is disabled.");
            var respondModes = roomManager.CreateEffectiveRespondModes();
            Assert.IsNotNull(respondModes, "respond_modes must be sent even for non-vision rooms.");
            Assert.AreEqual("auto", respondModes.ContextUpdate);
            Assert.AreEqual("silent", respondModes.SceneMetadata);
        }

        [Test]
        public void RoomManager_UsesItsUserVadSettings()
        {
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            var roomManager = go.AddComponent<ConvaiRoomManager>();

            UserVadSettings inlineVadSettings = UserVadSettings.CreateDefault();
            inlineVadSettings.UseServerDefault = false;
            inlineVadSettings.Confidence = 0.75f;
            SetPrivateField(roomManager, "_userVadSettings", inlineVadSettings);

            UserVadSettings effective = roomManager.EffectiveUserVadSettings;
            Assert.That(effective.UseServerDefault, Is.False);
            Assert.That(effective.Confidence, Is.EqualTo(0.75f).Within(0.0001f));
        }

        [Test]
        public void Character_UsesItsInlineFields()
        {
            var go = new GameObject("Character");
            _createdObjects.Add(go);
            ConvaiCharacter character = AddCharacter(go);
            character.Configure("local-char", "Local Character");
            SetPrivateField(character, "_nameTagColor", Color.cyan);
            SetPrivateField(character, "_enableRemoteAudio", true);
            SetPrivateField(character, "_enableSessionResume", true);

            Assert.AreEqual("local-char", character.CharacterId);
            Assert.AreEqual("Local Character", character.CharacterName);
            Assert.AreEqual(Color.cyan, character.NameTagColor);
            Assert.IsTrue(character.EnableRemoteAudioOnStart);
            Assert.IsTrue(character.EnableSessionResume);
        }

        [Test]
        public void Character_RuntimeSessionId_IsNormalized()
        {
            var go = new GameObject("Character");
            _createdObjects.Add(go);
            ConvaiCharacter character = AddCharacter(go);

            character.SetCurrentCharacterSessionId("  character-session-123  ");

            Assert.AreEqual("character-session-123", character.CharacterSessionId);

            character.ClearCurrentCharacterSessionId();

            Assert.AreEqual(string.Empty, character.CharacterSessionId);
        }

        [Test]
        public void RoomSessionConnectOptions_Clone_PreservesOneShotTokenAndEndUserMetadata()
        {
            var options = new RoomSessionConnectOptions
            {
                EndUserId = "player-42",
                EndUserMetadata = new Dictionary<string, object>
                {
                    ["name"] = "Player 42"
                }
            };
            options.SetAuthToken("  explicit-token  ");

            RoomSessionConnectOptions clone = options.Clone();

            Assert.AreEqual("player-42", clone.EndUserId);
            Assert.AreEqual("Player 42", clone.EndUserMetadata?["name"]);
            Assert.AreEqual("explicit-token", clone.ConsumeExplicitAuthToken());
            Assert.IsNull(clone.ConsumeExplicitAuthToken(),
                "The cloned credential must remain one-shot.");
        }

        [Test]
        public async Task RoomManager_ConnectAsyncWithOptions_RemovesTheAuthTokenFromTheCallersOptions()
        {
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            var roomManager = go.AddComponent<ConvaiRoomManager>();
            var options = new RoomSessionConnectOptions { EndUserId = "player-42", EndUserName = "Player 42" };
            options.SetAuthToken("explicit-token");

            var operation = roomManager.ConnectAsync(options);

            Assert.IsFalse(options.HasExplicitAuthToken,
                "The caller's options must not hold the token while the connect runs.");
            try
            {
                await operation.AsTask();
            }
            catch (Exception)
            {
            }
        }

        [Test]
        public void RoomManager_SetConversationInputModeAsync_RejectsWhenNotConnected()
        {
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            var roomManager = go.AddComponent<ConvaiRoomManager>();

            ConvaiOperationException exception = Assert.ThrowsAsync<ConvaiOperationException>(
                async () => await roomManager.SetConversationInputModeAsync(ConversationInputMode.PushToTalk).AsTask());

            Assert.That(exception.Code, Is.EqualTo(SessionErrorCodes.SessionInvalidState));
        }

        [TestCase("event-hub")]
        [TestCase("session-state-changed")]
        [TestCase("connected")]
        public async Task RoomManager_ListenerSwitchingInputModeOnConnected_IsAccepted(string notification)
        {
            // A game that restores the player's input mode when the session connects does so from
            // whichever Connected notification it listens to, and every one of them has to find a
            // session that already accepts the switch. The event hub hears the transition first.
            ConnectingRoomManager harness = CreateConnectingRoomManager(ConversationInputMode.HandsFree);
            ConvaiRoomManager roomManager = harness.RoomManager;

            IConvaiOperation<Unit> switchOperation = null;

            void SwitchToPushToTalk() =>
                switchOperation ??= roomManager.SetConversationInputModeAsync(ConversationInputMode.PushToTalk);

            switch (notification)
            {
                case "event-hub":
                    harness.EventHub.Subscribe<SessionStateChanged>(stateChanged =>
                    {
                        if (stateChanged.NewState == DomainSessionState.Connected) SwitchToPushToTalk();
                    });
                    break;
                case "session-state-changed":
                    roomManager.OnSessionStateChanged += stateChanged =>
                    {
                        if (stateChanged.NewState == DomainSessionState.Connected) SwitchToPushToTalk();
                    };
                    break;
                default:
                    roomManager.Connected += SwitchToPushToTalk;
                    break;
            }

            // Subscribed after the listener, so the hub case really is the earliest subscriber.
            harness.RelayTransitionsToRoomManager();

            roomManager.ConnectionRuntime.UpdateSessionState(DomainSessionState.Connected, null);

            Assert.That(roomManager.CurrentState, Is.EqualTo(DomainSessionState.Connected));
            Assert.IsNotNull(switchOperation, "The listener never heard Connected.");

            ConvaiOperationException refusal = null;
            try
            {
                await switchOperation.AsTask();
            }
            catch (ConvaiOperationException exception)
            {
                refusal = exception;
            }

            Assert.IsNull(refusal, $"The switch was refused with {refusal?.Code}: {refusal?.Message}");
            Assert.That(roomManager.ActiveConversationInputMode, Is.EqualTo(ConversationInputMode.PushToTalk));
        }

        [Test]
        public void RoomManager_SessionErrorAfterConnected_RevertsPromotedTurnTakingState()
        {
            // The turn-taking state is promoted when Connected is requested; a session that then
            // fails must fall back to the configured defaults and refuse switches again.
            ConnectingRoomManager harness = CreateConnectingRoomManager(ConversationInputMode.PushToTalk);
            harness.RelayTransitionsToRoomManager();
            ConvaiRoomManager roomManager = harness.RoomManager;
            SetPrivateField(roomManager, "_turnTakingOptions", TurnTakingOptions.CreateHandsFreeDefault());

            roomManager.ConnectionRuntime.UpdateSessionState(DomainSessionState.Connected, null);
            Assert.That(roomManager.ActiveConversationInputMode, Is.EqualTo(ConversationInputMode.PushToTalk));

            roomManager.ConnectionRuntime.UpdateSessionState(DomainSessionState.Error,
                SessionError.Create(SessionErrorCodes.ConnectionFailed, "Transport lost."));

            Assert.That(roomManager.CurrentState, Is.EqualTo(DomainSessionState.Error));
            Assert.That(roomManager.ActiveConversationInputMode, Is.EqualTo(ConversationInputMode.HandsFree));
            Assert.That(roomManager.ConnectionRuntime.HasConnectedSessionTurnTakingState,
                Is.False);
            ConvaiOperationException exception = Assert.ThrowsAsync<ConvaiOperationException>(
                async () => await roomManager.SetConversationInputModeAsync(ConversationInputMode.PushToTalk).AsTask());
            Assert.That(exception.Code, Is.EqualTo(SessionErrorCodes.SessionInvalidState));
        }

        [Test]
        public void RoomManager_ConnectedRequestedBeforeRoomIsConnected_IsAnnouncedOnceTheRoomIsConnected()
        {
            // A WebGL player hears the character's bot-ready before its connect coroutine has seen
            // the room connected, so the transition is requested while IsConnected is still false
            // and CurrentRoom still null. Whoever hears Connected has to find both in place.
            ConnectingRoomManager harness = CreateConnectingRoomManager(ConversationInputMode.HandsFree);
            harness.RelayTransitionsToRoomManager();
            ConvaiRoomManager roomManager = harness.RoomManager;
            harness.Controller.IsConnectedToRoom = false;

            var heard = new List<string>();
            roomManager.OnSessionStateChanged += stateChanged =>
            {
                if (stateChanged.NewState == DomainSessionState.Connected)
                    heard.Add($"state:{roomManager.IsConnected}:{roomManager.CurrentRoom != null}");
            };
            roomManager.Connected += () => heard.Add($"connected:{roomManager.IsConnected}:{roomManager.CurrentRoom != null}");

            roomManager.ConnectionRuntime.UpdateSessionState(DomainSessionState.Connected, null);

            Assert.That(heard, Is.Empty, "Connected was announced while the room was not connected.");
            Assert.That(roomManager.CurrentState, Is.EqualTo(DomainSessionState.Connecting));

            harness.Controller.CurrentRoom = new TestRoomFacade("room-1");
            harness.Controller.IsConnectedToRoom = true;
            roomManager.ConnectionRuntime.RecordConnectionSuccess(new ConnectionContext("room-1", "character-session-1", "session-1", "character-1", DateTime.UtcNow, null, null, null));

            Assert.That(roomManager.CurrentState, Is.EqualTo(DomainSessionState.Connected));
            Assert.That(heard, Is.EqualTo(new[] { "state:True:True", "connected:True:True" }));
        }

        [Test]
        public void RoomManager_ConnectedRequestedWhileRecordedRoomReconnects_IsAnnouncedAtOnce()
        {
            // A native transport that reconnects reports the room as not connected for a moment, and
            // the room manager does not listen for its return. A character that becomes ready in
            // that moment, after the attempt's room was recorded, must still connect the session.
            ConnectingRoomManager harness = CreateConnectingRoomManager(ConversationInputMode.HandsFree);
            harness.RelayTransitionsToRoomManager();
            ConvaiRoomManager roomManager = harness.RoomManager;
            roomManager.ConnectionRuntime.RecordConnectionSuccess(new ConnectionContext("room-1", "character-session-1", "session-1", "character-1", DateTime.UtcNow, null, null, null));
            Assert.That(roomManager.CurrentState, Is.EqualTo(DomainSessionState.Connecting));

            harness.Controller.IsConnectedToRoom = false;
            roomManager.ConnectionRuntime.UpdateSessionState(DomainSessionState.Connected, null);

            Assert.That(roomManager.CurrentState, Is.EqualTo(DomainSessionState.Connected));
        }

        [Test]
        public void RoomManager_ConnectedRequestedBeforeRoomIsConnected_IsHeldInTheNextAttemptToo()
        {
            // The room recorded by one connection says nothing about the next one's.
            ConnectingRoomManager harness = CreateConnectingRoomManager(ConversationInputMode.HandsFree);
            harness.RelayTransitionsToRoomManager();
            ConvaiRoomManager roomManager = harness.RoomManager;
            roomManager.ConnectionRuntime.RecordConnectionSuccess(new ConnectionContext("room-1", "character-session-1", "session-1", "character-1", DateTime.UtcNow, null, null, null));
            roomManager.ConnectionRuntime.UpdateSessionState(DomainSessionState.Connected, null);
            Assert.That(roomManager.CurrentState, Is.EqualTo(DomainSessionState.Connected));

            roomManager.ConnectionRuntime.UpdateSessionState(DomainSessionState.Disconnected, null);
            roomManager.ConnectionRuntime.UpdateSessionState(DomainSessionState.Connecting, null);
            harness.Controller.IsConnectedToRoom = false;
            roomManager.ConnectionRuntime.UpdateSessionState(DomainSessionState.Connected, null);

            Assert.That(roomManager.CurrentState, Is.EqualTo(DomainSessionState.Connecting));
        }

        [Test]
        public void RoomManager_ConnectedRequestedBeforeRoomIsConnected_ThrowingModeListenerDoesNotFailTheConnection()
        {
            // The held transition is announced from inside the connection attempt, which would
            // record a connected room as failed if a ConversationInputModeChanged handler's
            // exception reached it.
            ConnectingRoomManager harness = CreateConnectingRoomManager(ConversationInputMode.PushToTalk);
            harness.RelayTransitionsToRoomManager();
            ConvaiRoomManager roomManager = harness.RoomManager;
            SetPrivateField(roomManager, "_turnTakingOptions", TurnTakingOptions.CreateHandsFreeDefault());
            harness.Controller.IsConnectedToRoom = false;
            int announcements = 0;
            roomManager.ConversationInputModeChanged += _ =>
            {
                announcements++;
                throw new InvalidOperationException("listener");
            };

            roomManager.ConnectionRuntime.UpdateSessionState(DomainSessionState.Connected, null);
            harness.Controller.IsConnectedToRoom = true;
            // The swallowed exception is logged as an error. Whether that also reaches the Unity log
            // depends on which sinks earlier fixtures left registered, so it is read from a sink of
            // this test's own and the Unity log is neither required nor fatal.
            var sink = new TestLogSink();
            Convai.Runtime.Logging.ConvaiLogger.RegisterSink(sink);
            QuietConsole quiet = QuietConsole.HideAll();
            try
            {
                Assert.DoesNotThrow(() => roomManager.ConnectionRuntime.RecordConnectionSuccess(new ConnectionContext("room-1", "character-session-1", "session-1", "character-1", DateTime.UtcNow, null, null, null)));
            }
            finally
            {
                quiet.Dispose();
                Convai.Runtime.Logging.ConvaiLogger.UnregisterSink(sink);
            }

            Assert.That(
                sink.Entries.FindAll(entry =>
                    entry.Level == Convai.Domain.Logging.LogLevel.Error &&
                    entry.Message.Contains("Announcing the connected session threw")),
                Has.Count.EqualTo(1));
            Assert.That(announcements, Is.EqualTo(1));
            Assert.That(roomManager.CurrentState, Is.EqualTo(DomainSessionState.Connected));
        }

        [TestCase(DomainSessionState.Disconnected)]
        [TestCase(DomainSessionState.Error)]
        public void RoomManager_ConnectedRequestedBeforeRoomIsConnected_IsDroppedWhenTheAttemptEnds(
            DomainSessionState attemptEnd)
        {
            // The character of an attempt that ended must not connect the session of the next one.
            ConnectingRoomManager harness = CreateConnectingRoomManager(ConversationInputMode.HandsFree);
            harness.RelayTransitionsToRoomManager();
            ConvaiRoomManager roomManager = harness.RoomManager;
            harness.Controller.IsConnectedToRoom = false;
            int connectedCount = 0;
            roomManager.Connected += () => connectedCount++;

            roomManager.ConnectionRuntime.UpdateSessionState(DomainSessionState.Connected, null);
            Assert.That(roomManager.CurrentState, Is.EqualTo(DomainSessionState.Connecting));
            roomManager.ConnectionRuntime.UpdateSessionState(attemptEnd,
                attemptEnd == DomainSessionState.Error
                    ? SessionError.Create(SessionErrorCodes.ConnectionFailed, "Transport lost.")
                    : (SessionError?)null);
            roomManager.ConnectionRuntime.UpdateSessionState(DomainSessionState.Connecting, null);
            Assert.That(roomManager.CurrentState, Is.EqualTo(DomainSessionState.Connecting));

            harness.Controller.IsConnectedToRoom = true;
            roomManager.ConnectionRuntime.RecordConnectionSuccess(new ConnectionContext("room-2", "character-session-2", "session-2", "character-1", DateTime.UtcNow, null, null, null));

            Assert.That(roomManager.CurrentState, Is.EqualTo(DomainSessionState.Connecting));
            Assert.That(connectedCount, Is.Zero);
        }

        [Test]
        public async Task RoomManager_ConversationInputModeChangedOnConnect_HandlerCanSwitchMode()
        {
            // The session's mode is announced once the session is Connected, so a handler that
            // answers the announcement by switching the mode is accepted.
            ConnectingRoomManager harness = CreateConnectingRoomManager(ConversationInputMode.PushToTalk);
            harness.RelayTransitionsToRoomManager();
            ConvaiRoomManager roomManager = harness.RoomManager;
            SetPrivateField(roomManager, "_turnTakingOptions", TurnTakingOptions.CreateHandsFreeDefault());

            var announcements = new List<string>();
            IConvaiOperation<Unit> switchOperation = null;
            roomManager.ConversationInputModeChanged += mode =>
            {
                announcements.Add($"{mode}:{roomManager.CurrentState}");
                if (mode == ConversationInputMode.PushToTalk)
                    switchOperation ??= roomManager.SetConversationInputModeAsync(ConversationInputMode.HandsFree);
            };

            roomManager.ConnectionRuntime.UpdateSessionState(DomainSessionState.Connected, null);

            Assert.IsNotNull(switchOperation, "The session's mode was never announced.");
            await switchOperation.AsTask();
            Assert.That(announcements, Is.EqualTo(new[] { "PushToTalk:Connected", "HandsFree:Connected" }));
            Assert.That(roomManager.ActiveConversationInputMode, Is.EqualTo(ConversationInputMode.HandsFree));
        }

        [Test]
        public void RoomManager_ActiveConversationInputMode_UsesConnectedSessionState()
        {
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            var roomManager = go.AddComponent<ConvaiRoomManager>();

            SetPrivateField(roomManager, "_turnTakingOptions", TurnTakingOptions.CreatePushToTalkDefault());

            ResolvedTurnTakingOptions resolvedHandsFree =
                TurnTakingOptionsResolver.ResolveFromSource(TurnTakingOptions.CreateHandsFreeDefault());
            roomManager.UpdateConnectedSessionTurnTakingState(TurnTakingOptions.CreateHandsFreeDefault(), resolvedHandsFree);

            Assert.That(roomManager.ActiveConversationInputMode, Is.EqualTo(ConversationInputMode.HandsFree));
        }

        [Test]
        public async Task RoomManager_HandsFreeToPushToTalk_OrdersControlsBeforePublishingMode()
        {
            ConvaiRoomManager roomManager = CreateRoomManagerWithConnectedMode(ConversationInputMode.HandsFree);
            var operations = new List<string>();
            roomManager.ConversationInputModeSetMicMutedOverrideForTests =
                muted => operations.Add($"mic:{muted}");
            roomManager.ConversationInputModeForceStopOverrideForTests = () =>
            {
                operations.Add("force-user-stopped-speaking");
                return true;
            };
            roomManager.ConversationInputModeSetSttMutedOverrideForTests = muted =>
            {
                operations.Add($"stt:{muted}");
                return true;
            };
            RecordingPttController.Register(roomManager, (_, _) =>
            {
                operations.Add("controllers-prepared");
                return true;
            });
            roomManager.ConversationInputModeChanged += mode => operations.Add($"mode:{mode}");

            TurnTakingOptions nextSource = TurnTakingOptions.CreatePushToTalkDefault();
            await InvokeConversationInputModeTransitionAsync(
                roomManager,
                "TransitionHandsFreeToPushToTalkAsync",
                TurnTakingOptions.CreateHandsFreeDefault(),
                nextSource);

            Assert.That(
                operations,
                Is.EqualTo(new[]
                {
                    "mic:True",
                    "force-user-stopped-speaking",
                    "stt:True",
                    "controllers-prepared",
                    "mic:True",
                    "mode:PushToTalk"
                }));
            Assert.That(roomManager.ActiveConversationInputMode, Is.EqualTo(ConversationInputMode.PushToTalk));
        }

        [Test]
        public void RoomManager_HandsFreeToPushToTalk_WhenStopIsRejected_RestoresHandsFree()
        {
            ConvaiRoomManager roomManager = CreateRoomManagerWithConnectedMode(ConversationInputMode.HandsFree);
            var operations = new List<string>();
            roomManager.ConversationInputModeSetMicMutedOverrideForTests =
                muted => operations.Add($"mic:{muted}");
            roomManager.ConversationInputModeForceStopOverrideForTests = () =>
            {
                operations.Add("force-user-stopped-speaking");
                return false;
            };

            TurnTakingOptions nextSource = TurnTakingOptions.CreatePushToTalkDefault();
            ConvaiOperationException exception = Assert.ThrowsAsync<ConvaiOperationException>(async () =>
                await InvokeConversationInputModeTransitionAsync(
                    roomManager,
                    "TransitionHandsFreeToPushToTalkAsync",
                    TurnTakingOptions.CreateHandsFreeDefault(),
                    nextSource));

            Assert.That(exception.Code, Is.EqualTo(SessionErrorCodes.ConnectionServiceUnavailable));
            Assert.That(
                operations,
                Is.EqualTo(new[] { "mic:True", "force-user-stopped-speaking", "mic:False" }));
            Assert.That(roomManager.ActiveConversationInputMode, Is.EqualTo(ConversationInputMode.HandsFree));
        }

        [Test]
        public async Task RoomManager_PushToTalkToHandsFree_CleansControllerBeforeReopeningSttAndPublishingMode()
        {
            ConvaiRoomManager roomManager = CreateRoomManagerWithConnectedMode(ConversationInputMode.PushToTalk);
            var operations = new List<string>();
            RecordingPttController.Register(roomManager, (_, _) =>
            {
                operations.Add("controllers-prepared");
                return true;
            });
            roomManager.ConversationInputModeSetSttMutedOverrideForTests = muted =>
            {
                operations.Add($"stt:{muted}");
                return true;
            };
            roomManager.ConversationInputModeSetMicMutedOverrideForTests =
                muted => operations.Add($"mic:{muted}");
            roomManager.ConversationInputModeChanged += mode => operations.Add($"mode:{mode}");

            TurnTakingOptions nextSource = TurnTakingOptions.CreateHandsFreeDefault();
            await InvokeConversationInputModeTransitionAsync(
                roomManager,
                "TransitionPushToTalkToHandsFreeAsync",
                TurnTakingOptions.CreatePushToTalkDefault(),
                nextSource);

            Assert.That(
                operations,
                Is.EqualTo(new[] { "controllers-prepared", "stt:False", "mic:False", "mode:HandsFree" }));
            Assert.That(roomManager.ActiveConversationInputMode, Is.EqualTo(ConversationInputMode.HandsFree));
        }

        [Test]
        public void RoomManager_PushToTalkToHandsFree_WhenSttUnmuteIsRejected_RemainsPushToTalkMuted()
        {
            ConvaiRoomManager roomManager = CreateRoomManagerWithConnectedMode(ConversationInputMode.PushToTalk);
            var operations = new List<string>();
            RecordingPttController.Register(roomManager, (_, reason) =>
            {
                operations.Add(reason.EndsWith("rollback", StringComparison.Ordinal)
                    ? "controllers-rolled-back"
                    : "controllers-prepared");
                return true;
            });
            roomManager.ConversationInputModeSetSttMutedOverrideForTests = muted =>
            {
                operations.Add($"stt:{muted}");
                return false;
            };
            roomManager.ConversationInputModeSetMicMutedOverrideForTests =
                muted => operations.Add($"mic:{muted}");

            TurnTakingOptions nextSource = TurnTakingOptions.CreateHandsFreeDefault();
            ConvaiOperationException exception = Assert.ThrowsAsync<ConvaiOperationException>(async () =>
                await InvokeConversationInputModeTransitionAsync(
                    roomManager,
                    "TransitionPushToTalkToHandsFreeAsync",
                    TurnTakingOptions.CreatePushToTalkDefault(),
                    nextSource));

            Assert.That(exception.Code, Is.EqualTo(SessionErrorCodes.ConnectionServiceUnavailable));
            Assert.That(
                operations,
                Is.EqualTo(new[] { "controllers-prepared", "stt:False", "mic:True", "controllers-rolled-back" }));
            Assert.That(roomManager.ActiveConversationInputMode, Is.EqualTo(ConversationInputMode.PushToTalk));
        }

        [Test]
        public void RoomManager_PushToTalkToHandsFree_WhenControllerCleanupFails_RemainsPushToTalkMuted()
        {
            ConvaiRoomManager roomManager = CreateRoomManagerWithConnectedMode(ConversationInputMode.PushToTalk);
            var operations = new List<string>();
            RecordingPttController.Register(roomManager, (_, reason) =>
            {
                bool rollback = reason.EndsWith("rollback", StringComparison.Ordinal);
                operations.Add(rollback ? "controllers-rolled-back" : "controllers-rejected");
                return rollback;
            });
            roomManager.ConversationInputModeSetMicMutedOverrideForTests =
                muted => operations.Add($"mic:{muted}");

            TurnTakingOptions nextSource = TurnTakingOptions.CreateHandsFreeDefault();
            ConvaiOperationException exception = Assert.ThrowsAsync<ConvaiOperationException>(async () =>
                await InvokeConversationInputModeTransitionAsync(
                    roomManager,
                    "TransitionPushToTalkToHandsFreeAsync",
                    TurnTakingOptions.CreatePushToTalkDefault(),
                    nextSource));

            Assert.That(exception.Code, Is.EqualTo(SessionErrorCodes.ConnectionServiceUnavailable));
            Assert.That(
                operations,
                Is.EqualTo(new[] { "controllers-rejected", "mic:True", "controllers-rolled-back" }));
            Assert.That(roomManager.ActiveConversationInputMode, Is.EqualTo(ConversationInputMode.PushToTalk));
        }

        [Test]
        public async Task RoomManager_Disconnect_PreparesPushToTalkControllersBeforeTransportTeardown()
        {
            ConvaiRoomManager roomManager = CreateRoomManagerWithConnectedMode(ConversationInputMode.PushToTalk);
            var operations = new List<string>();
            RecordingPttController.Register(roomManager, (_, _) =>
            {
                operations.Add("controllers-prepared");
                return true;
            });
            SetAutoProperty(
                roomManager,
                "ConnectionCoordinator",
                new RecordingConnectionCoordinator(() => operations.Add("disconnect")));

            await roomManager.DisconnectAsync().AsTask();

            Assert.That(operations, Is.EqualTo(new[] { "controllers-prepared", "disconnect" }));
        }

        [Test]
        public void RoomManager_ProcessingPolicyEdits_ApplyOnTheNextConnection()
        {
            ConvaiRoomManager room = CreateRoomManagerWithConnectedMode(ConversationInputMode.HandsFree);
            TurnTakingOptions configured = TurnTakingOptions.CreateHandsFreeDefault();
            SetPrivateField(room, "_turnTakingOptions", configured);
            room.PrepareSessionTurnTakingState(configured, TurnTakingOptionsResolver.ResolveFromSource(configured));

            configured.LocalAudioPolicy.EnableAcousticEchoCancellation = true;
            configured.LocalAudioPolicy.EnableNoiseSuppression = false;
            configured.LocalAudioPolicy.EnableAutomaticGainControl = true;
            Assert.That(room.CurrentResolvedTurnTakingOptions.EnableAcousticEchoCancellation, Is.False);
            Assert.That(room.CurrentResolvedTurnTakingOptions.EnableNoiseSuppression, Is.True);
            Assert.That(room.CurrentResolvedTurnTakingOptions.EnableAutomaticGainControl, Is.False);

            room.PrepareSessionTurnTakingState(configured, TurnTakingOptionsResolver.ResolveFromSource(configured));
            Assert.That(room.CurrentResolvedTurnTakingOptions.EnableAcousticEchoCancellation, Is.True);
            Assert.That(room.CurrentResolvedTurnTakingOptions.EnableNoiseSuppression, Is.False);
            Assert.That(room.CurrentResolvedTurnTakingOptions.EnableAutomaticGainControl, Is.True);
        }

        [Test]
        public void RoomManager_ClearActiveSessionTurnTakingState_RevertsToConfiguredDefaults()
        {
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            var roomManager = go.AddComponent<ConvaiRoomManager>();

            SetPrivateField(roomManager, "_turnTakingOptions", TurnTakingOptions.CreatePushToTalkDefault());

            ResolvedTurnTakingOptions resolvedHandsFree =
                TurnTakingOptionsResolver.ResolveFromSource(TurnTakingOptions.CreateHandsFreeDefault());
            roomManager.UpdateConnectedSessionTurnTakingState(TurnTakingOptions.CreateHandsFreeDefault(), resolvedHandsFree);

            roomManager.ConnectionRuntime.ClearActiveSessionTurnTakingState();

            Assert.That(roomManager.ActiveConversationInputMode, Is.EqualTo(ConversationInputMode.PushToTalk));
            Assert.That(roomManager.ConnectionRuntime.HasConnectedSessionTurnTakingState,
                Is.False);
        }

        [Test]
        public void SettingsHandler_Disable_UnsubscribesAndRestoresCursorState()
        {
            var go = new GameObject("SettingsHandler");
            _createdObjects.Add(go);
            go.SetActive(false);
            SettingsHandler handler = go.AddComponent<SettingsHandler>();
            var panelController = new ConvaiSettingsPanelController();
            SetPrivateField(handler, "_panelController", panelController);
            SetPrivateField(handler, "_initialized", true);

            CursorLockMode originalLockMode = Cursor.lockState;
            bool originalVisibility = Cursor.visible;
            try
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
                // Batch Editors may reject Locked/Confined. Restore what the host accepted,
                // just as the handler does when it captures the state before opening the panel.
                CursorLockMode acceptedLockMode = Cursor.lockState;
                bool acceptedVisibility = Cursor.visible;
                // EditMode does not run MonoBehaviour lifecycle callbacks, so activating the object
                // would never reach OnEnable and the handler would never subscribe — the same reason
                // OnDisable_UnregistersFromRegistry drives the pair by hand.
                InvokeLifecycle(handler, "OnEnable");

                panelController.Open();
                Assert.That(Cursor.lockState, Is.EqualTo(CursorLockMode.None));
                Assert.That(Cursor.visible, Is.True);

                InvokeLifecycle(handler, "OnDisable");
                Assert.That(Cursor.lockState, Is.EqualTo(acceptedLockMode));
                Assert.That(Cursor.visible, Is.EqualTo(acceptedVisibility));

                Cursor.lockState = CursorLockMode.Confined;
                Cursor.visible = false;
                CursorLockMode unsubscribedLockMode = Cursor.lockState;
                bool unsubscribedVisibility = Cursor.visible;
                panelController.Close();
                panelController.Open();

                Assert.That(Cursor.lockState, Is.EqualTo(unsubscribedLockMode));
                Assert.That(Cursor.visible, Is.EqualTo(unsubscribedVisibility));
            }
            finally
            {
                Cursor.lockState = originalLockMode;
                Cursor.visible = originalVisibility;
            }
        }

        /// <summary>
        ///     Calls a MonoBehaviour lifecycle callback directly.
        /// </summary>
        /// <remarks>
        ///     EditMode never raises Awake, OnEnable or OnDisable, so a test that needs one has to
        ///     call it — activating or deactivating the object proves nothing here.
        /// </remarks>
        private static void InvokeLifecycle(MonoBehaviour behaviour, string methodName)
        {
            MethodInfo method = behaviour.GetType().GetMethod(methodName,
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(method, $"Missing lifecycle callback {methodName}.");
            method.Invoke(behaviour, null);
        }

        // Without a ConvaiManager in the scene, OnValidate warns when the character is added.
        private static ConvaiCharacter AddCharacter(GameObject go)
        {
            using (QuietConsole.HideWarnings()) return go.AddComponent<ConvaiCharacter>();
        }

        private static void SetAutoProperty<TTarget, TValue>(TTarget target, string propertyName, TValue value)
        {
            FieldInfo field = typeof(TTarget).GetField($"<{propertyName}>k__BackingField",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"Missing auto-property backing field for {propertyName}.");
            field.SetValue(target, value);
        }

        private static void SetPrivateField<TTarget>(TTarget target, string fieldName, object value)
        {
            FieldInfo field = typeof(TTarget).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"Missing private field {fieldName}.");
            field.SetValue(target, value);
        }

        private static TValue GetPrivateField<TTarget, TValue>(TTarget target, string fieldName)
        {
            FieldInfo field = typeof(TTarget).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"Missing private field {fieldName}.");
            return (TValue)field.GetValue(target);
        }

        private static object InvokePrivateMethod<TTarget>(TTarget target, string methodName, params object[] args)
        {
            MethodInfo method = typeof(TTarget).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, $"Missing private method {methodName}.");
            return method.Invoke(target, args);
        }

        /// <summary>
        ///     A room manager in the Connecting state with a real session state machine behind it, so
        ///     a Connected transition reaches its listeners the way it does at runtime.
        /// </summary>
        private sealed class ConnectingRoomManager
        {
            public ConvaiRoomManager RoomManager;
            public EventHub EventHub;
            public ConnectedRoomController Controller;
            public SessionStateMachine StateMachine;

            // Install the production subscription after any deliberately earlier hub listener.
            public void RelayTransitionsToRoomManager()
            {
                RoomManager.InjectDependencies(TestRoomManagerDependencies.Create(EventHub, sessionStateMachine: StateMachine));
                RoomManager.BindConnection(Controller);
            }
        }

        private ConnectingRoomManager CreateConnectingRoomManager(ConversationInputMode sessionMode)
        {
            var go = new GameObject($"RoomManager-{sessionMode}-connecting");
            _createdObjects.Add(go);
            var roomManager = go.AddComponent<ConvaiRoomManager>();

            var eventHub = new EventHub(new ImmediateUnityScheduler());
            var stateMachine = new SessionStateMachine(eventHub);
            Assert.IsTrue(stateMachine.TryTransition(DomainSessionState.Connecting));
            var controller = new ConnectedRoomController();
            roomManager.BindConnection(controller);
            // Connected would otherwise schedule the microphone auto-start coroutine.
            SetPrivateField(roomManager, "_autoStartMicrophoneCompleted", true);
            // And so would a recorded connection, which starts that state over.
            SetPrivateField(roomManager, "_suppressAutomaticMicrophoneStartForValidation", true);

            TurnTakingOptions sourceOptions = sessionMode == ConversationInputMode.HandsFree
                ? TurnTakingOptions.CreateHandsFreeDefault()
                : TurnTakingOptions.CreatePushToTalkDefault();
            roomManager.PrepareSessionTurnTakingState(
                sourceOptions,
                TurnTakingOptionsResolver.ResolveFromSource(sourceOptions));

            roomManager.ConversationInputModeSetMicMutedOverrideForTests = _ => { };
            roomManager.ConversationInputModeForceStopOverrideForTests = () => true;
            roomManager.ConversationInputModeSetSttMutedOverrideForTests = _ => true;

            return new ConnectingRoomManager
            {
                RoomManager = roomManager, EventHub = eventHub, Controller = controller, StateMachine = stateMachine
            };
        }

        private sealed class ConnectedRoomController : IConvaiRoomController
        {
            public bool HasRoomDetails => true;
            public bool IsConnectedToRoom { get; set; } = true;
            public string SessionID => "session-1";
            public string CharacterSessionID => "character-session-1";
            public string RoomName => "room-1";
            public string RoomURL => "wss://room-1";
            public string Token => "token";
            public string ResolvedSpeakerId => string.Empty;
            public string RequestTraceId => string.Empty;
            public string ResolvedEndUserId => string.Empty;
            public IReadOnlyDictionary<string, object> ResolvedEndUserMetadata => null;
            RTVIHandler IRoomConnectionState.RTVIHandler => null;
            public Convai.Runtime.Networking.Transport.IRealtimeTransport Transport => null;
            public IRoomFacade CurrentRoom { get; set; }
            public event Action<Convai.Runtime.Networking.Transport.DisconnectReason>
                OnUnexpectedRoomDisconnected { add { } remove { } }
            public event Action<IRemoteAudioTrack, string, string> OnRemoteAudioTrackSubscribed { add { } remove { } }
            public event Action<string, string> OnRemoteAudioTrackUnsubscribed { add { } remove { } }

            public Task<RoomConnectionAttemptResult> InitializeAsync(RoomConnectRequest joinOptions,
                CancellationToken cancellationToken = default) =>
                Task.FromResult(RoomConnectionAttemptResult.Success());

            public Task DisconnectFromRoomAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public void SetAudioSubscriptionPolicy(Func<string, bool> policy) { }
            public void ApplyRemoteAudioPreference(string characterId, bool enabled) { }
            public void Dispose() { }
        }

        private ConvaiRoomManager CreateRoomManagerWithConnectedMode(ConversationInputMode mode)
        {
            var go = new GameObject($"RoomManager-{mode}");
            _createdObjects.Add(go);
            var roomManager = go.AddComponent<ConvaiRoomManager>();
            TurnTakingOptions sourceOptions = mode == ConversationInputMode.HandsFree
                ? TurnTakingOptions.CreateHandsFreeDefault()
                : TurnTakingOptions.CreatePushToTalkDefault();
            roomManager.UpdateConnectedSessionTurnTakingState(
                sourceOptions,
                TurnTakingOptionsResolver.ResolveFromSource(sourceOptions));
            return roomManager;
        }

        private static async Task InvokeConversationInputModeTransitionAsync(
            ConvaiRoomManager roomManager,
            string methodName,
            TurnTakingOptions currentSource,
            TurnTakingOptions nextSource)
        {
            var task = (Task)InvokePrivateMethod(
                roomManager,
                methodName,
                TurnTakingOptionsResolver.ResolveFromSource(currentSource),
                nextSource,
                TurnTakingOptionsResolver.ResolveFromSource(nextSource),
                CancellationToken.None);
            await task;
        }

        private sealed class TestVisionPublisher : MonoBehaviour, IVisionPublisher
        {
            public string VideoTrackName => "test-vision";
            public IVisionFrameSource FrameSource => null;
        }

        private sealed class RecordingConnectionCoordinator : IRoomConnectionCoordinator
        {
            private readonly Action _onDisconnect;

            public RecordingConnectionCoordinator(Action onDisconnect) => _onDisconnect = onDisconnect;

            public DomainSessionState CurrentState => DomainSessionState.Connected;
            public bool IsConnected => true;
            public RoomSession CurrentSession => RoomSession.Empty;

            public IConvaiOperation<RoomSession> ConnectAsync(
                RoomSessionConnectOptions options = null,
                CancellationToken ct = default) =>
                ConvaiOperation<RoomSession>.Succeeded(RoomSession.Empty);

            public IConvaiOperation<Unit> DisconnectAsync(CancellationToken ct = default)
            {
                _onDisconnect();
                return ConvaiOperation<Unit>.Succeeded(Unit.Value);
            }
        }
    }
}
