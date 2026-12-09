using System;
using UnityEngine;
using Tokens = Convai.Editor.UI.ConvaiEditorTokens;

namespace Convai.Editor.UI
{
    /// <summary>
    ///     The status vocabulary of the Convai editor: chip words and the words used by problem counts,
    ///     tiles and filters.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>A chip answers one question, and which question depends on the mode.</b> Out of Play
    ///         mode it reports <em>setup health</em> — is this component ready to work?
    ///         (<see cref="Ready" />, <see cref="NeedsAttention" />, <see cref="NotSetUp" />,
    ///         <see cref="ActionNeeded" />.) In Play mode it reports <em>runtime state</em> — what is it
    ///         doing right now? (<see cref="Live" />, <see cref="Idle" />, <see cref="Inactive" />.)
    ///         A feature the user switched off says <see cref="Off" /> in either mode. Nothing else
    ///         belongs in a chip.
    ///     </para>
    ///     <para>
    ///         This table exists because eight surfaces had settled on a chip reading "Editor" for the
    ///         not-playing state while their siblings said "Ready", so the same state had two names
    ///         depending on which component you selected. "Editor" was also the least useful thing a
    ///         chip could say: it told the user the mode they were already in, and said nothing about
    ///         whether the component would actually work when they pressed Play. Every chip now
    ///         carries information.
    ///     </para>
    ///     <para>
    ///         Each entry pairs the label with its tint, because a chip whose colour disagrees with its
    ///         word is worse than no chip — an amber "Ready" reads as a rendering fault. Use
    ///         <see cref="ConvaiEditorChip.Content" /> and <see cref="ConvaiEditorChip.Tint" /> from a
    ///         Convai editor's <c>ChipFacts</c> verdict.
    ///     </para>
    ///     <para>
    ///         A module that genuinely needs a state this table cannot express should add it here with
    ///         a sentence saying what it means, rather than spelling a one-off label at the call site.
    ///         Contents are cached, so reading one per repaint allocates nothing.
    ///     </para>
    /// </remarks>
    internal static class ConvaiEditorChips
    {
        /// <summary>Label of a tile or column counting problems.</summary>
        internal const string ToFixLabel = "To Fix";

        /// <summary>One phrase for a count of problems, including an empty count.</summary>
        internal static string ToFix(int count) => count <= 0 ? "Nothing to Fix" : $"{count} to Fix";

        #region Setup health — what the chip says outside Play mode

        /// <summary>Configured and healthy; it will work when the scene plays.</summary>
        internal static readonly ConvaiEditorChip Ready = new(
            "Ready", "Configured and healthy — this will work when you press Play.", () => Tokens.StatusReady);

        /// <summary>Configured, but something regressed and should be reviewed.</summary>
        internal static readonly ConvaiEditorChip NeedsAttention = new(
            "Needs Attention", "Configured, but something should be reviewed below.", () => Tokens.StatusWarn);

        /// <summary>No content or profile assigned yet — the first-run state.</summary>
        internal static readonly ConvaiEditorChip NotSetUp = new(
            "Not Set Up", "This component has nothing assigned yet.", () => Tokens.StatusIdle);

        /// <summary>Something must be resolved before this component can be set up at all.</summary>
        internal static readonly ConvaiEditorChip ActionNeeded = new(
            "Action Needed", "Something must be resolved before setup can run.", () => Tokens.StatusError);

        #endregion

        #region Runtime state — what the chip says in Play mode

        /// <summary>Running and doing its job.</summary>
        internal static readonly ConvaiEditorChip Live = new(
            "Live", "Running now.", () => Tokens.AccentBright);

        /// <summary>Running, but with nothing to do at this moment.</summary>
        internal static readonly ConvaiEditorChip Idle = new(
            "Idle", "Running, but nothing is happening right now.", () => Tokens.StatusIdle);

        /// <summary>Playing, but this component did not start — usually a setup problem.</summary>
        internal static readonly ConvaiEditorChip Inactive = new(
            "Inactive", "The scene is playing, but this component did not start.", () => Tokens.StatusWarn);

        #endregion

        /// <summary>
        ///     Switched off on this component by the user, in Edit Mode or Play Mode. Not
        ///     <see cref="Inactive" />, which means it should be running and did not start.
        /// </summary>
        internal static readonly ConvaiEditorChip Off = new(
            "Off", "Switched off on this component.", () => Tokens.StatusIdle);

        /// <summary>
        ///     Picks between <see cref="Live" /> and <see cref="Idle" /> for the common case of a
        ///     component that is running and either busy or not.
        /// </summary>
        internal static ConvaiEditorChip Running(bool busy) => busy ? Live : Idle;
    }

    /// <summary>One entry of the <see cref="ConvaiEditorChips" /> vocabulary: a label and its tint.</summary>
    internal readonly struct ConvaiEditorChip
    {
        private readonly Func<Color> _tint;

        /// <param name="tint">
        ///     Reads the tint when the chip is drawn. A delegate, not a colour, because the palette
        ///     depends on the editor skin and Unity forbids reading the skin while a ScriptableObject
        ///     is being constructed. Chips are created in static initializers, and an inspector's or
        ///     a window's statics initialize inside its constructor, so a colour evaluated here threw
        ///     there and left the type unusable until the next script reload.
        /// </param>
        internal ConvaiEditorChip(string label, string tooltip, Func<Color> tint)
        {
            Content = new GUIContent(label, tooltip);
            _tint = tint;
        }

        /// <summary>Cached label and tooltip, so reading this per repaint allocates nothing.</summary>
        internal GUIContent Content { get; }

        /// <summary>The pill tint that agrees with this label's meaning, for the current skin.</summary>
        internal Color Tint => _tint != null ? _tint() : default;
    }
}
