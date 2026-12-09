using Convai.Editor.Utilities;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.UI
{
    /// <summary>
    ///     The frame every Convai editor window draws in: tab identity, the backdrop, the hero band,
    ///     the padded body, an optional docked footer and the repaint rules of the kit. A window
    ///     supplies its title, its hero text and its body; the frame owns everything else.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Sixteen windows had each decided for themselves whether to set the tab icon, fill the
    ///         backdrop, pad their content, repaint on hover, repaint while playing, open a draw scope
    ///         and repaint after a paragraph settled its width. One frame makes those the same
    ///         decision everywhere, and a guard test keeps a subclass from declaring its own
    ///         <c>OnGUI</c>.
    ///     </para>
    ///     <para>
    ///         One pass runs in this order: styles, draw scope, hover repaint,
    ///         <see cref="RefreshIfDue" />, backdrop, hero and <see cref="DrawHeroRow" /> (when
    ///         <see cref="HasHero" />), body, footer, <see cref="AfterPass" />, then a repaint if a
    ///         paragraph learned its width during the pass.
    ///     </para>
    /// </remarks>
    internal abstract class ConvaiEditorWindow : EditorWindow
    {
        /// <summary>How often a window with live content repaints.</summary>
        private const double LiveRepaintIntervalSeconds = 0.1d;

        private readonly GUIContent _heroTitle = new();
        private Vector2 _bodyScroll;
        private double _nextLiveRepaint;
        private bool _wasLive;

        /// <summary>
        ///     Tab title, next to the Convai emblem, and the hero title. Read by
        ///     <see cref="ApplyIdentity" />.
        /// </summary>
        protected abstract string WindowTitle { get; }

        /// <summary>Tooltip of the window's tab. Null shows none. Read by <see cref="ApplyIdentity" />.</summary>
        protected virtual string WindowTooltip => null;

        /// <summary>Muted line under the hero title. Null draws the title alone.</summary>
        protected virtual GUIContent HeroSubtitle => null;

        /// <summary>Status pill on the right of the hero. Null draws none.</summary>
        protected virtual GUIContent HeroChip => null;

        /// <summary>Tint of <see cref="HeroChip" />.</summary>
        protected virtual Color HeroChipTint => ConvaiEditorTheme.Accent;

        /// <summary>Whether the hero includes the shared character-control row.</summary>
        protected virtual bool HasHeroRow => false;

        /// <summary>Draws controls in the second hero row.</summary>
        protected virtual void DrawHeroRow(Rect row) { }

        /// <summary>Where the hero's help button goes.</summary>
        protected virtual string HelpUrl => ConvaiEditorLinks.DocsUnitySdkUrl;

        /// <summary>The window's minimum size. Read by <see cref="ApplyIdentity" />.</summary>
        protected virtual Vector2 WindowMinSize => new(820f, 560f);

        /// <summary>
        ///     Whether the frame draws the hero band. A dialog or a full-bleed viewer turns it off,
        ///     and its body starts at the top of the window.
        /// </summary>
        protected virtual bool HasHero => true;

        /// <summary>
        ///     Whether the frame wraps <see cref="DrawBody" /> in a scroll view with the kit's pane
        ///     padding. A window that lays out its own panes turns this off and fills the space
        ///     under the hero itself.
        /// </summary>
        protected virtual bool UsesPaddedScrollBody => true;

        /// <summary>Whether the frame docks a <see cref="FooterHeight" /> footer under the body.</summary>
        protected virtual bool HasFooter => false;

        /// <summary>Height of the docked footer bar, when <see cref="HasFooter" /> is on.</summary>
        protected virtual float FooterHeight => 32f;

        /// <summary>
        ///     Whether what the window shows right now changes on its own, in Play Mode or in Edit
        ///     Mode. The frame then repaints it at a fixed interval, and once more when it turns false
        ///     so the last state is drawn; nothing else may repaint continuously. Keep it false
        ///     whenever nothing on screen is moving.
        /// </summary>
        protected virtual bool IsLiveContent => false;

        /// <summary>
        ///     Opens (or focuses) the window of type <typeparamref name="TWindow" /> with its title,
        ///     emblem and minimum size applied. Callers then target it and call <c>Show</c>.
        /// </summary>
        /// <param name="utility">Opens it as a floating utility window rather than a dockable tab.</param>
        /// <param name="focus">Whether to give it keyboard focus; false leaves the focus where it is.</param>
        protected static TWindow GetConvaiWindow<TWindow>(bool utility = false, bool focus = true)
            where TWindow : ConvaiEditorWindow
        {
            TWindow window = GetWindow<TWindow>(utility, null, focus);
            window.ApplyIdentity();
            return window;
        }

        /// <summary>Overrides must call base.</summary>
        protected virtual void OnEnable()
        {
            ApplyIdentity();
            wantsMouseMove = true;
            EditorApplication.update += RepaintWhileLive;
            EditorApplication.playModeStateChanged += HandlePlayModeStateChanged;
        }

        /// <summary>Overrides must call base.</summary>
        protected virtual void OnDisable()
        {
            EditorApplication.update -= RepaintWhileLive;
            EditorApplication.playModeStateChanged -= HandlePlayModeStateChanged;
        }

        /// <summary>Runs on every play-mode transition, before the frame repaints.</summary>
        protected virtual void OnPlayModeStateChanged(PlayModeStateChange change)
        {
        }

        /// <summary>
        ///     Runs at the top of every pass, before anything is drawn. Refresh cached state here,
        ///     through <see cref="ConvaiEditorRefreshTimer" />, so the Layout and Repaint passes
        ///     draw the same data.
        /// </summary>
        protected virtual void RefreshIfDue()
        {
        }

        /// <summary>The window's content, under the hero.</summary>
        protected abstract void DrawBody();

        /// <summary>
        ///     Draws the footer's content inside <paramref name="bar" />. The frame has already drawn
        ///     the bar's surface and its top divider.
        /// </summary>
        protected virtual void DrawFooter(Rect bar)
        {
        }

        /// <summary>
        ///     Runs once the pass has drawn everything. Apply a click recorded during the pass here,
        ///     so the rest of that pass draws against the layout computed for it. Overrides must
        ///     call base.
        /// </summary>
        protected virtual void AfterPass()
        {
        }

        /// <summary>
        ///     Applies the tab title, the emblem, the tab tooltip, the hero title and the minimum size
        ///     from <see cref="WindowTitle" />, <see cref="WindowTooltip" /> and <see cref="WindowMinSize" />. The frame calls it from
        ///     <see cref="OnEnable" /> and <see cref="GetConvaiWindow{TWindow}" />; a window whose
        ///     title or size depends on its own fields calls it again once it has set them, for
        ///     example right after <c>CreateInstance</c>.
        /// </summary>
        protected void ApplyIdentity()
        {
            // A window that takes its title from its own fields has none until its opener sets
            // them, and Unity's tab drawing throws on a null title; it keeps the title it has.
            string title = WindowTitle;
            if (!string.IsNullOrEmpty(title))
            {
                _heroTitle.text = title;
                titleContent = new GUIContent(title, ConvaiEditorIcons.Emblem(), WindowTooltip ?? string.Empty);
            }

            minSize = WindowMinSize;
        }

        private System.Action _repaint;

        private void OnGUI()
        {
            using var pass = ConvaiEditorDrawPass.Begin(_repaint ??= Repaint);
            if (Event.current.type == EventType.MouseMove)
                Repaint();

            RefreshIfDue();

            ConvaiEditorTheme.Fill(new Rect(0f, 0f, position.width, position.height), ConvaiEditorTokens.WindowBg);
            if (HasHero)
            {
                Rect hero = ConvaiEditorFrame.WindowHero(
                    position.width, _heroTitle, HeroSubtitle, HeroChip, HeroChipTint, HelpUrl, HasHeroRow ? 32f : 0f);
                if (HasHeroRow)
                    DrawHeroRow(new Rect(ConvaiEditorTokens.HeaderEdgeInset, ConvaiEditorTokens.WindowHeroHeight - 2f,
                        position.width - 2f * ConvaiEditorTokens.HeaderEdgeInset, 24f));
            }

            if (UsesPaddedScrollBody)
            {
                using (new EditorGUILayout.VerticalScope(ConvaiEditorTheme.PaneContent))
                {
                    _bodyScroll = EditorGUILayout.BeginScrollView(_bodyScroll);
                    GUIStyle scrollbar = GUI.skin.verticalScrollbar;
                    using (ConvaiEditorFrame.LabelColumn(position.width - ConvaiEditorTokens.PaneContentPadding.horizontal -
                               scrollbar.fixedWidth - scrollbar.margin.horizontal)) DrawBody();
                    EditorGUILayout.EndScrollView();
                }
            }
            else
            {
                DrawBody();
            }

            if (HasFooter)
                DrawFooterBar();

            AfterPass();

        }

        private void DrawFooterBar()
        {
            Rect reserved = GUILayoutUtility.GetRect(0f, FooterHeight, GUILayout.ExpandWidth(true));
            var bar = new Rect(0f, reserved.y, position.width, FooterHeight);

            ConvaiEditorTheme.Fill(
                new Rect(0f, bar.y, bar.width, position.height - bar.y), ConvaiEditorTokens.HeroBg);
            ConvaiEditorTheme.DividerLine(new Rect(0f, bar.y, bar.width, 1f), ConvaiEditorTheme.Divider);
            DrawFooter(bar);
        }

        private void HandlePlayModeStateChanged(PlayModeStateChange change)
        {
            OnPlayModeStateChanged(change);
            Repaint();
        }

        /// <summary>
        ///     The one live-repaint tick. Runs from <see cref="EditorApplication.update" />, outside a
        ///     GUI pass, so it keeps its own clock rather than <see cref="ConvaiEditorRefreshTimer" />.
        /// </summary>
        private void RepaintWhileLive()
        {
            if (!IsLiveContent)
            {
                // The pass that drew the last live frame may predate the change that ended it.
                if (_wasLive)
                {
                    _wasLive = false;
                    Repaint();
                }
                return;
            }

            _wasLive = true;

            double now = EditorApplication.timeSinceStartup;
            if (now < _nextLiveRepaint)
                return;

            _nextLiveRepaint = now + LiveRepaintIntervalSeconds;
            Repaint();
        }
    }
}
