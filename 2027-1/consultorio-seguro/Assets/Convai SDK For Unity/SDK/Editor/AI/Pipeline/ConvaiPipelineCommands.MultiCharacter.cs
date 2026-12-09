using System.Threading.Tasks;
using Convai.Runtime.Conversation;
using Unity.Pipeline.Commands;

namespace Convai.Editor.AI.Pipeline
{
    internal static partial class ConvaiPipelineCommands
    {
        [CliCommand("Convai", "ConfigureConversationTargeting", "Previews or configures which characters join the next Convai room and how the SDK decides which of them the player is talking to. Every field is optional and omitting one leaves it unchanged. Uses Undo, never saves, and never changes credentials.")]
        private static Task<object> ConfigureConversationTargeting(
            [CliArg("managerInstanceId", "The Convai Manager to configure. Omit when the loaded scenes hold only one.")] string managerInstanceId = null,
            [CliArg("targetingMode", "How the character being addressed is chosen. LookAt is the default and picks the character nearest the center of view; Proximity picks the nearest character wherever the player is looking; Manual uses ConvaiManager.TalkTo and recovers to a ready character if the target leaves or fails. Omit to leave unchanged.")] ConversationTargetingMode? targetingMode = null,
            [CliArg("maxDistance", "Range: how far away a character can be and still be addressed, in meters. A guard against addressing somebody in the next room, not the rule that picks between characters, so it is deliberately generous.")] double? maxDistance = null,
            [CliArg("maxAngle", "Look Angle: how far from the center of view a character can be, in degrees. 35 means a 70-degree cone. LookAt only.")] double? maxAngle = null,
            [CliArg("switchMargin", "Switch Margin: how much better a different character must look before the conversation moves, in degrees. Raise it when two characters standing close together trade the conversation on small camera movements. LookAt only.")] double? switchMargin = null,
            [CliArg("proximityMargin", "Proximity Margin: how much nearer a challenger must be, as a fraction of the current target distance. Default 0.15 requires 15% nearer. Range 0 to 0.9. Proximity only.")] double? proximityMargin = null,
            [CliArg("switchDelaySeconds", "Switch Delay: how long a character must stay the best choice before the conversation moves. Stops a sweep of the view addressing everyone it passes.")] double? switchDelaySeconds = null,
            [CliArg("viewCameraInstanceId", "Player Camera: the Camera treated as the player's view. Omit to leave unchanged.")] string viewCameraInstanceId = null,
            [CliArg("clearViewCamera", "Clear Player Camera so the main camera is used again.")] bool? clearViewCamera = null,
            [CliArg("initialCharacterInstanceId", "Initial Character: the character the room opens on regardless of where the player is looking. Omit to leave unchanged.")] string initialCharacterInstanceId = null,
            [CliArg("clearInitialCharacter", "Clear Initial Character so the room opens on whoever the player is looking at.")] bool? clearInitialCharacter = null,
            [CliArg("includedCharacterInstanceIds", "Characters Joining The Room: the exact set of characters to send, so one left out is excluded. Read the current set from Convai.DiagnoseConversation before changing it. Setting this switches the manager to an explicit selection, which means a character added to the scene later stays out until it is included too.")] string[] includedCharacterInstanceIds = null,
            [CliArg("includeAllCharacters", "Send every active character to the next room, which is the shipped default.")] bool? includeAllCharacters = null,
            [CliArg("dryRun", "Preview without mutation. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.ConfigureConversationTargeting(ConvaiPipelineRequest.Create<ConvaiConfigureConversationTargetingRequest>(
                    new { targetingMode, maxDistance, maxAngle, switchMargin, proximityMargin, switchDelaySeconds,
                        clearViewCamera, clearInitialCharacter, includeAllCharacters, managerInstanceId,
                        viewCameraInstanceId, initialCharacterInstanceId, includedCharacterInstanceIds, dryRun })));

        [CliCommand("Convai", "ConfigureGroupConversation", "Previews or adds and configures the Convai Group Conversation component: scene brief, topics, member aliases, anchor, spatial and timing overrides, and head-turns. Every field is optional and omitting one leaves it unchanged. Edit Mode only; uses Undo, never saves, and never changes credentials.")]
        private static Task<object> ConfigureGroupConversation(
            [CliArg("targetInstanceId", "GameObject that holds or will hold the Convai Group Conversation. Omit to use the one already in the loaded scenes, or else the only Convai Manager's GameObject.")] string targetInstanceId = null,
            [CliArg("sceneBrief", "The situation every character knows: where they are, who they are to each other, what just happened. Required before the room connects; at most 4000 characters. Omit to leave unchanged.")] string sceneBrief = null,
            [CliArg("playerDisplayName", "How the characters refer to the player. At most 64 characters. Empty uses the server's default, \"the visitor\".")] string playerDisplayName = null,
            [CliArg("topics", "The exact, ordered topic list, replacing the authored one. At most 20. The server moves to the next topic after a lull.")] ConfigureGroupConversationTopicInput[] topics = null,
            [CliArg("members", "The exact per-character settings list, replacing the authored one. Each character must join the room.")] ConfigureGroupConversationMemberInput[] members = null,
            [CliArg("anchorInstanceId", "Anchor: the GameObject where the group stands. Distance to the group is measured from it.")] string anchorInstanceId = null,
            [CliArg("clearAnchor", "Clear the anchor so the characters' center when the conversation starts is used.")] bool? clearAnchor = null,
            [CliArg("overrides", "Spatial and timing overrides sent at connect. A key not listed is left unchanged; useServerDefault stops overriding one.")] ConfigureGroupConversationOverrideInput[] overrides = null,
            [CliArg("driveGaze", "Turn the characters' heads toward whoever speaks and whoever they address.")] bool? driveGaze = null,
            [CliArg("dryRun", "Preview without mutation. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.ConfigureGroupConversation(ConvaiPipelineRequest.Create<ConvaiConfigureGroupConversationRequest>(
                    new { sceneBrief, playerDisplayName, topics, members, clearAnchor, overrides, driveGaze,
                        targetInstanceId, anchorInstanceId, dryRun })));

        [CliCommand("Convai", "SetupMultiCharacterRoster", "Previews or configures the exact roster of at least two characters for the next room and optionally chooses who speaks first. Validates local identity before applying through Unity Undo.")]
        private static Task<object> SetupMultiCharacterRoster(
            [CliArg("characterInstanceIds", "Exact set of at least two character GameObject instance IDs for the next room.", Required = true)] string[] characterInstanceIds,
            [CliArg("managerInstanceId", "ConvaiManager GameObject instance ID. Zero uses the only manager in the loaded scenes. Default: 0.")] string managerInstanceId = null,
            [CliArg("initialCharacterInstanceId", "Optional roster member that speaks first. Zero leaves the authored value unchanged. Default: 0.")] string initialCharacterInstanceId = null,
            [CliArg("dryRun", "Preview without mutation. Default: true.")] bool? dryRun = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.SetupMultiCharacterRoster(ConvaiPipelineRequest.Create<ConvaiSetupMultiCharacterRosterRequest>(
                    new { characterInstanceIds, managerInstanceId, initialCharacterInstanceId, dryRun })));

        [CliCommand("Convai", "SimulateConversationTargeting", "Explains the geometric proposal and any live recovery fallback produced by configured LookAt or Proximity targeting. Read-only in Edit and Play Mode; never contacts the backend or claims to apply temporal switch gates.")]
        private static Task<object> SimulateConversationTargeting(
            [CliArg("managerInstanceId", "ConvaiManager GameObject instance ID. Zero uses the only manager in the loaded scenes. Default: 0.")] string managerInstanceId = null,
            [CliArg("viewCameraInstanceId", "Camera GameObject instance ID. Zero uses the authored camera, Main Camera, the first enabled Game camera, then owned player. Default: 0.")] string viewCameraInstanceId = null,
            [CliArg("includeInactive", "Include inactive characters in the report; they remain ineligible. Default: true.")] bool? includeInactive = null) =>
            ConvaiPipelineResult.Run(() =>
                ConvaiMcpTools.SimulateConversationTargeting(ConvaiPipelineRequest.Create<ConvaiSimulateConversationTargetingRequest>(
                    new { managerInstanceId, viewCameraInstanceId, includeInactive })));

        [CliCommand("Convai", "SetConversationTarget", "Previews or changes which character the player is addressing in an active multi-character room. Execution requires Play Mode and an explicit dryRun=false; it never changes Play Mode.")]
        private static Task<object> SetConversationTarget(
            [CliArg("characterInstanceId", "Character GameObject instance ID to address.", Required = true)] string characterInstanceId,
            [CliArg("managerInstanceId", "ConvaiManager GameObject instance ID. Zero uses the only manager in the loaded scenes. Default: 0.")] string managerInstanceId = null,
            [CliArg("dryRun", "Preview without contacting the active room. Default: true.")] bool? dryRun = null,
            [CliArg("timeoutSeconds", "Maximum seconds to wait for the authoritative response. Default: 10. Minimum: 0.1. Maximum: 60.")] double? timeoutSeconds = null,
            [CliArg("timeout", "Seconds the client waits for this command. Keep it above timeoutSeconds so Convai reports its own timeout.")] double timeout = 75d) =>
            ConvaiPipelineResult.RunAsync(() =>
                ConvaiMcpTools.SetConversationTarget(ConvaiPipelineRequest.Create<ConvaiSetConversationTargetRequest>(
                    new { characterInstanceId, managerInstanceId, dryRun, timeoutSeconds })));

        [CliCommand("Convai", "UpdateCharacterRoster", "Previews or adds/removes one character in an active multi-character room and returns the authoritative roster and routing epochs. Execution requires Play Mode and dryRun=false; it never changes Play Mode.")]
        private static Task<object> UpdateCharacterRoster(
            [CliArg("characterInstanceId", "Character GameObject instance ID to add or remove.", Required = true)] string characterInstanceId,
            [CliArg("operation", "Add or Remove one character from the active room roster. Default: Add.")] ConvaiCharacterRosterOperation? operation = null,
            [CliArg("roomManagerInstanceId", "ConvaiRoomManager GameObject instance ID. Zero uses the only room manager in the loaded scenes. Default: 0.")] string roomManagerInstanceId = null,
            [CliArg("replacementTargetCharacterInstanceId", "Optional character GameObject instance ID to address after removing the current target. Default: 0.")] string replacementTargetCharacterInstanceId = null,
            [CliArg("dryRun", "Preview without contacting the active room. Default: true.")] bool? dryRun = null,
            [CliArg("timeoutSeconds", "Maximum seconds to wait for the authoritative response. Default: 15. Minimum: 0.1. Maximum: 15.")] double? timeoutSeconds = null) =>
            ConvaiPipelineResult.RunAsync(() =>
                ConvaiMcpTools.UpdateCharacterRoster(ConvaiPipelineRequest.Create<ConvaiUpdateCharacterRosterRequest>(
                    new { characterInstanceId, operation, roomManagerInstanceId,
                        replacementTargetCharacterInstanceId, dryRun, timeoutSeconds })));

        [CliCommand("Convai", "WaitForCharacterReady", "Waits for one character already in the active multi-character room to become Ready. The wait never cancels character startup and never changes Play Mode.")]
        private static Task<object> WaitForCharacterReady(
            [CliArg("characterInstanceId", "Character GameObject instance ID whose current membership must become Ready.", Required = true)] string characterInstanceId,
            [CliArg("roomManagerInstanceId", "ConvaiRoomManager GameObject instance ID. Zero uses the only room manager in the loaded scenes. Default: 0.")] string roomManagerInstanceId = null,
            [CliArg("timeoutSeconds", "Maximum seconds to wait for the authoritative response. Default: 30. Minimum: 0.1. Maximum: 60.")] double? timeoutSeconds = null,
            [CliArg("timeout", "Seconds the client waits for this command. Keep it above timeoutSeconds so Convai reports its own timeout.")] double timeout = 75d) =>
            ConvaiPipelineResult.RunAsync(() =>
                ConvaiMcpTools.WaitForCharacterReady(ConvaiPipelineRequest.Create<ConvaiWaitForCharacterReadyRequest>(
                    new { characterInstanceId, roomManagerInstanceId, timeoutSeconds })));

        [CliCommand("Convai", "WaitForMultiCharacterState", "Waits for authoritative target, roster epoch, route epoch, roster size, readiness, or conversation availability conditions in the active multi-character room. With no conditions, returns a current snapshot. Read-only and never changes Play Mode.")]
        private static Task<object> WaitForMultiCharacterState(
            [CliArg("managerInstanceId", "ConvaiManager GameObject instance ID. Zero uses the only manager in the loaded scenes. Default: 0.")] string managerInstanceId = null,
            [CliArg("expectedActiveCharacterInstanceId", "Optional character GameObject instance ID that must become the authoritative target. Default: 0.")] string expectedActiveCharacterInstanceId = null,
            [CliArg("expectedRosterSize", "Expected roster size. Default: -1. Minimum: -1.")] int? expectedRosterSize = null,
            [CliArg("minimumRosterEpoch", "Minimum roster epoch. Default: -1. Minimum: -1.")] int? minimumRosterEpoch = null,
            [CliArg("minimumRouteEpoch", "Minimum route epoch. Default: -1. Minimum: -1.")] int? minimumRouteEpoch = null,
            [CliArg("requireAllCharactersReady", "Wait until every current roster member is Ready. Default: false.")] bool? requireAllCharactersReady = null,
            [CliArg("requireConversationAvailable", "Wait until the addressed character can accept player input. Default: false.")] bool? requireConversationAvailable = null,
            [CliArg("timeoutSeconds", "Maximum seconds to wait for the authoritative response. Default: 30. Minimum: 0.1. Maximum: 60.")] double? timeoutSeconds = null,
            [CliArg("timeout", "Seconds the client waits for this command. Keep it above timeoutSeconds so Convai reports its own timeout.")] double timeout = 75d) =>
            ConvaiPipelineResult.RunAsync(() =>
                ConvaiMcpTools.WaitForMultiCharacterState(ConvaiPipelineRequest.Create<ConvaiWaitForMultiCharacterStateRequest>(
                    new { managerInstanceId, expectedActiveCharacterInstanceId, expectedRosterSize,
                        minimumRosterEpoch, minimumRouteEpoch, requireAllCharactersReady,
                        requireConversationAvailable, timeoutSeconds })));

    }
}
