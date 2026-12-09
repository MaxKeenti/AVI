using Convai.Domain.Embodiment.Semantics;
using System.Collections.Generic;
using Convai.Modules.Emotion.Components;
using Convai.Modules.Emotion.Profiles;
using UnityEditor;
using UnityEngine;
using Convai.Editor.Ownership;
using Convai.Editor.UI;
using Convai.Shared.Compatibility;

namespace Convai.Modules.Emotion.Editor
{
    /// <summary>One documented character type: a named set of field values, not a vibe.</summary>
    internal readonly struct EmotionArchetype
    {
        public EmotionArchetype(CharacterDemeanor type, string description)
        {
            Type = type;
            Description = description;
        }

        public CharacterDemeanor Type { get; }

        /// <summary>
        ///     Read from <see cref="CharacterDemeanors" /> rather than spelled here: three modules
        ///     show this word and they are only guaranteed to show the same one if none of them
        ///     owns a copy of it.
        /// </summary>
        public string Name => CharacterDemeanors.DisplayName(Type);

        public string Description { get; }
    }

    /// <summary>
    ///     The personality controls shared by the Emotion inspector and the Emotion editor window:
    ///     four character types, a handful of plain-language controls, and the shared-profile
    ///     warning that stops them being a trap.
    /// </summary>
    /// <remarks>
    ///     Every write is undoable and dirties the asset. The controls write through
    ///     <see cref="SerializedObject" /> by the profile's serialized names; applying a character
    ///     type goes through <see cref="EmotionDemeanorTooling.Apply" />.
    /// </remarks>
    internal static class EmotionPersonality
    {
        internal static readonly EmotionArchetype[] Archetypes =
        {
            new(CharacterDemeanor.Composed, "Receptionist, clerk, guide. Reads calm and even."),
            new(CharacterDemeanor.Warm, "The SDK default. Approachable and easy to read."),
            new(CharacterDemeanor.Energetic, "Host, tour guide, streamer. Big, fast reactions."),
            new(CharacterDemeanor.Reserved, "Guard, officiant. Barely shows anything.")
        };

        // ------------------------------------------------------------------ character type

        /// <summary>
        ///     Whether this personality no longer matches any of the four named types. False when
        ///     there is no asset — "custom" without an asset is a state the character is not in.
        /// </summary>
        internal static bool IsCustomized(ConvaiEmotionProfile profile) =>
            profile != null && !EmotionDemeanorTooling.Identify(profile).HasValue;

        internal static int IndexOf(CharacterDemeanor? type)
        {
            if (!type.HasValue) return -1;
            for (int i = 0; i < Archetypes.Length; i++)
            {
                if (Archetypes[i].Type != type.Value) continue;
                return i;
            }

            return -1;
        }

        /// <summary>Labels for <see cref="Archetypes" />, built once — the picker draws every repaint.</summary>
        internal static GUIContent[] ArchetypeLabels
        {
            get
            {
                if (s_archetypeLabels != null) return s_archetypeLabels;

                s_archetypeLabels = new GUIContent[Archetypes.Length];
                for (int i = 0; i < Archetypes.Length; i++)
                    s_archetypeLabels[i] = new GUIContent(Archetypes[i].Name, Archetypes[i].Description);
                return s_archetypeLabels;
            }
        }

        private static GUIContent[] s_archetypeLabels;

        /// <summary>
        ///     The personality a command must write to, copying the SDK's shipped one for this
        ///     character first when that is what it is looking at.
        /// </summary>
        internal static ConvaiEmotionProfile EnsureWritable(
            ConvaiEmotionProfile profile, ConvaiEmotionController owner) =>
            OwnershipHelper.EnsureWritable(profile, owner);

        /// <summary>
        ///     How this module gives a character its own copy: one asset behind the component's
        ///     <c>profile</c> field, which is the ordinary arrangement.
        /// </summary>
        internal static readonly IConvaiSettingsCopier Copier =
            new ConvaiFieldSettingsCopier("personality", "Emotion", "_Emotion", "profile");

        private static readonly ConvaiPersonalityHelper<ConvaiEmotionProfile, ConvaiEmotionController> OwnershipHelper =
            new(Copier, EmotionSetupService.ResolveAssignedProfile,
                new ConvaiCharacterTypes<ConvaiEmotionProfile>(ArchetypeLabels,
                    p => IndexOf(EmotionDemeanorTooling.Identify(p)),
                    "This rewrites the personality settings on this asset: how fast it reacts, its resting mood, " +
                    "mixing, small movements and beat reactions, and the per-emotion tables. " +
                    "The emotion vocabulary, the expressions and the overall strength trim are left alone.",
                    (target, index) => EmotionDemeanorTooling.Apply(target, Archetypes[index].Type)),
                "This character has no Emotion Profile, so it uses the built-in defaults and there is nothing to tune yet. " +
                "Create a profile to give it a personality of its own.",
                new GUIContent("Create Profile", "Creates a Warm Emotion Profile beside the character and assigns it."),
                controller =>
                {
                    var result = EmotionSetupService.Apply(controller, EmotionSetupOptions.Default);
                    if (!result.Changed) ConvaiEditorFeedback.Report("Emotion Setup Failed", result.Summary);
                });

        /// <summary>Opens the shared personality block.</summary>
        internal static ConvaiPersonalityBlockScope BeginBlock(ConvaiEmotionProfile profile,
            ConvaiEmotionController owner, bool drawNotice = true) => OwnershipHelper.Begin(profile, owner, drawNotice);

        /// <summary>The shared-asset notice above the Feel tab's folding sections.</summary>
        internal static void DrawSharingNotice(ConvaiEmotionProfile profile, ConvaiEmotionController owner) =>
            OwnershipHelper.DrawSharingNotice(profile, owner);

        /// <summary>The no-profile state and creation offer shared with Feel.</summary>
        internal static void DrawNoProfile(ConvaiEmotionController owner) => OwnershipHelper.DrawNoAsset(owner);

        // ------------------------------------------------------------------ the controls that matter

        /// <summary>
        ///     The handful of controls a non-technical user can reason about, worded as behaviour
        ///     rather than as the fields they drive. Everything else lives behind the footer link.
        /// </summary>
        /// <param name="otherCharactersInScene">
        ///     Whether the scene has a second Convai character. "Picks Up Other Characters' Moods"
        ///     has nothing to react to on its own, so it is shown as unavailable with the reason
        ///     rather than as a switch that silently does nothing.
        /// </param>
        /// <param name="owner">
        ///     The character these settings belong to. Present, the controls stay live and an
        ///     SDK-owned personality is copied for this character on the first change.
        /// </param>
        internal static void DrawControls(
            ConvaiEmotionProfile profile, bool otherCharactersInScene, ConvaiEmotionController owner = null)
        {
            if (profile == null) return;

            using var edit = ConvaiOwnedEdit.Begin(profile, owner, Copier);
            using var readOnly = new EditorGUI.DisabledScope(!edit.CanEdit);

            SerializedObject serialized = edit.Serialized;

            DrawRestingMood(serialized, profile);

            EditorGUILayout.Space(ConvaiEditorTheme.SpaceXXS);
            DrawSlider(serialized, "intensityOffset", -0.25f, 0.25f);
            DrawSlider(serialized, "lerpSpeed", 0.1f, 20f);

            EditorGUILayout.Space(ConvaiEditorTheme.SpaceXXS);
            DrawToggle(serialized, "microExpressionsEnabled");
            DrawToggle(serialized, "moodDriftEnabled");
            SerializedProperty maxEmotions = serialized.FindProperty("maxSimultaneousEmotions");
            if (maxEmotions != null)
            {
                bool mixed = EditorGUILayout.ToggleLeft(
                    EmotionConfigLabels.ShowsMoreThanOneEmotion,
                    maxEmotions.intValue > 1);
                if (mixed != maxEmotions.intValue > 1) maxEmotions.intValue = mixed ? 2 : 1;
            }

            using (new EditorGUI.DisabledScope(!otherCharactersInScene))
            {
                SerializedProperty contagion = serialized.FindProperty("contagionEnabled");
                bool next = EditorGUILayout.ToggleLeft(
                    EmotionConfigLabels.For(contagion),
                    contagion.boolValue && otherCharactersInScene);

                // Only ever written while the control is live. Showing it unticked because this
                // scene has one character must not WRITE that back — the profile can be shared with
                // scenes that do have a second character.
                if (otherCharactersInScene) contagion.boolValue = next;
            }

            if (!otherCharactersInScene)
            {
                ConvaiEditorTheme.WrappedLabel(
                    "There is only one Convai character in the open scenes, so there is nobody to " +
                    "react to yet.",
                    ConvaiEditorTheme.CaptionWrapped);
            }
        }

        private static void DrawSlider(
            SerializedObject serialized, string field, float min, float max)
        {
            SerializedProperty property = serialized.FindProperty(field);
            if (property == null) return;
            property.floatValue = EditorGUILayout.Slider(
                EmotionConfigLabels.For(property), property.floatValue, min, max);
        }

        private static void DrawToggle(
            SerializedObject serialized, string field)
        {
            SerializedProperty property = serialized.FindProperty(field);
            if (property == null) return;
            property.boolValue = EditorGUILayout.ToggleLeft(
                EmotionConfigLabels.For(property), property.boolValue);
        }

        // ------------------------------------------------------------------ resting mood

        /// <summary>
        ///     Resting mood as one dropdown plus a strength slider, rather than a free-text label
        ///     the user has to spell correctly and an intensity that silently defeats it at 0.
        /// </summary>
        private static void DrawRestingMood(SerializedObject serialized, ConvaiEmotionProfile profile)
        {
            SerializedProperty label = serialized.FindProperty("baselineEmotionLabel");
            SerializedProperty intensity = serialized.FindProperty("baselineIntensity");
            if (label == null || intensity == null) return;

            List<string> options = BuildMoodOptions(profile, label.stringValue);
            int current = IndexOfMood(options, label.stringValue, intensity.floatValue);

            // Entry 0 is this dropdown's own word for "no resting mood", not an emotion name, so
            // only the emotions themselves are capitalized for display.
            string[] shown = options.ToArray();
            for (int i = 1; i < shown.Length; i++) shown[i] = EmotionLabelCatalog.DisplayName(shown[i]);

            int next = EditorGUILayout.Popup(
                EmotionConfigLabels.For(label),
                current, shown);

            if (next != current)
            {
                if (next == 0)
                {
                    label.stringValue = string.Empty;
                    intensity.floatValue = 0f;
                }
                else
                {
                    label.stringValue = options[next];
                    if (intensity.floatValue <= 0f)
                        intensity.floatValue = EmotionPersonalityTable.DefaultRestingMoodIntensity;
                }
            }

            if (label.stringValue.Length > 0 && intensity.floatValue > 0f)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    intensity.floatValue = EditorGUILayout.Slider(
                        EmotionConfigLabels.For(intensity),
                        intensity.floatValue, 0.05f, 1f);
                }
            }
        }

        /// <summary>"Neutral" first, then every non-neutral emotion the vocabulary defines.</summary>
        /// <remarks>
        ///     Reads the cached <see cref="EmotionLabelCatalog" /> rather than synthesizing a
        ///     taxonomy asset per repaint. "Neutral" is this dropdown's own word for "no resting
        ///     mood", which is why the vocabulary's own neutral entry is filtered out — offering both
        ///     would be two options meaning the same thing.
        /// </remarks>
        private static List<string> BuildMoodOptions(ConvaiEmotionProfile profile, string current)
        {
            var options = new List<string>(10) { "Neutral" };

            string[] labels = EmotionLabelCatalog.LabelsFor(profile != null ? profile.Taxonomy : null);
            for (int i = 0; i < labels.Length; i++)
            {
                if (string.Equals(labels[i], "neutral", System.StringComparison.OrdinalIgnoreCase)) continue;
                if (EmotionLabelCatalog.IndexOf(options, labels[i]) < 0) options.Add(labels[i]);
            }

            // A hand-edited label the vocabulary no longer defines must stay selectable, or opening
            // the inspector would silently rewrite it.
            if (!string.IsNullOrWhiteSpace(current) && EmotionLabelCatalog.IndexOf(options, current) < 0)
                options.Add(current);
            return options;
        }

        private static int IndexOfMood(List<string> options, string label, float intensity)
        {
            if (string.IsNullOrWhiteSpace(label) || intensity <= 0f) return 0;
            int index = options.IndexOf(label);
            return index >= 0 ? index : 0;
        }

        // ------------------------------------------------------------------ sharing

        /// <summary>
        ///     Who owns a personality, exactly, scanning the open scenes now. For commands, tools
        ///     and tests.
        /// </summary>
        internal static ConvaiAssetOwnership OwnershipOf(ConvaiEmotionProfile profile) =>
            ConvaiAssetOwnership.Of<ConvaiEmotionController>(
                profile, EmotionSetupService.ResolveAssignedProfile);


        /// <summary>
        ///     Ownership as plain data, for callers that must not name the editor's ownership
        ///     vocabulary.
        /// </summary>
        /// <remarks>
        ///     The Convai MCP assemblies deliberately reach only <c>Convai.Editor.AI</c> and their own
        ///     module's editor assembly — never the editor UI assembly the vocabulary lives in. They
        ///     are consumers of an ownership <i>verdict</i>, not of the vocabulary that forms it, and
        ///     widening three asmdefs so a tool could name a struct it only serialises would trade a
        ///     clean boundary for nothing. The verdict itself still comes from the one shared scan, so
        ///     a tool and the inspector cannot disagree about a character.
        /// </remarks>
        internal static void DescribeOwnership(
            ConvaiEmotionProfile profile,
            out bool shipsWithSdk, out int userCount, out bool editingAffectsOthers,
            out string noticeMessage)
        {
            ConvaiAssetOwnership ownership = OwnershipOf(profile);
            shipsWithSdk = ownership.RequiresProjectCopy;
            userCount = ownership.UserCount;
            editingAffectsOthers = ownership.EditingAffectsOthers;

            // The tool hands the same sentence back to an assistant that the inspector shows the
            // user, so the two cannot explain the same situation differently.
            noticeMessage = ownership.NoticeMessage;
        }

        /// <summary>
        ///     Where a copy for <paramref name="owner" /> would land, as plain data.
        /// </summary>
        /// <remarks>
        ///     Answered by the same resolver that performs the copy. The MCP tool used to predict
        ///     <c>Assets/&lt;Name&gt;_Emotion.asset</c> in its dry run from a string it built itself,
        ///     which stopped being true the moment the destination rule moved to "beside the
        ///     character's prefab, else Assets/Convai/Emotion". A dry run that names the wrong path is
        ///     worse than one that names none.
        /// </remarks>
        internal static string PredictedCopyPath(ConvaiEmotionController owner) =>
            owner == null
                ? string.Empty
                : $"{ConvaiProjectAssetFolder.For(owner, "Emotion")}/" +
                  $"{ConvaiProjectAssetFolder.SanitizeName(owner)}_Emotion.asset";

        /// <summary>Whether a personality ships inside the Convai package, as plain data.</summary>
        internal static bool ShipsWithSdk(ConvaiEmotionProfile profile) =>
            ConvaiAssetOwnership.IsSdkAsset(profile);

        /// <summary>The same answer for draw paths, reusing the shared throttled scan.</summary>
        internal static ConvaiAssetOwnership OfCachedFor(ConvaiEmotionProfile profile) =>
            OwnershipHelper.OfCachedFor(profile);

        /// <summary>
        ///     Duplicates a personality for one character alone through <see cref="Copier" /> and
        ///     assigns the copy. Headless, for the Convai MCP tuning tool.
        /// </summary>
        internal static bool TryMakeUnique(
            ConvaiEmotionProfile profile,
            ConvaiEmotionController owner,
            out ConvaiCopyOnWriteResult result) =>
            OwnershipHelper.TryMakeUnique(profile, owner, out result);

        /// <summary>
        ///     <see cref="TryMakeUnique" /> for the inspector's button: reports a failure in a
        ///     dialog and pings the new asset so the user can see where it landed.
        /// </summary>
        internal static void MakeUnique(ConvaiEmotionProfile profile, ConvaiEmotionController owner) =>
            OwnershipHelper.MakeUnique(profile, owner);

        /// <summary>Seconds the second-character scan stays valid. Matches the shared ownership scan.</summary>
        private const double CacheLifetimeSeconds = 1d;

        private static ConvaiEmotionController s_cachedOtherOwner;
        private static double s_cachedOtherAt;
        private static bool s_cachedOther;

        /// <summary>Whether the open scenes hold a second emotion-bearing character.</summary>
        /// <remarks>
        ///     Throttled on the same clock as the shared ownership scan, and for the same
        ///     reason: this walks every object in the loaded scenes, and it is read twice per
        ///     inspector repaint — by the troubleshooter and by the personality controls — on a
        ///     surface that repaints every frame in Play Mode. It was the one scan left unthrottled
        ///     two lines below the comment explaining why the other one had to be.
        /// </remarks>
        internal static bool HasOtherCharacters(ConvaiEmotionController owner)
        {
            double now = EditorApplication.timeSinceStartup;
            if (owner == s_cachedOtherOwner && now - s_cachedOtherAt < CacheLifetimeSeconds)
                return s_cachedOther;

            ConvaiEmotionController[] controllers =
                ConvaiObjectFind.All<ConvaiEmotionController>(FindObjectsInactive.Include);

            bool found = false;
            for (int i = 0; i < controllers.Length; i++)
            {
                if (controllers[i] == owner) continue;
                found = true;
                break;
            }

            s_cachedOtherOwner = owner;
            s_cachedOtherAt = now;
            s_cachedOther = found;
            return found;
        }
    }
}
