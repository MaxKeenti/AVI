using System;
using System.Collections.Generic;
using Convai.Domain.Logging;
using Convai.Editor.AI;
using Convai.Editor.UI;
using Convai.Editor.Utilities;
using Convai.Editor.Settings;
using Convai.Editor.Settings.Services;
using Convai.Runtime.Components;
using Convai.Runtime.Logging;
using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Diagnostics
{
    /// <summary>
    ///     The one place a Convai finding is read: what is stopping a character from working, module
    ///     by module, with the fix beside each one.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Why one window and not a panel per inspector.</b> Authoring already lives in windows
    ///         in this SDK — the Convai Actions inspector says so in its own copy ("Open the
    ///         Actions Editor to change anything"). Diagnosis follows the same shape: the Inspector
    ///         shows the count, this window holds the account. The alternative renders findings twice,
    ///         and the Inspector's column is the narrow one — a message written to fit 260 pixels is
    ///         the message that stops explaining and starts abbreviating, which is how the dead-end
    ///         status chips this window exists to fix were born in the first place.
    ///     </para>
    ///     <para>
    ///         <b>What the window owes the user for taking them out of the Inspector.</b> It arrives
    ///         with the character already selected, expanded and scrolled to whatever they clicked; it
    ///         is one reused instance that never steals focus; every finding can send them back to the
    ///         exact object it is about; and opened cold from the menu it still works, listing every
    ///         Convai Character in the scene. Those five obligations are the difference between a
    ///         destination and a detour.
    ///     </para>
    ///     <para>
    ///         <b>It diagnoses nothing itself.</b> Every finding comes from
    ///         <see cref="ConvaiSetupHealthRegistry" />, which is a projection of each module's own
    ///         check engine. This class is the view.
    ///     </para>
    /// </remarks>
    internal sealed class ConvaiTroubleshooterWindow : ConvaiEditorWindow
    {
        #region Cached content

        private const string Title = "Troubleshooter";

        private static readonly GUIContent Subtitle = new(
            "What is stopping this character from working");

        private static readonly GUIContent CharacterLabel = new(
            "Character", "The Convai Character being checked.");

        private static readonly GUIContent SceneModeButton = new(
            "This Scene", "Check every Convai Character in the open scene.");

        private static readonly GUIContent CharacterModeButton = new(
            "This Character", "Go back to checking one character.");

        private static readonly GUIContent RecheckButton = new(
            "Recheck", "Run every check again now.");

        private const string CheckedFineTitle = "Checked And Fine";

        private const string NoCharacterTitle = "Pick A Convai Character";

        private const string NoCharacterBody =
            "Select a Convai Character in the Hierarchy, or drop one into the field above, and this " +
            "window will list anything that would stop it working.";

        private const string SceneEmptyTitle = "No Convai Characters";

        private static readonly string SceneEmptyBody =
            "This scene has no Convai Characters yet. Select a character's GameObject and use " +
            ConvaiEditorMenu.AddComponentPath(typeof(ConvaiCharacter)) + ", then come back.";

        private static readonly string NothingToCheckMessage =
            "No Convai feature reported anything about this character. That usually means " +
            "the character has only just been created — open " + ConvaiEditorMenu.InText(ConvaiEditorMenu.Home) +
            " to finish setting it up.";

        private const string FixSummaryTitle = "Fix Everything That Can Be Fixed";

        private const string FixAllConfirmTitle = "Apply All Fixes?";

        #endregion

        #region State

        private const string HostId = "ConvaiTroubleshooterWindow";
        private const string CheckedFineSectionId = "CheckedAndFine";

        [SerializeField] private ConvaiEditorCharacterChooser<ConvaiCharacter> _chooser = new();
        private GameObject _character => _chooser.Target != null ? _chooser.Target.gameObject : null;
        private ConvaiSetupHealthSnapshot _snapshot = ConvaiSetupHealthSnapshot.Empty;

        /// <summary>
        ///     The report as it is drawn — every string composed once, when the report changed.
        /// </summary>
        private ConvaiTroubleshooterView _view = ConvaiTroubleshooterView.Empty;

        /// <summary>Scene-mode rows, and the throttle that keeps the scene sweep off the draw path.</summary>
        private IReadOnlyList<ConvaiTroubleshooterSceneRow> _sceneRows;

        private ConvaiEditorRefreshTimer _sceneTimer;

        /// <summary>
        ///     A character the user picked from the scene list or the hero field, switched to after
        ///     the pass. The flag says a pick happened, because picking None is a pick too.
        /// </summary>
        private GameObject _pendingCharacter;
        private bool _hasPendingCharacter;

        /// <summary>The hero's scene/character toggle, applied after the pass.</summary>
        private bool _pendingModeToggle;
        private bool _sceneMode;

        private string _focusFindingId;

        /// <summary>Highlights the deep-linked finding on arrival; the frame repaints while it runs.</summary>
        private ConvaiEditorFlashTimer _flash;

        private string _fixSummary;

        /// <summary>
        ///     What the user pressed this pass, executed once the layout is over.
        /// </summary>
        /// <remarks>
        ///     Running a fix from inside the draw call mutates the scene the pass is measuring, so the
        ///     Repaint event lays out against content the Layout event never saw. Deferring is not
        ///     tidiness — it is the difference between a window that reports and one that corrupts its
        ///     own layout the moment anything is fixed.
        /// </remarks>
        private ConvaiFindingCommand _pending;

        /// <summary>A per-capability Fix These the user pressed, deferred for the same reason.</summary>
        private ConvaiSetupHealthResult _pendingBatch;

        #endregion

        #region Frame

        protected override string WindowTitle => Title;

        protected override GUIContent HeroSubtitle => Subtitle;

        protected override GUIContent HeroChip => _sceneMode || _character == null ? null : _view.Chip;

        protected override Color HeroChipTint => _view.ChipTint;

        /// <summary>Room for the character field and the scene toggle, drawn in <see cref="DrawHeroRow" />.</summary>
        protected override bool HasHeroRow => true;

        protected override Vector2 WindowMinSize => new(520f, 380f);

        protected override bool HasFooter => !_sceneMode && _character != null;

        /// <summary>
        ///     The flash is the only thing on this window that changes without input. The frame
        ///     repaints once more when it ends, which draws the row without its outline.
        /// </summary>
        protected override bool IsLiveContent => _focusFindingId != null && _flash.IsRunning;

        #endregion

        #region Entry points

        /// <summary>
        ///     Opens the window on the selected character when it is one in the open scenes; a
        ///     selected prefab asset or a light leaves the window on its current character.
        /// </summary>
        [MenuItem(ConvaiEditorMenu.Troubleshooter, false, ConvaiEditorMenu.TroubleshooterPriority)]
        internal static void Open() => ShowFor((GameObject)null);

        /// <summary>
        ///     Opens the window on <paramref name="character" />, expanded and scrolled to
        ///     <paramref name="moduleId" /> and flashing <paramref name="findingId" /> when they are
        ///     given. This is what every status chip and issue tile in the SDK calls.
        /// </summary>
        /// <remarks>
        ///     Reuses the open window rather than creating a second one, and does not steal focus in
        ///     Play mode — a diagnostic surface that grabs the editor mid-test is worse than one that
        ///     waits its turn.
        /// </remarks>
        internal static void ShowFor(GameObject character, string moduleId = null, string findingId = null)
        {
            ConvaiTroubleshooterWindow window =
                GetConvaiWindow<ConvaiTroubleshooterWindow>(focus: !EditorApplication.isPlaying);

            if (window._chooser.SetTargetFor(character)) window._sceneMode = false;

            window._focusFindingId = findingId;
            window._flash.Start();

            // A deep link always opens its module, whatever fold the user left it in: a user who
            // clicked a count must never land on a collapsed section.
            if (!string.IsNullOrEmpty(moduleId))
                ConvaiEditorSections.SetExpanded(HostId, moduleId, true);

            window._fixSummary = null;
            window.Evaluate();
            window.Show();
            window.Repaint();
        }

        /// <summary>Opens the window for the character owning <paramref name="component" />.</summary>
        internal static void ShowFor(Component component, string moduleId = null, string findingId = null) =>
            ShowFor(component != null ? component.gameObject : null, moduleId, findingId);

        #endregion

        private bool _credentialsChanged;

        protected override void OnDisable()
        {
            ApiKeyValidationService.SavedKeyChecked -= OnCredentialsChanged;
            ConvaiSettingsViewContext.CredentialsChangedAnywhere -= OnCredentialsChanged;
            EditorApplication.hierarchyChanged -= InvalidateChooser;
            Undo.undoRedoPerformed -= InvalidateChooser;
            base.OnDisable();
        }

        private void OnCredentialsChanged()
        {
            ConvaiSetupHealthRegistry.Invalidate();
            _credentialsChanged = true;
            Repaint();
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            _chooser ??= new ConvaiEditorCharacterChooser<ConvaiCharacter>();
            _chooser.EnableHeaderPicker(this, OnCharacterChanged, "Troubleshooter", true, false);
            EditorApplication.hierarchyChanged += InvalidateChooser;
            Undo.undoRedoPerformed += InvalidateChooser;
            ApiKeyValidationService.SavedKeyChecked += OnCredentialsChanged;
            ConvaiSettingsViewContext.CredentialsChangedAnywhere += OnCredentialsChanged;
            Evaluate();
        }

        /// <summary>
        ///     Follows the Hierarchy selection, because a user who selects a different character and
        ///     reads a report about the previous one has been told something false. Selecting
        ///     something that is not a character in the open scenes leaves the window where it was,
        ///     rather than emptying it every time the user clicks a light.
        /// </summary>
        private void InvalidateChooser() { _chooser.Invalidate(); Repaint(); }
        private void OnCharacterChanged()
        {
            _sceneMode = false;
            _fixSummary = null;
            ClearFocus();
            Evaluate();
            Repaint();
        }

        private void OnSelectionChange()
        {
            _chooser.FollowSelection();
        }

        /// <remarks>
        ///     The scene list is a full object sweep plus a report per character, so it is rebuilt
        ///     behind <see cref="ConvaiEditorRefreshTimer" /> here, never from a draw method.
        /// </remarks>
        protected override void RefreshIfDue()
        {
            _chooser.RefreshIfDue();

            if (_credentialsChanged && Event.current.type == EventType.Layout)
            {
                _credentialsChanged = false;
                Evaluate(force: true);
            }

            if (_sceneMode && _sceneTimer.ShouldRefresh(_sceneRows != null))
                _sceneRows = ConvaiTroubleshooterSceneRow.BuildAll();

            _view.RefreshFreshness(EditorApplication.timeSinceStartup);
        }

        protected override void DrawBody()
        {
            if (_sceneMode)
            {
                DrawSceneList();
                return;
            }

            if (_character == null)
            {
                _chooser.DrawNoCharacterState(SceneEmptyTitle, SceneEmptyBody);
                return;
            }

            if (_fixSummary != null)
                Theme.InfoBox(FixSummaryTitle, _fixSummary);

            DrawReport();
        }

        protected override void AfterPass()
        {
            base.AfterPass();
            ExecutePending();
        }

        /// <summary>
        ///     Carries out whatever the user pressed, now that nothing is mid-layout.
        /// </summary>
        private void ExecutePending()
        {
            if (_pendingModeToggle)
            {
                _pendingModeToggle = false;
                _sceneMode = !_sceneMode;
                _fixSummary = null;
                ClearFocus();
                Evaluate();
                Repaint();
                return;
            }

            if (_hasPendingCharacter)
            {
                _chooser.SetTargetFor(_pendingCharacter);
                _pendingCharacter = null;
                _hasPendingCharacter = false;
                _sceneMode = false;
                _fixSummary = null;
                ClearFocus();
                Evaluate();
                Repaint();
                return;
            }

            if (_pendingBatch != null)
            {
                ConvaiSetupHealthResult batch = _pendingBatch;
                _pendingBatch = null;
                RunFixes(CollectFixes(batch), batch.DisplayName);
                return;
            }

            if (!_pending.HasCommand)
                return;

            ConvaiFindingCommand command = _pending;
            _pending = default;

            switch (command.Kind)
            {
                case ConvaiFindingCommandKind.Fix:
                    RunFixes(new List<ConvaiSetupFinding> { command.Finding }, command.Finding.Title);
                    break;
                case ConvaiFindingCommandKind.Locate:
                    ShowMe(command.Finding);
                    break;
                case ConvaiFindingCommandKind.Open:
                    command.Finding.Open();
                    break;
                case ConvaiFindingCommandKind.Docs:
                    UnityEngine.Application.OpenURL(command.Finding.DocsUrl);
                    break;
            }
        }

        private void PickCharacter(GameObject character)
        {
            _pendingCharacter = character;
            _hasPendingCharacter = true;
        }

        #region Hero

        protected override void DrawHeroRow(Rect row)
        {
            const float modeWidth = 108f;
            var modeRect = new Rect(row.xMax - modeWidth, row.y, modeWidth, row.height);
            if (Theme.GhostButton(modeRect, _sceneMode ? CharacterModeButton : SceneModeButton)) _pendingModeToggle = true;
            if (!_sceneMode)
                _chooser.DrawHeaderPicker(new Rect(row.x, row.y, modeRect.x - row.x - Theme.SpaceM, row.height));
        }

        #endregion

        #region One character

        private void DrawReport()
        {
            IReadOnlyList<ConvaiTroubleshooterModuleView> modules = _view.Modules;
            if (modules.Count == 0)
            {
                Theme.InfoBox(
                    "Nothing To Check",
                    NothingToCheckMessage);
                return;
            }

            for (int i = 0; i < modules.Count; i++)
                DrawModule(modules[i]);

            DrawCheckedAndFine();
        }

        /// <summary>
        ///     One module's section. Opens by default while it has an issue and stays closed
        ///     otherwise, so a beginner with a broken character cannot miss it and everyone else meets
        ///     a quiet window. A deep link opens it through <see cref="ShowFor(GameObject,string,string)" />.
        /// </summary>
        /// <remarks>
        ///     The two-step section form, not the closure: this runs on every mouse move over the
        ///     window, and a closure per module per pass is the allocation the view model exists to
        ///     avoid.
        /// </remarks>
        private void DrawModule(ConvaiTroubleshooterModuleView module)
        {
            if (!ConvaiEditorSections.Begin(
                    HostId, module.Result.ModuleId, module.Title.text, Glyphs.Section,
                    defaultExpanded: module.Result.IssueCount > 0, accent: module.Accent, summary: module.Summary))
                return;

            using (ConvaiEditorSections.Body())
                DrawModuleBody(module);
            ConvaiEditorSections.End();
        }

        private void DrawModuleBody(ConvaiTroubleshooterModuleView module)
        {
            if (module.Blocker != null)
            {
                Theme.WrappedLabel(module.Blocker, Theme.MutedWrapped);
                GUILayout.Space(Theme.SpaceS);
            }

            bool flashing = _flash.IsRunning;
            IReadOnlyList<ConvaiFindingRowView> issues = module.Issues;
            for (int i = 0; i < issues.Count; i++)
            {
                bool flash = flashing &&
                             string.Equals(issues[i].Finding.Id, _focusFindingId, StringComparison.Ordinal);

                ConvaiFindingCommand command = ConvaiFindingView.Draw(issues[i], flash);
                if (command.HasCommand)
                    _pending = command;
            }

            if (module.RestingState != null)
                Theme.WrappedLabel(module.RestingState, Theme.MutedWrapped);

            if (module.FixTheseButton == null)
                return;

            GUILayout.Space(Theme.SpaceXS);
            if (Theme.GhostButtonLayout(module.FixTheseButton))
                _pendingBatch = module.Result;
        }

        /// <summary>
        ///     Everything that passed, collapsed. A user who is told "Ready" while nothing visibly
        ///     happens has no way to trust the word; being able to read what was actually checked is
        ///     what turns a green chip into an answer.
        /// </summary>
        private void DrawCheckedAndFine()
        {
            // The list and its text come from the view model. Gathering the passes and composing their
            // rows here meant doing it on every mouse move over the window, for content that changes
            // only when the report does.
            IReadOnlyList<ConvaiFindingRowView> passed = _view.Passed;
            if (passed.Count == 0)
                return;

            if (!ConvaiEditorSections.Begin(
                    HostId, CheckedFineSectionId, CheckedFineTitle, Glyphs.Status.Ok,
                    defaultExpanded: false, accent: Theme.StatusReady, summary: _view.PassedCountLabel))
                return;

            using (ConvaiEditorSections.Body())
            {
                for (int i = 0; i < passed.Count; i++)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        // Wrapped, like the message beside it: a check's title comes from its module
                        // and can be longer than the column, and a single-line style cut it off.
                        using (new EditorGUILayout.VerticalScope(GUILayout.Width(Theme.ReadingLabelWidth + 40f)))
                            Theme.WrappedLabel(passed[i].Headline, Theme.MutedWrapped);
                        Theme.WrappedLabel(passed[i].Message, Theme.MutedWrapped);
                    }
                }
            }

            ConvaiEditorSections.End();
        }

        /// <summary>Freshness on the left; Recheck and Fix All on the right, on the bar's centre line.</summary>
        protected override void DrawFooter(Rect bar)
        {
            float inset = Theme.PaneContentPadding.left;
            Rect slot = Theme.CenteredSlice(
                new Rect(bar.x + inset, bar.y, bar.width - (inset * 2f), bar.height), Theme.GhostButtonHeight);
            float x = slot.xMax;

            if (_view.FixAllButton != null)
            {
                float fixAllWidth = Theme.GhostButtonWidth(_view.FixAllButton);
                x -= fixAllWidth;
                if (Theme.GhostButton(new Rect(x, slot.y, fixAllWidth, slot.height), _view.FixAllButton))
                    ConfirmAndRunFixAll();
                x -= Theme.SpaceS;
            }

            float recheckWidth = Theme.GhostButtonWidth(RecheckButton);
            x -= recheckWidth;
            if (Theme.GhostButton(new Rect(x, slot.y, recheckWidth, slot.height), RecheckButton))
            {
                _fixSummary = null;
                Evaluate(force: true);
            }

            GUI.Label(new Rect(slot.x, slot.y, x - slot.x - Theme.SpaceS, slot.height), _view.Freshness, Theme.FooterLabel);
        }

        #endregion

        #region Whole scene

        /// <summary>
        ///     Every Convai Character in the open scene with its worst finding — the view for "I do not
        ///     know which character is broken", and the reason this window is useful when nothing is
        ///     selected at all.
        /// </summary>
        /// <remarks>
        ///     The list is built in <see cref="RefreshIfDue" />, not per repaint. Finding every
        ///     character in a scene is a full object sweep, and this method runs on every mouse move
        ///     over the window — a twenty-character scene was paying twenty snapshot lookups and a
        ///     scene sweep for the privilege of the cursor moving one pixel.
        /// </remarks>
        private void DrawSceneList()
        {
            if (_sceneRows == null || _sceneRows.Count == 0)
            {
                Theme.WindowEmptyState(SceneEmptyTitle, SceneEmptyBody);
                return;
            }

            for (int i = 0; i < _sceneRows.Count; i++)
            {
                ConvaiTroubleshooterSceneRow row = _sceneRows[i];
                if (row.Character == null)
                    continue;

                if (Theme.SelectableCard(row.Name, row.Pill.text, row.Tint, false, out _, row.Worst.text))
                    PickCharacter(row.Character);
            }
        }

        #endregion

        #region Fixes

        /// <summary>
        ///     The fixes a module's section shows a button for. A batch button must not quietly apply
        ///     a fix for an Info-level suggestion or a passed check the user never saw.
        /// </summary>
        private static List<ConvaiSetupFinding> CollectFixes(ConvaiSetupHealthResult result)
        {
            var fixes = new List<ConvaiSetupFinding>(result.FixableCount);
            IReadOnlyList<ConvaiSetupFinding> findings = result.Findings;
            for (int i = 0; i < findings.Count; i++)
            {
                ConvaiSetupFinding finding = findings[i];
                if (!finding.IsFixable || !result.CountsAsWork(finding))
                    continue;

                fixes.Add(finding);
            }

            return fixes;
        }

        /// <summary>The findings the character's Fix All command will offer, in display order.</summary>
        internal static List<ConvaiSetupFinding> CollectFixes(ConvaiSetupHealthSnapshot snapshot)
        {
            var fixes = new List<ConvaiSetupFinding>(snapshot.FixableCount);
            for (int i = 0; i < snapshot.Results.Count; i++)
                fixes.AddRange(CollectFixes(snapshot.Results[i]));
            return fixes;
        }

        /// <summary>
        ///     Fix All names what it is about to do before it does it. Every fix here is undoable, so
        ///     the dialog is not a safety rail — it is the difference between a user who knows what
        ///     changed on their character and one who has to go looking.
        /// </summary>
        private void ConfirmAndRunFixAll()
        {
            var fixes = CollectFixes(_snapshot);

            if (fixes.Count == 0)
                return;

            var message = new System.Text.StringBuilder();
            message.AppendLine($"This will apply {fixes.Count} fixes to '{_character.name}':");
            message.AppendLine();
            for (int i = 0; i < fixes.Count; i++)
                message.AppendLine($"• {fixes[i].FixPreview ?? fixes[i].FixLabel}");
            message.AppendLine();
            message.Append("It is one undo step, so Ctrl+Z puts everything back.");

            GameObject character = _character;
            // Pressed in the footer, mid-pass: ask once the pass is over.
            ConvaiEditorFeedback.ConfirmThen(FixAllConfirmTitle, message.ToString(), "Apply", () =>
            {
                if (this != null && character != null && _character == character)
                    RunFixes(fixes, "Everything");
            });
        }

        /// <summary>
        ///     Runs a batch under one named Undo group, then rebuilds. Each fix is re-checked against a
        ///     fresh report first: a window left open while the user edited the character could
        ///     otherwise "fix" something that is already gone.
        /// </summary>
        private void RunFixes(List<ConvaiSetupFinding> fixes, string what)
        {
            if (fixes == null || fixes.Count == 0 || _character == null)
                return;

            ConvaiSetupHealthSnapshot fresh = ConvaiSetupHealthRegistry.Refresh(_character);
            var stale = 0;

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName($"Fix {what}");

            var applied = 0;
            for (int i = 0; i < fixes.Count; i++)
            {
                ConvaiSetupFinding finding = fixes[i];
                if (!StillFixable(fresh, finding))
                {
                    stale++;
                    continue;
                }

                finding.Fix();
                applied++;
            }

            Undo.CollapseUndoOperations(group);
            ConvaiSetupHealthRegistry.Invalidate();
            Evaluate(force: true);

            if (applied > 0)
            {
                string appliedText = applied == 1 ? "1 fix" : $"{applied} fixes";
                string skippedText = stale == 1
                    ? "One finding was already resolved and was skipped."
                    : $"{stale} findings were already resolved and were skipped.";
                _fixSummary = stale > 0
                    ? $"Applied {appliedText} as one undo step. {skippedText}"
                    : $"Applied {appliedText} as one undo step.";
                ConvaiLogger.Info(
                    $"[ConvaiTroubleshooterWindow] Applied {appliedText} on " +
                    $"'{_character.name}' as one Undo step.",
                    LogCategory.Editor);
            }
            else
            {
                _fixSummary = "Nothing was applied — those findings were already resolved.";
            }

            Repaint();
        }

        private static bool StillFixable(ConvaiSetupHealthSnapshot snapshot, in ConvaiSetupFinding requested)
        {
            for (int i = 0; i < snapshot.Results.Count; i++)
            {
                IReadOnlyList<ConvaiSetupFinding> findings = snapshot.Results[i].Findings;
                for (int f = 0; f < findings.Count; f++)
                {
                    ConvaiSetupFinding current = findings[f];
                    if (current.IsFixable && current.Severity == requested.Severity &&
                        string.Equals(current.Id, requested.Id, StringComparison.Ordinal))
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        ///     Selects and pings what a finding is about. "Show Me" has to mean show me: for a beginner
        ///     who does not yet know where a setting lives, being put in front of the right object is
        ///     the whole repair.
        /// </summary>
        private static void ShowMe(ConvaiSetupFinding finding)
        {
            if (finding.Locate == null)
                return;

            Selection.activeObject = finding.Locate;
            EditorGUIUtility.PingObject(finding.Locate);
        }

        #endregion

        private void ClearFocus()
        {
            _focusFindingId = null;
            _flash.Stop();
        }

        /// <summary>
        ///     Re-reads the report and recomposes what is drawn from it. The only place the view model
        ///     is built, so "what is on screen" can never drift from "what was measured".
        /// </summary>
        private void Evaluate(bool force = false)
        {
            _snapshot = _character == null
                ? ConvaiSetupHealthSnapshot.Empty
                : force
                    ? ConvaiSetupHealthRegistry.Refresh(_character)
                    : ConvaiSetupHealthRegistry.Get(_character);

            _view = ConvaiTroubleshooterView.Build(_snapshot);
            _sceneRows = null;
        }

    }
}
