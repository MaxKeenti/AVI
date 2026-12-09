using System;
using System.Collections.Generic;
using Convai.Editor.UI;
using Convai.Modules.Emotion.Components;
using Convai.Runtime.Components;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.Emotion.Editor
{
    /// <summary>
    ///     Profiler-style play-mode window plotting a selected character's emotion life over
    ///     time: per-label output scores, the resting mood score (emphasized), and vertical
    ///     markers for <see cref="ConvaiEmotionController.DominantEmotionChanged" />/
    ///     <see cref="ConvaiEmotionController.MoodChanged" /> transitions.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Backed by an <see cref="EmotionTimelineRecorder" />. Samples are pulled from
    ///         <see cref="ConvaiEmotionController.Current" /> on the editor update loop (never a
    ///         bespoke per-frame hook on the character), throttled by the recorder's own sampling
    ///         interval; the window frame repaints it on its live interval while recording. Markers
    ///         are captured by subscribing to the controller's emotion and mood change events on
    ///         <c>Start</c> and unsubscribing on <c>Stop</c>, target change, window close, and
    ///         play-mode exit — no subscription is ever left dangling on a stale controller.
    ///     </para>
    ///     <para>
    ///         Zero overhead when closed; while open, it only samples/repaints while a recording
    ///         is active. Degrades gracefully when the target is destroyed or disabled mid-
    ///         recording: the recording simply stops, no exceptions, no log spam.
    ///     </para>
    /// </remarks>
    internal sealed class ConvaiEmotionTimelineWindow : ConvaiEditorWindow
    {
        private const float ChartHeight = 220f;
        private const float MinWindowSeconds = 5f;
        private const float MaxWindowSeconds = 60f;
        private const float DefaultWindowSeconds = 20f;

        // Properties, not static readonly fields: a captured colour freezes at first access and
        // would keep the dark-skin palette after the user switches Unity to the Light skin.
        private static Color ChartBackground => ConvaiEditorTheme.InnerBg;
        private static Color GridColor => ConvaiEditorTheme.Divider;
        private static Color MoodLineColor => ConvaiEditorTheme.StatusWarn;
        private static Color DominantMarkerColor => ConvaiEditorTheme.Fade(ConvaiEditorTheme.StatusInfo, 0.6f);
        private static Color MoodMarkerColor => ConvaiEditorTheme.Fade(ConvaiEditorTheme.StatusError, 0.6f);

        private static readonly GUIContent WindowSubtitleContent = new("Live character emotion");
        private static readonly GUIContent StartContent = new("Start");
        private static readonly GUIContent StopContent = new("Stop");
        private static readonly GUIContent ClearContent = new("Clear");

        /// <summary>
        ///     Opens the timeline, already watching <paramref name="target" /> when one is given.
        /// </summary>
        /// <remarks>
        ///     Reached from the Emotion editor window's <em>Live</em> mode rather than from the
        ///     Convai menu. The timeline plots one character's emotion life during Play Mode, so
        ///     it is only meaningful once a character is picked — which the Live mode has already
        ///     done — and a top-level menu row put a profiler in front of users who were still
        ///     setting a character up.
        /// </remarks>
        internal static void Open(ConvaiEmotionController target = null)
        {
            ConvaiEmotionTimelineWindow window = GetConvaiWindow<ConvaiEmotionTimelineWindow>();
            if (target != null) window._chooser.SetTarget(target);
        }

        private readonly EmotionTimelineRecorder _recorder = new();

        [SerializeField] private ConvaiEditorCharacterChooser<ConvaiEmotionController> _chooser = new();
        private ConvaiEmotionController _target => _chooser.Target;
        private ConvaiEditorChip _chip;
        private ConvaiEmotionReport _report;
        private bool _reportDirty = true;
        protected override GUIContent HeroChip => _target != null ? _chip.Content : null;
        protected override Color HeroChipTint => _chip.Tint;
        protected override bool HasHeroRow => true;
        protected override void DrawHeroRow(Rect row) => _chooser.DrawHeaderPicker(row);
        private ConvaiEmotionController _subscribedTarget;
        private Color[] _labelColors = Array.Empty<Color>();
        private Vector3[] _pointBuffer;
        private float _windowSeconds = DefaultWindowSeconds;
        private Vector2 _legendScroll;
        private int _recordingRequest;
        private bool _clearRequested;

        protected override string WindowTitle => "Emotion Timeline";
        protected override GUIContent HeroSubtitle => WindowSubtitleContent;
        protected override Vector2 WindowMinSize => new(480f, 420f);
        protected override bool IsLiveContent => _recorder.IsRecording;

        protected override void OnEnable()
        {
            base.OnEnable();
            _chooser ??= new ConvaiEditorCharacterChooser<ConvaiEmotionController>();
            _chooser.EnableHeaderPicker(this, OnTargetChanged, "EmotionTimeline", false, false);
            EditorApplication.hierarchyChanged += InvalidateChooser;
            Undo.undoRedoPerformed += InvalidateChooser;
            Undo.postprocessModifications += OnPostprocessModifications;
            _reportDirty = true;
            _pointBuffer ??= new Vector3[_recorder.SampleCapacity];
            EditorApplication.update += OnEditorUpdate;
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            EditorApplication.hierarchyChanged -= InvalidateChooser;
            Undo.undoRedoPerformed -= InvalidateChooser;
            Undo.postprocessModifications -= OnPostprocessModifications;
            EditorApplication.update -= OnEditorUpdate;

            // Window close: unsubscribe from whatever controller we were listening to. Do not
            // touch recorder history — closing the window should not discard a completed capture.
            StopRecordingAndUnsubscribe();
        }

        protected override void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change != PlayModeStateChange.ExitingPlayMode) return;

            // Play-mode exit: the controller is about to be torn down with the scene, so stop
            // cleanly and clear — a recording made in the session that just ended is stale state
            // for the next one. The frame repaints after this.
            StopRecordingAndUnsubscribe();
            _recorder.Clear();
        }

        private void OnEditorUpdate()
        {
            if (!_recorder.IsRecording) return;

            if (!UnityEngine.Application.isPlaying || _target == null)
            {
                // Target destroyed/disabled or play mode exited mid-recording (B5): stop cleanly,
                // no throw, no error spam.
                StopRecordingAndUnsubscribe();
                Repaint();
                return;
            }

            _recorder.Record(Time.time, _target.Current);
        }

        protected override void DrawBody()
        {
            if (!UnityEngine.Application.isPlaying)
            {
                ConvaiEditorTheme.NotRunningState("Enter Play Mode to record emotions.");
                return;
            }

            if (_target == null)
            {
                _chooser.DrawNoCharacterState(EmotionEditorStrings.NoControllersTitle, EmotionEditorStrings.NoControllersBody);
                return;
            }
            DrawLifecycleControls();

            if (_recorder.SampleCount == 0)
            {
                ConvaiEditorTheme.EmptyState(ConvaiEditorGlyphs.Range,
                    _recorder.IsRecording ? "Recording" : "Nothing Recorded Yet",
                    _recorder.IsRecording
                        ? "Waiting for the first sample."
                        : "Press Start to record this character's emotion life.");
                return;
            }

            Rect chartRect = GUILayoutUtility.GetRect(100f, ChartHeight, GUILayout.ExpandWidth(true));
            DrawChart(chartRect);
            DrawLegend();
        }

        private void OnSelectionChange() => _chooser.FollowSelection();
        private void InvalidateChooser() { _chooser.Invalidate(); _reportDirty = true; Repaint(); }
        private void OnTargetChanged() { StopRecordingAndUnsubscribe(); _reportDirty = true; Repaint(); }

        private UndoPropertyModification[] OnPostprocessModifications(UndoPropertyModification[] modifications)
        {
            if (_target == null) return modifications;
            ConvaiCharacter character = _target.GetComponentInParent<ConvaiCharacter>(true);
            Transform root = character != null ? character.transform : _target.transform;
            foreach (UndoPropertyModification modification in modifications)
            {
                UnityEngine.Object target = modification.currentValue?.target;
                Transform changed = target is Component component ? component.transform : (target as GameObject)?.transform;
                if (changed == null || !changed.IsChildOf(root)) continue;
                _reportDirty = true;
                Repaint();
                break;
            }
            return modifications;
        }

        protected override void RefreshIfDue()
        {
            if (Event.current.type != EventType.Layout) return;
            bool refreshed = _chooser.RefreshIfDue();
            if (!refreshed && !_reportDirty) return;
            if (_reportDirty)
            {
                _report = _target != null ? ConvaiEmotionReport.For(_target) : default;
                _reportDirty = false;
            }
            // Runtime flags are cheap to read; only setup changes rebuild the rig report.
            _chip = _target != null ? _report.ChipFacts.Chip : default;
        }

        protected override void AfterPass()
        {
            base.AfterPass();
            int requested = _recordingRequest;
            _recordingRequest = 0;
            if (requested < 0) StopRecordingAndUnsubscribe();
            else if (requested > 0 && EditorApplication.isPlaying && _target != null) StartRecordingClicked();
            if (_clearRequested) { _clearRequested = false; _recorder.Clear(); }
        }

        private void DrawLifecycleControls()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                // One slot that flips between Start and Stop, sized to the wider label so the row
                // does not shift. Stop is only ever shown while recording, so only Start can be
                // disabled — when there is no character to record.
                bool recording = _recorder.IsRecording;
                float toggleWidth = Mathf.Max(
                    ConvaiEditorTheme.GhostButtonWidth(StartContent),
                    ConvaiEditorTheme.GhostButtonWidth(StopContent));
                Rect toggleRect = GUILayoutUtility.GetRect(toggleWidth, 20f, GUILayout.Width(toggleWidth));
                using (new EditorGUI.DisabledScope(!recording && _target == null))
                {
                    if (ConvaiEditorTheme.GhostButton(toggleRect, recording ? StopContent : StartContent))
                    {
                        _recordingRequest = recording ? -1 : 1;
                    }
                }

                GUILayout.Space(ConvaiEditorTheme.SpaceS);
                float clearWidth = ConvaiEditorTheme.GhostButtonWidth(ClearContent);
                if (ConvaiEditorTheme.GhostButton(
                        GUILayoutUtility.GetRect(clearWidth, 20f, GUILayout.Width(clearWidth)), ClearContent))
                    _clearRequested = true;

                GUILayout.Space(ConvaiEditorTheme.SpaceM);
                GUILayout.Label("Window", GUILayout.Width(50f));
                _windowSeconds = GUILayout.HorizontalSlider(_windowSeconds, MinWindowSeconds, MaxWindowSeconds,
                    GUILayout.Width(100f));
                GUILayout.Label($"{_windowSeconds:F0}s", GUILayout.Width(28f));

                GUILayout.FlexibleSpace();
                GUILayout.Label(_recorder.IsRecording ? "Recording..." : "Stopped", ConvaiEditorTheme.MicroLabel,
                    GUILayout.Width(80f));
            }
        }

        private void StartRecordingClicked()
        {
            if (_target == null) return;
            if (_recorder.IsRecording) StopRecordingAndUnsubscribe();

            _recorder.StartRecording(_target.Current);
            BuildLabelColors();
            SubscribeToTarget(_target);
        }

        private void StopRecordingAndUnsubscribe()
        {
            UnsubscribeFromTarget();
            _recorder.StopRecording();
        }

        private void SubscribeToTarget(ConvaiEmotionController controller)
        {
            if (controller == null) return;

            controller.DominantEmotionChanged += HandleDominantEmotionChanged;
            controller.MoodChanged += HandleMoodChanged;
            _subscribedTarget = controller;
        }

        private void UnsubscribeFromTarget()
        {
            // Unity "fake null" equality handles a destroyed-but-not-collected controller safely.
            if (_subscribedTarget == null)
            {
                _subscribedTarget = null;
                return;
            }

            _subscribedTarget.DominantEmotionChanged -= HandleDominantEmotionChanged;
            _subscribedTarget.MoodChanged -= HandleMoodChanged;
            _subscribedTarget = null;
        }

        private void HandleDominantEmotionChanged(string label, float score)
        {
            if (!_recorder.IsRecording) return;
            _recorder.AddMarker(Time.time, EmotionTimelineRecorder.MarkerKind.Dominant, label);
        }

        private void HandleMoodChanged(string label, float score)
        {
            if (!_recorder.IsRecording) return;
            _recorder.AddMarker(Time.time, EmotionTimelineRecorder.MarkerKind.Mood, label);
        }

        private void BuildLabelColors()
        {
            IReadOnlyList<string> labels = _recorder.Labels;
            _labelColors = new Color[labels.Count];
            for (int i = 0; i < labels.Count; i++)
            {
                float hue = labels.Count > 0 ? (float)i / labels.Count : 0f;
                _labelColors[i] = Color.HSVToRGB(hue, 0.65f, 0.95f);
            }
        }

        private void DrawChart(Rect rect)
        {
            EditorGUI.DrawRect(rect, ChartBackground);

            int sampleCount = _recorder.SampleCount;
            float latestTime = _recorder.GetSampleTime(sampleCount - 1);
            float earliestVisible = latestTime - _windowSeconds;

            float XFor(float t) => rect.xMin + Mathf.Clamp01((t - earliestVisible) / _windowSeconds) * rect.width;
            float YFor(float score) => rect.yMax - Mathf.Clamp01(score) * rect.height;

            for (int i = 0; i <= 4; i++)
            {
                float y = rect.yMin + i * rect.height / 4f;
                EditorGUI.DrawRect(new Rect(rect.xMin, y, rect.width, 1f), GridColor);
            }

            GUI.Label(new Rect(rect.xMin + 4f, rect.yMin + 2f, 160f, 16f), "1.0", ConvaiEditorTheme.MicroLabel);
            GUI.Label(new Rect(rect.xMin + 4f, rect.yMax - 18f, 160f, 16f), "0.0", ConvaiEditorTheme.MicroLabel);
            GUI.Label(new Rect(rect.xMax - 90f, rect.yMax - 18f, 86f, 16f), $"last {_windowSeconds:F0}s",
                ConvaiEditorTheme.MicroLabel);

            IReadOnlyList<string> labels = _recorder.Labels;
            if (_labelColors.Length != labels.Count) BuildLabelColors();

            Handles.BeginGUI();
            for (int labelIndex = 0; labelIndex < labels.Count; labelIndex++)
            {
                if (!HasNonZeroSampleInView(labelIndex, earliestVisible)) continue;
                DrawLabelSeries(rect, labelIndex, earliestVisible, XFor, YFor);
            }

            DrawMoodSeries(rect, earliestVisible, XFor, YFor);
            Handles.EndGUI();

            DrawMarkers(rect, earliestVisible, latestTime, XFor);
        }

        private bool HasNonZeroSampleInView(int labelIndex, float earliestVisible)
        {
            int count = _recorder.SampleCount;
            for (int i = 0; i < count; i++)
            {
                if (_recorder.GetSampleTime(i) < earliestVisible) continue;
                if (_recorder.GetSampleScore(i, labelIndex) > 0f) return true;
            }

            return false;
        }

        private void DrawLabelSeries(Rect rect, int labelIndex, float earliestVisible,
            Func<float, float> xFor, Func<float, float> yFor)
        {
            int pointCount = 0;
            int count = _recorder.SampleCount;
            for (int i = 0; i < count; i++)
            {
                float t = _recorder.GetSampleTime(i);
                if (t < earliestVisible) continue;

                float score = _recorder.GetSampleScore(i, labelIndex);
                _pointBuffer[pointCount++] = new Vector3(xFor(t), Mathf.Clamp(yFor(score), rect.yMin, rect.yMax), 0f);
            }

            if (pointCount < 2) return;

            Handles.color = _labelColors[labelIndex];
            Handles.DrawAAPolyLine(2f, pointCount, _pointBuffer);
        }

        private void DrawMoodSeries(Rect rect, float earliestVisible, Func<float, float> xFor, Func<float, float> yFor)
        {
            int pointCount = 0;
            int count = _recorder.SampleCount;
            for (int i = 0; i < count; i++)
            {
                float t = _recorder.GetSampleTime(i);
                if (t < earliestVisible) continue;

                float score = _recorder.GetSampleMoodScore(i);
                _pointBuffer[pointCount++] = new Vector3(xFor(t), Mathf.Clamp(yFor(score), rect.yMin, rect.yMax), 0f);
            }

            if (pointCount < 2) return;

            Handles.color = MoodLineColor;
            Handles.DrawAAPolyLine(3.5f, pointCount, _pointBuffer);
        }

        private void DrawMarkers(Rect rect, float earliestVisible, float latestTime, Func<float, float> xFor)
        {
            int count = _recorder.MarkerCount;
            for (int i = 0; i < count; i++)
            {
                EmotionTimelineMarker marker = _recorder.GetMarker(i);
                if (marker.Time < earliestVisible || marker.Time > latestTime) continue;

                float x = xFor(marker.Time);
                Color tickColor = marker.Kind == EmotionTimelineRecorder.MarkerKind.Dominant
                    ? DominantMarkerColor
                    : MoodMarkerColor;
                EditorGUI.DrawRect(new Rect(x, rect.yMin, 1f, rect.height), tickColor);

                var hitRect = new Rect(x - 4f, rect.yMin, 8f, 10f);
                string tooltip = $"{marker.Kind}: {marker.Label} @ {marker.Time:F1}s";
                GUI.Label(hitRect, new GUIContent(string.Empty, tooltip));
            }
        }

        private void DrawLegend()
        {
            IReadOnlyList<string> labels = _recorder.Labels;

            ConvaiEditorTheme.GroupCaption("Legend");
            _legendScroll = EditorGUILayout.BeginScrollView(_legendScroll, GUILayout.Height(24f));
            EditorGUILayout.BeginHorizontal();

            for (int i = 0; i < labels.Count; i++)
            {
                Rect swatch = GUILayoutUtility.GetRect(10f, 10f, GUILayout.Width(10f));
                EditorGUI.DrawRect(swatch, i < _labelColors.Length ? _labelColors[i] : Color.gray);
                GUILayout.Label(labels[i], ConvaiEditorTheme.MicroLabel, GUILayout.Width(70f));
            }

            Rect moodSwatch = GUILayoutUtility.GetRect(10f, 10f, GUILayout.Width(10f));
            EditorGUI.DrawRect(moodSwatch, MoodLineColor);
            GUILayout.Label("mood (emphasized)", ConvaiEditorTheme.MicroLabel);

            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndScrollView();
        }
    }
}
