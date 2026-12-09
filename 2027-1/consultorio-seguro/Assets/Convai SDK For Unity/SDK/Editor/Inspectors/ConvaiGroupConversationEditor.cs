using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Runtime.GroupConversation;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Convai editor for <see cref="ConvaiGroupConversation" /> — the opt-in scene component that turns a
    ///     multi-character room into a group voice conversation.
    /// </summary>
    [CustomEditor(typeof(ConvaiGroupConversation))]
    internal sealed class ConvaiGroupConversationEditor : ConvaiInspectorEditor
    {
        /// <summary>One box per problem, combining every message with the same title.</summary>
        private readonly List<ConvaiSetupFinding> _findings = new();
        private readonly List<ConvaiSetupFinding> _scratchFindings = new();

        /// <summary>Each problem stops the room from connecting, so the chip and boxes read as errors.</summary>
        protected override ConvaiChipFacts? ChipFacts => SetupFacts(true,
            _findings.Count == 0 ? ConvaiModuleFindingSeverity.Ok : ConvaiModuleFindingSeverity.Error);

        /// <summary>Validation scans loaded scenes on the template's refresh schedule, not every pass.</summary>
        protected override void OnRefresh()
        {
            _findings.Clear();
            _scratchFindings.Clear();
            var group = (ConvaiGroupConversation)target;
            ConvaiGroupConversationValidation.CollectFindings(group.gameObject, group, _scratchFindings);
            foreach (ConvaiSetupFinding finding in _scratchFindings)
            {
                int index = _findings.FindIndex(existing => existing.Title == finding.Title);
                if (index < 0)
                {
                    _findings.Add(finding);
                    continue;
                }
                ConvaiSetupFinding first = _findings[index];
                _findings[index] = new ConvaiSetupFinding(first.Id, first.Severity, first.Title,
                    first.Message + "\n" + finding.Message, first.FixLabel, first.Fix, first.FixPreview,
                    first.Locate, first.LocateHint, first.DocsUrl, first.OpenLabel, first.Open, first.OpenHint);
            }
        }

        protected override void DrawHeaderExtras() =>
            RunAfterPass(ConvaiSetupStatus.Boxes(_findings, Tone));

        protected override string Title => "Group Conversation";
        protected override string Subtitle => "Characters talking together";

        protected override string Purpose =>
            "Lets the room's characters talk among themselves while the player listens and joins in with " +
            "push-to-talk. Enable it before a multi-character room connects; the scene brief and topics " +
            "set what they talk about.";
    }
}
