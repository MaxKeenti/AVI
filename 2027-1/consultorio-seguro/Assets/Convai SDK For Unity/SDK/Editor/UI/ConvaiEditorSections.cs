using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Styles = Convai.Editor.UI.ConvaiEditorStyles;
using Tokens = Convai.Editor.UI.ConvaiEditorTokens;

namespace Convai.Editor.UI
{
    /// <summary>
    ///     <b>The</b> collapsible section of the design system, for inspectors and windows alike: a
    ///     card, a header row whose whole width toggles expansion, a recessed body panel, and the
    ///     expansion state behind them. <see cref="Draw" /> is the one call; <see cref="Begin" /> and
    ///     <see cref="End" /> are the same section for a body that cannot be a closure.
    /// </summary>
    /// <remarks>
    ///     Folding sections remember expansion; fixed sections share their header and body geometry.
    ///     <para>
    ///         Expansion is owned here. It is read from <see cref="ConvaiEditorSectionState" /> once
    ///         per section and kept in memory, so a repaint never reads <see cref="EditorPrefs" /> (a
    ///         registry hit on Windows), and a toggle writes through to the store at once. The cache
    ///         is static on purpose: the key is global and stable, and so is the store behind it.
    ///     </para>
    ///     <para>
    ///         Section bodies are rounded panels drawn with <see cref="ConvaiEditorDraw" />, not flat
    ///         <see cref="EditorGUI.DrawRect" /> fills, and they take their greys from
    ///         <see cref="ConvaiEditorTokens" /> so they adapt to the Light editor skin instead of
    ///         rendering as dark blocks in it.
    ///     </para>
    /// </remarks>
    internal static class ConvaiEditorSections
    {
        /// <summary>
        ///     What the persistent store holds for each section read so far, by host and section id:
        ///     the stored value, or null when nothing is stored. The caller's default is never cached,
        ///     so a default that depends on data (open while there is an issue) still applies on a
        ///     later pass. Keyed by the raw pair rather than by
        ///     <see cref="ConvaiEditorSectionState.BuildKey" />, so a repaint does not build a key
        ///     string per section; the store key is built only on a miss or a toggle. The cost: two
        ///     spellings that normalise to one store key (" Live" and "Live") get separate entries
        ///     here, so a toggle through one spelling is not seen through the other until a reload.
        /// </summary>
        private static readonly Dictionary<(string Host, string Section), bool?> PersistentExpansion = new();

        /// <summary>Available content width inside a section card and its recessed body.</summary>
        internal static float BodyWidth(float cardWidth) =>
            Mathf.Max(0f, cardWidth - Tokens.CardPadding.horizontal - 2f * Tokens.SectionBodyHorizontalPadding);

        /// <summary>Opens a non-folding section with the same card and body padding as a folding section.</summary>
        internal static FixedScope Fixed(string glyph, GUIContent title) => new(glyph, title);

        /// <summary>A fixed section, closed at the end of its using block.</summary>
        internal readonly struct FixedScope : IDisposable
        {
            internal FixedScope(string glyph, GUIContent title)
            {
                ConvaiEditorFrame.BeginCard();
                ConvaiEditorFrame.FixedSectionHeaderRow(glyph, title);
                BeginBody();
            }

            public void Dispose()
            {
                EndBody();
                End();
            }
        }

        /// <summary>Session-scoped expansion read so far. Kept apart from the persistent scope.</summary>
        private static readonly Dictionary<(string Host, string Section), bool?> SessionExpansion = new();

        /// <summary>
        ///     Draws a whole section — card, header, body panel — in one call. <b>Prefer this form.</b>
        /// </summary>
        /// <param name="hostId">The surface that owns the section, usually its type name. Namespaces its state.</param>
        /// <param name="sectionId">Stable id for persisted expansion. Never localise it.</param>
        /// <param name="title">Section title, in Title Case.</param>
        /// <param name="glyph">A <see cref="ConvaiEditorGlyphs" /> constant, chosen by meaning.</param>
        /// <param name="body">Draws the section's content inside the body panel.</param>
        /// <param name="defaultExpanded">
        ///     Whether the section starts open the first time a user meets it. Advanced or diagnostic
        ///     sections pass <c>false</c> so beginners meet only the essentials.
        /// </param>
        /// <param name="accent">
        ///     Colours the glyph, title and underline together. Defaults to the brand accent
        ///     (configuration); pass <see cref="ConvaiEditorTheme.StatusInfo" /> for Play-mode
        ///     telemetry and <see cref="ConvaiEditorTheme.StatusWarn" /> for validation.
        /// </param>
        /// <param name="summary">
        ///     Optional right-aligned state summary so a collapsed section still reports what it holds.
        /// </param>
        /// <param name="bodyBackground">Body panel fill. Defaults to the card surface.</param>
        /// <param name="sessionScoped">
        ///     Keep expansion for this editor session only, so the section returns to
        ///     <paramref name="defaultExpanded" /> on the next launch. For transient disclosure such as
        ///     an all-advanced section.
        /// </param>
        /// <param name="tooltip">Hover text on the title. Null shows none.</param>
        /// <param name="flat">
        ///     Draw the header row and the body without a card or a body panel of their own, for a
        ///     section that already sits inside a card or a panel. Its fields keep the label column
        ///     and the left edge of the fields around it. <paramref name="bodyBackground" /> is unused.
        /// </param>
        internal static void Draw(
            string hostId, string sectionId, string title, string glyph, Action body,
            bool defaultExpanded = true, Color? accent = null, string summary = null,
            Color? bodyBackground = null, bool sessionScoped = false, string tooltip = null, bool flat = false)
        {
            if (!Begin(hostId, sectionId, title, glyph, defaultExpanded, accent, summary, sessionScoped, tooltip, flat))
                return;

            if (flat)
            {
                body?.Invoke();
                return;
            }

            using (Body(bodyBackground))
                body?.Invoke();
            End();
        }

        /// <summary>
        ///     Two-step form of <see cref="Draw" />: opens the card and draws the header, and returns
        ///     whether the section is expanded. When it returns <c>true</c> the card is left open: draw
        ///     the body inside <c>using (ConvaiEditorSections.Body())</c>, then call <see cref="End" />.
        ///     When it returns <c>false</c> the card is already closed. A <paramref name="flat" />
        ///     section opens nothing: draw its body directly and do not call <see cref="End" />.
        /// </summary>
        /// <remarks>
        ///     Reach for this only when the body cannot be one closure — for instance when it has to
        ///     return out of the enclosing method partway through. Parameters as on <see cref="Draw" />.
        /// </remarks>
        internal static bool Begin(
            string hostId, string sectionId, string title, string glyph,
            bool defaultExpanded = true, Color? accent = null, string summary = null,
            bool sessionScoped = false, string tooltip = null, bool flat = false)
        {
            if (!flat)
                return Begin(hostId, sectionId, title, glyph, out _, defaultExpanded, accent, summary, sessionScoped, tooltip);

            return HeaderRow(hostId, sectionId, title, glyph, defaultExpanded, accent, summary, sessionScoped, tooltip);
        }

        /// <summary>
        ///     <see cref="Begin(string,string,string,string,bool,Color?,string,bool,string,bool)" /> that also hands
        ///     back the section's card rect, folded or not — for a caller that uses the whole card as a
        ///     drop target. Like any layout group rect it is meaningless during
        ///     <see cref="EventType.Layout" /> and valid on the events after it, drag events included.
        /// </summary>
        internal static bool Begin(
            string hostId, string sectionId, string title, string glyph, out Rect card,
            bool defaultExpanded = true, Color? accent = null, string summary = null,
            bool sessionScoped = false, string tooltip = null)
        {
            card = ConvaiEditorFrame.BeginCard();

            bool now = HeaderRow(hostId, sectionId, title, glyph, defaultExpanded, accent, summary, sessionScoped, tooltip);
            if (!now)
                End();
            return now;
        }

        /// <summary>The header row and its expansion state, without the card.</summary>
        private static bool HeaderRow(
            string hostId, string sectionId, string title, string glyph,
            bool defaultExpanded, Color? accent, string summary, bool sessionScoped, string tooltip)
        {
            bool expanded = GetExpanded(hostId, sectionId, defaultExpanded, sessionScoped);
            bool now = ConvaiEditorFrame.SectionHeaderRow(
                glyph, title, expanded, accent ?? Tokens.Accent, summary, tooltip: tooltip);
            if (now != expanded)
                SetExpanded(hostId, sectionId, now, sessionScoped);
            return now;
        }

        /// <summary>Closes the card an expanded <see cref="Begin" /> left open.</summary>
        internal static void End() => ConvaiEditorFrame.EndCard(Tokens.SectionCardSpacing);

        /// <summary>
        ///     Whether a section is expanded: the stored value, or <paramref name="defaultExpanded" />
        ///     when nothing is stored. Reads <see cref="ConvaiEditorSectionState" /> the first time a
        ///     section is asked about and memory after that, so a repaint never touches the store.
        /// </summary>
        internal static bool GetExpanded(string hostId, string sectionId, bool defaultExpanded, bool sessionScoped = false)
        {
            Dictionary<(string, string), bool?> cache = sessionScoped ? SessionExpansion : PersistentExpansion;
            if (!cache.TryGetValue((hostId, sectionId), out bool? stored))
            {
                bool value;
                bool found = sessionScoped
                    ? ConvaiEditorSectionState.TryGetSession(hostId, sectionId, out value)
                    : ConvaiEditorSectionState.TryGet(hostId, sectionId, out value);
                stored = found ? value : (bool?)null;
                cache[(hostId, sectionId)] = stored;
            }

            return stored ?? defaultExpanded;
        }

        /// <summary>Sets a section's expansion and writes it through to <see cref="ConvaiEditorSectionState" />.</summary>
        internal static void SetExpanded(string hostId, string sectionId, bool value, bool sessionScoped = false)
        {
            if (sessionScoped)
            {
                SessionExpansion[(hostId, sectionId)] = value;
                ConvaiEditorSectionState.SetSession(hostId, sectionId, value);
            }
            else
            {
                PersistentExpansion[(hostId, sectionId)] = value;
                ConvaiEditorSectionState.Set(hostId, sectionId, value);
            }
        }

        /// <summary>Begins a section body. Pair with <see cref="EndBody" />.</summary>
        private static void BeginBody(Color? backgroundOverride = null)
        {
            Styles.EnsureStyles();
            Rect body = EditorGUILayout.BeginVertical();
            ConvaiEditorDraw.FillRounded(
                new Rect(body.x, body.y, body.width, body.height + Tokens.SectionBodyBottomFill),
                backgroundOverride ?? Tokens.CardBg,
                Tokens.PanelRadius);

            GUILayout.Space(Tokens.SectionBodyTopPadding);

            // Padding, not indent. See Tokens.SectionBodyHorizontalPadding for what the indent got
            // wrong. The inner column is asked to expand, because a vertical group inside a
            // horizontal one otherwise takes the width of its widest child and every full-width
            // control in the body would collapse to its label. It has a style so every body puts
            // its labels on the same x; see Styles.SectionBodyColumn.
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(Tokens.SectionBodyHorizontalPadding);
            EditorGUILayout.BeginVertical(Styles.SectionBodyColumn, GUILayout.ExpandWidth(true));
        }

        /// <summary>Ends a section body opened with <see cref="BeginBody" />.</summary>
        private static void EndBody()
        {
            EditorGUILayout.EndVertical();
            GUILayout.Space(Tokens.SectionBodyHorizontalPadding);
            EditorGUILayout.EndHorizontal();

            GUILayout.Space(Tokens.SectionBodyBottomPadding);
            EditorGUILayout.EndVertical();
            GUILayout.Space(Tokens.SectionOuterSpacing);
        }

        /// <summary>
        ///     Opens a section body for a <c>using</c> block:
        ///     <c>using (ConvaiEditorSections.Body()) { … }</c>. A factory, and the constructor below
        ///     takes no default, for the reason spelled out on <see cref="ConvaiEditorFrame.CardScope" />:
        ///     <c>new BodyScope()</c> on a struct never ran the constructor, so the body was never
        ///     opened while <c>Dispose</c> still closed it.
        /// </summary>
        internal static BodyScope Body(Color? backgroundOverride = null) => new(backgroundOverride);

        /// <summary><c>using</c>-friendly form of <see cref="BeginBody" />/<see cref="EndBody" />.</summary>
        internal readonly struct BodyScope : IDisposable
        {
            /// <summary>Open one through <see cref="Body" />.</summary>
            internal BodyScope(Color? backgroundOverride) => BeginBody(backgroundOverride);

            public void Dispose() => EndBody();
        }
    }
}
