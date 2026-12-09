using System;
using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Embodiment.Setup;
using Convai.Editor.Inspectors;
using Convai.Editor.Inspectors.Framework;
using Convai.Modules.Embodiment.Presets;
using UnityEditor;
using UnityEngine;
using Convai.Editor.UI;

namespace Convai.Editor.Embodiment.Inspectors
{
    /// <summary>
    ///     Inspector for <see cref="ConvaiEmbodimentPreset" />: one row per feature, a dropdown of the
    ///     features that actually exist, and a picker that only offers settings the feature accepts.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The feature used to be a free-text field validated after the fact, so a typo was
    ///         something you discovered from a warning rather than something you could not make. It is
    ///         now a dropdown built from <see cref="EmbodimentModuleCatalog" />, and the settings slot
    ///         is filtered to the profile type the feature's own generic base declares — so both
    ///         classes of mistake are unrepresentable rather than diagnosed.
    ///     </para>
    ///     <para>
    ///         The report is computed in the template's throttled refresh and reused by the header,
    ///         the rows and the checklist. An earlier inspector ran its analysis three times per
    ///         repaint — twice from two header property getters answering two halves of one question —
    ///         each time allocating a fresh list and set.
    ///     </para>
    /// </remarks>
    [CustomEditor(typeof(ConvaiEmbodimentPreset))]
    internal sealed class ConvaiEmbodimentPresetInspector : ConvaiEmbodimentProfileEditorBase<ConvaiEmbodimentPreset>
    {
        internal const string SectionIdentity = "Identity";
        internal const string SectionSlots = "ProfileSlots";

        private static readonly GUIContent AddFeatureButton = new(
            "Add Feature", "Adds a row for the first feature this preset does not list yet.");
        private static readonly GUIContent RemoveLastButton = new("Remove Last", "Removes the last feature row.");
        private static readonly GUIContent RemoveFeatureButton = new(
            ConvaiEditorGlyphs.Affordance.Remove, "Remove this feature from the preset.");
        private static readonly GUIContent SettingsLabel = new("Profile");

        private Action _drawFixAll;

        protected override void OnEnable()
        {
            base.OnEnable();
            _drawFixAll = DrawFixAll;
        }

        /// <summary>The setup check, refreshed in <see cref="OnRefresh" />.</summary>
        private EmbodimentSetupReport _report;

        protected override string HeaderTitle => "Embodiment Preset";
        protected override string HeaderSubtitle => "Settings for every feature";
        protected override ConvaiSetupTone Tone => EmbodimentSetupReport.Tone;
        protected override ConvaiChipFacts? ChipFacts => SetupFacts(true, _report.WorstSeverity);

        /// <summary>
        ///     Re-evaluates the preset. Runs before any drawing, so the header status and every
        ///     section below it read one consistent evaluation.
        /// </summary>
        protected override void OnRefresh() => _report = EmbodimentPresetTroubleshooter.Evaluate(Profile);

        protected override string Purpose =>
            "Hands one set of settings to each of the character's features in a single step. Every " +
            "feature also works on its own, so a preset is a convenience, not a requirement.";

        protected override void DrawProfileInspector()
        {
            DrawSection(SectionIdentity, "Identity", ConvaiEditorGlyphs.Content, () =>
            {
                DrawProperty("presetId", "Preset ID");
                DrawProperty("description", "Description");
            });

            DrawSection(SectionSlots, "Features", ConvaiEditorGlyphs.Routing, DrawFeatureRows);

            DrawSetupCheck(_report.Findings, _drawFixAll);
        }

        // ── feature rows ────────────────────────────────────────────────────────────

        private void DrawFeatureRows()
        {
            SerializedProperty slots = Find("profileSlots");
            if (slots == null || !slots.isArray)
            {
                ConvaiEditorTheme.WarningBox("Missing Data", "This preset asset has no feature list to edit.");
                return;
            }

            string[] ids = EmbodimentModuleCatalog.ModuleIdsInDisplayOrder();
            string[] names = EmbodimentModuleCatalog.DisplayNamesInDisplayOrder();

            if (ids.Length == 0)
            {
                ConvaiEditorTheme.WarningBox(
                    "No Features Found",
                    "No Convai character features are present in this project, so there is nothing to " +
                    "configure. Check that the Convai package compiled.");
                return;
            }

            for (int i = 0; i < slots.arraySize; i++)
            {
                SerializedProperty slot = slots.GetArrayElementAtIndex(i);
                SerializedProperty moduleId = slot.FindPropertyRelative("moduleId");
                SerializedProperty profile = slot.FindPropertyRelative("profile");
                if (moduleId == null || profile == null) continue;

                if (DrawFeatureRow(slots, i, moduleId, profile, ids, names)) return;
            }

            GUILayout.Space(ConvaiEditorTheme.SpaceXS);
            switch (ConvaiEditorTheme.GhostButtonRow(
                        AddFeatureButton, slots.arraySize > 0 ? RemoveLastButton : null))
            {
                case 0:
                    AddFirstUnusedFeature(slots, ids);
                    break;
                case 1:
                    slots.arraySize--;
                    break;
            }
        }

        /// <summary>Draws one feature row. Returns <c>true</c> when the row was deleted.</summary>
        private bool DrawFeatureRow(
            SerializedProperty slots,
            int index,
            SerializedProperty moduleId,
            SerializedProperty profile,
            string[] ids,
            string[] names)
        {
            using (ConvaiEditorTheme.PanelScope())
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    int current = Array.IndexOf(ids, moduleId.stringValue);

                    // An id that is not in the catalog is shown as-is rather than silently snapped to
                    // the first entry — a user's own feature is legitimate, and quietly rewriting
                    // their data would be worse than showing it.
                    if (current < 0)
                    {
                        EditorGUILayout.LabelField(
                            new GUIContent($"Unknown: {moduleId.stringValue}",
                                "This id does not match any Convai feature in the project."),
                            ConvaiEditorTheme.CardTitle);
                    }
                    else
                    {
                        int picked = EditorGUILayout.Popup("Feature", current, names);
                        if (picked != current && picked >= 0 && picked < ids.Length)
                            moduleId.stringValue = ids[picked];
                    }

                    Rect remove = GUILayoutUtility.GetRect(
                        22f, EditorGUIUtility.singleLineHeight, GUILayout.Width(22f));
                    if (ConvaiEditorTheme.IconButton(remove, RemoveFeatureButton))
                    {
                        slots.DeleteArrayElementAtIndex(index);
                        return true;
                    }
                }

                DrawSettingsPicker(moduleId.stringValue, profile);

                if (EmbodimentModuleCatalog.TryGet(moduleId.stringValue, out EmbodimentModuleDescriptor module)
                    && !string.IsNullOrEmpty(module.Description))
                {
                    // Wrapped: a one-line label cut the sentence off at the Inspector's edge.
                    ConvaiEditorTheme.WrappedLabel(module.Description, ConvaiEditorTheme.CaptionWrapped);
                }
            }

            return false;
        }

        /// <summary>Draws the settings slot, filtered to the profile type the feature declares.</summary>
        private void DrawSettingsPicker(string moduleId, SerializedProperty profile)
        {
            if (!EmbodimentModuleCatalog.TryGet(moduleId, out EmbodimentModuleDescriptor module)
                || module.ProfileType == null)
            {
                EditorGUILayout.PropertyField(profile, SettingsLabel);
                return;
            }

            var label = new GUIContent(
                "Profile",
                $"Only {ObjectNames.NicifyVariableName(module.ProfileType.Name)} assets can go here. " +
                "Leave empty to use the feature's built-in defaults.");

            UnityEngine.Object picked = EditorGUILayout.ObjectField(
                label, profile.objectReferenceValue, module.ProfileType, false);

            if (picked != profile.objectReferenceValue)
                profile.objectReferenceValue = picked;
        }

        private void AddFirstUnusedFeature(SerializedProperty slots, string[] ids)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < slots.arraySize; i++)
            {
                SerializedProperty existing = slots.GetArrayElementAtIndex(i).FindPropertyRelative("moduleId");
                if (existing != null) used.Add(existing.stringValue);
            }

            string next = null;
            for (int i = 0; i < ids.Length; i++)
            {
                if (used.Contains(ids[i])) continue;
                next = ids[i];
                break;
            }

            slots.arraySize++;
            SerializedProperty added = slots.GetArrayElementAtIndex(slots.arraySize - 1);
            SerializedProperty addedId = added.FindPropertyRelative("moduleId");
            SerializedProperty addedProfile = added.FindPropertyRelative("profile");

            // With every feature already listed there is nothing sensible to default to, so the new
            // row starts on the first feature and the duplicate check says so.
            if (addedId != null) addedId.stringValue = next ?? ids[0];
            if (addedProfile != null) addedProfile.objectReferenceValue = null;
        }

        // ── findings ────────────────────────────────────────────────────────────────

        /// <summary>Applies all available repairs after the draw pass, then refreshes the report.</summary>
        private void DrawFixAll()
        {
            EmbodimentSetupReport report = _report;
            if (!report.HasFixes) return;

            GUILayout.Space(ConvaiEditorTheme.SpaceXS);
            if (!ConvaiEditorTheme.PrimaryButtonLayout(FixAllButton(report))) return;
            EditorApplication.delayCall += () =>
            {
                if (!this || !target) return;
                EmbodimentPresetTroubleshooter.ApplyAllFixes(report);
                ConvaiSetupHealthRegistry.Invalidate();
                InvalidateRefresh();
                Repaint();
            };
        }

        /// <summary>Reused "Fix All (N)" content; the count comes from the report.</summary>
        private static readonly GUIContent FixAllScratch = new();

        private static GUIContent FixAllButton(in EmbodimentSetupReport report)
        {
            FixAllScratch.text = $"Fix All ({report.FixableCount})";
            return FixAllScratch;
        }
    }
}
