using System;
using System.Collections.Generic;
using System.Reflection;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Actions;
using Convai.Editor.UI;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Inspectors.Framework
{
    /// <summary>
    ///     Fallback Convai inspector for every <see cref="ConvaiActionExecutorBase" />-derived
    ///     component, shipped or user-authored : "Action Behavior" header
    ///     with a purpose line from <see cref="ConvaiActionArchetypeAttribute" /> when present, a
    ///     binding status block (which of the owning character's actions run this behavior, or a
    ///     friendly "not used yet" hint), an inline required-peer check with a one-click add fix, the
    ///     component's own fields through the framework renderer, and a link to the Actions Editor.
    ///     Specialized per-executor editors can still shadow this one for a concrete type.
    /// </summary>
    /// <remarks>
    ///     Binding state is cached and refreshed in the template's throttled refresh, at once after
    ///     <see cref="EditorApplication.hierarchyChanged" /> and the add-component fix — never per
    ///     repaint.
    /// </remarks>
    [CustomEditor(typeof(ConvaiActionExecutorBase), true)]
    [CanEditMultipleObjects]
    internal sealed class ConvaiActionExecutorInspector : ConvaiInspectorEditor
    {
        private const string SubtitleText = "What an action does";
        private const string UsedBySectionId = "UsedBy";
        private const string TargetRequirementTitle = "Target Requirement";
        private const string GenericPurpose =
            "Does something in the scene when one of this Convai Character's actions runs it. " +
            "Connect it to an action in the Actions Editor.";

        private static readonly GUIContent UsedByTitle = new(
            "Used By Actions",
            "The actions on this Convai Character that run this behavior when the character is asked to perform them.");

        private static readonly GUIContent NotUsedBody = new(
            "Not used by any action yet. Open the Actions Editor to connect this behavior to an action " +
            "this Convai Character can perform.");

        private static readonly GUIContent NoCharacterBody = new(
            "This component is not under a Convai Character with Convai Actions yet, so no " +
            "action can run it. Add it to a character's hierarchy, then connect it in the Actions Editor.");

        private static readonly GUIContent OpenActionsEditorButton = new(
            "Open Actions Editor",
            "Open the Convai Actions Editor to author this character's actions and connect them to scene behaviors.");

        private static readonly GUIContent MultiEditNote = new(
            "Select a single component to see which actions use it.");

        private ConvaiActionConfigSource _source;
        private readonly List<GUIContent> _boundActionChips = new();
        private string _title;
        private string _purpose;
        private Type _peerType;
        private bool _peerMissing;
        private string _peerTitle;
        private string _peerMessage;
        private string _addPeerButton;
        private Type _targetRequirementType;
        private string _targetRequirementMessage;

        protected override string Title => _title ?? base.Title;

        protected override string Subtitle => SubtitleText;

        protected override string Purpose => _purpose;

        /// <summary>Ready while an action runs this behavior, Not Set Up until one does; none for a multi-selection.</summary>
        protected override ConvaiChipFacts? ChipFacts => targets.Length == 1
            ? SetupFacts(_boundActionChips.Count > 0, ConvaiModuleFindingSeverity.Ok)
            : null;

        protected override void OnEnable()
        {
            var archetype = target != null
                ? target.GetType().GetCustomAttribute<ConvaiActionArchetypeAttribute>()
                : null;
            _title = string.IsNullOrWhiteSpace(archetype?.DisplayName) ? null : archetype.DisplayName;
            _purpose = string.IsNullOrWhiteSpace(archetype?.Description) ? GenericPurpose : archetype.Description;

            base.OnEnable();

            EditorApplication.hierarchyChanged += MarkBindingsDirty;
        }

        protected override void OnDisable()
        {
            EditorApplication.hierarchyChanged -= MarkBindingsDirty;
            base.OnDisable();
        }

        private void MarkBindingsDirty()
        {
            InvalidateRefresh();
            Repaint();
        }

        protected override void OnRefresh() => RefreshBindings();

        /// <summary>Which actions use this behavior, then the component's own fields.</summary>
        protected override void DrawBody()
        {
            DrawSection(UsedBySectionId, UsedByTitle, Glyphs.Command, DrawUsedBy);
            DrawGeneratedSections();
        }

        /// <summary>The link to the Actions Editor, last in Play Mode too.</summary>
        protected override void DrawFooter()
        {
            // A multi-selection has no one character to open the editor on.
            if (targets.Length != 1)
                return;

            GUILayout.Space(Theme.SpaceS);
            if (Theme.GhostButtonLayout(OpenActionsEditorButton))
            {
                if (_source != null)
                    ConvaiActionsEditorWindow.ShowFor(_source);
                else
                    ConvaiActionsEditorWindow.Open();
            }
        }

        private void DrawUsedBy()
        {
            if (targets.Length != 1)
            {
                Theme.WrappedLabel(MultiEditNote, Theme.MutedWrapped);
                return;
            }

            if (_boundActionChips.Count > 0)
                DrawActionChips();
            else
                Theme.WrappedLabel(_source != null ? NotUsedBody : NoCharacterBody, Theme.MutedWrapped);

            DrawPeerRequirement();
            DrawTargetRequirement();
        }

        private void DrawActionChips()
        {
            float available = Mathf.Max(120f, EditorGUIUtility.currentViewWidth - 64f);
            float used = 0f;

            EditorGUILayout.BeginHorizontal();
            for (int i = 0; i < _boundActionChips.Count; i++)
            {
                GUIContent chip = _boundActionChips[i];
                float width = Theme.PillWidth(chip) + 6f;
                if (used > 0f && used + width > available)
                {
                    GUILayout.FlexibleSpace();
                    EditorGUILayout.EndHorizontal();
                    GUILayout.Space(Theme.SpaceXS);
                    EditorGUILayout.BeginHorizontal();
                    used = 0f;
                }

                Rect rect = GUILayoutUtility.GetRect(width, 20f, GUILayout.Width(width));
                Theme.Pill(rect, chip, Theme.Accent);
                GUILayout.Space(Theme.SpaceXS);
                used += width + 4f;
            }

            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        private void DrawPeerRequirement()
        {
            if (!_peerMissing || _peerType == null)
                return;

            Theme.WarningBox(_peerTitle, _peerMessage, _addPeerButton, AddPeer);
        }

        private void AddPeer()
        {
            Undo.AddComponent(((Component)target).gameObject, _peerType);
            InvalidateRefresh();
        }

        /// <summary>
        ///     Explanation-only notice for <see cref="ConvaiActionArchetypeAttribute.RequiredTargetComponent" />:
        ///     unlike <see cref="DrawPeerRequirement" />, there is nothing to add a component to from
        ///     here — the requirement is on whatever object this action ends up pointed at, not on
        ///     this character. The wording is deliberately worded around "targets"/"objects" rather
        ///     than "the character" so the two notices can never be mistaken for each other.
        /// </summary>
        private void DrawTargetRequirement()
        {
            if (_targetRequirementType == null)
                return;

            Theme.InfoBox(TargetRequirementTitle, _targetRequirementMessage);
        }

        private void RefreshBindings()
        {
            _boundActionChips.Clear();
            _source = null;
            _peerMissing = false;
            _targetRequirementType = null;

            if (targets.Length != 1 || target == null)
                return;

            var component = (ConvaiActionExecutorBase)target;
            Type componentType = component.GetType();
            _source = component.GetComponentInParent<ConvaiActionConfigSource>(true);

            if (_source != null)
            {
                IReadOnlyList<ConvaiActionDefinition> definitions = _source.GetEffectiveDefinitions();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < definitions.Count; i++)
                {
                    ConvaiActionDefinition definition = definitions[i];
                    if (definition == null || string.IsNullOrWhiteSpace(definition.ActionName))
                        continue;

                    if (!ReferenceEquals(definition.Executor, component) || !seen.Add(definition.ActionName))
                        continue;

                    _boundActionChips.Add(new GUIContent(
                        definition.ActionName,
                        "This action runs this behavior. Click Open Actions Editor to edit it."));
                }
            }

            RefreshPeerRequirement(component, componentType);
            RefreshTargetRequirement(componentType);
        }

        private void RefreshPeerRequirement(Component component, Type componentType)
        {
            _peerType = ConvaiActionArchetypeCatalog.FindByExecutorType(componentType)?.RequiredPeerHint;
            if (_peerType == null)
                return;

            bool present = component.GetComponentInParent(_peerType, true) != null ||
                           component.GetComponentInChildren(_peerType, true) != null;
            _peerMissing = !present;
            if (!_peerMissing)
                return;

            string niceName = ConvaiComponentDisplayName.For(_peerType);
            _peerTitle = $"Missing {niceName}";
            _peerMessage = $"This behavior needs a {niceName} component on the character to run.";
            _addPeerButton = $"Add {niceName}";
        }

        /// <summary>
        ///     Resolves <see cref="ConvaiActionArchetypeAttribute.RequiredTargetComponent" /> for the
        ///     unconditional explanation notice <see cref="DrawTargetRequirement" /> renders. Unlike
        ///     <see cref="RefreshPeerRequirement" /> this never checks presence/absence — this
        ///     component has no specific resolved target to check at authoring time, only the
        ///     archetype's declared requirement.
        /// </summary>
        private void RefreshTargetRequirement(Type componentType)
        {
            _targetRequirementType =
                ConvaiActionArchetypeCatalog.FindByExecutorType(componentType)?.RequiredTargetComponent;
            if (_targetRequirementType == null)
                return;

            string niceName = ConvaiComponentDisplayName.For(_targetRequirementType);
            _targetRequirementMessage =
                $"Objects this action targets need a {niceName} component.\n" +
                "Select the object this action points at in the scene to add it there.";
        }
    }
}
