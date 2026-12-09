using System.Collections.Generic;
using System.Reflection;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.Gaze.Core.Conversation;
using Convai.Modules.Gaze.Providers;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Gaze
{
    /// <summary>
    ///     E6 character-to-character mutual gaze: the one reference-counted gaze presence per
    ///     character, the publishSelf flag, self-exclusion, speaker-vs-idle relevance, distance
    ///     culling, the lookAtOthers gate, the default tuning a character without a Character
    ///     Target uses, the eye-line fallback gaze point, and head-anchor resolution across a
    ///     rig rebind.
    /// </summary>
    /// <remarks>
    ///     Unity does not invoke <c>OnEnable</c> for plain MonoBehaviours in edit mode, so
    ///     these tests drive the provider's internal <c>HandleEnable</c>/<c>HandleDisable</c>
    ///     seams — the exact bodies the play-mode lifecycle runs.
    /// </remarks>
    public sealed class CharacterGazeTargetProviderTests
    {
        private readonly List<GameObject> _spawned = new();
        private readonly ConversationRoomModel _room = new();
        private int _frame;

        [SetUp]
        public void SetUp()
        {
            EmbodimentCharacterRegistry.Clear();
            _room.Reset();
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _spawned.Count - 1; i >= 0; i--)
                if (_spawned[i] != null) Object.DestroyImmediate(_spawned[i]);
            _spawned.Clear();
            EmbodimentCharacterRegistry.Clear();
        }

        // ── Presence lifecycle ───────────────────────────────────────────────

        [Test]
        public void EnsureFor_SharesOnePresencePerContext_UntilTheLastRelease()
        {
            GameObject character = NewCharacter("Shared", Vector3.zero);
            EmbodimentContext context = ContextOf(character);

            CharacterGazePresence first = CharacterGazePresence.EnsureFor(context, null);
            CharacterGazePresence second =
                CharacterGazePresence.EnsureFor(context, character.GetComponent<ConvaiCharacter>());
            Assert.That(second, Is.SameAs(first), "One character has one presence, whoever asks for it.");
            Assert.That(CharacterGazePresence.Of(context), Is.SameAs(first), "Published on the context.");
            Assert.That(first.Character, Is.SameAs(character.GetComponent<ConvaiCharacter>()));

            CharacterGazePresence.ReleaseFor(context);
            Assert.That(CharacterGazePresence.Of(context), Is.SameAs(first), "Another owner still holds it.");

            CharacterGazePresence.ReleaseFor(context);
            Assert.That(CharacterGazePresence.Of(context), Is.Null);
        }

        [Test]
        public void CharacterWithoutCharacterTarget_IsACandidate_UnderTheDefaultTuning()
        {
            GameObject observer = NewCharacter("Observer", Vector3.zero);
            GameObject other = NewCharacter("Other", new Vector3(0f, 0f, 3f));
            CharacterGazePresence entry = CharacterGazePresence.EnsureFor(ContextOf(other), null);

            CharacterGazeTuning tuning = CharacterGazeTuning.Default;
            Assert.IsTrue(CharacterGazePresence.TryBuildCandidate(
                    in tuning, ContextOf(observer), observer.transform, entry, out GazeTargetCandidate candidate),
                "Neither character carries a Character Target, and they still see each other.");
            Assert.That(candidate.Priority, Is.EqualTo(7));
        }

        [Test]
        public void CharacterTargetDefaults_AreTheDefaultTuning()
        {
            GameObject character = NewCharacter("Defaults", Vector3.zero);
            CharacterGazeTuning authored = character.AddComponent<CharacterGazeTargetProvider>().Tuning;
            CharacterGazeTuning fallback = CharacterGazeTuning.Default;

            Assert.That(authored.LookAtOthers, Is.EqualTo(fallback.LookAtOthers));
            Assert.That(authored.Priority, Is.EqualTo(fallback.Priority));
            Assert.That(authored.SpeakingPriority, Is.EqualTo(fallback.SpeakingPriority));
            Assert.That(authored.MaxDistance, Is.EqualTo(fallback.MaxDistance));
            Assert.That(authored.FullRelevanceDistance, Is.EqualTo(fallback.FullRelevanceDistance));
            Assert.That(authored.IdleGlanceRelevance, Is.EqualTo(fallback.IdleGlanceRelevance));
            Assert.That(authored.EnableIdleGlances, Is.EqualTo(fallback.EnableIdleGlances));
            Assert.That(authored.IdleGlanceIntervalMin, Is.EqualTo(fallback.IdleGlanceIntervalMin));
            Assert.That(authored.IdleGlanceIntervalMax, Is.EqualTo(fallback.IdleGlanceIntervalMax));
            Assert.That(authored.IdleGlanceDuration, Is.EqualTo(fallback.IdleGlanceDuration));
            Assert.That(authored.IdleGlanceEngagement, Is.EqualTo(fallback.IdleGlanceEngagement));
        }

        [Test]
        public void PublishSelfOff_KeepsThePresence_ButNobodyLooksAtIt()
        {
            GameObject observer = NewCharacter("Observer", Vector3.zero);
            CharacterGazeTargetProvider observerProvider = AddEnabledProvider(observer);
            GameObject hidden = NewCharacter("Hidden", new Vector3(0f, 0f, 3f));
            CharacterGazeTargetProvider hiddenProvider = hidden.AddComponent<CharacterGazeTargetProvider>();
            SetPrivateBool(hiddenProvider, "publishSelf", false);
            hiddenProvider.HandleEnable();
            // Edit Mode runs no OnEnable, so the context joins the character registry by hand.
            EmbodimentCharacterRegistry.Register(ContextOf(hidden));

            CharacterGazePresence entry = EntryOf(hidden);
            Assert.That(entry.Published, Is.False);
            Assert.IsFalse(BuildCandidate(observerProvider, entry, out _), "publishSelf off: not a candidate.");
            Assert.IsFalse(CharacterGazePresence.TryGetByKey(entry.Key, out _, out _),
                "publishSelf off: conversation gaze cannot point at it either.");
        }

        [Test]
        public void DisablingTheCharacterTarget_LeavesASharedPresencePublished()
        {
            GameObject character = NewCharacter("Shared", Vector3.zero);
            EmbodimentContext context = ContextOf(character);
            CharacterGazePresence.EnsureFor(context, null);
            CharacterGazeTargetProvider provider = character.AddComponent<CharacterGazeTargetProvider>();
            SetPrivateBool(provider, "publishSelf", false);
            provider.HandleEnable();

            provider.HandleDisable();

            CharacterGazePresence entry = EntryOf(character);
            Assert.That(entry.Published, Is.True,
                "Its gaze controller still holds the presence, and without the component it is lookable.");
        }

        [Test]
        public void PublishSelf_Registers_AndProviderNeverEmitsItself()
        {
            GameObject character = NewCharacter("Self", Vector3.zero);
            CharacterGazeTargetProvider provider = AddEnabledProvider(character);

            CharacterGazePresence ownEntry = CharacterGazePresence.Of(ContextOf(character));
            Assert.IsNotNull(ownEntry, "publishSelf must publish the character as a lookable target.");
            Assert.IsFalse(BuildCandidate(provider, ownEntry, out _),
                "A provider must never emit a gaze candidate for its own presence.");
        }

        [Test]
        public void Disable_WithdrawsThePresence()
        {
            GameObject character = NewCharacter("Transient", Vector3.zero);
            CharacterGazeTargetProvider provider = AddEnabledProvider(character);
            Assert.IsNotNull(CharacterGazePresence.Of(ContextOf(character)));

            provider.HandleDisable();

            Assert.IsNull(CharacterGazePresence.Of(ContextOf(character)),
                "Disabling the provider must withdraw the character's gaze presence.");
        }

        // ── Candidate relevance ──────────────────────────────────────────────

        [Test]
        public void SpeakingOther_OutranksIdleOther_AtEqualDistance()
        {
            GameObject observer = NewCharacter("Observer", Vector3.zero);
            CharacterGazeTargetProvider provider = AddEnabledProvider(observer);

            CharacterGazePresence speaker =
                BuildEntry("Speaker", new Vector3(0f, 0f, 6f), true);
            CharacterGazePresence idle =
                BuildEntry("Idle", new Vector3(0f, 0f, 6f), false);

            Assert.IsTrue(BuildCandidate(provider, speaker, out GazeTargetCandidate speaking));
            Assert.IsTrue(BuildCandidate(provider, idle, out GazeTargetCandidate notSpeaking));

            Assert.That(speaking.Kind, Is.EqualTo(GazeTargetKind.Character));
            Assert.That(speaking.Relevance, Is.GreaterThan(notSpeaking.Relevance),
                "A speaking character is fully relevant (listeners turn to it); an idle one is not.");
        }

        [Test]
        public void BeyondMaxDistance_EmitsNoCandidate()
        {
            GameObject observer = NewCharacter("Observer", Vector3.zero);
            CharacterGazeTargetProvider provider = AddEnabledProvider(observer);

            CharacterGazePresence farOther =
                BuildEntry("Far", new Vector3(0f, 0f, 40f), true);

            Assert.IsFalse(BuildCandidate(provider, farOther, out _),
                "A character beyond maxDistance (12 m) is not a candidate.");
        }

        [Test]
        public void LookAtOthersDisabled_EmitsNothing_ButStillPublishes()
        {
            GameObject character = NewCharacter("Publisher", Vector3.zero);
            CharacterGazeTargetProvider provider = character.AddComponent<CharacterGazeTargetProvider>();
            SetPrivateBool(provider, "lookAtOthers", false);
            provider.HandleEnable();

            Assert.IsNotNull(CharacterGazePresence.Of(ContextOf(character)),
                "publishSelf still publishes even when lookAtOthers is off.");

            CharacterGazePresence other =
                BuildEntry("Other", new Vector3(0f, 0f, 3f), true);
            Assert.IsFalse(BuildCandidate(provider, other, out _),
                "A provider with lookAtOthers off must not emit candidates.");
        }

        // ── Gaze point ───────────────────────────────────────────────────────

        [Test]
        public void RootFallbackAnchor_LiftsGazePointToEyeLine()
        {
            GameObject observer = NewCharacter("Observer", Vector3.zero);
            CharacterGazeTargetProvider provider = AddEnabledProvider(observer);

            // No head bone resolvable (no rig binding on the test character), so the presence
            // stays on the root fallback — the candidate must aim at the eye line, not the feet.
            CharacterGazePresence other =
                BuildEntry("Headless", new Vector3(0f, 0f, 3f), false);

            Assert.IsTrue(BuildCandidate(provider, other, out GazeTargetCandidate candidate));
            Assert.That(candidate.WorldPoint.y, Is.EqualTo(other.EyeLineOffset).Within(0.001f),
                "The root-fallback gaze point is lifted to the eye line so characters do not stare at feet.");
        }

        [Test]
        public void HeadAnchor_FallsBackToRoot_AndSurvivesRebind()
        {
            GameObject character = NewCharacter("Camila", Vector3.zero);
            CharacterGazeTargetProvider provider = AddEnabledProvider(character);
            CharacterGazePresence entry = EntryOf(character);

            Assert.IsNotNull(entry.Root);
            Assert.AreEqual(entry.Root, entry.HeadAnchor,
                "With no head bone the anchor falls back to the character root.");

            Assert.IsTrue(EmbodimentContext.TryResolve(provider, out EmbodimentContext context));
            context.NotifyRigBindingChanged();

            Assert.AreEqual(entry.Root, entry.HeadAnchor,
                "A rebind re-resolves the anchor (still root here) without breaking the presence.");
            Assert.That(entry.DisplayName, Is.EqualTo(entry.Root.name));
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        private GameObject NewCharacter(string name, Vector3 position)
        {
            var go = new GameObject(name);
            go.transform.position = position;
            go.AddComponent<ConvaiCharacter>();
            _spawned.Add(go);
            return go;
        }

        private static EmbodimentContext ContextOf(GameObject character)
        {
            Assert.IsTrue(EmbodimentContext.TryResolve(character.GetComponent<ConvaiCharacter>(), out EmbodimentContext context));
            return context;
        }

        private static CharacterGazePresence EntryOf(GameObject character)
        {
            CharacterGazePresence presence = CharacterGazePresence.Of(ContextOf(character));
            Assert.IsNotNull(presence, $"No gaze presence for '{character.name}'.");
            return presence;
        }

        /// <summary>
        ///     The provider's character's candidate for <paramref name="other" />, as the character provider builds
        ///     it from the observer's room.
        /// </summary>
        private bool BuildCandidate(
            CharacterGazeTargetProvider observer,
            CharacterGazePresence other,
            out GazeTargetCandidate candidate)
        {
            CharacterGazeTuning tuning = observer.Tuning;
            return CharacterGazePresence.TryBuildCandidate(
                in tuning, ContextOf(observer.gameObject), observer.transform, other, out candidate,
                room: _room.Current);
        }

        private static CharacterGazeTargetProvider AddEnabledProvider(GameObject character)
        {
            var provider = character.AddComponent<CharacterGazeTargetProvider>();
            provider.HandleEnable();
            return provider;
        }

        // A character the observer's room hears speaking, or not.
        private CharacterGazePresence BuildEntry(string name, Vector3 position, bool speaking)
        {
            GameObject go = NewCharacter(name, position);
            Assert.IsTrue(EmbodimentContext.TryResolve(go.GetComponent<ConvaiCharacter>(), out EmbodimentContext context));

            var entry = new CharacterGazePresence
            {
                Context = context,
                Root = go.transform,
                HeadAnchor = go.transform,
                DisplayName = name
            };
            _room.ReportParticipant(entry.Key, position, Vector3.forward, speaking, speaking ? 0.5f : 0f, name);
            _room.Refresh(0f, ++_frame, ConversationRoomTuning.Default);
            return entry;
        }

        private static void SetPrivateBool(object target, string field, bool value) =>
            target.GetType()
                .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(target, value);
    }
}
