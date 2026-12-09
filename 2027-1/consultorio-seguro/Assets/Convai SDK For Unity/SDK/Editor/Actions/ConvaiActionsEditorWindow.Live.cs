using System;
using System.Collections.Generic;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Shared.Actions;
using UnityEditor;
using Convai.Editor.UI;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Metrics = Convai.Editor.UI.ConvaiEditorTextMetrics;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Actions
{
    /// <summary>
    ///     Live mode of the Actions Editor window: a fourth mode-bar
    ///     tab that remains visible outside Play Mode (auto-selected on entering Play when the picked
    ///     Convai Character has a dispatcher; the previous mode is restored on exit). Read-only by
    ///     nature: Now Performing (dispatcher live telemetry + the in-flight batch), a step
    ///     timeline over <see cref="ConvaiActionsSessionCollector" />'s ring buffers, the merged
    ///     live scene-knowledge registry with register/unregister highlights, and the composed
    ///     feedback log. Timeline drawing reads only cached models rebuilt when the collector's
    ///     log version moves — never per repaint.
    /// </summary>
    internal sealed partial class ConvaiActionsEditorWindow
    {
        private const string LiveNowGlyph = Glyphs.Run;
        private const string LiveTimelineGlyph = Glyphs.Range;
        private const string LiveRegistryGlyph = Glyphs.Content;
        private const string LiveFeedbackGlyph = Glyphs.Events;
        private const string LiveDroppedGlyph = Glyphs.Validation;

        private const int MaxTimelineBatchesShown = 10;
        private const double RegistrySnapshotIntervalSeconds = 0.5d;
        private const float TimelineResultColumnWidth = 112f;
        private const float TimelineDurationColumnWidth = 96f;
        private const float TimelineStepRowHeight = 30f;
        private const float FeedbackTimeColumnWidth = 76f;
        private const float FeedbackDeliveryColumnWidth = 96f;
        private const float FeedbackRowMinHeight = 30f;

        private ConvaiActionsEditorMode _modeBeforePlay = ConvaiActionsEditorMode.Actions;

        // Timeline view models, rebuilt only when the collector log's version moves.
        private int _liveModelVersion = -1;
        private readonly List<LiveBatchModel> _liveTimeline = new();
        private ConvaiActionsSessionLog.BatchRecord _liveSelectedBatch;
        private int _liveSelectedStepIndex = -1;

        // Live registry snapshot (polled at a low, fixed cadence — component targets have no event).
        private readonly ConvaiActionsLiveRegistryTracker _registry = new();
        private readonly List<ConvaiActionsLiveRegistryTracker.Entry> _registryEntries = new();
        private readonly HashSet<string> _registryAuthoredNames = new(StringComparer.OrdinalIgnoreCase);
        private bool _liveRegistryPrimed;

        private ConvaiEditorRefreshTimer _registryTimer;

        private sealed class LiveBatchModel
        {
            internal ConvaiActionsSessionLog.BatchRecord Record;
            internal GUIContent Header;
            internal readonly List<GUIContent> StepSubjects = new();
            internal readonly List<GUIContent> StepDurations = new();
        }

        #region Lifecycle hooks (wired from OnEnable/OnDisable in the main file)

        private void HandleCollectorChanged() => Repaint();

        protected override void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            switch (change)
            {
                case PlayModeStateChange.EnteredPlayMode:
                    _modeBeforePlay = Mode == ConvaiActionsEditorMode.Live ? ConvaiActionsEditorMode.Actions : Mode;
                    if (Target != null && Target.GetComponentInChildren<ConvaiActionDispatcher>(true) != null)
                        SetMode(ConvaiActionsEditorMode.Live);
                    ResetLiveCaches();
                    break;

                case PlayModeStateChange.ExitingPlayMode:
                    if (Mode == ConvaiActionsEditorMode.Live)
                        SetMode(_modeBeforePlay);
                    _testRunToken = 0;
                    _testRunActive = false;
                    _testRunDefinition = null;
                    _testRunQueue.Clear();
                    MarkSettingsBindingsStale();
                    ResetLiveCaches();
                    ClearLiveRuntimeDiagnosticState();
                    break;
            }
        }

        /// <summary>
        ///     Keeps the collector pointed at the picked character's dispatcher/relay. Called from
        ///     the mode body while playing; both callees are cheap no-ops when nothing changed.
        /// </summary>
        private void EnsureCollectorSubject()
        {
            if (!EditorApplication.isPlaying || Target == null)
                return;

            EnsureSettingsBindings();
            ConvaiActionsSessionCollector.SetSubject(_settingsDispatcher, _settingsRelay);
        }

        private void ResetLiveCaches()
        {
            _liveModelVersion = -1;
            _liveTimeline.Clear();
            _liveSelectedBatch = null;
            _liveSelectedStepIndex = -1;
            _registry.Reset();
            _registryEntries.Clear();
            _registryAuthoredNames.Clear();
            _liveRegistryPrimed = false;
        }

        /// <summary>Focuses the Live timeline on a specific batch (Test Run's "Show In Timeline").</summary>
        private void SelectTimelineBatch(ConvaiActionsSessionLog.BatchRecord batch)
        {
            _liveSelectedBatch = batch;
            _liveSelectedStepIndex = batch != null && batch.Steps.Count > 0 ? 0 : -1;
        }

        #endregion

        #region Live mode drawing

        private void DrawLiveMode()
        {
            // The live registry is polled in RefreshIfDue, at the top of the pass.
            bool playing = EditorApplication.isPlaying;
            EnsureSettingsBindings();
            EnsureLiveModels();

            if (playing)
            {
                DrawNowPlayingCard(_settingsDispatcher);
            }
            else
            {
                // Session Review: the collector's log survives Play-mode exit, so the
                // recorded timeline, insights, and feedback stay reviewable. The live-only
                // cards (Now Performing, live registry) are skipped — they would be stale.
                using (Theme.PanelScope(Theme.TextSecondary, bottomSpace: Theme.SpaceL))
                {
                    Theme.WrappedLabel(ConvaiActionsEditorStrings.InsightsPostPlayBanner, Theme.BodyWrapped);
                }
            }

            DrawInsightsCard();
            DrawTimelineCard();
            if (playing)
                DrawLiveRegistryCard();
            // Above the feedback log on purpose: a command that never ran produces no
            // feedback, so this is the card that explains an otherwise empty session.
            DrawDroppedCommandsCard();
            DrawFeedbackCard();
            DrawLiveAdvancedSection(Target != null ? Target.GetActionConfigSource() : null);
        }

        private void DrawNowPlayingCard(ConvaiActionDispatcher dispatcher)
        {
            if (ConvaiEditorSections.Begin(SectionStateHostId, "LiveNowPlaying",
                ConvaiActionsEditorStrings.LiveNowPlayingTitle.text, LiveNowGlyph, accent: Theme.StatusInfo))
            {
                try
                {
                    using var sectionBody = ConvaiEditorSections.Body();
                    if (dispatcher == null)
                    {
                        Theme.WarningBox(ConvaiActionsEditorStrings.NoActionRunnerTitle,
                        ConvaiActionsEditorStrings.LiveNoDispatcherBody.text);
                        return;
                    }

                    if (!dispatcher.IsBusy)
                    {
                        Theme.WrappedLabel(ConvaiActionsEditorStrings.LiveIdleBody, Theme.MutedWrapped);
                    }
                    else
                    {
                        string currentActionName = dispatcher.CurrentActionName;
                        if (string.IsNullOrEmpty(currentActionName))
                            Theme.WrappedLabel(ConvaiActionsEditorStrings.LiveStartingBody, Theme.BodyWrapped);
                        else
                            Theme.WrappedLabel(ConvaiActionsEditorStrings.BuildDispatcherPerforming(currentActionName),
                                Theme.BodyWrapped);

                        ConvaiActionsSessionLog.BatchRecord current = ConvaiActionsSessionCollector.Log.CurrentBatch;
                        if (current != null && current.Steps.Count > 0)
                        {
                            GUILayout.Space(Theme.SpaceXS);
                            using (Theme.PanelScope(null, bottomSpace: 0f))
                            {
                                for (int i = 0; i < current.Steps.Count; i++)
                                    DrawInFlightStepLine(current.Steps[i]);
                            }
                        }
                    }

                    GUILayout.Space(Theme.SpaceXS);
                    GUILayout.Label(
                        ConvaiActionsEditorStrings.BuildDispatcherQueueSummary(
                            dispatcher.PendingBatchCount, dispatcher.StartedBatchCountLive),
                        Theme.MicroLabel);
                }
                finally { ConvaiEditorSections.End(); }
            }
        }

        /// <summary>
        ///     One line of the in-flight batch. The running step's elapsed text changes every
        ///     repaint by definition, so it (and only it) is composed live.
        /// </summary>
        private void DrawInFlightStepLine(ConvaiActionsSessionLog.StepRecord step)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                Rect dotRect = GUILayoutUtility.GetRect(14f, 16f, GUILayout.Width(14f));
                Color tint = step.Completed ? StepStatusColor(step.Status) : Theme.Accent;
                Theme.StatusDot(dotRect, tint, !step.Completed);
                GUILayout.Space(Theme.SpaceXXS);

                if (step.Completed)
                {
                    Theme.WrappedLabel(ConvaiActionsEditorStrings.BuildLiveStepLabel(
                            step.ActionName, step.TargetName,
                            ConvaiActionsEditorStrings.DescribeStepStatus(step.Status), step.DurationMs),
                        Theme.BodyWrapped);
                }
                else
                {
                    double elapsed = EditorApplication.timeSinceStartup - step.StartTime;
                    GUILayout.Label(ConvaiActionsEditorStrings.BuildTestRunRunning(step.ActionName, elapsed),
                        Theme.BodyWrapped);
                }
            }
        }

        private void DrawTimelineCard()
        {
            if (ConvaiEditorSections.Begin(SectionStateHostId, "LiveTimeline",
                ConvaiActionsEditorStrings.LiveTimelineTitle.text, LiveTimelineGlyph, accent: Theme.StatusInfo))
            {
                try
                {
                    using var sectionBody = ConvaiEditorSections.Body();
                    if (_liveTimeline.Count == 0)
                    {
                        Theme.EmptyState(ConvaiEditorGlyphs.Range, ConvaiActionsEditorStrings.LiveTimelineEmptyTitle,
                    ConvaiActionsEditorStrings.LiveTimelineEmpty.text);
                        return;
                    }

                    Theme.WrappedLabel(ConvaiActionsEditorStrings.LiveTimelineIntro, Theme.MutedWrapped);
                    GUILayout.Space(Theme.SpaceS);

                    float actionWidth;
                    using (Theme.TableHeaderScope())
                    {
                        Rect header = Theme.ReserveTableHeaderRect();
                        float tableWidth = Mathf.Max(460f, header.width);
                        actionWidth = Mathf.Max(260f,
                            tableWidth - TimelineResultColumnWidth - TimelineDurationColumnWidth);
                        Theme.TableHeaderLabel(
                            header, 28f, TimelineResultColumnWidth - 28f,
                            ConvaiActionsEditorStrings.LiveTimelineStatusColumn);
                        Theme.TableHeaderLabel(
                            header, TimelineResultColumnWidth + 8f, actionWidth - 16f,
                            ConvaiActionsEditorStrings.LiveTimelineActionColumn);
                        Theme.TableHeaderLabel(
                            header, TimelineResultColumnWidth + actionWidth + 8f,
                            TimelineDurationColumnWidth - 16f,
                            ConvaiActionsEditorStrings.LiveTimelineDurationColumn, right: true);
                    }

                    for (int i = 0; i < _liveTimeline.Count; i++)
                        DrawTimelineBatch(_liveTimeline[i], actionWidth);

                    DrawSelectedStepDetail();
                }
                finally { ConvaiEditorSections.End(); }
            }
        }

        private void DrawTimelineBatch(LiveBatchModel model, float actionWidth)
        {
            using (Theme.PanelScope(null, bottomSpace: 0f))
            {
                using (new EditorGUILayout.HorizontalScope(GUILayout.Height(22f)))
                {
                    GUILayout.Label(model.Header, Theme.CardName, GUILayout.ExpandWidth(false));
                    GUILayout.FlexibleSpace();

                    GUIContent sourcePill = model.Record.IsTestRun
                        ? ConvaiActionsEditorStrings.LiveSourceTestRunPill
                        : ConvaiActionsEditorStrings.LiveSourceConversationPill;
                    DrawInlinePill(sourcePill, model.Record.IsTestRun ? Theme.Accent : Theme.TextSecondary);

                    if (model.Record.Aborted)
                    {
                        GUILayout.Space(Theme.SpaceXS);
                        DrawInlinePill(ConvaiActionsEditorStrings.LiveAbortedPill, Theme.StatusWarn);
                    }

                }
            }

            for (int j = 0; j < model.Record.Steps.Count; j++)
                DrawTimelineStepRow(model, j, actionWidth);

            GUILayout.Space(Theme.SpaceL);
        }

        private void DrawTimelineStepRow(LiveBatchModel model, int stepIndex, float actionWidth)
        {
            ConvaiActionsSessionLog.StepRecord step = model.Record.Steps[stepIndex];
            using (Theme.TableRowScope(stepIndex, TimelineStepRowHeight))
            {
                Rect row = Theme.ReserveScopeRect(TimelineStepRowHeight);
                bool selected = ReferenceEquals(_liveSelectedBatch, model.Record) &&
                                _liveSelectedStepIndex == stepIndex;
                bool hover = row.Contains(Event.current.mousePosition);
                if (selected || hover)
                    Theme.FillRounded(row, selected ? Theme.CardBgSelected : Theme.CardBgHover, 4f);

                Color statusColor = step.Completed ? StepStatusColor(step.Status) : Theme.Accent;
                Theme.StatusDot(new Rect(row.x + 8f, row.y + 6f, 14f, 18f), statusColor, selected || !step.Completed);

                string status = step.Completed
                    ? ConvaiActionsEditorStrings.DescribeStepStatus(step.Status)
                    : "Running";
                GUI.Label(new Rect(row.x + 28f, row.y + 5f, TimelineResultColumnWidth - 28f, 20f),
                    status, Theme.ReadingLabel);

                GUIContent subject = stepIndex < model.StepSubjects.Count
                    ? model.StepSubjects[stepIndex]
                    : GUIContent.none;
                GUI.Label(new Rect(row.x + TimelineResultColumnWidth + 8f, row.y + 5f,
                    actionWidth - 16f, 20f), subject, Theme.BodyWrapped);

                GUIContent duration = step.Completed
                    ? stepIndex < model.StepDurations.Count
                        ? model.StepDurations[stepIndex]
                        : GUIContent.none
                    : new GUIContent(
                        $"{Math.Max(0d, EditorApplication.timeSinceStartup - step.StartTime):0.0} s",
                        "Elapsed time for the running step.");
                GUI.Label(new Rect(row.x + TimelineResultColumnWidth + actionWidth + 8f, row.y + 5f,
                    TimelineDurationColumnWidth - 16f, 20f), duration, Theme.MicroLabelRight);

                EditorGUIUtility.AddCursorRect(row, MouseCursor.Link);
                if (GUI.Button(row, GUIContent.none, Theme.InvisibleButton))
                {
                    _liveSelectedBatch = model.Record;
                    _liveSelectedStepIndex = stepIndex;
                    Repaint();
                }
            }
        }

        private void DrawSelectedStepDetail()
        {
            if (_liveSelectedBatch == null || _liveSelectedStepIndex < 0 ||
                _liveSelectedStepIndex >= _liveSelectedBatch.Steps.Count)
                return;

            ConvaiActionsSessionLog.StepRecord step = _liveSelectedBatch.Steps[_liveSelectedStepIndex];

            GUILayout.Space(Theme.SpaceXXS);
            GUILayout.Label(ConvaiActionsEditorStrings.LiveStepDetailTitle, Theme.MicroLabel);
            GUILayout.Space(Theme.SpaceXXS);
            using (Theme.PanelScope(step.Completed ? StepStatusColor(step.Status) : Theme.Accent, bottomSpace: 0f))
            {
                if (step.Completed)
                {
                    Theme.WrappedLabel(ConvaiActionsEditorStrings.BuildLiveStepLabel(
                            step.ActionName, step.TargetName,
                            ConvaiActionsEditorStrings.DescribeStepStatus(step.Status), step.DurationMs),
                        Theme.BodyWrapped);

                    if (step.Status != ConvaiActionExecutionStatus.Succeeded)
                    {
                        if (step.FailureReason != ConvaiActionFailureReason.None)
                            Theme.WrappedLabel(step.FailureReason.ToString(), Theme.BodyWrapped);
                        if (!string.IsNullOrEmpty(step.FailureMessage))
                            Theme.WrappedLabel(step.FailureMessage, Theme.BodyWrapped);
                    }
                }
                else
                {
                    double elapsed = EditorApplication.timeSinceStartup - step.StartTime;
                    GUILayout.Label(ConvaiActionsEditorStrings.BuildTestRunRunning(step.ActionName, elapsed),
                        Theme.BodyWrapped);
                }
            }
        }

        private void DrawLiveRegistryCard()
        {
            if (ConvaiEditorSections.Begin(SectionStateHostId, "LiveRegistry",
                ConvaiActionsEditorStrings.LiveRegistryTitle.text, LiveRegistryGlyph, accent: Theme.StatusInfo))
            {
                try
                {
                    using var sectionBody = ConvaiEditorSections.Body();
                    double now = EditorApplication.timeSinceStartup;
                    if (_registry.Rows.Count == 0 && _registry.Removed.Count == 0)
                    {
                        Theme.EmptyState(ConvaiEditorGlyphs.Content, ConvaiActionsEditorStrings.LiveRegistryEmptyTitle,
                    ConvaiActionsEditorStrings.LiveRegistryEmpty.text);
                        return;
                    }

                    for (int i = 0; i < _registry.Rows.Count; i++)
                    {
                        ConvaiActionsLiveRegistryTracker.Row row = _registry.Rows[i];
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            GUILayout.Label(row.Name, Theme.CardName, GUILayout.MinWidth(60f));
                            GUILayout.FlexibleSpace();

                            if (now < row.HighlightUntil)
                            {
                                DrawInlinePill(ConvaiActionsEditorStrings.LiveNewPill, Theme.Accent);
                                GUILayout.Space(Theme.SpaceXS);
                            }

                            DrawInlinePill(row.IsCharacter
                                ? ConvaiActionsEditorStrings.ScanKindCharacterPill
                                : ConvaiActionsEditorStrings.ScanKindObjectPill, Theme.TextMuted);
                            GUILayout.Space(Theme.SpaceXS);
                            DrawInlinePill(row.IsAuthored
                                ? ConvaiActionsEditorStrings.LiveAuthoredPill
                                : ConvaiActionsEditorStrings.LiveRuntimePill, Theme.TextSecondary);
                            GUILayout.Space(Theme.SpaceXS);
                            DrawInlinePill(row.Available
                                ? ConvaiActionsEditorStrings.LiveAvailablePill
                                : ConvaiActionsEditorStrings.LiveUnavailablePill,
                                row.Available ? Theme.StatusReady : Theme.StatusWarn);
                        }
                    }

                    for (int i = 0; i < _registry.Removed.Count; i++)
                    {
                        ConvaiActionsLiveRegistryTracker.RemovedRow removed = _registry.Removed[i];
                        if (now > removed.Until)
                            continue;

                        using (new EditorGUILayout.HorizontalScope())
                        {
                            // The paragraph takes the free width itself, so the pills stay on the right.
                            Theme.WrappedLabel(removed.Name, Theme.MutedWrapped);
                            DrawInlinePill(removed.IsCharacter
                                ? ConvaiActionsEditorStrings.ScanKindCharacterPill
                                : ConvaiActionsEditorStrings.ScanKindObjectPill, Theme.TextMuted);
                            GUILayout.Space(Theme.SpaceXS);
                            DrawInlinePill(ConvaiActionsEditorStrings.LiveRemovedPill, Theme.StatusError);
                        }
                    }
                }
                finally { ConvaiEditorSections.End(); }
            }
        }

        /// <summary>
        ///     Lists the commands that were discarded before anything could run them.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         This card is the one that answers "she just ignored me". Everything else in this
        ///         view is built from dispatcher events, and a dropped command never reaches the
        ///         dispatcher — so for the failure mode that is hardest to diagnose, the window used
        ///         to be perfectly empty and perfectly unhelpful.
        ///     </para>
        ///     <para>
        ///         Newest first, and the explanation is shown in full rather than summarized: it
        ///         already ends in what to do, and truncating it would leave only the part that says
        ///         something went wrong.
        ///     </para>
        /// </remarks>
        private void DrawDroppedCommandsCard()
        {
            IReadOnlyList<ConvaiActionsSessionLog.DropRecord> drops = ConvaiActionsSessionCollector.Log.Drops;

            if (ConvaiEditorSections.Begin(SectionStateHostId, "LiveDropped",
                ConvaiActionsEditorStrings.LiveDroppedTitle.text, LiveDroppedGlyph, accent: Theme.StatusInfo))
            {
                try
                {
                    using var sectionBody = ConvaiEditorSections.Body();
                    if (drops.Count == 0)
                    {
                        Theme.EmptyState(ConvaiEditorGlyphs.Validation, ConvaiActionsEditorStrings.LiveDroppedEmptyTitle,
                    ConvaiActionsEditorStrings.LiveDroppedEmpty.text);
                        return;
                    }

                    for (int i = drops.Count - 1; i >= 0; i--)
                    {
                        ConvaiActionsSessionLog.DropRecord entry = drops[i];
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            GUILayout.Label(entry.TimeLabel, Theme.MicroLabel, GUILayout.Width(56f));
                            DrawInlinePill(ConvaiActionsEditorStrings.LiveDroppedPill, Theme.StatusError);
                            GUILayout.Space(Theme.SpaceS);
                            Theme.WrappedLabel(entry.Explanation, Theme.BodyWrapped);
                        }
                    }
                }
                finally { ConvaiEditorSections.End(); }
            }
        }

        private void DrawFeedbackCard()
        {
            if (ConvaiEditorSections.Begin(SectionStateHostId, "LiveFeedback",
                ConvaiActionsEditorStrings.LiveFeedbackTitle.text, LiveFeedbackGlyph, accent: Theme.StatusInfo))
            {
                try
                {
                    using var sectionBody = ConvaiEditorSections.Body();
                    IReadOnlyList<ConvaiActionsSessionLog.FeedbackRecord> feedback = ConvaiActionsSessionCollector.Log.Feedback;
                    if (feedback.Count == 0)
                    {
                        Theme.EmptyState(ConvaiEditorGlyphs.Events, ConvaiActionsEditorStrings.LiveFeedbackEmptyTitle,
                    ConvaiActionsEditorStrings.LiveFeedbackEmpty.text);
                        return;
                    }

                    Theme.WrappedLabel(ConvaiActionsEditorStrings.LiveFeedbackIntro, Theme.MutedWrapped);
                    GUILayout.Space(Theme.SpaceS);

                    float messageWidth;
                    using (Theme.TableHeaderScope())
                    {
                        Rect header = Theme.ReserveTableHeaderRect();
                        float tableWidth = Mathf.Max(420f, header.width);
                        messageWidth = Mathf.Max(260f,
                            tableWidth - FeedbackTimeColumnWidth - FeedbackDeliveryColumnWidth);
                        Theme.TableHeaderLabel(
                            header, 8f, FeedbackTimeColumnWidth - 16f,
                            ConvaiActionsEditorStrings.LiveFeedbackTimeColumn);
                        Theme.TableHeaderLabel(
                            header, FeedbackTimeColumnWidth + 8f, FeedbackDeliveryColumnWidth - 16f,
                            ConvaiActionsEditorStrings.LiveFeedbackDeliveryColumn);
                        Theme.TableHeaderLabel(
                            header, FeedbackTimeColumnWidth + FeedbackDeliveryColumnWidth + 8f,
                            messageWidth - 16f,
                            ConvaiActionsEditorStrings.LiveFeedbackMessageColumn);
                    }

                    for (int i = feedback.Count - 1; i >= 0; i--)
                    {
                        ConvaiActionsSessionLog.FeedbackRecord entry = feedback[i];
                        float textHeight = Metrics.WrappedHeight(Theme.BodyWrapped, entry.Fact, messageWidth - 16f);
                        float rowHeight = Mathf.Max(FeedbackRowMinHeight, textHeight + 10f);
                        int rowIndex = feedback.Count - 1 - i;
                        using (Theme.TableRowScope(rowIndex, rowHeight))
                        {
                            Rect row = Theme.ReserveScopeRect(rowHeight);
                            GUI.Label(new Rect(row.x + 8f, row.y + 5f, FeedbackTimeColumnWidth - 16f, 20f),
                                entry.TimeLabel, Theme.MicroLabel);

                            GUIContent delivery = entry.Narrated
                                ? ConvaiActionsEditorStrings.LiveNarratedPill
                                : ConvaiActionsEditorStrings.LiveSilentPill;
                            float pillWidth = Theme.PillWidth(delivery);
                            Rect pillRect = new(
                                row.x + FeedbackTimeColumnWidth + 8f,
                                row.y + Mathf.Max(5f, (rowHeight - 16f) * 0.5f),
                                Mathf.Min(pillWidth, FeedbackDeliveryColumnWidth - 16f), 16f);
                            Theme.Pill(pillRect, delivery, entry.Narrated ? Theme.Accent : Theme.TextMuted);

                            GUI.Label(new Rect(
                                    row.x + FeedbackTimeColumnWidth + FeedbackDeliveryColumnWidth + 8f,
                                    row.y + 5f, messageWidth - 16f, rowHeight - 10f),
                                new GUIContent(entry.Fact, ConvaiActionsEditorStrings.LiveFeedbackMessageColumn.tooltip),
                                Theme.BodyWrapped);
                        }
                    }
                }
                finally { ConvaiEditorSections.End(); }
            }
        }

        private static void DrawInlinePill(GUIContent content, Color tint)
        {
            float width = Theme.PillWidth(content);
            Rect rect = GUILayoutUtility.GetRect(width, 16f, GUILayout.Width(width), GUILayout.Height(16f));
            Theme.Pill(rect, content, tint);
        }

        private static Color StepStatusColor(ConvaiActionExecutionStatus status) => status switch
        {
            ConvaiActionExecutionStatus.Succeeded => Theme.StatusReady,
            ConvaiActionExecutionStatus.Unhandled => Theme.TextMuted,
            ConvaiActionExecutionStatus.Canceled => Theme.StatusWarn,
            _ => Theme.StatusError
        };

        #endregion

        #region Cached model building

        /// <summary>Rebuilds the timeline view models only when the collector log's version moved.</summary>
        private void EnsureLiveModels()
        {
            ConvaiActionsSessionLog log = ConvaiActionsSessionCollector.Log;
            if (log.Version == _liveModelVersion)
                return;

            _liveModelVersion = log.Version;
            _liveTimeline.Clear();

            IReadOnlyList<ConvaiActionsSessionLog.BatchRecord> batches = log.Batches;
            for (int i = batches.Count - 1; i >= 0 && _liveTimeline.Count < MaxTimelineBatchesShown; i--)
            {
                ConvaiActionsSessionLog.BatchRecord record = batches[i];
                var model = new LiveBatchModel { Record = record };
                double batchDurationMs = record.Finished ? (record.EndTime - record.StartTime) * 1000d : 0d;
                model.Header = ConvaiActionsEditorStrings.BuildLiveBatchHeader(
                    Mathf.Max(0, record.BatchIndex), record.Steps.Count, batchDurationMs);

                for (int j = 0; j < record.Steps.Count; j++)
                {
                    ConvaiActionsSessionLog.StepRecord step = record.Steps[j];
                    model.StepSubjects.Add(ConvaiActionsEditorStrings.BuildLiveStepSubject(
                        step.ActionName, step.TargetName));
                    model.StepDurations.Add(step.Completed
                        ? ConvaiActionsEditorStrings.BuildLiveStepDuration(step.DurationMs)
                        : null);
                }

                _liveTimeline.Add(model);
            }
        }

        /// <summary>
        ///     Rebuilds the live registry rows from the character's merged runtime config — the
        ///     exact snapshot the dispatcher resolves against. Polled at
        ///     <see cref="RegistrySnapshotIntervalSeconds" /> (component targets register without
        ///     raising an event), never per repaint.
        /// </summary>
        private void RebuildLiveRegistry()
        {
            _liveRegistryPrimed = true;
            if (Target == null)
                return;

            ConvaiActionConfig config = Target.GetRuntimeActionConfig();
            ConvaiActionConfigSource source = Target.GetActionConfigSource();
            double now = EditorApplication.timeSinceStartup;

            var authoredNames = _registryAuthoredNames;
            authoredNames.Clear();
            if (source != null)
            {
                IReadOnlyList<ConvaiActionObjectDefinition> authoredObjects = source.Objects;
                for (int i = 0; authoredObjects != null && i < authoredObjects.Count; i++)
                {
                    string authoredName = authoredObjects[i]?.Name;
                    if (!string.IsNullOrWhiteSpace(authoredName))
                        authoredNames.Add(authoredName);
                }

                IReadOnlyList<ConvaiActionCharacterDefinition> authoredCharacters = source.Characters;
                for (int i = 0; authoredCharacters != null && i < authoredCharacters.Count; i++)
                {
                    string authoredName = authoredCharacters[i]?.Name;
                    if (!string.IsNullOrWhiteSpace(authoredName))
                        authoredNames.Add(authoredName);
                }
            }

            _registryEntries.Clear();
            if (config != null)
            {
                for (int i = 0; i < config.Objects.Count; i++)
                {
                    var entry = config.Objects[i];
                    if (entry != null) _registryEntries.Add(new(entry.Name, false, entry.Available));
                }
                for (int i = 0; i < config.Characters.Count; i++)
                {
                    var entry = config.Characters[i];
                    if (entry != null) _registryEntries.Add(new(entry.Name, true, entry.Available));
                }
            }
            _registry.Update(_registryEntries, authoredNames, now);
        }

        #endregion
    }
}
