using System;
using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.UI
{
    /// <summary>
    ///     The shell of a Convai feature window that works on one character at a time and has modes:
    ///     the scene's targets and the selection rule, each target's status, the character list on
    ///     the left, the mode area under the mode bar, and the no-target, blocking and offline
    ///     states. Modes themselves come from <see cref="ConvaiModeEditorWindow{TMode}" />. The window
    ///     supplies its strings, its mode tabs, a target's status and the mode bodies.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Targets come from one cached scene scan, refreshed through
    ///         <see cref="ConvaiEditorRefreshTimer" /> and on every hierarchy change, never per pass.
    ///         Statuses and the hero chip are rebuilt on the same refresh, so a pass only reads them.
    ///     </para>
    ///     <para>
    ///         Which target is shown follows <see cref="ConvaiEditorTargetSelection" />, against the
    ///         scanned targets, so a prefab asset or anything else the scan did not return is never
    ///         picked. A list card click is applied at the start of the next Layout, before refreshing
    ///         caches, so Layout and Repaint use the same target and cached state.
    ///     </para>
    ///     <para>
    ///         An undo or redo, a changed control or a consumed click in the mode area marks the
    ///         cached state stale, so a Fix button or an undone edit shows its result on the next
    ///         pass rather than half a second later.
    ///     </para>
    /// </remarks>
    /// <typeparam name="TMode">
    ///     The window's mode enum. Its values must run 0, 1, 2… in mode-bar tab order, so the tab
    ///     index the bar returns is the mode itself.
    /// </typeparam>
    /// <typeparam name="TTarget">The component the window works on, one per character.</typeparam>
    internal abstract class ConvaiFeatureEditorWindow<TMode, TTarget> : ConvaiModeEditorWindow<TMode>
        where TMode : struct, Enum
        where TTarget : Component
    {
        private const float TargetListWidth = 220f;

        /// <summary>Width of the line between the list pane and the mode area.</summary>
        private const float DividerWidth = 1f;

        /// <summary>The window's target, kept across domain reloads so it survives as the previous target.</summary>
        [SerializeField] private Component _target;

        [SerializeField] private ConvaiEditorCharacterChooser<TTarget> _chooser = new();
        private string[] _hints = Array.Empty<string>();
        protected virtual ConvaiCharacterChooserKind ChooserKind => ConvaiCharacterChooserKind.ListPane;
        protected sealed override bool HasHeroRow => ChooserKind == ConvaiCharacterChooserKind.HeaderPicker;
        protected sealed override void DrawHeroRow(Rect row) => _chooser.DrawHeaderPicker(row);
        private ConvaiEditorChip[] _statuses = Array.Empty<ConvaiEditorChip>();

        private readonly GUIContent _heroChip = new();
        private Color _heroChipTint;

        /// <summary><see cref="DrawOfflineActions" /> as a delegate, made once rather than every pass.</summary>
        private Action _drawOfflineActions;

        private Action _drawModeBody;

        /// <summary>The target the window shows. Null when none is picked or it was destroyed.</summary>
        protected TTarget Target => _chooser.Target;

        /// <summary>The scene's targets as of the last refresh.</summary>
        protected IReadOnlyList<TTarget> Targets => _chooser.Targets;

        /// <summary>Headline of the list pane's block when the scene has no targets.</summary>
        protected abstract string NoTargetsTitle { get; }

        /// <summary>The sentence under <see cref="NoTargetsTitle" />.</summary>
        protected abstract string NoTargetsBody { get; }

        /// <summary>
        ///     Shown in place of a live mode's body while the Editor is not playing: the sentence under
        ///     the "Not Running" headline of <see cref="ConvaiEditorTheme.NotRunningState" />.
        /// </summary>
        protected virtual string OfflineMessage => "Enter Play Mode to see live values.";

        /// <summary>
        ///     Hover help on a list card with <paramref name="status" />, saying where to go about it;
        ///     null for none. Compare <paramref name="status" />'s <see cref="ConvaiEditorChip.Content" />
        ///     with a <see cref="ConvaiEditorChips" /> entry's.
        /// </summary>
        protected virtual string CardHint(ConvaiEditorChip status) => null;

        /// <summary>
        ///     Whether the base draws the character list pane. A window with its own picker turns it
        ///     off and still gets the selection rule and the cached state.
        /// </summary>
        private bool ShowsTargetList => ChooserKind == ConvaiCharacterChooserKind.ListPane;

        /// <summary>
        ///     Whether the window follows the Hierarchy selection to another target. A mode that uses
        ///     the selection for something else (adding it as a look target) turns it off while open.
        /// </summary>
        protected virtual bool FollowsSelection => true;

        protected sealed override bool UsesPaddedScrollBody => false;

        /// <summary>
        ///     The width a mode body has: the window less the list pane and its divider, and less
        ///     the gutters and the room a vertical scrollbar takes, when those are shown. A body laid
        ///     out no wider than this never scrolls sideways.
        /// </summary>
        protected float ModeBodyWidth => ConvaiEditorFrame.BodyColumnWidth(AreaWidth, LayoutOf(Mode),
            GUI.skin.verticalScrollbar.fixedWidth + GUI.skin.verticalScrollbar.margin.horizontal);

        private float AreaWidth => position.width - (ShowsTargetList ? TargetListWidth + DividerWidth : 0f);

        protected override GUIContent HeroChip => Target != null ? _heroChip : null;

        protected override Color HeroChipTint => _heroChipTint;

        protected override bool IsLiveContent =>
            EditorApplication.isPlaying && Target != null && IsLiveMode(Mode);

        /// <summary>The target's setup status. Called on refresh only, once per target.</summary>
        protected abstract ConvaiEditorChip StatusOf(TTarget target);

        /// <summary>
        ///     Whether <paramref name="mode" /> shows live data. Out of Play mode the base draws the
        ///     "Not Running" state with <see cref="OfflineMessage" /> in its place; in Play mode the
        ///     frame repaints it on the live interval.
        /// </summary>
        protected virtual bool IsLiveMode(TMode mode) => false;

        /// <summary>Draws the current mode. Only called with a live <see cref="Target" />.</summary>
        protected abstract void DrawModeBody();

        protected virtual ConvaiSetupTone Tone => ConvaiSetupTone.Required;
        protected Action TargetsRechecked { get; private set; }

        /// <summary>Draws the Setup tab. The setup callback defers its own writes and refreshes after applying them.</summary>
        protected void DrawSetupBody(IReadOnlyList<ConvaiSetupFinding> checks, IReadOnlyList<ConvaiSetupFinding> findings,
            bool configured, string blockerConsequence, GUIContent setUpButton = null, Action setUp = null,
            Action drawSetUpOptions = null)
        {
            if (ConvaiEditorSections.Begin(StateOwner, ConvaiSetupChecklist.SectionId, ConvaiSetupChecklist.Title,
                    ConvaiEditorGlyphs.Validation, accent: ConvaiSetupChecklist.Accent(checks, Tone),
                    summary: ConvaiSetupChecklist.Summary(checks, Tone)))
            {
                try
                {
                    using var body = ConvaiEditorSections.Body();
                    var press = ConvaiSetupChecklist.DrawRows(checks, Tone, setUpResolvesWarnings: setUp != null);
                    if (press.HasCommand) ConvaiSetupChecklist.RunLater(press, TargetsRechecked);
                    ConvaiSetupChecklist.DrawVerdict(checks, blockerConsequence);
                    if (setUp != null)
                    {
                        drawSetUpOptions?.Invoke();
                        bool blocked = ConvaiSetupStatus.Worst(checks) == ConvaiModuleFindingSeverity.Error;
                        using (new EditorGUI.DisabledScope(configured || blocked))
                            if (ConvaiEditorTheme.PrimaryButtonLayout(setUpButton)) setUp();
                    }
                }
                finally { ConvaiEditorSections.End(); }
            }

            if (!configured || !ConvaiSetupChecklist.HasIssue(findings)) return;
            if (!ConvaiEditorSections.Begin(StateOwner, "Findings", "Findings", ConvaiEditorGlyphs.Discovery)) return;
            try
            {
                using var body = ConvaiEditorSections.Body();
                var press = ConvaiSetupChecklist.DrawRows(findings, Tone, issuesOnly: true);
                if (press.HasCommand) ConvaiSetupChecklist.RunLater(press, TargetsRechecked);
            }
            finally { ConvaiEditorSections.End(); }
        }

        /// <summary>
        ///     For a state in which the window cannot show modes at all (an Actions character with
        ///     nothing to configure until Actions are enabled, or a window whose no-character state
        ///     fills the whole area): draws that state where the mode bar and the mode body would be,
        ///     and returns true; the base then draws neither. Called every pass, with or without a
        ///     <see cref="Target" />. Answer from state cached on refresh, so the Layout and Repaint
        ///     passes agree.
        /// </summary>
        protected virtual bool DrawBlockingState() => false;

        /// <summary>
        ///     Drawn in place of the mode body, under the mode bar, while no target is picked: the
        ///     kit's window-sized empty state. Override for a window whose no-target state offers an
        ///     action.
        /// </summary>
        protected virtual void DrawNoTargetState() =>
            _chooser.DrawNoCharacterState(NoTargetsTitle, NoTargetsBody);

        /// <summary>
        ///     Draws under the "Not Running" state of a live mode outside Play Mode, for an action
        ///     that still makes sense there, such as a link to another window. Drawn centred under
        ///     the state's sentence, so draw controls sized to their content, such as
        ///     <see cref="ConvaiEditorTheme.GhostButtonInline" />.
        /// </summary>
        protected virtual void DrawOfflineActions()
        {
        }

        /// <summary>
        ///     Rebuilds caches that belong to <see cref="Target" />. Runs on every refresh and after
        ///     every target change, before <see cref="StatusOf" />, so statuses can read them.
        /// </summary>
        protected virtual void RefreshTarget()
        {
        }

        /// <summary>Runs after <see cref="Target" /> changes, before the refresh that follows.</summary>
        protected virtual void OnTargetChanged()
        {
        }

        /// <summary>
        ///     Runs on every Editor selection change, after the base has followed it (or not, when
        ///     <see cref="FollowsSelection" /> is off).
        /// </summary>
        protected virtual void OnSelectionChanged()
        {
        }

        /// <summary>
        ///     Opens the window of type <typeparamref name="TWindow" /> already targeting
        ///     <paramref name="target" /> (when not null), in <paramref name="mode" />.
        /// </summary>
        protected static TWindow OpenFor<TWindow>(TTarget target, TMode mode)
            where TWindow : ConvaiFeatureEditorWindow<TMode, TTarget>
        {
            TWindow window = GetConvaiWindow<TWindow>();
            if (target != null) window.SetTarget(target);
            window.SetMode(mode);
            window.Show();
            window.Focus();
            return window;
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            TargetsRechecked = () => { if (this) InvalidateTargets(); };
            _chooser ??= new ConvaiEditorCharacterChooser<TTarget>();
            if (ChooserKind == ConvaiCharacterChooserKind.ListPane) _chooser.EnableListPane(this, HandleTargetChanged);
            else _chooser.EnableHeaderPicker(this, HandleTargetChanged, StateOwner, false, false);
            if (_target != null) _chooser.SetTarget(_target as TTarget);
            Selection.selectionChanged += HandleSelectionChanged;
            EditorApplication.hierarchyChanged += HandleHierarchyChanged;
            Undo.undoRedoPerformed += InvalidateTargets;
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            Selection.selectionChanged -= HandleSelectionChanged;
            EditorApplication.hierarchyChanged -= HandleHierarchyChanged;
            Undo.undoRedoPerformed -= InvalidateTargets;
        }

        /// <summary>
        ///     Makes <paramref name="target" /> the window's target and invalidates its caches. Call it
        ///     outside a draw pass; chooser clicks wait for the next Layout, which refreshes the
        ///     caches before reserving any controls.
        /// </summary>
        protected void SetTarget(TTarget target)
        {
            _chooser.SetTarget(target);
        }

        /// <summary>Marks the targets and their statuses stale, so the next pass rebuilds them.</summary>
        protected void InvalidateTargets()
        {
            _chooser.Invalidate();
            Repaint();
        }

        protected override void RefreshIfDue()
        {
            if (_chooser.RefreshIfDue()) Refresh();
        }

        protected sealed override void DrawBody()
        {
            using (new EditorGUILayout.HorizontalScope(GUILayout.ExpandHeight(true)))
            {
                if (ShowsTargetList)
                {
                    _chooser.DrawListPane(_statuses, _hints, NoTargetsTitle, NoTargetsBody);
                    DrawVerticalDivider();
                }

                using (new EditorGUILayout.VerticalScope(GUILayout.ExpandHeight(true)))
                {
                    EventType eventType = Event.current.type;
                    bool changedBefore = GUI.changed;
                    GUI.changed = false;

                    if (!DrawBlockingState())
                    {
                        DrawModeBar();
                        if (Target == null) DrawNoTargetState();
                        else if (IsLiveMode(Mode) && !EditorApplication.isPlaying)
                            ConvaiEditorTheme.NotRunningState(OfflineMessage, _drawOfflineActions ??= DrawOfflineActions);
                        else DrawModeArea(AreaWidth, _drawModeBody ??= DrawModeBody);
                    }

                    // Findings and statuses refresh on a throttle; an edit or a Fix button in the
                    // mode area must not leave them stale until the mouse next moves. A scroll
                    // wheel consumes its event too, and changes nothing.
                    if (GUI.changed || (IsInteraction(eventType) && Event.current.type == EventType.Used))
                        InvalidateTargets();
                    GUI.changed |= changedBefore;
                }
            }
        }

        private static bool IsInteraction(EventType type) =>
            type == EventType.MouseDown || type == EventType.MouseUp || type == EventType.KeyDown ||
            type == EventType.ExecuteCommand || type == EventType.DragPerform;

        private static void DrawVerticalDivider()
        {
            Rect divider = GUILayoutUtility.GetRect(
                DividerWidth, DividerWidth, GUILayout.Width(DividerWidth), GUILayout.ExpandHeight(true));
            ConvaiEditorTheme.Fill(divider, ConvaiEditorTheme.Divider);
        }

        /// <summary>
        ///     Rescans the scene, applies the opening pick when it is still due or the target is
        ///     gone, then rebuilds the target's caches, every status and the hero chip.
        /// </summary>
        private void Refresh()
        {
            RefreshTarget();

            if (_statuses.Length != Targets.Count)
            {
                _statuses = new ConvaiEditorChip[Targets.Count];
                _hints = new string[Targets.Count];
            }

            ConvaiEditorChip? current = null;
            for (int i = 0; i < Targets.Count; i++)
            {
                if (Targets[i] == null) continue;
                _statuses[i] = StatusOf(Targets[i]);
                _hints[i] = CardHint(_statuses[i]);
                if (Targets[i] == Target) current = _statuses[i];
            }

            if (Target == null) return;

            ConvaiEditorChip status = current ?? StatusOf(Target);
            // A window with its own picker already shows the name beside the chip.
            _heroChip.text = ShowsTargetList ? $"{Target.name} — {status.Content.text}" : status.Content.text;
            _heroChipTint = status.Tint;
        }

        private void HandleTargetChanged()
        {
            _target = _chooser.Target;
            OnTargetChanged();
            Repaint();
        }

        private void HandleSelectionChanged()
        {
            if (FollowsSelection) _chooser.FollowSelection();
            OnSelectionChanged();
        }

        private void HandleHierarchyChanged()
        {
            _chooser.Invalidate();
            Repaint();
        }
    }
}
