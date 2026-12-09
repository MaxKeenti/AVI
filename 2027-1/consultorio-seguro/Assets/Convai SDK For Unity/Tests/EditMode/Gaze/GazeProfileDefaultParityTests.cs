using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.Gaze.Editor;
using Convai.Modules.Gaze.Data;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Gaze
{
    /// <summary>
    ///     <see cref="GazeDemeanorPresets.Defaults" /> exists so "Reset to SDK defaults" puts a
    ///     profile back the way it was in one click. That only holds while the preset and the
    ///     profile's own field initializers agree — and nothing but a test keeps two hand-authored
    ///     tables in step. This is that test.
    /// </summary>
    public sealed class GazeProfileDefaultParityTests
    {
        private ConvaiGazeProfile _profile;

        [SetUp]
        public void SetUp() => _profile = ConvaiGazeProfile.CreateDefault();

        [TearDown]
        public void TearDown()
        {
            if (_profile != null) Object.DestroyImmediate(_profile);
        }

        [Test]
        public void DefaultsPreset_StateTable_MatchesTheProfileDefaults()
        {
            GazeDemeanorPresets.Preset preset = GazeDemeanorPresets.Defaults;

            Assert.That(preset.States.Length, Is.EqualTo(_profile.StatePolicies.Count),
                "The preset must cover exactly the states the profile ships.");

            for (int i = 0; i < preset.States.Length; i++)
            {
                GazeDemeanorPresets.StateRow row = preset.States[i];
                GazeStatePolicy shipped = FindPolicy(row.State);

                Assert.AreEqual(shipped.Engagement, row.Engagement, 0.0001f, $"{row.State}.Engagement");
                Assert.AreEqual(shipped.AllowPlayerTarget, row.AllowPlayerTarget, $"{row.State}.AllowPlayerTarget");
                Assert.AreEqual(shipped.HeadContribution, row.HeadContribution, 0.0001f, $"{row.State}.HeadContribution");
                Assert.AreEqual(shipped.AllowBodyTurn, row.AllowBodyTurn, $"{row.State}.AllowBodyTurn");
                Assert.AreEqual(shipped.AversionMode, row.AversionMode, $"{row.State}.AversionMode");
                Assert.AreEqual(shipped.AversionStrength, row.AversionStrength, 0.0001f, $"{row.State}.AversionStrength");
                Assert.AreEqual(shipped.FixationLiveliness, row.FixationLiveliness, 0.0001f, $"{row.State}.FixationLiveliness");
            }
        }

        [Test]
        public void DefaultsPreset_FeelFields_MatchTheProfileDefaults()
        {
            GazeDemeanorPresets.Preset preset = GazeDemeanorPresets.Defaults;

            Assert.AreEqual(_profile.AmbientYawRangeDegrees, preset.AmbientYawRangeDegrees, 0.0001f);
            Assert.AreEqual(_profile.AmbientIntervalMin, preset.AmbientIntervalMin, 0.0001f);
            Assert.AreEqual(_profile.AmbientIntervalMax, preset.AmbientIntervalMax, 0.0001f);
            Assert.AreEqual(_profile.AmbientHeadFollow, preset.AmbientHeadFollow, 0.0001f);
            Assert.AreEqual(_profile.AmbientRecenterBias, preset.AmbientRecenterBias, 0.0001f);
            Assert.AreEqual(_profile.EnableCuriosityGlances, preset.EnableCuriosityGlances);
            Assert.AreEqual(_profile.CuriosityGlanceIntervalMin, preset.CuriosityGlanceIntervalMin, 0.0001f);
            Assert.AreEqual(_profile.CuriosityGlanceIntervalMax, preset.CuriosityGlanceIntervalMax, 0.0001f);
            Assert.AreEqual(_profile.MicroSaccadeIntervalMean, preset.MicroSaccadeIntervalMean, 0.0001f);
            Assert.AreEqual(_profile.FaceScanIntervalMean, preset.FaceScanIntervalMean, 0.0001f);
            Assert.AreEqual(_profile.FaceScanRadiusDegrees, preset.FaceScanRadiusDegrees, 0.0001f);
            Assert.AreEqual(_profile.BlinkIntervalMean, preset.BlinkIntervalMean, 0.0001f);
            Assert.AreEqual(_profile.HeadEntryDegrees, preset.HeadEntryDegrees, 0.0001f);
            Assert.AreEqual(_profile.EnableListeningNods, preset.EnableListeningNods);
            Assert.AreEqual(_profile.NodPitchDegrees, preset.NodPitchDegrees, 0.0001f);
            Assert.AreEqual(_profile.ListeningNodIntervalMin, preset.ListeningNodIntervalMin, 0.0001f);
            Assert.AreEqual(_profile.ListeningNodIntervalMax, preset.ListeningNodIntervalMax, 0.0001f);
            Assert.AreEqual(_profile.AcknowledgeNodProbability, preset.AcknowledgeNodProbability, 0.0001f);
            Assert.AreEqual(_profile.PlanningBreakProbability, preset.PlanningBreakProbability, 0.0001f);
        }

        /// <summary>
        ///     A state row's aversion mode and its strength must agree: neither may be authored in
        ///     a way that makes the other do nothing.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         <c>AversionDirector.Tick</c> returns early when the mode is
        ///         <see cref="GazeAversionMode.None" /> or the strength rounds to zero, so the two
        ///         fields silently void each other. Six rows across four presets shipped with a
        ///         graded strength — 0.03, 0.05, 0.08, 0.1 — behind a mode of None, and the runtime
        ///         discarded every one of them.
        ///     </para>
        ///     <para>
        ///         They read as a missed mode rather than a leftover number: each of those four
        ///         presets also writes <c>None</c> with exactly <c>0</c> elsewhere, so the author
        ///         plainly knew how to say "no aversion here". The visible cost was a preset whose
        ///         own description promised "minimal aversion" holding unbroken eye contact through
        ///         six of its eight states.
        ///     </para>
        /// </remarks>
        [Test]
        public void NoPresetRow_AuthorsAnAversionThatCannotRun()
        {
            var contradictions = new System.Collections.Generic.List<string>();

            var presets = new System.Collections.Generic.List<GazeDemeanorPresets.Preset>(GazeDemeanorPresets.Presets)
            {
                GazeDemeanorPresets.Defaults
            };

            foreach (GazeDemeanorPresets.Preset preset in presets)
            {
                foreach (GazeDemeanorPresets.StateRow row in preset.States)
                {
                    bool modeOff = row.AversionMode == GazeAversionMode.None;
                    bool strengthOff = row.AversionStrength <= 0.001f;

                    if (modeOff && !strengthOff)
                        contradictions.Add(
                            $"{preset.Name}/{row.State} sets a strength of {row.AversionStrength:0.###} " +
                            "behind a mode of None, so the runtime discards it. Give the row the mode " +
                            "its strength implies, or set the strength to 0.");

                    if (!modeOff && strengthOff)
                        contradictions.Add(
                            $"{preset.Name}/{row.State} selects {row.AversionMode} at zero strength, " +
                            "so the mode never runs. Give the row a strength, or set the mode to None.");
                }
            }

            Assert.That(contradictions, Is.Empty,
                "An aversion mode and its strength void each other when they disagree, and nothing " +
                "in the Inspector says so:\n" + string.Join("\n", contradictions));
        }

        /// <summary>
        ///     The same agreement, on the profile assets Convai ships rather than on the preset
        ///     table they were made from.
        /// </summary>
        /// <remarks>
        ///     A shipped profile is a hand-editable asset, so it can drift away from the table it
        ///     started as without anyone touching the table. Both are checked because a customer
        ///     opening Convai's own character is the one place this has to be right.
        /// </remarks>
        [Test]
        public void NoShippedProfileRow_AuthorsAnAversionThatCannotRun()
        {
            string[] paths =
            {
                Convai.Editor.ConvaiSdkLocation.AssetRoot + "Defaults/Embodiment/Modules/Gaze/ConvaiDefault_GazeProfile.asset",
                Convai.Editor.ConvaiSdkLocation.AssetRoot + "SamplesShared/Profiles/Character/Convai_Sofia_Gaze.asset"
            };

            var contradictions = new System.Collections.Generic.List<string>();

            foreach (string path in paths)
            {
                var profile = UnityEditor.AssetDatabase.LoadAssetAtPath<ConvaiGazeProfile>(path);
                Assert.That(profile, Is.Not.Null, $"Shipped gaze profile missing: {path}");

                foreach (GazeStatePolicy policy in profile.StatePolicies)
                {
                    bool modeOff = policy.AversionMode == GazeAversionMode.None;
                    bool strengthOff = policy.AversionStrength <= 0.001f;

                    if (modeOff && !strengthOff)
                        contradictions.Add(
                            $"{profile.name}/{policy.State}: strength {policy.AversionStrength:0.###} " +
                            "behind a mode of None — the runtime discards it.");

                    if (!modeOff && strengthOff)
                        contradictions.Add(
                            $"{profile.name}/{policy.State}: {policy.AversionMode} at zero strength — " +
                            "the mode never runs.");
                }
            }

            Assert.That(contradictions, Is.Empty, string.Join("\n", contradictions));
        }

        [Test]
        public void ShippedDefaults_KeepTheAliveCuesOn()
        {
            // Ratified 2026-07-28: both shipped off, which meant no project ever saw them.
            Assert.IsTrue(_profile.EnableCuriosityGlances,
                "An idle character glancing at the player is the cheapest 'it's alive' cue the module has.");
            Assert.IsTrue(_profile.EnableEmotionModulation,
                "Costs nothing without the Emotion module (neutral reading gives unit scales) and is " +
                "the only thing that makes an angry character's gaze read as angry.");

            // Deliberately still off: a real raycast cost and a real behavior change.
            Assert.IsFalse(_profile.PlayerLineOfSight,
                "Occlusion gating stays opt-in — it costs a raycast and changes tracking behavior.");
        }

        private GazeStatePolicy FindPolicy(DialogueState state)
        {
            foreach (GazeStatePolicy policy in _profile.StatePolicies)
                if (policy.State == state) return policy;

            Assert.Fail($"The shipped profile has no policy row for {state}.");
            return default;
        }
    }
}
