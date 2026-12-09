using System.Reflection;
using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.BodyLanguage.Core.Policy;
using Convai.Modules.BodyLanguage.Data;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.BodyLanguage
{
    /// <summary>
    ///     Tests for <see cref="EmotionBodyModulator" />: score-weighted blend math, neutral ⇒
    ///     identity, and the fallback path that derives a modifier from a label's taxonomy
    ///     valence/arousal when the profile's table doesn't author it.
    /// </summary>
    public sealed class EmotionBodyModulatorTests
    {
        private static void SetPrivateField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field, $"Missing field {fieldName}.");
            field.SetValue(target, value);
        }

        private static ConvaiBodyLanguageProfile ProfileWithModulationEnabled(bool valenceArousalFallback = true)
        {
            ConvaiBodyLanguageProfile profile = ConvaiBodyLanguageProfile.CreateDefault();
            SetPrivateField(profile, "enableEmotionModulation", true);
            SetPrivateField(profile, "valenceArousalFallback", valenceArousalFallback);
            return profile;
        }

        /// <summary>
        ///     Sets the gate explicitly rather than inheriting it from the shipped default. A test
        ///     of the disabled path must state that it disabled the thing — otherwise it silently
        ///     becomes a test of the enabled path the day the default changes, which is exactly
        ///     what happened when modulation was turned on by default.
        /// </summary>
        private static ConvaiBodyLanguageProfile ProfileWithModulationDisabled()
        {
            ConvaiBodyLanguageProfile profile = ConvaiBodyLanguageProfile.CreateDefault();
            SetPrivateField(profile, "enableEmotionModulation", false);
            return profile;
        }

        [Test]
        public void ModulationDisabled_ProducesIdentity()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationDisabled();
            try
            {
                var modulator = new EmotionBodyModulator();
                EmotionStateFrame joy = EmotionFrames.Scored(("joy", 1f));

                modulator.Tick(profile, in joy);

                Assert.That(modulator.OpennessBias, Is.EqualTo(0f));
                Assert.That(modulator.GestureIntensityScale, Is.EqualTo(1f));
                Assert.That(modulator.BreathRateScale, Is.EqualTo(1f));
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void NeutralReading_ProducesIdentity()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationEnabled();
            try
            {
                var modulator = new EmotionBodyModulator();
                EmotionStateFrame neutral = EmotionStateFrame.Neutral;

                modulator.Tick(profile, in neutral);

                Assert.That(modulator.OpennessBias, Is.EqualTo(0f).Within(1e-4f));
                Assert.That(modulator.LeanBias, Is.EqualTo(0f).Within(1e-4f));
                Assert.That(modulator.GestureIntensityScale, Is.EqualTo(1f).Within(1e-4f));
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void TwoLabelsFiftyFifty_ProducesAveragedBias()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationEnabled();
            try
            {
                var modulator = new EmotionBodyModulator();
                EmotionStateFrame mixed = EmotionFrames.Scored(("joy", 0.5f), ("sadness", 0.5f));

                modulator.Tick(profile, in mixed);

                // Joy opens (+0.4), sadness closes (-0.5): a 50/50 blend must land near the
                // score-weighted average, not snap to either row.
                profile.TryGetEmotionModifier("joy", out BodyLanguageEmotionModifier joyMod);
                profile.TryGetEmotionModifier("sadness", out BodyLanguageEmotionModifier sadMod);
                float expectedOpenness = (joyMod.OpennessBias * 0.5f + sadMod.OpennessBias * 0.5f) / 1f;

                Assert.That(modulator.OpennessBias, Is.EqualTo(expectedOpenness).Within(0.02f),
                    "A 50/50 blend must average the two rows' openness bias.");
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void WeakLoneEmotion_ProducesProportionallyWeakBias()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationEnabled();
            try
            {
                var modulator = new EmotionBodyModulator();
                profile.TryGetEmotionModifier("joy", out BodyLanguageEmotionModifier joyMod);

                // A lone joy at 0.2 confidence must move the body ~20% of joy's full openness
                // bias, not the full bias (an earlier path normalized the score
                // away and produced full magnitude for any lone emotion).
                EmotionStateFrame weakJoy = EmotionFrames.Scored(("joy", 0.2f));
                modulator.Tick(profile, in weakJoy);

                Assert.That(modulator.OpennessBias, Is.EqualTo(joyMod.OpennessBias * 0.2f).Within(0.01f),
                    "A weak lone emotion must produce a proportionally weak posture bias.");

                // A saturated joy still produces the full bias.
                EmotionStateFrame fullJoy = EmotionFrames.Scored(("joy", 1f));
                modulator.Tick(profile, in fullJoy);

                Assert.That(modulator.OpennessBias, Is.EqualTo(joyMod.OpennessBias).Within(0.01f),
                    "A saturated emotion must still produce the full posture bias.");
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void WeakLoneEmotion_ScalesTheGestureAndBreathMultipliersTowardIdentity()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationEnabled();
            try
            {
                var modulator = new EmotionBodyModulator();
                profile.TryGetEmotionModifier("joy", out BodyLanguageEmotionModifier joyMod);

                EmotionStateFrame weakJoy = EmotionFrames.Scored(("joy", 0.2f));
                modulator.Tick(profile, in weakJoy);

                // Scales lerp from identity (1) toward the authored value by the confidence, so a
                // 0.2 joy sits 20% of the way from 1 to joy's multiplier.
                float expectedGesture = 1f + (joyMod.GestureIntensityScale - 1f) * 0.2f;
                Assert.That(modulator.GestureIntensityScale, Is.EqualTo(expectedGesture).Within(0.01f),
                    "A weak emotion must scale gesture intensity only slightly away from 1.");
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void TablePath_AgreesWithNoTablePath_ForASingleLabelAtTheSameScore()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationEnabled();
            try
            {
                profile.TryGetEmotionModifier("joy", out BodyLanguageEmotionModifier joyMod);

                // Table path: full score table with one active label.
                var tableModulator = new EmotionBodyModulator();
                EmotionStateFrame tableReading = EmotionFrames.Scored(("joy", 0.6f));
                tableModulator.Tick(profile, in tableReading);

                // No-table path: dominant label + score with an empty score table (e.g. a basic
                // emotion controller that publishes no full table) — this hits the Count == 0
                // branch, which already lerped by DominantScore. Both paths must now agree.
                var noTableModulator = new EmotionBodyModulator();
                EmotionStateFrame noTableReading = EmotionFrames.Dominant("joy", 0.6f);
                noTableModulator.Tick(profile, in noTableReading);

                Assert.That(tableModulator.OpennessBias, Is.EqualTo(noTableModulator.OpennessBias).Within(1e-4f),
                    "The table blend and the no-table dominant-label path must agree for one label at the same score.");
                Assert.That(tableModulator.OpennessBias, Is.EqualTo(joyMod.OpennessBias * 0.6f).Within(0.01f),
                    "A single label at score 0.6 must produce 60% of its authored openness bias.");
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void UnknownLabel_FallsBackToValenceArousalDerivation_WhenEnabled()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationEnabled(valenceArousalFallback: true);
            try
            {
                var modulator = new EmotionBodyModulator();
                // "trust" is in the SDK's shipped taxonomy but not in the profile's hand-tuned
                // big-six table — it must derive from its taxonomy valence/arousal instead.
                EmotionStateFrame trust = EmotionFrames.Scored(("trust", 1f));

                modulator.Tick(profile, in trust);

                Assert.That(modulator.OpennessBias, Is.Not.EqualTo(0f),
                    "Trust (positive valence) must derive a non-zero openness bias via the fallback.");
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void UnknownLabel_ProducesIdentity_WhenFallbackDisabled()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationEnabled(valenceArousalFallback: false);
            try
            {
                var modulator = new EmotionBodyModulator();
                EmotionStateFrame trust = EmotionFrames.Scored(("trust", 1f));

                modulator.Tick(profile, in trust);

                Assert.That(modulator.OpennessBias, Is.EqualTo(0f).Within(1e-4f),
                    "With the fallback disabled, an unauthored label must contribute identity.");
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void CustomLabel_TaxonomyDimensionsDrivePostureAndArousal()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationEnabled(valenceArousalFallback: true);
            try
            {
                var modulator = new EmotionBodyModulator();
                EmotionStateFrame elated = EmotionFrames.Scored(
                    new[] { new EmotionDimensions(0.8f, 0.6f, 0f, 0f) }, ("elated", 1f));

                modulator.Tick(profile, in elated);

                Assert.That(modulator.OpennessBias, Is.GreaterThan(0f),
                    "A custom label with positive valence must open the posture.");
                Assert.That(modulator.Arousal01, Is.EqualTo(0.8f).Within(1e-4f),
                    "A custom label's arousal (+0.6) must rescale to 0.8.");
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void UnlistedLabelWithNeutralDimensions_ProducesIdentity()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationEnabled(valenceArousalFallback: true);
            try
            {
                var modulator = new EmotionBodyModulator();
                EmotionStateFrame unlisted = EmotionFrames.Scored(("some-unmapped-label", 1f));

                modulator.Tick(profile, in unlisted);

                Assert.That(modulator.OpennessBias, Is.EqualTo(0f).Within(1e-4f));
                Assert.That(modulator.GestureIntensityScale, Is.EqualTo(1f).Within(1e-4f));
                Assert.That(modulator.Arousal01, Is.EqualTo(0.5f).Within(1e-4f));
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void NewReading_ReblendsDespiteIdentityCache()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationEnabled();
            try
            {
                var modulator = new EmotionBodyModulator();
                EmotionStateFrame joy = EmotionFrames.Scored(("joy", 1f));
                modulator.Tick(profile, in joy);
                float joyOpenness = modulator.OpennessBias;

                // Same frame again — the identity cache keeps the outputs stable.
                modulator.Tick(profile, in joy);
                Assert.That(modulator.OpennessBias, Is.EqualTo(joyOpenness));

                // A genuinely new frame (different version/content) must re-blend, not serve
                // the cached joy outputs.
                EmotionStateFrame sadness = EmotionFrames.Scored(("sadness", 1f));
                modulator.Tick(profile, in sadness);
                Assert.That(modulator.OpennessBias, Is.Not.EqualTo(joyOpenness).Within(1e-4f),
                    "A changed frame must invalidate the identity cache and re-blend.");

                // And after a neutral gap the same emotion must blend again from scratch.
                EmotionStateFrame neutral = EmotionStateFrame.Neutral;
                modulator.Tick(profile, in neutral);
                modulator.Tick(profile, in joy);
                Assert.That(modulator.OpennessBias, Is.EqualTo(joyOpenness).Within(1e-4f),
                    "Re-entering the same emotion after neutral must restore its blend.");
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        // ──  Feature C: Arousal01 physiological coherence ────────

        [Test]
        public void NeutralReading_Arousal01IsNeutralOneHalf()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationEnabled();
            try
            {
                var modulator = new EmotionBodyModulator();
                EmotionStateFrame neutral = EmotionStateFrame.Neutral;

                modulator.Tick(profile, in neutral);

                Assert.That(modulator.Arousal01, Is.EqualTo(0.5f).Within(1e-4f),
                    "Signed 0 (neutral) arousal must rescale to 0.5.");
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void ModulationDisabled_Arousal01IsNeutralOneHalf()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationDisabled();
            try
            {
                var modulator = new EmotionBodyModulator();
                EmotionStateFrame joy = EmotionFrames.Scored(("joy", 1f));

                modulator.Tick(profile, in joy);

                Assert.That(modulator.Arousal01, Is.EqualTo(0.5f).Within(1e-4f),
                    "With emotion modulation disabled, arousal must degrade to neutral (0.5), same as every other output.");
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void HighArousalEmotion_ProducesArousal01AboveOneHalf()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationEnabled();
            try
            {
                var modulator = new EmotionBodyModulator();
                // Joy carries high arousal (+0.55) in its taxonomy dimensions, and is also an
                // AUTHORED big-six row — Arousal01 must still read the dimensions regardless of
                // the authored posture-bias row existing.
                EmotionStateFrame joy = EmotionFrames.Scored(("joy", 1f));

                modulator.Tick(profile, in joy);

                Assert.That(modulator.Arousal01, Is.GreaterThan(0.5f),
                    "A high-arousal emotion (joy, +0.55) must produce Arousal01 above neutral.");
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void LowArousalEmotion_ProducesArousal01BelowOneHalf()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationEnabled();
            try
            {
                var modulator = new EmotionBodyModulator();
                // Trust is calm/low-arousal (-0.2) in its taxonomy dimensions.
                EmotionStateFrame trust = EmotionFrames.Scored(("trust", 1f));

                modulator.Tick(profile, in trust);

                Assert.That(modulator.Arousal01, Is.LessThan(0.5f),
                    "A low-arousal emotion (trust, -0.2) must produce Arousal01 below neutral.");
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void WeakLoneHighArousalEmotion_ProducesProportionallySmallArousalDeviation()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationEnabled();
            try
            {
                var modulator = new EmotionBodyModulator();
                EmotionStateFrame weakJoy = EmotionFrames.Scored(("joy", 0.2f));
                EmotionStateFrame fullJoy = EmotionFrames.Scored(("joy", 1f));

                modulator.Tick(profile, in weakJoy);
                float weakDeviation = modulator.Arousal01 - 0.5f;

                modulator.Tick(profile, in fullJoy);
                float fullDeviation = modulator.Arousal01 - 0.5f;

                Assert.That(weakDeviation, Is.GreaterThan(0f).And.LessThan(fullDeviation),
                    "A weaker score must produce a proportionally smaller arousal deviation from neutral, exactly like the posture biases.");
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void Reset_RestoresArousal01ToNeutral()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationEnabled();
            try
            {
                var modulator = new EmotionBodyModulator();
                EmotionStateFrame joy = EmotionFrames.Scored(("joy", 1f));
                modulator.Tick(profile, in joy);
                Assert.That(modulator.Arousal01, Is.Not.EqualTo(0.5f));

                modulator.Reset();

                Assert.That(modulator.Arousal01, Is.EqualTo(0.5f));
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void Reset_RestoresIdentity()
        {
            ConvaiBodyLanguageProfile profile = ProfileWithModulationEnabled();
            try
            {
                var modulator = new EmotionBodyModulator();
                EmotionStateFrame joy = EmotionFrames.Scored(("joy", 1f));
                modulator.Tick(profile, in joy);
                Assert.That(modulator.OpennessBias, Is.Not.EqualTo(0f));

                modulator.Reset();

                Assert.That(modulator.OpennessBias, Is.EqualTo(0f));
                Assert.That(modulator.GestureIntensityScale, Is.EqualTo(1f));
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }
    }
}
