using System.Threading.Tasks;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Core;
using Convai.Modules.Gaze.Editor.AI;
using Unity.Pipeline.Commands;

namespace Convai.Editor.AI.Pipeline
{
    internal static partial class ConvaiPipelineCommands
    {
        [CliCommand("Convai", "ConfigureGaze", "Adds Convai Gaze to a character and tunes how it makes eye contact — who it treats as the player, how strongly it commits, how it turns its body, and which optional extras it has. Previews by default. Assigns an existing Gaze Profile if the project has one; never creates or edits an asset. Omitted settings are left unchanged.")]
        private static Task<object> ConfigureGaze(
            [CliArg("characterInstanceId", "The Convai Character to configure. 0 uses the only one in the active scene.", Required = true)] string characterInstanceId,
            [CliArg("eyeContactMode", "How strongly the character commits to the player. Natural follows the profile's per-state behavior; Speaking Focus locks on only while it is talking; Conversation Lock never looks away during a conversation; Always Lock never looks away at all. Omit to leave unchanged.")] GazeEyeContactMode? eyeContactMode = null,
            [CliArg("focusFidelity", "Precision while locked on. Social keeps subtle eye life; Exact suppresses look-aways entirely. Omit to leave unchanged.")] GazeFocusFidelity? focusFidelity = null,
            [CliArg("playerAnchorInstanceId", "The transform this character should treat as the player (Player Anchor Override) — for split-screen, multiplayer, or cutscene rigs. Omit to leave unchanged. To go back to the main camera, use clearPlayerAnchorOverride or pass 0.")] string playerAnchorInstanceId = null,
            [CliArg("clearPlayerAnchorOverride", "Clear Player Anchor Override so the character goes back to watching the main camera.")] bool? clearPlayerAnchorOverride = null,
            [CliArg("playerAnchorAimMode", "Where on the player the character aims (Aim Point). Omit to leave unchanged.")] GazeAnchorAimMode? playerAnchorAimMode = null,
            [CliArg("playerAnchorAimOffset", "Anchor-local aim point, used when Aim Point is Local Offset.")] AimOffsetInput playerAnchorAimOffset = null,
            [CliArg("bodyTurnStyle", "How the character turns to face something behind it. Stepping Turn plays the body's own turn animation; Smooth Rotation turns the character directly and needs no clips. Omit to leave unchanged.")] GazeBodyTurnStyle? bodyTurnStyle = null,
            [CliArg("allowScriptedOverrides", "Let a scripted look-at request take over during Exact focus (Allow Scripted Overrides).")] bool? allowScriptedOverrides = null,
            [CliArg("lockBlocksGlances", "While locked on the player, absorb brief glances so nothing pulls the eyes away (Lock Blocks Glances).")] bool? lockBlocksGlances = null,
            [CliArg("autoCreatePlayerAnchor", "Create a Gaze Player Anchor at runtime when the character has no target provider (Auto Create Player Anchor).")] bool? autoCreatePlayerAnchor = null,
            [CliArg("profileAssetPath", "Project path of an existing Gaze Profile to give this character a personality. Never creates one — if the project has none, the response names the menu path that does.")] string profileAssetPath = null,
            [CliArg("capabilities", "The optional extras this character should end up with — the exact set, so a capability left out is removed. Omit the field entirely to leave the extras alone on a character that already has gaze.")] GazeCapabilityId[] capabilities = null,
            [CliArg("dryRun", "Preview the changes without touching the scene. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiGazeMcpTools.Configure(ConvaiPipelineRequest.Create<ConfigureGazeRequest>(
                    new { eyeContactMode, focusFidelity, clearPlayerAnchorOverride, playerAnchorAimMode,
                        playerAnchorAimOffset, bodyTurnStyle, allowScriptedOverrides, lockBlocksGlances,
                        autoCreatePlayerAnchor, profileAssetPath, capabilities, characterInstanceId,
                        playerAnchorInstanceId, dryRun })));

        [CliCommand("Convai", "DiagnoseGaze", "Explains why a character is or is not looking at the player: which head and eye bones resolved, whether the rig faces the right way, what it treats as the player and which setting decided that, which personality is in use, which optional extras it has, and live gaze state in Play Mode. Read-only.")]
        private static Task<object> DiagnoseGaze(
            [CliArg("characterInstanceId", "The Convai Character to diagnose. 0 uses the only one in the active scene. Default: 0.")] string characterInstanceId = null,
            [CliArg("includeRuntimeState", "Include what the character is looking at right now. Play Mode only. Default: true.")] bool? includeRuntimeState = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiGazeMcpTools.Diagnose(ConvaiPipelineRequest.Create<DiagnoseGazeRequest>(
                    new { characterInstanceId, includeRuntimeState })));

        [CliCommand("Convai", "MarkGazeTarget", "Marks scene objects as worth looking at, so Convai characters glance at them — a painting, a screen, a prop. Previews by default. Adds a component to the objects named; never creates an asset.")]
        private static Task<object> MarkGazeTarget(
            [CliArg("gameObjectInstanceIds", "The GameObjects to mark as worth looking at.", Required = true)] string[] gameObjectInstanceIds,
            [CliArg("priority", "How important this object is. The player counts as 10, so the default 5 means the player still wins during a conversation; above 10 the character looks here instead.")] long? priority = null,
            [CliArg("baseRelevance", "How interesting the object is when the character is close to it, from 0 to 1.")] double? baseRelevance = null,
            [CliArg("maxDistance", "Meters beyond which characters stop noticing the object.")] double? maxDistance = null,
            [CliArg("fullRelevanceDistance", "Meters within which the object is at its most interesting.")] double? fullRelevanceDistance = null,
            [CliArg("aimOffset", "Where on the object the eyes should land, relative to it — the top of a painting, the center of a screen.")] AimOffsetInput aimOffset = null,
            [CliArg("remove", "Unmark these objects instead, so characters stop noticing them. Default: false.")] bool? remove = null,
            [CliArg("dryRun", "Preview the changes without touching the scene. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiGazeMcpTools.MarkTarget(ConvaiPipelineRequest.Create<MarkGazeTargetRequest>(
                    new { priority, baseRelevance, maxDistance, fullRelevanceDistance, aimOffset,
                        gameObjectInstanceIds, remove, dryRun })));

    }
}
