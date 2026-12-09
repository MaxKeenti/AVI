using Convai.Editor.UI;
using System;
using System.Collections.Generic;
using Convai.Domain.Types;
using Convai.Editor.Inspectors;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Shared.Actions;
using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Actions
{
    /// <summary>
    ///     "Try It" card of the Actions Editor window's detail pane.
    ///     Edit mode: a conversation-free preview — a resolution dry-run through the real runtime
    ///     ladder (<see cref="ConvaiActionEditTimeResolver" />), with a focused empty state when the
    ///     action has nothing to target. Play mode: a real test run — target picker over the live merged registry,
    ///     typed parameter inputs, and injection through the one shared dispatcher seam
    ///     (<see cref="ConvaiActionTestRunService" /> — the same path backend commands take), with
    ///     an inline result read back from <see cref="ConvaiActionsSessionCollector" />. An ordered
    ///     run list rehearses several actions as one sequential batch.
    /// </summary>
    internal sealed partial class ConvaiActionsEditorWindow
    {
        private const string TestRunGlyph = Glyphs.Animator;
        private const string UnnamedValueLabel = "(unnamed value)";

        // ── Play-mode input state (rebuilt when the selected action changes) ────────────
        private ConvaiActionDefinition _testRunDefinition;
        private string _testRunTargetName = string.Empty;
        private readonly List<string> _testRunParameterTexts = new();
        private GUIContent[] _testRunParameterLabels = Array.Empty<GUIContent>();
        private GUIContent[][] _testRunChoiceOptions = Array.Empty<GUIContent[]>();

        private static GUIContent[] s_testRunBoolOptions;

        // ── Ordered run list ────────────────────────────────────────────────────────────
        private readonly List<QueuedTestRun> _testRunQueue = new();

        // ── Result correlation (collector-tagged batch) ────────────────────────────────
        private int _testRunToken;
        private bool _testRunActive;
        private int _testRunResultVersion = -1;
        private readonly List<GUIContent> _testRunResultLines = new();
        private bool _testRunResultHealthy = true;
        private bool _testRunResultFinished;
        private string _testRunWarningBody;

        // ── Edit-mode dry run ───────────────────────────────────────────────────────────
        private string _dryRunPhrase = string.Empty;
        private ConvaiActionDefinition _dryRunDefinition;
        private GUIContent _dryRunResult;
        private bool _dryRunMatched;

        private readonly struct QueuedTestRun
        {
            internal QueuedTestRun(string displayName, string actionName, ConvaiActionCommand command)
            {
                DisplayName = displayName;
                ActionName = actionName;
                Command = command;
            }

            internal string DisplayName { get; }
            internal string ActionName { get; }
            internal ConvaiActionCommand Command { get; }
        }

        /// <summary>True while an injected test run has not finished yet (drives repaint ticking).</summary>
        private bool HasActiveTestRun => _testRunActive;

        private void DrawTestRunCard(
            ConvaiActionConfigSource source,
            ConvaiActionRow row)
        {
            using (ConvaiEditorSections.Fixed(TestRunGlyph, ConvaiActionsEditorStrings.TestRunCardTitle))
            {
                if (EditorApplication.isPlaying)
                    DrawPlayModeTestRun(row);
                else
                    DrawEditModePreview(source, row);
            }
        }

        #region Edit mode — target dry run

        private void DrawEditModePreview(
            ConvaiActionConfigSource source,
            ConvaiActionRow row)
        {
            ConvaiActionTargetRequirement requirement = row.Definition.TargetRequirement;
            if (requirement == ConvaiActionTargetRequirement.None)
            {
                Theme.WrappedLabel(ConvaiActionsEditorStrings.TestRunNoTargetEditMode, Theme.MutedWrapped);
                return;
            }

            Theme.WrappedLabel(ConvaiActionsEditorStrings.TestRunEditModeIntro, Theme.MutedWrapped);
            GUILayout.Space(Theme.SpaceM);

            if (!ConvaiActionConfigValidator.HasTargetForRequirement(
                    source, requirement, ConvaiActionSetupReport.CachedSceneTargets()))
            {
                Theme.WarningBox(
                    ConvaiActionsEditorStrings.TestRunMissingTargetTitle,
                    ConvaiActionsEditorStrings.BuildTestRunMissingTargetMessage(requirement),
                    ConvaiActionsEditorStrings.BuildAddTargetButton(requirement),
                    () => BeginTargetSetup(source, requirement));
                return;
            }

            Rect phraseRect = Theme.FieldWithActions(
                ConvaiActionsEditorStrings.DryRunCheckButton, !string.IsNullOrWhiteSpace(_dryRunPhrase),
                null, false, out int dryRunClicked);
            _dryRunPhrase = EditorGUI.TextField(phraseRect, ConvaiActionsEditorStrings.DryRunPhraseField, _dryRunPhrase);
            if (dryRunClicked == 0)
                RunDryRun(source, row.Definition);

            if (_dryRunResult != null && ReferenceEquals(_dryRunDefinition, row.Definition))
            {
                GUILayout.Space(Theme.SpaceXS);
                if (!_dryRunMatched)
                    Theme.WarningBox("Command Did Not Match", _dryRunResult.text);
                else
                    using (Theme.PanelScope(Theme.StatusReady, bottomSpace: 0f))
                        Theme.WrappedLabel(_dryRunResult, Theme.BodyWrapped);
            }

        }

        private void RunDryRun(ConvaiActionConfigSource source, ConvaiActionDefinition definition)
        {
            _dryRunDefinition = definition;
            _dryRunMatched = false;

            ConvaiActionConfig config = ConvaiActionEditTimeResolver.BuildCandidateConfig(
                Target,
                source,
                ConvaiActionSetupReport.CachedSceneTargets(),
                ConvaiObjectFind.All<ConvaiActionTargetGroup>(FindObjectsInactive.Exclude));
            if (!ConvaiActionEditTimeResolver.HasUsableTarget(config, definition.TargetRequirement))
            {
                _dryRunResult = new GUIContent(
                    ConvaiActionsEditorStrings.BuildTestRunMissingTargetMessage(definition.TargetRequirement));
                return;
            }

            Vector3? origin = Target != null ? Target.transform.position : (Vector3?)null;
            ConvaiActionEditTimeResolver.DryRunResult result = ConvaiActionEditTimeResolver.Resolve(
                _dryRunPhrase, config, definition?.TargetRequirement ?? ConvaiActionTargetRequirement.Either, origin);

            if (!result.Matched)
            {
                _dryRunResult = ConvaiActionsEditorStrings.BuildDryRunNoMatch(_dryRunPhrase.Trim());
                return;
            }

            string kindLabel = result.Kind == ConvaiActionTargetKind.Character
                ? ConvaiActionsEditorStrings.ScanKindCharacterPill.text
                : ConvaiActionsEditorStrings.ScanKindObjectPill.text;
            string stepDescription = ConvaiActionTargetPhraseMatcher.Describe(
                new ConvaiActionTargetPhraseMatcher.MatchResult(result.Step, result.MatchedText));
            _dryRunResult = ConvaiActionsEditorStrings.BuildDryRunMatched(result.TargetName, kindLabel, stepDescription);
            _dryRunMatched = true;
        }

        #endregion

        #region Play mode — test run

        private void DrawPlayModeTestRun(ConvaiActionRow row)
        {
            EnsureSettingsBindings();
            ConvaiActionDispatcher dispatcher = _settingsDispatcher;
            if (dispatcher == null)
            {
                Theme.WarningBox(ConvaiActionsEditorStrings.NoActionRunnerTitle,
                    ConvaiActionsEditorStrings.TestRunNeedsDispatcher.text);
                return;
            }

            ConvaiActionDefinition definition = row.Definition;
            EnsureTestRunInputs(definition);

            if (definition.TargetRequirement != ConvaiActionTargetRequirement.None)
            {
                ConvaiActionConfig runtimeConfig = Target != null ? Target.GetRuntimeActionConfig() : null;
                if (!ConvaiActionEditTimeResolver.HasUsableTarget(runtimeConfig, definition.TargetRequirement))
                {
                    Theme.WarningBox(
                        ConvaiActionsEditorStrings.TestRunMissingTargetTitle,
                        ConvaiActionsEditorStrings.TestRunNoTargetPlayMode.text);
                    return;
                }

                DrawTestRunTargetPicker(definition);
            }

            List<ConvaiActionParameterDefinition> parameters = definition.Parameters;
            if (parameters != null && parameters.Count > 0)
            {
                GUILayout.Space(Theme.SpaceXS);
                GUILayout.Label(ConvaiActionsEditorStrings.TestRunParametersLabel, Theme.MicroLabel);
                GUILayout.Space(Theme.SpaceXXS);
                for (int i = 0; i < parameters.Count; i++)
                    DrawTestRunParameterField(i, parameters[i]);
            }

            // Availability-aware affordance: a disabled action still gets a test path, but an
            // explicit one — "Run Anyway" bypasses the availability check for this one injected
            // command only (nothing is toggled or overridden persistently).
            bool actionAvailable = IsTestRunActionAvailable(definition);
            if (!actionAvailable)
            {
                GUILayout.Space(Theme.SpaceS);
                Theme.WarningBox(ConvaiActionsEditorStrings.ActionNotOfferedTitle,
                    ConvaiActionsEditorStrings.TestRunDisabledWarning.text);
            }

            GUILayout.Space(Theme.SpaceM);
            using (new EditorGUILayout.HorizontalScope())
            {
                // 22px rather than the standalone 28 because it shares the row with a ghost button.
                float runWidth = Theme.GhostButtonWidth(actionAvailable
                    ? ConvaiActionsEditorStrings.TestRunButton
                    : ConvaiActionsEditorStrings.TestRunRunAnywayButton);
                Rect runRect = GUILayoutUtility.GetRect(runWidth, 22f, GUILayout.Width(runWidth), GUILayout.Height(22f));
                if (actionAvailable)
                {
                    if (Theme.PrimaryButton(runRect, ConvaiActionsEditorStrings.TestRunButton))
                        RunTestNow(dispatcher, definition);
                }
                else if (Theme.PrimaryButton(runRect, ConvaiActionsEditorStrings.TestRunRunAnywayButton))
                {
                    RunTestNow(dispatcher, definition, bypassAvailability: true);
                }

                GUILayout.Space(Theme.SpaceM);
                if (Theme.GhostButtonInline(ConvaiActionsEditorStrings.TestRunAddToListButton))
                    AddToRunList(row, definition);

                GUILayout.FlexibleSpace();
            }

            DrawTestRunQueue(dispatcher);
            DrawTestRunResult();

            GUILayout.Space(Theme.SpaceS);
            Theme.WrappedLabel(ConvaiActionsEditorStrings.TestRunSpeechGateNote, Theme.MutedWrapped);
        }

        private void EnsureTestRunInputs(ConvaiActionDefinition definition)
        {
            if (ReferenceEquals(_testRunDefinition, definition))
                return;

            _testRunDefinition = definition;
            _testRunTargetName = string.Empty;
            _testRunParameterTexts.Clear();

            List<ConvaiActionParameterDefinition> parameters = definition?.Parameters;
            int count = parameters?.Count ?? 0;
            _testRunParameterLabels = count == 0 ? Array.Empty<GUIContent>() : new GUIContent[count];
            _testRunChoiceOptions = count == 0 ? Array.Empty<GUIContent[]>() : new GUIContent[count][];

            for (int i = 0; i < count; i++)
            {
                _testRunParameterTexts.Add(string.Empty);
                ConvaiActionParameterDefinition parameter = parameters[i];
                string label = string.IsNullOrWhiteSpace(parameter?.Name) ? UnnamedValueLabel : parameter.Name;
                string tooltip = string.IsNullOrWhiteSpace(parameter?.Description)
                    ? ConvaiActionsEditorStrings.TestRunParametersLabel.tooltip
                    : parameter.Description;
                _testRunParameterLabels[i] = new GUIContent(label, tooltip);

                if (parameter?.Type != ConvaiActionParameterType.Choice)
                    continue;

                List<string> choices = parameter.Choices;
                int choiceCount = choices?.Count ?? 0;
                var options = new GUIContent[choiceCount + 1];
                options[0] = ConvaiActionsEditorStrings.TestRunChoiceNotSet;
                for (int c = 0; c < choiceCount; c++)
                    options[c + 1] = new GUIContent(choices[c] ?? string.Empty,
                        ConvaiActionsEditorStrings.TestRunParametersLabel.tooltip);
                _testRunChoiceOptions[i] = options;
            }
        }

        private void DrawTestRunTargetPicker(ConvaiActionDefinition definition)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(ConvaiActionsEditorStrings.TestRunTargetField,
                    GUILayout.Width(EditorGUIUtility.labelWidth));
                GUIContent choice = string.IsNullOrEmpty(_testRunTargetName)
                    ? ConvaiActionsEditorStrings.TestRunTargetNotSet
                    : ConvaiActionsEditorStrings.BuildInitialAttentionChoice(_testRunTargetName);
                Rect choiceRect = GUILayoutUtility.GetRect(0f, 22f, GUILayout.ExpandWidth(true), GUILayout.Height(22f));
                choiceRect.width = Mathf.Min(choiceRect.width, Theme.MenuButtonWidth(choice));
                if (Theme.MenuButton(choiceRect, choice))
                    ShowTestRunTargetMenu(definition.TargetRequirement);
            }
        }

        private void ShowTestRunTargetMenu(ConvaiActionTargetRequirement requirement)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent(ConvaiActionsEditorStrings.TestRunChoiceNotSet.text),
                string.IsNullOrEmpty(_testRunTargetName), () =>
                {
                    _testRunTargetName = string.Empty;
                    Repaint();
                });

            int added = 0;
            ConvaiActionConfig config = Target != null ? Target.GetRuntimeActionConfig() : null;
            if (config != null)
            {
                bool includeObjects = requirement is ConvaiActionTargetRequirement.Object or ConvaiActionTargetRequirement.Either;
                bool includeCharacters = requirement is ConvaiActionTargetRequirement.Character or ConvaiActionTargetRequirement.Either;

                if (includeObjects)
                {
                    for (int i = 0; i < config.Objects.Count; i++)
                        added += AddTargetMenuItem(menu, config.Objects[i]?.Name, config.Objects[i]?.Available ?? false);
                }

                if (includeCharacters)
                {
                    for (int i = 0; i < config.Characters.Count; i++)
                        added += AddTargetMenuItem(menu, config.Characters[i]?.Name, config.Characters[i]?.Available ?? false);
                }
            }

            if (added == 0)
                menu.AddDisabledItem(new GUIContent(ConvaiActionsEditorStrings.TestRunNoTargetsAvailable.text));

            menu.ShowAsContext();
        }

        private int AddTargetMenuItem(GenericMenu menu, string name, bool available)
        {
            if (!available || string.IsNullOrWhiteSpace(name))
                return 0;

            string trimmed = name.Trim();
            menu.AddItem(new GUIContent(trimmed),
                string.Equals(_testRunTargetName, trimmed, StringComparison.OrdinalIgnoreCase), () =>
                {
                    _testRunTargetName = trimmed;
                    Repaint();
                });
            return 1;
        }

        private void DrawTestRunParameterField(int index, ConvaiActionParameterDefinition parameter)
        {
            if (parameter == null || index >= _testRunParameterTexts.Count)
                return;

            GUIContent label = index < _testRunParameterLabels.Length
                ? _testRunParameterLabels[index]
                : GUIContent.none;
            string text = _testRunParameterTexts[index];

            switch (parameter.Type)
            {
                case ConvaiActionParameterType.Bool:
                {
                    GUIContent[] options = BoolOptions();
                    int current = string.Equals(text, "true", StringComparison.OrdinalIgnoreCase) ? 1
                        : string.Equals(text, "false", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
                    int next = Theme.LabeledSegments(label, options, current);
                    if (next != current)
                        _testRunParameterTexts[index] = next == 1 ? "true" : next == 2 ? "false" : string.Empty;
                    break;
                }

                case ConvaiActionParameterType.Choice:
                {
                    GUIContent[] options = index < _testRunChoiceOptions.Length ? _testRunChoiceOptions[index] : null;
                    if (options == null || options.Length <= 1)
                    {
                        _testRunParameterTexts[index] = EditorGUILayout.TextField(label, text);
                        break;
                    }

                    int current = 0;
                    for (int i = 1; i < options.Length; i++)
                    {
                        if (string.Equals(options[i].text, text, StringComparison.OrdinalIgnoreCase))
                        {
                            current = i;
                            break;
                        }
                    }

                    int next = EditorGUILayout.Popup(label, current, options);
                    if (next != current)
                        _testRunParameterTexts[index] = next == 0 ? string.Empty : options[next].text;
                    break;
                }

                case ConvaiActionParameterType.Number:
                {
                    _testRunParameterTexts[index] = EditorGUILayout.TextField(label, text);
                    if (!ConvaiActionTestRunModel.IsNumberTextValid(_testRunParameterTexts[index]))
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            GUILayout.Space(EditorGUIUtility.labelWidth);
                            Theme.WrappedLabel(ConvaiActionsEditorStrings.TestRunInvalidNumberHint, Theme.MutedWrapped);
                        }
                    }

                    break;
                }

                default:
                    _testRunParameterTexts[index] = EditorGUILayout.TextField(label, text);
                    break;
            }
        }

        private static GUIContent[] BoolOptions() =>
            s_testRunBoolOptions ??= new[]
            {
                ConvaiActionsEditorStrings.TestRunChoiceNotSet,
                ConvaiActionsEditorStrings.TestRunBoolTrue,
                ConvaiActionsEditorStrings.TestRunBoolFalse
            };

        private ConvaiActionCommand BuildTestRunCommand(ConvaiActionDefinition definition) =>
            ConvaiActionTestRunModel.BuildCommand(definition, _testRunTargetName, _testRunParameterTexts);

        /// <summary>
        ///     Whether the selected action is currently available on the live character (runtime
        ///     override over the authored Offer This Action flag). Play mode only.
        /// </summary>
        private bool IsTestRunActionAvailable(ConvaiActionDefinition definition)
        {
            if (definition == null)
                return false;

            if (Target != null && !string.IsNullOrWhiteSpace(definition.ActionName))
                return Target.Actions.IsActionAvailable(definition.ActionName);

            return definition.Enabled;
        }

        private void RunTestNow(
            ConvaiActionDispatcher dispatcher,
            ConvaiActionDefinition definition,
            bool bypassAvailability = false)
        {
            ConvaiActionCommand command = BuildTestRunCommand(definition);
            if (command == null)
                return;

            // Scoped strictly to this injected command: the dispatcher skips its availability
            // check for it, and nothing about the action's authored or runtime state changes.
            if (bypassAvailability)
                command.BypassAvailability = true;

            BeginTrackedRun(definition.ActionName);
            ConvaiActionTestRunService.Run(dispatcher, new[] { command }, bypassSpeechGate: true);
        }

        private void AddToRunList(ConvaiActionRow row, ConvaiActionDefinition definition)
        {
            ConvaiActionCommand command = BuildTestRunCommand(definition);
            if (command == null)
                return;

            string target = _testRunTargetName?.Trim();
            string displayName = string.IsNullOrEmpty(target)
                ? row.DisplayName
                : $"{row.DisplayName} → {target}";
            _testRunQueue.Add(new QueuedTestRun(displayName, definition.ActionName, command));
        }

        private void DrawTestRunQueue(ConvaiActionDispatcher dispatcher)
        {
            if (_testRunQueue.Count == 0)
                return;

            GUILayout.Space(Theme.SpaceM);
            GUILayout.Label(ConvaiActionsEditorStrings.TestRunListTitle, Theme.MicroLabel);
            GUILayout.Space(Theme.SpaceXXS);

            using (Theme.PanelScope(null, bottomSpace: 0f))
            {
                int removeIndex = -1;
                for (int i = 0; i < _testRunQueue.Count; i++)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label($"{i + 1}.", Theme.MicroLabel, GUILayout.Width(20f));
                        Theme.WrappedLabel(_testRunQueue[i].DisplayName, Theme.BodyWrapped);
                        Rect removeRect = GUILayoutUtility.GetRect(18f, 18f, GUILayout.Width(18f));
                        if (Theme.IconButton(removeRect, ConvaiActionsEditorStrings.TestRunRemoveFromListButton))
                            removeIndex = i;
                    }
                }

                if (removeIndex >= 0)
                    _testRunQueue.RemoveAt(removeIndex);

                GUILayout.Space(Theme.SpaceS);
                using (new EditorGUILayout.HorizontalScope())
                {
                    float runAllWidth = Theme.GhostButtonWidth(ConvaiActionsEditorStrings.TestRunRunAllButton);
                    Rect runAllRect = GUILayoutUtility.GetRect(runAllWidth, 22f, GUILayout.Width(runAllWidth), GUILayout.Height(22f));
                    if (Theme.PrimaryButton(runAllRect, ConvaiActionsEditorStrings.TestRunRunAllButton))
                        RunAllInOrder(dispatcher);

                    GUILayout.Space(Theme.SpaceM);
                    if (Theme.GhostButtonInline(ConvaiActionsEditorStrings.TestRunClearListButton))
                        _testRunQueue.Clear();

                    GUILayout.FlexibleSpace();
                }
            }
        }

        private void RunAllInOrder(ConvaiActionDispatcher dispatcher)
        {
            if (_testRunQueue.Count == 0)
                return;

            var commands = new ConvaiActionCommand[_testRunQueue.Count];
            for (int i = 0; i < _testRunQueue.Count; i++)
                commands[i] = _testRunQueue[i].Command;

            BeginTrackedRun(_testRunQueue[0].ActionName);
            ConvaiActionTestRunService.Run(dispatcher, commands, bypassSpeechGate: true);
        }

        private void BeginTrackedRun(string firstActionName)
        {
            _testRunToken = ConvaiActionsSessionCollector.Log.ExpectTestRun(firstActionName);
            _testRunActive = true;
            _testRunResultVersion = -1;
            Repaint();
        }

        private void DrawTestRunResult()
        {
            if (_testRunToken == 0)
                return;

            ConvaiActionsSessionLog log = ConvaiActionsSessionCollector.Log;
            ConvaiActionsSessionLog.BatchRecord batch = log.FindByToken(_testRunToken);

            GUILayout.Space(Theme.SpaceM);
            if (batch == null)
            {
                using (Theme.PanelScope(null, bottomSpace: 0f))
                {
                    Theme.WrappedLabel(ConvaiActionsEditorStrings.TestRunWaitingForStart, Theme.BodyWrapped);
                }
                return;
            }

            EnsureTestRunResultLines(log, batch);

            if (_testRunResultFinished && !_testRunResultHealthy)
            {
                Theme.WarningBox("Test Run Needs Attention", _testRunWarningBody);
                DrawTestRunTimelineButton(batch);
                return;
            }

            Color? tint = _testRunResultFinished ? Theme.StatusReady : (Color?)null;
            using (Theme.PanelScope(tint, bottomSpace: 0f))
            {
                for (int i = 0; i < _testRunResultLines.Count; i++)
                    Theme.WrappedLabel(_testRunResultLines[i], Theme.BodyWrapped);

                // The in-flight step's elapsed line changes every repaint, so it is composed live.
                if (!batch.Finished && batch.Steps.Count > 0)
                {
                    ConvaiActionsSessionLog.StepRecord running = batch.Steps[batch.Steps.Count - 1];
                    if (!running.Completed)
                    {
                        double elapsed = EditorApplication.timeSinceStartup - running.StartTime;
                        GUILayout.Label(
                            ConvaiActionsEditorStrings.BuildTestRunRunning(running.ActionName, elapsed),
                            Theme.BodyWrapped);
                    }
                }

                if (batch.Finished) DrawTestRunTimelineButton(batch);
            }
        }

        private void DrawTestRunTimelineButton(ConvaiActionsSessionLog.BatchRecord batch)
        {
            GUILayout.Space(Theme.SpaceXS);
            GUIContent showTimeline = ConvaiActionsEditorStrings.TestRunShowTimelineButton;
            if (Theme.GhostButton(LabelSizedButtonRect(showTimeline, 22f), showTimeline))
            {
                SelectTimelineBatch(batch);
                RequestMode(ConvaiActionsEditorMode.Live);
            }
        }

        /// <summary>Rebuilds the cached, finished-step result lines only when the collector log changed.</summary>
        private void EnsureTestRunResultLines(ConvaiActionsSessionLog log, ConvaiActionsSessionLog.BatchRecord batch)
        {
            if (log.Version == _testRunResultVersion)
                return;

            _testRunResultVersion = log.Version;
            _testRunResultLines.Clear();
            _testRunResultHealthy = true;
            _testRunResultFinished = batch.Finished;
            _testRunActive = !batch.Finished;

            for (int i = 0; i < batch.Steps.Count; i++)
            {
                ConvaiActionsSessionLog.StepRecord step = batch.Steps[i];
                if (!step.Completed)
                    continue;

                if (step.Status != ConvaiActionExecutionStatus.Succeeded)
                    _testRunResultHealthy = false;

                string reason = step.Status == ConvaiActionExecutionStatus.Succeeded
                    ? string.Empty
                    : step.FailureReason != ConvaiActionFailureReason.None
                        ? step.FailureReason.ToString()
                        : step.FailureMessage;
                _testRunResultLines.Add(ConvaiActionsEditorStrings.BuildTestRunStepOutcome(
                    step.ActionName,
                    ConvaiActionsEditorStrings.DescribeStepStatus(step.Status),
                    step.DurationMs,
                    reason));
            }

            if (_testRunResultFinished && !_testRunResultHealthy)
            {
                var body = new System.Text.StringBuilder();
                for (int i = 0; i < _testRunResultLines.Count; i++)
                {
                    if (i > 0) body.Append('\n');
                    body.Append(_testRunResultLines[i].text);
                }
                _testRunWarningBody = body.ToString();
            }
        }

        #endregion
    }
}
