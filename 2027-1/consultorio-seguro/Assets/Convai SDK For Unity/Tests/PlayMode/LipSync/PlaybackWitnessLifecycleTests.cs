using System.Collections;
using System.Reflection;
using Convai.Domain.Embodiment.Interfaces;
using Convai.Modules.LipSync;
using Convai.Runtime.Embodiment.Speech;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Convai.Tests.PlayMode.LipSync
{
    /// <summary>
    ///     The links that make <see cref="ISpeechPlaybackWitness" /> available for a character
    ///     carrying a <see cref="ConvaiLipSyncComponent" />: the witness registers itself when it is
    ///     enabled, withdraws when it is disabled, and the factory the LipSync module registers adds
    ///     one when a LipSync component is present but no witness has been created yet.
    /// </summary>
    /// <remarks>
    ///     These belong in Play Mode because every one of them is a claim about
    ///     <c>OnEnable</c>/<c>OnDisable</c>, which Unity does not run in Edit Mode for a component
    ///     without <c>[ExecuteAlways]</c>. The graceful-degradation cases that need no lifecycle stay
    ///     in Edit Mode, in <c>PlaybackWitnessProvisionTests</c>.
    /// </remarks>
    public sealed class PlaybackWitnessLifecycleTests
    {
        private GameObject _root;

        [TearDown]
        public void TearDown()
        {
            if (_root != null) Object.DestroyImmediate(_root);
        }

        /// <summary>
        ///     Builds a character carrying a tick scheduler, a composition root and LipSync, with
        ///     the pieces in place before anything that registers against them is added.
        /// </summary>
        /// <remarks>
        ///     A bare test scene has no <c>ConvaiManager</c>, and <see cref="ConvaiCharacter" />
        ///     correctly says so the moment it wakes. Only that call is kept out of the console and
        ///     the report is asserted on, so a genuine error raised by anything else in these tests
        ///     still fails them.
        /// </remarks>
        private void BuildCharacter(string name)
        {
            _root = new GameObject(name);

            ConvaiCharacter character;
            using (QuietConsole quiet = QuietConsole.HideAll())
            {
                character = _root.AddComponent<ConvaiCharacter>();
                Assert.That(quiet.Contains(LogType.Error, "Convai SDK Setup Error"), Is.True,
                    "A character with no ConvaiManager in the scene must report the setup error.");
            }

            GiveTheCharacterAnId(character);

            _root.AddComponent<EmbodimentTickScheduler>();
            _root.AddComponent<EmbodimentContext>();
            _root.AddComponent<ConvaiLipSyncComponent>();
        }

        /// <summary>
        ///     Sets the character's dashboard id, which is normally authored in the Inspector and
        ///     has no runtime setter.
        /// </summary>
        /// <remarks>
        ///     Without one, LipSync correctly refuses to start and disables itself, and the
        ///     fixture would be measuring a character the SDK has already declared unusable. This
        ///     reaches the serialized field directly; if it is ever renamed the assertion below
        ///     says so rather than the fixture quietly reverting to that state.
        /// </remarks>
        private static void GiveTheCharacterAnId(ConvaiCharacter character)
        {
            FieldInfo idField = typeof(ConvaiCharacter)
                .GetField("_characterId", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(idField, Is.Not.Null, "ConvaiCharacter must declare a serialized _characterId field.");

            idField.SetValue(character, "playback-witness-test-character");
        }

        private EmbodimentContext Context => _root.GetComponent<EmbodimentContext>();

        [UnityTest]
        public IEnumerator Witness_OnEnable_RegistersAsTheCharactersWitness()
        {
            BuildCharacter(nameof(Witness_OnEnable_RegistersAsTheCharactersWitness));
            yield return null;

            var witness = _root.AddComponent<ConvaiLipSyncPlaybackWitness>();
            yield return null;

            Assert.That(Context.SpeechPlaybackWitness, Is.SameAs(witness),
                "Enabling the witness must make it the character's speech playback witness.");
        }

        [UnityTest]
        public IEnumerator Witness_OnDisable_WithdrawsTheWitness()
        {
            BuildCharacter(nameof(Witness_OnDisable_WithdrawsTheWitness));
            yield return null;

            var witness = _root.AddComponent<ConvaiLipSyncPlaybackWitness>();
            yield return null;

            Assume.That(Context.SpeechPlaybackWitness, Is.SameAs(witness));

            witness.enabled = false;
            yield return null;

            Assert.That(Context.SpeechPlaybackWitness, Is.Null,
                "Disabling must withdraw the witness rather than leave consumers reading a dead one.");
        }

        [UnityTest]
        public IEnumerator Witness_DisableThenReEnable_IsRegisteredAgain()
        {
            BuildCharacter(nameof(Witness_DisableThenReEnable_IsRegisteredAgain));
            yield return null;

            var witness = _root.AddComponent<ConvaiLipSyncPlaybackWitness>();
            yield return null;

            for (int cycle = 0; cycle < 2; cycle++)
            {
                witness.enabled = false;
                yield return null;
                witness.enabled = true;
                yield return null;
            }

            Assert.That(Context.SpeechPlaybackWitness, Is.SameAs(witness));
        }

        [UnityTest]
        public IEnumerator Factory_LipSyncPresentAndNoWitness_AddsAndRegistersOne()
        {
            BuildCharacter(nameof(Factory_LipSyncPresentAndNoWitness_AddsAndRegistersOne));
            yield return null;

            Assert.That(EmbodimentContextPlaybackWitnessProvisioner.HasFactory, Is.True,
                "The LipSync installer must register its factory before the first scene loads.");

            bool created = EmbodimentContextPlaybackWitnessProvisioner.TryProvide(Context);
            yield return null;

            Assert.That(created, Is.True,
                "A ConvaiLipSyncComponent is present, so the witness must be created and registered.");
            Assert.That(Context.SpeechPlaybackWitness, Is.InstanceOf<ConvaiLipSyncPlaybackWitness>(),
                "The added witness must be the registered one.");
            Assert.That(_root.GetComponents<ConvaiLipSyncPlaybackWitness>().Length, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator Factory_CalledAgainAfterProvisioning_KeepsTheSameWitness()
        {
            BuildCharacter(nameof(Factory_CalledAgainAfterProvisioning_KeepsTheSameWitness));
            yield return null;

            EmbodimentContextPlaybackWitnessProvisioner.TryProvide(Context);
            yield return null;

            ISpeechPlaybackWitness first = Context.SpeechPlaybackWitness;
            Assume.That(first, Is.Not.Null);

            bool secondCallOk = EmbodimentContextPlaybackWitnessProvisioner.TryProvide(Context);
            yield return null;

            Assert.That(secondCallOk, Is.True);
            Assert.That(Context.SpeechPlaybackWitness, Is.SameAs(first),
                "Re-invoking the factory must not replace the existing witness.");
            Assert.That(_root.GetComponents<ConvaiLipSyncPlaybackWitness>().Length, Is.EqualTo(1),
                "Exactly one witness component must exist after repeated factory calls.");
        }
    }
}
