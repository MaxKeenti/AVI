using System.Collections.Generic;
using System.Reflection;
using Convai.Domain.Embodiment.Semantics;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Networking.Media;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     A character's voice is bound to the character itself, so a character reconfigured to another
    ///     id between sessions keeps it, and two characters that share an id each keep their own.
    /// </summary>
    internal sealed class CharacterAudioAfterReconfigureTests
    {
        private readonly List<GameObject> _createdObjects = new();
        private AgentRegistry _registry;

        [SetUp]
        public void SetUp() => _registry = new AgentRegistry();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in _createdObjects)
                if (go != null) Object.DestroyImmediate(go);
            _createdObjects.Clear();
        }

        private AudioSource CreateAudioSource(string name)
        {
            var go = new GameObject(name);
            _createdObjects.Add(go);
            return go.AddComponent<AudioSource>();
        }

        /// <summary>What ConvaiAudioOutput does when the character's output registers.</summary>
        private (TestCharacterAgent agent, AudioSource source) RegisterWithOutput(string characterId)
        {
            var agent = new TestCharacterAgent(characterId, characterId);
            AudioSource source = CreateAudioSource($"Voice_{characterId}");
            _registry.RegisterCharacter(agent);
            _registry.SetAudioSource(agent, source);
            return (agent, source);
        }

        [Test]
        public void AReconfiguredCharacter_KeepsItsVoice()
        {
            (TestCharacterAgent agent, AudioSource source) = RegisterWithOutput("first-id");

            agent.CharacterId = "second-id";

            Assert.IsTrue(_registry.TryGetAudioSource(agent, out AudioSource found));
            Assert.AreSame(source, found);
        }

        [Test]
        public void TwoCharactersWithTheSameId_EachKeepTheirOwnVoice()
        {
            (TestCharacterAgent first, AudioSource firstSource) = RegisterWithOutput("shared-id");
            (TestCharacterAgent second, AudioSource secondSource) = RegisterWithOutput("shared-id");

            Assert.IsTrue(_registry.TryGetAudioSource(first, out AudioSource firstFound));
            Assert.IsTrue(_registry.TryGetAudioSource(second, out AudioSource secondFound));
            Assert.AreSame(firstSource, firstFound);
            Assert.AreSame(secondSource, secondFound);
        }

        [Test]
        public void MutingTheNewId_MutesTheCharactersAudioSource()
        {
            (TestCharacterAgent agent, AudioSource source) = RegisterWithOutput("first-id");
            agent.CharacterId = "second-id";
            using var manager = new AudioTrackManager(() => null, _registry, null);

            Assert.IsTrue(manager.SetCharacterAudioMuted("second-id", true));

            Assert.IsTrue(source.mute, "The registry recorded the mute; the character must also go quiet.");
        }

        [Test]
        public void MutingASharedId_MutesEveryCharacterWithIt()
        {
            (_, AudioSource firstSource) = RegisterWithOutput("shared-id");
            (_, AudioSource secondSource) = RegisterWithOutput("shared-id");
            using var manager = new AudioTrackManager(() => null, _registry, null);

            Assert.IsTrue(manager.SetCharacterAudioMuted("shared-id", true));

            Assert.IsTrue(firstSource.mute);
            Assert.IsTrue(secondSource.mute);
        }

        [Test]
        public void TheAudioOutput_ClearsItsBinding_AfterTheCharacterIsReconfigured()
        {
            (ConvaiCharacter character, ConvaiAudioOutput output) = CreateCharacterWithOutput();
            character.Configure("first-id");
            _registry.RegisterCharacter(character);
            Invoke(output, "RegisterAudioSourceWithRegistry");

            character.Configure("second-id");
            Invoke(output, "UnregisterAudioSourceFromRegistry");

            Assert.IsFalse(_registry.TryGetAudioSource(character, out _),
                "The binding it made must not outlive the output.");
        }

        [Test]
        public void TheAudioOutput_BindsTheInstance_BeforeTheCharacterHasAnId()
        {
            (ConvaiCharacter character, ConvaiAudioOutput output) = CreateCharacterWithOutput();
            _registry.RegisterCharacter(character);
            Invoke(output, "RegisterAudioSourceWithRegistry");

            character.Configure("configured-later");

            Assert.IsTrue(_registry.TryGetAudioSource(character, out AudioSource found),
                "A character given its id after its output registered must still be found.");
            Assert.AreSame(output.AudioSource, found);
        }

        private (ConvaiCharacter, ConvaiAudioOutput) CreateCharacterWithOutput()
        {
            var go = new GameObject("Character");
            _createdObjects.Add(go);
            ConvaiCharacter character;
            ConvaiAudioOutput output;
            // Without a ConvaiManager in the scene, OnValidate warns when the character is added.
            using (QuietConsole.HideWarnings())
            {
                character = go.AddComponent<ConvaiCharacter>();
                output = go.AddComponent<ConvaiAudioOutput>();
            }
            // EditMode does not run Awake or OnEnable for these components; wire what they would.
            SetField(output, "_character", character);
            SetField(output, "_agentRegistry", _registry);
            typeof(ConvaiAudioOutput).GetProperty(nameof(ConvaiAudioOutput.AudioSource))!
                .SetValue(output, go.GetComponent<AudioSource>());
            return (character, output);
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"Missing private field {name}.");
            field.SetValue(target, value);
        }

        private static void Invoke(object target, string name)
        {
            MethodInfo method = target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, $"Missing private method {name}.");
            method.Invoke(target, null);
        }
    }
}
