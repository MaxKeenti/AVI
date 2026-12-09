using System.Threading.Tasks;
using Convai.Domain.Types;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Context;
using Unity.Pipeline.Commands;

namespace Convai.Editor.AI.Pipeline
{
    internal static partial class ConvaiPipelineCommands
    {
        [CliCommand("Convai", "ConfigureRoom", "Previews or configures a Convai room on an explicit GameObject. Omitted inline settings keep their current values, and microphone processing, push-to-talk policy and interruption options are never changed. Uses Undo, never saves, and never changes credentials.")]
        private static Task<object> ConfigureRoom(
            [CliArg("targetInstanceId", "Target room GameObject instance ID.", Required = true)] string targetInstanceId,
            [CliArg("inputMode", "Inline input mode. Changes only the mode, never the microphone or interruption options. Omit to keep the current value; a new room uses HandsFree.")] ConversationInputMode? inputMode = null,
            [CliArg("connectOnStart", "Connect automatically on Start. Omit to keep the current value; a new room connects.")] bool? connectOnStart = null,
            [CliArg("serverEndpoint", "Core-service endpoint. Omit to keep the current value; a new room uses Connect.")] ConvaiServerEndpoint? serverEndpoint = null,
            [CliArg("visionMode", "Vision mode: On connects with video and sends camera frames, Off connects audio only. Omit to keep the current value; a new room uses Off.")] ConvaiVisionContextMode? visionMode = null,
            [CliArg("pushToTalkKey", "Unity KeyCode name. Omit to keep the current key; a new room uses T.")] string pushToTalkKey = null,
            [CliArg("dryRun", "Preview without mutation. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.ConfigureRoom(ConvaiPipelineRequest.Create<ConvaiConfigureRoomRequest>(
                    new { inputMode, connectOnStart, serverEndpoint, visionMode, pushToTalkKey, targetInstanceId,
                        dryRun })));

        [CliCommand("Convai", "ConfigurePlayer", "Previews or adds and configures ConvaiPlayer on an explicit GameObject, then binds one unambiguous manager. Never modifies Main Camera.")]
        private static Task<object> ConfigurePlayer(
            [CliArg("targetInstanceId", "Target player GameObject instance ID.", Required = true)] string targetInstanceId,
            [CliArg("managerInstanceId", "Optional manager GameObject instance ID. Default: 0.")] string managerInstanceId = null,
            [CliArg("playerName", "Player display name. Default: Player.")] string playerName = null,
            [CliArg("playerId", "Optional local player ID.")] string playerId = null,
            [CliArg("dryRun", "Preview without mutation. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.ConfigurePlayer(ConvaiPipelineRequest.Create<ConvaiConfigurePlayerRequest>(
                    new { targetInstanceId, managerInstanceId, playerName, playerId, dryRun })));

        [CliCommand("Convai", "ConfigureCharacter", "Previews or adds and configures ConvaiCharacter with recommended audio output on an explicit GameObject. Missing Character ID remains an explicit readiness blocker.")]
        private static Task<object> ConfigureCharacter(
            [CliArg("targetInstanceId", "Target character GameObject instance ID.", Required = true)] string targetInstanceId,
            [CliArg("managerInstanceId", "Optional manager GameObject instance ID. Default: 0.")] string managerInstanceId = null,
            [CliArg("characterId", "Convai dashboard Character ID.")] string characterId = null,
            [CliArg("characterName", "Character display name.")] string characterName = null,
            [CliArg("addAudioOutput", "Ensure AudioSource and ConvaiAudioOutput. Default: true.")] bool? addAudioOutput = null,
            [CliArg("dryRun", "Preview without mutation. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.ConfigureCharacter(ConvaiPipelineRequest.Create<ConvaiConfigureCharacterRequest>(
                    new { targetInstanceId, managerInstanceId, characterId, characterName, addAudioOutput, dryRun })));

        [CliCommand("Convai", "SetupConversationScene", "Previews or performs end-to-end Audio conversation setup in the active scene using safe placeholders and recommended defaults. Never saves, enters Play Mode, or sets credentials.")]
        private static Task<object> SetupConversationScene(
            [CliArg("managerInstanceId", "Optional manager target instance ID. Default: 0.")] string managerInstanceId = null,
            [CliArg("playerInstanceId", "Optional player target instance ID. Default: 0.")] string playerInstanceId = null,
            [CliArg("characterInstanceId", "Optional character target instance ID. Default: 0.")] string characterInstanceId = null,
            [CliArg("characterId", "Convai dashboard Character ID.")] string characterId = null,
            [CliArg("characterName", "Character display name. Default: Convai Character.")] string characterName = null,
            [CliArg("playerName", "Player display name. Default: Player.")] string playerName = null,
            [CliArg("playerId", "Optional local player ID.")] string playerId = null,
            [CliArg("inputMode", "Conversation input mode. Default: HandsFree.")] ConversationInputMode? inputMode = null,
            [CliArg("connectOnStart", "Connect automatically on Start. Default: true.")] bool? connectOnStart = null,
            [CliArg("createPlaceholders", "Create missing standalone placeholders. Default: true.")] bool? createPlaceholders = null,
            [CliArg("dryRun", "Preview without mutation. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.SetupConversationScene(ConvaiPipelineRequest.Create<ConvaiSetupConversationSceneRequest>(
                    new { managerInstanceId, playerInstanceId, characterInstanceId, characterId, characterName,
                        playerName, playerId, inputMode, connectOnStart, createPlaceholders, dryRun })));
    }
}
