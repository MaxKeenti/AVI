using System.Threading.Tasks;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.Emotion.Editor.AI;
using Unity.Pipeline.Commands;

namespace Convai.Editor.AI.Pipeline
{
    internal static partial class ConvaiPipelineCommands
    {
        [CliCommand("Convai", "ConfigureEmotion", "Adds Convai Emotions to a character so its face reacts to what is said, gives it a personality the project already has, and sets how it detects feelings and what it rests at. Previews by default. Only ever writes fields on the character itself — it never creates or edits a personality asset, so it can never restyle other characters by accident.")]
        private static Task<object> ConfigureEmotion(
            [CliArg("characterInstanceId", "The Convai Character to configure. 0 uses the only one in the active scene.", Required = true)] string characterInstanceId,
            [CliArg("personalityAssetPath", "Project path of an existing personality to give this character. Never creates one — run Convai.InspectEmotionPersonalities to see what the project has. Omit to leave the personality unchanged.")] string personalityAssetPath = null,
            [CliArg("emotionDetection", "How this character works out what it feels. Responsive updates while the reply is spoken and is the default; Accurate reads the whole reply once and works in any language; Off means it never reacts. Omit to leave unchanged.")] EmotionDetectionMode? emotionDetection = null,
            [CliArg("restingMood", "What THIS character rests at between emotions, overriding its personality. An emotion name such as \"joy\"; \"Neutral\" to force no resting mood at all; \"UseProfile\" to defer to the personality. Omit to leave unchanged.")] string restingMood = null,
            [CliArg("restingMoodStrength", "How strong this character's resting mood is, 0 to 1. A mood at 0 shows nothing.")] double? restingMoodStrength = null,
            [CliArg("dryRun", "Preview the changes without touching the scene. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiEmotionMcpTools.Configure(ConvaiPipelineRequest.Create<ConfigureEmotionRequest>(
                    new { emotionDetection, restingMoodStrength, characterInstanceId, personalityAssetPath,
                        restingMood, dryRun })));

        [CliCommand("Convai", "DiagnoseEmotion", "Explains what a Convai character's face will actually do and why: whether it can show emotions at all, how it detects them, which personality tunes it, what it rests at and which setting decided that, and which of its behaviors are switched off or quietly gated by another setting. Answers \"why isn't this character's face doing anything?\". Read-only.")]
        private static Task<object> DiagnoseEmotion(
            [CliArg("characterInstanceId", "The Convai Character to diagnose. 0 uses the only one in the active scene. Default: 0.")] string characterInstanceId = null,
            [CliArg("includeRuntimeState", "Include what the character is feeling right now. Play Mode only. Default: true.")] bool? includeRuntimeState = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiEmotionMcpTools.Diagnose(ConvaiPipelineRequest.Create<DiagnoseEmotionRequest>(
                    new { characterInstanceId, includeRuntimeState })));

        [CliCommand("Convai", "InspectEmotionPersonalities", "Lists the Convai emotion personalities in this project — which character type each one is, what it rests at, which of its behaviors are on, whether it ships with the SDK, and which characters already use it. Read this before giving a character a personality, since these tools assign one but never author one from nothing. Read-only.")]
        private static Task<object> InspectEmotionPersonalities(
            [CliArg("folderPaths", "Project folders to search, e.g. \"Assets/Characters\". Omit to search the whole project.")] string[] folderPaths = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiEmotionMcpTools.InspectPersonalities(ConvaiPipelineRequest.Create<InspectEmotionPersonalitiesRequest>(
                    new { folderPaths })));

        [CliCommand("Convai", "TuneEmotionPersonality", "Changes how a Convai character feels — its character type, what it rests at, how strongly and quickly it shows things, and its feel switches. These live on a personality asset that other characters may share, so this previews first and, on explicit consent, gives the character its own copy and writes only that. It never edits a shared or SDK-shipped personality in place.")]
        private static Task<object> TuneEmotionPersonality(
            [CliArg("characterInstanceId", "The Convai Character whose personality to tune. 0 uses the only one in the active scene.", Required = true)] string characterInstanceId,
            [CliArg("characterType", "Set the whole temperament at once. Composed reads calm and even; Warm is approachable and easy to read; Energetic gives big, fast reactions; Reserved barely shows anything. Omit to leave unchanged.")] CharacterDemeanor? characterType = null,
            [CliArg("restingMood", "What every character on this personality rests at between emotions. An emotion name such as \"joy\", or \"Neutral\" for no resting mood. Omit to leave unchanged.")] string restingMood = null,
            [CliArg("restingMoodStrength", "How strong the resting mood is, 0 to 1. A mood at 0 shows nothing.")] double? restingMoodStrength = null,
            [CliArg("howStronglyItShows", "Overall strength of expression, -1 to 1. Above 0 shows more, below 0 shows less.")] double? howStronglyItShows = null,
            [CliArg("howQuicklyItReacts", "How fast expressions arrive, 0.1 to 20. Higher snaps on, lower eases in.")] double? howQuicklyItReacts = null,
            [CliArg("neverSitsPerfectlyStill", "Keep a trace of movement in the face instead of holding it perfectly still. Also what plays the listening, thinking, reacting and interrupted reactions — turning it off silently disables all four.")] bool? neverSitsPerfectlyStill = null,
            [CliArg("moodFollowsConversation", "Let a sustained conversation slowly tint what this character rests at.")] bool? moodFollowsConversation = null,
            [CliArg("showsMoreThanOneEmotion", "Let related emotions show together instead of one at a time.")] bool? showsMoreThanOneEmotion = null,
            [CliArg("picksUpOtherCharactersMoods", "Faintly echo a nearby Convai character's strong emotion. Does nothing in a scene with only one character.")] bool? picksUpOtherCharactersMoods = null,
            [CliArg("makePersonalityUnique", "Consent to giving this character its own copy of the personality before tuning. Required when the personality is shared or ships with the SDK; without it, nothing is written. Default: false.")] bool? makePersonalityUnique = null,
            [CliArg("dryRun", "Preview the changes without writing anything or creating any asset. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiEmotionMcpTools.Tune(ConvaiPipelineRequest.Create<TuneEmotionPersonalityRequest>(
                    new { characterType, restingMoodStrength, howStronglyItShows, howQuicklyItReacts,
                        neverSitsPerfectlyStill, moodFollowsConversation, showsMoreThanOneEmotion,
                        picksUpOtherCharactersMoods, characterInstanceId, restingMood, makePersonalityUnique,
                        dryRun })));
    }
}
