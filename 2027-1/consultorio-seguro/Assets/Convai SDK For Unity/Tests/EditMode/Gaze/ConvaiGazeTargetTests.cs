using System.Collections.Generic;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.Gaze.Providers;
using Convai.Runtime.SceneMetadata;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Gaze
{
    /// <summary>
    ///     The declarative <see cref="ConvaiGazeTarget" />: registry lifecycle, distance-relevance
    ///     falloff, aim-offset gaze point, candidate identity, and the optional World Object read.
    /// </summary>
    /// <remarks>
    ///     Unity does not invoke <c>OnEnable</c> for plain MonoBehaviours in edit mode, so these
    ///     tests drive the component's internal <c>HandleEnable</c>/<c>HandleDisable</c> seams —
    ///     the exact bodies the play-mode lifecycle runs.
    /// </remarks>
    public sealed class ConvaiGazeTargetTests
    {
        private readonly List<GameObject> _spawned = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = _spawned.Count - 1; i >= 0; i--)
            {
                if (_spawned[i] == null) continue;
                ConvaiGazeTarget target = _spawned[i].GetComponent<ConvaiGazeTarget>();
                if (target != null) target.HandleDisable();
                Object.DestroyImmediate(_spawned[i]);
            }
            _spawned.Clear();
        }

        // ── Registry lifecycle ───────────────────────────────────────────────

        [Test]
        public void HandleEnable_Registers_DoubleEnableDoesNotDuplicate()
        {
            ConvaiGazeTarget target = NewTarget("Target", Vector3.zero);

            target.HandleEnable();
            Assert.That(GazeTargetProviders.All, Has.Member(target));

            target.HandleEnable();
            int count = 0;
            foreach (IGazeTargetProvider p in GazeTargetProviders.All)
                if (ReferenceEquals(p, target)) count++;
            Assert.That(count, Is.EqualTo(1), "A second HandleEnable must not duplicate the registry entry.");
        }

        [Test]
        public void HandleDisable_Unregisters_DoubleDisableIsSafe()
        {
            ConvaiGazeTarget target = NewTarget("Target", Vector3.zero);
            target.HandleEnable();

            target.HandleDisable();
            Assert.That(GazeTargetProviders.All, Has.No.Member(target));

            Assert.DoesNotThrow(() => target.HandleDisable());
        }

        [Test]
        public void SceneProviders_OfferEnabledTarget_AndKeepTheCharacterAdapterLast()
        {
            ConvaiGazeTarget target = NewTarget("Target", Vector3.zero);
            target.HandleEnable();
            GameObject observer = NewObserver(new Vector3(0f, 0f, 2f));

            var candidates = new List<GazeTargetCandidate>();
            GazeTargetProviders.CollectWorldObjects(new GazeObserver(observer.transform), candidates);

            Assert.That(candidates.Exists(c => c.Target == target.transform), Is.True);
            IReadOnlyList<IGazeTargetProvider> all = GazeTargetProviders.All;
            Assert.That(all[all.Count - 1], Is.SameAs(CharacterGazePresence.Provider),
                "World targets must come before characters so the arbiter's tie-break is unchanged.");
        }

        // ── Distance relevance ───────────────────────────────────────────────

        [Test]
        public void InsideFullRelevanceDistance_RelevanceEqualsBaseRelevance()
        {
            ConvaiGazeTarget target = NewTarget("Near", Vector3.zero);
            target.MaxDistance = 10f;
            target.FullRelevanceDistance = 3f;
            target.BaseRelevance = 0.75f;

            GameObject observer = NewObserver(new Vector3(0f, 0f, 2f));

            Assert.IsTrue(target.TryGetCandidate(observer.transform, out GazeTargetCandidate candidate));
            Assert.That(candidate.Relevance, Is.EqualTo(target.BaseRelevance).Within(0.0001f));
        }

        [Test]
        public void BetweenFullAndMaxDistance_RelevanceIsStrictlyLower()
        {
            ConvaiGazeTarget target = NewTarget("Mid", Vector3.zero);
            target.MaxDistance = 10f;
            target.FullRelevanceDistance = 3f;
            target.BaseRelevance = 0.75f;

            GameObject observer = NewObserver(new Vector3(0f, 0f, 6f));

            Assert.IsTrue(target.TryGetCandidate(observer.transform, out GazeTargetCandidate candidate));
            Assert.That(candidate.Relevance, Is.LessThan(target.BaseRelevance),
                "Between the full-relevance and max distance, relevance must falloff below the base.");
        }

        [Test]
        public void BeyondMaxDistance_EmitsNoCandidate()
        {
            ConvaiGazeTarget target = NewTarget("Far", Vector3.zero);
            target.MaxDistance = 10f;
            target.FullRelevanceDistance = 3f;

            GameObject observer = NewObserver(new Vector3(0f, 0f, 20f));

            Assert.IsFalse(target.TryGetCandidate(observer.transform, out _),
                "A target beyond maxDistance is not a gaze candidate.");
        }

        // ── Aim offset ───────────────────────────────────────────────────────

        [Test]
        public void AimOffset_ShiftsWorldPointFromTransform()
        {
            ConvaiGazeTarget target = NewTarget("Painting", new Vector3(1f, 0f, 5f));
            target.AimOffset = new Vector3(0f, 1.5f, 0f);

            GameObject observer = NewObserver(Vector3.zero);

            Assert.IsTrue(target.TryGetCandidate(observer.transform, out GazeTargetCandidate candidate));
            Assert.That(candidate.WorldPoint, Is.EqualTo(target.transform.position + new Vector3(0f, 1.5f, 0f)));
        }

        // ── Candidate identity ───────────────────────────────────────────────

        [Test]
        public void Candidate_CarriesKindPriorityAndName()
        {
            ConvaiGazeTarget target = NewTarget("StatueOfInterest", Vector3.zero);
            target.Priority = 12;

            GameObject observer = NewObserver(new Vector3(0f, 0f, 1f));

            Assert.IsTrue(target.TryGetCandidate(observer.transform, out GazeTargetCandidate candidate));
            Assert.That(candidate.Kind, Is.EqualTo(GazeTargetKind.WorldObject));
            Assert.That(candidate.Priority, Is.EqualTo(12));
            Assert.That(candidate.DebugName, Is.EqualTo("StatueOfInterest"));
        }

        // ── World Object metadata ────────────────────────────────────────────

        [Test]
        public void OnAWorldObject_TakesItsNameAndGazeSetting_AndAimOffsetStillWins()
        {
            ConvaiGazeTarget target = NewTarget("lamp_mesh_01", new Vector3(0f, 0f, 2f));
            var metadata = target.gameObject.AddComponent<ConvaiWorldObject>();
            metadata.ObjectName = "Reading lamp";
            target.AimOffset = Vector3.up;
            target.HandleEnable();

            GameObject observer = NewObserver(Vector3.zero);

            Assert.IsTrue(target.TryGetCandidate(observer.transform, out GazeTargetCandidate candidate));
            Assert.That(candidate.DebugName, Is.EqualTo("Reading lamp"));
            Assert.That(candidate.WorldPoint, Is.EqualTo(target.transform.position + Vector3.up));

            metadata.GazeEnabled = false;
            Assert.IsFalse(target.TryGetCandidate(observer.transform, out _),
                "A World Object with gaze turned off is not a candidate.");
        }

        // ── Helpers ──────────────────────────────────────────────────────────

        private ConvaiGazeTarget NewTarget(string name, Vector3 position)
        {
            var go = new GameObject(name);
            go.transform.position = position;
            _spawned.Add(go);
            return go.AddComponent<ConvaiGazeTarget>();
        }

        private GameObject NewObserver(Vector3 position)
        {
            var go = new GameObject("Observer");
            go.transform.position = position;
            _spawned.Add(go);
            return go;
        }
    }
}
