using System;
using System.Collections.Generic;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Actions;
using Convai.Runtime;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.SceneMetadata;
using Convai.Shared.Actions;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;
using ILogger = Convai.Domain.Logging.ILogger;

namespace Convai.Tests.EditMode.Runtime
{
    [TestFixture]
    public sealed class ConvaiWorldObjectEnvironmentTests
    {
        private readonly List<GameObject> _createdObjects = new();
        private MockRoomConnectionService _connectionService;
        private EventHub _eventHub;
        private MockAgentRegistry _agentRegistry;
        private TestLogger _logger;
        private QuietConsole _quiet;

        [SetUp]
        public void SetUp()
        {
            ConvaiWorldObjectRegistry.Clear();
            _eventHub = new EventHub(new ImmediateUnityScheduler());
            _connectionService = new MockRoomConnectionService();
            _agentRegistry = new MockAgentRegistry();
            _logger = new TestLogger();

            // Edit Mode characters have no ConvaiManager, so ConvaiCharacter.OnValidate warns by design.
            _quiet = QuietConsole.HideWarnings();
        }

        [TearDown]
        public void TearDown()
        {
            ConvaiWorldObjectRegistry.Clear();

            foreach (GameObject go in _createdObjects)
                if (go != null)
                    Object.DestroyImmediate(go);

            _createdObjects.Clear();
            _quiet?.Dispose();
        }

        [Test]
        public void SeedTrackedStateOntoCharacter_SetsDynamicContextStateKey()
        {
            ConvaiCharacter character = CreateCharacter();
            ConvaiWorldObject metadata = CreateWorldObject("chest", "Treasure chest", ("Health", "100"));

            MakeReady(character);
            metadata.SeedTrackedStateOntoCharacter(character);
            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            Assert.AreEqual(
                "chest.Health is 100",
                _connectionService.SentDynamicContextUpdates[0].Text);
        }

        [Test]
        public void SetTrackedPropertyValue_PushesChangedValueOnlyToRegisteredCharacter()
        {
            ConvaiCharacter character = CreateCharacter();
            _agentRegistry.RegisterCharacter(character);
            ConvaiWorldObject metadata = CreateWorldObject("chest", "Treasure chest", ("Health", "100"));

            MakeReady(character);
            _connectionService.SentDynamicContextUpdates.Clear();

            metadata.SetTrackedPropertyValue("Health", "50", ConvaiRespondMode.Silent, _agentRegistry);
            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            Assert.AreEqual(
                "chest.Health is 50",
                _connectionService.SentDynamicContextUpdates[0].Text);

            metadata.SetTrackedPropertyValue("Health", "50", ConvaiRespondMode.Silent, _agentRegistry);
            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
        }

        [Test]
        public void CharacterReady_SendsEveryWorldObjectIncludingActionTargets()
        {
            // The service shows an action config's objects only while the character has actions.
            ConvaiCharacter character = CreateCharacterWithActionObject("cube");
            CreateWorldObject("cube", "Connect-time cube");
            CreateWorldObject("lever", "Post-connect lever");

            MakeReady(character);

            Assert.AreEqual(1, _connectionService.SentSceneMetadataUpdates.Count);
            Assert.That(Names(_connectionService.SentSceneMetadataUpdates[0]), Is.EquivalentTo(new[] { "cube", "lever" }));
        }

        [Test]
        public void SceneMetadataTheConnectRequestCarried_IsSentAgainOnlyWhenItChanges()
        {
            ConvaiCharacter character = CreateCharacter();
            CreateWorldObject("arm", "An orange robotic arm on a black cylindrical base");
            character.SetConnectSceneMetadata(ConvaiWorldObjectRegistry.GetSceneMetadataList());

            MakeReady(character);
            Assert.That(_connectionService.SentSceneMetadataUpdates, Is.Empty);

            CreateWorldObject("stack light", "A red, amber and green stack light");
            character.MarkPendingSceneMetadataSync();
            character.DynamicContext.Flush();

            Assert.That(_connectionService.SentSceneMetadataUpdates, Has.Count.EqualTo(1));
            Assert.That(Names(_connectionService.SentSceneMetadataUpdates[0]), Is.EquivalentTo(new[] { "arm", "stack light" }));
        }

        [Test]
        public void ChangedDescriptionIsSentAgain()
        {
            ConvaiCharacter character = CreateCharacter();
            ConvaiWorldObject arm = CreateWorldObject("arm", "A robotic arm");
            MakeReady(character);
            Assert.That(_connectionService.SentSceneMetadataUpdates, Has.Count.EqualTo(1));

            arm.ObjectDescription = "An orange robotic arm";
            character.MarkPendingSceneMetadataSync();
            character.DynamicContext.Flush();

            Assert.That(_connectionService.SentSceneMetadataUpdates, Has.Count.EqualTo(2));
            Assert.That(_connectionService.SentSceneMetadataUpdates[1][0].Description, Is.EqualTo("An orange robotic arm"));
        }

        [Test]
        public void WorldObjectEditsReachTheNextFlushAndAReconnectResendsTheWholeList()
        {
            var services = new ConvaiSceneServices(agentRegistry: _agentRegistry);
            ConvaiSceneComponents.Attach(services);
            try
            {
                ConvaiCharacter character = CreateCharacter();
                _agentRegistry.RegisterCharacter(character);
                ConvaiWorldObject arm = EnableWorldObject("arm", "A robotic arm");
                EnableWorldObject("lamp", "A lamp");
                MakeReady(character);
                Assert.That(_connectionService.SentSceneMetadataUpdates, Has.Count.EqualTo(1));

                arm.ObjectDescription = "An orange robotic arm";
                character.DynamicContext.Flush();
                Assert.That(_connectionService.SentSceneMetadataUpdates, Has.Count.EqualTo(2), "A setter edit is sent.");
                Assert.That(Description(_connectionService.SentSceneMetadataUpdates[1], "arm"), Is.EqualTo("An orange robotic arm"));

                // An Inspector edit writes the field and calls OnValidate, bypassing the setter.
                var serialized = new UnityEditor.SerializedObject(arm);
                serialized.FindProperty("_objectDescription").stringValue = "A dusty orange robotic arm";
                serialized.ApplyModifiedProperties();
                character.DynamicContext.Flush();
                Assert.That(_connectionService.SentSceneMetadataUpdates, Has.Count.EqualTo(3), "An Inspector edit is sent.");
                Assert.That(Description(_connectionService.SentSceneMetadataUpdates[2], "arm"), Is.EqualTo("A dusty orange robotic arm"));

                // A new session's room knows nothing, so its ready sends every object again, unchanged ones included.
                _connectionService.RaiseState(SessionState.Disconnected);
                MakeReady(character);
                Assert.That(_connectionService.SentSceneMetadataUpdates, Has.Count.EqualTo(4));
                Assert.That(Names(_connectionService.SentSceneMetadataUpdates[3]), Is.EquivalentTo(new[] { "arm", "lamp" }));
                Assert.That(Description(_connectionService.SentSceneMetadataUpdates[3], "arm"), Is.EqualTo("A dusty orange robotic arm"));
            }
            finally { ConvaiSceneComponents.Detach(services); }
        }

        [Test]
        public void InspectorRenameRetiresTrackedStateKeyedByTheOldName()
        {
            var services = new ConvaiSceneServices(agentRegistry: _agentRegistry);
            ConvaiSceneComponents.Attach(services);
            try
            {
                ConvaiCharacter character = CreateCharacter();
                _agentRegistry.RegisterCharacter(character);
                ConvaiWorldObject chest = EnableWorldObject("chest", "Treasure chest", ("Health", "100"));
                MakeReady(character);
                Assert.That(character.DynamicContext.TryGetStateValue("chest.Health", out _), Is.True);
                chest.SetTrackedPropertyValue("Health", "40");

                var serialized = new UnityEditor.SerializedObject(chest);
                serialized.FindProperty("_objectName").stringValue = "strongbox";
                serialized.ApplyModifiedProperties();

                // The rename itself sends the current value under the new key.
                Assert.That(character.DynamicContext.TryGetStateValue("chest.Health", out _), Is.False);
                Assert.That(character.DynamicContext.TryGetStateValue("strongbox.Health", out string value), Is.True);
                Assert.That(value, Is.EqualTo("40"));
            }
            finally { ConvaiSceneComponents.Detach(services); }
        }

        [Test]
        public void CharacterReadyBeforeConnected_FlushesPostConnectSceneMetadataOnceConnected()
        {
            // The room manager holds Connected until the room has connected, so bot-ready can come first.
            ConvaiCharacter character = CreateCharacterWithActionObject("cube");
            CreateWorldObject("cube", "Connect-time cube");
            CreateWorldObject("lever", "Post-connect lever");

            _connectionService.RaiseState(SessionState.Connecting);
            _eventHub.Publish(CharacterReady.Create(character.CharacterId, $"participant-{character.CharacterId}"));
            Assert.IsEmpty(_connectionService.SentSceneMetadataUpdates);

            _connectionService.RaiseConnected();

            Assert.AreEqual(1, _connectionService.SentSceneMetadataUpdates.Count);
            Assert.That(Names(_connectionService.SentSceneMetadataUpdates[0]), Is.EquivalentTo(new[] { "cube", "lever" }));
        }

        [Test]
        public void Flush_CoFlushesSceneMetadataAfterDynamicContext()
        {
            // Added after ready, so the flush has a change to send; unchanged metadata is not sent again.
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            CreateWorldObject("lever", "Post-connect lever");
            _connectionService.SentSceneMetadataUpdates.Clear();
            _connectionService.SentDynamicContextUpdates.Clear();

            character.DynamicContext.SetState("Health", "100");
            character.MarkPendingSceneMetadataSync();
            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            Assert.AreEqual(1, _connectionService.SentSceneMetadataUpdates.Count);
            Assert.AreEqual("lever", _connectionService.SentSceneMetadataUpdates[0][0].Name);
        }

        [Test]
        public void Flush_WithOnlySceneMetadataDirty_SendsSceneMetadata()
        {
            // Added after ready, so the flush has a change to send; unchanged metadata is not sent again.
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            CreateWorldObject("lever", "Post-connect lever");
            _connectionService.SentSceneMetadataUpdates.Clear();
            _connectionService.SentDynamicContextUpdates.Clear();

            character.MarkPendingSceneMetadataSync();
            character.DynamicContext.Flush();

            Assert.IsEmpty(_connectionService.SentDynamicContextUpdates);
            Assert.AreEqual(1, _connectionService.SentSceneMetadataUpdates.Count);
            Assert.AreEqual("lever", _connectionService.SentSceneMetadataUpdates[0][0].Name);
        }

        [Test]
        public void Flush_ResetAndSceneMetadataDirty_SendsSceneMetadataAfterReset()
        {
            // Added after ready, so the flush has a change to send; unchanged metadata is not sent again.
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            CreateWorldObject("lever", "Post-connect lever");
            _connectionService.SentSceneMetadataUpdates.Clear();
            _connectionService.SentDynamicContextUpdates.Clear();

            character.DynamicContext.Reset();
            character.MarkPendingSceneMetadataSync();
            character.DynamicContext.Flush();

            Assert.AreEqual(1, _connectionService.SentDynamicContextUpdates.Count);
            Assert.AreEqual(ConvaiContextUpdateMode.Reset, _connectionService.SentDynamicContextUpdates[0].Mode);
            Assert.AreEqual(1, _connectionService.SentSceneMetadataUpdates.Count);
            Assert.AreEqual("lever", _connectionService.SentSceneMetadataUpdates[0][0].Name);
        }

        [Test]
        public void RemovingLastMetadataSendsOneEmptyReplacementAndSkipsEmptyStartup()
        {
            ConvaiCharacter character = CreateCharacter();
            MakeReady(character);
            Assert.That(_connectionService.SentSceneMetadataUpdates, Is.Empty);
            ConvaiWorldObject metadata = CreateWorldObject("lamp", "A lamp");
            character.MarkPendingSceneMetadataSync(); character.DynamicContext.Flush();
            Assert.That(_connectionService.SentSceneMetadataUpdates, Has.Count.EqualTo(1));
            Object.DestroyImmediate(metadata.gameObject);
            character.MarkPendingSceneMetadataSync(); character.DynamicContext.Flush();
            Assert.That(_connectionService.SentSceneMetadataUpdates, Has.Count.EqualTo(2));
            Assert.That(_connectionService.SentSceneMetadataUpdates[1], Is.Empty);
            character.MarkPendingSceneMetadataSync(); character.DynamicContext.Flush();
            Assert.That(_connectionService.SentSceneMetadataUpdates, Has.Count.EqualTo(2));
        }

        [Test]
        public void SpatialPollingUpdatesMovingObjectsAndRetiresOnlyOwnedFacts()
        {
            ConvaiCharacter character = CreateCharacter();
            _agentRegistry.RegisterCharacter(character);
            ConvaiWorldObject metadata = CreateWorldObject("exhibit", "A red exhibit");
            metadata.IncludeSpatialContext = true;
            metadata.transform.position = new Vector3(0, 0, 3);
            string key = "scene-object." + Convai.Shared.Compatibility.ConvaiObjectId.Of(metadata) + ".spatial";
            MakeReady(character);
            character.DynamicContext.SetState("authored.fact", "Keep this fact");
            var producer = new ConvaiSpatialContextProducer();
            try
            {
                producer.Poll(_agentRegistry);
                Assert.That(character.DynamicContext.TryGetStateValue(key, out string value), Is.True);
                Assert.That(value, Is.EqualTo("exhibit: 3 m in front of TestCharacter; visible to TestCharacter; stationary"));
                metadata.transform.position = new Vector3(4, 0, 0);
                producer.Poll(_agentRegistry);
                Assert.That(character.DynamicContext.TryGetStateValue(key, out value), Is.True);
                Assert.That(value, Does.Contain("4 m to TestCharacter's right").And.Contain("moving"));
                character.DynamicContext.Flush();
                Assert.That(_connectionService.SentDynamicContextUpdates[^1].Reaction, Is.EqualTo(ConvaiRespondMode.Silent));
                metadata.gameObject.SetActive(false);
                producer.Poll(_agentRegistry);
                Assert.That(character.DynamicContext.TryGetStateValue(key, out _), Is.False);
                Assert.That(character.DynamicContext.TryGetStateValue("authored.fact", out value), Is.True);
                Assert.That(value, Is.EqualTo("Keep this fact"));
            }
            finally { producer.Clear(); }
        }

        [Test]
        public void SpatialFactsHoldTheirBandThroughSmallMovesAndTurns()
        {
            ConvaiCharacter character = CreateCharacter();
            _agentRegistry.RegisterCharacter(character);
            ConvaiWorldObject metadata = CreateWorldObject("exhibit", "A red exhibit");
            metadata.IncludeSpatialContext = true;
            metadata.transform.position = new Vector3(0, 0, 3);
            string key = SpatialKey(metadata);
            MakeReady(character);
            var producer = new ConvaiSpatialContextProducer();
            try
            {
                producer.Poll(_agentRegistry);
                metadata.transform.position = new Vector3(0, 0, 3.3f);
                character.transform.rotation = Quaternion.Euler(0, 50, 0);
                producer.Poll(_agentRegistry);
                Assert.That(character.DynamicContext.TryGetStateValue(key, out string value), Is.True);
                Assert.That(value, Does.Contain("3 m in front of TestCharacter"), "Jitter just past a band or sector edge must not rewrite the fact.");

                metadata.transform.position = new Vector3(0, 0, 3.5f);
                character.transform.rotation = Quaternion.Euler(0, 70, 0);
                producer.Poll(_agentRegistry);
                Assert.That(character.DynamicContext.TryGetStateValue(key, out value), Is.True);
                Assert.That(value, Does.Contain("3.5 m to TestCharacter's left"));
            }
            finally { producer.Clear(); }
        }

        [Test]
        public void SpatialFactForALogicalGroupSaysHowManyObjectsShareItsName()
        {
            ConvaiCharacter character = CreateCharacter();
            _agentRegistry.RegisterCharacter(character);
            ConvaiWorldObject root = CreateWorldObject("robotic arm", "An orange robotic arm");
            root.IncludeSpatialContext = true;
            ConvaiWorldObject near = CreateWorldObject("arm 1", "member");
            ConvaiWorldObject far = CreateWorldObject("arm 2", "member");
            near.transform.position = new Vector3(-2, 0, 0);
            far.transform.position = new Vector3(0, 0, 8);
            var group = root.gameObject.AddComponent<ConvaiLogicalObjectGroup>();
            group.Members.Add(near);
            group.Members.Add(far);
            MakeReady(character);
            var producer = new ConvaiSpatialContextProducer();
            try
            {
                producer.Poll(_agentRegistry);
                Assert.That(character.DynamicContext.TryGetStateValue(SpatialKey(root), out string value), Is.True);
                Assert.That(value, Does.StartWith("robotic arm (nearest of 2): 2 m to TestCharacter's left"));
            }
            finally { producer.Clear(); }
        }

        [Test]
        public void SpatialFactsAreCappedToTheNearestObjects()
        {
            ConvaiCharacter character = CreateCharacter();
            _agentRegistry.RegisterCharacter(character);
            var keys = new List<string>();
            for (int i = 0; i < ConvaiSpatialContextProducer.MaxFactsPerCharacter + 4; i++)
            {
                ConvaiWorldObject metadata = CreateWorldObject("exhibit " + i, "An exhibit");
                metadata.IncludeSpatialContext = true;
                metadata.transform.position = new Vector3(0, 0, i + 1);
                keys.Add(SpatialKey(metadata));
            }
            MakeReady(character);
            var producer = new ConvaiSpatialContextProducer();
            try
            {
                producer.Poll(_agentRegistry);
                for (int i = 0; i < keys.Count; i++)
                    Assert.That(character.DynamicContext.TryGetStateValue(keys[i], out _),
                        Is.EqualTo(i < ConvaiSpatialContextProducer.MaxFactsPerCharacter), keys[i]);
            }
            finally { producer.Clear(); }
        }

        [Test]
        public void SpatialFactsWaitForTheConversation()
        {
            ConvaiCharacter character = CreateCharacter();
            _agentRegistry.RegisterCharacter(character);
            ConvaiWorldObject metadata = CreateWorldObject("exhibit", "A red exhibit");
            metadata.IncludeSpatialContext = true;
            var producer = new ConvaiSpatialContextProducer();
            try
            {
                producer.Poll(_agentRegistry);
                Assert.That(character.DynamicContext.TryGetStateValue(SpatialKey(metadata), out _), Is.False);
                MakeReady(character);
                producer.Poll(_agentRegistry);
                Assert.That(character.DynamicContext.TryGetStateValue(SpatialKey(metadata), out _), Is.True);
            }
            finally { producer.Clear(); }
        }

        [Test]
        public void PollDriverStoppedAndRestartedInOneFrameKeepsPolling()
        {
            System.Reflection.FieldInfo instance = typeof(ConvaiWorldObjectPollDriver).GetField(
                "_instance", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var managerObject = new GameObject("Convai Manager");
            _createdObjects.Add(managerObject);
            var services = new ConvaiSceneServices(managerObject.AddComponent<ConvaiManager>());
            ConvaiSceneComponents.Attach(services);
            instance.SetValue(null, null);
            try
            {
                ConvaiWorldObjectPollDriver.EnsureStarted();
                var driver = managerObject.GetComponent<ConvaiWorldObjectPollDriver>();
                ConvaiWorldObjectPollDriver.StopIfIdle();
                Assert.That(driver.enabled, Is.False);
                ConvaiWorldObjectPollDriver.EnsureStarted();
                Assert.That(instance.GetValue(null), Is.SameAs(driver));
                Assert.That(driver.enabled, Is.True);
            }
            finally
            {
                ConvaiSceneComponents.Detach(services);
                instance.SetValue(null, null);
            }
        }

        [Test]
        public void RegistrationStatusIsNotSerialized()
        {
            ConvaiWorldObject metadata = CreateWorldObject("lamp", "A lamp");
            Assert.That(JsonUtility.ToJson(metadata), Does.Not.Contain("_isRegistered"));
        }

        private static IEnumerable<string> Names(IReadOnlyList<Convai.Runtime.Protocol.Messages.SceneMetadata> payload)
        {
            foreach (Convai.Runtime.Protocol.Messages.SceneMetadata entry in payload) yield return entry.Name;
        }

        private static string Description(IReadOnlyList<Convai.Runtime.Protocol.Messages.SceneMetadata> payload, string name)
        {
            foreach (Convai.Runtime.Protocol.Messages.SceneMetadata entry in payload)
                if (entry.Name == name) return entry.Description;
            return null;
        }

        // Play Mode stand-in: Edit Mode never calls OnEnable, which is what registers a world object.
        private ConvaiWorldObject EnableWorldObject(
            string objectName,
            string description,
            params (string PropertyName, string InitialValue)[] trackedProperties)
        {
            GameObject go = CreateInactiveWorldObject(objectName, description);
            ConvaiWorldObject metadata = AddMetadata(go, objectName, description, trackedProperties);
            go.SetActive(true);
            typeof(ConvaiWorldObject)
                .GetMethod("OnEnable", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(metadata, null);
            Assert.That(metadata.IsRegistered, Is.True);
            return metadata;
        }

        private static string SpatialKey(ConvaiWorldObject metadata) =>
            "scene-object." + Convai.Shared.Compatibility.ConvaiObjectId.Of(metadata) + ".spatial";

        private ConvaiCharacter CreateCharacter(string characterId = "test-char-id", string characterName = "TestCharacter")
        {
            var go = new GameObject(characterName);
            _createdObjects.Add(go);

            var character = go.AddComponent<ConvaiCharacter>();
            character.Configure(characterId, characterName);
            character.InjectDependencies(new ConvaiCharacterDependencies(
                _eventHub,
                _connectionService,
                new MockRoomAudioService(),
                _agentRegistry,
                _logger));

            return character;
        }

        private ConvaiCharacter CreateCharacterWithActionObject(string objectName)
        {
            ConvaiCharacter character = CreateCharacter();
            var source = character.gameObject.AddComponent<ConvaiActionConfigSource>();
            var executor = character.gameObject.AddComponent<ConvaiUnityEventActionExecutor>();
            SetPrivateField(source, "_definitions", new List<ConvaiActionDefinition>
            {
                new() { ActionName = "Move To", Executor = executor }
            });
            SetPrivateField(source, "_objects", new List<ConvaiActionObjectDefinition>
            {
                new() { Name = objectName }
            });
            return character;
        }

        private ConvaiWorldObject CreateWorldObject(
            string objectName,
            string description,
            params (string PropertyName, string InitialValue)[] trackedProperties)
        {
            GameObject go = CreateInactiveWorldObject(objectName, description);
            ConvaiWorldObject metadata = AddMetadata(go, objectName, description, trackedProperties);

            go.SetActive(true);
            EnsureRegistered(metadata);
            return metadata;
        }

        private GameObject CreateInactiveWorldObject(string objectName, string description)
        {
            var go = new GameObject(objectName);
            _createdObjects.Add(go);
            go.SetActive(false);
            return go;
        }

        private static ConvaiWorldObject AddMetadata(
            GameObject go,
            string objectName,
            string description,
            params (string PropertyName, string InitialValue)[] trackedProperties)
        {
            ConvaiWorldObject metadata = go.AddComponent<ConvaiWorldObject>();
            metadata.ObjectName = objectName;
            metadata.ObjectDescription = description;

            if (trackedProperties.Length > 0)
            {
                var properties = new List<ConvaiTrackedContextProperty>(trackedProperties.Length);
                foreach ((string propertyName, string initialValue) in trackedProperties)
                {
                    var property = new ConvaiTrackedContextProperty();
                    SetPrivateField(property, "_propertyName", propertyName);
                    SetPrivateField(property, "_initialValue", initialValue);
                    properties.Add(property);
                }

                SetPrivateField(metadata, "_trackedProperties", properties);
            }

            return metadata;
        }

        private static void EnsureRegistered(ConvaiWorldObject metadata)
        {
            if (metadata == null || metadata.IsRegistered) return;
            ConvaiWorldObjectRegistry.RegisterMetadata(metadata);
        }

        private void MakeReady(ConvaiCharacter character)
        {
            _connectionService.RaiseConnected();
            _eventHub.Publish(CharacterReady.Create(character.CharacterId, $"participant-{character.CharacterId}"));
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            System.Reflection.FieldInfo field = target.GetType().GetField(
                fieldName,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(field, $"Expected field '{fieldName}' on {target.GetType().Name}.");
            field.SetValue(target, value);
        }
    }
}
