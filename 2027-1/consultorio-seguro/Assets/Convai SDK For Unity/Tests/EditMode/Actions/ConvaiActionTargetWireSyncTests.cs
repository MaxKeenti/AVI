using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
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
    /// <summary>
    ///     Coverage for staged mid-session backend sync of the runtime action-target registry
    ///     (<see cref="ConvaiCharacterActions" />) through the existing dynamic-context batching
    ///     pipeline, and attention-object validation against the merged runtime config.
    /// </summary>
    [TestFixture]
    public class ConvaiActionTargetWireSyncTests
    {
        private readonly List<GameObject> _createdObjects = new();
        private MockRoomAudioService _audioService;
        private MockRoomConnectionService _connectionService;
        private EventHub _eventHub;
        private MockAgentRegistry _agentRegistry;
        private TestLogger _logger;
        private QuietConsole _quiet;

        [OneTimeTearDown]
        public void OneTimeTearDown() => Convai.Runtime.Logging.ConvaiLogger.ResetSession();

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
                {
                    if (go.TryGetComponent(out ConvaiActionTarget target)) target.HandleDisable();
                    Object.DestroyImmediate(go);
                }

            _createdObjects.Clear();
            _quiet.Dispose();
        }

        [Test]
        public void RegisterObject_ThenFlush_StagesSilentActionConfigSync_WithNoLocalOnlyFields()
        {
            ConvaiCharacter character = CreateCharacterWithOneAction();
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();

            character.Actions.RegisterObject("lantern", "A brass lantern.");
            character.DynamicContext.Flush();

            ConvaiDynamicContextUpdate update = FindActionConfigUpdate();
            Assert.NotNull(update, "Expected one context-update carrying an action_config snapshot.");
            Assert.AreEqual(ConvaiRespondMode.Silent, update.Reaction);
            Assert.IsNull(update.Text);

            ConvaiActionObjectDefinition lantern = FindObject(update.ActionConfig, "lantern");
            Assert.NotNull(lantern);
            Assert.AreEqual("A brass lantern.", lantern.Description);
            Assert.IsNull(lantern.GameObjectReference);
            Assert.IsNull(lantern.InteractionPoint);
        }

        [Test]
        public void TwoRapidRegistrations_CoalesceIntoOneStagedSync()
        {
            ConvaiCharacter character = CreateCharacterWithOneAction();
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();

            character.Actions.RegisterObject("lantern", "A brass lantern.");
            character.Actions.RegisterObject("torch", "A lit torch.");
            character.DynamicContext.Flush();

            int actionConfigUpdateCount = 0;
            foreach (ConvaiDynamicContextUpdate sent in _connectionService.SentDynamicContextUpdates)
                if (sent.ActionConfig != null)
                    actionConfigUpdateCount++;

            Assert.AreEqual(1, actionConfigUpdateCount, "Expected both registrations to coalesce into one staged sync.");

            ConvaiDynamicContextUpdate update = FindActionConfigUpdate();
            Assert.NotNull(FindObject(update.ActionConfig, "lantern"));
            Assert.NotNull(FindObject(update.ActionConfig, "torch"));
        }

        [Test]
        public void UnregisterTarget_ThenFlush_SnapshotOmitsEntry()
        {
            ConvaiCharacter character = CreateCharacterWithOneAction();
            MakeReady(character);
            character.Actions.RegisterObject("lantern", "A brass lantern.");
            character.DynamicContext.Flush();
            _connectionService.SentDynamicContextUpdates.Clear();

            character.Actions.UnregisterTarget("lantern");
            character.DynamicContext.Flush();

            ConvaiDynamicContextUpdate update = FindActionConfigUpdate();
            Assert.NotNull(update, "Expected an action-config resync after unregistering.");
            Assert.IsNull(FindObject(update.ActionConfig, "lantern"));
        }

        [Test]
        public void UnavailableTarget_ExcludedFromSnapshot()
        {
            ConvaiCharacter character = CreateCharacterWithOneAction();
            MakeReady(character);
            character.Actions.RegisterObject("lantern", "A brass lantern.");
            character.DynamicContext.Flush();
            _connectionService.SentDynamicContextUpdates.Clear();

            character.Actions.SetTargetAvailable("lantern", false);
            character.DynamicContext.Flush();

            ConvaiDynamicContextUpdate update = FindActionConfigUpdate();
            Assert.NotNull(update);
            Assert.IsNull(FindObject(update.ActionConfig, "lantern"));
        }

        [Test]
        public void DuplicateNamedRegistrations_SnapshotKeepsOnlyFirstInstance()
        {
            ConvaiCharacter character = CreateCharacterWithOneAction();
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();

            character.Actions.RegisterObject("chair", "chair one");
            character.Actions.RegisterObject("chair", "chair two");
            character.DynamicContext.Flush();

            ConvaiDynamicContextUpdate update = FindActionConfigUpdate();
            Assert.NotNull(update);

            int count = 0;
            foreach (ConvaiActionObjectDefinition o in update.ActionConfig.Objects)
                if (string.Equals(o.Name, "chair", StringComparison.OrdinalIgnoreCase))
                    count++;

            Assert.AreEqual(1, count, "The backend rejects duplicate names, so the snapshot must dedupe.");
        }

        [Test]
        public void PreConnectRegistration_SyncsOnCharacterReady()
        {
            ConvaiCharacter character = CreateCharacterWithOneAction();

            character.Actions.RegisterObject("lantern", "A brass lantern.");
            _connectionService.SentDynamicContextUpdates.Clear();

            MakeReady(character);

            ConvaiDynamicContextUpdate update = FindActionConfigUpdate();
            Assert.NotNull(update, "Expected pre-connect registrations to sync once the character is ready.");
            Assert.NotNull(FindObject(update.ActionConfig, "lantern"));
        }

        [Test]
        public void Reconnect_WithExistingRegistryEntries_ResyncsActionConfigOnCharacterReady()
        {
            ConvaiCharacter character = CreateCharacterWithOneAction();
            MakeReady(character);
            character.Actions.RegisterObject("lantern", "A brass lantern.");
            character.DynamicContext.Flush();
            Assert.NotNull(FindActionConfigUpdate(), "Sanity: first sync must have been sent.");
            _connectionService.SentDynamicContextUpdates.Clear();

            _connectionService.RaiseConnectionFailed();
            _connectionService.RaiseConnected();
            _eventHub.Publish(CharacterReady.Create(character.CharacterId, $"participant-{character.CharacterId}"));

            ConvaiDynamicContextUpdate update = FindActionConfigUpdate();
            Assert.NotNull(update,
                "A fresh backend session has no memory of the prior registry state, so ready must resync it.");
            Assert.NotNull(FindObject(update.ActionConfig, "lantern"));
        }

        [Test]
        public void SetCurrentAttentionObject_RegistryRegisteredName_IsAccepted()
        {
            ConvaiCharacter character = CreateCharacterWithOneAction();
            MakeReady(character);
            character.Actions.RegisterObject("lantern", "A brass lantern.");
            _connectionService.SentDynamicContextUpdates.Clear();

            character.DynamicContext.SetCurrentAttentionObject("lantern");
            character.DynamicContext.Flush();

            bool found = false;
            foreach (ConvaiDynamicContextUpdate sent in _connectionService.SentDynamicContextUpdates)
                if (Equals(sent.CurrentAttentionObject, "lantern"))
                    found = true;

            Assert.IsTrue(found, "Expected a context-update carrying the registry-registered attention object.");
        }

        [Test]
        public void SetCurrentAttentionObject_UnknownName_StillRejected()
        {
            ConvaiCharacter character = CreateCharacterWithOneAction();
            MakeReady(character);
            character.Actions.RegisterObject("lantern", "A brass lantern.");
            _connectionService.SentDynamicContextUpdates.Clear();

            character.DynamicContext.SetCurrentAttentionObject("nonexistent");
            character.DynamicContext.Flush();

            foreach (ConvaiDynamicContextUpdate sent in _connectionService.SentDynamicContextUpdates)
                Assert.IsNull(sent.CurrentAttentionObject);
        }

        // ── Removal after the backend acknowledged a target ─────────────────────────────

        [Test]
        public void UnregisterTarget_AfterAck_LeavesNextSync_OnCharacterWithoutConnectConfig()
        {
            // A source with targets but no executable action sends no action_config at connect, and the
            // connection then starts a session with a null local base (RoomConnectionRuntimeAdapter.ApplyResolvedActionContext).
            ConvaiCharacter character = CreateCharacterWithTargetsOnly("shelf");
            ConvaiActionConfig wire = character.GetActionConfigSource().BuildActionConfig();
            Assert.IsNull(wire, "Fixture: this source must send no action_config at connect.");
            StartSessionWithoutLocalBase(character, wire);

            AssertAcknowledgedTargetsCanBeRemoved(character, "shelf");
        }

        [Test]
        public void UnregisterTarget_AfterAck_LeavesNextSync_OnCharacterConfiguredDirectly()
        {
            AssertAcknowledgedTargetsCanBeRemoved(CreateCharacterWithOneAction());
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void EarlierAck_PreservesLaterPendingTargets(bool explicitNullConfig, bool removeBeforeAck)
        {
            ConvaiCharacter character = CreateCharacterWithOneAction();
            if (explicitNullConfig) StartSessionWithoutLocalBase(character, character.GetServerSharedActionConfig());
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();
            GameObject first = RegisterBoundTarget(character, "First", ConvaiActionTargetKind.Object);
            character.DynamicContext.Flush();
            ConvaiDynamicContextUpdate firstUpdate = FindActionConfigUpdate();
            _connectionService.SentDynamicContextUpdates.Clear();

            GameObject second = RegisterBoundTarget(character, "Second", ConvaiActionTargetKind.Object);
            GameObject visitor = RegisterBoundTarget(character, "Visitor", ConvaiActionTargetKind.Character);
            character.DynamicContext.Flush();
            ConvaiDynamicContextUpdate secondUpdate = FindActionConfigUpdate();
            Assert.That(PendingRuntimeActionStateUpdates(character), Is.EqualTo(2));
            if (removeBeforeAck)
            {
                RemoveBoundTarget(character, "Second");
                RemoveBoundTarget(character, "Visitor");
            }

            PublishActionAck(firstUpdate);
            PublishActionAck(secondUpdate);
            Assert.That(PendingRuntimeActionStateUpdates(character), Is.Zero);
            Assert.That(FindObject(character.GetRuntimeActionConfig(), "First")?.GameObjectReference, Is.SameAs(first));
            if (!removeBeforeAck)
            {
                AssertBoundTarget(character, "Second", second, ConvaiActionTargetKind.Object);
                AssertBoundTarget(character, "Visitor", visitor, ConvaiActionTargetKind.Character);
                RemoveBoundTarget(character, "Second");
                RemoveBoundTarget(character, "Visitor");
            }

            _connectionService.SentDynamicContextUpdates.Clear();
            character.DynamicContext.Flush();
            ConvaiDynamicContextUpdate removal = FindActionConfigUpdate();
            CollectionAssert.AreEquivalent(new[] { "First" }, Names(removal.ActionConfig.Objects));
            CollectionAssert.IsEmpty(Names(removal.ActionConfig.Characters));
            PublishActionAck(removal);
            Assert.That(PendingRuntimeActionStateUpdates(character), Is.Zero);
            CollectionAssert.AreEquivalent(new[] { "First" }, Names(character.ActionConfig.Objects));
            CollectionAssert.IsEmpty(Names(character.ActionConfig.Characters));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void EarlierAck_PreservesLocalTargetsNotYetSent(bool explicitNullConfig)
        {
            ConvaiCharacter character = CreateCharacterWithOneAction();
            if (explicitNullConfig) StartSessionWithoutLocalBase(character, character.GetServerSharedActionConfig());
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();
            RegisterBoundTarget(character, "First", ConvaiActionTargetKind.Object);
            character.DynamicContext.Flush();
            ConvaiDynamicContextUpdate firstUpdate = FindActionConfigUpdate();

            GameObject second = RegisterBoundTarget(character, "Second", ConvaiActionTargetKind.Object);
            GameObject visitor = RegisterBoundTarget(character, "Visitor", ConvaiActionTargetKind.Character);
            var crate = new GameObject("WireSyncTests_Crate");
            var guard = new GameObject("WireSyncTests_Guard");
            _createdObjects.Add(crate);
            _createdObjects.Add(guard);
            character.Actions.RegisterObject("Crate", "a crate", crate);
            character.Actions.RegisterCharacter("Guard", "a guard", guard);
            character.GetRuntimeActionConfig(); // Project locally before the earlier wire snapshot arrives.
            PublishActionAck(firstUpdate);
            _connectionService.SentDynamicContextUpdates.Clear();
            character.DynamicContext.Flush();
            PublishActionAck(FindActionConfigUpdate());

            AssertBoundTarget(character, "Second", second, ConvaiActionTargetKind.Object);
            AssertBoundTarget(character, "Visitor", visitor, ConvaiActionTargetKind.Character);
            ConvaiActionConfig config = character.GetRuntimeActionConfig();
            Assert.That(FindObject(config, "Crate")?.GameObjectReference, Is.SameAs(crate));
            Assert.That(config.Characters.Find(c => c.Name == "Guard")?.GameObjectReference, Is.SameAs(guard));
            Assert.That(PendingRuntimeActionStateUpdates(character), Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FailedPendingAddition_RetiresRemovedNamesForLaterServerReuse(bool timeout)
        {
            ConvaiCharacter character = CreateCharacterWithOneAction();
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();
            RegisterBoundTarget(character, "Object", ConvaiActionTargetKind.Object);
            RegisterBoundTarget(character, "Character", ConvaiActionTargetKind.Character);
            character.DynamicContext.Flush();
            ConvaiDynamicContextUpdate addition = FindActionConfigUpdate();
            RemoveBoundTarget(character, "Object");
            RemoveBoundTarget(character, "Character");

            Assert.IsTrue(_connectionService.AnswerDynamicContext(addition.UpdateId,
                timeout ? ServerCommandStatus.Unanswered : ServerCommandStatus.Failed,
                new JObject { ["update_id"] = addition.UpdateId }));
            Assert.That(PendingRuntimeActionStateUpdates(character), Is.Zero);

            ConvaiActionConfig later = character.GetServerSharedActionConfig().Clone();
            later.Objects.Add(new ConvaiActionObjectDefinition { Name = "Object", Description = "Server replacement" });
            later.Characters.Add(new ConvaiActionCharacterDefinition { Name = "Character", Bio = "Server replacement" });
            character.CommitAcknowledgedActionConfig(later);
            Assert.That(FindObject(character.GetRuntimeActionConfig(), "Object")?.Description,
                Is.EqualTo("Server replacement"));
            Assert.That(character.GetRuntimeActionConfig().Characters.Find(c => c.Name == "Character")?.Bio,
                Is.EqualTo("Server replacement"));
        }

        [Test]
        public void AcknowledgedRemoval_RetiresNamesWhileUnrelatedUpdateRemainsPending()
        {
            ConvaiCharacter character = CreateCharacterWithOneAction();
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();
            RegisterBoundTarget(character, "Object", ConvaiActionTargetKind.Object);
            RegisterBoundTarget(character, "Character", ConvaiActionTargetKind.Character);
            character.DynamicContext.Flush();
            PublishActionAck(FindActionConfigUpdate());
            _connectionService.SentDynamicContextUpdates.Clear();
            RemoveBoundTarget(character, "Object");
            RemoveBoundTarget(character, "Character");
            character.DynamicContext.Flush();
            ConvaiDynamicContextUpdate removal = FindActionConfigUpdate();
            character.DynamicContext.Apply(new ConvaiDynamicContextUpdate(null,
                actionConfig: new ConvaiActionConfigPatch { Actions = new List<string>(character.ActionConfig.Actions) }));
            Assert.That(PendingRuntimeActionStateUpdates(character), Is.EqualTo(2));

            PublishActionAck(removal);
            Assert.That(PendingRuntimeActionStateUpdates(character), Is.EqualTo(1));
            ConvaiActionConfig later = character.ActionConfig;
            later.Objects.Add(new ConvaiActionObjectDefinition { Name = "Object", Description = "Reused" });
            later.Characters.Add(new ConvaiActionCharacterDefinition { Name = "Character", Bio = "Reused" });
            character.CommitAcknowledgedActionConfig(later);
            Assert.That(FindObject(character.GetRuntimeActionConfig(), "Object")?.Description, Is.EqualTo("Reused"));
            Assert.That(character.GetRuntimeActionConfig().Characters.Find(c => c.Name == "Character")?.Bio, Is.EqualTo("Reused"));
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void RawReplacement_AfterLocalRemoval_OwnsReusedNames(bool explicitNullConfig, bool flushRemoval)
        {
            ConvaiCharacter character = CreateCharacterWithOneAction();
            if (explicitNullConfig) StartSessionWithoutLocalBase(character, character.GetServerSharedActionConfig());
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();
            RegisterBoundTarget(character, "Lever", ConvaiActionTargetKind.Object);
            RegisterBoundTarget(character, "Visitor", ConvaiActionTargetKind.Character);
            character.DynamicContext.Flush();
            PublishActionAck(FindActionConfigUpdate());
            _connectionService.SentDynamicContextUpdates.Clear();
            RemoveBoundTarget(character, "Lever");
            RemoveBoundTarget(character, "Visitor");
            ConvaiDynamicContextUpdate removal = null;
            if (flushRemoval)
            {
                character.DynamicContext.Flush();
                removal = FindActionConfigUpdate();
                _connectionService.SentDynamicContextUpdates.Clear();
            }

            var replacementObject = new GameObject("WireSyncTests_RawObject");
            var replacementCharacter = new GameObject("WireSyncTests_RawCharacter");
            _createdObjects.Add(replacementObject);
            _createdObjects.Add(replacementCharacter);
            Assert.IsTrue(character.DynamicContext.Apply(new ConvaiDynamicContextUpdate(null,
                actionConfig: new ConvaiActionConfigPatch
                {
                    Actions = new List<string>(character.ActionConfig.Actions),
                    Objects = new List<ConvaiActionObjectDefinition>
                    {
                        new() { Name = "lEvEr", Description = "Raw replacement", GameObjectReference = replacementObject }
                    },
                    Characters = new List<ConvaiActionCharacterDefinition>
                    {
                        new() { Name = "vIsItOr", Bio = "Raw replacement", GameObjectReference = replacementCharacter }
                    }
                })));
            ConvaiDynamicContextUpdate replacement = FindActionConfigUpdate();
            Assert.That(PendingRuntimeActionStateUpdates(character), Is.EqualTo(flushRemoval ? 2 : 1));
            if (removal != null) PublishActionAck(removal);
            PublishActionAck(replacement);
            Assert.That(PendingRuntimeActionStateUpdates(character), Is.Zero);

            ConvaiActionConfig config = character.GetRuntimeActionConfig();
            Assert.That(FindObject(config, "Lever")?.GameObjectReference, Is.SameAs(replacementObject));
            Assert.That(config.Characters.Find(c => c.Name == "vIsItOr")?.GameObjectReference, Is.SameAs(replacementCharacter));
            _connectionService.SentDynamicContextUpdates.Clear();
            character.Actions.RegisterObject("Other", "Unrelated local target");
            character.DynamicContext.Flush();
            ConvaiDynamicContextUpdate next = FindActionConfigUpdate();
            Assert.That(FindObject(next.ActionConfig, "Lever")?.Description, Is.EqualTo("Raw replacement"));
            Assert.That(next.ActionConfig.Characters.Find(c => c.Name == "vIsItOr")?.Bio, Is.EqualTo("Raw replacement"));
        }

        private GameObject RegisterBoundTarget(ConvaiCharacter character, string name, ConvaiActionTargetKind kind)
        {
            var go = new GameObject("WireSyncTests_" + name);
            _createdObjects.Add(go);
            var target = go.AddComponent<ConvaiActionTarget>();
            target.TargetName = name;
            target.Kind = kind;
            target.Aliases = new List<string> { "alias-" + name };
            target.InteractionPoint = go.transform;
            target.HandleEnable(); // EditMode does not call OnEnable on a plain MonoBehaviour.
            character.MarkPendingActionConfigSync();
            return go;
        }

        private void RemoveBoundTarget(ConvaiCharacter character, string name)
        {
            foreach (GameObject go in _createdObjects)
            {
                var target = go != null ? go.GetComponent<ConvaiActionTarget>() : null;
                if (target == null || target.TargetName != name) continue;
                target.HandleDisable();
                character.MarkPendingActionConfigSync();
                return;
            }

            Assert.Fail($"No bound target named '{name}'.");
        }

        private static void AssertBoundTarget(ConvaiCharacter character, string name, GameObject go, ConvaiActionTargetKind kind)
        {
            ConvaiActionConfig config = character.GetRuntimeActionConfig();
            if (kind == ConvaiActionTargetKind.Object)
            {
                ConvaiActionObjectDefinition item = FindObject(config, name);
                Assert.That(item, Is.Not.Null);
                Assert.That(item.GameObjectReference, Is.SameAs(go));
                Assert.That(item.InteractionPoint, Is.SameAs(go.transform));
                CollectionAssert.AreEqual(new[] { "alias-" + name }, item.Aliases);
            }
            else
            {
                ConvaiActionCharacterDefinition item = config.Characters.Find(c => c.Name == name);
                Assert.That(item, Is.Not.Null);
                Assert.That(item.GameObjectReference, Is.SameAs(go));
                Assert.That(item.InteractionPoint, Is.SameAs(go.transform));
                CollectionAssert.AreEqual(new[] { "alias-" + name }, item.Aliases);
            }
        }

        private void AssertAcknowledgedTargetsCanBeRemoved(ConvaiCharacter character, params string[] authoredObjects)
        {
            MakeReady(character);
            var lamp = new GameObject("WireSyncTests_Lamp");
            _createdObjects.Add(lamp);
            character.Actions.RegisterObject("Alice", "a lamp", lamp);
            character.Actions.RegisterObject("Bob", "a bench");
            character.Actions.RegisterCharacter("Carol", "a mechanic");
            _connectionService.SentDynamicContextUpdates.Clear();
            character.DynamicContext.Flush();
            ConvaiDynamicContextUpdate first = FindActionConfigUpdate();
            Assert.NotNull(first, "Expected the registrations to sync.");
            PublishActionAck(first);
            Assert.AreEqual(0, PendingRuntimeActionStateUpdates(character), "The first sync must be committed.");
            // Read now, asserted last: the removal below is a separate symptom and must be seen either way.
            GameObject resolvedAfterAck = FindObject(character.GetRuntimeActionConfig(), "Alice")?.GameObjectReference;

            _connectionService.SentDynamicContextUpdates.Clear();
            character.Actions.UnregisterTarget("Alice");
            character.Actions.UnregisterTarget("Carol");
            character.DynamicContext.Flush();

            ConvaiDynamicContextUpdate second = FindActionConfigUpdate();
            Assert.NotNull(second, "Expected the removals to sync.");
            var expectedObjects = new List<string>(authoredObjects) { "Bob" };
            CollectionAssert.AreEquivalent(expectedObjects, Names(second.ActionConfig.Objects));
            CollectionAssert.IsEmpty(Names(second.ActionConfig.Characters));
            PublishActionAck(second);
            CollectionAssert.AreEquivalent(expectedObjects, Names(character.ActionConfig.Objects));
            CollectionAssert.IsEmpty(Names(character.ActionConfig.Characters));
            Assert.AreSame(lamp, resolvedAfterAck, "An acknowledged target must still resolve to its scene object.");
        }

        // ── Action availability re-sync ──────────────────────────────────────────────────

        [Test]
        public void SetActionAvailable_False_ThenFlush_SnapshotOmitsActionString()
        {
            ConvaiCharacter character = CreateCharacterWithTwoActions();
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();

            character.Actions.SetActionAvailable("Move To", false);
            character.DynamicContext.Flush();

            ConvaiDynamicContextUpdate update = FindActionConfigUpdate();
            Assert.NotNull(update, "Disabling an action must stage a re-sync through the same batching pipeline.");
            Assert.IsFalse(ContainsAction(update.ActionConfig, "Move To"));
            Assert.IsTrue(ContainsAction(update.ActionConfig, "Wave"),
                "Other actions must survive in the replace-semantics snapshot.");
        }

        [Test]
        public void SetActionAvailable_True_RestoresAuthoredDisabledAction_InSnapshot()
        {
            ConvaiCharacter character = CreateCharacterWithTwoActions(secondActionEnabled: false);
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();

            character.Actions.SetActionAvailable("Wave", true);
            character.DynamicContext.Flush();

            ConvaiDynamicContextUpdate update = FindActionConfigUpdate();
            Assert.NotNull(update);
            Assert.IsTrue(ContainsAction(update.ActionConfig, "Wave"),
                "A mid-session enable override must restore the authored-disabled action's rendered string.");
            Assert.IsTrue(ContainsAction(update.ActionConfig, "Move To"));
        }

        [Test]
        public void AuthoredDisabledAction_ExcludedFromSnapshot_WithoutOverride()
        {
            ConvaiCharacter character = CreateCharacterWithTwoActions(secondActionEnabled: false);
            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();

            // Any staged sync (here: a target registration) must respect the authored flag.
            character.Actions.RegisterObject("lantern", "A brass lantern.");
            character.DynamicContext.Flush();

            ConvaiDynamicContextUpdate update = FindActionConfigUpdate();
            Assert.NotNull(update);
            Assert.IsFalse(ContainsAction(update.ActionConfig, "Wave"));
            Assert.IsTrue(ContainsAction(update.ActionConfig, "Move To"));
        }

        // ── Fixture helpers ───────────────────────────────────────────────────────────────

        private sealed class NoOpActionExecutor : MonoBehaviour, IConvaiActionExecutor
        {
            public Task<ConvaiActionExecutionResult> ExecuteAsync(
                ConvaiActionInvocation invocation, CancellationToken cancellationToken) =>
                Task.FromResult(ConvaiActionExecutionResult.Succeeded());
        }

        private ConvaiCharacter CreateCharacterWithOneAction(
            string characterId = "test-char-id", string characterName = "TestCharacter")
        {
            var go = new GameObject($"WireSyncTests_Character_{Guid.NewGuid():N}");
            _createdObjects.Add(go);

            var character = go.AddComponent<ConvaiCharacter>();
            character.Configure(characterId, characterName);
            character.InjectDependencies(new ConvaiCharacterDependencies(
                _eventHub, _connectionService, _audioService, _agentRegistry, _logger));

            ConvaiActionConfigSource source = go.AddComponent<ConvaiActionConfigSource>();
            NoOpActionExecutor executor = go.AddComponent<NoOpActionExecutor>();
            source.SetDefinitions(new List<ConvaiActionDefinition>
            {
                new()
                {
                    ActionName = "Move To",
                    TargetRequirement = ConvaiActionTargetRequirement.Either,
                    Executor = executor
                }
            });

            return character;
        }

        /// <summary>A character whose source names objects but declares no action, like a prop the others act on.</summary>
        private ConvaiCharacter CreateCharacterWithTargetsOnly(params string[] objectNames)
        {
            ConvaiCharacter character = CreateCharacterWithOneAction();
            ConvaiActionConfigSource source = character.GetComponent<ConvaiActionConfigSource>();
            source.SetDefinitions(new List<ConvaiActionDefinition>());
            var objects = new List<ConvaiActionObjectDefinition>();
            foreach (string name in objectNames) objects.Add(new ConvaiActionObjectDefinition { Name = name });
            source.SetObjects(objects);
            return character;
        }

        /// <summary>Acknowledges an action-config update the way the backend does, with the counts it sent.</summary>
        private void PublishActionAck(ConvaiDynamicContextUpdate update)
        {
            JObject extras = new()
            {
                ["update_id"] = update.UpdateId,
                ["action_config_updated"] = true,
                ["action_config_created"] = false,
                ["actions_count"] = update.ActionConfig.Actions?.Count ?? 0,
                ["objects_count"] = update.ActionConfig.Objects?.Count ?? 0,
                ["characters_count"] = update.ActionConfig.Characters?.Count ?? 0,
                ["current_attention_object"] = JValue.CreateNull(),
                ["current_attention_object_cleared"] = true,
                ["action_generation_strategy_changed"] = false,
                ["action_generation_strategy_status"] = "unchanged",
                ["prompt_rebuild"] = "deferred"
            };
            _connectionService.AnswerDynamicContext(update.UpdateId, ServerCommandStatus.Succeeded, extras);
        }

        private static int PendingRuntimeActionStateUpdates(ConvaiCharacter character) =>
            ((System.Collections.ICollection)typeof(ConvaiCharacter).GetField("_pendingRuntimeActionStateUpdates",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(character)).Count;

        private static List<string> Names(IEnumerable<ConvaiActionObjectDefinition> items)
        {
            var names = new List<string>();
            if (items != null) foreach (ConvaiActionObjectDefinition o in items) names.Add(o?.Name);
            return names;
        }

        private static List<string> Names(IEnumerable<ConvaiActionCharacterDefinition> items)
        {
            var names = new List<string>();
            if (items != null) foreach (ConvaiActionCharacterDefinition c in items) names.Add(c?.Name);
            return names;
        }

        // A session whose connect stored no local resolution base, as a connect that sent no
        // action_config does.
        private static void StartSessionWithoutLocalBase(ConvaiCharacter character, ConvaiActionConfig wire) =>
            character.BeginActionSession(new ConvaiActionSession(wire, null,
                character.GetActionConfigSource().GetEffectiveDefinitions(requireExecutable: true)));

        private static ConvaiActionObjectDefinition FindObject(ConvaiActionConfig config, string name) =>
            config?.Objects?.Find(o => o != null && string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        ///     Same one-action fixture as <see cref="CreateCharacterWithOneAction" /> ("Move To"),
        ///     plus a second "Wave" action whose authored Enabled flag is configurable.
        /// </summary>
        private ConvaiCharacter CreateCharacterWithTwoActions(bool secondActionEnabled = true)
        {
            ConvaiCharacter character = CreateCharacterWithOneAction();
            ConvaiActionConfigSource source = character.GetComponent<ConvaiActionConfigSource>();
            NoOpActionExecutor executor = character.GetComponent<NoOpActionExecutor>();
            var definitions = new List<ConvaiActionDefinition>(source.Definitions)
            {
                new()
                {
                    ActionName = "Wave",
                    TargetRequirement = ConvaiActionTargetRequirement.None,
                    Executor = executor,
                    Enabled = secondActionEnabled
                }
            };
            source.SetDefinitions(definitions);
            return character;
        }

        private static bool ContainsAction(ConvaiActionConfigPatch config, string actionName)
        {
            if (config?.Actions == null) return false;
            foreach (string rendered in config.Actions)
                if (rendered != null && rendered.StartsWith(actionName, StringComparison.OrdinalIgnoreCase))
                    return true;

            return false;
        }

        private void MakeReady(ConvaiCharacter character)
        {
            _connectionService.RaiseConnected();
            _eventHub.Publish(CharacterReady.Create(character.CharacterId, $"participant-{character.CharacterId}"));
        }

        private ConvaiDynamicContextUpdate FindActionConfigUpdate()
        {
            foreach (ConvaiDynamicContextUpdate update in _connectionService.SentDynamicContextUpdates)
                if (update.ActionConfig != null)
                    return update;

            return null;
        }

        private static ConvaiActionObjectDefinition FindObject(ConvaiActionConfigPatch config, string name)
        {
            if (config?.Objects == null) return null;
            foreach (ConvaiActionObjectDefinition o in config.Objects)
                if (o != null && string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase))
                    return o;

            return null;
        }
    }
}
