using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Editor.AI;
using Convai.Editor.Inspectors;
using Convai.Editor.Utilities;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core.Composition;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Publishing;
using Convai.Runtime.Vision.Sources;
using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;
using static Convai.Editor.AI.ConvaiModuleFindingSeverity;

namespace Convai.Editor.Diagnostics
{
    internal enum ConvaiReadinessScope { Setup, Conversation }

    internal enum ConvaiReadinessRule
    {
        CredentialsMissing, ManagerMissing, ManagerDuplicate, RoomMissing, RoomAutoAdded, RoomNotOnManager, RoomDuplicate,
        PlayerMissing, PlayerMultiple, CharacterMissing, CharacterSelectionEmpty, ConversationTargetDefaulted,
        ConversationTargetInvalid, CharacterIdMissing, CharacterIdInvalid, AudioOutputMissing, AudioSourceMissing,
        CharacterIdDuplicate, SingleActiveCharacter, VisionIncomplete
    }

    /// <summary>
    ///     One row of the verdict table: the id and severity a rule has in each scope that reports it. Null
    ///     records that the scope does not report the rule; reporting it there also needs that scope's check
    ///     and wording in <see cref="ConvaiSceneReadiness" />.
    /// </summary>
    internal sealed class ConvaiReadinessPolicy
    {
        internal readonly ConvaiReadinessRule Rule;
        internal readonly (string Id, ConvaiModuleFindingSeverity Severity)? Setup;
        internal readonly (string Id, ConvaiModuleFindingSeverity Severity)? Conversation;

        internal ConvaiReadinessPolicy(ConvaiReadinessRule rule,
            (string, ConvaiModuleFindingSeverity)? setup, (string, ConvaiModuleFindingSeverity)? conversation)
        {
            Rule = rule;
            Setup = setup;
            Conversation = conversation;
        }
    }

    /// <summary>Presentation data shared by setup surfaces and the MCP issue adapter.</summary>
    internal sealed class ConvaiReadinessVerdict
    {
        internal ConvaiReadinessRule? Rule;
        internal ConvaiSetupFinding Finding;
        internal string NextStep;
        internal string Evidence;
        internal GameObject Affected;
        internal bool AutoFixable;
        internal string SuggestedTool;
        internal object SuggestedArguments;
        internal int Order;
    }

    /// <summary>
    ///     Captures each scope's population and owns its readiness rules and wording. No scene mutations,
    ///     network checks or credential values. Configuration readers reuse the captured facts.
    /// </summary>
    internal sealed class ConvaiSceneReadiness
    {
        // A severity follows what the runtime does: Error when the conversation or a character's voice cannot
        // start, Warning when it starts without something the scene asks for, Info when the runtime repairs it.
        // Changing a cell changes every consumer of that scope.
        internal static readonly IReadOnlyList<ConvaiReadinessPolicy> Policies = new ConvaiReadinessPolicy[]
        {
            new(ConvaiReadinessRule.CredentialsMissing, null, ("PROJECT_CREDENTIALS_MISSING", Error)),
            new(ConvaiReadinessRule.ManagerMissing, (ConvaiSceneSetupApi.ManagerMissingFindingId, Error), ("MANAGER_MISSING", Error)),
            new(ConvaiReadinessRule.ManagerDuplicate, null, ("MANAGER_DUPLICATE", Error)),
            new(ConvaiReadinessRule.RoomMissing, ("scene.room-manager.missing", Error), ("ROOM_MISSING", Error)),
            new(ConvaiReadinessRule.RoomAutoAdded, ("scene.room-manager.auto-added", Info), ("ROOM_AUTO_ADDED", Info)),
            new(ConvaiReadinessRule.RoomNotOnManager, ("scene.room-manager.not-on-manager", Warning), ("ROOM_NOT_ON_MANAGER", Warning)),
            new(ConvaiReadinessRule.RoomDuplicate, null, ("ROOM_DUPLICATE", Error)),
            new(ConvaiReadinessRule.PlayerMissing, ("scene.player.none", Error), ("PLAYER_MISSING", Error)),
            new(ConvaiReadinessRule.PlayerMultiple, (ConvaiSceneSetupApi.PlayerMultipleFindingId, Error), ("PLAYER_AMBIGUOUS", Error)),
            new(ConvaiReadinessRule.CharacterMissing, ("scene.character.none", Error), ("CHARACTER_MISSING", Error)),
            new(ConvaiReadinessRule.CharacterSelectionEmpty, null, ("CHARACTER_SELECTION_EMPTY", Error)),
            new(ConvaiReadinessRule.ConversationTargetDefaulted, null, ("CONVERSATION_TARGET_DEFAULTED", Info)),
            new(ConvaiReadinessRule.ConversationTargetInvalid, null, ("CONVERSATION_TARGET_INVALID", Error)),
            new(ConvaiReadinessRule.CharacterIdMissing, ("scene.character.id-missing", Error), ("CHARACTER_ID_MISSING", Error)),
            new(ConvaiReadinessRule.CharacterIdInvalid, null, ("CHARACTER_ID_INVALID", Error)),
            new(ConvaiReadinessRule.AudioOutputMissing, ("scene.character.audio-output-missing", Warning), ("CHARACTER_AUDIO_OUTPUT_MISSING", Warning)),
            new(ConvaiReadinessRule.AudioSourceMissing, ("scene.character.audio-source-missing", Error), ("CHARACTER_AUDIO_SOURCE_MISSING", Error)),
            new(ConvaiReadinessRule.CharacterIdDuplicate, ("scene.character.id-conflict", Error), ("CHARACTER_ID_DUPLICATE", Error)),
            new(ConvaiReadinessRule.SingleActiveCharacter, ("scene.character.single-active", Warning), null),
            new(ConvaiReadinessRule.VisionIncomplete, ("scene.vision.incomplete", Warning), ("VIDEO_PIPELINE_INCOMPLETE", Warning))
        };

        private const string SetupComponentsStep =
            "Use GameObject > Convai > Add Required Components";
        private const string AddCharacterStep = "Add a Convai Character to each NPC and set its Character ID";
        private const string AddAudioOutputStep = "Add Convai Audio Output to the character; it adds the AudioSource it needs";
        private readonly ConvaiReadinessScope _scope;
        private readonly Dictionary<ConvaiCharacter, (bool Output, bool Source)> _audio = new();
        private readonly List<ConvaiReadinessVerdict> _verdicts = new();
        internal IReadOnlyList<ConvaiReadinessVerdict> Verdicts { get; private set; }
        internal ConvaiManager[] Managers { get; }
        internal ConvaiRoomManager[] Rooms { get; }
        internal ConvaiPlayer[] Players { get; }
        internal ConvaiCharacter[] AllCharacters { get; }
        internal ConvaiCharacter[] Characters { get; }
        internal ConvaiManager Manager { get; }
        internal ConvaiRoomManager Room { get; }
        internal Object ExplicitPlayer { get; }
        internal Object ExplicitConversationTarget { get; }
        internal bool UsesCharacterConnectionSelection { get; }
        internal ConvaiCharacter[] IncludedCharacters { get; } = Array.Empty<ConvaiCharacter>();
        internal IReadOnlyList<ConvaiCharacter> OwnedCharacters { get; } = Array.Empty<ConvaiCharacter>();
        internal ConvaiCharacter[] ConnectableCharacters { get; } = Array.Empty<ConvaiCharacter>();
        /// <summary>Conversation scope only. The setup check does not read the settings and leaves this false.</summary>
        internal bool CredentialsConfigured { get; }

        internal static ConvaiSceneReadiness Evaluate(ConvaiReadinessScope scope, bool includeInactive = true,
            ConvaiCharacter focusedCharacter = null) => new(scope, includeInactive, focusedCharacter);

        private ConvaiSceneReadiness(ConvaiReadinessScope scope, bool includeInactive, ConvaiCharacter focusedCharacter)
        {
            _scope = scope;
            bool setup = scope == ConvaiReadinessScope.Setup;
            // Setup uses unsorted global queries that include inactive managers, rooms, players and
            // characters; its group checks cover active, enabled groups only. Diagnosis uses scene-root
            // order, active-scene managers/rooms, and loaded-scene players/characters (plus persistent
            // objects in Play Mode).
            Scene scene = SceneManager.GetActiveScene();
            Managers = setup ? ConvaiObjectFind.All<ConvaiManager>(true) : SceneComponents<ConvaiManager>(scene, includeInactive);
            Rooms = setup ? ConvaiObjectFind.All<ConvaiRoomManager>(true) : SceneComponents<ConvaiRoomManager>(scene, includeInactive);
            Players = setup ? ConvaiObjectFind.All<ConvaiPlayer>(true) : LoadedComponents<ConvaiPlayer>(includeInactive);
            AllCharacters = setup ? ConvaiObjectFind.All<ConvaiCharacter>(true) : LoadedComponents<ConvaiCharacter>(includeInactive);
            Characters = focusedCharacter != null ? new[] { focusedCharacter } : AllCharacters;
            Manager = setup ? Managers.FirstOrDefault() : Managers.Length == 1 ? Managers[0] : null;
            Room = Rooms.Length == 1 ? Rooms[0] : null;
            // Setup may see several managers; a player assigned on any of them counts as assigned.
            if (setup) ExplicitPlayer = Managers.Select(manager => manager.ExplicitPlayer).FirstOrDefault(player => player != null);
            if (!setup && Manager != null)
            {
                var serialized = new SerializedObject(Manager);
                ExplicitPlayer = serialized.FindProperty("_explicitPlayer")?.objectReferenceValue;
                ExplicitConversationTarget = serialized.FindProperty("_explicitConversationTarget")?.objectReferenceValue;
                UsesCharacterConnectionSelection = serialized.FindProperty("_useCharacterConnectionSelection")?.boolValue == true;
                SerializedProperty included = serialized.FindProperty("_includedCharacters");
                if (included != null && included.isArray)
                {
                    var values = new List<ConvaiCharacter>();
                    for (int i = 0; i < included.arraySize; i++)
                        if (included.GetArrayElementAtIndex(i).objectReferenceValue is ConvaiCharacter character)
                            values.Add(character);
                    IncludedCharacters = values.ToArray();
                }
                OwnedCharacters = ConvaiRuntimeHost.ResolveOwnedCharacters(ExplicitConversationTarget as ConvaiCharacter, AllCharacters);
                ConnectableCharacters = OwnedCharacters.Where(character => character != null && character.isActiveAndEnabled &&
                    ConvaiRuntimeHost.IsCharacterSelectedForConnection(character, UsesCharacterConnectionSelection, IncludedCharacters)).ToArray();
            }
            ConvaiSettings settings = setup ? null : ConvaiSettings.Instance;
            CredentialsConfigured = AreCredentialsConfigured(settings);
            CheckFoundation(settings);
            CheckCharacters(!setup && focusedCharacter == null && Manager != null ? ConnectableCharacters : Characters);
            if (setup) AddSupplementalSetupFindings();
            foreach (ConvaiRoomManager room in setup ? Rooms : Room != null ? new[] { Room } : Array.Empty<ConvaiRoomManager>())
            {
                if (!room.EffectiveVisionContextEnabled) continue;
                (bool publisher, bool source) = VisionComponents(room.gameObject);
                if (publisher && source) continue;
                if (setup)
                    Setup(ConvaiReadinessRule.VisionIncomplete, 9, "Vision",
                        $"Vision is on, but the Room Manager on '{room.gameObject.name}' needs a vision camera source under its GameObject (see the Vision page in the documentation).",
                        room, suffix: room.gameObject.name);
                else
                    Conversation(ConvaiReadinessRule.VisionIncomplete, 9,
                        "Vision is on, but the room is missing its vision publisher or frame source.",
                        "Expected IVisionPublisher and IVisionFrameSource under ConvaiRoomManager.", room.gameObject,
                        false, "Convai.GetGuidance", new { topic = "Vision" });
            }
            // Stable sorting preserves per-character checks and each original query's object order.
            Verdicts = _verdicts.OrderBy(verdict => verdict.Order).ToArray();
        }

        internal static bool AreCredentialsConfigured(ConvaiSettings settings) => settings != null && settings.HasValidAuthConfig;
        internal static bool IsValidCharacterId(string value) => string.IsNullOrWhiteSpace(value) || Guid.TryParseExact(value.Trim(), "D", out _);
        internal static (bool Output, bool Source) AudioComponents(ConvaiCharacter character) =>
            (character.GetComponent<ConvaiAudioOutput>() != null, character.GetComponent<AudioSource>() != null);
        internal (bool Output, bool Source) AudioFor(ConvaiCharacter character)
        {
            if (!_audio.TryGetValue(character, out var audio)) _audio.Add(character, audio = AudioComponents(character));
            return audio;
        }

        // The same scan as ConvaiRoomManager.GetVisionComponentFlags, which the runtime uses; keep the two alike.
        internal static (bool Publisher, bool Source) VisionComponents(GameObject target)
        {
            MonoBehaviour[] components = target.GetComponentsInChildren<MonoBehaviour>(true);
            return (components.Any(component => component is IVisionPublisher),
                components.Any(component => component is IVisionFrameSource));
        }

        internal static bool HasCompleteVisionPipeline(GameObject target)
        {
            var components = VisionComponents(target);
            return components.Publisher && components.Source;
        }

        internal static ConvaiSetupFinding? CheckSetupManager() =>
            MissingManager(ConvaiObjectFind.All<ConvaiManager>(true), ConvaiReadinessScope.Setup)?.Finding;

        /// <summary>Whether a loaded scene has a manager that can inject services when it starts.</summary>
        internal static bool HasActiveManager()
        {
            foreach (ConvaiManager manager in ConvaiObjectFind.All<ConvaiManager>(false))
                if (manager.isActiveAndEnabled && manager.gameObject.scene.IsValid() && manager.gameObject.scene.isLoaded)
                    return true;
            return false;
        }

        private static ConvaiReadinessVerdict MissingManager(ConvaiManager[] managers, ConvaiReadinessScope scope)
        {
            if (managers.Length != 0) return null;
            return scope == ConvaiReadinessScope.Setup
                ? CreateSetup(ConvaiReadinessRule.ManagerMissing, 0, "Convai Manager", "No Convai Manager in the scene", nextStep: SetupComponentsStep)
                : CreateConversation(ConvaiReadinessRule.ManagerMissing, 1, "Active scene has no ConvaiManager.",
                    "Manager count is 0.", null, true, "Convai.SetupConversationScene", new { dryRun = true });
        }

        private void CheckFoundation(ConvaiSettings settings)
        {
            bool setup = _scope == ConvaiReadinessScope.Setup;
            ConvaiReadinessVerdict missingManager = MissingManager(Managers, _scope);
            if (missingManager != null) _verdicts.Add(missingManager);
            if (!setup && !CredentialsConfigured)
                Conversation(ConvaiReadinessRule.CredentialsMissing, 0, "Convai credentials are not configured.",
                    $"ConvaiSettings.HasValidAuthConfig is false in {(settings != null ? settings.AuthMode.ToString() : "unknown")} auth mode. No credential value was read or returned.",
                    null, false, string.Empty, new { manual = "Edit > Project Settings > Convai SDK" });
            if (!setup && Managers.Length > 1)
                Conversation(ConvaiReadinessRule.ManagerDuplicate, 1, "Active scene has multiple ConvaiManager components.",
                    $"Manager count is {Managers.Length}.", null, false, "Convai.InspectScene", new { includeInactive = true });
            if (Rooms.Length == 0)
            {
                // ConvaiManager adds a Room Manager when it starts, so only a scene without either is broken.
                bool autoAdded = Managers.Length > 0;
                ConvaiReadinessRule rule = autoAdded ? ConvaiReadinessRule.RoomAutoAdded : ConvaiReadinessRule.RoomMissing;
                const string addsOne = "Convai Manager adds a Room Manager with default settings when the scene starts";
                if (setup)
                    Setup(rule, 1, "Room Manager", autoAdded ? addsOne : "No Room Manager in the scene", Manager);
                else
                    Conversation(rule, 2,
                        autoAdded ? addsOne + ". Add one now to change those settings." : "Active scene has no ConvaiRoomManager.",
                        autoAdded ? $"Room manager count is 0 and manager count is {Managers.Length}." : "Room manager count is 0.",
                        autoAdded ? Managers[0].gameObject : null, true,
                        "Convai.ConfigureRoom", new { targetInstanceId = Manager != null ? Id(Manager.gameObject) : 0, dryRun = true });
            }
            else if (!setup && Rooms.Length > 1)
                Conversation(ConvaiReadinessRule.RoomDuplicate, 2, "Active scene has multiple ConvaiRoomManager components.",
                    $"Room manager count is {Rooms.Length}.", null, false, "Convai.InspectScene", new { includeInactive = true });
            // The manager binds only a Room Manager on its own GameObject. With none there it adds one with default
            // settings, and a Room Manager elsewhere logs a setup error when the scene starts and disables itself.
            ConvaiManager roomless = setup
                ? Managers.All(manager => manager.GetComponent<ConvaiRoomManager>() == null) ? Managers.FirstOrDefault() : null
                : Manager != null && Manager.GetComponent<ConvaiRoomManager>() == null ? Manager : null;
            if (roomless != null && Rooms.Length > 0)
            {
                string message = $"The Room Manager on '{Rooms[0].gameObject.name}' is not on the Convai Manager's GameObject, so its settings are not used: " +
                    $"Convai Manager adds its own with default settings when the scene starts. Move the Room Manager onto '{roomless.gameObject.name}'.";
                if (setup)
                    Setup(ConvaiReadinessRule.RoomNotOnManager, 1, "Room Manager", message, Rooms[0],
                        "Move the Room Manager onto the Convai Manager's GameObject");
                else
                    Conversation(ConvaiReadinessRule.RoomNotOnManager, 2, message,
                        $"Room manager count is {Rooms.Length}; none is on '{roomless.gameObject.name}'.", Rooms[0].gameObject, false,
                        "Convai.InspectScene", new { includeInactive = true });
            }
            if (Players.Length == 0)
            {
                if (setup)
                    Setup(ConvaiReadinessRule.PlayerMissing, 8, "Player", "No Convai Player in the scene",
                        nextStep: "Add a Convai Player to your player GameObject");
                else
                    Conversation(ConvaiReadinessRule.PlayerMissing, 3,
                        "Nothing in this scene represents the person playing, so the conversation cannot start. " +
                        "Add a Convai Player component to your camera rig or first-person controller.",
                        "No ConvaiPlayer component exists in the loaded scenes.", null, true,
                        "Convai.SetupConversationScene", new { dryRun = true });
            }
            // With no player assigned the runtime looks at every player in the loaded scenes, inactive ones
            // included, and selects none when it finds more than one.
            if (Players.Length > 1 && ExplicitPlayer == null)
            {
                if (setup)
                    Setup(ConvaiReadinessRule.PlayerMultiple, 8, "Player",
                        $"This scene has {Players.Length} Convai Players and none is assigned to Convai Manager > Player, " +
                        "so the SDK selects none and the conversation cannot start. Inactive players count too. " +
                        "Assign the right one, or call ConvaiManager.SetExplicitPlayer before the room connects.",
                        Players[0], "Assign the player to Convai Manager > Player");
                else
                    Conversation(ConvaiReadinessRule.PlayerMultiple, 3,
                        "This scene has more than one Convai Player, so the SDK cannot tell which one is the " +
                        "person playing. Assign the right one to Convai Manager > Player.",
                        $"Player count is {Players.Length}.", Manager != null ? Manager.gameObject : null, false,
                        "Convai.ConfigurePlayer", new { managerInstanceId = Manager != null ? Id(Manager.gameObject) : 0, dryRun = true });
            }
            if (AllCharacters.Length == 0)
            {
                if (setup)
                    Setup(ConvaiReadinessRule.CharacterMissing, 3, "Characters", "No Convai Character in the scene", nextStep: AddCharacterStep);
                else
                    Conversation(ConvaiReadinessRule.CharacterMissing, 4,
                        "This scene has nobody to talk to. Add a Convai Character component to a character and " +
                        "give it a Character ID from your Convai account.",
                        "No ConvaiCharacter component exists in the loaded scenes.", null, true,
                        "Convai.SetupConversationScene", new { dryRun = true });
            }
            if (setup) return;
            ConvaiCharacter initial = ConvaiRuntimeHost.ResolveDefaultInitialCharacter(OwnedCharacters, UsesCharacterConnectionSelection, IncludedCharacters);
            if (Manager != null && UsesCharacterConnectionSelection && ConnectableCharacters.Length == 0)
                Conversation(ConvaiReadinessRule.CharacterSelectionEmpty, 5,
                    "No active characters are selected for the next room connection. Select at least one active character in the Convai Manager Inspector.",
                    $"The manager owns {OwnedCharacters.Count} characters, but its explicit room selection resolves to none.",
                    Manager.gameObject, false, "Convai.InspectScene", new { includeInactive = true });
            else if (Manager != null && ConnectableCharacters.Length > 1 && ExplicitConversationTarget == null && initial != null)
                Conversation(ConvaiReadinessRule.ConversationTargetDefaulted, 5,
                    $"The conversation will start on '{initial.gameObject.name}'. " +
                    "Set Convai Manager > Initial Character to start on a different character.",
                    $"{ConnectableCharacters.Length} characters can join this room and no Initial Character is assigned.",
                    Manager.gameObject, true, "Convai.ConfigureCharacter",
                    new { targetInstanceId = Id(initial.gameObject), managerInstanceId = Id(Manager.gameObject), dryRun = true });
            else if (ExplicitConversationTarget != null &&
                (ExplicitConversationTarget is not ConvaiCharacter target || !OwnedCharacters.Contains(target) || !target.isActiveAndEnabled ||
                 !ConvaiRuntimeHost.IsCharacterSelectedForConnection(target, UsesCharacterConnectionSelection, IncludedCharacters)))
                Conversation(ConvaiReadinessRule.ConversationTargetInvalid, 5,
                    "ConvaiManager conversation target is not an active owned character.",
                    $"Explicit target instance is {Id(ExplicitConversationTarget)}.", Manager.gameObject, false,
                    "Convai.InspectScene", new { includeInactive = true });
        }

        private void CheckCharacters(IEnumerable<ConvaiCharacter> characters)
        {
            bool setup = _scope == ConvaiReadinessScope.Setup;
            foreach (ConvaiCharacter character in characters)
            {
                if (string.IsNullOrWhiteSpace(character.CharacterId))
                {
                    if (setup)
                        Setup(ConvaiReadinessRule.CharacterIdMissing, 3, "Character ID",
                            $"Convai Character on '{character.gameObject.name}' has no Character ID", character, AddCharacterStep, character.gameObject.name);
                    else
                        Conversation(ConvaiReadinessRule.CharacterIdMissing, 6,
                            $"Character '{character.gameObject.name}' has no Character ID.", "Effective CharacterId is empty.",
                            character.gameObject, true, "Convai.ConfigureCharacter", new { targetInstanceId = Id(character.gameObject), dryRun = true });
                }
                else if (!setup && !IsValidCharacterId(character.CharacterId))
                    Conversation(ConvaiReadinessRule.CharacterIdInvalid, 6,
                        $"Character '{character.gameObject.name}' has an invalid Character ID.", character.CharacterId,
                        character.gameObject, true, "Convai.ConfigureCharacter", new { targetInstanceId = Id(character.gameObject), dryRun = true });
                // As in the Character inspector, a character whose voice does not start needs no output.
                if (!character.EnableRemoteAudioOnStart) continue;
                var audio = AudioFor(character);
                if (setup)
                {
                    // As in the diagnosis, neither does a character that will not join the room.
                    if (!character.isActiveAndEnabled ||
                        (Manager != null && Manager.UsesCharacterConnectionSelection && !Manager.CharactersToConnect.Contains(character)))
                        continue;
                    if (!audio.Output)
                        Setup(ConvaiReadinessRule.AudioOutputMissing, 3, "Audio Output",
                            $"Convai Character on '{character.gameObject.name}' has no Convai Audio Output, which sets up and controls the AudioSource its voice plays through",
                            character, AddAudioOutputStep, character.gameObject.name);
                    if (!audio.Source)
                        Setup(ConvaiReadinessRule.AudioSourceMissing, 3, "Audio Source",
                            $"Convai Character on '{character.gameObject.name}' has no AudioSource on its GameObject, so its voice will not play unless your code registers one",
                            character, AddAudioOutputStep, character.gameObject.name);
                    continue;
                }
                if (!audio.Output)
                    Conversation(ConvaiReadinessRule.AudioOutputMissing, 6,
                        $"Character '{character.gameObject.name}' cannot play remote audio through the recommended output component.",
                        "ConvaiAudioOutput is missing.", character.gameObject, true, "Convai.ConfigureCharacter",
                        new { targetInstanceId = Id(character.gameObject), addAudioOutput = true, dryRun = true });
                if (!audio.Source)
                    Conversation(ConvaiReadinessRule.AudioSourceMissing, 6,
                        $"Character '{character.gameObject.name}' has no AudioSource.", "AudioSource is missing.",
                        character.gameObject, true, "Convai.ConfigureCharacter",
                        new { targetInstanceId = Id(character.gameObject), addAudioOutput = true, dryRun = true });
            }
            var conflicts = new List<ConvaiCharacterIdConflict>();
            ConvaiCharacterIdConflicts.Collect(AllCharacters, conflicts);
            foreach (ConvaiCharacterIdConflict conflict in conflicts)
            {
                var names = conflict.Characters.Select(character => character.gameObject.name).ToList();
                if (setup)
                {
                    string subject = names.Count == 2 ? $"{names[0]} and {names[1]} both use" :
                        $"{string.Join(", ", names.GetRange(0, names.Count - 1))} and {names[names.Count - 1]} all use";
                    Setup(ConvaiReadinessRule.CharacterIdDuplicate, 4, "Character ID",
                        $"{subject} Character ID {conflict.CharacterId}. " +
                        "The SDK routes ownership, participants and audio by Character ID, so characters " +
                        "sharing one collide instead of each being answered separately.", conflict.Characters[0],
                        "Give each Convai Character its own Character ID from the Convai dashboard.", conflict.CharacterId);
                }
                else
                    Conversation(ConvaiReadinessRule.CharacterIdDuplicate, 7, "Multiple scene characters use the same Character ID.",
                        $"{conflict.CharacterId} is assigned to {string.Join(", ", names)}. " +
                        "The SDK keys ownership, participants and audio by Character ID, so they collide " +
                        "rather than each being routed separately.", conflict.Characters[1] != null ? conflict.Characters[1].gameObject : null,
                        false, "Convai.InspectScene", new { includeInactive = true });
            }
            if (!setup || AllCharacters.Length < 2) return;
            IReadOnlyList<ConvaiCharacter> considered = Manager != null && Manager.UsesCharacterConnectionSelection ? Manager.CharactersToConnect : AllCharacters;
            if (considered == null || considered.Count < 2) return;
            var inactive = new List<string>();
            int active = 0;
            foreach (ConvaiCharacter character in considered)
            {
                if (character == null) continue;
                if (character.isActiveAndEnabled) active++;
                else inactive.Add(character.gameObject.name);
            }
            if (active == 1 && inactive.Count > 0)
                Setup(ConvaiReadinessRule.SingleActiveCharacter, 5, "Characters",
                    $"Only one of this scene's {considered.Count} characters is active, so the room opens " +
                    $"for that character alone and keeps no roster. {string.Join(", ", inactive)} cannot " +
                    "join it after it connects — a character enabled during play waits for the next " +
                    "connection instead.", nextStep:
                    "Enable every character before the room connects, or turn off Connect On Start on the " +
                    "Room Manager and connect once they are all active.");
        }

        // These diagnostics retain their existing authorities and insertion points.
        private void AddSupplementalSetupFindings()
        {
            if (!ConvaiTextMeshProEssentials.AreImported)
                _verdicts.Add(new ConvaiReadinessVerdict
                {
                    Order = 2,
                    Finding = new ConvaiSetupFinding("project.tmp-essentials.missing", Error, "TextMesh Pro Resources",
                        "TextMesh Pro Essential Resources are not imported. Convai's UI prefabs and " +
                        "fonts reference them, and a scene containing Convai UI throws on open without them."),
                    NextStep = ConvaiTextMeshProEssentials.ImportInstruction
                });
            var warnings = new List<string>();
            foreach (ConvaiGroupConversation group in ConvaiObjectFind.All<ConvaiGroupConversation>(false))
                if (group.isActiveAndEnabled) ConvaiGroupConversationValidation.Collect(group.gameObject, group, warnings);
            var seen = new HashSet<string>();
            foreach (string warning in warnings)
                if (seen.Add(warning))
                    _verdicts.Add(new ConvaiReadinessVerdict { Order = 6, Finding = new ConvaiSetupFinding(
                        $"scene.group.{seen.Count}", Warning, "Group Conversation", warning) });
            foreach (ConvaiSetupFinding finding in NarrativeSetupTroubleshooter.EvaluateScene())
                _verdicts.Add(new ConvaiReadinessVerdict { Order = 7, Finding = finding });
        }

        private void Setup(ConvaiReadinessRule rule, int order, string title, string message,
            Object locate = null, string nextStep = null, string suffix = null) =>
            Add(CreateSetup(rule, order, title, message, locate, nextStep, suffix));

        private static ConvaiReadinessVerdict CreateSetup(ConvaiReadinessRule rule, int order, string title, string message,
            Object locate = null, string nextStep = null, string suffix = null)
        {
            if (PolicyFor(rule).Setup is not { } policy) return null;
            return new ConvaiReadinessVerdict { Rule = rule, Order = order, NextStep = nextStep,
                Finding = new ConvaiSetupFinding(suffix == null ? policy.Id : $"{policy.Id}.{suffix}", policy.Severity, title, message, locate: locate) };
        }

        private void Conversation(ConvaiReadinessRule rule, int order, string message, string evidence,
            GameObject affected, bool autoFixable, string suggestedTool, object suggestedArguments) =>
            Add(CreateConversation(rule, order, message, evidence, affected, autoFixable, suggestedTool, suggestedArguments));

        private static ConvaiReadinessVerdict CreateConversation(ConvaiReadinessRule rule, int order, string message, string evidence,
            GameObject affected, bool autoFixable, string suggestedTool, object suggestedArguments)
        {
            if (PolicyFor(rule).Conversation is not { } policy) return null;
            return new ConvaiReadinessVerdict { Rule = rule, Order = order,
                Finding = new ConvaiSetupFinding(policy.Id, policy.Severity, null, message), Evidence = evidence,
                Affected = affected, AutoFixable = autoFixable, SuggestedTool = suggestedTool, SuggestedArguments = suggestedArguments };
        }

        private static ConvaiReadinessPolicy PolicyFor(ConvaiReadinessRule rule) => Policies.First(policy => policy.Rule == rule);

        private void Add(ConvaiReadinessVerdict verdict)
        {
            if (verdict != null) _verdicts.Add(verdict);
        }

        internal static T[] SceneComponents<T>(Scene scene, bool includeInactive) where T : Component
        {
            if (!scene.IsValid() || !scene.isLoaded) return Array.Empty<T>();
            var values = new List<T>();
            foreach (GameObject root in scene.GetRootGameObjects())
                values.AddRange(root.GetComponentsInChildren<T>(includeInactive).Where(value => value != null));
            return values.ToArray();
        }

        private static T[] LoadedComponents<T>(bool includeInactive) where T : Component
        {
            var values = new List<T>();
            var scenes = new HashSet<long>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!scene.IsValid() || !scene.isLoaded) continue;
                scenes.Add(ConvaiSceneId.Of(scene));
                values.AddRange(SceneComponents<T>(scene, includeInactive));
            }
            if (EditorApplication.isPlaying)
                foreach (T candidate in ConvaiObjectFind.All<T>(includeInactive))
                    if (candidate != null && candidate.gameObject.scene.IsValid() &&
                        !scenes.Contains(ConvaiSceneId.Of(candidate.gameObject.scene)) && !values.Contains(candidate))
                        values.Add(candidate);
            return values.ToArray();
        }

        private static long Id(Object value) => ConvaiObjectId.Of(value);
    }
}
