using System;
using System.Collections.Generic;
using System.Linq;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Components;
using Convai.Runtime.Actions;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.Room;
using Convai.Shared.Actions;
using Convai.Domain.Types;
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
    public class ConvaiCharacterDynamicContextTests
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
            _eventHub = new EventHub(new ImmediateUnityScheduler());
            _connectionService = new MockRoomConnectionService();
            _audioService = new MockRoomAudioService();
            _agentRegistry = new MockAgentRegistry();
            _logger = new TestLogger();

            // Edit Mode characters have no ConvaiManager, so ConvaiCharacter.OnValidate warns by design.
            _quiet = QuietConsole.HideWarnings();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in _createdObjects)
                if (go != null)
                {
                    if (go.TryGetComponent(out ConvaiActionTarget target)) target.HandleDisable();
                    Object.DestroyImmediate(go);
                }

            _createdObjects.Clear();
            _quiet?.Dispose();
        }

        [Test]
        public void LargeRegistrySync_SplitsIndependentFieldsWithoutReplacingObjectChunks()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character);
            var source = character.GetComponent<ConvaiActionConfigSource>();
            source.Definitions[0].Description = new string('a', 6000);
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();
            for (int i = 0; i < 50; i++)
                character.Actions.RegisterObject("Part " + i, new string('d', 150));
            character.DynamicContext.Flush();
            var sent = _connectionService.SentDynamicContextUpdates;
            Assert.AreEqual(3, sent.Count);
            Assert.NotNull(sent[0].ActionConfig.Actions);
            Assert.IsNull(sent[0].ActionConfig.Objects);
            Assert.AreEqual(50, sent[1].ActionConfig.Objects.Count);
            Assert.IsNull(sent[1].ActionConfig.Actions);
            Assert.IsNull(sent[2].ActionConfig.Objects);
            Assert.IsEmpty(sent[2].ActionConfig.Characters);
            Assert.AreEqual(3, sent.Select(u => u.UpdateId).Distinct().Count());
            int Bytes(object patch) => System.Text.Encoding.UTF8.GetByteCount(Newtonsoft.Json.JsonConvert.SerializeObject(patch));
            Assert.Greater(Bytes(new { actions = sent[0].ActionConfig.Actions, objects = sent[1].ActionConfig.Objects }),
                ConvaiCharacter.MaxSingleActionConfigSyncBytes, "The fixture must be large enough to need the split.");
            foreach (var update in sent)
            {
                Assert.LessOrEqual(Bytes(update.ActionConfig), ConvaiCharacter.MaxSingleActionConfigSyncBytes);
                PublishActionAck(update, 1, update == sent[0] ? 0 : 50, 0, null);
            }
            Assert.AreEqual(50, character.ActionConfig.Objects.Count, "Every target survives acknowledgements.");
            Assert.AreEqual(1, character.ActionConfig.Actions.Count, "The actions update was committed too.");
            Assert.AreEqual(0, PendingRuntimeActionStateUpdates(character), "Every split update was acknowledged.");
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void LargeRegistrySync_MovesNamesBetweenListsInBothDirections(int localConfigMode)
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character);
            var source = character.GetComponent<ConvaiActionConfigSource>();
            source.Definitions[0].Description = new string('a', 6000);
            // Cover no session, a session without a local base (a connect that sent no action_config), and a
            // session with the source's local base. All three must preserve bindings through partial ACKs.
            if (localConfigMode > 0)
                character.BeginActionSession(new ConvaiActionSession(
                    character.GetServerSharedActionConfig(),
                    localConfigMode == 2 ? source.BuildRuntimeResolutionConfig() : null,
                    source.GetEffectiveDefinitions(requireExecutable: true)));
            MakeReady(character);
            for (int i = 0; i < 50; i++)
                character.Actions.RegisterObject("Part " + i, new string('d', 150));
            ConvaiActionTarget alice = CreateBoundActionTarget("Alice", ConvaiActionTargetKind.Object);
            ConvaiActionTarget bob = CreateBoundActionTarget("Bob", ConvaiActionTargetKind.Character);
            alice.HandleEnable(); // EditMode does not call OnEnable on a plain MonoBehaviour.
            bob.HandleEnable();
            character.MarkPendingActionConfigSync();
            _connectionService.SentDynamicContextUpdates.Clear();
            character.DynamicContext.Flush();
            var sent = _connectionService.SentDynamicContextUpdates;
            Assert.AreEqual(3, sent.Count, "No name moves yet: actions, objects, characters.");
            PublishActionAck(sent[0], 1, 0, 0, null);
            PublishActionAck(sent[1], 1, 51, 0, null);
            PublishActionAck(sent[2], 1, 51, 1, null);
            AssertRuntimeTargetBinding(character, alice);
            AssertRuntimeTargetBinding(character, bob);
            Assert.AreEqual(0, PendingRuntimeActionStateUpdates(character));
            sent.Clear();

            // In one batch Bob turns from a character into an object, and Alice the other way.
            bob.HandleDisable();
            bob.Kind = ConvaiActionTargetKind.Object;
            bob.HandleEnable();
            alice.HandleDisable();
            alice.Kind = ConvaiActionTargetKind.Character;
            alice.HandleEnable();
            character.MarkPendingActionConfigSync();
            character.DynamicContext.Flush();

            Assert.AreEqual(4, sent.Count, "Bob waits for the characters update, then a second objects update adds him.");
            Assert.NotNull(sent[0].ActionConfig.Actions);
            CollectionAssert.DoesNotContain(sent[1].ActionConfig.Objects.Select(o => o.Name).ToList(), "Bob");
            CollectionAssert.DoesNotContain(sent[1].ActionConfig.Objects.Select(o => o.Name).ToList(), "Alice");
            Assert.AreEqual(new[] { "Alice" }, sent[2].ActionConfig.Characters.Select(c => c.Name).ToArray());
            CollectionAssert.Contains(sent[3].ActionConfig.Objects.Select(o => o.Name).ToList(), "Bob");
            PublishActionAck(sent[0], 1, 51, 1, null);
            PublishActionAck(sent[1], 1, 50, 1, null);
            PublishActionAck(sent[2], 1, 50, 1, null);
            PublishActionAck(sent[3], 1, 51, 1, null);

            ConvaiActionConfig config = character.ActionConfig;
            CollectionAssert.Contains(config.Objects.Select(o => o.Name).ToList(), "Bob");
            CollectionAssert.DoesNotContain(config.Objects.Select(o => o.Name).ToList(), "Alice");
            Assert.AreEqual(new[] { "Alice" }, config.Characters.Select(c => c.Name).ToArray());
            Assert.AreEqual(0, PendingRuntimeActionStateUpdates(character));
            AssertRuntimeTargetBinding(character, alice);
            AssertRuntimeTargetBinding(character, bob);

            sent.Clear();
            alice.HandleDisable();
            bob.HandleDisable();
            character.MarkPendingActionConfigSync();
            character.DynamicContext.Flush();
            Assert.AreEqual(3, sent.Count);
            PublishActionAck(sent[0], 1, 51, 1, null);
            PublishActionAck(sent[1], 1, 50, 1, null);
            PublishActionAck(sent[2], 1, 50, 0, null);
            Assert.AreEqual(50, character.ActionConfig.Objects.Count);
            Assert.IsEmpty(character.ActionConfig.Characters);
            Assert.IsFalse(character.GetRuntimeActionConfig().Objects.Any(o => o.Name == "Alice" || o.Name == "Bob"));
            Assert.IsEmpty(character.GetRuntimeActionConfig().Characters);
            Assert.AreEqual(0, PendingRuntimeActionStateUpdates(character));
        }

        private ConvaiActionTarget CreateBoundActionTarget(string name, ConvaiActionTargetKind kind)
        {
            var go = new GameObject("DynamicContextTests_" + name);
            _createdObjects.Add(go);
            var target = go.AddComponent<ConvaiActionTarget>();
            target.TargetName = name;
            target.Kind = kind;
            target.Aliases = new List<string> { "alias-" + name };
            target.InteractionPoint = go.transform;
            return target;
        }

        private static void AssertRuntimeTargetBinding(ConvaiCharacter character, ConvaiActionTarget target)
        {
            ConvaiActionTargetSnapshot binding = character.Actions.Targets.Single(t => t.Name == target.TargetName);
            Assert.AreEqual(target.Kind, binding.Kind);
            Assert.AreSame(target.gameObject, binding.GameObjectReference);
            Assert.AreSame(target.transform, binding.InteractionPoint);
            CollectionAssert.AreEqual(target.Aliases, binding.Aliases);
        }

        [Test]
        public void LargeRegistrySync_WithAListTooLargeForOneUpdate_SendsNothing()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character);
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();
            for (int i = 0; i < 100; i++)
                character.Actions.RegisterObject("Part " + i, new string('d', 150));

            character.DynamicContext.Flush();
            character.DynamicContext.Flush();

            Assert.IsEmpty(_connectionService.SentDynamicContextUpdates,
                "The server must not receive the actions without the objects that belong to them.");
        }

        [Test]
        public void LargeRegistrySync_ThatWouldBeRejectedWhole_SendsNoPart()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character);
            character.GetComponent<ConvaiActionConfigSource>().Definitions[0].Description = new string('a', 6000);
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();
            for (int i = 0; i < 50; i++)
                character.Actions.RegisterObject("Part " + i, new string('d', 150));
            character.Actions.RegisterObject("Twin", "a pump");
            character.Actions.RegisterCharacter("Twin", "an engineer");

            character.DynamicContext.Flush();

            Assert.IsEmpty(_connectionService.SentDynamicContextUpdates,
                "An object and a character with one name are rejected together; no part of the sync may go out.");
            Assert.AreEqual(0, PendingRuntimeActionStateUpdates(character));
        }

        private static int PendingRuntimeActionStateUpdates(ConvaiCharacter character) =>
            ((System.Collections.ICollection)typeof(ConvaiCharacter).GetField("_pendingRuntimeActionStateUpdates",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(character)).Count;

        [Test]
        public void Flush_ActionTargetsOnly_StartsANewBatchForTheNextRemovalBurst()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character);
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();
            for (int i = 0; i < 32; i++) character.Actions.RegisterObject("Part " + i, string.Empty);

            // The previous target-only window has reached its maximum deadline. There is no
            // tracked text batch whose cleanup could reset that shared timer for us.
            SetPrivateField(character, "_dynamicContextBatchWindowStartTime", Mathf.Max(0f, Time.unscaledTime - 10f));
            SetPrivateField(character, "_dynamicContextNextFlushTime", Time.unscaledTime - 1f);
            character.DynamicContext.Flush();
            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            Assert.Less((float)typeof(ConvaiCharacter).GetField("_dynamicContextBatchWindowStartTime",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .GetValue(character), 0f, "an action-only flush must consume the previous window");

            for (int i = 0; i < 32; i++) character.Actions.UnregisterTarget("Part " + i);
            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count,
                "a removal burst must stage one update, not send a full config per part");
            // EditMode does not advance Unity coroutines: step the scheduled iterator once.
            // A stale deadline completes it synchronously; a new window must yield first.
            var pending = (System.Collections.IEnumerator)typeof(ConvaiCharacter).GetMethod(
                "FlushDynamicContextAfterDelay", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic).Invoke(character, null);
            Assert.IsTrue(pending.MoveNext(), "the next burst must wait for its batching window");
            (pending as IDisposable)?.Dispose();
            character.DynamicContext.Flush();
            Assert.AreEqual(2, _connectionService.SentDynamicContextUpdates.Count);
            Assert.IsEmpty(_connectionService.SentDynamicContextUpdates[1].ActionConfig.Objects);
        }

        [Test]
        public void SetState_NewStateWhileReady_AppendsTrackedState()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);

            character.DynamicContext.SetState("Health", "100");

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);

            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            AssertUpdate(
                _connectionService.SentDynamicContextUpdates[0],
                "Health is 100",
                ConvaiContextUpdateMode.Replace,
                ConvaiRespondMode.Silent);
            AssertHasUpdateId(_connectionService.SentDynamicContextUpdates[0]);
        }

        [Test]
        public void Flush_BatchRefusedByConnectedRoom_IsDroppedAndLaterChangesAreSent()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            _connectionService.RefuseSend = message =>
                message is ConvaiDynamicContextUpdate update && update.Text?.Contains("oversized") == true;

            character.DynamicContext.SetState("Notes", "oversized");
            character.DynamicContext.Flush();
            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.RefusedSendCount, "a refused batch is never retried");

            character.DynamicContext.SetState("Notes", "short");
            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            AssertUpdate(
                _connectionService.SentDynamicContextUpdates[0],
                "Notes is short",
                ConvaiContextUpdateMode.Replace,
                ConvaiRespondMode.Silent);
        }

        [Test]
        public void Flush_BatchFailsWhileDisconnected_StaysPendingForTheNextFlush()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            _connectionService.IsConnected = false;
            _connectionService.RefuseSend = _ => true;

            character.DynamicContext.SetState("Health", "100");
            character.DynamicContext.Flush();
            _connectionService.IsConnected = true;
            _connectionService.RefuseSend = null;
            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            Assert.AreEqual("Health is 100", _connectionService.SentDynamicContextUpdates[0].Text);
        }

        [Test]
        public void Flush_WhileAnotherCharacterIsTheTarget_KeepsTheBatchUntilThisOneIs()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            _connectionService.NotTarget = _ => true;

            character.DynamicContext.SetState("Health", "100");
            character.DynamicContext.Flush();
            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);

            _connectionService.NotTarget = null;
            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            Assert.AreEqual("Health is 100", _connectionService.SentDynamicContextUpdates[0].Text);
            Assert.AreEqual(1, _connectionService.CommandCharacters.Count);
            Assert.AreSame(character, _connectionService.CommandCharacters[0]);
        }

        [Test]
        public void SetState_ChangedStateWhileReady_CoalescesToSingleReplaceOnFlush()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            character.DynamicContext.SetState("Health", "100");
            character.DynamicContext.Flush();
            _connectionService.SentDynamicContextUpdates.Clear();

            character.DynamicContext.SetState("Health", "50", ConvaiRespondMode.MustRespond);

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);

            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            AssertUpdate(
                _connectionService.SentDynamicContextUpdates[0],
                "Health is 50\nHealth changed from 100 to 50",
                ConvaiContextUpdateMode.Replace,
                ConvaiRespondMode.MustRespond);
            AssertHasUpdateId(_connectionService.SentDynamicContextUpdates[0]);
        }

        [Test]
        public void SetStates_MixedBatchWhileReady_CoalescesToSingleReplaceOnFlush()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            character.DynamicContext.SetState("Health", "100");
            character.DynamicContext.Flush();
            _connectionService.SentDynamicContextUpdates.Clear();

            character.DynamicContext.SetStates(new Dictionary<string, string>
            {
                ["Health"] = "50",
                ["Ammo"] = "6"
            }, ConvaiRespondMode.MustRespond);

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);

            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            AssertUpdate(
                _connectionService.SentDynamicContextUpdates[0],
                "Health is 50\nHealth changed from 100 to 50\nAmmo is 6",
                ConvaiContextUpdateMode.Replace,
                ConvaiRespondMode.MustRespond);
            AssertHasUpdateId(_connectionService.SentDynamicContextUpdates[0]);
        }

        [Test]
        public void AddEvent_WhileReady_AppendsRawEvent()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);

            character.DynamicContext.AddEvent("Door opened");

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);

            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            AssertUpdate(
                _connectionService.SentDynamicContextUpdates[0],
                "Door opened",
                ConvaiContextUpdateMode.Replace,
                ConvaiRespondMode.Auto);
            AssertHasUpdateId(_connectionService.SentDynamicContextUpdates[0]);
        }

        [Test]
        public void BatchedUpdates_StateLastWins_EventDedupes_AttentionLastWins_AndReactionAggregates()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "door", "lever");
            MakeReady(character);

            character.DynamicContext.SetState("Health", "100", ConvaiRespondMode.Silent);
            character.DynamicContext.SetState("Health", "80", ConvaiRespondMode.Auto);
            character.DynamicContext.AddEvent("Door opened", ConvaiRespondMode.Auto);
            character.DynamicContext.AddEvent("Door opened", ConvaiRespondMode.Auto);
            character.DynamicContext.SetCurrentAttentionObject("door", ConvaiRespondMode.Silent);
            character.DynamicContext.SetCurrentAttentionObject("lever", ConvaiRespondMode.MustRespond);

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);

            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            ConvaiDynamicContextUpdate update = _connectionService.SentDynamicContextUpdates[0];
            AssertUpdate(
                update,
                "Door opened\nHealth is 80",
                ConvaiContextUpdateMode.Replace,
                ConvaiRespondMode.MustRespond);
            Assert.AreEqual("lever", update.CurrentAttentionObject);
            AssertHasUpdateId(update);
        }

        [Test]
        public void SetCurrentAttentionObject_WithoutActionConfigObjects_DoesNotSendUpdate()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);

            character.DynamicContext.SetCurrentAttentionObject("lever");
            character.DynamicContext.Flush();

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);
        }

        [Test]
        public void RemoveState_WhileReady_SendsCanonicalReplace()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            character.DynamicContext.SetState("Health", "100");
            character.DynamicContext.Flush();
            _connectionService.SentDynamicContextUpdates.Clear();

            character.DynamicContext.RemoveState("Health");

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);

            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            AssertUpdate(
                _connectionService.SentDynamicContextUpdates[0],
                string.Empty,
                ConvaiContextUpdateMode.Replace,
                ConvaiRespondMode.Silent);
            AssertHasUpdateId(_connectionService.SentDynamicContextUpdates[0]);
        }

        [Test]
        public void Reset_WhileReady_SendsReset()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            character.DynamicContext.SetState("Health", "100");
            character.DynamicContext.Flush();
            _connectionService.SentDynamicContextUpdates.Clear();

            character.DynamicContext.Reset(removeStatic: true);

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);

            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            AssertUpdate(
                _connectionService.SentDynamicContextUpdates[0],
                null,
                ConvaiContextUpdateMode.Reset,
                ConvaiRespondMode.Silent);
            Assert.IsTrue(_connectionService.SentDynamicContextUpdates[0].RemoveStatic);
            AssertHasUpdateId(_connectionService.SentDynamicContextUpdates[0]);
        }

        [Test]
        public void GeneratedUpdates_UseUniqueUpdateIds()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);

            character.DynamicContext.SetState("Health", "100");
            character.DynamicContext.Flush();
            string firstUpdateId = _connectionService.SentDynamicContextUpdates[0].UpdateId;

            character.DynamicContext.SetState("Health", "50");
            character.DynamicContext.Flush();
            string secondUpdateId = _connectionService.SentDynamicContextUpdates[1].UpdateId;

            AssertHasUpdateId(_connectionService.SentDynamicContextUpdates[0]);
            AssertHasUpdateId(_connectionService.SentDynamicContextUpdates[1]);
            Assert.AreNotEqual(firstUpdateId, secondUpdateId);
        }

        [Test]
        public void PreReadyTrackedUpdates_FlushOneCanonicalReplace_OnCharacterReady()
        {
            ConvaiCharacter character = CreateCharacter();

            character.DynamicContext.SetState("Health", "100");
            character.DynamicContext.AddEvent("Door opened");

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);

            MakeReady(character);

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            AssertUpdate(
                _connectionService.SentDynamicContextUpdates[0],
                "Door opened\nHealth is 100",
                ConvaiContextUpdateMode.Replace,
                ConvaiRespondMode.Auto);
            AssertHasUpdateId(_connectionService.SentDynamicContextUpdates[0]);
        }

        [Test]
        public void PreReadyReset_FlushesDeferredReset_OnCharacterReady()
        {
            ConvaiCharacter character = CreateCharacter();

            character.DynamicContext.SetState("Health", "100");
            character.DynamicContext.Reset();

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);

            MakeReady(character);

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            AssertUpdate(
                _connectionService.SentDynamicContextUpdates[0],
                null,
                ConvaiContextUpdateMode.Reset,
                ConvaiRespondMode.Silent);
            AssertHasUpdateId(_connectionService.SentDynamicContextUpdates[0]);
        }

        [Test]
        public void DisconnectReconnect_ReflushesCanonicalTrackedContext()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            character.DynamicContext.SetState("Health", "100");
            _connectionService.SentDynamicContextUpdates.Clear();

            _connectionService.RaiseConnectionFailed();
            _connectionService.RaiseConnected();
            _eventHub.Publish(CharacterReady.Create(character.CharacterId, $"participant-{character.CharacterId}"));

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            AssertUpdate(
                _connectionService.SentDynamicContextUpdates[0],
                "Health is 100",
                ConvaiContextUpdateMode.Replace,
                ConvaiRespondMode.Silent);
            AssertHasUpdateId(_connectionService.SentDynamicContextUpdates[0]);
        }

        [Test]
        public void PendingSync_WithEmptyCanonicalContext_SendsEmptyReplace_OnReconnect()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            character.DynamicContext.SetState("Health", "100");
            _connectionService.SentDynamicContextUpdates.Clear();

            _connectionService.RaiseConnectionFailed();
            character.DynamicContext.RemoveState("Health");

            _connectionService.RaiseConnected();
            _eventHub.Publish(CharacterReady.Create(character.CharacterId, $"participant-{character.CharacterId}"));

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            AssertUpdate(
                _connectionService.SentDynamicContextUpdates[0],
                string.Empty,
                ConvaiContextUpdateMode.Replace,
                ConvaiRespondMode.Silent);
            AssertHasUpdateId(_connectionService.SentDynamicContextUpdates[0]);
        }

        [Test]
        public void RawApply_WhenNotInConversation_DoesNotSendOrQueue()
        {
            ConvaiCharacter character = CreateCharacter();

            character.DynamicContext.Apply(new ConvaiDynamicContextUpdate("raw update"));

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);

            MakeReady(character);

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);
        }

        [Test]
        public void RawApply_WhenReady_SendsTypedUpdate()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);

            character.DynamicContext.Apply(new ConvaiDynamicContextUpdate(
                "full raw context",
                ConvaiContextUpdateMode.Replace,
                ConvaiRespondMode.MustRespond));

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            AssertUpdate(
                _connectionService.SentDynamicContextUpdates[0],
                "full raw context",
                ConvaiContextUpdateMode.Replace,
                ConvaiRespondMode.MustRespond);
        }

        [Test]
        public void RawApply_ActionConfigObjectPatch_PreservesExistingActions()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "cube");
            MakeReady(character);

            character.DynamicContext.Apply(new ConvaiDynamicContextUpdate(
                null,
                reaction: ConvaiRespondMode.Silent,
                actionConfig: new ConvaiActionConfigPatch
                {
                    Objects = new List<ConvaiActionObjectDefinition>
                    {
                        new() { Name = "lever" }
                    }
                }));

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            Assert.AreEqual("cube", character.ActionConfig.Objects[0].Name, "Send must not mutate confirmed state.");

            PublishActionAck(_connectionService.SentDynamicContextUpdates[0], 1, 1, 0, null);

            ConvaiActionConfig runtimeConfig = character.ActionConfig;
            Assert.AreEqual(1, runtimeConfig.Actions.Count);
            Assert.AreEqual("Move To", runtimeConfig.Actions[0]);
            Assert.AreEqual(1, runtimeConfig.Objects.Count);
            Assert.AreEqual("lever", runtimeConfig.Objects[0].Name);
        }

        [Test]
        public void RawApply_ActionConfigAttentionPatch_ValidatesAgainstActiveObjects()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "lever");
            MakeReady(character);

            character.DynamicContext.Apply(new ConvaiDynamicContextUpdate(
                null,
                reaction: ConvaiRespondMode.Silent,
                actionConfig: new ConvaiActionConfigPatch
                {
                    CurrentAttentionObject = "lever"
                }));

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            Assert.IsNull(character.ActionConfig.CurrentAttentionObject, "Send must not mutate confirmed state.");

            PublishActionAck(_connectionService.SentDynamicContextUpdates[0], 1, 1, 0, "lever");

            ConvaiActionConfig runtimeConfig = character.ActionConfig;
            Assert.AreEqual("lever", runtimeConfig.CurrentAttentionObject);
            Assert.AreEqual(1, runtimeConfig.Actions.Count);
            Assert.AreEqual("Move To", runtimeConfig.Actions[0]);
            Assert.AreEqual(1, runtimeConfig.Objects.Count);
            Assert.AreEqual("lever", runtimeConfig.Objects[0].Name);
        }

        [Test]
        public void RawApply_ActionConfigExplicitEmptyActions_ClearsActiveActions()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "cube");
            MakeReady(character);

            character.DynamicContext.Apply(new ConvaiDynamicContextUpdate(
                null,
                reaction: ConvaiRespondMode.Silent,
                actionConfig: new ConvaiActionConfigPatch
                {
                    Actions = new List<string>()
                }));

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            Assert.AreEqual(1, character.ActionConfig.Actions.Count, "Send must not mutate confirmed state.");

            PublishActionAck(_connectionService.SentDynamicContextUpdates[0], 0, 1, 0, null);

            ConvaiActionConfig runtimeConfig = character.ActionConfig;
            Assert.AreEqual(0, runtimeConfig.Actions.Count);
            Assert.AreEqual(0, character.ActionDefinitions.Count, "Public definitions must follow the confirmed request-level subset.");
            Assert.AreEqual(1, character.GetRuntimeActionDefinitionCatalog().Count, "Safety catalog must retain locally executable fallback definitions.");
            Assert.AreEqual(1, runtimeConfig.Objects.Count);
            Assert.AreEqual("cube", runtimeConfig.Objects[0].Name);
        }

        [Test]
        public void ActionConfigPatchReconciler_PreservesOmittedFieldsAndReplacesOrClearsProvidedFields()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "Cube");
            var player = new GameObject("Player binding");
            _createdObjects.Add(player);
            var current = new ConvaiActionConfig
            {
                Actions = new List<string> { "Move To" },
                Objects = new List<ConvaiActionObjectDefinition>
                {
                    new() { Name = "Cube", Description = " old cube ", GameObjectReference = character.gameObject }
                },
                Characters = new List<ConvaiActionCharacterDefinition>
                {
                    new() { Name = "Player", Bio = " old bio ", GameObjectReference = player }
                },
                CurrentAttentionObject = "Cube"
            };

            bool rebound = ConvaiActionConfigPatchReconciler.TryReconcile(
                current,
                new ConvaiActionConfigPatch
                {
                    Objects = new List<ConvaiActionObjectDefinition>
                    {
                        new()
                        {
                            Name = "  cube  ",
                            Description = "  updated cube  "
                        }
                    }
                },
                null,
                character.GetRuntimeActionDefinitionCatalog(),
                out ConvaiActionConfigReconciliation reboundResult,
                out string reboundError);

            Assert.IsTrue(rebound, reboundError);
            CollectionAssert.AreEqual(new[] { "Move To" }, reboundResult.Snapshot.Actions);
            Assert.AreEqual("cube", reboundResult.Snapshot.Objects[0].Name);
            Assert.AreEqual("updated cube", reboundResult.Snapshot.Objects[0].Description);
            Assert.AreSame(character.gameObject, reboundResult.Snapshot.Objects[0].GameObjectReference);
            Assert.AreEqual("Player", reboundResult.Snapshot.Characters[0].Name);
            Assert.AreEqual("old bio", reboundResult.Snapshot.Characters[0].Bio);
            Assert.AreSame(player, reboundResult.Snapshot.Characters[0].GameObjectReference);
            Assert.AreEqual("cube", reboundResult.Snapshot.CurrentAttentionObject);
            Assert.IsNull(reboundResult.Patch.Actions, "Omitted actions must stay omitted on the wire patch.");
            Assert.IsNull(reboundResult.Patch.Characters, "Omitted characters must stay omitted on the wire patch.");

            bool replaced = ConvaiActionConfigPatchReconciler.TryReconcile(
                reboundResult.Snapshot,
                new ConvaiActionConfigPatch
                {
                    Objects = new List<ConvaiActionObjectDefinition>
                    {
                        new()
                        {
                            Name = "  Lever  ",
                            Description = "  metal lever  ",
                            GameObjectReference = character.gameObject
                        }
                    }
                },
                null,
                character.GetRuntimeActionDefinitionCatalog(),
                out ConvaiActionConfigReconciliation first,
                out string firstError);

            Assert.IsTrue(replaced, firstError);
            CollectionAssert.AreEqual(new[] { "Move To" }, first.Snapshot.Actions);
            Assert.AreEqual("Lever", first.Snapshot.Objects[0].Name);
            Assert.AreEqual("metal lever", first.Snapshot.Objects[0].Description);
            Assert.AreSame(character.gameObject, first.Snapshot.Objects[0].GameObjectReference);
            Assert.AreEqual("Player", first.Snapshot.Characters[0].Name);
            Assert.AreSame(player, first.Snapshot.Characters[0].GameObjectReference);
            Assert.IsNull(first.Snapshot.CurrentAttentionObject, "Replacing objects must clear stale attention.");
            Assert.IsNull(first.Patch.Actions, "Omitted actions must stay omitted on the wire patch.");

            bool cleared = ConvaiActionConfigPatchReconciler.TryReconcile(
                first.Snapshot,
                new ConvaiActionConfigPatch
                {
                    Actions = new List<string>(),
                    Characters = new List<ConvaiActionCharacterDefinition>
                    {
                        new() { Name = "  Guide  ", Bio = "  helps player  " }
                    },
                    CurrentAttentionObject = string.Empty
                },
                null,
                character.GetRuntimeActionDefinitionCatalog(),
                out ConvaiActionConfigReconciliation second,
                out string secondError);

            Assert.IsTrue(cleared, secondError);
            Assert.AreEqual(0, second.Snapshot.Actions.Count);
            Assert.AreEqual("Lever", second.Snapshot.Objects[0].Name, "Omitted objects must be preserved.");
            Assert.AreEqual("Guide", second.Snapshot.Characters[0].Name);
            Assert.AreEqual("helps player", second.Snapshot.Characters[0].Bio);
            Assert.IsNull(second.Snapshot.CurrentAttentionObject);
            Assert.IsNull(second.Patch.Objects);

            Assert.IsTrue(ConvaiActionConfigPatchReconciler.TryReconcile(
                second.Snapshot,
                new ConvaiActionConfigPatch
                {
                    Characters = new List<ConvaiActionCharacterDefinition>()
                },
                null,
                character.GetRuntimeActionDefinitionCatalog(),
                out ConvaiActionConfigReconciliation third,
                out string thirdError), thirdError);
            Assert.AreEqual(0, third.Snapshot.Characters.Count);
            Assert.AreEqual("Lever", third.Snapshot.Objects[0].Name);

            Assert.IsTrue(ConvaiActionConfigPatchReconciler.TryReconcile(
                third.Snapshot,
                new ConvaiActionConfigPatch
                {
                    Objects = new List<ConvaiActionObjectDefinition>()
                },
                null,
                character.GetRuntimeActionDefinitionCatalog(),
                out ConvaiActionConfigReconciliation fourth,
                out string fourthError), fourthError);
            Assert.AreEqual(0, fourth.Snapshot.Objects.Count);
            Assert.AreEqual(0, fourth.Snapshot.Characters.Count);
        }

        [Test]
        public void ActionConfigPatchReconciler_TopLevelAttentionWinsAndUsesAuthoredCasing()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "Lever", "Cube");
            ConvaiActionConfig current = character.ActionConfig;

            bool valid = ConvaiActionConfigPatchReconciler.TryReconcile(
                current,
                new ConvaiActionConfigPatch { CurrentAttentionObject = "Cube" },
                new ConvaiActionObjectDefinition { Name = " lever " },
                character.GetRuntimeActionDefinitionCatalog(),
                out ConvaiActionConfigReconciliation result,
                out string error);

            Assert.IsTrue(valid, error);
            Assert.AreEqual("Lever", result.Snapshot.CurrentAttentionObject);
            Assert.AreEqual("Lever", result.TopLevelAttentionObject);
        }

        [Test]
        public void ActionConfigPatchReconciler_RejectsBlankActionsAndInvalidTargetNames()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "Cube");
            ConvaiActionConfig current = character.ActionConfig;
            IReadOnlyList<ConvaiActionDefinition> catalog = character.GetRuntimeActionDefinitionCatalog();

            Assert.IsFalse(ConvaiActionConfigPatchReconciler.TryReconcile(
                current,
                new ConvaiActionConfigPatch { Actions = new List<string> { "  " } },
                null,
                catalog,
                out _,
                out _));
            Assert.IsFalse(ConvaiActionConfigPatchReconciler.TryReconcile(
                current,
                new ConvaiActionConfigPatch { Actions = new List<string> { null } },
                null,
                catalog,
                out _,
                out _));
            Assert.IsFalse(ConvaiActionConfigPatchReconciler.TryReconcile(
                current,
                new ConvaiActionConfigPatch
                {
                    Objects = new List<ConvaiActionObjectDefinition>
                    {
                        new() { Name = "Cube" },
                        new() { Name = " cube " }
                    }
                },
                null,
                catalog,
                out _,
                out _));
            Assert.IsFalse(ConvaiActionConfigPatchReconciler.TryReconcile(
                current,
                new ConvaiActionConfigPatch
                {
                    Characters = new List<ConvaiActionCharacterDefinition> { null }
                },
                null,
                catalog,
                out _,
                out _));
        }

        [Test]
        public void RawApply_InvalidMixedActionPatch_DoesNotSendOrMutateConfirmedState()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "Cube");
            MakeReady(character);

            character.DynamicContext.Apply(new ConvaiDynamicContextUpdate(
                "Mixed text must also be rejected.",
                actionConfig: new ConvaiActionConfigPatch
                {
                    Actions = new List<string> { "Fly To" },
                    Objects = new List<ConvaiActionObjectDefinition>
                    {
                        new() { Name = "Moon" }
                    }
                }));

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);
            CollectionAssert.AreEqual(new[] { "Move To" }, character.ActionConfig.Actions);
            Assert.AreEqual("Cube", character.ActionConfig.Objects[0].Name);
        }

        [Test]
        public void RawApply_UnsupportedAttentionType_DoesNotSend()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "Cube");
            MakeReady(character);

            character.DynamicContext.Apply(new ConvaiDynamicContextUpdate(
                "Unsupported attention payload",
                currentAttentionObject: new object()));

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);
        }

        [Test]
        public void RawApply_SessionWithoutConnectConfig_BecomesActionEnabledOnlyAfterAck()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "Cube");
            character.BeginActionSession(new ConvaiActionSession(null, null,
                character.GetActionConfigSource().GetEffectiveDefinitions(requireExecutable: true)));
            MakeReady(character);

            character.DynamicContext.Apply(new ConvaiDynamicContextUpdate(
                null,
                actionConfig: new ConvaiActionConfigPatch
                {
                    Actions = new List<string> { " Move To " },
                    Objects = new List<ConvaiActionObjectDefinition>
                    {
                        new() { Name = " Cube ", GameObjectReference = character.gameObject }
                    }
                }));

            Assert.IsNull(character.ActionConfig);
            Assert.AreEqual(0, character.ActionDefinitions.Count);
            ConvaiDynamicContextUpdate sent = _connectionService.SentDynamicContextUpdates[0];
            PublishActionAck(sent, 1, 1, 0, null);

            Assert.AreEqual("Move To", character.ActionConfig.Actions[0]);
            Assert.AreEqual(1, character.ActionDefinitions.Count);
            Assert.AreEqual("Cube", character.ActionConfig.Objects[0].Name);
            Assert.AreSame(character.gameObject, character.ActionConfig.Objects[0].GameObjectReference);
        }

        [Test]
        public void RuntimeActionPatch_ErrorMismatchAndTimeout_DoNotCommit()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "Cube");
            MakeReady(character);

            ConvaiDynamicContextUpdate errorUpdate = SendObjectPatch(character, "Lever", "ack-error");
            PublishActionAck(errorUpdate, 1, 1, 0, null, status: ServerCommandStatus.Failed);
            Assert.AreEqual("Cube", character.ActionConfig.Objects[0].Name);

            ConvaiDynamicContextUpdate mismatchUpdate = SendObjectPatch(character, "Lever", "ack-mismatch");
            PublishActionAck(mismatchUpdate, 99, 1, 0, null);
            Assert.AreEqual("Cube", character.ActionConfig.Objects[0].Name);

            ConvaiDynamicContextUpdate malformedUpdate = SendObjectPatch(character, "Lever", "ack-malformed");
            Assert.IsTrue(_connectionService.AnswerDynamicContext(malformedUpdate.UpdateId,
                ServerCommandStatus.Succeeded, new JObject { ["update_id"] = malformedUpdate.UpdateId }));
            Assert.AreEqual("Cube", character.ActionConfig.Objects[0].Name);

            ConvaiDynamicContextUpdate timeoutUpdate = SendObjectPatch(character, "Lever", "ack-timeout");
            Assert.IsTrue(_connectionService.AnswerDynamicContext(timeoutUpdate.UpdateId,
                ServerCommandStatus.Unanswered));
            Assert.AreEqual("Cube", character.ActionConfig.Objects[0].Name);
            Assert.That(character.GetPendingRuntimeActionUpdateDebugInfo(), Is.Empty);
            Assert.IsTrue(_logger.Contains("update_id=ack-timeout reason=ack_timeout"));
        }

        [Test]
        public void RuntimeActionPatch_OutOfOrderAcksCommitInSendOrder()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "Cube");
            MakeReady(character);

            ConvaiDynamicContextUpdate objectsUpdate = SendObjectPatch(character, "Lever", "ordered-1");
            character.DynamicContext.Apply(new ConvaiDynamicContextUpdate(
                null,
                currentAttentionObject: "lever",
                updateId: "ordered-2"));
            ConvaiDynamicContextUpdate attentionUpdate = _connectionService.SentDynamicContextUpdates[1];

            PublishActionAck(attentionUpdate, 1, 1, 0, "Lever");
            Assert.AreEqual("Cube", character.ActionConfig.Objects[0].Name);
            Assert.IsNull(character.ActionConfig.CurrentAttentionObject);

            PublishActionAck(objectsUpdate, 1, 1, 0, null);
            Assert.AreEqual("Lever", character.ActionConfig.Objects[0].Name);
            Assert.AreEqual("Lever", character.ActionConfig.CurrentAttentionObject);
        }

        [Test]
        public void RuntimeActionPatch_DisconnectClearsPendingMutation()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "Cube");
            MakeReady(character);

            ConvaiDynamicContextUpdate update = SendObjectPatch(character, "Lever", "disconnect-pending");
            _connectionService.RaiseConnectionFailed();
            PublishActionAck(update, 1, 1, 0, null);

            Assert.AreEqual("Cube", character.ActionConfig.Objects[0].Name);
        }

        [Test]
        public void DeactivatedMidBatch_ReenableSchedulesAFreshFlushThatSendsOnce()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();
            character.DynamicContext.SetState("Health", "100");
            object staleFlush = ScheduledFlush(character);
            Assert.IsNotNull(staleFlush, "a staged change schedules its batch");

            Deactivate(character);
            character.DynamicContext.Flush();
            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count, "a disabled character never sends");

            Activate(character);
            object freshFlush = ScheduledFlush(character);
            Assert.IsNotNull(freshFlush, "re-enabling schedules the batch kept while disabled");
            Assert.AreNotSame(staleFlush, freshFlush, "the flush Unity stopped must not hold back the new one");
            character.DynamicContext.SetState("Mood", "calm");
            Assert.AreSame(freshFlush, ScheduledFlush(character), "a later change joins the scheduled batch");

            RunScheduledFlush(character);
            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            AssertUpdate(
                _connectionService.SentDynamicContextUpdates[0],
                "Health is 100\nMood is calm",
                ConvaiContextUpdateMode.Replace,
                ConvaiRespondMode.Silent);
        }

        [Test]
        public void RuntimeActionPatch_AppliedWhileDisabled_IsRefusedAndOneAppliedAfterReenableIsAcknowledged()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "Cube");
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();

            Deactivate(character);
            bool sentWhileDisabled = character.DynamicContext.Apply(new ConvaiDynamicContextUpdate(
                null,
                updateId: "while-disabled",
                actionConfig: new ConvaiActionConfigPatch
                {
                    Objects = new List<ConvaiActionObjectDefinition> { new() { Name = "Lever" } }
                }));

            Assert.IsFalse(sentWhileDisabled);
            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);
            Assert.AreEqual(0, PendingRuntimeActionStateUpdates(character));
            Assert.IsTrue(_logger.WarningMessages.Any(warning => warning.Contains("disabled")));

            Activate(character);
            ConvaiDynamicContextUpdate update = SendObjectPatch(character, "Lever", "after-enable");
            PublishActionAck(update, 1, 1, 0, null);

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            Assert.AreEqual("Lever", character.ActionConfig.Objects[0].Name);
            Assert.AreEqual(0, PendingRuntimeActionStateUpdates(character));
        }

        [Test]
        public void AttentionOnATargetRegisteredWhileDisabled_IsHeldAndSentAfterItsSync()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "Cube");
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();

            Deactivate(character);
            character.Actions.RegisterObject("Lever", "A rusty lever.");
            character.DynamicContext.SetCurrentAttentionObject("Lever");

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count, "a disabled character never sends");
            Assert.IsFalse(_logger.WarningMessages.Any(warning => warning.Contains("invalid_attention")),
                "attention on a target whose sync waits for enable is accepted");

            Activate(character);
            RunScheduledFlush(character);

            List<ConvaiDynamicContextUpdate> sent = _connectionService.SentDynamicContextUpdates;
            Assert.AreEqual(2, sent.Count, "the registry sync, then the attention update");
            Assert.IsTrue(sent[0].ActionConfig.Objects.Any(target => target.Name == "Lever"));
            Assert.IsNull(sent[0].CurrentAttentionObject);
            Assert.AreEqual("Lever", sent[1].CurrentAttentionObject);
        }

        [Test]
        public void AttentionWhoseTargetIsGoneBySend_IsDroppedAndTheRestOfTheBatchIsSent()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "Cube");
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();

            Deactivate(character);
            character.Actions.RegisterObject("Lever", "A rusty lever.");
            character.DynamicContext.SetCurrentAttentionObject("Lever");
            character.DynamicContext.SetState("Health", "100");
            character.Actions.UnregisterTarget("Lever");

            Activate(character);
            RunScheduledFlush(character);

            List<ConvaiDynamicContextUpdate> withText = _connectionService.SentDynamicContextUpdates
                .Where(update => update.Text != null).ToList();
            Assert.AreEqual(1, withText.Count, "the state change still goes out");
            StringAssert.Contains("Health", withText[0].Text);
            Assert.IsNull(withText[0].CurrentAttentionObject);
            Assert.AreEqual(1, _logger.WarningMessages.Count(warning => warning.Contains("invalid_attention")));

            int sent = _connectionService.SentDynamicContextUpdates.Count;
            character.DynamicContext.Flush();
            Assert.AreEqual(sent, _connectionService.SentDynamicContextUpdates.Count, "nothing is left pending");
            Assert.IsFalse(_logger.WarningMessages.Any(warning => warning.Contains("invalid_action_patch")));
        }

        [Test]
        public void SessionReplacedWhileDisabled_ReenabledCharacterResyncsWithTheNewSession()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "Cube");
            MakeReady(character);
            PublishActionAck(SendObjectPatch(character, "Lever", "before-disable"), 1, 1, 0, null);
            character.DynamicContext.SetState("Health", "100");
            character.DynamicContext.Flush();
            Assert.AreEqual("Lever", character.ActionConfig.Objects[0].Name);
            _connectionService.SentDynamicContextUpdates.Clear();

            Deactivate(character);
            _connectionService.RaiseConnectionFailed();
            _connectionService.RaiseConnected();
            _eventHub.Publish(CharacterReady.Create(character.CharacterId, $"participant-{character.CharacterId}"));

            Assert.IsFalse(character.IsCharacterReady, "readiness belonged to the session that ended");
            Assert.AreEqual("Cube", character.ActionConfig.Objects[0].Name,
                "the ended session's acknowledged action config is cleared");
            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count, "a disabled character never sends");

            Activate(character);

            Assert.IsTrue(character.IsCharacterReady, "the new session's ready signal is handled on enable");
            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            AssertUpdate(
                _connectionService.SentDynamicContextUpdates[0],
                "Health is 100",
                ConvaiContextUpdateMode.Replace,
                ConvaiRespondMode.Silent);
        }

        // Edit Mode never runs Unity's lifecycle callbacks, so a deactivation is reproduced the way Play Mode
        // performs it: coroutines stop, the object goes inactive, then OnDisable runs.
        private static void Deactivate(ConvaiCharacter character)
        {
            character.StopAllCoroutines();
            character.gameObject.SetActive(false);
            InvokeLifecycle(character, "OnDisable");
        }

        private static void Activate(ConvaiCharacter character)
        {
            character.gameObject.SetActive(true);
            InvokeLifecycle(character, "OnEnable");
        }

        private static void InvokeLifecycle(ConvaiCharacter character, string method) =>
            typeof(ConvaiCharacter).GetMethod(method,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(character, null);

        private static object ScheduledFlush(ConvaiCharacter character) =>
            typeof(ConvaiCharacter).GetField("_dynamicContextFlushCoroutine",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .GetValue(character);

        // Edit Mode does not advance coroutines: run the scheduled flush as if its window had ended.
        private static void RunScheduledFlush(ConvaiCharacter character)
        {
            SetPrivateField(character, "_dynamicContextNextFlushTime", Time.unscaledTime - 1f);
            var flush = (System.Collections.IEnumerator)typeof(ConvaiCharacter).GetMethod(
                "FlushDynamicContextAfterDelay",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(character, null);
            Assert.IsFalse(flush.MoveNext(), "an ended batching window flushes without waiting");
        }

        [Test]
        public void SetCurrentAttentionObject_UnknownAuthoredObject_DoesNotSendUpdate()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "cube");
            MakeReady(character);

            character.DynamicContext.SetCurrentAttentionObject("lever");
            character.DynamicContext.Flush();

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);
        }

        [Test]
        public void RawApply_UnknownAttentionObject_DoesNotSendUpdate()
        {
            ConvaiCharacter character = CreateCharacter();
            ConfigureActionObjects(character, "cube");
            MakeReady(character);

            character.DynamicContext.Apply(new ConvaiDynamicContextUpdate(
                "Player focuses the lever.",
                currentAttentionObject: "lever"));

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);
        }

        [Test]
        public void Relay_SetStateWithImmediateFlush_SendsBatchedContext()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            ConvaiDynamicContextRelay relay = character.gameObject.AddComponent<ConvaiDynamicContextRelay>();
            SetPrivateField(relay, "_flushImmediately", true);
            SetPrivateField(relay, "_reactionMode", ConvaiRespondMode.Auto);

            relay.SetState("Health", "100");

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            AssertUpdate(
                _connectionService.SentDynamicContextUpdates[0],
                "Health is 100",
                ConvaiContextUpdateMode.Replace,
                ConvaiRespondMode.Auto);
            AssertHasUpdateId(_connectionService.SentDynamicContextUpdates[0]);
        }

        [Test]
        public void ConversationMovingToThisCharacter_SendsTheContextItKept()
        {
            ConvaiCharacter character = CreateCharacter();
            _connectionService.CurrentMultiCharacterSession = RosterWith(character);
            MakeReady(character);
            _connectionService.NotTarget = _ => true;
            character.DynamicContext.SetState("Health", "100");
            character.DynamicContext.Flush();
            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);

            _connectionService.NotTarget = null;
            _eventHub.Publish(ConversationTargetChanged.Create(
                ConversationTargetChangePhase.Confirmed, character.CharacterId, character.CharacterName, "membership-2"));

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            Assert.AreEqual("Health is 100", _connectionService.SentDynamicContextUpdates[0].Text);
        }

        [Test]
        public void HeldEvents_BeyondTheLimit_DropTheOldestWithOneWarning()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            _connectionService.NotTarget = _ => true;
            for (int i = 0; i <= 64; i++) character.DynamicContext.AddEvent($"event-{i}");
            character.DynamicContext.Flush();
            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);

            _connectionService.NotTarget = null;
            character.DynamicContext.Flush();

            string[] lines = _connectionService.SentDynamicContextUpdates.Single().Text.Split('\n');
            Assert.AreEqual(64, lines.Length);
            Assert.AreEqual("event-1", lines[0]);
            Assert.AreEqual(1, _logger.WarningMessages.Count(warning => warning.Contains("64 dynamic context events")));
            Assert.IsFalse(_logger.WarningMessages.Any(warning => warning.Contains("event-")), "counts only");
        }

        [Test]
        public void ConversationMovingToThisCharacter_SendsAHeldResetThenTheBatchStagedAfterIt()
        {
            ConvaiCharacter character = CreateCharacter();
            _connectionService.CurrentMultiCharacterSession = RosterWith(character);
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();
            _connectionService.NotTarget = _ => true;
            character.DynamicContext.Reset(removeStatic: true);
            character.DynamicContext.SetState("Health", "100");
            character.DynamicContext.Flush();
            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);

            _connectionService.NotTarget = null;
            _eventHub.Publish(ConversationTargetChanged.Create(
                ConversationTargetChangePhase.Confirmed, character.CharacterId, character.CharacterName, "membership-2"));

            Assert.AreEqual(2, _connectionService.SentDynamicContextUpdates.Count);
            Assert.AreEqual(ConvaiContextUpdateMode.Reset, _connectionService.SentDynamicContextUpdates[0].Mode);
            Assert.IsTrue(_connectionService.SentDynamicContextUpdates[0].RemoveStatic);
            AssertUpdate(
                _connectionService.SentDynamicContextUpdates[1],
                "Health is 100",
                ConvaiContextUpdateMode.Replace,
                ConvaiRespondMode.Silent);
        }

        [Test]
        public void Apply_WhileAnotherCharacterIsTheTarget_ReturnsFalseWithAWarning()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();
            _connectionService.NotTarget = _ => true;

            Assert.IsFalse(character.DynamicContext.Apply(new ConvaiDynamicContextUpdate("raw update")));
            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);
            Assert.AreEqual(1, _logger.WarningMessages.Count(warning => warning.Contains("not the conversation target")));

            _connectionService.NotTarget = null;
            Assert.IsTrue(character.DynamicContext.Apply(new ConvaiDynamicContextUpdate("raw update")));
            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
        }

        [Test]
        public void ConversationMovingToAnotherCharacter_KeepsWhatThisOneKept()
        {
            ConvaiCharacter character = CreateCharacter();
            _connectionService.CurrentMultiCharacterSession = RosterWith(character);
            MakeReady(character);
            _connectionService.NotTarget = _ => true;
            character.DynamicContext.SetState("Health", "100");
            character.DynamicContext.Flush();

            _connectionService.NotTarget = null;
            _eventHub.Publish(ConversationTargetChanged.Create(
                ConversationTargetChangePhase.Confirmed, "other-char", "Other", "membership-1"));

            Assert.AreEqual(0, _connectionService.SentDynamicContextUpdates.Count);
        }

        [Test]
        public void UpdateIds_DifferBetweenTwoInstancesOfTheSameCharacter()
        {
            ConvaiCharacter first = CreateCharacter("shared-char", "First");
            ConvaiCharacter second = CreateCharacter("shared-char", "Second");
            MakeReady(first);
            MakeReady(second);

            first.DynamicContext.SetState("Health", "100");
            first.DynamicContext.Flush();
            second.DynamicContext.SetState("Health", "100");
            second.DynamicContext.Flush();

            string[] ids = _connectionService.SentDynamicContextUpdates.Select(update => update.UpdateId).ToArray();
            Assert.AreEqual(2, ids.Length);
            Assert.AreNotEqual(ids[0], ids[1], "the server treats a repeated update id as a duplicate");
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

        private ConvaiCharacter CreateCharacter(string characterId = "test-char-id", string characterName = "TestCharacter")
        {
            var go = new GameObject(characterName);
            _createdObjects.Add(go);

            var character = go.AddComponent<ConvaiCharacter>();
            character.Configure(characterId, characterName);
            character.InjectDependencies(new ConvaiCharacterDependencies(
                _eventHub,
                _connectionService,
                _audioService,
                _agentRegistry,
                _logger));

            return character;
        }

        private static void ConfigureActionObjects(ConvaiCharacter character, params string[] objectNames)
        {
            ConvaiActionConfigSource source = character.gameObject.AddComponent<ConvaiActionConfigSource>();
            ConvaiUnityEventActionExecutor executor = character.gameObject.AddComponent<ConvaiUnityEventActionExecutor>();
            SetPrivateField(source, "_definitions", new List<ConvaiActionDefinition>
            {
                new() { ActionName = "Move To", Executor = executor }
            });

            var objects = new List<ConvaiActionObjectDefinition>();
            for (int i = 0; i < objectNames.Length; i++)
                objects.Add(new ConvaiActionObjectDefinition { Name = objectNames[i] });

            SetPrivateField(source, "_objects", objects);
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            System.Reflection.FieldInfo field = target.GetType().GetField(
                fieldName,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(field, $"Expected field '{fieldName}' on {target.GetType().Name}.");
            field.SetValue(target, value);
        }

        private void MakeReady(ConvaiCharacter character)
        {
            _connectionService.RaiseConnected();
            _eventHub.Publish(CharacterReady.Create(character.CharacterId, $"participant-{character.CharacterId}"));
        }

        private void PublishActionAck(
            ConvaiDynamicContextUpdate update,
            int actionsCount,
            int objectsCount,
            int charactersCount,
            string currentAttentionObject,
            ServerCommandStatus status = ServerCommandStatus.Succeeded)
        {
            JObject extras = new()
            {
                ["update_id"] = update.UpdateId,
                ["action_config_updated"] = true,
                ["action_config_created"] = false,
                ["actions_count"] = actionsCount,
                ["objects_count"] = objectsCount,
                ["characters_count"] = charactersCount,
                ["current_attention_object"] = currentAttentionObject == null
                    ? JValue.CreateNull()
                    : currentAttentionObject,
                ["current_attention_object_cleared"] = currentAttentionObject == null,
                ["action_generation_strategy_changed"] = false,
                ["action_generation_strategy_status"] = "unchanged",
                ["prompt_rebuild"] = "deferred"
            };
            _connectionService.AnswerDynamicContext(update.UpdateId, status, extras);
        }

        private ConvaiDynamicContextUpdate SendObjectPatch(
            ConvaiCharacter character,
            string objectName,
            string updateId)
        {
            character.DynamicContext.Apply(new ConvaiDynamicContextUpdate(
                null,
                updateId: updateId,
                actionConfig: new ConvaiActionConfigPatch
                {
                    Objects = new List<ConvaiActionObjectDefinition>
                    {
                        new() { Name = objectName }
                    }
                }));

            return _connectionService.SentDynamicContextUpdates[^1];
        }

        private static void AssertUpdate(
            ConvaiDynamicContextUpdate update,
            string expectedText,
            ConvaiContextUpdateMode expectedMode,
            ConvaiRespondMode expectedReaction)
        {
            Assert.AreEqual(expectedText, update.Text);
            Assert.AreEqual(expectedMode, update.Mode);
            Assert.AreEqual(expectedReaction, update.Reaction);
        }

        private static void AssertHasUpdateId(ConvaiDynamicContextUpdate update)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(update.UpdateId));
            StringAssert.StartsWith("unity-", update.UpdateId);
        }
    }
}
