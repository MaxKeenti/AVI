using Convai.Editor.Inspectors;
using System.Collections.Generic;
using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Modules;
using Convai.Domain.Embodiment.Semantics;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Ownership;
using Convai.Modules.Emotion.Components;
using Convai.Modules.Emotion.Outputs;
using Convai.Modules.Emotion.Profiles;
using Convai.Modules.Emotion.Taxonomy;
using Convai.Runtime.Embodiment.Rig;
using Convai.Runtime.Components;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.Emotion.Editor
{
    /// <summary>
    ///     Which resting mood a character actually settles on, and which link of the chain decided
    ///     it.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The authored chain only — <c>SetMood()</c> is a runtime layer on top of this, and
    ///         nothing an editor can read distinguishes it from mood drift once both are moving.
    ///         A surface that wants to report the live mood reads
    ///         <see cref="ConvaiEmotionController.Current" /> and says plainly that it may
    ///         differ, rather than guessing at a cause.
    ///     </para>
    ///     <para>
    ///         The rule itself is <see cref="ConvaiEmotionController.ResolveAuthoredBaseline" />;
    ///         this adds the wording editor surfaces show, so they cannot disagree with the runtime.
    ///     </para>
    /// </remarks>
    internal readonly struct EmotionRestingMood
    {
        public EmotionRestingMood(
            EmotionRestingMoodSource source,
            string label,
            float intensity,
            string explanation,
            string suppressed,
            bool labelResolves)
        {
            Source = source;
            Label = label;
            Intensity = intensity;
            Explanation = explanation;
            Suppressed = suppressed;
            LabelResolves = labelResolves;
        }

        /// <summary>Which link won.</summary>
        public EmotionRestingMoodSource Source { get; }

        /// <summary>Canonical label the character rests at; the vocabulary's neutral when none.</summary>
        public string Label { get; }

        /// <summary>Resting strength in <c>[0, 1]</c>. Zero means the face rests at plain neutral.</summary>
        public float Intensity { get; }

        /// <summary>One line naming the winner and its value, in the labels the user sees.</summary>
        public string Explanation { get; }

        /// <summary>What the winner overrode, or empty when it overrode nothing.</summary>
        public string Suppressed { get; }

        /// <summary>
        ///     Whether this character's own override label resolves against its vocabulary. False
        ///     means a label was typed that the vocabulary does not define, so it was ignored —
        ///     the single most confusing way this control fails.
        /// </summary>
        public bool LabelResolves { get; }
    }

    /// <summary>
    ///     The read-only answer to "is this character ready, and what will the setup button do?" —
    ///     computed fresh on every inspector repaint, so it never promises something it cannot
    ///     deliver.
    /// </summary>
    /// <remarks>
    ///     Each row is a <see cref="ConvaiSetupFinding" />: <c>Ok</c> when satisfied, <c>Info</c>
    ///     when absent by legitimate choice, <c>Warning</c> with a Fix when setup can resolve it, and
    ///     <c>Error</c> when the user must act first.
    /// </remarks>
    internal readonly struct EmotionPreflight
    {
        public EmotionPreflight(
            IReadOnlyList<ConvaiSetupFinding> checks, RigConvention convention, float conventionConfidence,
            int resolvedShapeCount)
        {
            Checks = checks;
            Convention = convention;
            ConventionConfidence = conventionConfidence;
            ResolvedShapeCount = resolvedShapeCount;
        }

        public IReadOnlyList<ConvaiSetupFinding> Checks { get; }

        /// <summary>The face-rig convention detected from the character's own blendshape names.</summary>
        public RigConvention Convention { get; }

        /// <summary>How sure the detection is, in <c>[0, 1]</c>. Shown so it is never a black box.</summary>
        public float ConventionConfidence { get; }

        /// <summary>How many blendshapes the character's face actually offers.</summary>
        public int ResolvedShapeCount { get; }

        /// <summary>True when nothing is blocked and nothing remains for setup to do.</summary>
        public bool IsConfigured
        {
            get
            {
                if (Checks == null) return false;
                for (int i = 0; i < Checks.Count; i++)
                    if (Checks[i].IsIssue)
                        return false;
                return true;
            }
        }

        /// <summary>True when at least one row is blocked — setup cannot complete on its own.</summary>
        /// <remarks>
        ///     Counting <em>any</em> blocked row is only safe because every row that can block here
        ///     is structural: no Convai character to receive emotions, and no face with blendshapes
        ///     to move. The rig row blocks only as a restatement of the second — with shapes present
        ///     but a naming convention Convai does not recognise it is <c>Info</c>, because
        ///     expressions still resolve, just fewer of them.
        ///     <para>
        ///         Missing content is deliberately not among them. The personality is a
        ///         <c>Warning</c> with a Fix, never blocking, and a character without one runs on the built-in
        ///         defaults — an empty recipe list falls back to Convai's own expression library, so
        ///         the face moves. That is why this module needs no needs-content verdict: a
        ///         correctly rigged character with nothing authored is working, not unfinished. A
        ///         row that ever blocks on absent content would make this property answer the wrong
        ///         question, and the fix would be a separate state rather than a wider blocker.
        ///     </para>
        /// </remarks>
        public bool HasBlocker
        {
            get
            {
                if (Checks == null) return false;
                for (int i = 0; i < Checks.Count; i++)
                    if (Checks[i].Severity == ConvaiModuleFindingSeverity.Error) return true;
                return false;
            }
        }
    }

    /// <summary>What the setup button should do beyond assigning a profile.</summary>
    internal struct EmotionSetupOptions
    {
        /// <summary>Which character type the new profile starts from.</summary>
        public CharacterDemeanor CharacterType;

        public static EmotionSetupOptions Default => new() { CharacterType = CharacterDemeanor.Warm };
    }

    /// <summary>Outcome of a setup run, rendered identically by every caller.</summary>
    internal readonly struct EmotionSetupResult
    {
        public EmotionSetupResult(bool changed, string summary, IReadOnlyList<string> notes)
        {
            Changed = changed;
            Summary = summary;
            Notes = notes;
        }

        /// <summary>Whether anything was actually written.</summary>
        public bool Changed { get; }

        /// <summary>One-line result the surface shows immediately.</summary>
        public string Summary { get; }

        /// <summary>Everything that happened, and everything that could not be done.</summary>
        public IReadOnlyList<string> Notes { get; }
    }

    /// <summary>
    ///     Answers "is this character ready for emotions?" and, on request, makes it ready.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The user is never asked to classify their own face rig. The convention is detected
    ///         from the mesh's blendshape names and reported with its confidence, with a manual
    ///         override available — because expression recipes are rig-independent, getting this
    ///         wrong costs coverage (some channels resolve to nothing) rather than correctness.
    ///     </para>
    ///     <para>
    ///         Mirrors <c>BodyAnimationSetupService</c> deliberately: same preflight/apply shape,
    ///         same "one button, and it says what it did" contract.
    ///     </para>
    /// </remarks>
    internal static class EmotionSetupService
    {
        /// <summary>Where "Show Me" lands for every Emotion finding.</summary>
        internal const string LocateHint = "Emotion component";

        /// <summary>
        ///     Evaluates <paramref name="controller" /> without changing anything.
        /// </summary>
        internal static EmotionPreflight Inspect(ConvaiEmotionController controller)
        {
            var checks = new List<ConvaiSetupFinding>(4);
            if (controller == null)
                return new EmotionPreflight(checks, RigConvention.Unknown, 0f, 0);

            // 1. The character itself. Without a ConvaiCharacter ancestor the controller can never
            //    match an incoming emotion event, and stays neutral forever with nothing to show
            //    for it — so this is the first thing checked and it is a blocker.
            var character = controller.GetComponentInParent<ConvaiCharacter>(true);
            if (!ConvaiCharacterScopeNotice.IsPlaced(controller))
                checks.Add(ConvaiCharacterScopeNotice.Finding(controller, $"{ModuleIds.Emotion}.character", "Emotion"));
            else if (character == null)
                checks.Add(new ConvaiSetupFinding($"{ModuleIds.Emotion}.character", ConvaiModuleFindingSeverity.Error,
                    "Convai Character", "not on a Convai character — emotions are matched to a character's conversation, so this face never reacts",
                    "Add Convai Character", () =>
                    {
                        if (controller != null && controller.GetComponentInParent<ConvaiCharacter>(true) == null)
                            Undo.AddComponent<ConvaiCharacter>(controller.gameObject);
                    },
                    $"Adds a Convai Character to '{controller.gameObject.name}'.", controller, LocateHint));
            else
                checks.Add(Check(controller, "character", ConvaiModuleFindingSeverity.Ok, "Convai Character", character.name));

            // 2. The face. Expression needs blendshapes to drive; nothing else can substitute.
            List<SkinnedMeshRenderer> faceMeshes = ResolveFaceMeshes(controller);
            int shapeCount = CountBlendshapes(faceMeshes);
            checks.Add(shapeCount > 0
                ? Check(controller, "face", ConvaiModuleFindingSeverity.Ok, "Face",
                    DescribeFace(faceMeshes, shapeCount))
                : Check(controller, "face", ConvaiModuleFindingSeverity.Error, "Face",
                    "no skinned mesh with blendshapes found — emotions need a face that can deform"));

            // 3. The rig convention, detected rather than asked for.
            RigConvention convention = RigConvention.Unknown;
            float confidence = 0f;
            if (shapeCount > 0) convention = RigConventionResolver.Detect(faceMeshes, out confidence);

            checks.Add(convention != RigConvention.Unknown
                ? Check(controller, "rig", ConvaiModuleFindingSeverity.Ok, "Rig Type",
                    $"{DescribeConvention(convention)} ({Mathf.RoundToInt(confidence * 100f)}% match)")
                : Check(controller, "rig",
                    shapeCount > 0 ? ConvaiModuleFindingSeverity.Info : ConvaiModuleFindingSeverity.Error,
                    "Rig Type",
                    shapeCount > 0
                        ? "not a naming convention Convai recognizes — expressions will be limited; " +
                          "assign a Custom Rig Convention Map to map it yourself"
                        : "cannot be detected without a face"));

            // 4. The profile. This is the one thing setup can create.
            ConvaiEmotionProfile profile = ResolveAssignedProfile(controller);
            checks.Add(profile != null
                ? Check(controller, "profile", ConvaiModuleFindingSeverity.Ok, "Emotion Profile", profile.name)
                : new ConvaiSetupFinding(
                    $"{ModuleIds.Emotion}.profile", ConvaiModuleFindingSeverity.Warning, "Emotion Profile",
                    "none yet — setup will create one you can tune",
                    "Create Profile",
                    () => Apply(controller, EmotionSetupOptions.Default),
                    "Creates a Warm Emotion Profile beside the character and assigns it.",
                    controller, LocateHint));

            return new EmotionPreflight(checks, convention, confidence, shapeCount);
        }

        private static ConvaiSetupFinding Check(
            ConvaiEmotionController controller, string id, ConvaiModuleFindingSeverity severity,
            string title, string detail) =>
            new($"{ModuleIds.Emotion}.{id}", severity, title, detail,
                locate: controller, locateHint: LocateHint);

        /// <summary>
        ///     Creates and assigns a profile for <paramref name="controller" />, starting from the
        ///     requested character type. Never touches the rig, and never overwrites a profile the
        ///     character already has.
        /// </summary>
        internal static EmotionSetupResult Apply(
            ConvaiEmotionController controller, EmotionSetupOptions options)
        {
            var notes = new List<string>(3);
            if (controller == null)
                return new EmotionSetupResult(false, "No character selected.", notes);

            if (ResolveAssignedProfile(controller) != null)
                return new EmotionSetupResult(false, "This character already has an Emotion Profile assigned.", notes);

            EmotionPreflight preflight = Inspect(controller);

            ConvaiEmotionProfile profile = CreateProfileAsset(controller, options.CharacterType);
            if (profile == null)
                return new EmotionSetupResult(false,
                    "Could not create the Emotion Profile. Check that the project folder is writable.", notes);

            var serialized = new SerializedObject(controller);
            serialized.FindProperty("profile").objectReferenceValue = profile;
            serialized.ApplyModifiedProperties();
            EditorUtility.SetDirty(controller);

            notes.Add($"Created '{profile.name}' and assigned it to this character.");

            if (preflight.Convention != RigConvention.Unknown)
                notes.Add($"Detected a {DescribeConvention(preflight.Convention)} face " +
                          $"({Mathf.RoundToInt(preflight.ConventionConfidence * 100f)}% match), so the built-in " +
                          "expressions will map onto it automatically.");
            else
                notes.Add("This character's blendshape names do not match a convention Convai recognizes, so " +
                          "expressions will be limited. Assign a Custom Rig Convention Map to map them yourself.");

            EditorGUIUtility.PingObject(profile);
            return new EmotionSetupResult(true,
                $"{controller.name} is set up for emotions.", notes);
        }

        /// <summary>
        ///     Resolves which resting mood <paramref name="controller" /> settles on, and which
        ///     link of the chain decided it.
        /// </summary>
        /// <remarks>
        ///     Wraps <see cref="ConvaiEmotionController.ResolveAuthoredBaseline" />, so an override
        ///     label that the character's vocabulary does not define is <em>ignored</em> here
        ///     exactly as at runtime, and the personality's resting mood is used instead.
        /// </remarks>
        internal static EmotionRestingMood ResolveEffectiveRestingMood(ConvaiEmotionController controller)
        {
            if (controller == null)
                return new EmotionRestingMood(EmotionRestingMoodSource.None, EmotionReading.NeutralLabel,
                    0f, "No character selected.", string.Empty, true);

            ConvaiEmotionProfile profile = ResolveAssignedProfile(controller);
            ReadInitialMood(controller, out string overrideLabel, out float overrideIntensity);

            EmotionTaxonomyAsset taxonomy = null;
            bool synthesized = false;
            try
            {
                taxonomy = profile != null
                    ? profile.ResolveTaxonomyOrDefault(out synthesized)
                    : SynthesizeDefaultTaxonomy(out synthesized);

                return Resolve(profile, taxonomy, overrideLabel, overrideIntensity);
            }
            finally
            {
                // ResolveTaxonomyOrDefault builds a throwaway vocabulary when the personality
                // leaves the field empty. Editor surfaces call this on every repaint, so leaking
                // one ScriptableObject per call would fill the scene with hidden objects.
                if (synthesized && taxonomy != null) Object.DestroyImmediate(taxonomy);
            }
        }

        private static EmotionTaxonomyAsset SynthesizeDefaultTaxonomy(out bool synthesized)
        {
            synthesized = true;
            return EmotionTaxonomyAsset.CreateDefault();
        }

        private static EmotionRestingMood Resolve(
            ConvaiEmotionProfile profile,
            EmotionTaxonomyAsset taxonomy,
            string overrideLabel,
            float overrideIntensity)
        {
            EmotionRestingMoodSource source = ConvaiEmotionController.ResolveAuthoredBaseline(
                taxonomy, profile, overrideLabel, overrideIntensity, out string label, out float intensity);

            // The personality's own mood, described whether or not the override hides it.
            EmotionRestingMoodSource profileSource = ConvaiEmotionController.ResolveAuthoredBaseline(
                taxonomy, profile, null, 0f, out string profileLabel, out float profileIntensity);
            string suppressedByOverride = profileSource == EmotionRestingMoodSource.ProfileBaseline
                ? $"The profile's resting mood ({profileLabel} at {profileIntensity:0.00}) is overridden on this character."
                : string.Empty;

            switch (source)
            {
                // A label that resolves to the vocabulary's neutral entry FORCES a neutral rest
                // rather than falling through to the personality — the one case where "no mood"
                // and "use the personality's mood" are different answers.
                case EmotionRestingMoodSource.ForcedNeutralOverride:
                    return new EmotionRestingMood(source, label, intensity,
                        "This character is set to rest neutral, so it holds no resting mood at all.",
                        suppressedByOverride, true);

                case EmotionRestingMoodSource.InitialMoodOverride:
                    return new EmotionRestingMood(source, label, intensity,
                        $"This character rests at {label} at {intensity:0.00}.",
                        suppressedByOverride, true);
            }

            // Reached when the override was left empty, or when a label was typed that this
            // character's vocabulary does not define — in which case it is ignored, exactly as the
            // runtime ignores it. LabelResolves is what tells the two cases apart.
            bool labelResolves = string.IsNullOrWhiteSpace(overrideLabel);

            return source == EmotionRestingMoodSource.ProfileBaseline
                ? new EmotionRestingMood(source, label, intensity,
                    $"This character rests at the profile's mood: {label} at {intensity:0.00}.",
                    string.Empty, labelResolves)
                : new EmotionRestingMood(source, label, 0f,
                    "This character has no resting mood, so its face relaxes to plain neutral between " +
                    "what it feels.",
                    string.Empty, labelResolves);
        }

        /// <summary>Reads the per-character override pair; both fields are private by design.</summary>
        private static void ReadInitialMood(
            ConvaiEmotionController controller, out string label, out float intensity)
        {
            var serialized = new SerializedObject(controller);
            label = serialized.FindProperty("initialMoodLabel")?.stringValue ?? string.Empty;
            intensity = serialized.FindProperty("initialMoodIntensity")?.floatValue ?? 0f;
        }

        /// <summary>The personality asset assigned to this controller, or <c>null</c>.</summary>
        /// <remarks>
        ///     Reads the controller directly. This is called from several draw paths per repaint, and
        ///     building a <see cref="SerializedObject" /> to read one reference — which is what it
        ///     used to do — allocated on each of them.
        /// </remarks>
        internal static ConvaiEmotionProfile ResolveAssignedProfile(ConvaiEmotionController controller) =>
            controller != null ? controller.AssignedProfile : null;

        /// <summary>
        ///     Human-readable name for a rig convention. Never shows the enum member. Keep in step with
        ///     <c>RigConventionDisplay.DisplayName</c>, which this assembly cannot reference.
        /// </summary>
        internal static string DescribeConvention(RigConvention convention) => convention switch
        {
            RigConvention.ARKit => "Apple ARKit",
            RigConvention.ReallusionCC3 => "Reallusion Character Creator 3",
            RigConvention.ReallusionCC4Extended => "Reallusion Character Creator 4 (Extended)",
            RigConvention.MetaHuman => "Epic MetaHuman",
            RigConvention.Custom => "Custom Rig Convention Map",
            _ => "Not recognized"
        };

        /// <summary>
        ///     The face meshes the runtime drives, with blendshapes: the character's rig binding
        ///     meshes when it lists any, otherwise a scan of the character, through
        ///     <see cref="EmotionFacialMeshes.Resolve" />.
        /// </summary>
        internal static List<SkinnedMeshRenderer> ResolveFaceMeshes(Component characterPart)
        {
            var meshes = new List<SkinnedMeshRenderer>(4);
            if (characterPart == null) return meshes;

            var character = characterPart.GetComponentInParent<ConvaiCharacter>(true);
            Transform root = character != null ? character.transform : characterPart.transform;
            IReadOnlyList<SkinnedMeshRenderer> resolved = EmotionFacialMeshes.Resolve(
                root.GetComponentInChildren<StandardRigBinding>(true), characterPart);

            for (int i = 0; i < resolved.Count; i++)
            {
                SkinnedMeshRenderer renderer = resolved[i];
                if (renderer == null || renderer.sharedMesh == null) continue;
                if (renderer.sharedMesh.blendShapeCount == 0) continue;
                meshes.Add(renderer);
            }
            return meshes;
        }

        private static int CountBlendshapes(List<SkinnedMeshRenderer> meshes)
        {
            int total = 0;
            for (int i = 0; i < meshes.Count; i++) total += meshes[i].sharedMesh.blendShapeCount;
            return total;
        }

        private static string DescribeFace(List<SkinnedMeshRenderer> meshes, int shapeCount)
        {
            if (meshes.Count == 1) return $"{meshes[0].name} · {shapeCount} shapes";
            return $"{meshes.Count} meshes · {shapeCount} shapes";
        }

        /// <summary>
        ///     Creates the profile asset where every Convai-authored settings asset goes: beside the
        ///     character's own prefab when it has one, otherwise <c>Assets/Convai/Emotion</c>.
        /// </summary>
        private static ConvaiEmotionProfile CreateProfileAsset(
            ConvaiEmotionController controller, CharacterDemeanor characterType)
        {
            ConvaiEmotionProfile profile = BuildProfile(characterType);
            if (profile == null) return null;

            string directory = ConvaiProjectAssetFolder.For(controller, "Emotion");
            string path = AssetDatabase.GenerateUniqueAssetPath(
                $"{directory}/{ConvaiProjectAssetFolder.SanitizeName(controller)}_Emotion.asset");

            AssetDatabase.CreateAsset(profile, path);
            AssetDatabase.SaveAssets();
            return AssetDatabase.LoadAssetAtPath<ConvaiEmotionProfile>(path);
        }

        /// <summary>Builds an unsaved profile for the requested character type.</summary>
        /// <remarks>
        ///     Reads the same <see cref="EmotionPersonalityTable" /> the public preset factories and
        ///     the apply-a-character-type writer read, so a profile created here is byte-for-byte the
        ///     profile pressing that character type's button would produce.
        /// </remarks>
        internal static ConvaiEmotionProfile BuildProfile(CharacterDemeanor characterType) =>
            ConvaiEmotionProfile.CreateFrom(EmotionPersonalityTable.For(characterType), null);

    }
}
