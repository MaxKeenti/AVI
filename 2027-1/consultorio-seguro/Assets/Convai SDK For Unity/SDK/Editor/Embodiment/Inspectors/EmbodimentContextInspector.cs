using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Embodiment.Setup;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Runtime.Embodiment;
using Convai.Runtime.Embodiment.Rig;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.Embodiment.Inspectors
{
    /// <summary>
    ///     Inspector for <see cref="EmbodimentContext" />: the map of what this character can do.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This component used to be stamped <c>HideInInspector</c> outside Play Mode, so this
    ///         editor could never draw — dead editor code guarding an invisible component, on an
    ///         object that had been silently serialized into both shipped sample scenes. The component
    ///         is visible now, and this is what it says: which features are present, which are
    ///         missing and what each missing one costs, and what the rig resolved to.
    ///     </para>
    ///     <para>
    ///         Read-only by design. Nothing here is a setting; every value is either resolved from
    ///         the character or owned by a feature's own component.
    ///     </para>
    /// </remarks>
    [CustomEditor(typeof(EmbodimentContext))]
    internal sealed class EmbodimentContextInspector : ConvaiInspectorEditor
    {
        private const string SectionFeatures = "Features";
        private const string SectionRig = "Rig";
        private const string SectionAdvanced = "Advanced";

        private static readonly GUIContent AddButton = new("Add", "Add this feature to the character.");

        /// <summary>The kit's word for a missing optional feature, beside its Add button.</summary>
        private static readonly GUIContent PresentFeatureWord = new("Added", "This feature is on this character.");

        private static readonly GUIContent MissingFeatureWord =
            new(ConvaiSetupStatus.Word(ConvaiModuleFindingSeverity.Info, EmbodimentSetupReport.Tone));

        /// <summary>
        ///     Width of the glyph left of a feature's name: one indent step, which is how far the
        ///     name is indented to make room for it.
        /// </summary>
        private const float FeatureGlyphWidth = 15f;

        /// <summary>Reused for each feature row's name.</summary>
        private readonly GUIContent _featureName = new();
        private static readonly GUIContent DetectedConventionLabel = new("Rig Type");
        private static readonly GUIContent ConfidenceLabel = new("Confidence");
        private static readonly GUIContent FaceMeshesLabel = new("Face Meshes");
        private static readonly GUIContent FaceBlendingOverrideLabel = new(
            "Face Blending Override",
            "Leave empty unless you need to change how expression, lip sync and eye movement blend " +
            "on the face.");

        /// <summary>
        ///     Each catalog feature's controller on this character, in catalog order, or null where it
        ///     is missing. Found in <see cref="OnRefresh" />, not on every pass.
        /// </summary>
        private Component[] _features = System.Array.Empty<Component>();

        /// <summary>The rig binding on this character, found with <see cref="_features" />.</summary>
        private StandardRigBinding _binding;

        protected override string Title => "Character Features";

        protected override string Subtitle => "What this character can do";

        protected override ConvaiSetupTone Tone => EmbodimentSetupReport.Tone;
        protected override ConvaiChipFacts? ChipFacts => SetupFacts(true, ConvaiModuleFindingSeverity.Ok);

        protected override string Purpose =>
            "Convai adds this to connect a character's features to each other. Nothing to configure " +
            "here; each feature is set up on its own component.";

        protected override void OnRefresh()
        {
            GameObject root = ((EmbodimentContext)target).gameObject;
            IReadOnlyList<EmbodimentModuleDescriptor> all = EmbodimentModuleCatalog.Modules;
            if (_features.Length != all.Count)
                _features = new Component[all.Count];

            for (int i = 0; i < all.Count; i++)
                _features[i] = root.GetComponentInChildren(all[i].ControllerType, true);

            _binding = root.GetComponentInChildren<StandardRigBinding>(true);
        }

        protected override void DrawBody()
        {
            var context = (EmbodimentContext)target;

            DrawFeaturesSection(context);
            DrawRigSection();
            DrawAdvancedSection();
        }

        // ── features ────────────────────────────────────────────────────────────────

        private void DrawFeaturesSection(EmbodimentContext context)
        {
            DrawSection(SectionFeatures, "Features", ConvaiEditorGlyphs.Routing, () =>
            {
                IReadOnlyList<EmbodimentModuleDescriptor> all = EmbodimentModuleCatalog.Modules;
                if (all.Count == 0)
                {
                    ConvaiEditorTheme.WarningBox("No Features Found",
                        "No Convai character features are present in this project.");
                    return;
                }

                GameObject root = context.gameObject;
                int presentCount = 0;

                for (int i = 0; i < all.Count && i < _features.Length; i++)
                {
                    EmbodimentModuleDescriptor module = all[i];
                    Component component = _features[i];
                    bool present = component != null;
                    if (present) presentCount++;

                    DrawFeatureRow(root, module, component);

                    // The module's own sentence, not a transformation of its description: building
                    // this line by lower-casing the description shipped text like "Without it: no
                    // where the character looks". A wrapped paragraph, indented one step: a one-line
                    // label cut the sentence off at the Inspector's edge.
                    if (!present && !string.IsNullOrEmpty(module.Absence))
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            GUILayout.Space(ConvaiEditorTheme.SpaceXL);
                            using (new EditorGUILayout.VerticalScope())
                                ConvaiEditorTheme.WrappedLabel(
                                    $"Without it, {module.Absence}", ConvaiEditorTheme.CaptionWrapped);
                        }
                    }
                }

                GUILayout.Space(ConvaiEditorTheme.SpaceXS);
                EditorGUILayout.LabelField(
                    $"{presentCount} of {all.Count} features on this character.",
                    ConvaiEditorTheme.MicroLabel);
            });
        }

        /// <summary>
        ///     One feature: its glyph and name in the label column, and its component, or the Add
        ///     button, in the field column.
        /// </summary>
        /// <remarks>
        ///     One control rect split at the label width, rather than a row of layout controls: the
        ///     labels a layout row is built from each ask for Unity's whole label-and-field width, so
        ///     the row came out wider than the Inspector and pushed everything else off its right
        ///     edge. A split rect fits any width; its field shrinks with the Inspector.
        /// </remarks>
        private void DrawFeatureRow(GameObject root, EmbodimentModuleDescriptor module, Component component)
        {
            bool present = component != null;
            Rect row = EditorGUILayout.GetControlRect(true, EditorGUIUtility.singleLineHeight, GUILayout.MinWidth(0f));

            // The shared glyph vocabulary rather than Unity's built-in test-runner icons: those are
            // coloured bitmaps that ignore the row's tint and read as "a test passed", which is not
            // what a missing optional module means.
            GUI.Label(
                new Rect(row.x, row.y, FeatureGlyphWidth, row.height),
                present ? ConvaiEditorGlyphs.Status.Ok : ConvaiEditorGlyphs.Status.Neutral,
                ConvaiEditorTheme.SectionIconTinted(
                    present ? ConvaiEditorTheme.StatusReady : ConvaiEditorTheme.TextMuted,
                    ConvaiEditorTheme.SectionIconFontSize));

            // With a control ID the name is drawn here, in normal text. Without one Unity defers it
            // to the next control, which for a present feature is the read-only object field, so the
            // name came out greyed as if the feature were off.
            _featureName.text = module.DisplayName;
            Rect field;
            using (new EditorGUI.IndentLevelScope())
                field = EditorGUI.PrefixLabel(row, GUIUtility.GetControlID(FocusType.Passive), _featureName);

            if (present)
            {
                GUI.Label(field, PresentFeatureWord, ConvaiEditorTheme.MicroLabel);
                return;
            }

            float addWidth = Mathf.Min(ConvaiEditorTheme.GhostButtonWidth(AddButton), field.width);
            var add = new Rect(field.xMax - addWidth, field.y, addWidth, field.height);
            var word = new Rect(field.x, field.y, Mathf.Max(0f, add.x - ConvaiEditorTheme.SpaceS - field.x), field.height);
            if (ConvaiEditorTheme.TextWidth(ConvaiEditorTheme.MicroLabel, MissingFeatureWord) <= word.width)
                GUI.Label(word, MissingFeatureWord, ConvaiEditorTheme.MicroLabel);

            if (ConvaiEditorTheme.GhostButton(add, AddButton))
            {
                AddFeature(root, module);
                InvalidateRefresh();
            }
        }

        private static void AddFeature(GameObject root, EmbodimentModuleDescriptor module)
        {
            Undo.AddComponent(root, module.ControllerType);
            EditorUtility.SetDirty(root);
        }

        // ── rig ─────────────────────────────────────────────────────────────────────

        private void DrawRigSection()
        {
            DrawSection(SectionRig, "Rig", ConvaiEditorGlyphs.Validation, () =>
            {
                StandardRigBinding binding = _binding;
                if (binding == null)
                {
                    ConvaiEditorTheme.InfoBox(
                        "Rig Not Resolved Yet",
                        "Convai works out this character's bones and face meshes when it starts. Add the " +
                        "Character Rig component if you want to see or correct the result before then.");
                    return;
                }

                using (new EditorGUI.DisabledScope(true))
                    EditorGUILayout.ObjectField("Rig", binding, typeof(Object), true);

                ConvaiEditorTheme.KeyValueRow(
                    DetectedConventionLabel, RigConventionDisplay.DisplayName(binding.DetectedConvention),
                    labelWidth: ConvaiEditorTheme.FieldColumnLabelWidth);
                ConvaiEditorTheme.KeyValueRow(
                    ConfidenceLabel, $"{binding.DetectionConfidence:P0}", labelWidth: ConvaiEditorTheme.FieldColumnLabelWidth);
                ConvaiEditorTheme.KeyValueRow(
                    FaceMeshesLabel, (binding.FacialMeshes?.Count ?? 0).ToString(),
                    labelWidth: ConvaiEditorTheme.FieldColumnLabelWidth);
            });
        }

        // ── advanced ────────────────────────────────────────────────────────────────

        private void DrawAdvancedSection()
        {
            DrawSection(SectionAdvanced, "Face Blending", ConvaiEditorGlyphs.Profile, () =>
            {
                SerializedProperty facialOverride =
                    serializedObject.FindProperty("_facialCompositionProfileOverride");
                if (facialOverride != null)
                    EditorGUILayout.PropertyField(facialOverride, FaceBlendingOverrideLabel);
            }, defaultExpanded: false);
        }
    }
}
