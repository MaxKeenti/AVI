using System;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.UI
{
    /// <summary>How the frame lays out a mode body.</summary>
    internal enum ConvaiModeBodyLayout
    {
        Readable,
        FullWidth,
        Panes
    }

    /// <summary>
    ///     A Convai editor window with top-level modes: the current mode, the mode remembered for the
    ///     Editor session and the mode bar. It owns modes and nothing else, so a window that lays out
    ///     its own body derives from it directly and calls <see cref="DrawModeBar" /> where the bar
    ///     goes. A window that works on one character at a time derives from
    ///     <see cref="ConvaiFeatureEditorWindow{TMode,TTarget}" /> instead.
    /// </summary>
    /// <remarks>
    ///     The mode is remembered through <see cref="ConvaiEditorUiState" /> with
    ///     <see cref="ConvaiEditorUiScope.Session" /> scope, under <see cref="StateOwner" /> and the
    ///     name <c>Mode</c>. A mode-bar click is applied once the pass has drawn, so the rest of that
    ///     pass never draws one mode against the layout computed for another.
    /// </remarks>
    /// <typeparam name="TMode">
    ///     The window's mode enum. Its values must run 0, 1, 2… in mode-bar tab order, so the tab
    ///     index the bar returns is the mode itself.
    /// </typeparam>
    internal abstract class ConvaiModeEditorWindow<TMode> : ConvaiEditorWindow
        where TMode : struct, Enum
    {
        private const string ModeStateName = "Mode";

        /// <summary>A mode the bar or a button asked for during the pass, applied once it ends; -1 for none.</summary>
        private int _requestedMode = -1;
        private Vector2 _modeScroll;

        /// <summary>Keeps a newly added field in view when a mode owns the scrolling.</summary>
        protected void ScrollModeTo(float y) => _modeScroll.y = Mathf.Max(0f, y);

        /// <summary>A readable column by default; tables and pane-based modes opt into their own layout.</summary>
        protected virtual ConvaiModeBodyLayout LayoutOf(TMode mode) => ConvaiModeBodyLayout.Readable;

        /// <summary>Draws a cached mode-body delegate inside the frame's scroll, gutter and label column.</summary>
        protected void DrawModeArea(float areaWidth, Action drawMode)
        {
            ConvaiModeBodyLayout layout = LayoutOf(Mode);
            if (layout == ConvaiModeBodyLayout.Panes)
            {
                using (new EditorGUILayout.VerticalScope(GUILayout.ExpandHeight(true))) drawMode();
                return;
            }

            GUIStyle scrollbar = GUI.skin.verticalScrollbar;
            float column = ConvaiEditorFrame.BodyColumnWidth(areaWidth, layout,
                scrollbar.fixedWidth + scrollbar.margin.horizontal);
            using (var scroll = new EditorGUILayout.ScrollViewScope(_modeScroll, GUILayout.ExpandHeight(true)))
            {
                _modeScroll = scroll.scrollPosition;
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Space(ConvaiEditorTokens.BodyGutter);
                    using (new EditorGUILayout.VerticalScope(GUILayout.Width(column)))
                    using (ConvaiEditorFrame.LabelColumn(column)) drawMode();
                    if (layout == ConvaiModeBodyLayout.Readable) GUILayout.FlexibleSpace();
                    GUILayout.Space(ConvaiEditorTokens.BodyGutter);
                }
            }
        }

        /// <summary>The window's current top-level mode.</summary>
        protected TMode Mode => ShownModeIndex(_modeIndex, ModeTabs.Length) == _modeIndex ? _mode : FirstMode;
        private TMode _mode;
        private int _modeIndex;
        private static readonly TMode FirstMode = ToMode(0);

        /// <summary>A hidden or invalid tab falls back to the first visible mode.</summary>
        internal static int ShownModeIndex(int modeIndex, int visibleTabCount) =>
            modeIndex >= 0 && modeIndex < visibleTabCount ? modeIndex : 0;

        /// <summary>
        ///     Owner name the window's remembered choices are stored under in
        ///     <see cref="ConvaiEditorUiState" />, for example <c>"EmotionEditor"</c>.
        /// </summary>
        protected abstract string StateOwner { get; }

        /// <summary>Mode a window opens in when the session has none stored.</summary>
        protected abstract TMode DefaultMode { get; }

        /// <summary>
        ///     Mode-bar tabs in <typeparamref name="TMode" /> order. May stop short of the full enum
        ///     to hide modes that cannot show anything right now. The bar reads it every pass, so
        ///     return a cached array.
        /// </summary>
        protected abstract GUIContent[] ModeTabs { get; }

        /// <summary>
        ///     Last word on the mode read back from the session, for a mode that cannot show
        ///     anything right now. The returned mode is used without being stored.
        /// </summary>
        protected virtual TMode RestoreMode(TMode stored) => stored;

        /// <summary>
        ///     Asked before a mode-bar click or a <see cref="RequestMode" /> is applied; return false
        ///     to refuse it. Runs after the pass, outside every layout group, so it may ask the user
        ///     first. Work that goes with the change belongs in <see cref="OnModeChanged" />.
        /// </summary>
        protected virtual bool CanChangeMode(TMode mode) => true;

        /// <summary>Runs after <see cref="SetMode" /> has stored a new mode, before the repaint.</summary>
        protected virtual void OnModeChanged(TMode mode)
        {
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            _requestedMode = -1;
            _mode = RestoreMode(ToMode(ConvaiEditorUiState.GetInt(
                StateOwner, ModeStateName, Convert.ToInt32(DefaultMode), ConvaiEditorUiScope.Session)));
            _modeIndex = Convert.ToInt32(_mode);
        }

        /// <summary>
        ///     Makes <paramref name="mode" /> current and remembers it. Call it outside a draw pass;
        ///     a mode-bar click is deferred to the end of the pass for that reason.
        /// </summary>
        protected void SetMode(TMode mode)
        {
            _mode = mode;
            _modeIndex = Convert.ToInt32(mode);
            _modeScroll = Vector2.zero;
            ConvaiEditorUiState.SetInt(StateOwner, ModeStateName, _modeIndex, ConvaiEditorUiScope.Session);
            GUIUtility.keyboardControl = 0;
            OnModeChanged(mode);
            Repaint();
        }

        /// <summary>
        ///     Draws the mode bar from <see cref="ModeTabs" />. A click takes effect when the pass
        ///     ends, through <see cref="AfterPass" />, if <see cref="CanChangeMode" /> allows it.
        /// </summary>
        protected void DrawModeBar()
        {
            int clicked = ConvaiEditorControls.ModeBar(ModeTabs, ShownModeIndex(_modeIndex, ModeTabs.Length));
            if (clicked >= 0)
                _requestedMode = clicked;
        }

        /// <summary>
        ///     Asks for <paramref name="mode" /> from a button in the body or a popup, as a mode-bar
        ///     click does: it takes effect when the window's next pass ends, if
        ///     <see cref="CanChangeMode" /> allows it.
        /// </summary>
        protected void RequestMode(TMode mode)
        {
            _requestedMode = Convert.ToInt32(mode);
            Repaint();
        }

        protected override void AfterPass()
        {
            base.AfterPass();
            if (_requestedMode < 0) return;

            TMode requested = ToMode(_requestedMode);
            _requestedMode = -1;
            if (CanChangeMode(requested))
                SetMode(requested);
        }

        private static TMode ToMode(int value) => (TMode)Enum.ToObject(typeof(TMode), value);
    }
}
