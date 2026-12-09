using System.Collections.Generic;

namespace Convai.Editor
{
    /// <summary>
    ///     Every Convai tool ID. Pipeline exposes each one as an MCP tool with the dot replaced by an
    ///     underscore. It lives here so the AI Coding setup can count commands without referencing the
    ///     tool assemblies.
    /// </summary>
    internal static class ConvaiMcpToolCatalog
    {
        internal const string ConfigureActions = "Convai.ConfigureActions";
        internal const string ConfigureBodyAnimation = "Convai.ConfigureBodyAnimation";
        internal const string ConfigureBodyLanguage = "Convai.ConfigureBodyLanguage";
        internal const string ConfigureEmbodiment = "Convai.ConfigureEmbodiment";
        internal const string ConfigureEmotion = "Convai.ConfigureEmotion";
        internal const string ConfigureGaze = "Convai.ConfigureGaze";
        internal const string ConfigureLipSync = "Convai.ConfigureLipSync";
        internal const string ConfigureNarrative = "Convai.ConfigureNarrative";
        internal const string ConfigureTranscripts = "Convai.ConfigureTranscripts";
        internal const string DiagnoseBodyAnimation = "Convai.DiagnoseBodyAnimation";
        internal const string DiagnoseBodyLanguage = "Convai.DiagnoseBodyLanguage";
        internal const string DiagnoseEmbodiment = "Convai.DiagnoseEmbodiment";
        internal const string DiagnoseEmotion = "Convai.DiagnoseEmotion";
        internal const string DiagnoseGaze = "Convai.DiagnoseGaze";
        internal const string DiagnoseTranscripts = "Convai.DiagnoseTranscripts";
        internal const string InspectEmbodimentPresets = "Convai.InspectEmbodimentPresets";

        internal static readonly IReadOnlyList<string> All = new[]
        {
            "Convai.ApplySceneTags",
            "Convai.ConfigureCharacter",
            ConfigureActions,
            ConfigureBodyAnimation,
            ConfigureBodyLanguage,
            ConfigureEmbodiment,
            ConfigureEmotion,
            ConfigureGaze,
            "Convai.ConfigureGroupConversation",
            ConfigureLipSync,
            "Convai.ConfigureConversationTargeting",
            ConfigureNarrative,
            "Convai.ConfigurePlayer",
            "Convai.ConfigureRoom",
            ConfigureTranscripts,
            "Convai.DescribeSceneView",
            "Convai.DiagnoseActions",
            DiagnoseBodyAnimation,
            DiagnoseBodyLanguage,
            "Convai.DiagnoseConversation",
            DiagnoseEmbodiment,
            DiagnoseEmotion,
            DiagnoseGaze,
            "Convai.DiagnoseLipSync",
            "Convai.DiagnoseNarrative",
            DiagnoseTranscripts,
            "Convai.FindSceneTagCandidates",
            "Convai.GetCharacterMemorySettings",
            "Convai.GetGuidance",
            "Convai.GetProjectStatus",
            "Convai.GetSceneTagRun",
            "Convai.InspectBodyAnimationContent",
            "Convai.InspectBodyLanguagePersonalities",
            InspectEmbodimentPresets,
            "Convai.InspectEmotionPersonalities",
            "Convai.InspectScene",
            "Convai.MarkGazeTarget",
            "Convai.SendTextMessage",
            "Convai.SetCharacterMemorySettings",
            "Convai.SetupConversationScene",
            "Convai.SetupMultiCharacterRoster",
            "Convai.SetConversationTarget",
            "Convai.SimulateAction",
            "Convai.TagSceneObjects",
            "Convai.SimulateConversationTargeting",
            "Convai.TraceRuntimeEvents",
            "Convai.TuneBodyAnimationPersonality",
            "Convai.TuneEmotionPersonality",
            "Convai.UpdateCharacterRoster",
            "Convai.ValidateSetup",
            "Convai.WaitForCharacterReady",
            "Convai.WaitForMultiCharacterState"
        };
    }
}
