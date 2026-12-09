using System.Collections.Generic;
using Convai.Domain.Abstractions;
using System.Globalization;
using System.IO;
using System.Text;
using Convai.Editor.UI;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.LipSync.Editor
{
    /// <summary>
    ///     Live readout of a character's lip sync playback: the audio timeline position and the
    ///     clock driving it, buffered and headroom seconds, a lifecycle event log, and a live A/V
    ///     offset slider for calibrating perceived sync by eye.
    /// </summary>
    internal sealed class ConvaiLipSyncDriftMonitorWindow : ConvaiEditorWindow
    {
        private static readonly GUIContent WindowSubtitleContent = new(
            "Where a character's lip sync is on its audio timeline, live");

        [SerializeField] private ConvaiEditorCharacterChooser<ConvaiLipSyncComponent> _chooser = new();
        protected override bool HasHeroRow => true;
        protected override void DrawHeroRow(Rect row) => _chooser.DrawHeaderPicker(row);
        private bool _clearRequested;
        private bool? _monitorRequested;
        private readonly List<LipSyncDriftSample> _samples = new();
        private readonly List<LipSyncDriftEvent> _events = new();

        private string _selectedCharacterId;
        private bool _useOffsetOverride;
        private float _offsetOverrideMs = -30f;
        private bool _logSummaryToConsole;
        private double _nextSummaryTime;
        private bool _exportRequested;
        private Vector2 _eventScroll;

        /// <summary>
        ///     Opens the drift monitor. Reached from the Lip Sync component's
        ///     <em>Streaming &amp; Latency</em> section rather than from the Convai menu: the
        ///     monitor measures one character's audio-to-viseme offset, so it only means anything
        ///     next to the settings that produce that offset, and a top-level menu row offered it
        ///     to every user as though it were a step in setup.
        /// </summary>
        public static void Open() => GetConvaiWindow<ConvaiLipSyncDriftMonitorWindow>();

        protected override string WindowTitle => "Lip Sync Drift Monitor";
        protected override GUIContent HeroSubtitle => WindowSubtitleContent;
        protected override Vector2 WindowMinSize => new(520f, 420f);
        protected override bool IsLiveContent => LipSyncDriftMonitor.Enabled && EditorApplication.isPlaying;

        protected override void OnEnable()
        {
            base.OnEnable();
            _chooser ??= new ConvaiEditorCharacterChooser<ConvaiLipSyncComponent>();
            _chooser.EnableHeaderPicker(this, OnTargetChanged, "LipSyncDriftMonitor", false, false);
            EditorApplication.hierarchyChanged += InvalidateChooser;
            Undo.undoRedoPerformed += InvalidateChooser;
            EditorApplication.update += OnEditorUpdate;
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            EditorApplication.hierarchyChanged -= InvalidateChooser;
            Undo.undoRedoPerformed -= InvalidateChooser;
            EditorApplication.update -= OnEditorUpdate;
            // Leave playback untouched when the window closes: drop the live override and stop sampling.
            LipSyncDriftMonitor.TimeOffsetOverrideSeconds = null;
            LipSyncDriftMonitor.Enabled = false;
        }

        /// <summary>Paces the console summary. The frame owns the live repaint.</summary>
        private void OnEditorUpdate()
        {
            if (!_logSummaryToConsole || !LipSyncDriftMonitor.Enabled || !EditorApplication.isPlaying) return;

            if (EditorApplication.timeSinceStartup >= _nextSummaryTime)
            {
                _nextSummaryTime = EditorApplication.timeSinceStartup + 1d;
                LogSummary();
            }
        }

        protected override void RefreshIfDue()
        {
            // Refresh data caches only during Layout so the control structure (and data the
            // controls are laid out for) is identical between the Layout and Repaint passes;
            // refreshing mid-frame causes "Invalid GUILayout state" errors.
            if (Event.current.type != EventType.Layout) return;

            if (_chooser.RefreshIfDue()) _selectedCharacterId = TrackIdOf(_chooser.Target);
            if (EditorApplication.isPlaying && !string.IsNullOrEmpty(_selectedCharacterId))
            {
                LipSyncDriftMonitor.CopySamples(_selectedCharacterId, _samples);
                LipSyncDriftMonitor.CopyEvents(_selectedCharacterId, _events);
            }
            else
            {
                _samples.Clear();
                _events.Clear();
            }
        }

        protected override void DrawBody()
        {
            DrawToolbar();
            if (!EditorApplication.isPlaying)
            {
                ConvaiEditorTheme.NotRunningState("Enter Play Mode and talk to a character to see its lip sync timing.");
                return;
            }
            if (_chooser.Target == null)
            {
                _chooser.DrawNoCharacterState("No Characters With Lip Sync", "No character in the open scenes has a Lip Sync component.");
                return;
            }
            if (!LipSyncDriftMonitor.Enabled || _samples.Count == 0)
            {
                ConvaiEditorTheme.EmptyState(ConvaiEditorGlyphs.Live,
                    LipSyncDriftMonitor.Enabled ? "Waiting For Activity" : "Monitoring Is Off",
                    LipSyncDriftMonitor.Enabled ? "Talk to the character to start sampling." : "Turn Monitor on, then talk to the character.");
                return;
            }
            DrawStats();
            DrawOffsetControls();
            DrawEventLog();
        }

        protected override void AfterPass()
        {
            base.AfterPass();
            if (_monitorRequested.HasValue)
            {
                LipSyncDriftMonitor.Enabled = _monitorRequested.Value;
                _monitorRequested = null;
                if (!LipSyncDriftMonitor.Enabled) LipSyncDriftMonitor.TimeOffsetOverrideSeconds = null;
                Repaint();
            }
            if (_clearRequested)
            {
                _clearRequested = false;
                if (EditorApplication.isPlaying && (_samples.Count > 0 || _events.Count > 0)) LipSyncDriftMonitor.Clear();
                _samples.Clear();
                _events.Clear();
                Repaint();
            }

            // The save panel is modal; opened from inside the frame's layout groups it would
            // corrupt the group stack, so the click is applied once the pass has closed them.
            if (!_exportRequested) return;
            _exportRequested = false;
            if (EditorApplication.isPlaying && _samples.Count > 0) ExportCsv();
        }

        private static readonly GUIContent MonitorChip = new("Monitor");
        private static readonly GUIContent ConsoleSummaryChip = new("Console Summary");
        private static readonly GUIContent ExportCsvButton = new("Export CSV");
        private static readonly GUIContent ClearButton = new("Clear");

        /// <summary>Monitoring controls and actions, with data-dependent actions disabled when unavailable.</summary>
        private void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(ConvaiEditorTheme.ContentInset);
                bool enabled = EditorGUILayout.ToggleLeft(MonitorChip, LipSyncDriftMonitor.Enabled, GUILayout.Width(90f));
                if (enabled != LipSyncDriftMonitor.Enabled)
                {
                    _monitorRequested = enabled;
                }
                _logSummaryToConsole = EditorGUILayout.ToggleLeft(ConsoleSummaryChip, _logSummaryToConsole, GUILayout.Width(145f));
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(!EditorApplication.isPlaying || _samples.Count == 0))
                    if (ConvaiEditorTheme.GhostButtonInline(ExportCsvButton)) _exportRequested = true;
                GUILayout.Space(ConvaiEditorTheme.SpaceS);
                using (new EditorGUI.DisabledScope(!EditorApplication.isPlaying || (_samples.Count == 0 && _events.Count == 0)))
                    if (ConvaiEditorTheme.GhostButtonInline(ClearButton)) _clearRequested = true;
            }
            GUILayout.Space(ConvaiEditorTheme.SpaceXS);
        }

        /// <summary>The identity on the selected component's own object, matching the runtime monitor key.</summary>
        internal static string TrackIdOf(Component target)
        {
            if (target == null) return null;
            string id = target.GetComponent<ICharacterIdentitySource>()?.CharacterId?.Trim();
            return string.IsNullOrEmpty(id) ? null : id;
        }

        private void OnTargetChanged()
        {
            _selectedCharacterId = TrackIdOf(_chooser.Target);
            _samples.Clear();
            _events.Clear();
            Repaint();
        }
        private void OnSelectionChange() => _chooser.FollowSelection();
        private void InvalidateChooser() { _chooser.Invalidate(); Repaint(); }
        protected override void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            _chooser.Invalidate();
            OnTargetChanged();
        }

        private void DrawStats()
        {
            LipSyncDriftSample latest = _samples.Count > 0 ? _samples[^1] : default;

            EditorGUILayout.BeginHorizontal();

            GUILayout.Label(
                latest.AudioActive ? $"{latest.AudioTargetSeconds:F2} s" : "— s",
                ConvaiEditorTheme.MetricNumberTinted(
                    latest.AudioActive ? ConvaiEditorTheme.StatusReady : ConvaiEditorTheme.TextMuted),
                GUILayout.Width(110f));

            EditorGUILayout.BeginVertical();
            GUILayout.Label(
                $"state {latest.State}   audio {(latest.AudioActive ? "playing" : "idle")}   clock {latest.ClockMode}",
                ConvaiEditorTheme.MicroLabel);
            GUILayout.Label(
                $"buffered {latest.BufferedSeconds:F2}s   headroom {latest.HeadroomSeconds:F2}s",
                ConvaiEditorTheme.MicroLabel);
            EditorGUILayout.EndVertical();

            EditorGUILayout.EndHorizontal();
        }

        private void DrawOffsetControls()
        {
            EditorGUILayout.BeginHorizontal();

            bool useOverride = EditorGUILayout.ToggleLeft("Offset Override (Live)", _useOffsetOverride,
                GUILayout.Width(170f));
            using (new EditorGUI.DisabledScope(!useOverride))
            {
                float newValue = EditorGUILayout.Slider(_offsetOverrideMs, -150f, 150f);
                GUILayout.Label("ms", GUILayout.Width(24f));
                if (useOverride && !Mathf.Approximately(newValue, _offsetOverrideMs)) _offsetOverrideMs = newValue;
            }

            EditorGUILayout.EndHorizontal();
            ConvaiEditorTheme.WrappedLabel(
                "Negative = mouth leads audio (default -30 ms). Tune by eye; the value applies only while this window is open.",
                ConvaiEditorTheme.CaptionWrapped);

            if (useOverride != _useOffsetOverride) _useOffsetOverride = useOverride;
            LipSyncDriftMonitor.TimeOffsetOverrideSeconds =
                _useOffsetOverride ? _offsetOverrideMs / 1000f : null;
        }

        private static readonly GUIContent EventsTitle = new("Events");

        private void DrawEventLog()
        {
            using (ConvaiEditorSections.Fixed(ConvaiEditorGlyphs.Events, EventsTitle))
            {
                _eventScroll = EditorGUILayout.BeginScrollView(_eventScroll, GUILayout.MinHeight(70f));
                for (int i = _events.Count - 1; i >= 0 && i >= _events.Count - 40; i--)
                    GUILayout.Label($"[{_events[i].TimeSeconds:F2}s] {_events[i].Label}", ConvaiEditorTheme.MicroLabel);
                EditorGUILayout.EndScrollView();
            }
        }

        private void LogSummary()
        {
            if (string.IsNullOrEmpty(_selectedCharacterId) || _samples.Count == 0) return;

            LipSyncDriftSample latest = _samples[^1];
            Debug.Log(
                $"[LipSyncDrift] char='{_selectedCharacterId}' state={latest.State} clock={latest.ClockMode} " +
                $"target={latest.AudioTargetSeconds:F2}s buffered={latest.BufferedSeconds:F2}s " +
                $"headroom={latest.HeadroomSeconds:F2}s");
        }

        private void ExportCsv()
        {
            if (string.IsNullOrEmpty(_selectedCharacterId) || _samples.Count == 0)
            {
                ConvaiEditorFeedback.ReportLater("Nothing To Export", "No drift samples have been recorded yet.");
                return;
            }

            string path = EditorUtility.SaveFilePanel("Export Drift Samples", "",
                $"lipsync-drift-{_selectedCharacterId}", "csv");
            if (string.IsNullOrEmpty(path)) return;

            var sb = new StringBuilder();
            sb.AppendLine("time_s,audio_target_s,buffered_s,headroom_s,state,clock_mode,audio_active");
            foreach (LipSyncDriftSample s in _samples)
            {
                sb.AppendLine(string.Join(",",
                    s.TimeSeconds.ToString("F4", CultureInfo.InvariantCulture),
                    s.AudioTargetSeconds.ToString("F4", CultureInfo.InvariantCulture),
                    s.BufferedSeconds.ToString("F3", CultureInfo.InvariantCulture),
                    s.HeadroomSeconds.ToString("F3", CultureInfo.InvariantCulture),
                    s.State.ToString(),
                    s.ClockMode.ToString(),
                    s.AudioActive ? "1" : "0"));
            }

            sb.AppendLine();
            sb.AppendLine("event_time_s,label");
            foreach (LipSyncDriftEvent e in _events)
                sb.AppendLine($"{e.TimeSeconds.ToString("F4", CultureInfo.InvariantCulture)},\"{e.Label}\"");

            File.WriteAllText(path, sb.ToString());
            EditorUtility.RevealInFinder(path);
        }
    }
}
