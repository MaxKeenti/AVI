using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Convai.CoreApi;
using Convai.Domain.Abstractions;
using Convai.Domain.DomainEvents.Narrative;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Modules.Narrative;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;
using ILogger = Convai.Domain.Logging.ILogger;

namespace Convai.Tests.EditMode.Runtime
{
    [TestFixture]
    public class ConvaiCharacterNarrativeDesignTests
    {
        private readonly List<GameObject> _createdObjects = new();
        private MockRoomAudioService _audioService;
        private MockRoomConnectionService _connectionService;
        private EventHub _eventHub;
        private MockAgentRegistry _agentRegistry;
        private TestLogger _logger;
        private QuietConsole _quiet;

        [SetUp]
        public void SetUp()
        {
            // Characters are created without a ConvaiManager, so ConvaiCharacter.OnValidate warns.
            _quiet = QuietConsole.HideWarnings();
            _eventHub = new EventHub(new ImmediateUnityScheduler());
            _connectionService = new MockRoomConnectionService();
            _audioService = new MockRoomAudioService();
            _agentRegistry = new MockAgentRegistry();
            _logger = new TestLogger();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in _createdObjects)
                if (go != null)
                    Object.DestroyImmediate(go);

            _createdObjects.Clear();
            _quiet.Dispose();
        }

        [Test]
        public void SetTemplateKeys_BeforeReady_FlushesWhenCharacterReady()
        {
            ConvaiCharacter character = CreateCharacter();

            character.NarrativeDesign.SetTemplateKey("PlayerName", "Rishav");
            character.NarrativeDesign.SetTemplateKeys(new Dictionary<string, string>
            {
                ["Quest"] = "Museum"
            });

            Assert.AreEqual(0, _connectionService.SentTemplateKeys.Count);

            MakeReady(character);

            Assert.AreEqual(1, _connectionService.SentTemplateKeys.Count);
            Assert.AreEqual("Rishav", _connectionService.SentTemplateKeys[0]["PlayerName"]);
            Assert.AreEqual("Museum", _connectionService.SentTemplateKeys[0]["Quest"]);
        }

        [Test]
        public void SetTemplateKeys_CharacterReadyBeforeConnected_FlushesOnceConnected()
        {
            // The room manager holds Connected until the room has connected, so bot-ready can come first.
            ConvaiCharacter character = CreateCharacter();
            character.NarrativeDesign.SetTemplateKey("PlayerName", "Rishav");

            _connectionService.RaiseState(Convai.Domain.DomainEvents.Session.SessionState.Connecting);
            _eventHub.Publish(CharacterReady.Create(character.CharacterId, $"participant-{character.CharacterId}"));
            Assert.AreEqual(0, _connectionService.SentTemplateKeys.Count);

            _connectionService.RaiseConnected();

            Assert.AreEqual(1, _connectionService.SentTemplateKeys.Count);
            Assert.AreEqual("Rishav", _connectionService.SentTemplateKeys[0]["PlayerName"]);
        }

        [Test]
        public void SetTemplateKeys_CharacterReadyBeforeConnected_ThrowingFlushDoesNotStopTheAnnouncement()
        {
            // The flush runs inside the room's Connected announcement, before the listeners after
            // this character and before the room raises Connected itself.
            ConvaiCharacter character = CreateCharacter();
            character.NarrativeDesign.SetTemplateKey("PlayerName", "Rishav");
            _connectionService.RaiseState(Convai.Domain.DomainEvents.Session.SessionState.Connecting);
            _eventHub.Publish(CharacterReady.Create(character.CharacterId, $"participant-{character.CharacterId}"));
            _connectionService.RefuseSend = _ => throw new InvalidOperationException("send");
            int laterListenerCalls = 0;
            _connectionService.OnSessionStateChanged += _ => laterListenerCalls++;

            Assert.DoesNotThrow(() => _connectionService.RaiseConnected());

            Assert.AreEqual(1, laterListenerCalls);
            Assert.AreEqual(1, _logger.ErrorMessages.Count(error => error.Contains("Sending pending updates on connect failed")));
        }

        [Test]
        public void InvokeTrigger_BeforeReady_QueuesSavedTriggerAndTrimsName()
        {
            ConvaiCharacter character = CreateCharacter();

            bool accepted = character.NarrativeDesign.InvokeTrigger(" open_gate ");

            Assert.IsTrue(accepted);
            Assert.AreEqual(0, _connectionService.SentNarrativeTriggers.Count);

            MakeReady(character);

            Assert.AreEqual(1, _connectionService.SentNarrativeTriggers.Count);
            ConvaiNarrativeTriggerRequest request = _connectionService.SentNarrativeTriggers[0];
            Assert.AreEqual(ConvaiNarrativeTriggerMode.SavedTrigger, request.Mode);
            Assert.AreEqual("trigger_name", request.WireFieldName);
            Assert.AreEqual("open_gate", request.WireFieldValue);
        }

        [Test]
        public void InvokeEvent_SendsInlineEventMessage()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);

            bool accepted = character.NarrativeDesign.InvokeEvent("Player inspected the artifact");

            Assert.IsTrue(accepted);
            Assert.AreEqual(1, _connectionService.SentNarrativeTriggers.Count);
            ConvaiNarrativeTriggerRequest request = _connectionService.SentNarrativeTriggers[0];
            Assert.AreEqual(ConvaiNarrativeTriggerMode.InlineEvent, request.Mode);
            Assert.AreEqual("trigger_message", request.WireFieldName);
            Assert.AreEqual("Player inspected the artifact", request.WireFieldValue);
        }

        [Test]
        public void InvokeSpeech_SendsScriptedSpeechWithSpeakTag()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);

            bool accepted = character.NarrativeDesign.InvokeSpeech("Welcome trainee");

            Assert.IsTrue(accepted);
            Assert.AreEqual(1, _connectionService.SentNarrativeTriggers.Count);
            ConvaiNarrativeTriggerRequest request = _connectionService.SentNarrativeTriggers[0];
            Assert.AreEqual(ConvaiNarrativeTriggerMode.ScriptedSpeech, request.Mode);
            Assert.AreEqual("trigger_message", request.WireFieldName);
            Assert.AreEqual("<speak>Welcome trainee</speak>", request.WireFieldValue);
        }

        [Test]
        public void QueuedTrigger_RefusedByConnectedRoom_IsDroppedAndDoesNotBlockLaterTriggers()
        {
            ConvaiCharacter character = CreateCharacter();
            character.NarrativeDesign.InvokeTrigger("first");
            character.NarrativeDesign.InvokeTrigger("oversized");
            character.NarrativeDesign.InvokeTrigger("third");
            _connectionService.RefuseSend = message =>
                message is ConvaiNarrativeTriggerRequest { WireFieldValue: "oversized" };

            MakeReady(character);
            MakeReady(character);

            CollectionAssert.AreEqual(
                new[] { "first", "third" },
                _connectionService.SentNarrativeTriggers.ConvertAll(request => request.WireFieldValue));
            Assert.AreEqual(1, _connectionService.RefusedSendCount, "a refused trigger is never retried");
        }

        [Test]
        public void InvokeTrigger_RefusedByConnectedRoom_ReturnsFalseWithoutQueueing()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            _connectionService.RefuseSend = _ => true;

            bool accepted = character.NarrativeDesign.InvokeTrigger("oversized");
            _connectionService.RefuseSend = null;
            MakeReady(character);

            Assert.IsFalse(accepted);
            Assert.AreEqual(0, _connectionService.SentNarrativeTriggers.Count);
        }

        [Test]
        public void InvokeTrigger_SendFailsWhileDisconnected_StaysQueuedForTheNextConnection()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            _connectionService.IsConnected = false;
            _connectionService.RefuseSend = _ => true;

            character.NarrativeDesign.InvokeTrigger("open_gate");
            _connectionService.RefuseSend = null;
            MakeReady(character);

            Assert.AreEqual(1, _connectionService.SentNarrativeTriggers.Count);
            Assert.AreEqual("open_gate", _connectionService.SentNarrativeTriggers[0].WireFieldValue);
        }

        [Test]
        public void InvokeTrigger_WhileAnotherCharacterIsTheTarget_IsQueuedUntilThisOneIs()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            _connectionService.NotTarget = _ => true;

            bool accepted = character.NarrativeDesign.InvokeTrigger("open_gate");
            Assert.IsTrue(accepted, "a held trigger is accepted, as one invoked before the character is ready is");
            Assert.AreEqual(0, _connectionService.SentNarrativeTriggers.Count);

            _connectionService.NotTarget = null;
            MakeReady(character);

            Assert.AreEqual(1, _connectionService.SentNarrativeTriggers.Count);
            Assert.AreEqual("open_gate", _connectionService.SentNarrativeTriggers[0].WireFieldValue);
        }

        [Test]
        public void SetTemplateKey_WhileAnotherCharacterIsTheTarget_IsSentWhenThisOneIs()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            _connectionService.NotTarget = _ => true;

            character.NarrativeDesign.SetTemplateKey("PlayerName", "Rishav");
            Assert.AreEqual(0, _connectionService.SentTemplateKeys.Count);

            _connectionService.NotTarget = null;
            MakeReady(character);

            Assert.AreEqual("Rishav", _connectionService.SentTemplateKeys[0]["PlayerName"]);
        }

        [Test]
        public void ProximityTrigger_WhileAnotherCharacterIsTheTarget_HoldsOneCopy()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            _connectionService.NotTarget = _ => true;
            ConvaiNarrativeDesignTrigger trigger = CreateNarrativeTriggerComponent(character);
            trigger.SetTriggerName("open_gate");
            trigger.SetActivationMode(TriggerActivationMode.Proximity);
            trigger.SetPlayerTransform(trigger.transform);
            MethodInfo update = typeof(ConvaiNarrativeDesignTrigger).GetMethod(
                "Update", BindingFlags.Instance | BindingFlags.NonPublic);

            for (int frame = 0; frame < 5; frame++) update!.Invoke(trigger, null);
            _connectionService.NotTarget = null;
            MakeReady(character);

            Assert.IsTrue(trigger.HasTriggered);
            Assert.AreEqual(1, _connectionService.SentNarrativeTriggers.Count, "one copy is held, not one per frame");
        }

        [Test]
        public void NarrativeDesignTriggerComponent_BeforeReady_IsHeldAndSentOnReady()
        {
            ConvaiCharacter character = CreateCharacter();
            ConvaiNarrativeDesignTrigger trigger = CreateNarrativeTriggerComponent(character);
            trigger.SetTriggerName("open_gate");
            int queued = 0;
            int activated = 0;
            trigger.OnTriggerQueued.AddListener(() => queued++);
            trigger.OnTriggerActivated.AddListener(() => activated++);

            Assert.IsTrue(trigger.InvokeTrigger());
            Assert.AreEqual(1, queued);
            Assert.AreEqual(1, activated, "activated means accepted, held or sent");
            Assert.IsTrue(trigger.HasTriggered);
            Assert.AreEqual(0, _connectionService.SentNarrativeTriggers.Count);

            MakeReady(character);

            Assert.AreEqual(1, _connectionService.SentNarrativeTriggers.Count);
            Assert.AreEqual("open_gate", _connectionService.SentNarrativeTriggers[0].WireFieldValue);
        }

        [Test]
        public void NarrativeDesignTriggerComponent_InvokedAgainWhileHeld_HoldsOneCopy()
        {
            ConvaiCharacter character = CreateCharacter();
            ConvaiNarrativeDesignTrigger trigger = CreateNarrativeTriggerComponent(character);
            trigger.SetTriggerName("open_gate");
            SetTriggerOnce(trigger, false);
            int queued = 0;
            trigger.OnTriggerQueued.AddListener(() => queued++);

            Assert.IsTrue(trigger.InvokeTrigger());
            Assert.IsTrue(trigger.InvokeTrigger(), "a repeat while held is ignored, not refused");
            MakeReady(character);

            Assert.AreEqual(1, queued);
            Assert.AreEqual(1, _connectionService.SentNarrativeTriggers.Count);

            Assert.IsTrue(trigger.InvokeTrigger());
            Assert.AreEqual(2, _connectionService.SentNarrativeTriggers.Count, "once ready, each invoke is sent");
        }

        [Test]
        public void NarrativeDesignTriggerComponent_HeldTriggerSentThenDisconnected_HoldsTheNextInvoke()
        {
            ConvaiCharacter character = CreateCharacter();
            ConvaiNarrativeDesignTrigger trigger = CreateNarrativeTriggerComponent(character);
            trigger.SetTriggerName("open_gate");
            SetTriggerOnce(trigger, false);
            int queued = 0;
            trigger.OnTriggerQueued.AddListener(() => queued++);

            Assert.IsTrue(trigger.InvokeTrigger());
            MakeReady(character);
            _connectionService.RaiseState(Convai.Domain.DomainEvents.Session.SessionState.Disconnected);

            Assert.IsTrue(trigger.InvokeTrigger());
            Assert.AreEqual(2, queued, "the first copy was sent, so the next one is held, not ignored");

            MakeReady(character);
            Assert.AreEqual(2, _connectionService.SentNarrativeTriggers.Count);
        }

        [Test]
        public void NarrativeDesignTriggerComponent_RefusedByCharacter_RaisesOnTriggerFailed()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            _connectionService.RefuseSend = _ => true;
            ConvaiNarrativeDesignTrigger trigger = CreateNarrativeTriggerComponent(character);
            trigger.SetTriggerName("open_gate");
            string failure = null;
            int activated = 0;
            trigger.OnTriggerFailed.AddListener(error => failure = error);
            trigger.OnTriggerActivated.AddListener(() => activated++);

            bool accepted;
            using (QuietConsole.HideAll()) accepted = trigger.InvokeTrigger();

            Assert.IsFalse(accepted);
            Assert.IsFalse(trigger.HasTriggered);
            Assert.AreEqual(0, activated);
            StringAssert.Contains("refused the trigger", failure);
        }

        [Test]
        public void HeldTriggers_BeyondTheLimit_DropTheOldestWithOneWarning()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            _connectionService.NotTarget = _ => true;

            for (int i = 0; i <= 16; i++)
                Assert.IsTrue(character.NarrativeDesign.InvokeTrigger($"trigger-{i}"));
            _connectionService.NotTarget = null;
            MakeReady(character);

            List<string> sent = _connectionService.SentNarrativeTriggers.ConvertAll(request => request.WireFieldValue);
            Assert.AreEqual(16, sent.Count);
            Assert.AreEqual("trigger-1", sent[0]);
            Assert.AreEqual("trigger-16", sent[^1]);
            Assert.AreEqual(1, _logger.WarningMessages.Count(warning => warning.Contains("16 narrative triggers")));
            Assert.IsFalse(_logger.WarningMessages.Any(warning => warning.Contains("trigger-")), "counts only");
        }

        [Test]
        public void CommandsMadeAsTheConversationArrives_GoOutAfterTheOnesHeld()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            _connectionService.SentCommandTypes.Clear();
            _connectionService.NotTarget = _ => true;
            character.NarrativeDesign.SetTemplateKey("PlayerName", "Rishav");
            character.NarrativeDesign.InvokeTrigger("first");

            // The room routes to this character before its own flush on the Confirmed event has run.
            _connectionService.NotTarget = null;
            character.NarrativeDesign.InvokeTrigger("second");
            character.NarrativeDesign.SetTemplateKey("PlayerName", "Kaan");

            CollectionAssert.AreEqual(
                new[] { "update-template-keys", "trigger-message", "trigger-message", "update-template-keys" },
                _connectionService.SentCommandTypes);
            CollectionAssert.AreEqual(
                new[] { "first", "second" },
                _connectionService.SentNarrativeTriggers.ConvertAll(request => request.WireFieldValue));
            Assert.AreEqual("Rishav", _connectionService.SentTemplateKeys[0]["PlayerName"]);
            Assert.AreEqual("Kaan", _connectionService.SentTemplateKeys[1]["PlayerName"]);
        }

        [Test]
        public void ConversationMovingToThisCharacter_SendsTheTemplateKeysAndTriggersItHeld()
        {
            ConvaiCharacter character = CreateCharacter();
            _connectionService.CurrentMultiCharacterSession = RosterWith(character);
            MakeReady(character);
            _connectionService.SentCommandTypes.Clear();
            _connectionService.NotTarget = _ => true;
            character.NarrativeDesign.SetTemplateKey("PlayerName", "Rishav");
            character.NarrativeDesign.InvokeTrigger("open_gate");
            Assert.IsEmpty(_connectionService.SentCommandTypes);

            _connectionService.NotTarget = null;
            _eventHub.Publish(ConversationTargetChanged.Create(
                ConversationTargetChangePhase.Confirmed, character.CharacterId, character.CharacterName, "membership-2"));

            CollectionAssert.AreEqual(new[] { "update-template-keys", "trigger-message" },
                _connectionService.SentCommandTypes);
        }

        [Test]
        public void RefusedMoveAwayFromThisCharacter_SendsTheTriggersItHeld()
        {
            ConvaiCharacter character = CreateCharacter();
            MultiCharacterRoomSession session = RosterWith(character);
            session.ApplyInteractionTarget("membership-2", 1);
            _connectionService.CurrentMultiCharacterSession = session;
            MakeReady(character);
            _connectionService.SentCommandTypes.Clear();
            // A move to the other character is pending, so the room holds this character's trigger.
            _connectionService.NotTarget = _ => true;
            character.NarrativeDesign.InvokeTrigger("open_gate");
            Assert.IsEmpty(_connectionService.SentCommandTypes);

            // The server refused the move: this character is still the conversation target.
            _connectionService.NotTarget = null;
            _eventHub.Publish(ConversationTargetChanged.Create(
                ConversationTargetChangePhase.Failed, "other-char", "Other", "membership-1", "refused"));

            CollectionAssert.AreEqual(new[] { "trigger-message" }, _connectionService.SentCommandTypes);
        }

        [Test]
        public void RefusedMoveToThisCharacter_KeepsTheTriggersItHeld()
        {
            ConvaiCharacter character = CreateCharacter();
            _connectionService.CurrentMultiCharacterSession = RosterWith(character);
            MakeReady(character);
            _connectionService.SentCommandTypes.Clear();
            _connectionService.NotTarget = _ => true;
            character.NarrativeDesign.InvokeTrigger("open_gate");

            _connectionService.NotTarget = null;
            _eventHub.Publish(ConversationTargetChanged.Create(
                ConversationTargetChangePhase.Failed, character.CharacterId, character.CharacterName, "membership-2",
                "refused"));

            Assert.IsEmpty(_connectionService.SentCommandTypes, "the other character is still the target");
        }

        [Test]
        public void SetTemplateKey_RefusedByConnectedRoom_IsNotRetriedOnTheNextFlush()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            _connectionService.RefuseSend = message => message is Dictionary<string, string>;

            Assert.IsFalse(character.NarrativeDesign.SetTemplateKey("PlayerName", "Rishav"));
            MakeReady(character);

            Assert.AreEqual(1, _connectionService.RefusedSendCount);
        }

        [Test]
        public void NarrativeSectionChanged_ForCharacter_UpdatesCurrentSectionAndRaisesEvents()
        {
            ConvaiCharacter character = CreateCharacter();
            int sectionChangedCount = 0;
            int sectionDataCount = 0;
            NarrativeSectionData receivedData = null;

            character.NarrativeDesign.OnSectionChanged += (_, _) => sectionChangedCount++;
            character.NarrativeDesign.OnSectionDataReceived += data =>
            {
                sectionDataCount++;
                receivedData = data;
            };

            _eventHub.Publish(NarrativeSectionChanged.Create(
                "section-1",
                character.CharacterId,
                "participant-char-1",
                "bt-code",
                "{\"mood\":\"calm\"}"));

            Assert.AreEqual("section-1", character.NarrativeDesign.CurrentSectionData.SectionId);
            Assert.AreEqual("bt-code", character.NarrativeDesign.CurrentSectionData.BehaviorTreeCode);
            Assert.AreEqual("{\"mood\":\"calm\"}", character.NarrativeDesign.CurrentSectionData.BehaviorTreeConstants);
            Assert.AreEqual(1, sectionChangedCount);
            Assert.AreEqual(1, sectionDataCount);
            Assert.AreSame(character.NarrativeDesign.CurrentSectionData, receivedData);
        }

        [Test]
        public void NarrativeSectionChanged_ForDifferentCharacter_IsIgnored()
        {
            ConvaiCharacter character = CreateCharacter();
            int sectionChangedCount = 0;

            character.NarrativeDesign.OnSectionChanged += (_, _) => sectionChangedCount++;

            _eventHub.Publish(NarrativeSectionChanged.Create("section-1", "other-character", "participant-other"));

            Assert.IsNull(character.NarrativeDesign.CurrentSectionData);
            Assert.AreEqual(0, sectionChangedCount);
        }

        [Test]
        public void NarrativeDesignManager_RaisesSectionUnityEventsForItsCharactersSectionChanges()
        {
            ConvaiCharacter character = CreateCharacter();
            var go = new GameObject("ConvaiNarrativeDesignManagerTests");
            _createdObjects.Add(go);
            var manager = go.AddComponent<ConvaiNarrativeDesignManager>();
            manager.SetCharacter(character);
            var sections = (List<UnitySectionEventConfig>)typeof(ConvaiNarrativeDesignManager)
                .GetField("_sectionConfigs", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(manager);
            var first = new UnitySectionEventConfig("section-1", "First");
            var second = new UnitySectionEventConfig("section-2", "Second");
            sections.Add(first);
            sections.Add(second);
            var raised = new List<string>();
            first.OnSectionStart.AddListener(() => raised.Add("start-1"));
            first.OnSectionEnd.AddListener(() => raised.Add("end-1"));
            second.OnSectionStart.AddListener(() => raised.Add("start-2"));
            manager.OnAnySectionChanged.AddListener(id => raised.Add($"any-{id}"));

            _eventHub.Publish(NarrativeSectionChanged.Create("section-1", character.CharacterId, "participant-char-1"));
            _eventHub.Publish(NarrativeSectionChanged.Create("section-2", "other-character", "participant-other"));
            _eventHub.Publish(NarrativeSectionChanged.Create("section-2", character.CharacterId, "participant-char-1"));

            CollectionAssert.AreEqual(
                new[] { "start-1", "any-section-1", "end-1", "start-2", "any-section-2" }, raised);
            Assert.AreEqual("section-2", manager.CurrentSectionID);
        }

        [Test]
        public void NarrativeDesignManager_SendsInspectorTemplateKeysOnceCharacterIsReady()
        {
            ConvaiCharacter character = CreateCharacter();
            var go = new GameObject("ConvaiNarrativeDesignManagerTests");
            _createdObjects.Add(go);
            var manager = go.AddComponent<ConvaiNarrativeDesignManager>();
            var keys = (List<UnityTemplateKeyConfig>)typeof(ConvaiNarrativeDesignManager)
                .GetField("_templateKeys", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(manager);
            keys.Add(new UnityTemplateKeyConfig("PlayerName", "Rishav"));
            keys.Add(new UnityTemplateKeyConfig(string.Empty, "ignored"));

            // Start is not called in Edit Mode; SetCharacter runs the same automatic send.
            manager.SetCharacter(character);
            Assert.AreEqual(0, _connectionService.SentTemplateKeys.Count);

            MakeReady(character);

            Assert.AreEqual(1, _connectionService.SentTemplateKeys.Count);
            CollectionAssert.AreEquivalent(
                new Dictionary<string, string> { ["PlayerName"] = "Rishav" },
                _connectionService.SentTemplateKeys[0]);
        }

        [Test]
        public void NarrativeDesignTriggerComponent_SelectedSavedTrigger_SendsNameOnly()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            ConvaiNarrativeDesignTrigger trigger = CreateNarrativeTriggerComponent(character);
            trigger.SetTrigger("trigger-1", "start_interview");
            trigger.SetAvailableTriggers(new List<NarrativeTriggerInfo>
            {
                new("trigger-1", "start_interview", "Saved trigger message", "section-1")
            }, null);

            bool accepted = trigger.InvokeTrigger();

            Assert.IsTrue(accepted);
            Assert.AreEqual(1, _connectionService.SentNarrativeTriggers.Count);
            ConvaiNarrativeTriggerRequest request = _connectionService.SentNarrativeTriggers[0];
            Assert.AreEqual(ConvaiNarrativeTriggerMode.SavedTrigger, request.Mode);
            Assert.AreEqual("trigger_name", request.WireFieldName);
            Assert.AreEqual("start_interview", request.WireFieldValue);
        }

        [Test]
        public void NarrativeDesignTriggerComponent_SetAvailableTriggers_ReselectsByTriggerId()
        {
            ConvaiCharacter character = CreateCharacter();
            ConvaiNarrativeDesignTrigger trigger = CreateNarrativeTriggerComponent(character);
            trigger.SetTrigger("trigger-1", "old_name");

            trigger.SetAvailableTriggers(new List<NarrativeTriggerInfo>
            {
                new("trigger-2", "other", "Other message", "section-2"),
                new("trigger-1", "new_name", "New message", "section-3")
            }, null);

            Assert.AreEqual("trigger-1", trigger.TriggerId);
            Assert.AreEqual("new_name", trigger.TriggerName);
        }

        [Test]
        public void NarrativeDesignTriggerComponent_SetAvailableTriggers_ClearsSelectionWhenTriggerMissing()
        {
            ConvaiCharacter character = CreateCharacter();
            ConvaiNarrativeDesignTrigger trigger = CreateNarrativeTriggerComponent(character);
            trigger.SetTrigger("trigger-1", "old_name");

            trigger.SetAvailableTriggers(new List<NarrativeTriggerInfo>
            {
                new("trigger-2", "other", "Other message", "section-2")
            }, null);

            Assert.IsTrue(string.IsNullOrEmpty(trigger.TriggerId));
            Assert.IsTrue(string.IsNullOrEmpty(trigger.TriggerName));
        }

        // A roster room in which the character holds membership-2; membership-1 belongs to a character not in the
        // scene and is the conversation target.
        private static MultiCharacterRoomSession RosterWith(ConvaiCharacter character) =>
            new(new RoomDetails(
                    "token",
                    "room-name",
                    "session-1",
                    "wss://room",
                    roomSessionId: "room-1",
                    activeMembershipId: "membership-1",
                    characters: new List<RoomCharacterDetails>
                    {
                        new JObject
                        {
                            ["membership_id"] = "membership-1",
                            ["character_id"] = "other-char",
                            ["participant_identity"] = "character:membership-1",
                            ["is_initial"] = true
                        }.ToObject<RoomCharacterDetails>(),
                        new JObject
                        {
                            ["membership_id"] = "membership-2",
                            ["character_id"] = character.CharacterId,
                            ["participant_identity"] = "character:membership-2"
                        }.ToObject<RoomCharacterDetails>()
                    }),
                new IConvaiCharacterAgent[] { character });

        private ConvaiCharacter CreateCharacter(string characterId = "char-1")
        {
            var go = new GameObject($"ConvaiCharacterNarrativeDesignTests_{characterId}");
            _createdObjects.Add(go);

            var character = go.AddComponent<ConvaiCharacter>();
            character.Configure(characterId, "Narrative Character");
            character.InjectDependencies(new ConvaiCharacterDependencies(
                _eventHub,
                _connectionService,
                _audioService,
                _agentRegistry,
                _logger));
            _agentRegistry.RegisterCharacter(character);
            return character;
        }

        private ConvaiNarrativeDesignTrigger CreateNarrativeTriggerComponent(ConvaiCharacter character)
        {
            var go = new GameObject($"ConvaiNarrativeDesignTriggerTests_{character.CharacterId}");
            _createdObjects.Add(go);
            var trigger = go.AddComponent<ConvaiNarrativeDesignTrigger>();
            trigger.SetCharacter(character);
            return trigger;
        }

        private static void SetTriggerOnce(ConvaiNarrativeDesignTrigger trigger, bool value) =>
            typeof(ConvaiNarrativeDesignTrigger)
                .GetField("_triggerOnce", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(trigger, value);

        private void MakeReady(ConvaiCharacter character)
        {
            _connectionService.RaiseConnected();
            _eventHub.Publish(CharacterReady.Create(character.CharacterId, $"participant-{character.CharacterId}"));
        }
    }
}
