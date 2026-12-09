using System;
using System.Collections.Generic;
using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.UI
{
    internal enum ConvaiCharacterChooserKind { ListPane, HeaderPicker }

    /// <summary>Scene target selection and the two shared character-chooser presentations.</summary>
    [Serializable]
    internal sealed class ConvaiEditorCharacterChooser<TTarget> where TTarget : Component
    {
        [SerializeField] private Component _target;
        [SerializeField] private GameObject _looseSubject;
        [NonSerialized] private TTarget[] _targets;
        [NonSerialized] private EditorWindow _host;
        [NonSerialized] private Action _changed;
        [NonSerialized] private string _owner;
        [NonSerialized] private bool _follow, _anyObject, _list, _stale = true, _picked;
        [NonSerialized] private TTarget _pending;
        [NonSerialized] private bool _hasPending, _pendingFollow, _hasPendingFollow;
        [NonSerialized] private GUIContent _button, _cardTitle;
        [NonSerialized] private string _subjectName;
        [NonSerialized] private float _labelWidth, _buttonWidth, _followWidth;
        [NonSerialized] private Vector2 _scroll;
        [NonSerialized] private ConvaiEditorRefreshTimer _timer;
        private static readonly GUIContent CharacterLabel = new("Character");
        private static readonly GUIContent FollowLabel = new("Follow Selection", "Show whichever character is selected in the Hierarchy.");

        internal TTarget Target => _target as TTarget;
        internal GameObject Subject => Target != null ? Target.gameObject : _looseSubject;
        internal IReadOnlyList<TTarget> Targets => _targets ?? Array.Empty<TTarget>();

        internal void EnableListPane(EditorWindow host, Action targetChanged) =>
            Enable(host, targetChanged, null, true, false, true);

        internal void EnableHeaderPicker(EditorWindow host, Action targetChanged, string stateOwner,
            bool followByDefault, bool acceptsAnyObject) =>
            Enable(host, targetChanged, stateOwner,
                ConvaiEditorUiState.GetBool(stateOwner, "FollowSelection", followByDefault, ConvaiEditorUiScope.Project), acceptsAnyObject, false);

        private void Enable(EditorWindow host, Action changed, string owner, bool follow, bool anyObject, bool list)
        {
            _host = host;
            _changed = changed;
            _owner = owner;
            _follow = follow;
            _anyObject = anyObject;
            _list = list;
            _stale = true;
            _picked = false;
            _hasPending = _hasPendingFollow = false;
            _button ??= new GUIContent();
            _cardTitle ??= new GUIContent();
            _timer.Invalidate(true);
        }

        /// <summary>Refreshes presentation and status cadence; scans only when the hierarchy or target cache is stale.</summary>
        internal bool RefreshIfDue()
        {
            if (Event.current == null || Event.current.type != EventType.Layout) return false;
            ApplyPick(Event.current.type);
            if (!_timer.ShouldRefresh(_targets != null)) return false;
            EnsureTargets();
            if (!_picked || Subject == null)
            {
                _picked = true;
                if (_anyObject)
                {
                    GameObject subject = ConvaiEditorTargetSelection.InitialAnyObjectPick(
                        Selection.activeGameObject, Subject, Targets, _follow);
                    TTarget pick = ConvaiEditorTargetSelection.FollowSelection(subject, null, Targets);
                    Change(pick, pick != null ? null : subject);
                }
                else
                {
                    TTarget pick = ConvaiEditorTargetSelection.InitialPick(Selection.activeGameObject, Target, Targets);
                    if (pick != null) Change(pick, null);
                }
            }
            string name = Subject != null ? Subject.name : Targets.Count == 0 ? "None In This Scene" : "None";
            if (_subjectName != name)
            {
                _subjectName = name;
                _button.text = name + "  " + ConvaiEditorGlyphs.Affordance.Dropdown;
            }
            _labelWidth = ConvaiEditorTextMetrics.Width(ConvaiEditorStyles.HeroSubtitle, CharacterLabel);
            _buttonWidth = Mathf.Clamp(ConvaiEditorTextMetrics.Width(ConvaiEditorStyles.HeroSubtitle, _button) + 28f, 120f, 260f);
            _followWidth = ConvaiEditorTextMetrics.Width(EditorStyles.label, FollowLabel) + 18f;
            return true;
        }

        internal void Invalidate() { _stale = true; _timer.Invalidate(true); }

        private void EnsureTargets()
        {
            if (!_stale && _targets != null) return;
            _targets = ConvaiObjectFind.All<TTarget>(FindObjectsInactive.Include);
            _stale = false;
            // Only components in loaded scenes belong in a window chooser.
            var sceneTargets = new List<TTarget>(_targets.Length);
            foreach (TTarget target in _targets)
                if (target != null && target.gameObject.scene.IsValid() && target.gameObject.scene.isLoaded &&
                    !EditorUtility.IsPersistent(target) && !UnityEditor.SceneManagement.EditorSceneManager.IsPreviewSceneObject(target))
                    sceneTargets.Add(target);
            _targets = sceneTargets.ToArray();
            if (!ReferenceEquals(_target, null) && (Target == null || Array.IndexOf(_targets, Target) < 0))
                Change(null, null);
            if (_looseSubject != null && (!_looseSubject.scene.IsValid() || !_looseSubject.scene.isLoaded ||
                EditorUtility.IsPersistent(_looseSubject) || UnityEditor.SceneManagement.EditorSceneManager.IsPreviewSceneObject(_looseSubject)))
                Change(null, null);
        }

        internal void FollowSelection()
        {
            if (!_follow) return;
            EnsureTargets();
            if (_anyObject)
            {
                GameObject subject = ConvaiEditorTargetSelection.FollowAnyObject(Selection.activeGameObject, Subject, Targets);
                TTarget target = ConvaiEditorTargetSelection.FollowSelection(subject, null, Targets);
                Change(target, target != null ? null : subject);
            }
            else Change(ConvaiEditorTargetSelection.FollowSelection(Selection.activeGameObject, Target, Targets), null);
            _timer.Invalidate(true);
            if (_host != null) _host.Repaint();
        }

        internal void SetTarget(TTarget target)
        {
            _picked = true;
            Change(target, null);
            Invalidate();
        }

        internal bool SetTargetFor(GameObject selected)
        {
            EnsureTargets();
            TTarget target = ConvaiEditorTargetSelection.FollowSelection(selected, null, Targets);
            if (target == null) return false;
            SetTarget(target);
            return true;
        }

        private void Change(TTarget target, GameObject loose)
        {
            if (ReferenceEquals(_target, target) && ReferenceEquals(_looseSubject, loose)) return;
            _target = target;
            _looseSubject = loose;
            _changed?.Invoke();
            if (_host != null) _host.Repaint();
        }

        /// <summary>Consumes queued choices only at the start of Layout, before any cache refresh or controls.</summary>
        internal void ApplyPick(EventType eventType)
        {
            if (eventType != EventType.Layout) return;
            if (_hasPendingFollow)
            {
                _hasPendingFollow = false;
                _follow = _pendingFollow;
                ConvaiEditorUiState.SetBool(_owner, "FollowSelection", _follow, ConvaiEditorUiScope.Project);
                if (_follow) FollowSelection();
            }
            if (!_hasPending) return;
            _hasPending = false;
            TTarget pick = _pending;
            _pending = null;
            if (pick == null) return;
            SetTarget(pick);
            if (_list) Selection.activeGameObject = pick.gameObject;
        }

        internal void QueuePick(TTarget target)
        {
            _pending = target;
            _hasPending = true;
            if (_host != null) _host.Repaint();
        }

        internal void DrawHeaderPicker(Rect row)
        {
            GUI.Label(new Rect(row.x, row.y, _labelWidth, row.height), CharacterLabel, ConvaiEditorStyles.HeroSubtitle);
            float x = row.x + _labelWidth + ConvaiEditorTokens.SpaceM;
            float width = Mathf.Max(0f, Mathf.Min(_buttonWidth, row.xMax - x - _followWidth - ConvaiEditorTokens.SpaceL));
            using (new EditorGUI.DisabledScope(Targets.Count == 0))
                if (ConvaiEditorTheme.GhostButton(new Rect(x, row.y, width, row.height), _button))
                {
                    var menu = new GenericMenu();
                    foreach (TTarget candidate in Targets)
                    {
                        if (candidate == null) continue;
                        TTarget pick = candidate;
                        menu.AddItem(new GUIContent(pick.name), pick == Target, () => QueuePick(pick));
                    }
                    menu.ShowAsContext();
                }
            x += width + ConvaiEditorTokens.SpaceL;
            bool follow = EditorGUI.ToggleLeft(new Rect(x, row.y, _followWidth, row.height), FollowLabel, _follow);
            if (follow != _follow) { _pendingFollow = follow; _hasPendingFollow = true; }
        }

        internal void DrawListPane(IReadOnlyList<ConvaiEditorChip> statuses, IReadOnlyList<string> hints,
            string noTargetsTitle, string noTargetsBody)
        {
            Rect pane = EditorGUILayout.BeginVertical(GUILayout.Width(220f), GUILayout.ExpandHeight(true));
            ConvaiEditorTheme.Fill(pane, ConvaiEditorTheme.PaneBg);
            ConvaiEditorTheme.GroupCaption("Characters");
            _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
            if (Targets.Count == 0)
            {
                ConvaiEditorTheme.GroupCaption(noTargetsTitle);
                ConvaiEditorTheme.Paragraph(noTargetsBody, ConvaiEditorTheme.CaptionWrapped);
            }
            else for (int i = 0; i < Targets.Count; i++)
            {
                TTarget target = Targets[i];
                if (target == null || i >= statuses.Count) continue;
                _cardTitle.text = target.name;
                if (ConvaiEditorTheme.SelectableCard(_cardTitle, statuses[i].Content.text, statuses[i].Tint,
                        target == Target, out _, i < hints.Count ? hints[i] : null)) QueuePick(target);
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();
        }

        internal void DrawNoCharacterState(string noTargetsTitle, string noTargetsBody) =>
            ConvaiEditorTheme.WindowEmptyState("No Character Selected",
                !_list && Targets.Count == 0 ? noTargetsBody : _list ? "Select one on the left or in the Hierarchy."
                : "Pick one from the Character menu above or select one in the Hierarchy.");
    }
}
