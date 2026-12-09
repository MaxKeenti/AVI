using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.Abstractions;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Types;
using Convai.Editor.Diagnostics;
using Convai.Runtime.Components;
using Convai.Runtime.Conversation;
using Convai.Runtime.Core.Composition;
using Convai.Runtime.Logging;
using Convai.Runtime.Room;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Convai.Editor.AI
{
    internal sealed class ConvaiConversationDiagnosis
    {
        public bool Success { get; set; } = true;
        public string FailureCode { get; set; } = string.Empty;
        public string FailureMessage { get; set; } = string.Empty;
        public bool ReadyToRun { get; set; }
        public string Mode { get; set; }
        public List<ConvaiMcpIssue> Issues { get; } = new();
        public object Configuration { get; set; }
        public object Runtime { get; set; }
    }

    internal static class ConvaiConversationHealthAnalyzer
    {
        public static ConvaiConversationDiagnosis Analyze(ConvaiDiagnoseConversationRequest request)
        {
            request ??= new ConvaiDiagnoseConversationRequest();
            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return new ConvaiConversationDiagnosis
                {
                    Success = false,
                    FailureCode = "NO_ACTIVE_SCENE",
                    FailureMessage = "No loaded active scene is available."
                };
            }

            ConvaiCharacter focused = null;
            if (request.CharacterInstanceId != 0 &&
                !ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, request.IncludeInactive, out focused, out string error))
            {
                return new ConvaiConversationDiagnosis
                {
                    Success = false,
                    FailureCode = ConvaiMcpResolvers.CharacterErrorCode,
                    FailureMessage = error
                };
            }

            ConvaiSceneReadiness readiness = ConvaiSceneReadiness.Evaluate(
                ConvaiReadinessScope.Conversation, request.IncludeInactive, focused);
            ConvaiManager[] managers = readiness.Managers;
            ConvaiRoomManager[] rooms = readiness.Rooms;
            ConvaiPlayer[] players = readiness.Players;
            ConvaiCharacter[] allCharacters = readiness.AllCharacters;
            ConvaiCharacter[] characters = readiness.Characters;
            Object explicitPlayer = readiness.ExplicitPlayer;
            Object explicitConversationTarget = readiness.ExplicitConversationTarget;
            bool usesCharacterConnectionSelection = readiness.UsesCharacterConnectionSelection;
            ConvaiCharacter[] includedCharacters = readiness.IncludedCharacters;
            IReadOnlyList<ConvaiCharacter> ownedCharacters = readiness.OwnedCharacters;
            ConvaiCharacter[] connectableCharacters = readiness.ConnectableCharacters;
            bool credentialsConfigured = readiness.CredentialsConfigured;

            var diagnosis = new ConvaiConversationDiagnosis
            {
                Mode = EditorApplication.isPlaying ? "PlayMode" : "EditMode"
            };
            ConvaiRoomManager room = readiness.Room;
            ConvaiManager manager = readiness.Manager;

            if (EditorApplication.isPlaying && room != null && !string.IsNullOrWhiteSpace(room.LastSessionErrorCode))
            {
                Add(diagnosis, "SESSION_ERROR", "Error",
                    "The latest Convai session failed.",
                    $"{room.LastSessionErrorCode}: {room.LastSessionErrorMessage}", room.gameObject,
                    false, "console_get", new { level = "warn" });
            }

            foreach (ConvaiReadinessVerdict verdict in readiness.Verdicts)
                Add(diagnosis, verdict.Finding.Id, verdict.Finding.Severity.ToString(), verdict.Finding.Message,
                    verdict.Evidence, verdict.Affected, verdict.AutoFixable, verdict.SuggestedTool, verdict.SuggestedArguments);

            if (EditorApplication.isPlaying && room != null && room.CurrentState.ToString() == "Disconnected" &&
                string.IsNullOrWhiteSpace(room.LastSessionErrorCode))
            {
                Add(diagnosis, "SESSION_DISCONNECTED", "Warning",
                    "Conversation room is currently disconnected.",
                    $"connectOnStart={room.ConnectOnStart}, attempts={room.ConnectAttemptCount}.",
                    room.gameObject, false, "console_get", new { level = "warn" });
            }

            diagnosis.ReadyToRun = diagnosis.Issues.All(issue => issue.Severity != "Error");
            diagnosis.Configuration = new
            {
                credentialsConfigured,
                activeScene = scene.name,
                managerCount = managers.Length,
                roomCount = rooms.Length,
                playerCount = players.Length,
                characterCount = allCharacters.Length,
                managerInstanceId = manager != null ? Id(manager.gameObject) : 0,
                roomInstanceId = room != null ? Id(room.gameObject) : 0,
                effectiveConnectionType = room?.EffectiveConnectionType.ToString() ?? string.Empty,
                effectiveInputMode = room?.EffectiveTurnTakingOptions.Mode.ToString() ?? string.Empty,
                connectOnStart = room?.ConnectOnStart ?? false,
                serverEndpoint = room?.ServerEndpoint.ToString() ?? string.Empty,
                visionMode = room?.EffectiveVisionContextMode.ToString() ?? string.Empty,
                visionContextEnabled = room?.EffectiveVisionContextEnabled ?? false,
                pushToTalkKey = room?.PushToTalkKey.ToString() ?? string.Empty,
                explicitPlayerInstanceId = SceneObjectId(explicitPlayer),
                usesCharacterConnectionSelection,
                includedCharacterInstanceIds = includedCharacters.Select(character => Id(character.gameObject)).ToArray(),
                explicitConversationTargetInstanceId = SceneObjectId(explicitConversationTarget),
                conversationTargeting = DescribeConversationTargeting(manager),
                ownedCharacterInstanceIds = ownedCharacters.Select(character => Id(character.gameObject)).ToArray(),
                connectableCharacterInstanceIds = connectableCharacters.Select(character => Id(character.gameObject)).ToArray(),
                // Presence only: a player's name and id count as user data.
                player = players.Length == 1
                    ? new
                    {
                        instanceId = Id(players[0].gameObject),
                        hasPlayerName = !string.IsNullOrEmpty(players[0].PlayerName),
                        hasPlayerId = !string.IsNullOrEmpty(players[0].PlayerId)
                    }
                    : null,
                characters = characters.Select(character => new
                {
                    instanceId = Id(character.gameObject),
                    character.CharacterId,
                    character.CharacterName,
                    includedInRoom = manager != null && ownedCharacters.Contains(character) &&
                                     ConvaiRuntimeHost.IsCharacterSelectedForConnection(
                                         character,
                                         usesCharacterConnectionSelection,
                                         includedCharacters),
                    hasAudioOutput = readiness.AudioFor(character).Output,
                    hasAudioSource = readiness.AudioFor(character).Source
                }).ToArray()
            };
            diagnosis.Runtime = new
            {
                managerInitialized = manager?.IsInitialized ?? false,
                managerConnected = manager?.IsConnected ?? false,
                sessionState = room?.CurrentState.ToString() ?? string.Empty,
                roomConnected = room?.IsConnected ?? false,
                roomName = room?.CurrentRoomName ?? string.Empty,
                // Prefixes, enough to find the session in backend logs.
                sessionId = room != null ? LogRedaction.ShortId(room.CurrentSessionId) : string.Empty,
                characterSessionId = room != null ? LogRedaction.ShortId(room.CurrentCharacterSessionId) : string.Empty,
                // What the service reported on connect; the end-user ID itself is user data, so presence only.
                longTermMemoryStatus = DescribeMemoryStatus(room?.CurrentLongTermMemoryStatus ?? LongTermMemoryStatus.NotReported),
                hasEndUserId = room != null && !string.IsNullOrEmpty(room.CurrentEndUserId),
                micMuted = room?.IsMicMuted ?? false,
                requiresUserGestureForAudio = room?.RequiresUserGestureForAudio ?? false,
                connectAttemptCount = room?.ConnectAttemptCount ?? 0,
                reconnectCount = room?.ReconnectCount ?? 0,
                lastSessionErrorCode = room?.LastSessionErrorCode ?? string.Empty,
                lastSessionErrorMessage = room?.LastSessionErrorMessage ?? string.Empty,
                addressedCharacter = manager != null && manager.AddressedCharacter != null
                    ? manager.AddressedCharacter.CharacterName
                    : string.Empty,
                addressedCharacterInstanceId = manager != null && manager.AddressedCharacter != null
                    ? Id(manager.AddressedCharacter.gameObject)
                    : 0,
                conversationAvailability = manager != null
                    ? manager.ConversationAvailability.ToString()
                    : ConvaiConversationAvailability.NoCharacter.ToString(),
                playerCanTalk = manager != null && manager.ConversationAvailability.CanAcceptPlayerInput(),
                characters = characters.Select(character => new
                {
                    instanceId = Id(character.gameObject),
                    sessionState = character.SessionState.ToString(),
                    character.IsCharacterReady,
                    character.IsInConversation,
                    character.IsSpeaking,
                    conversationAvailability = character.ConversationAvailability.ToString()
                }).ToArray(),
                multiCharacter = DescribeMultiCharacterSession(manager, room)
            };
            return diagnosis;
        }

        private static string DescribeMemoryStatus(LongTermMemoryStatus status) => status switch
        {
            LongTermMemoryStatus.Active => "active",
            LongTermMemoryStatus.SkippedNoEndUser => "skipped_no_end_user",
            _ => "not_reported"
        };

        /// <summary>
        ///     Reports the live roster, who is being addressed, and why the last decision went that way.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         The diagnosis said nothing about multi-character rooms at all, which left the two
        ///         questions people actually ask about them unanswerable from here: which characters
        ///         made it into the room, and who is the player talking to.
        ///     </para>
        ///     <para>
        ///         The verdict matters as much as the target. A conversation that is holding correctly
        ///         and one that is stuck look identical from outside — both simply stay where they are —
        ///         and this is the only thing that separates them.
        ///     </para>
        /// </remarks>
        /// <summary>
        ///     The rule that decides who the player is talking to, values and all.
        /// </summary>
        /// <remarks>
        ///     The numbers matter as much as the mode. "The conversation flickers between two
        ///     characters" and "looking at a character does nothing" are both answered by them, and
        ///     without them a reader can only guess whether a scene is on the shipped defaults.
        ///     Reported from configuration rather than runtime, because they are authored values that
        ///     exist before the room does.
        /// </remarks>
        private static object DescribeConversationTargeting(ConvaiManager manager)
        {
            ConversationTargetingOptions targeting = manager?.ConversationTargeting;
            if (targeting == null) return null;

            ConversationTargetingOptions defaults = ConversationTargetingOptions.CreateDefault();
            return new
            {
                mode = targeting.Mode.ToString(),
                within = targeting.MaxDistance,
                lookAngle = targeting.MaxAngle,
                switchMargin = targeting.SwitchMargin,
                proximityMargin = targeting.ProximityMargin,
                switchDelaySeconds = targeting.SwitchDelaySeconds,
                isShippedDefault =
                    targeting.Mode == defaults.Mode &&
                    Mathf.Approximately(targeting.MaxDistance, defaults.MaxDistance) &&
                    Mathf.Approximately(targeting.MaxAngle, defaults.MaxAngle) &&
                    Mathf.Approximately(targeting.SwitchMargin, defaults.SwitchMargin) &&
                    Mathf.Approximately(targeting.ProximityMargin, defaults.ProximityMargin) &&
                    Mathf.Approximately(targeting.SwitchDelaySeconds, defaults.SwitchDelaySeconds),
                appliesOnlyToLookAt = new[] { "lookAngle", "switchMargin" },
                appliesOnlyToProximity = new[] { "proximityMargin" }
            };
        }

        private static object DescribeMultiCharacterSession(ConvaiManager manager, ConvaiRoomManager room)
        {
            MultiCharacterRoomSession session = room?.CurrentMultiCharacterSession;
            if (session == null)
                return new { isMultiCharacterRoom = false };

            ConvaiCharacter target = manager != null ? manager.ConversationTarget : null;
            return new
            {
                isMultiCharacterRoom = true,
                RoomSessionId = LogRedaction.ShortId(session.RoomSessionId),
                session.IsReady,
                session.RouteEpoch,
                session.RosterEpoch,
                session.PartialDispatch,
                activeMembershipId = session.ActiveMembershipId,
                conversationTarget = target != null ? target.CharacterName : string.Empty,
                conversationTargetInstanceId = target != null ? Id(target.gameObject) : 0,
                targetingMode = manager?.ConversationTargeting?.Mode.ToString() ?? string.Empty,
                targetingVerdict = manager != null ? manager.ConversationTargetingStatus.ToString() : string.Empty,
                roster = session.Characters.Select(membership => new
                {
                    membership.MembershipId,
                    membership.CharacterId,
                    status = membership.Status.ToString(),
                    membership.FailureCode,
                    membership.IsInitial,
                    isActiveTarget = string.Equals(
                        membership.MembershipId,
                        session.ActiveMembershipId,
                        StringComparison.Ordinal),
                    participantBound = !string.IsNullOrEmpty(membership.ParticipantId),
                    name = membership.Character?.CharacterName ?? string.Empty
                }).ToArray()
            };
        }

        private static void Add(ConvaiConversationDiagnosis diagnosis, string code,
            string severity, string message, string evidence, GameObject affected,
            bool autoFixable, string suggestedTool, object suggestedArguments) =>
            diagnosis.Issues.Add(ConvaiMcpResponses.Issue(
                code, severity, message, evidence, Id(affected), autoFixable, suggestedTool, suggestedArguments));

        private static long Id(Object value) => ConvaiConversationAuthoringService.EntityIdOf(value);

        private static long SceneObjectId(Object value) =>
            Id(value is Component component ? component.gameObject : value);

    }
}
