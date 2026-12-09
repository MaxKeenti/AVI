using System.Reflection;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.Gaze.Editor;
using Convai.Modules.Gaze.Data;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Gaze
{
    /// <summary>
    ///     Gaze demeanor presets: applying any preset (or the SDK defaults) fills a valid, complete
    ///     state table, the presets differ in the expected ways, and applying is undoable.
    /// </summary>
    public sealed class GazeDemeanorPresetTests
    {
        private static ConvaiGazeProfile NewProfile() => ScriptableObject.CreateInstance<ConvaiGazeProfile>();

        /// <summary>The four presets plus the SDK defaults: everything the inspector can apply.</summary>
        private static GazeDemeanorPresets.Preset[] Applicable()
        {
            var all = new GazeDemeanorPresets.Preset[GazeDemeanorPresets.Presets.Length + 1];
            all[0] = GazeDemeanorPresets.Defaults;
            GazeDemeanorPresets.Presets.CopyTo(all, 1);
            return all;
        }

        private static void Apply(ConvaiGazeProfile profile, GazeDemeanorPresets.Preset preset)
        {
            var serialized = new SerializedObject(profile);
            serialized.Update();
            GazeDemeanorPresets.Apply(serialized, preset);
            serialized.ApplyModifiedProperties();
        }

        [Test]
        public void EveryPreset_AppliesAValidCompleteStateTable()
        {
            foreach (GazeDemeanorPresets.Preset preset in Applicable())
            {
                ConvaiGazeProfile profile = NewProfile();
                try
                {
                    Apply(profile, preset);

                    // OnValidate must accept the authored values unchanged (in range by construction).
                    float speakingBefore = profile.GetStatePolicy(DialogueState.Speaking).Engagement;
                    InvokeOnValidate(profile);
                    Assert.That(profile.GetStatePolicy(DialogueState.Speaking).Engagement,
                        Is.EqualTo(speakingBefore).Within(1e-4f),
                        $"{preset.Name}: OnValidate must not have to clamp authored values.");

                    Assert.That(profile.StatePolicies.Count, Is.EqualTo(8),
                        $"{preset.Name}: every dialogue state must be authored.");
                    foreach (DialogueState state in System.Enum.GetValues(typeof(DialogueState)))
                    {
                        GazeStatePolicy policy = profile.GetStatePolicy(state);
                        Assert.That(policy.State, Is.EqualTo(state),
                            $"{preset.Name}: {state} must resolve to its own entry.");
                        Assert.That(policy.Engagement, Is.InRange(0f, 1f));
                        Assert.That(policy.HeadContribution, Is.InRange(0f, 1f));
                    }
                }
                finally
                {
                    Object.DestroyImmediate(profile);
                }
            }
        }

        [Test]
        public void Presets_DifferInSignatureWays()
        {
            ConvaiGazeProfile warm = NewProfile();
            ConvaiGazeProfile energetic = NewProfile();
            ConvaiGazeProfile reserved = NewProfile();
            try
            {
                Apply(warm, Find(CharacterDemeanor.Warm));
                Apply(energetic, Find(CharacterDemeanor.Energetic));
                Apply(reserved, Find(CharacterDemeanor.Reserved));

                Assert.That(
                    warm.GetStatePolicy(DialogueState.Speaking).Engagement,
                    Is.LessThan(energetic.GetStatePolicy(DialogueState.Speaking).Engagement),
                    "Warm must commit less than Energetic while speaking.");

                Assert.That(
                    warm.GetStatePolicy(DialogueState.Listening).AversionStrength,
                    Is.GreaterThan(energetic.GetStatePolicy(DialogueState.Listening).AversionStrength),
                    "Warm must break contact more than Energetic while listening.");

                Assert.That(
                    reserved.GetStatePolicy(DialogueState.Listening).HeadContribution,
                    Is.LessThan(energetic.GetStatePolicy(DialogueState.Listening).HeadContribution),
                    "Reserved keeps a steadier head (less head recruitment) than Energetic.");
            }
            finally
            {
                Object.DestroyImmediate(warm);
                Object.DestroyImmediate(energetic);
                Object.DestroyImmediate(reserved);
            }
        }

        [Test]
        public void PresetOrderAndPlanningPropensity_AreGolden()
        {
            // The SDK defaults lead: they sit behind the reset action rather than a pill, and their
            // parity with ConvaiGazeProfile is pinned separately by GazeProfileDefaultParityTests.
            string[] names = { "SDK defaults", "Composed", "Warm", "Energetic", "Reserved" };
            float[] probabilities = { 0.7f, 0.45f, 0.65f, 0.35f, 0.2f };
            GazeDemeanorPresets.Preset[] applicable = Applicable();
            Assert.That(applicable.Length, Is.EqualTo(names.Length));

            for (int i = 0; i < names.Length; i++)
            {
                GazeDemeanorPresets.Preset preset = applicable[i];
                Assert.That(preset.Name, Is.EqualTo(names[i]), $"index {i}");
                Assert.That(preset.PlanningBreakProbability,
                    Is.EqualTo(probabilities[i]).Within(0.0001f), preset.Name);

                ConvaiGazeProfile profile = NewProfile();
                try
                {
                    Apply(profile, preset);
                    Assert.That(profile.PlanningBreakProbability,
                        Is.EqualTo(probabilities[i]).Within(0.0001f), preset.Name);
                }
                finally
                {
                    Object.DestroyImmediate(profile);
                }
            }

            Assert.That(Find(CharacterDemeanor.Reserved).PlanningBreakProbability,
                Is.LessThan(Find(CharacterDemeanor.Energetic).PlanningBreakProbability));
            Assert.That(Find(CharacterDemeanor.Energetic).PlanningBreakProbability,
                Is.LessThan(Find(CharacterDemeanor.Composed).PlanningBreakProbability));
            Assert.That(Find(CharacterDemeanor.Composed).PlanningBreakProbability,
                Is.LessThan(Find(CharacterDemeanor.Warm).PlanningBreakProbability));
        }


        /// <summary>
        ///     Every preset must apply the whole personality, not part of it.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         A preset that leaves a personality-bearing field alone keeps whatever the
        ///         previous one wrote there, so switching between two produced neither: the second
        ///         with the first's micro-saccades, face scan and nodding. Applying any preset to a
        ///         profile already carrying another must therefore leave nothing of the first behind.
        ///     </para>
        /// </remarks>
        [Test]
        public void ApplyingAPreset_LeavesNothingOfThePreviousOne()
        {
            foreach (GazeDemeanorPresets.Preset first in Applicable())
            {
                foreach (GazeDemeanorPresets.Preset second in Applicable())
                {
                    ConvaiGazeProfile viaFirst = NewProfile();
                    ConvaiGazeProfile direct = NewProfile();
                    try
                    {
                        Apply(viaFirst, first);
                        Apply(viaFirst, second);
                        Apply(direct, second);

                        string context = $"{first.Name} -> {second.Name}";
                        Assert.That(viaFirst.MicroSaccadeIntervalMean,
                            Is.EqualTo(direct.MicroSaccadeIntervalMean).Within(1e-4f), context);
                        Assert.That(viaFirst.FaceScanIntervalMean,
                            Is.EqualTo(direct.FaceScanIntervalMean).Within(1e-4f), context);
                        Assert.That(viaFirst.BlinkIntervalMean,
                            Is.EqualTo(direct.BlinkIntervalMean).Within(1e-4f), context);
                        Assert.That(viaFirst.HeadEntryDegrees,
                            Is.EqualTo(direct.HeadEntryDegrees).Within(1e-4f), context);
                        Assert.That(viaFirst.EnableListeningNods,
                            Is.EqualTo(direct.EnableListeningNods), context);
                        Assert.That(viaFirst.AcknowledgeNodProbability,
                            Is.EqualTo(direct.AcknowledgeNodProbability).Within(1e-4f), context);
                        Assert.That(viaFirst.CuriosityGlanceIntervalMin,
                            Is.EqualTo(direct.CuriosityGlanceIntervalMin).Within(1e-4f), context);
                    }
                    finally
                    {
                        Object.DestroyImmediate(viaFirst);
                        Object.DestroyImmediate(direct);
                    }
                }
            }
        }

        /// <summary>
        ///     No two demeanor pills may feel the same.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         A pill the user cannot tell apart from the one next to it is worse than no pill:
        ///         they pick it, see nothing change, and stop trusting the row. Measured on the three
        ///         dials the inspector actually shows — how much it holds you, how much the head
        ///         joins in, how busy the eyes are — the shipped set once had four personalities
        ///         inside 0.12 of each other. The SDK defaults are not a pill and are left out.
        ///     </para>
        ///     <para>
        ///         The dials are read the way <c>GazePersonality</c> reads them, from the applied
        ///         profile rather than from the preset record, so a value the preset fails to
        ///         write shows up here as two personalities collapsing rather than as silence.
        ///     </para>
        /// </remarks>
        [Test]
        public void NoTwoPresets_FeelTheSame()
        {
            const float minimumSeparation = 0.2f;
            var applied = new System.Collections.Generic.List<ConvaiGazeProfile>();
            try
            {
                foreach (GazeDemeanorPresets.Preset preset in GazeDemeanorPresets.Presets)
                {
                    ConvaiGazeProfile profile = NewProfile();
                    Apply(profile, preset);
                    applied.Add(profile);
                }

                for (int i = 0; i < applied.Count; i++)
                {
                    for (int j = i + 1; j < applied.Count; j++)
                    {
                        Vector3 a = Dials(applied[i]);
                        Vector3 b = Dials(applied[j]);
                        float distance = Vector3.Distance(a, b);

                        Assert.That(
                            distance,
                            Is.GreaterThanOrEqualTo(minimumSeparation),
                            $"'{GazeDemeanorPresets.Presets[i].Name}' and '{GazeDemeanorPresets.Presets[j].Name}' " +
                            $"land {distance:0.000} apart on the three personality dials " +
                            $"({a} vs {b}). A user switching between them would see almost nothing change.");
                    }
                }
            }
            finally
            {
                foreach (ConvaiGazeProfile profile in applied)
                    Object.DestroyImmediate(profile);
            }
        }

        /// <summary>The three inspector dials, read off an applied profile.</summary>
        private static Vector3 Dials(ConvaiGazeProfile profile) => new(
            GazePersonality.Read(profile, GazePersonalityDial.EyeContact),
            GazePersonality.Read(profile, GazePersonalityDial.HeadMovement),
            GazePersonality.Read(profile, GazePersonalityDial.Liveliness));

        [Test]
        public void ApplyingPreset_IsUndoable()
        {
            ConvaiGazeProfile profile = NewProfile();
            try
            {
                Apply(profile, Find(CharacterDemeanor.Energetic));
                float energeticSpeaking = profile.GetStatePolicy(DialogueState.Speaking).Engagement;

                Apply(profile, Find(CharacterDemeanor.Composed));
                float composedSpeaking = profile.GetStatePolicy(DialogueState.Speaking).Engagement;
                Assert.That(composedSpeaking, Is.Not.EqualTo(energeticSpeaking).Within(1e-4f),
                    "Sanity: the second preset must actually change the table.");

                Undo.PerformUndo();

                Assert.That(profile.GetStatePolicy(DialogueState.Speaking).Engagement,
                    Is.EqualTo(energeticSpeaking).Within(1e-4f),
                    "Undo must restore the previously applied preset's table.");
            }
            finally
            {
                Object.DestroyImmediate(profile);
            }
        }

        private static GazeDemeanorPresets.Preset Find(CharacterDemeanor demeanor)
        {
            foreach (GazeDemeanorPresets.Preset preset in GazeDemeanorPresets.Presets)
                if (preset.Demeanor == demeanor)
                    return preset;
            Assert.Fail($"Preset '{demeanor}' not found.");
            return null;
        }

        private static void InvokeOnValidate(ConvaiGazeProfile profile)
        {
            MethodInfo method = typeof(ConvaiGazeProfile).GetMethod(
                "OnValidate", BindingFlags.Instance | BindingFlags.NonPublic);
            method?.Invoke(profile, null);
        }
    }
}
