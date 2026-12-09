using System.IO;
using System.Linq;
using Catalog = Convai.Editor.ConvaiMcpToolCatalog;

namespace Convai.Editor.AI
{
    internal static partial class ConvaiMcpTools
    {
        private const string Docs = "Documentation/";

        private static Guidance BuildGuidance(ConvaiGuidanceTopic topic)
        {
            switch (topic)
            {
                case ConvaiGuidanceTopic.Setup:
                    return new Guidance(
                        "Complete runnable Convai scene setup proactively; an explicit setup request authorizes safe, reversible defaults.",
                        "references/quickstart.md",
                        AllToolIds,
                        Docs + "setup.md", Docs + "convai-home.md", Docs + "api-entrypoints.md");
                case ConvaiGuidanceTopic.Actions:
                    return new Guidance(
                        "Author explicit action affordances and bind local executors; never infer affordances from scene metadata.",
                        "references/custom-actions.md",
                        WithBaseTools(Catalog.ConfigureActions, "Convai.DiagnoseActions", "Convai.SimulateAction"),
                        Docs + "actions.md", Docs + "actions-authoring.md", Docs + "actions-catalog.md",
                        Docs + "actions-integration-tutorial.md", Docs + "actions-extending.md");
                case ConvaiGuidanceTopic.DynamicContext:
                    return new Guidance(
                        "Send state, events, and attention-object changes through the character dynamic-context facade.",
                        "references/dynamic-context-and-scene-objects.md",
                        WithBaseTools(),
                        Docs + "dynamic-context.md");
                case ConvaiGuidanceTopic.Vision:
                    return new Guidance(
                        "Configure a vision publisher and one frame source under the room hierarchy before enabling video mode.",
                        "references/workflows.md",
                        WithBaseTools(),
                        Docs + "vision.md", Docs + "dynamic-vision-context.md");
                case ConvaiGuidanceTopic.Narrative:
                    return new Guidance(
                        "Use the Narrative module for section state and named or inline trigger workflows.",
                        "references/narrative.md",
                        WithBaseTools(Catalog.ConfigureNarrative, "Convai.DiagnoseNarrative"),
                        Docs + "narrative-design.md");
                case ConvaiGuidanceTopic.Embodiment:
                    return new Guidance(
                        "Embodiment is the set of optional, cooperating features that give a character a face and a body: gaze, emotion, body animation, body language and lip sync.",
                        "references/embodiment.md",
                        new[]
                        {
                            Catalog.DiagnoseEmbodiment, Catalog.ConfigureEmbodiment, Catalog.InspectEmbodimentPresets,
                            Catalog.ConfigureGaze, Catalog.DiagnoseGaze, "Convai.MarkGazeTarget",
                            Catalog.ConfigureLipSync, "Convai.DiagnoseLipSync",
                            Catalog.ConfigureBodyAnimation, Catalog.DiagnoseBodyAnimation,
                            "Convai.InspectBodyAnimationContent", "Convai.TuneBodyAnimationPersonality",
                            Catalog.ConfigureBodyLanguage, Catalog.DiagnoseBodyLanguage, "Convai.InspectBodyLanguagePersonalities",
                            Catalog.ConfigureEmotion, Catalog.DiagnoseEmotion,
                            "Convai.InspectEmotionPersonalities", "Convai.TuneEmotionPersonality",
                            "Convai.InspectScene", "Convai.ValidateSetup"
                        },
                        Docs + "embodiment.md", Docs + "gaze.md", Docs + "emotion.md",
                        Docs + "body-animation.md", Docs + "body-language.md", Docs + "lip-sync.md",
                        Docs + "conversation-flow.md");
                case ConvaiGuidanceTopic.Gaze:
                    return new Guidance(
                        "Gaze gives a character eye contact; adding the Gaze component is the only required step.",
                        "references/embodiment.md",
                        new[] { Catalog.DiagnoseGaze, Catalog.ConfigureGaze, "Convai.MarkGazeTarget", "Convai.InspectScene", "Convai.ValidateSetup" },
                        Docs + "gaze.md");
                case ConvaiGuidanceTopic.BodyAnimation:
                    return new Guidance(
                        "Body Animation makes a character idle, talk, gesture, point and walk, and stays content-gated until its animation set carries clips.",
                        "references/embodiment.md",
                        new[]
                        {
                            Catalog.DiagnoseBodyAnimation, Catalog.ConfigureBodyAnimation,
                            "Convai.InspectBodyAnimationContent", "Convai.TuneBodyAnimationPersonality",
                            "Convai.InspectScene", "Convai.ValidateSetup"
                        },
                        Docs + "body-animation.md");
                case ConvaiGuidanceTopic.BodyLanguage:
                    return new Guidance(
                        "Body Language adds breathing, posture, weight shifts, sway, co-speech gesturing and embodied listening, with no clips or profile asset required.",
                        "references/embodiment.md",
                        new[]
                        {
                            Catalog.DiagnoseBodyLanguage, Catalog.ConfigureBodyLanguage, "Convai.InspectBodyLanguagePersonalities",
                            "Convai.InspectScene", "Convai.ValidateSetup"
                        },
                        Docs + "body-language.md");
                case ConvaiGuidanceTopic.Emotion:
                    return new Guidance(
                        "Give a Convai character a face that reacts to what is said, and tune its temperament without restyling every other character that shares its personality.",
                        "references/embodiment.md",
                        new[]
                        {
                            Catalog.DiagnoseEmotion, Catalog.ConfigureEmotion,
                            "Convai.InspectEmotionPersonalities", "Convai.TuneEmotionPersonality",
                            "Convai.InspectScene", "Convai.ValidateSetup"
                        },
                        Docs + "emotion.md");
                case ConvaiGuidanceTopic.MultiCharacter:
                    return new Guidance(
                        "A Convai room holds every active Convai Character in the loaded scenes, so adding a second working character to a working scene is the whole setup.",
                        "references/multiple-characters.md",
                        new[]
                        {
                            "Convai.ConfigureConversationTargeting", "Convai.ConfigureGroupConversation",
                            "Convai.SetupMultiCharacterRoster", "Convai.SimulateConversationTargeting",
                            "Convai.SetConversationTarget", "Convai.UpdateCharacterRoster",
                            "Convai.WaitForCharacterReady", "Convai.WaitForMultiCharacterState",
                            "Convai.ConfigureCharacter", "Convai.DiagnoseConversation", "Convai.ValidateSetup",
                            "Convai.InspectScene", "Convai.TraceRuntimeEvents"
                        },
                        Docs + "multi-character-conversation.md", Docs + "group-conversation.md", Docs + "working-with-events.md");
                case ConvaiGuidanceTopic.SceneTagging:
                    return new Guidance(
                        "The Scene Auto Tagger has Convai Vision name and describe scene props and applies the text as World Objects; it uploads captures, so run it only when the user asked to tag or describe the scene.",
                        "references/scene-tagging.md",
                        new[]
                        {
                            "Convai.FindSceneTagCandidates", "Convai.DescribeSceneView", "Convai.TagSceneObjects",
                            "Convai.GetSceneTagRun", "Convai.ApplySceneTags", "Convai.InspectScene", "Convai.ValidateSetup"
                        },
                        Docs + "scene-auto-tagger.md");
                case ConvaiGuidanceTopic.Events:
                    return new Guidance(
                        "Prefer ConvaiManager.Events for typed code and relay components for Inspector-driven UnityEvents.",
                        "references/runtime-debugging.md",
                        WithBaseTools(),
                        Docs + "working-with-events.md", Docs + "transcripts.md");
                case ConvaiGuidanceTopic.Runtime:
                    return new Guidance(
                        "Use ConvaiManager for session ownership, Audio for room audio, and Transcripts for canonical history.",
                        "references/runtime-debugging.md",
                        WithBaseTools("Convai.DiagnoseConversation", "Convai.TraceRuntimeEvents", "Convai.DiagnoseActions", Catalog.DiagnoseTranscripts),
                        Docs + "api-entrypoints.md", Docs + "transcripts.md", Docs + "turn-taking.md",
                        Docs + "troubleshooting.md");
                default:
                    return new Guidance(
                        "Use Convai tools for SDK-aware scene work and the client's Unity tools for generic project changes; the skill holds the workflows.",
                        ConvaiSkillSourceResolver.SkillFileName,
                        new[] { "Convai.GetGuidance", "Convai.GetProjectStatus", "Convai.InspectScene", "Convai.ValidateSetup" },
                        Docs + "README.md", Docs + "api-entrypoints.md");
            }
        }

        private static string[] WithBaseTools(params string[] featureTools) =>
            new[] { "Convai.GetGuidance", "Convai.InspectScene", "Convai.ValidateSetup" }.Concat(featureTools).ToArray();

        private static readonly string[] AllToolIds = Catalog.All.ToArray();

        /// <summary>
        ///     Paths are written relative to the SDK root and resolved against the installed layout, so they
        ///     open in the Asset Store folder, the embedded package and the package cache alike.
        /// </summary>
        private sealed class Guidance
        {
            public Guidance(string summary, string skillFile, string[] convaiTools, params string[] documentation)
            {
                string sdkRoot = ConvaiSdkLocation.SdkRoot;
                string projectRoot = ConvaiSdkLocation.ProjectRoot;
                string Resolve(string sdkRelativePath) => sdkRoot == null
                    ? ConvaiSkillSourceResolver.Normalize(sdkRelativePath)
                    : ConvaiSkillSourceResolver.ToInstructionPointer(projectRoot, Path.Combine(sdkRoot, sdkRelativePath));

                Summary = summary;
                SkillReference = Resolve(Path.Combine(ConvaiSkillSourceResolver.GetSkillRoot(string.Empty), skillFile));
                ConvaiTools = convaiTools;
                Documentation = documentation.Select(Resolve).ToArray();
            }

            public string Summary { get; }
            public string SkillReference { get; }
            public string[] ConvaiTools { get; }
            public string[] Documentation { get; }
        }
    }
}
