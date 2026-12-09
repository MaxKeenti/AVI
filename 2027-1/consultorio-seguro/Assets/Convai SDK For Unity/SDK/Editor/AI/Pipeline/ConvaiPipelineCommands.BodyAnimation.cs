using System.Threading.Tasks;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Editor.AI;
using Unity.Pipeline.Commands;

namespace Convai.Editor.AI.Pipeline
{
    internal static partial class ConvaiPipelineCommands
    {
        [CliCommand("Convai", "ConfigureBodyAnimation", "Adds Convai Body Animation to a character and sets it up — the shipped animation content, whether the character can walk, and how it moves. Previews by default. Assigns existing content assets; never creates, edits or measures an asset, and never touches an Animator Controller. Omitted settings are left unchanged.")]
        private static Task<object> ConfigureBodyAnimation(
            [CliArg("characterInstanceId", "The Convai Character to configure. 0 uses the only one in the active scene.", Required = true)] string characterInstanceId,
            [CliArg("includeMovement", "Add movement so the character can walk, jog, turn and stop. Leave it off for a receptionist or a seated character — everything else works in place. Default: true.")] bool? includeMovement = null,
            [CliArg("profileAssetPath", "Project path of an existing Body Animation Profile, which bundles an Animation Set and a Config. Never creates one — omit it and the SDK's shipped content is assigned instead.")] string profileAssetPath = null,
            [CliArg("animationSetAssetPath", "Project path of an existing Animation Set. It is saved in a new Body Animation Profile for this character alone, so a shared profile is never changed. Never creates an Animation Set.")] string animationSetAssetPath = null,
            [CliArg("configAssetPath", "Project path of an existing Body Animation Config. It is saved in a new Body Animation Profile for this character alone, so a shared profile is never changed. Never creates a Config.")] string configAssetPath = null,
            [CliArg("speedProfile", "Whether a move walks or jogs. Auto decides per destination from how far it is; Walk and Jog force one gait for every move. Omit to leave unchanged.")] LocomotionSpeedProfile? speedProfile = null,
            [CliArg("autoJogDistanceMeters", "Auto profile only: destinations farther than this are jogged to, nearer ones walked. Omit to leave unchanged.")] double? autoJogDistanceMeters = null,
            [CliArg("minJogDistanceMeters", "Legs shorter than this always walk, even on the Jog profile — jogging needs room to accelerate, cruise and plant a stop. Omit to leave unchanged.")] double? minJogDistanceMeters = null,
            [CliArg("accelerationMetersPerSecondSquared", "How fast the character gets up to speed. Human-like ramps sit around 3–5; Unity's own default of 8 reads as a lurch. Omit to leave unchanged.")] double? accelerationMetersPerSecondSquared = null,
            [CliArg("rotationDegreesPerSecond", "Turn rate while following a path. Turning on the spot is animation-driven and ignores this. Omit to leave unchanged.")] double? rotationDegreesPerSecond = null,
            [CliArg("dryRun", "Preview the changes without touching the scene. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiBodyAnimationMcpTools.Configure(ConvaiPipelineRequest.Create<ConfigureBodyAnimationRequest>(
                    new { profileAssetPath, animationSetAssetPath, configAssetPath, speedProfile,
                        autoJogDistanceMeters, minJogDistanceMeters, accelerationMetersPerSecondSquared,
                        rotationDegreesPerSecond, characterInstanceId, includeMovement, dryRun })));

        [CliCommand("Convai", "DiagnoseBodyAnimation", "Explains what a character's body animation is actually doing: whether it is set up at all, whether the rig can drive it, which animation content it resolved, which behaviors work and which are inert because this character has no clips for them, how the rig's scale is calibrated, and live state in Play Mode. Read-only.")]
        private static Task<object> DiagnoseBodyAnimation(
            [CliArg("characterInstanceId", "The Convai Character to diagnose. 0 uses the only one in the active scene. Default: 0.")] string characterInstanceId = null,
            [CliArg("includeRuntimeState", "Include what the character is animating right now. Play Mode only. Default: true.")] bool? includeRuntimeState = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiBodyAnimationMcpTools.Diagnose(ConvaiPipelineRequest.Create<DiagnoseBodyAnimationRequest>(
                    new { characterInstanceId, includeRuntimeState })));

        [CliCommand("Convai", "InspectBodyAnimationContent", "Lists what a character's Animation Set can actually perform — the idle, talk, listen and think pools, every action and gesture with the names you can play it by, walking coverage, and pointing directions. Read-only. Call this before writing code that uses PlayAction.")]
        private static Task<object> InspectBodyAnimationContent(
            [CliArg("characterInstanceId", "The Convai Character whose animation content to list. 0 uses the only one in the active scene. Ignored when animationSetAssetPath is given. Default: 0.")] string characterInstanceId = null,
            [CliArg("animationSetAssetPath", "Project path of an Animation Set to inspect directly, with no character involved — for comparing two sets, or reading one before assigning it.")] string animationSetAssetPath = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiBodyAnimationMcpTools.InspectContent(ConvaiPipelineRequest.Create<InspectBodyAnimationContentRequest>(
                    new { animationSetAssetPath, characterInstanceId })));

        [CliCommand("Convai", "TuneBodyAnimationPersonality", "Tunes how expressive and how calm a character is, and whether it keeps busy when alone. Because one Body Animation Config can be shared by many characters, this makes a private copy for the named character before changing anything, so tuning one character never changes another. Previews by default and needs explicit consent before copying.")]
        private static Task<object> TuneBodyAnimationPersonality(
            [CliArg("characterInstanceId", "The Convai Character to tune. 0 uses the only one in the active scene.", Required = true)] string characterInstanceId,
            [CliArg("archetype", "A named personality preset, which writes a documented combination of the values below in one step. Composed is a receptionist or clerk; Warm is the SDK default; Energetic is a tour guide or host; Reserved is nearly still. Omit to leave the current values alone.")] CharacterDemeanor? archetype = null,
            [CliArg("howExpressive", "How large and how frequent talking gestures are, from 0 to 2. 0 is nearly still, 1 is the default, 2 is maximally lively. Omit to leave unchanged.")] double? howExpressive = null,
            [CliArg("howCalm", "How long the character holds a pose and how gently it settles between them, from 0 to 2. Higher reads as more composed and deliberate. Omit to leave unchanged.")] double? howCalm = null,
            [CliArg("keepsBusyWhenAlone", "Whether the character performs small activities on its own after a while of silence. It plays clips tagged Ambient, so it does nothing until the animation set has one. Omit to leave unchanged.")] bool? keepsBusyWhenAlone = null,
            [CliArg("howOftenSeconds", "Average seconds between those activities. Omit to leave unchanged.")] double? howOftenSeconds = null,
            [CliArg("makeConfigUnique", "Consent to giving this character its own copy of the config. Required before applying when the config is shared by more than one character; a preview always tells you whether it will be needed. Default: false.")] bool? makeConfigUnique = null,
            [CliArg("dryRun", "Preview the change, and whether a copy is needed, without writing anything. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiBodyAnimationMcpTools.Tune(ConvaiPipelineRequest.Create<TuneBodyAnimationPersonalityRequest>(
                    new { archetype, howExpressive, howCalm, keepsBusyWhenAlone, howOftenSeconds,
                        characterInstanceId, makeConfigUnique, dryRun })));
    }
}
