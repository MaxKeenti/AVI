using System;
using System.Collections.Generic;
using Convai.Domain.Embodiment.Readings;
using Convai.Editor.Diagnostics;
using Convai.Editor.Embodiment.Setup;
using Convai.Editor.UI;
using Convai.Modules.Embodiment.Presets;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Embodiment
{
    /// <summary>Which view the embodiment window is showing.</summary>
    internal enum ConvaiEmbodimentWindowMode
    {
        /// <summary>Get a character working: rig, features, one-click setup.</summary>
        Setup = 0,

        /// <summary>Which preset assets exist and whether they are valid.</summary>
        Presets = 1,

        /// <summary>What the character is doing right now, in Play Mode.</summary>
        Live = 2
    }

    /// <summary>
    ///     One window for setting up a Convai character's expressive features and watching them run.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Replaces the need to know that gaze, emotion and body animation are three separate
    ///         products with three separate windows, and supersedes the old Embodiment Live Inspector —
    ///         which was filed under a Developer menu <em>and</em> compiled out behind a define that
    ///         was set nowhere, so it had no entry point at all.
    ///     </para>
    ///     <para>
    ///         The per-feature windows stay: this one answers "is my character set up and what is it
    ///         doing", and links out to them for deep tuning.
    ///     </para>
    ///     <para>
    ///         A mode window rather than a feature window: it works on any GameObject, picked with its
    ///         own field or followed from the Hierarchy, not on one component type from a scene list.
    ///         It lays out its own panes so the mode bar and the picker stay put while a mode scrolls.
    ///     </para>
    /// </remarks>
    internal sealed class ConvaiEmbodimentWindow : ConvaiModeEditorWindow<ConvaiEmbodimentWindowMode>
    {
        private const string SectionHostId = "EmbodimentEditor";

        #region Cached content

        /// <summary>Tab labels, in <see cref="ConvaiEmbodimentWindowMode" /> order.</summary>
        private static readonly GUIContent[] ModeTabLabels =
        {
            new("Setup", "Get this character's expressive features working."),
            new("Presets", "Preset assets in this project and whether they are valid."),
            new("Live", "What the character is doing right now, in Play Mode.")
        };

        private static readonly GUIContent WindowSubtitleContent = new("Set up a character's gaze, emotion and body");

        private static readonly GUIContent SetUpCharacterContent = new("Set Up This Character");
        private static readonly GUIContent CreatePresetContent = new("Create A Preset");
        private static readonly GUIContent SelectContent = new("Select");
        private static readonly GUIContent AddContent = new("Add");

        private static readonly GUIContent StateLabel = new("State");
        private static readonly GUIContent BlendingToLabel = new("Blending To");
        private static readonly GUIContent TimeInStateLabel = new("Time In State");
        private static readonly GUIContent EnergyLabel = new("Energy");

        #endregion

        [SerializeField] private ConvaiEditorCharacterChooser<ConvaiCharacter> _chooser = new();
        private GameObject _character => _chooser.Subject;
        protected override bool HasHeroRow => true;
        protected override void DrawHeroRow(Rect row) => _chooser.DrawHeaderPicker(row);
        protected override GUIContent HeroChip => _character != null ? _rigReport.Chip.Content : null;
        protected override Color HeroChipTint => _rigReport.Chip.Tint;
        private Action _drawMode;

        /// <summary>
        ///     What the current mode shows about <see cref="_character" />, rebuilt in
        ///     <see cref="RefreshIfDue" /> on a throttle, when the character or the mode changes, and
        ///     after anything that can change the answer — adding an Animator or the rig component,
        ///     swapping the model, an undo.
        /// </summary>
        private ConvaiEditorRefreshTimer _refreshTimer;

        private bool _cacheValid;
        private bool _rigDirty = true;
        private GameObject _cachedFor;

        /// <summary>Setup mode: the rig report.</summary>
        private EmbodimentSetupReport _rigReport;

        /// <summary>Setup mode: each catalog feature's controller on the character, or null.</summary>
        private Component[] _features = System.Array.Empty<Component>();

        /// <summary>Presets mode: every preset asset in the project with its setup chip.</summary>
        private readonly List<(ConvaiEmbodimentPreset Preset, ConvaiEditorChip Chip)> _presets = new();

        /// <summary>Live mode: the running character's context.</summary>
        private EmbodimentContext _context;

        protected override string WindowTitle => "Embodiment Editor";
        protected override GUIContent HeroSubtitle => WindowSubtitleContent;
        protected override Vector2 WindowMinSize => new(420f, 480f);
        protected override bool UsesPaddedScrollBody => false;

        protected override bool IsLiveContent =>
            EditorApplication.isPlaying && Mode == ConvaiEmbodimentWindowMode.Live;

        protected override string StateOwner => "EmbodimentEditor";
        protected override ConvaiEmbodimentWindowMode DefaultMode => ConvaiEmbodimentWindowMode.Setup;
        protected override GUIContent[] ModeTabs => ModeTabLabels;

        [MenuItem(ConvaiEditorMenu.EmbodimentEditor, false, ConvaiEditorMenu.EmbodimentEditorPriority)]
        internal static void Open() => GetConvaiWindow<ConvaiEmbodimentWindow>();

        protected override void OnEnable()
        {
            base.OnEnable();
            _chooser ??= new ConvaiEditorCharacterChooser<ConvaiCharacter>();
            _chooser.EnableHeaderPicker(this, Invalidate, StateOwner, true, true);

            EditorApplication.hierarchyChanged += OnHierarchyChanged;
            Undo.undoRedoPerformed += Invalidate;
            Undo.postprocessModifications += OnPostprocessModifications;
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            EditorApplication.hierarchyChanged -= OnHierarchyChanged;
            Undo.undoRedoPerformed -= Invalidate;
            Undo.postprocessModifications -= OnPostprocessModifications;
        }

        /// <summary>
        ///     Lets the next Layout pass read the scene again, without skipping the throttle. A game
        ///     that spawns objects raises this every frame in Play Mode, so there it does nothing: the
        ///     throttled refresh already catches up, and Live mode repaints on its own. The preset list
        ///     does not depend on the hierarchy.
        /// </summary>
        private void OnHierarchyChanged()
        {
            _chooser.Invalidate();
            _rigDirty = true;
            if (EditorApplication.isPlaying) return;

            _refreshTimer.Invalidate();
            Repaint();
        }

        private UndoPropertyModification[] OnPostprocessModifications(UndoPropertyModification[] modifications)
        {
            if (_character == null) return modifications;
            foreach (UndoPropertyModification modification in modifications)
            {
                UnityEngine.Object target = modification.currentValue?.target;
                Transform changed = target is Component component ? component.transform : (target as GameObject)?.transform;
                if (changed == null || !changed.IsChildOf(_character.transform)) continue;
                Invalidate();
                break;
            }
            return modifications;
        }

        protected override void OnModeChanged(ConvaiEmbodimentWindowMode mode) => Invalidate();

        protected override void OnPlayModeStateChanged(PlayModeStateChange change) => Invalidate();

        protected override void RefreshIfDue()
        {
            if (Event.current.type != EventType.Layout) return;
            if (_chooser.RefreshIfDue()) _cacheValid = false;
            if (!_refreshTimer.ShouldRefresh(_cacheValid && ReferenceEquals(_cachedFor, _character)))
                return;

            _cacheValid = true;
            _cachedFor = _character;
            if (_rigDirty)
            {
                _rigDirty = false;
                _rigReport = _character != null ? EmbodimentRigSetupService.Inspect(_character) : default;
            }

            switch (Mode)
            {
                case ConvaiEmbodimentWindowMode.Setup: RefreshSetup(); break;
                case ConvaiEmbodimentWindowMode.Presets: RefreshPresets(); break;
                case ConvaiEmbodimentWindowMode.Live: RefreshLive(); break;
            }
        }

        /// <summary>
        ///     Drops what the current mode shows, so the next pass reads the scene again. For the
        ///     user's own edits (undo, a mode switch, the window's buttons), not for hierarchy churn.
        /// </summary>
        private void Invalidate()
        {
            _cacheValid = false;
            _rigDirty = true;
            Repaint();
        }

        protected override void DrawBody()
        {
            DrawModeBar();
            if (Mode == ConvaiEmbodimentWindowMode.Live && !EditorApplication.isPlaying)
                Theme.NotRunningState("Enter Play Mode to watch the character's live state.");
            else if (Mode != ConvaiEmbodimentWindowMode.Presets && _character == null)
                _chooser.DrawNoCharacterState("No Convai Characters",
                    "Select an object in the Hierarchy to set it up as a character, or add a Convai Character to the scene.");
            else if (Mode == ConvaiEmbodimentWindowMode.Live && _context == null)
                Theme.WindowEmptyState("Nothing Running On This Character",
                    "This character has no expressive features running. Add them on the Setup tab, then enter Play Mode again.");
            else DrawModeArea(position.width, _drawMode ??= DrawCurrentMode);
        }

        // ── character ──────────────────────────────────────────────────────────────

        private void DrawCurrentMode()
        {
            switch (Mode)
            {
                case ConvaiEmbodimentWindowMode.Setup: DrawSetup(); break;
                case ConvaiEmbodimentWindowMode.Presets: DrawPresets(); break;
                case ConvaiEmbodimentWindowMode.Live: DrawLive(); break;
            }
        }

        private void OnSelectionChange()
        {
            _chooser.FollowSelection();
        }

        // ── Setup ───────────────────────────────────────────────────────────────────

        private void RefreshSetup()
        {
            IReadOnlyList<EmbodimentModuleDescriptor> modules = EmbodimentModuleCatalog.Modules;
            if (_features.Length != modules.Count)
                _features = new Component[modules.Count];

            if (_character == null)
            {
                _rigReport = default;
                System.Array.Clear(_features, 0, _features.Length);
                return;
            }

            for (int i = 0; i < modules.Count; i++)
                _features[i] = _character.GetComponentInChildren(modules[i].ControllerType, true);
        }

        private void DrawSetup()
        {
            GameObject character = _character;

            ConvaiEditorSections.Draw(
                SectionHostId, ConvaiSetupChecklist.SectionId, ConvaiSetupChecklist.Title, ConvaiEditorGlyphs.Validation,
                () =>
                {
                    ConvaiFindingCommand press = ConvaiSetupChecklist.DrawRows(_rigReport.Findings, EmbodimentSetupReport.Tone);
                    if (press.HasCommand) ConvaiSetupChecklist.RunLater(press, Invalidate);

                    if (Theme.PrimaryButtonLayout(SetUpCharacterContent))
                        RunRigSetup(character);
                },
                summary: _rigReport.Chip.Content.text);

            ConvaiEditorSections.Draw(
                SectionHostId, "Features", "Features", ConvaiEditorGlyphs.Profile,
                () => DrawFeatureList(character));
        }

        /// <summary>
        ///     Applies rig setup after the current IMGUI pass. Setup mutates the scene and can surface
        ///     dialogs; doing that mid-pass corrupts the layout state the enclosing scope will close.
        /// </summary>
        private void RunRigSetup(GameObject character)
        {
            EditorApplication.delayCall += () =>
            {
                if (character == null) return;

                EmbodimentRigSetupResult result = EmbodimentRigSetupService.Apply(character);
                if (result.Complete)
                    ConvaiEditorFeedback.Toast(this, result.Summary);
                else
                    ConvaiEditorFeedback.Report("Rig Setup Incomplete", result.Summary);

                Invalidate();
            };
        }

        private void DrawFeatureList(GameObject character)
        {
            IReadOnlyList<EmbodimentModuleDescriptor> all = EmbodimentModuleCatalog.Modules;

            for (int i = 0; i < all.Count && i < _features.Length; i++)
            {
                EmbodimentModuleDescriptor module = all[i];
                Component component = _features[i];
                bool present = component != null;

                using (Theme.PanelScope(null, Theme.SpaceXS))
                {
                    Rect row = GUILayoutUtility.GetRect(0f, 20f, GUILayout.ExpandWidth(true));
                    Theme.StatusDot(
                        new Vector2(row.x + 6f, row.y + (row.height * 0.5f)),
                        present ? Theme.StatusReady : Theme.StatusIdle);

                    var button = new Rect(row.xMax - 64f, row.y, 64f, 18f);
                    GUI.Label(
                        new Rect(row.x + 18f, row.y, Mathf.Max(40f, button.x - row.x - 24f), row.height),
                        module.DisplayName, Theme.CardTitle);

                    if (present)
                    {
                        if (Theme.GhostButton(button, SelectContent))
                            Selection.activeObject = component;
                    }
                    else if (Theme.GhostButton(button, AddContent))
                    {
                        module.AddTo(character);
                        Invalidate();
                    }

                    if (!string.IsNullOrEmpty(module.Description))
                        Theme.WrappedLabel(module.Description, Theme.CaptionWrapped);
                }
            }
        }

        // ── Presets ─────────────────────────────────────────────────────────────────

        /// <summary>Finds every preset asset and checks it. A project scan, so never per pass.</summary>
        private void RefreshPresets()
        {
            _presets.Clear();
            string[] guids = AssetDatabase.FindAssets("t:ConvaiEmbodimentPreset");
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var preset = AssetDatabase.LoadAssetAtPath<ConvaiEmbodimentPreset>(path);
                if (preset == null) continue;

                _presets.Add((preset, EmbodimentPresetTroubleshooter.Evaluate(preset).Chip));
            }
        }

        private void DrawPresets()
        {
            Theme.InfoBox(
                "Presets Are Optional",
                "A preset hands one set of settings to each feature at once. Every feature also works " +
                "on its own, so presets are optional.");

            if (_presets.Count == 0)
            {
                // CreatePresetAsset defers its save panel, as EmptyState requires of its action.
                Theme.EmptyState(
                    ConvaiEditorGlyphs.Content,
                    "No Presets In This Project",
                    "Create one to hand every feature its settings in a single step.",
                    CreatePresetContent,
                    CreatePresetAsset);
                return;
            }

            ConvaiEditorSections.Draw(
                SectionHostId, "Presets", "Presets", ConvaiEditorGlyphs.Content, DrawPresetRows);
        }

        private void DrawPresetRows()
        {
            for (int i = 0; i < _presets.Count; i++)
            {
                (ConvaiEmbodimentPreset preset, ConvaiEditorChip chip) = _presets[i];
                if (preset == null) continue;

                using (Theme.PanelScope(null, Theme.SpaceXS))
                {
                    Rect row = GUILayoutUtility.GetRect(0f, 20f, GUILayout.ExpandWidth(true));
                    Theme.StatusDot(new Vector2(row.x + 6f, row.y + (row.height * 0.5f)), chip.Tint);

                    var open = new Rect(row.xMax - 60f, row.y, 60f, 18f);

                    float statusWidth = Mathf.Min(130f, Theme.PillWidth(chip.Content));
                    Theme.Pill(
                        new Rect(open.x - statusWidth - 8f, row.y + 1f, statusWidth, 18f),
                        chip.Content, chip.Tint);

                    GUI.Label(
                        new Rect(row.x + 18f, row.y, Mathf.Max(40f, open.x - statusWidth - row.x - 30f), row.height),
                        preset.name, Theme.CardTitle);

                    if (Theme.GhostButton(open, SelectContent))
                        Selection.activeObject = preset;
                }
            }
        }

        /// <summary>
        ///     Opens the save panel after the current IMGUI pass — a modal raised from inside a layout
        ///     scope discards the layout state the enclosing scope is about to close.
        /// </summary>
        private void CreatePresetAsset()
        {
            EditorApplication.delayCall += () =>
            {
                string path = EditorUtility.SaveFilePanelInProject(
                    "Create Embodiment Preset", "ConvaiEmbodimentPreset", "asset",
                    "Where should the preset be saved?");
                if (string.IsNullOrEmpty(path)) return;

                var preset = CreateInstance<ConvaiEmbodimentPreset>();
                AssetDatabase.CreateAsset(preset, path);
                AssetDatabase.SaveAssets();
                Selection.activeObject = preset;
                Invalidate();
            };
        }

        // ── Live ────────────────────────────────────────────────────────────────────

        private void RefreshLive() =>
            _context = _character == null || !EditorApplication.isPlaying
                ? null
                : _character.GetComponentInChildren<EmbodimentContext>(true);

        private void DrawLive()
        {
            EmbodimentLiveState live = EmbodimentLiveStateService.Read(_context);
            ConvaiEditorSections.Draw(
                SectionHostId, "Conversation", "Conversation", ConvaiEditorGlyphs.Live,
                () => DrawDialogueState(live), accent: Theme.StatusInfo);
            ConvaiEditorSections.Draw(
                SectionHostId, "Emotion", "Emotion", ConvaiEditorGlyphs.Blink,
                () => DrawEmotionScores(live), accent: Theme.StatusInfo);
        }

        private static void DrawDialogueState(in EmbodimentLiveState live)
        {
            if (!live.HasConversationFlow)
            {
                Theme.WrappedLabel("Conversation Flow is not on this character.", Theme.CaptionWrapped);
                return;
            }

            DialogueStateReading reading = live.Conversation;
            Theme.KeyValueRow(StateLabel, reading.Primary.ToString());
            Theme.KeyValueRow(BlendingToLabel, reading.BlendTo.ToString());

            Rect blendRect = GUILayoutUtility.GetRect(0f, 18f, GUILayout.ExpandWidth(true));
            EditorGUI.ProgressBar(blendRect, reading.BlendWeight, $"Blend {reading.BlendWeight:F2}");

            Theme.KeyValueRow(TimeInStateLabel, $"{reading.TimeInState:F1}s");
            Theme.KeyValueRow(EnergyLabel, $"{reading.EnergyLevel:F2}");
        }

        private static void DrawEmotionScores(in EmbodimentLiveState live)
        {
            if (!live.HasEmotion)
            {
                Theme.WrappedLabel("Emotion is not on this character.", Theme.CaptionWrapped);
                return;
            }

            IReadOnlyList<EmbodimentEmotionScore> ordered = live.Emotions;
            if (ordered.Count == 0)
            {
                Theme.WrappedLabel("No emotion detected yet.", Theme.CaptionWrapped);
                return;
            }

            int shown = Mathf.Min(5, ordered.Count);
            for (int i = 0; i < shown; i++)
            {
                Rect rect = GUILayoutUtility.GetRect(0f, 18f, GUILayout.ExpandWidth(true));
                EditorGUI.ProgressBar(rect, ordered[i].Score, $"{ordered[i].Label}  {ordered[i].Score:F2}");
            }
        }
    }
}
