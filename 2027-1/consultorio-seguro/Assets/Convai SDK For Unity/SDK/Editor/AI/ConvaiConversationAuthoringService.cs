using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.Abstractions;
using Convai.Domain.Types;
using Convai.Editor.Diagnostics;
using Convai.Runtime;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Context;
using Convai.Runtime.Vision.Sources;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Convai.Editor.AI
{
    internal sealed class ConvaiAuthoringResult
    {
        public bool Success { get; set; } = true;
        public string FailureCode { get; set; } = string.Empty;
        public string FailureMessage { get; set; } = string.Empty;
        public bool Complete { get; set; }
        public bool DryRun { get; set; }
        public long ManagerInstanceId { get; set; }
        public long RoomInstanceId { get; set; }
        public long PlayerInstanceId { get; set; }
        public long CharacterInstanceId { get; set; }
        public List<string> Changes { get; } = new();
        public List<string> BlockedSteps { get; } = new();
        public List<string> RequiredInputs { get; } = new();
        public List<string> Warnings { get; } = new();

        public static ConvaiAuthoringResult Failure(string code, string message, bool dryRun) => new()
        {
            Success = false,
            FailureCode = code,
            FailureMessage = message,
            DryRun = dryRun
        };
    }

    internal static class ConvaiConversationAuthoringService
    {
        private const string PlayerName = "Convai Player";
        private const string CharacterName = "Convai Character";

        public static ConvaiAuthoringResult ConfigureRoom(ConvaiConfigureRoomRequest request)
        {
            request ??= new ConvaiConfigureRoomRequest();
            if (!CanMutate(out ConvaiAuthoringResult playModeFailure, request.DryRun)) return playModeFailure;
            if (!TryResolveGameObject(request.TargetInstanceId, out GameObject target, out string error))
                return ConvaiAuthoringResult.Failure("TARGET_NOT_FOUND", error, request.DryRun);
            if (!string.IsNullOrWhiteSpace(request.PushToTalkKey) &&
                !Enum.TryParse<KeyCode>(request.PushToTalkKey, true, out _))
                return ConvaiAuthoringResult.Failure(
                    "INVALID_PUSH_TO_TALK_KEY",
                    $"'{request.PushToTalkKey}' is not a Unity KeyCode.",
                    request.DryRun);
            if (RequiresDynamicVision(request, target.GetComponent<ConvaiRoomManager>()) &&
                !ConvaiSceneReadiness.HasCompleteVisionPipeline(target))
            {
                return ConvaiAuthoringResult.Failure(
                    "VISION_COMPONENTS_REQUIRED",
                    "Vision On requires an IVisionPublisher and IVisionFrameSource below the room. Configure vision first or use Off.",
                    request.DryRun);
            }

            var result = new ConvaiAuthoringResult { DryRun = request.DryRun };
            PreviewRoom(target, request, result.Changes);
            if (!request.DryRun && result.Changes.Count > 0)
            {
                if (!ApplyUndoGroup("Configure Convai Room", () =>
                    {
                        ApplyRoom(target, request);
                        MarkSceneDirty(target.scene);
                    }, out error))
                    return ConvaiAuthoringResult.Failure("MUTATION_FAILED", error, false);
            }

            ConvaiManager manager = target.GetComponent<ConvaiManager>();
            ConvaiRoomManager room = target.GetComponent<ConvaiRoomManager>();
            result.ManagerInstanceId = EntityIdOf(target);
            result.RoomInstanceId = EntityIdOf(target);
            result.Complete = request.DryRun || manager != null && room != null;
            return result;
        }

        public static ConvaiAuthoringResult ConfigurePlayer(ConvaiConfigurePlayerRequest request)
        {
            request ??= new ConvaiConfigurePlayerRequest();
            if (!CanMutate(out ConvaiAuthoringResult playModeFailure, request.DryRun)) return playModeFailure;
            if (!TryResolveGameObject(request.TargetInstanceId, out GameObject target, out string error))
                return ConvaiAuthoringResult.Failure("TARGET_NOT_FOUND", error, request.DryRun);
            if (!TryResolveManager(target.scene, request.ManagerInstanceId, out ConvaiManager manager,
                    out string managerWarning, out error))
                return ConvaiAuthoringResult.Failure("INVALID_MANAGER_TARGET", error, request.DryRun);

            var result = new ConvaiAuthoringResult { DryRun = request.DryRun };
            PreviewPlayer(target, request, manager, result.Changes);
            if (!string.IsNullOrEmpty(managerWarning)) result.Warnings.Add(managerWarning);
            if (!request.DryRun && result.Changes.Count > 0)
            {
                if (!ApplyUndoGroup("Configure Convai Player", () =>
                    {
                        ConvaiPlayer player = ApplyPlayer(target, request.PlayerName, request.PlayerId);
                        if (manager != null) BindPlayer(manager, player);
                        MarkSceneDirty(target.scene);
                    }, out error))
                    return ConvaiAuthoringResult.Failure("MUTATION_FAILED", error, false);
            }

            ConvaiPlayer configured = target.GetComponent<ConvaiPlayer>();
            result.PlayerInstanceId = EntityIdOf(target);
            result.ManagerInstanceId = manager != null ? EntityIdOf(manager.gameObject) : 0;
            result.Complete = manager != null && (request.DryRun || configured != null);
            if (manager == null) result.BlockedSteps.Add("Bind player to an explicit ConvaiManager.");
            return result;
        }

        public static ConvaiAuthoringResult ConfigureCharacter(ConvaiConfigureCharacterRequest request)
        {
            request ??= new ConvaiConfigureCharacterRequest();
            if (!CanMutate(out ConvaiAuthoringResult playModeFailure, request.DryRun)) return playModeFailure;
            if (!TryResolveGameObject(request.TargetInstanceId, out GameObject target, out string error))
                return ConvaiAuthoringResult.Failure("TARGET_NOT_FOUND", error, request.DryRun);
            if (!ValidateCharacterId(request.CharacterId, out error))
                return ConvaiAuthoringResult.Failure("INVALID_CHARACTER_ID", error, request.DryRun);
            if (!TryResolveManager(target.scene, request.ManagerInstanceId, out ConvaiManager manager,
                    out string managerWarning, out error))
                return ConvaiAuthoringResult.Failure("INVALID_MANAGER_TARGET", error, request.DryRun);

            var result = new ConvaiAuthoringResult { DryRun = request.DryRun };
            PreviewCharacter(target, request, manager, result.Changes);
            if (!string.IsNullOrEmpty(managerWarning)) result.Warnings.Add(managerWarning);
            if (!request.DryRun && result.Changes.Count > 0)
            {
                if (!ApplyUndoGroup("Configure Convai Character", () =>
                    {
                        ConvaiCharacter character = ApplyCharacter(target, request);
                        if (manager != null) BindCharacter(manager, character);
                        MarkSceneDirty(target.scene);
                    }, out error))
                    return ConvaiAuthoringResult.Failure("MUTATION_FAILED", error, false);
            }

            ConvaiCharacter configured = target.GetComponent<ConvaiCharacter>();
            string effectiveCharacterId = request.CharacterId?.Trim();
            result.CharacterInstanceId = EntityIdOf(target);
            result.ManagerInstanceId = manager != null ? EntityIdOf(manager.gameObject) : 0;
            if (string.IsNullOrWhiteSpace(effectiveCharacterId))
                result.RequiredInputs.Add("characterId");
            if (manager == null) result.BlockedSteps.Add("Bind character to an explicit ConvaiManager.");
            result.Complete = manager != null && !string.IsNullOrWhiteSpace(effectiveCharacterId) &&
                              (request.DryRun || configured != null &&
                                  (!request.AddAudioOutput || target.GetComponent<ConvaiAudioOutput>() != null));
            return result;
        }

        public static ConvaiAuthoringResult SetupConversationScene(ConvaiSetupConversationSceneRequest request)
        {
            request ??= new ConvaiSetupConversationSceneRequest();
            if (!CanMutate(out ConvaiAuthoringResult playModeFailure, request.DryRun)) return playModeFailure;
            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded)
                return ConvaiAuthoringResult.Failure("NO_ACTIVE_SCENE", "No loaded active scene is available.", request.DryRun);
            if (!ValidateCharacterId(request.CharacterId, out string error))
                return ConvaiAuthoringResult.Failure("INVALID_CHARACTER_ID", error, request.DryRun);

            var result = new ConvaiAuthoringResult { DryRun = request.DryRun };
            GameObject managerTarget = ResolveSetupTarget<ConvaiManager>(
                scene, request.ManagerInstanceId, ConvaiSceneSetupApi.ManagerObjectName, request.CreatePlaceholders, result, "manager", out error);
            if (error != null) return ConvaiAuthoringResult.Failure("INVALID_MANAGER_TARGET", error, request.DryRun);
            GameObject playerTarget = ResolveSetupTarget<ConvaiPlayer>(
                scene, request.PlayerInstanceId, PlayerName, request.CreatePlaceholders, result, "player", out error);
            if (error != null) return ConvaiAuthoringResult.Failure("INVALID_PLAYER_TARGET", error, request.DryRun);
            GameObject characterTarget = ResolveSetupTarget<ConvaiCharacter>(
                scene, request.CharacterInstanceId, CharacterName, request.CreatePlaceholders, result, "character", out error);
            if (error != null) return ConvaiAuthoringResult.Failure("INVALID_CHARACTER_TARGET", error, request.DryRun);

            bool createManager = managerTarget == null && CanCreate(result, "manager");
            bool createPlayer = playerTarget == null && CanCreate(result, "player");
            bool createCharacter = characterTarget == null && CanCreate(result, "character");
            if (createManager)
                result.Changes.Add($"Create {ConvaiSceneSetupApi.ManagerObjectName} with ConvaiManager and ConvaiRoomManager.");
            if (createPlayer) result.Changes.Add($"Create standalone {PlayerName} with ConvaiPlayer.");
            if (createCharacter)
                result.Changes.Add($"Create visible Capsule {CharacterName} with ConvaiCharacter, AudioSource, and ConvaiAudioOutput.");

            var roomRequest = new ConvaiConfigureRoomRequest
            {
                InputMode = request.InputMode,
                ConnectOnStart = request.ConnectOnStart,
                ServerEndpoint = ConvaiServerEndpoint.Connect,
                VisionMode = ConvaiVisionContextMode.Off,
                PushToTalkKey = "T",
                DryRun = request.DryRun
            };
            var characterRequest = new ConvaiConfigureCharacterRequest
            {
                CharacterId = request.CharacterId,
                CharacterName = request.CharacterName,
                AddAudioOutput = true,
                DryRun = request.DryRun
            };

            if (managerTarget != null) PreviewRoom(managerTarget, roomRequest, result.Changes);
            if (playerTarget != null) PreviewPlayer(playerTarget,
                new ConvaiConfigurePlayerRequest { PlayerName = request.PlayerName, PlayerId = request.PlayerId },
                managerTarget?.GetComponent<ConvaiManager>(), result.Changes);
            if (characterTarget != null) PreviewCharacter(characterTarget, characterRequest,
                managerTarget?.GetComponent<ConvaiManager>(), result.Changes);

            if (!request.DryRun && result.Changes.Count > 0)
            {
                if (!ApplyUndoGroup("Setup Convai Conversation Scene", () =>
                    {
                        if (createManager) managerTarget = ConvaiSceneSetupApi.CreateManagerObject(scene);

                        if (createPlayer)
                        {
                            playerTarget = new GameObject(PlayerName);
                            SceneManager.MoveGameObjectToScene(playerTarget, scene);
                            Undo.RegisterCreatedObjectUndo(playerTarget, "Create Convai Player");
                        }

                        if (createCharacter)
                        {
                            characterTarget = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                            characterTarget.name = CharacterName;
                            characterTarget.transform.position = new Vector3(0f, 1f, 0f);
                            SceneManager.MoveGameObjectToScene(characterTarget, scene);
                            Undo.RegisterCreatedObjectUndo(characterTarget, "Create Convai Character");
                        }

                        ConvaiManager manager = null;
                        if (managerTarget != null)
                        {
                            ApplyRoom(managerTarget, roomRequest);
                            manager = managerTarget.GetComponent<ConvaiManager>();
                        }

                        ConvaiPlayer player = playerTarget != null
                            ? ApplyPlayer(playerTarget, request.PlayerName, request.PlayerId)
                            : null;
                        ConvaiCharacter character = characterTarget != null
                            ? ApplyCharacter(characterTarget, characterRequest)
                            : null;
                        if (manager != null && player != null) BindPlayer(manager, player);
                        if (manager != null && character != null) BindCharacter(manager, character);
                        MarkSceneDirty(scene);
                    }, out error))
                    return ConvaiAuthoringResult.Failure("MUTATION_FAILED", error, false);
            }

            result.ManagerInstanceId = managerTarget != null ? EntityIdOf(managerTarget) : 0;
            result.RoomInstanceId = result.ManagerInstanceId;
            result.PlayerInstanceId = playerTarget != null ? EntityIdOf(playerTarget) : 0;
            result.CharacterInstanceId = characterTarget != null ? EntityIdOf(characterTarget) : 0;

            if (string.IsNullOrWhiteSpace(request.CharacterId)) result.RequiredInputs.Add("characterId");
            ConvaiSettings settings = ConvaiSettings.Instance;
            bool credentialsConfigured = ConvaiSceneReadiness.AreCredentialsConfigured(settings);
            if (!credentialsConfigured)
                result.Warnings.Add("Convai credentials are not configured. Configure an API key, or Auth Token mode with a valid endpoint, manually in Edit > Project Settings > Convai SDK before Play Mode verification.");

            result.Complete = result.BlockedSteps.Count == 0 && result.RequiredInputs.Count == 0 &&
                              credentialsConfigured &&
                              (request.DryRun
                                  ? managerTarget != null || createManager
                                  : result.ManagerInstanceId != 0) &&
                              (request.DryRun ? playerTarget != null || createPlayer : result.PlayerInstanceId != 0) &&
                              (request.DryRun
                                  ? characterTarget != null || createCharacter
                                  : result.CharacterInstanceId != 0);
            return result;
        }

        public static T[] GetSceneComponents<T>(Scene scene, bool includeInactive = true) where T : Component =>
            ConvaiSceneReadiness.SceneComponents<T>(scene, includeInactive);

        public static bool IsValidCharacterId(string characterId) => ConvaiSceneReadiness.IsValidCharacterId(characterId);

        public static long EntityIdOf(Object value) => ConvaiMcpEntityRef.ToToolId(value);

        private static bool CanMutate(out ConvaiAuthoringResult failure, bool dryRun)
        {
            failure = null;
            if (!EditorApplication.isPlayingOrWillChangePlaymode) return true;
            failure = ConvaiAuthoringResult.Failure(
                "PLAY_MODE_ACTIVE",
                ConvaiMcpAuthoringRun.PlayModeRefusal,
                dryRun);
            return false;
        }

        private static bool TryResolveGameObject(long instanceId, out GameObject gameObject, out string error)
        {
            gameObject = null;
            error = null;
            if (instanceId == 0)
            {
                error = "A non-zero target instance ID is required.";
                return false;
            }

            ConvaiMcpEntityRef.TryResolve(instanceId, out gameObject);
            Scene activeScene = SceneManager.GetActiveScene();
            if (gameObject != null && gameObject.scene.IsValid() && gameObject.scene.isLoaded &&
                gameObject.scene == activeScene)
                return true;
            if (gameObject != null && gameObject.scene.IsValid() && gameObject.scene.isLoaded)
            {
                error = $"Instance ID {instanceId} belongs to scene '{gameObject.scene.name}', not active scene '{activeScene.name}'.";
                gameObject = null;
                return false;
            }
            error = $"No loaded-scene GameObject found for instance ID {instanceId}.";
            gameObject = null;
            return false;
        }

        private static bool TryResolveManager(Scene scene, long instanceId, out ConvaiManager manager,
            out string warning, out string error)
        {
            manager = null;
            warning = null;
            error = null;
            if (instanceId != 0)
            {
                if (!TryResolveGameObject(instanceId, out GameObject target, out error)) return false;
                if (target.scene != scene)
                {
                    error = "Manager target must be in the same scene as the configured object.";
                    return false;
                }

                manager = target.GetComponent<ConvaiManager>();
                if (manager == null) error = "Manager target does not contain ConvaiManager.";
                return manager != null;
            }

            ConvaiManager[] managers = GetSceneComponents<ConvaiManager>(scene);
            if (managers.Length == 1)
            {
                manager = managers[0];
                return true;
            }

            warning = managers.Length == 0
                ? "No ConvaiManager exists in the target scene; ownership was not bound."
                : "Multiple ConvaiManager components exist; provide managerInstanceId to bind ownership.";
            return true;
        }

        private static bool ValidateCharacterId(string characterId, out string error)
        {
            error = null;
            if (IsValidCharacterId(characterId)) return true;
            error = "Character ID must use UUID format xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx.";
            return false;
        }

        // Checks the configuration the request leaves behind: omitted inline values keep the room's own,
        // and a room that does not exist yet starts from the ConvaiRoomManager defaults.
        private static bool RequiresDynamicVision(ConvaiConfigureRoomRequest request, ConvaiRoomManager room)
        {
            ConvaiVisionContextMode visionMode = request.VisionMode ?? (room != null
                ? (ConvaiVisionContextMode)Required(new SerializedObject(room), "_visionContextMode").intValue
                : ConvaiVisionContextMode.Off);
            return visionMode == ConvaiVisionContextMode.On;
        }

        private static void PreviewRoom(GameObject target, ConvaiConfigureRoomRequest request, List<string> changes)
        {
            if (target.GetComponent<ConvaiManager>() == null) changes.Add("Add ConvaiManager.");
            ConvaiRoomManager room = target.GetComponent<ConvaiRoomManager>();
            if (room == null)
            {
                changes.Add("Add ConvaiRoomManager.");
                changes.Add($"Configure inline room: vision {request.VisionMode ?? ConvaiVisionContextMode.Off}, " +
                            $"{request.InputMode ?? ConversationInputMode.HandsFree}, " +
                            $"connectOnStart={request.ConnectOnStart ?? true}.");
                return;
            }

            // Written to a copy that is never applied, so the preview lists exactly what ApplyRoom will change.
            var updates = new List<string>();
            WriteRequestedInlineSettings(new SerializedObject(room), request, updates);
            if (updates.Count > 0) changes.Add($"Set inline room {string.Join(", ", updates)}.");
        }

        private static void PreviewPlayer(GameObject target, ConvaiConfigurePlayerRequest request,
            ConvaiManager manager, List<string> changes)
        {
            ConvaiPlayer player = target.GetComponent<ConvaiPlayer>();
            string playerName = NormalizePlayerName(request.PlayerName);
            string playerId = NormalizePlayerId(request.PlayerId);
            if (player == null) changes.Add("Add ConvaiPlayer.");
            if (player == null || player.PlayerName != playerName || (playerId != null && player.PlayerId != playerId))
                changes.Add($"Configure player identity '{playerName}'.");
            if (manager != null && !ManagerReferencesPlayer(manager, player))
                changes.Add($"Bind player to ConvaiManager '{manager.gameObject.name}'.");
        }

        private static void PreviewCharacter(GameObject target, ConvaiConfigureCharacterRequest request,
            ConvaiManager manager, List<string> changes)
        {
            ConvaiCharacter character = target.GetComponent<ConvaiCharacter>();
            if (character == null) changes.Add("Add ConvaiCharacter.");
            string name = NormalizeCharacterName(request.CharacterName, target.name);
            string id = request.CharacterId?.Trim() ?? string.Empty;
            if (character == null || character.CharacterId != id || character.CharacterName != name)
                changes.Add($"Configure inline character identity '{name}'.");

            if (request.AddAudioOutput && target.GetComponent<AudioSource>() == null) changes.Add("Add AudioSource.");
            if (request.AddAudioOutput && target.GetComponent<ConvaiAudioOutput>() == null)
                changes.Add("Add ConvaiAudioOutput.");
            if (manager != null && !ManagerReferencesCharacter(manager, character))
                changes.Add($"Bind character to ConvaiManager '{manager.gameObject.name}' as active target.");
        }

        private static void ApplyRoom(GameObject target, ConvaiConfigureRoomRequest request)
        {
            ConvaiRoomManager room = ConvaiSceneSetupApi.AddManagerComponents(target, out _, out _);
            Undo.RecordObject(room, "Configure Convai Room");
            var serialized = new SerializedObject(room);
            WriteRequestedInlineSettings(serialized, request, new List<string>());
            serialized.ApplyModifiedProperties();
            EditorUtility.SetDirty(room);
        }

        // Writes only the inline settings the request names and lists the ones that changed. Microphone
        // processing, push-to-talk policy and interruption options are not request settings, so the
        // values the developer chose for them stay as they are; a room the tool adds keeps the
        // ConvaiRoomManager defaults.
        private static void WriteRequestedInlineSettings(SerializedObject serialized,
            ConvaiConfigureRoomRequest request, List<string> updates)
        {
            if (request.InputMode is { } inputMode)
                WriteEnum(serialized, "_turnTakingOptions.<Mode>k__BackingField", (int)inputMode,
                    $"inputMode={inputMode}", updates);
            if (request.ConnectOnStart is { } connectOnStart)
            {
                SerializedProperty property = Required(serialized, "<ConnectOnStart>k__BackingField");
                if (property.boolValue != connectOnStart)
                {
                    property.boolValue = connectOnStart;
                    updates.Add($"connectOnStart={connectOnStart}");
                }
            }

            if (request.ServerEndpoint is { } serverEndpoint)
                WriteEnum(serialized, "<ServerEndpoint>k__BackingField", (int)serverEndpoint,
                    $"serverEndpoint={serverEndpoint}", updates);
            if (request.VisionMode is { } visionMode)
                WriteEnum(serialized, "_visionContextMode", (int)visionMode, $"visionMode={visionMode}", updates);
            if (!string.IsNullOrWhiteSpace(request.PushToTalkKey))
            {
                var key = (KeyCode)Enum.Parse(typeof(KeyCode), request.PushToTalkKey, true);
                WriteEnum(serialized, "_pushToTalkKey", (int)key, $"pushToTalkKey={key}", updates);
            }
        }

        private static void WriteEnum(SerializedObject serialized, string path, int value, string update,
            List<string> updates)
        {
            SerializedProperty property = Required(serialized, path);
            if (property.intValue == value) return;
            property.intValue = value;
            updates.Add(update);
        }

        private static ConvaiPlayer ApplyPlayer(GameObject target, string requestedName, string requestedId)
        {
            ConvaiPlayer existing = target.GetComponent<ConvaiPlayer>();
            ConvaiPlayer player = existing ?? Undo.AddComponent<ConvaiPlayer>(target);
            string playerName = NormalizePlayerName(requestedName);
            string playerId = NormalizePlayerId(requestedId);
            // A new player is configured even under the default name, so its ID is fixed now and a later
            // rename keeps it.
            if (existing == null || player.PlayerName != playerName || (playerId != null && player.PlayerId != playerId))
            {
                Undo.RecordObject(player, "Configure Convai Player");
                player.Configure(playerName, playerId);
                EditorUtility.SetDirty(player);
            }

            return player;
        }

        private static ConvaiCharacter ApplyCharacter(GameObject target, ConvaiConfigureCharacterRequest request)
        {
            ConvaiCharacter character = target.GetComponent<ConvaiCharacter>() ?? Undo.AddComponent<ConvaiCharacter>(target);
            Undo.RecordObject(character, "Configure Convai Character");
            var serialized = new SerializedObject(character);
            SetString(serialized, "_characterId", request.CharacterId?.Trim() ?? string.Empty);
            SetString(serialized, "_characterName", NormalizeCharacterName(request.CharacterName, target.name));
            serialized.ApplyModifiedProperties();
            EditorUtility.SetDirty(character);
            if (request.AddAudioOutput)
            {
                if (target.GetComponent<AudioSource>() == null) Undo.AddComponent<AudioSource>(target);
                if (target.GetComponent<ConvaiAudioOutput>() == null) Undo.AddComponent<ConvaiAudioOutput>(target);
            }

            return character;
        }

        private static void BindPlayer(ConvaiManager manager, ConvaiPlayer player)
        {
            if (manager == null || player == null || ManagerReferencesPlayer(manager, player)) return;
            Undo.RecordObject(manager, "Bind Convai Player");
            var serialized = new SerializedObject(manager);
            SetObject(serialized, "_explicitPlayer", player);
            serialized.ApplyModifiedProperties();
            EditorUtility.SetDirty(manager);
        }

        private static void BindCharacter(ConvaiManager manager, ConvaiCharacter character)
        {
            if (manager == null || character == null) return;
            Undo.RecordObject(manager, "Bind Convai Character");
            var serialized = new SerializedObject(manager);
            // Scene discovery already owns the character; an explicit room selection must also include it.
            SerializedProperty included = Required(serialized, "_includedCharacters");
            if (Required(serialized, "_useCharacterConnectionSelection").boolValue &&
                !ContainsReference(included, character))
            {
                int index = included.arraySize;
                included.InsertArrayElementAtIndex(index);
                included.GetArrayElementAtIndex(index).objectReferenceValue = character;
            }

            SetObject(serialized, "_explicitConversationTarget", character);
            serialized.ApplyModifiedProperties();
            EditorUtility.SetDirty(manager);
        }

        private static bool ManagerReferencesPlayer(ConvaiManager manager, ConvaiPlayer player)
        {
            if (manager == null || player == null) return false;
            var serialized = new SerializedObject(manager);
            return Required(serialized, "_explicitPlayer").objectReferenceValue == player;
        }

        private static bool ManagerReferencesCharacter(ConvaiManager manager, ConvaiCharacter character)
        {
            if (manager == null || character == null) return false;
            var serialized = new SerializedObject(manager);
            if (Required(serialized, "_explicitConversationTarget").objectReferenceValue != character) return false;
            return !Required(serialized, "_useCharacterConnectionSelection").boolValue ||
                   ContainsReference(Required(serialized, "_includedCharacters"), character);
        }

        private static bool ContainsReference(SerializedProperty array, Object value)
        {
            for (int i = 0; i < array.arraySize; i++)
                if (array.GetArrayElementAtIndex(i).objectReferenceValue == value)
                    return true;
            return false;
        }

        private static GameObject ResolveSetupTarget<T>(Scene scene, long explicitId, string placeholderName,
            bool createPlaceholders, ConvaiAuthoringResult result, string label, out string error) where T : Component
        {
            error = null;
            if (explicitId != 0)
            {
                if (!TryResolveGameObject(explicitId, out GameObject target, out error)) return null;
                if (target.scene != scene)
                {
                    error = $"Explicit {label} target must belong to the active scene.";
                    return null;
                }

                return target;
            }

            T[] existing = GetSceneComponents<T>(scene);
            if (existing.Length == 1) return existing[0].gameObject;
            if (existing.Length > 1)
            {
                result.BlockedSteps.Add($"Select one of {existing.Length} existing {label} targets by instance ID.");
                result.RequiredInputs.Add(label + "InstanceId");
                return null;
            }

            if (createPlaceholders) return null;
            result.BlockedSteps.Add($"No {label} exists and placeholder creation is disabled.");
            result.RequiredInputs.Add(label + "InstanceId");
            return null;
        }

        private static bool CanCreate(ConvaiAuthoringResult result, string label) =>
            !result.RequiredInputs.Contains(label + "InstanceId");

        private static bool ApplyUndoGroup(string name, Action action, out string error)
        {
            error = null;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(name);
            try
            {
                action();
                Undo.CollapseUndoOperations(group);
                return true;
            }
            catch (Exception exception)
            {
                Undo.RevertAllDownToGroup(group);
                error = exception.GetBaseException().Message;
                return false;
            }
        }

        private static void MarkSceneDirty(Scene scene)
        {
            if (scene.IsValid() && scene.isLoaded) EditorSceneManager.MarkSceneDirty(scene);
        }

        private static string NormalizePlayerName(string value) =>
            string.IsNullOrWhiteSpace(value) ? "Player" : value.Trim();

        // A blank id means "keep the current PlayerId": renaming must not move transcripts.
        private static string NormalizePlayerId(string value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        private static string NormalizeCharacterName(string value, string fallback) =>
            string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

        private static SerializedProperty Required(SerializedObject serialized, string path) =>
            serialized.FindProperty(path) ??
            throw new InvalidOperationException($"Required serialized property '{path}' was not found on {serialized.targetObject.GetType().Name}.");

        private static void SetString(SerializedObject serialized, string path, string value) =>
            Required(serialized, path).stringValue = value;

        private static void SetObject(SerializedObject serialized, string path, Object value) =>
            Required(serialized, path).objectReferenceValue = value;
    }
}
