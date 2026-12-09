using System;
using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.UI;
using UnityEditor;
using UnityEngine;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Diagnostics
{
    /// <summary>How a finding is voiced: as a requirement of core setup, or as an offer on an optional module.</summary>
    public enum ConvaiSetupTone
    {
        /// <summary>Warnings identify configuration that needs attention.</summary>
        Required,
        /// <summary>Warnings suggest improvements to an optional feature.</summary>
        Optional
    }

    /// <summary>The shared decision for inspector headers, list cards and window headers.</summary>
    internal readonly struct ConvaiChipFacts
    {
        internal ConvaiChipFacts(bool switchedOff, bool showsRuntime, bool started, bool busy,
            bool configured, ConvaiModuleFindingSeverity worst, ConvaiSetupTone tone)
        {
            Chip = switchedOff ? ConvaiEditorChips.Off
                : showsRuntime ? (started ? ConvaiEditorChips.Running(busy) : ConvaiEditorChips.Inactive)
                : ConvaiSetupStatus.Chip(configured, worst, tone);
        }

        /// <summary>Combines cached setup facts with the component's current runtime state.</summary>
        /// <remarks>
        ///     A disabled component reads Off, unless setup is blocked: an embodiment component that
        ///     is not on a Convai character disables itself, and its header must then agree with its
        ///     checklist rather than read as a choice the user made.
        /// </remarks>
        internal static ConvaiChipFacts For(UnityEngine.Object target, bool reportsRuntime, bool configured,
            ConvaiModuleFindingSeverity worst, ConvaiSetupTone tone, bool busy = true, bool switchedOff = false,
            bool? started = null)
        {
            bool disabled = target is Behaviour { enabled: false };
            bool blocked = disabled && !switchedOff && worst == ConvaiModuleFindingSeverity.Error;
            return new ConvaiChipFacts(switchedOff || (disabled && !blocked),
                reportsRuntime && EditorApplication.isPlaying && !blocked,
                started ?? target is Behaviour { isActiveAndEnabled: true }, busy, configured, worst, tone);
        }

        internal ConvaiEditorChip Chip { get; }
        internal bool ReportsSetupWork => Chip.Content == ConvaiEditorChips.ActionNeeded.Content
            || Chip.Content == ConvaiEditorChips.NotSetUp.Content || Chip.Content == ConvaiEditorChips.NeedsAttention.Content;
    }

    /// <summary>
    ///     The one place a setup finding becomes something a user reads: its status word, its tint,
    ///     its check row, its message box and the chip of the thing it belongs to. Inspectors, feature
    ///     windows, the Troubleshooter and the Home window all draw findings through here, so the same
    ///     finding looks and reads the same everywhere.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Two tones.</b> Core setup (a Character, the Room, the Player) is
    ///         <see cref="ConvaiSetupTone.Required" />: a warning is something to check, in the warn
    ///         tint. An embodiment module (Gaze, Emotion, Body Animation, Body Language, Lip Sync) is
    ///         <see cref="ConvaiSetupTone.Optional" />: a character without it, or without one of its
    ///         extras, is working correctly, so a warning is voiced as an offer in the info tint and
    ///         an info row is marked optional. Colouring an offer as a problem is a false alarm.
    ///     </para>
    ///     <para>
    ///         A healthy row carries no word; the dot already says it, and a column of "Ready"
    ///         teaches the eye to skip the place where "Blocked" will appear. Every other row has a
    ///         word, so the verdict never rests on colour alone.
    ///     </para>
    /// </remarks>
    internal static class ConvaiSetupStatus
    {
        internal const string FoundAutomaticallyTitle = "Found Automatically";

        /// <summary>Explains how the runtime fills an empty reference.</summary>
        internal static void FoundAutomatically(string message, string assignLabel = null, Action assign = null) =>
            Theme.InfoBox(FoundAutomaticallyTitle, message, assignLabel, assign);

        internal static Color Tint(ConvaiModuleFindingSeverity severity, ConvaiSetupTone tone = ConvaiSetupTone.Required) =>
            (severity, tone) switch
            {
                (ConvaiModuleFindingSeverity.Error, _) => Theme.StatusError,
                (ConvaiModuleFindingSeverity.Warning, ConvaiSetupTone.Optional) => Theme.StatusInfo,
                (ConvaiModuleFindingSeverity.Warning, _) => Theme.StatusWarn,
                (ConvaiModuleFindingSeverity.Info, ConvaiSetupTone.Optional) => Theme.StatusIdle,
                _ => Theme.StatusReady
            };

        /// <summary>The status word, or null when the row needs none.</summary>
        /// <remarks>
        ///     Reads no colour, so it is safe in a static initializer: the palette depends on the
        ///     editor skin, which Unity forbids reading while an inspector or window is constructed.
        /// </remarks>
        internal static string Word(ConvaiModuleFindingSeverity severity, ConvaiSetupTone tone = ConvaiSetupTone.Required) =>
            (severity, tone) switch
            {
                (ConvaiModuleFindingSeverity.Error, _) => "Blocked",
                (ConvaiModuleFindingSeverity.Warning, ConvaiSetupTone.Optional) => "Suggested",
                (ConvaiModuleFindingSeverity.Warning, _) => "Check this",
                (ConvaiModuleFindingSeverity.Info, ConvaiSetupTone.Optional) => "Optional",
                _ => null
            };

        /// <summary>The mark a severity carries in a finding's headline.</summary>
        internal static string Glyph(ConvaiModuleFindingSeverity severity) =>
            severity switch
            {
                ConvaiModuleFindingSeverity.Error => ConvaiEditorGlyphs.Status.Fail,
                ConvaiModuleFindingSeverity.Warning => ConvaiEditorGlyphs.Status.Warn,
                ConvaiModuleFindingSeverity.Info => ConvaiEditorGlyphs.Status.Info,
                _ => ConvaiEditorGlyphs.Status.Ok
            };

        /// <summary>An optional warning uses the informational mark.</summary>
        internal static string Glyph(ConvaiModuleFindingSeverity severity, ConvaiSetupTone tone) =>
            (severity, tone) switch
            {
                (ConvaiModuleFindingSeverity.Warning, ConvaiSetupTone.Optional) => Glyph(ConvaiModuleFindingSeverity.Info),
                _ => Glyph(severity)
            };

        /// <summary>One check row.</summary>
        internal static void Row(ConvaiModuleFindingSeverity severity, string title, string message,
            ConvaiSetupTone tone = ConvaiSetupTone.Required)
        {
            Theme.CheckRow(Tint(severity, tone), Word(severity, tone), title, message);
        }

        /// <summary>
        ///     The button a finding's row offers: its fix when it has one, otherwise its Open action.
        ///     False for a check that passed, which offers no action, and for a finding with neither.
        /// </summary>
        internal static bool TryGetAction(in ConvaiSetupFinding finding, out string label, out Action action)
        {
            if (finding.Severity != ConvaiModuleFindingSeverity.Ok && finding.IsFixable)
            {
                label = finding.FixLabel;
                action = finding.Fix;
                return true;
            }

            if (finding.Severity != ConvaiModuleFindingSeverity.Ok && finding.CanOpen)
            {
                label = finding.OpenLabel;
                action = finding.Open;
                return true;
            }

            label = null;
            action = null;
            return false;
        }

        /// <summary>The tone-aware message box for a finding, returning its action. Ok draws nothing.</summary>
        internal static ConvaiFindingCommand Box(in ConvaiSetupFinding finding, ConvaiSetupTone tone)
        {
            if (finding.Severity == ConvaiModuleFindingSeverity.Ok) return default;
            string label = finding.IsFixable ? finding.FixLabel : null;
            if (!Theme.FindingBox(BoxTint(finding.Severity, tone), Glyph(finding.Severity, tone),
                    finding.Title, finding.Message, label)) return default;
            return new ConvaiFindingCommand(ConvaiFindingCommandKind.Fix, finding);
        }

        internal static Color BoxTint(ConvaiModuleFindingSeverity severity, ConvaiSetupTone tone) =>
            severity == ConvaiModuleFindingSeverity.Info ? Theme.StatusInfo : Tint(severity, tone);

        /// <summary>A box per finding, in order, returning the pressed action for deferred execution.</summary>
        internal static ConvaiFindingCommand Boxes(IReadOnlyList<ConvaiSetupFinding> findings, ConvaiSetupTone tone)
        {
            ConvaiFindingCommand pressed = default;
            if (findings == null) return pressed;
            for (int i = 0; i < findings.Count; i++)
            {
                ConvaiFindingCommand command = Box(findings[i], tone);
                if (command.HasCommand) pressed = command;
            }
            return pressed;
        }

        /// <summary>Checks decide an unfinished setup. Once configured, its findings also affect the verdict.</summary>
        internal static ConvaiModuleFindingSeverity Worst(IReadOnlyList<ConvaiSetupFinding> checks,
            IReadOnlyList<ConvaiSetupFinding> findings, bool configured)
        {
            ConvaiModuleFindingSeverity worst = Worst(checks);
            if (!configured) return worst;
            ConvaiModuleFindingSeverity found = Worst(findings);
            return found > worst ? found : worst;
        }

        /// <summary>The most severe severity in the list; Ok for an empty or null list.</summary>
        internal static ConvaiModuleFindingSeverity Worst(IReadOnlyList<ConvaiSetupFinding> findings)
        {
            var worst = ConvaiModuleFindingSeverity.Ok;
            if (findings == null) return worst;
            for (int i = 0; i < findings.Count; i++)
            {
                ConvaiModuleFindingSeverity severity = findings[i].Severity;
                if (severity > worst) worst = severity;
            }
            return worst;
        }

        /// <summary>
        ///     The header or card chip for a target: not configured, or its worst finding. In the
        ///     <see cref="ConvaiSetupTone.Optional" /> tone a warning is an offer, so the chip stays
        ///     <see cref="ConvaiEditorChips.Ready" />; only an error is <see cref="ConvaiEditorChips.ActionNeeded" />.
        /// </summary>
        internal static ConvaiEditorChip Chip(
            bool configured, ConvaiModuleFindingSeverity worst, ConvaiSetupTone tone = ConvaiSetupTone.Required) =>
            (worst, configured, tone) switch
            {
                (ConvaiModuleFindingSeverity.Error, _, _) => ConvaiEditorChips.ActionNeeded,
                (_, false, _) => ConvaiEditorChips.NotSetUp,
                (ConvaiModuleFindingSeverity.Warning, true, ConvaiSetupTone.Required) => ConvaiEditorChips.NeedsAttention,
                _ => ConvaiEditorChips.Ready
            };

        /// <summary>
        ///     The accent a section of check rows takes on its header: the error tint when one of its
        ///     rows is blocked (in either tone), the warn tint when one needs attention in
        ///     <paramref name="tone" />, otherwise null for the default accent. A section whose rows
        ///     are all fine or offers stays in the default accent.
        /// </summary>
        internal static Color? SectionAccent(ConvaiModuleFindingSeverity worst, ConvaiSetupTone tone = ConvaiSetupTone.Required) =>
            worst == ConvaiModuleFindingSeverity.Error ? Theme.StatusError
            : worst == ConvaiModuleFindingSeverity.Warning && tone == ConvaiSetupTone.Required ? Theme.StatusWarn
            : (Color?)null;
    }
}
