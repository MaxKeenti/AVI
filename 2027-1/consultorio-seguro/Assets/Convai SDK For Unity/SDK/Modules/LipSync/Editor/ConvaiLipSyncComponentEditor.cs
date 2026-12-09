using System;
using System.Collections.Generic;
using Convai.Domain.Models.LipSync;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Modules.LipSync.Profiles;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using Convai.Editor.UI;
using Convai.Shared.Compatibility;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Modules.LipSync.Editor
{
    [CustomEditor(typeof(ConvaiLipSyncComponent))]
    internal sealed class ConvaiLipSyncComponentEditor : ConvaiInspectorEditor
    {
        #region Constants

        private const string SectionCoreSetupId = "CoreSetup";
        private const string SectionPlaybackBehaviorId = "PlaybackBehavior";
        private const string SectionStreamingLatencyId = "StreamingLatency";

        #endregion

        #region Private Fields

        private ConvaiLipSyncComponent _component;

        private ReorderableList _targetMeshesList;

        private SerializedProperty _lockedProfileProp;
        private SerializedProperty _timeOffsetProp;
        private SerializedProperty _fadeOutDurationProp;
        private SerializedProperty _smoothingFactorProp;
        private SerializedProperty _latencyModeProp;
        private SerializedProperty _maxBufferedSecondsProp;
        private SerializedProperty _minResumeHeadroomSecondsProp;
        private SerializedProperty _targetMeshesProp;
        private SerializedProperty _mappingProp;

        private List<ConvaiSetupFinding> _findings = new();
        private ConvaiModuleFindingSeverity _setupWorst;

        private readonly List<SkinnedMeshRenderer> _tempMeshes = new();
        private readonly HashSet<long> _seenMeshIds = new();
        private readonly HashSet<string> _uniqueBlendshapes = new(StringComparer.OrdinalIgnoreCase);

        #endregion

        #region Header

        protected override string Title => "Lip Sync";

        protected override string Subtitle => "Speech-driven mouth animation";

        protected override string EditorStateHostId => "ComponentEditor";

        protected override string Purpose =>
            "Moves the character's mouth with its speech, using the blendshapes on the meshes below and the Lip Sync Map that names them.";
        protected override ConvaiSetupTone Tone => LipSyncSetupTroubleshooter.Tone;
        protected override string TroubleshooterModuleId => LipSyncSetupTroubleshooter.ModuleId;
        protected override ConvaiChipFacts? ChipFacts => SetupFacts(true, _setupWorst,
            busy: _component != null && _component.EngineState != PlaybackState.Idle);

        #endregion

        #region Unity Editor Lifecycle

        protected override void OnEnable()
        {
            base.OnEnable();

            _component = (ConvaiLipSyncComponent)target;
            CacheSerializedProperties();
        }

        private void CacheSerializedProperties()
        {
            _lockedProfileProp = serializedObject.FindProperty("_lockedProfileId");
            _timeOffsetProp = serializedObject.FindProperty("_timeOffset");
            _fadeOutDurationProp = serializedObject.FindProperty("_fadeOutDuration");
            _smoothingFactorProp = serializedObject.FindProperty("_smoothingFactor");
            _latencyModeProp = serializedObject.FindProperty("_latencyMode");
            _maxBufferedSecondsProp = serializedObject.FindProperty("_maxBufferedSeconds");
            _minResumeHeadroomSecondsProp = serializedObject.FindProperty("_minResumeHeadroomSeconds");
            _targetMeshesProp = serializedObject.FindProperty("_targetMeshes");
            _mappingProp = serializedObject.FindProperty("_mapping");
        }

        private void InitializeReorderableList()
        {
            if (_targetMeshesList != null) return;

            _targetMeshesList = new ReorderableList(serializedObject, _targetMeshesProp, true, true, true, true);

            _targetMeshesList.drawHeaderCallback = rect =>
            {
                EditorGUI.LabelField(rect,
                    new GUIContent("Target Meshes", "Blendshape target renderers used by lip sync runtime."));
            };

            _targetMeshesList.drawElementCallback = (rect, index, isActive, isFocused) =>
            {
                SerializedProperty element = _targetMeshesProp.GetArrayElementAtIndex(index);

                rect.y += 2;

                var objRect = new Rect(rect.x, rect.y, rect.width - 110f, EditorGUIUtility.singleLineHeight);
                EditorGUI.PropertyField(objRect, element, GUIContent.none);

                var countRect = new Rect(rect.xMax - 110f, rect.y, 110f, EditorGUIUtility.singleLineHeight);
                var meshRenderer = element.objectReferenceValue as SkinnedMeshRenderer;

                if (meshRenderer != null && meshRenderer.sharedMesh != null)
                {
                    int bsCount = meshRenderer.sharedMesh.blendShapeCount;
                    string label = bsCount > 0 ? $"{bsCount} blendshapes" : "0 blendshapes";
                    Color color = bsCount == 0 ? Theme.StatusError : Theme.Fade(Theme.AccentBright, 0.8f);

                    EditorGUI.LabelField(countRect, label, Theme.MicroLabelRightTinted(color));
                }
                else if (meshRenderer != null)
                {
                    EditorGUI.LabelField(countRect, "No Mesh Data", Theme.MicroLabelRightTinted(Theme.StatusWarn));
                }
                else
                {
                    EditorGUI.LabelField(countRect, "Empty",
                        Theme.MicroLabelRightTinted(Theme.Fade(Theme.TextMuted, 0.5f)));
                }
            };
        }

        /// <summary>Runs the setup checks on the inspector's live, unsaved values.</summary>
        protected override void OnRefresh()
        {
            PopulateAssignedMeshes();
            _findings = LipSyncSetupTroubleshooter.Evaluate(
                _component, _tempMeshes, GetInspectorProfile(),
                _mappingProp.objectReferenceValue as ConvaiLipSyncMapAsset);
            _setupWorst = ConvaiSetupStatus.Worst(_findings);
        }

        protected override void OnBeforeInspectorGUI()
        {
            PopulateAssignedMeshes();
            InitializeReorderableList();
        }

        protected override void DrawBody()
        {
            RunAfterPass(ConvaiSetupStatus.Boxes(_findings, Tone));

            DrawCoreSetupSection();
            DrawPlaybackBehaviorSection();
            DrawStreamingLatencySection();
        }

        #endregion

        #region Editor Blocks

        private void DrawCoreSetupSection()
        {
            DrawSection(SectionCoreSetupId, "Core Setup", ConvaiEditorGlyphs.Profile, () =>
            {
                DrawProfileSelector();

                Rect mappingField = Theme.FieldWithActions(
                    EditMappingButton, _mappingProp.objectReferenceValue != null, null, false, out int mappingClicked);
                EditorGUI.PropertyField(mappingField, _mappingProp, MappingLabel);
                if (mappingClicked == 0) Selection.activeObject = _mappingProp.objectReferenceValue;

                switch (Theme.GhostButtonRow(CreateMappingButton, ValidatorButton))
                {
                    case 0:
                        CreateMappingAsset();
                        break;
                    case 1:
                        ConvaiLipSyncMapDebugWindow.ShowFor(_component);
                        break;
                }

                EditorGUILayout.Space(Theme.SpaceS);

                _targetMeshesList.DoLayoutList();

                int count = _tempMeshes.Count > 0 ? GetTotalUniqueBlendshapeCount() : 0;
                if (count > 0)
                    ConvaiSetupStatus.Row(ConvaiModuleFindingSeverity.Ok, "Meshes Found",
                        $"{_tempMeshes.Count} meshes, {count} blendshapes", Tone);

                if (_tempMeshes.Count > 0 && Theme.GhostButtonRow(AutoFindButton) == 0)
                    EditorApplication.delayCall += AutoFindMeshesInHierarchy;
            });
        }

        private static readonly GUIContent MappingLabel = new("Lip Sync Map", "The Lip Sync Map for the selected profile.");
        private static readonly GUIContent EditMappingButton = new("Edit");
        private static readonly GUIContent CreateMappingButton = new("Create New");

        private static readonly GUIContent ValidatorButton =
            new("Open Lip Sync Validator", "Open the Lip Sync Validator to check blendshape mappings.");

        private static readonly GUIContent AutoFindButton = new("Auto-Find");

        private void DrawPlaybackBehaviorSection()
        {
            DrawSection(SectionPlaybackBehaviorId, "Playback & Behavior", ConvaiEditorGlyphs.Motion, () =>
            {
                EditorGUILayout.PropertyField(_smoothingFactorProp,
                    new GUIContent("Lip Smoothing", "Reduces high-frequency jitter in lip movements."));
                EditorGUILayout.PropertyField(_fadeOutDurationProp,
                    new GUIContent("Fade Transition", "Duration of the blend back to the neutral pose in seconds."));
                if (_timeOffsetProp != null)
                {
                    EditorGUILayout.PropertyField(_timeOffsetProp,
                        new GUIContent("A/V Sync Offset", "Fine-tune the audio-visual synchronization in seconds."));
                }
            });
        }

        private void DrawStreamingLatencySection()
        {
            DrawSection(SectionStreamingLatencyId, "Streaming & Latency", ConvaiEditorGlyphs.Routing, () =>
            {
                EditorGUI.BeginChangeCheck();
                EditorGUILayout.PropertyField(_latencyModeProp,
                    new GUIContent("Latency Mode",
                        "Preset strategies governing network resilience vs. playback delay. 'Balanced' (0.12s headroom) is highly recommended for general use."));
                if (EditorGUI.EndChangeCheck()) ApplyLatencyPresetForMode(_latencyModeProp.intValue);
                if (_latencyModeProp.intValue == (int)LipSyncLatencyMode.Custom)
                {
                    EditorGUI.indentLevel++;
                    EditorGUILayout.PropertyField(_maxBufferedSecondsProp,
                        new GUIContent("Max Buffered (s)",
                            "Maximum amount (in seconds) of upcoming lip sync data to hold in memory. Higher values consume more memory but offer a deeper safety net against persistent lag."));
                    EditorGUILayout.PropertyField(_minResumeHeadroomSecondsProp,
                        new GUIContent("Resume Headroom (s)",
                            "The minimum data cushion (in seconds) that must be received after a network stall before playback resumes. Lower values feel real-time but stutter heavily on bad connections."));
                    EditorGUI.indentLevel--;
                }

                DrawDriftMonitorLink();
            }, defaultExpanded: false);
        }

        /// <summary>
        ///     The way into the drift monitor. It sits here, under the settings that decide how far
        ///     the mouth can run from the voice, because that is the only place the measurement is
        ///     worth anything — it used to be a top-level Convai menu row, which offered a
        ///     measurement instrument to every user as if it were a setup step.
        /// </summary>
        private static void DrawDriftMonitorLink()
        {
            EditorGUILayout.Space(Theme.SpaceXS);
            if (Theme.GhostButtonRow(DriftMonitorButtonContent) == 0)
                ConvaiLipSyncDriftMonitorWindow.Open();
        }

        private static readonly GUIContent DriftMonitorButtonContent = new(
            "Open Lip Sync Drift Monitor",
            "Charts how far the mouth is running ahead of or behind the voice while you play, and "
            + "lets you trial an offset before you commit to it.");

        private void ApplyLatencyPresetForMode(int latencyModeValue)
        {
            if (_maxBufferedSecondsProp == null || _minResumeHeadroomSecondsProp == null) return;

            switch ((LipSyncLatencyMode)latencyModeValue)
            {
                case LipSyncLatencyMode.UltraLowLatency:
                    _maxBufferedSecondsProp.floatValue = 1f;
                    _minResumeHeadroomSecondsProp.floatValue = 0.05f;
                    break;
                case LipSyncLatencyMode.Balanced:
                    _maxBufferedSecondsProp.floatValue = 3f;
                    _minResumeHeadroomSecondsProp.floatValue = 0.12f;
                    break;
                case LipSyncLatencyMode.NetworkSafe:
                    _maxBufferedSecondsProp.floatValue = 6f;
                    _minResumeHeadroomSecondsProp.floatValue = 0.25f;
                    break;
                case LipSyncLatencyMode.Custom:
                    break;
            }
        }

        #endregion

        #region Live Status Section

        /// <summary>Draws a progress bar for played and buffered portions of the active stream window.</summary>
        private static void DrawStreamProgressBar(float elapsed, float remaining)
        {
            const float barHeight = 10f;
            const float legendHeight = 14f;

            float total = elapsed + Mathf.Max(0f, remaining);
            if (total <= 0f) return;

            float playedRatio = elapsed / total;
            float bufferedRatio = remaining / total;

            Rect barRect = GUILayoutUtility.GetRect(GUIContent.none, GUIStyle.none, GUILayout.Height(barHeight));
            float w = barRect.width;

            float x = barRect.x;
            if (playedRatio > 0f)
            {
                float segW = w * playedRatio;
                EditorGUI.DrawRect(new Rect(x, barRect.y, segW, barRect.height), Theme.Accent);
                x += segW;
            }

            if (bufferedRatio > 0f)
            {
                float segW = w * bufferedRatio;
                EditorGUI.DrawRect(new Rect(x, barRect.y, segW, barRect.height), Theme.StatusInfo);
            }

            GUILayout.Space(Theme.SpaceXXS);
            Rect legendRect = GUILayoutUtility.GetRect(1f, legendHeight);
            float legendX = legendRect.x;
            float swatchSize = 8f;
            float gap = Theme.SpaceS;

            void DrawLegendSwatch(Color c, string label)
            {
                EditorGUI.DrawRect(
                    new Rect(legendX, legendRect.y + ((legendRect.height - swatchSize) * 0.5f), swatchSize, swatchSize),
                    c);
                legendX += swatchSize + 4f;
                GUI.Label(new Rect(legendX, legendRect.y, 120f, legendRect.height), label, Theme.MicroLabel);
                legendX += 52f + gap;
            }

            DrawLegendSwatch(Theme.Accent, "Played");
            DrawLegendSwatch(Theme.StatusInfo, "Buffered");
        }

        protected override bool HasLiveRows => true;

        /// <summary>
        ///     Accent-tinted while speaking, plain card surface otherwise — the same "this is live"
        ///     signal the Vision live sections use.
        /// </summary>
        protected override Color? LiveBackground =>
            _component != null && _component.IsPlaying ? Theme.Tint(Theme.Accent) : (Color?)null;

        private static readonly GUIContent StateLabel = new("State", "What the lip sync playback is doing now.");
        private static readonly GUIContent ProfileLabel = new("Profile", "The profile the component is running.");

        protected override void DrawLiveRows()
        {
            PlaybackState state = _component.EngineState;
            Color stateColor = state switch
            {
                PlaybackState.FadingOut => Theme.StatusWarn,
                PlaybackState.Playing => Theme.Accent,
                PlaybackState.Starving => Theme.StatusWarn,
                PlaybackState.Buffering => Theme.StatusInfo,
                _ => Theme.StatusIdle
            };
            string stateText = state switch
            {
                PlaybackState.FadingOut => "Fading Out",
                PlaybackState.Playing => "Playing",
                PlaybackState.Starving => "Waiting For Data",
                PlaybackState.Buffering => "Buffering",
                _ => ConvaiEditorChips.Idle.Content.text
            };
            Theme.KeyValueRow(StateLabel, stateText, stateColor);
            Theme.KeyValueRow(ProfileLabel, _component.ActiveProfile.ToString(), Theme.StatusInfo);

            GUILayout.Space(Theme.SpaceS);

            float remaining = _component.GetTalkingTimeRemaining();
            float elapsed = _component.GetTalkingTimeElapsed();
            float totalStream = _component.GetTotalStreamDuration();
            float headroom = _component.GetHeadroom();
            float bufferWindow = _component.GetTotalBufferedDuration();

            float bufferWindowTotal = elapsed + Mathf.Max(0f, remaining);
            if (bufferWindowTotal > 0f)
            {
                DrawStreamProgressBar(elapsed, remaining);
                GUILayout.Space(Theme.SpaceS);
            }

            const float cellWidth = 90f;
            Color defaultValColor = Theme.TextPrimary;
            EditorGUILayout.BeginHorizontal();
            Theme.LiveCell("Elapsed Time", $"{elapsed:F2} s", defaultValColor, cellWidth);
            Theme.LiveCell("Remaining", $"{Mathf.Max(0f, remaining):F2} s", defaultValColor, cellWidth);
            Theme.LiveCell("Received Data", $"{totalStream:F2} s", defaultValColor, cellWidth);
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(Theme.SpaceS);
            EditorGUILayout.BeginHorizontal();
            Color headroomColor = headroom > 0.1f ? Theme.AccentBright : headroom > 0f ? Theme.StatusWarn : Theme.StatusError;
            Theme.LiveCell("Headroom", $"{headroom * 1000f:F0} ms", headroomColor, cellWidth, headroom < 0.1f);
            Theme.LiveCell("Buffer Size", $"{bufferWindow:F2} s", Theme.StatusInfo, cellWidth);

            string talkingStr = _component.IsTalking ? "Yes" : "No";
            Color talkingColor = _component.IsTalking ? Theme.AccentBright : defaultValColor;
            Theme.LiveCell("Speaking", talkingStr, talkingColor, cellWidth, _component.IsTalking);
            EditorGUILayout.EndHorizontal();
        }

        #endregion

        #region Helper Methods

        private void PopulateAssignedMeshes()
        {
            _tempMeshes.Clear();
            _seenMeshIds.Clear();

            if (_targetMeshesProp == null || !_targetMeshesProp.isArray) return;

            for (int i = 0; i < _targetMeshesProp.arraySize; i++)
            {
                var mesh = _targetMeshesProp.GetArrayElementAtIndex(i).objectReferenceValue as SkinnedMeshRenderer;
                if (mesh == null || !_seenMeshIds.Add(ConvaiObjectId.Of(mesh))) continue;
                _tempMeshes.Add(mesh);
            }
        }

        private int GetTotalUniqueBlendshapeCount()
        {
            _uniqueBlendshapes.Clear();
            for (int i = 0; i < _tempMeshes.Count; i++)
            {
                SkinnedMeshRenderer mesh = _tempMeshes[i];
                if (mesh == null || mesh.sharedMesh == null) continue;

                Mesh sharedMesh = mesh.sharedMesh;
                for (int j = 0; j < sharedMesh.blendShapeCount; j++)
                    _uniqueBlendshapes.Add(sharedMesh.GetBlendShapeName(j));
            }

            return _uniqueBlendshapes.Count;
        }

        private void AutoFindMeshesInHierarchy()
        {
            if (this == null || _component == null) return;
            Undo.RecordObject(_component, "Auto-Find Lip Sync Meshes");
            AutoFindMeshes();
            EditorUtility.SetDirty(_component);
            InvalidateRefresh();
        }

        private void AutoFindMeshes()
        {
            List<SkinnedMeshRenderer> discovered = ConvaiLipSyncMeshDiscovery.FindMeshes(_component.transform);
            _targetMeshesProp.ClearArray();
            for (int i = 0; i < discovered.Count; i++)
            {
                _targetMeshesProp.InsertArrayElementAtIndex(i);
                _targetMeshesProp.GetArrayElementAtIndex(i).objectReferenceValue = discovered[i];
            }

            serializedObject.ApplyModifiedProperties();
        }

        private void CreateMappingAsset()
        {
            string defaultName = "ConvaiLipSyncMapAsset";
            string path = EditorUtility.SaveFilePanelInProject(
                "Create Lip Sync Map",
                defaultName,
                "asset",
                "Create a Lip Sync Map asset.");
            if (string.IsNullOrWhiteSpace(path)) return;

            var asset = CreateInstance<ConvaiLipSyncMapAsset>();
            var so = new SerializedObject(asset);
            SerializedProperty targetProfileId = so.FindProperty("_targetProfileId");
            if (targetProfileId != null) targetProfileId.stringValue = GetInspectorProfile().Value;
            so.ApplyModifiedPropertiesWithoutUndo();
            asset.InitializeWithDefaults();
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();
            _mappingProp.objectReferenceValue = asset;
            serializedObject.ApplyModifiedProperties();
            InvalidateRefresh();
            EditorGUIUtility.PingObject(asset);
        }

        private LipSyncProfileId GetInspectorProfile()
        {
            return _lockedProfileProp != null
                ? new LipSyncProfileId(_lockedProfileProp.stringValue)
                : _component.ActiveProfile;
        }

        private void DrawProfileSelector()
        {
            IReadOnlyList<ConvaiLipSyncProfile> profiles = LipSyncProfileCatalog.GetProfiles();
            string currentId = LipSyncProfileId.Normalize(_lockedProfileProp.stringValue);

            if (profiles == null || profiles.Count == 0)
            {
                EditorGUILayout.PropertyField(_lockedProfileProp, new GUIContent("Profile ID"));
                return;
            }

            string[] labels = new string[profiles.Count];
            int selectedIndex = -1;
            for (int i = 0; i < profiles.Count; i++)
            {
                ConvaiLipSyncProfile profile = profiles[i];
                labels[i] = profile.DisplayName;
                if (string.Equals(profile.ProfileId.Value, currentId, StringComparison.Ordinal)) selectedIndex = i;
            }

            int fallbackIndex = selectedIndex >= 0 ? selectedIndex : 0;
            EditorGUI.BeginChangeCheck();
            int nextIndex = EditorGUILayout.Popup(
                new GUIContent("Profile", "Locked rig profile for this component."),
                fallbackIndex,
                labels);
            if (EditorGUI.EndChangeCheck() && nextIndex >= 0 && nextIndex < profiles.Count)
                _lockedProfileProp.stringValue = profiles[nextIndex].ProfileId.Value;
        }

        #endregion
    }
}
