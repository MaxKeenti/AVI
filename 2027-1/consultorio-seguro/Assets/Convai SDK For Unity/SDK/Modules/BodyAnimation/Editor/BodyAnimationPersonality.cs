using System.Collections.Generic;
using Convai.Domain.Embodiment.Semantics;
using Convai.Editor.Ownership;
using Convai.Editor.UI;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Data;
using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Modules.BodyAnimation.Editor
{
    /// <summary>
    ///     What "Make Unique For This Character" actually did — which assets were written, or why
    ///     nothing was.
    /// </summary>
    internal readonly struct BodyAnimationMakeUniqueResult
    {
        private BodyAnimationMakeUniqueResult(
            ConvaiBodyAnimationConfig config, string configAssetPath, string profileAssetPath, string failureReason)
        {
            Config = config;
            ConfigAssetPath = configAssetPath;
            ProfileAssetPath = profileAssetPath;
            FailureReason = failureReason;
        }

        /// <summary>The character's own copy of the config, or <c>null</c> when nothing was written.</summary>
        internal ConvaiBodyAnimationConfig Config { get; }

        /// <summary>Project path of the new config asset; empty on failure.</summary>
        internal string ConfigAssetPath { get; }

        /// <summary>Project path of the new profile asset that carries the copy; empty on failure.</summary>
        internal string ProfileAssetPath { get; }

        /// <summary>Why nothing usable was produced, in the user's own terms; empty on success.</summary>
        internal string FailureReason { get; }

        internal static BodyAnimationMakeUniqueResult Succeeded(
            ConvaiBodyAnimationConfig config, string configAssetPath, string profileAssetPath) =>
            new(config, configAssetPath, profileAssetPath, string.Empty);

        internal static BodyAnimationMakeUniqueResult Failed(string reason) =>
            new(null, string.Empty, string.Empty, reason);
    }

    /// <summary>
    ///     One documented personality preset. Not a vibe — a named set of field values, so two
    ///     characters sharing one animation library can read as two different people.
    /// </summary>
    internal readonly struct BodyAnimationArchetype
    {
        public BodyAnimationArchetype(
            CharacterDemeanor demeanor, string description, float liveliness, float calmness,
            float ambientIntervalSeconds)
        {
            Demeanor = demeanor;
            Description = description;
            Liveliness = liveliness;
            Calmness = calmness;
            AmbientIntervalSeconds = ambientIntervalSeconds;
        }

        public CharacterDemeanor Demeanor { get; }

        /// <summary>
        ///     Read from <see cref="CharacterDemeanors" /> rather than spelled here: three modules
        ///     show this word and they are only guaranteed to show the same one if none of them
        ///     owns a copy of it.
        /// </summary>
        public string Name => CharacterDemeanors.DisplayName(Demeanor);

        public string Description { get; }
        public float Liveliness { get; }
        public float Calmness { get; }
        public float AmbientIntervalSeconds { get; }
    }

    /// <summary>
    ///     The personality controls shared by the Body Animation inspector and editor window: four
    ///     archetype presets, three plain-language sliders, and the shared-config warning that stops
    ///     them being a trap.
    /// </summary>
    /// <remarks>
    ///     Every write goes through <see cref="SerializedObject" /> on the config asset so it is
    ///     undoable and correctly dirties the asset. Field names are the config's serialized names;
    ///     they are private by design, which is why this lives in the module's editor assembly
    ///     rather than reaching through a public API that does not exist.
    /// </remarks>
    internal static class BodyAnimationPersonality
    {
        internal const string LivelinessField = "_gestureLiveliness";
        internal const string CalmnessField = "_calmness";
        internal const string AmbientEnabledField = "_enableAmbientActivities";
        internal const string AmbientIntervalField = "_ambientIntervalSeconds";

        internal static readonly BodyAnimationArchetype[] Archetypes =
        {
            new(CharacterDemeanor.Composed, "Receptionist, clerk, guide. Settles slowly, gestures sparingly.",
                0.7f, 1.4f, 30f),
            new(CharacterDemeanor.Warm, "The SDK default. Conversational and expressive without being busy.",
                1f, 1f, 20f),
            new(CharacterDemeanor.Energetic, "Tour guide, host, streamer. Fast, broad, restless.",
                1.5f, 0.6f, 12f),
            new(CharacterDemeanor.Reserved, "Guard, officiant, receptionist on a bad day. Nearly still.",
                0.4f, 1.6f, 45f)
        };

        // ------------------------------------------------------------------ archetypes

        private static readonly GUIContent[] ArchetypeLabels = BuildArchetypeLabels();

        private static GUIContent[] BuildArchetypeLabels()
        {
            var labels = new GUIContent[Archetypes.Length];
            for (int i = 0; i < labels.Length; i++) labels[i] = new GUIContent(Archetypes[i].Name, Archetypes[i].Description);
            return labels;
        }

        /// <summary>What applying a type rewrites, using the config table's labels.</summary>
        internal static readonly string CharacterTypeOverwrites =
            $"This replaces {BodyAnimationConfigLabels.ForField(LivelinessField)}, " +
            $"{BodyAnimationConfigLabels.ForField(CalmnessField)} and {BodyAnimationConfigLabels.ForField(AmbientIntervalField)} " +
            "on this character's settings.";

        /// <summary>
        ///     Whether this config no longer matches any of the four named archetypes. False when
        ///     there is no asset — "custom" without an asset is a state the character is not in.
        /// </summary>
        internal static bool IsCustomized(ConvaiBodyAnimationConfig config) =>
            config != null && IndexOf(config) < 0;

        private static int IndexOf(ConvaiBodyAnimationConfig config)
        {
            if (config == null) return -1;
            for (int i = 0; i < Archetypes.Length; i++)
            {
                if (!Matches(config, Archetypes[i])) continue;
                return i;
            }

            return -1;
        }

        /// <summary>Whether the config's current values already match this archetype.</summary>
        /// <remarks>
        ///     Compares exactly the fields <see cref="Apply" /> writes, so "what an archetype sets"
        ///     and "what counts as being that archetype" cannot disagree. They did: Apply wrote the
        ///     ambient interval and this compared only the two sliders, so a config whose ambient
        ///     interval an author had retimed still reported itself as untouched — the picker
        ///     highlighted an archetype the config was no longer on. Emotion's equivalent carries
        ///     the same rule for the same reason.
        /// </remarks>
        internal static bool Matches(ConvaiBodyAnimationConfig config, BodyAnimationArchetype archetype)
        {
            if (config == null) return false;
            var serialized = new SerializedObject(config);
            return Same(serialized, LivelinessField, archetype.Liveliness) &&
                   Same(serialized, CalmnessField, archetype.Calmness) &&
                   Same(serialized, AmbientIntervalField, archetype.AmbientIntervalSeconds);
        }

        /// <summary>
        ///     A serialized float against its authored source. A missing property compares unequal
        ///     rather than throwing: a renamed field must show as "no archetype", never as a match.
        /// </summary>
        private static bool Same(SerializedObject serialized, string field, float expected)
        {
            SerializedProperty property = serialized.FindProperty(field);
            return property != null && Mathf.Approximately(property.floatValue, expected);
        }

        /// <summary>Writes an archetype's values as one undoable step.</summary>
        internal static void Apply(ConvaiBodyAnimationConfig config, BodyAnimationArchetype archetype) =>
            Write(config, archetype.Liveliness, archetype.Calmness, null, archetype.AmbientIntervalSeconds);

        /// <summary>
        ///     Writes the given values as one undoable step and leaves the rest alone. It goes through
        ///     the serialized fields so the config's own <c>OnValidate</c> clamping applies exactly as
        ///     it does when a user drags the inspector slider.
        /// </summary>
        internal static void Write(
            ConvaiBodyAnimationConfig config,
            float? liveliness,
            float? calmness,
            bool? ambientEnabled,
            float? ambientIntervalSeconds)
        {
            if (config == null) return;

            var serialized = new SerializedObject(config);
            bool changed = SetFloat(serialized, LivelinessField, liveliness);
            changed |= SetFloat(serialized, CalmnessField, calmness);
            changed |= SetFloat(serialized, AmbientIntervalField, ambientIntervalSeconds);
            if (ambientEnabled.HasValue && serialized.FindProperty(AmbientEnabledField) is { } enabled)
            {
                enabled.boolValue = ambientEnabled.Value;
                changed = true;
            }

            if (!changed) return;
            serialized.ApplyModifiedProperties();
            EditorUtility.SetDirty(config);
        }

        private static bool SetFloat(SerializedObject serialized, string field, float? value)
        {
            if (!value.HasValue) return false;
            SerializedProperty property = serialized.FindProperty(field);
            if (property == null) return false;
            property.floatValue = value.Value;
            return true;
        }

        // ------------------------------------------------------------------ sliders

        /// <summary>
        ///     The three controls a non-technical user can reason about, worded as behaviour rather
        ///     than as the fields they drive.
        /// </summary>
        /// <remarks>
        ///     Written the ordinary way - read a property, write a property - inside a
        ///     <see cref="ConvaiOwnedEdit" />. The scope is what makes a character on the SDK's
        ///     shipped settings quietly get its own copy on the first change, so this code does not
        ///     have to know that any of that is happening.
        /// </remarks>
        /// <param name="set">
        ///     The animation set this character resolves, when known. "Keeps Busy When Alone" plays
        ///     authored Ambient-tagged clips, so a set carrying none makes the checkbox a switch
        ///     with nothing behind it - passing the set lets it be shown as unavailable, with the
        ///     reason, instead of silently doing nothing when ticked.
        /// </param>
        /// <param name="owner">The character these settings belong to.</param>
        internal static void DrawSliders(
            ConvaiBodyAnimationConfig config,
            ConvaiBodyAnimationSet set = null,
            ConvaiBodyAnimationController owner = null)
        {
            if (config == null) return;

            using var edit = ConvaiOwnedEdit.Begin(config, owner, Copier);
            using var readOnly = new EditorGUI.DisabledScope(!edit.CanEdit);

            SerializedObject serialized = edit.Serialized;
            SerializedProperty liveliness = serialized.FindProperty(LivelinessField);
            SerializedProperty calmness = serialized.FindProperty(CalmnessField);
            SerializedProperty ambientEnabled = serialized.FindProperty(AmbientEnabledField);
            SerializedProperty ambientInterval = serialized.FindProperty(AmbientIntervalField);

            if (liveliness != null)
            {
                liveliness.floatValue = EditorGUILayout.Slider(
                    BodyAnimationConfigLabels.For(liveliness),
                    liveliness.floatValue, 0f, 2f);
            }

            if (calmness != null)
            {
                calmness.floatValue = EditorGUILayout.Slider(
                    BodyAnimationConfigLabels.For(calmness),
                    calmness.floatValue, 0f, 2f);
            }

            if (ambientEnabled == null) return;

            bool hasAmbientContent = set == null || HasAmbientContent(set);

            using (new EditorGUI.DisabledScope(!hasAmbientContent))
            {
                bool next = EditorGUILayout.ToggleLeft(
                    BodyAnimationConfigLabels.For(ambientEnabled),
                    ambientEnabled.boolValue && hasAmbientContent);

                // Only ever written while the control is live. Showing it unticked because this set
                // has no ambient content must not WRITE that back - the config can be shared by
                // other characters whose sets do have the content, and merely selecting this
                // character would silently turn the feature off for all of them.
                if (hasAmbientContent) ambientEnabled.boolValue = next;
            }

            if (!hasAmbientContent)
            {
                ConvaiEditorTheme.WrappedLabel(
                    "No action in this animation set is tagged Ambient, so there is nothing for " +
                    "the character to do. Tag one in the Content tab to enable this.",
                    ConvaiEditorTheme.CaptionWrapped);
            }
            else if (ambientEnabled.boolValue && ambientInterval != null)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    ambientInterval.floatValue = EditorGUILayout.Slider(
                        BodyAnimationConfigLabels.For(ambientInterval),
                        ambientInterval.floatValue, 5f, 120f);
                }
            }
        }

        /// <summary>Whether the set authors at least one playable action tagged Ambient.</summary>
        private static bool HasAmbientContent(ConvaiBodyAnimationSet set)
        {
            IReadOnlyList<ActionEntry> actions = set.Actions;
            for (int i = 0; i < actions.Count; i++)
                if (actions[i] != null && actions[i].IsValid && actions[i].Ambient) return true;
            return false;
        }

        // ------------------------------------------------------------------ ownership

        /// <summary>Opens the shared personality block for the selected character or asset.</summary>
        internal static ConvaiPersonalityBlockScope BeginBlock(ConvaiBodyAnimationConfig config,
            ConvaiBodyAnimationController owner, bool drawNotice = true) => OwnershipHelper.Begin(config, owner, drawNotice);

        /// <summary>The shared-asset notice above the Feel tab's folding sections.</summary>
        internal static void DrawSharingNotice(ConvaiBodyAnimationConfig config, ConvaiBodyAnimationController owner) =>
            OwnershipHelper.DrawSharingNotice(config, owner);

        /// <summary>The no-settings state and creation offer shared with Feel.</summary>
        internal static void DrawNoConfig(ConvaiBodyAnimationController owner) => OwnershipHelper.DrawNoAsset(owner);

        private static readonly GUIContent CreateConfigButton = new(
            "Give This Character Its Own Settings",
            "Creates a Body Animation Config in your project, on the SDK's defaults, and points this " +
            "character at it so the controls below become available.");

        /// <summary>
        ///     Creates a Body Animation Config for this character and a profile of its own that
        ///     carries it with the current set. An existing profile is never written: it may be
        ///     shared by other characters or ship with the SDK.
        /// </summary>
        /// <remarks>
        ///     Called by the shared personality block after the draw pass, because creating an asset reimports.
        /// </remarks>
        private static void CreateConfigFor(ConvaiBodyAnimationController controller)
        {
            if (controller == null) return;

            ConvaiBodyAnimationConfig config = ConvaiBodyAnimationConfig.CreateDefault();
            config.hideFlags = HideFlags.None;
            string configPath = AssetDatabase.GenerateUniqueAssetPath(
                $"{ConvaiProjectAssetFolder.For(controller, "BodyAnimation")}/" +
                $"{ConvaiProjectAssetFolder.SanitizeName(controller)}_BodyAnimationSettings.asset");
            AssetDatabase.CreateAsset(config, configPath);

            if (!BodyAnimationSetupService.TryAssignOwnProfile(
                    controller, BodyAnimationSetupService.ResolveAssignedSet(controller), config,
                    out _, out string failureReason))
            {
                ConvaiEditorFeedback.Report("Settings Not Created", failureReason);
                return;
            }

            ConvaiCopyReceipts.Record(controller, configPath, config);
        }


        // ------------------------------------------------------------------ copy-on-write

        /// <summary>
        ///     How Body Animation gives a character its own config.
        /// </summary>
        /// <remarks>
        ///     The one module that cannot use <see cref="ConvaiFieldSettingsCopier" />: its config
        ///     usually arrives through a profile, and copying the config alone would leave the profile
        ///     still supplying the shared one, so the character would keep reading it and the copy
        ///     would be dead weight. <see cref="TryMakeUnique" /> gives the character a profile of its
        ///     own that carries the copy.
        /// </remarks>
        private sealed class ConfigCopier : IConvaiSettingsCopier
        {
            public string SettingsNoun => "animation settings";

            public ConvaiCopyOnWriteResult CopyForOwner(Object asset, Component owner)
            {
                if (asset is not ConvaiBodyAnimationConfig config ||
                    owner is not ConvaiBodyAnimationController controller)
                    return ConvaiCopyOnWriteResult.Failed("There are no animation settings here to copy.");

                return TryMakeUnique(config, controller, out BodyAnimationMakeUniqueResult made)
                    ? ConvaiCopyOnWriteResult.Made(made.Config, made.ConfigAssetPath)
                    : ConvaiCopyOnWriteResult.Failed(made.FailureReason);
            }
        }

        internal static readonly IConvaiSettingsCopier Copier = new ConfigCopier();

        private static readonly ConvaiPersonalityHelper<ConvaiBodyAnimationConfig, ConvaiBodyAnimationController>
            OwnershipHelper = new(Copier, BodyAnimationSetupService.ResolveAssignedConfig,
                new ConvaiCharacterTypes<ConvaiBodyAnimationConfig>(ArchetypeLabels, IndexOf,
                    CharacterTypeOverwrites, (target, index) => Apply(target, Archetypes[index])),
                "This character has no settings of its own, so it runs on the SDK's built-in defaults, which work. " +
                "Give it its own settings to make it more expressive, calmer, or busier when nobody is talking to it.",
                CreateConfigButton, CreateConfigFor);

        /// <summary>
        ///     The config a command must write to, giving this character its own copy of the SDK's
        ///     shipped settings first if that is what it is looking at.
        /// </summary>
        internal static ConvaiBodyAnimationConfig EnsureWritable(
            ConvaiBodyAnimationConfig config, ConvaiBodyAnimationController owner) =>
            OwnershipHelper.EnsureWritable(config, owner);

        /// <summary>
        ///     Who owns a config, exactly, scanning the open scenes now. For commands, tools and
        ///     tests. The resolver is the runtime's own — a count that disagreed with how the
        ///     character actually resolves its config would make the notice untrustworthy.
        /// </summary>
        internal static ConvaiAssetOwnership OwnershipOf(ConvaiBodyAnimationConfig config) =>
            ConvaiAssetOwnership.Of<ConvaiBodyAnimationController>(
                config, BodyAnimationSetupService.ResolveAssignedConfig);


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
            ConvaiBodyAnimationConfig config,
            out bool shipsWithSdk, out int userCount, out bool editingAffectsOthers)
        {
            ConvaiAssetOwnership ownership = OwnershipOf(config);
            shipsWithSdk = ownership.RequiresProjectCopy;
            userCount = ownership.UserCount;
            editingAffectsOthers = ownership.EditingAffectsOthers;
        }

        /// <summary>The same answer for draw paths, reusing the shared throttled scan.</summary>
        internal static ConvaiAssetOwnership OfCachedFor(ConvaiBodyAnimationConfig config) =>
            OwnershipHelper.OfCachedFor(config);

        /// <summary>
        ///     Counts controllers in the loaded scenes that resolve to <paramref name="config" />,
        ///     through the one scan every surface shares.
        /// </summary>
        internal static int CountCharactersUsing(ConvaiBodyAnimationConfig config) =>
            BodyAnimationUsage.CountUsing(config);

        /// <summary>
        ///     Duplicates the shared config for this character alone, reporting what happened. The
        ///     copy is carried by a new profile of the character's own, so a shared or shipped
        ///     profile is never written.
        /// </summary>
        /// <remarks>
        ///     Headless on purpose: no dialogs, no selection changes, no console output. The
        ///     inspector's button and the Convai MCP tuning tool both call this, so the copy is
        ///     performed one way and a failure reads the same wherever it surfaces.
        /// </remarks>
        internal static bool TryMakeUnique(
            ConvaiBodyAnimationConfig config,
            ConvaiBodyAnimationController owner,
            out BodyAnimationMakeUniqueResult result)
        {
            if (config == null || owner == null)
            {
                result = BodyAnimationMakeUniqueResult.Failed(
                    "There is no config to copy for this character.");
                return false;
            }

            string configPath = AssetDatabase.GetAssetPath(config);
            if (string.IsNullOrEmpty(configPath))
            {
                result = BodyAnimationMakeUniqueResult.Failed(
                    "This config is not a saved project asset, so it cannot be duplicated.");
                return false;
            }

            string directory = ConvaiProjectAssetFolder.For(owner, "BodyAnimation");
            string newConfigPath = AssetDatabase.GenerateUniqueAssetPath(
                $"{directory}/{ConvaiProjectAssetFolder.SanitizeName(owner)}_BodyAnimationConfig.asset");
            if (!AssetDatabase.CopyAsset(configPath, newConfigPath))
            {
                result = BodyAnimationMakeUniqueResult.Failed(
                    $"Unity could not copy '{configPath}'. Check that the folder is writable, then try again.");
                return false;
            }

            var uniqueConfig = AssetDatabase.LoadAssetAtPath<ConvaiBodyAnimationConfig>(newConfigPath);
            if (!BodyAnimationSetupService.TryAssignOwnProfile(
                    owner, owner.AssignedAnimationSet, uniqueConfig,
                    out string newProfilePath, out string profileFailure))
            {
                // Reported rather than swallowed: silently leaving the character on the shared
                // config is the exact trap this whole command exists to prevent.
                result = BodyAnimationMakeUniqueResult.Failed(
                    $"The config was copied to '{newConfigPath}', but this character could not get a " +
                    "profile of its own to carry it, so it still reads the shared config. " +
                    profileFailure);
                return false;
            }

            AssetDatabase.SaveAssets();

            // This character no longer reads the old config, so every ownership notice on screen
            // must stop describing an arrangement that ended the moment the copy landed.
            ConvaiAssetOwnership.Invalidate();

            // One receipt, for the config: it is the asset the user edits, and the receipt holds
            // one copy at a time.
            ConvaiCopyReceipts.Record(owner, newConfigPath, uniqueConfig);

            result = BodyAnimationMakeUniqueResult.Succeeded(uniqueConfig, newConfigPath, newProfilePath);
            return true;
        }

        /// <summary>
        ///     <see cref="TryMakeUnique" /> for the inspector's button: reports a failure in a
        ///     dialog and pings the new asset so the user can see where it landed.
        /// </summary>
        internal static void MakeUnique(ConvaiBodyAnimationConfig config, ConvaiBodyAnimationController owner) =>
            OwnershipHelper.MakeUnique(config, owner);

        /// <summary>
        ///     The config asset a controller is assigned: its profile's, or its direct field. Resolved
        ///     by the setup service, so every surface asking "which config is live on this
        ///     character?" gets its answer from one place.
        /// </summary>
        internal static ConvaiBodyAnimationConfig ResolveConfig(ConvaiBodyAnimationController controller) =>
            BodyAnimationSetupService.ResolveAssignedConfig(controller);
    }
}
