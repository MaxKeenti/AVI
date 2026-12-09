using System;
using System.Linq;
using System.Reflection;
using Convai.Editor;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Context;
using Convai.Runtime.Vision.Publishing;
using Convai.Runtime.Vision.Sources;
using Convai.Shared.Compatibility;
using Convai.Tests.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.AI
{
    public sealed class ConvaiSceneReadinessTests
    {
        private const string CharacterId = "69090ea4-0c5e-11f1-9d63-42010a7be02c";
        private ConvaiMcpSceneFixture _scene;
        private QuietConsole _quiet;
        private ConvaiSettings _previousSettings;
        private ConvaiSettings _settings;
        private ConvaiManager _manager;
        private ConvaiRoomManager _room;
        private ConvaiPlayer _player;
        private ConvaiCharacter _character;
        private static readonly FieldInfo SettingsInstance = typeof(ConvaiSettings).GetField("_instance", BindingFlags.NonPublic | BindingFlags.Static);

        [SetUp]
        public void SetUp()
        {
            _scene = ConvaiMcpSceneFixture.Begin();
            _scene.IsolateScenePopulation<ConvaiManager>();
            _scene.IsolateScenePopulation<ConvaiRoomManager>();
            _scene.IsolateScenePopulation<ConvaiPlayer>();
            _scene.IsolateScenePopulation<ConvaiCharacter>();
            _quiet = QuietConsole.HideWarnings();
            _previousSettings = ConvaiSettings.Instance;
            _settings = ScriptableObject.CreateInstance<ConvaiSettings>();
            _settings.SetApiKey("readiness-test-key");
            SettingsInstance.SetValue(null, _settings);
            _manager = new GameObject("Manager").AddComponent<ConvaiManager>();
            _room = _manager.gameObject.AddComponent<ConvaiRoomManager>();
            _player = new GameObject("Player").AddComponent<ConvaiPlayer>();
            _character = Character("NPC", CharacterId);
        }

        [TearDown]
        public void TearDown()
        {
            SettingsInstance.SetValue(null, _previousSettings);
            Object.DestroyImmediate(_settings);
            _quiet?.Dispose();
            _scene.End();
        }

        [Test]
        public void AutomaticManagerResolution_RequiresAnActiveEnabledManager()
        {
            Assert.That(ConvaiSceneReadiness.HasActiveManager(), Is.True);
            _manager.enabled = false;
            Assert.That(ConvaiSceneReadiness.HasActiveManager(), Is.False);
            _manager.enabled = true;
            _manager.gameObject.SetActive(false);
            Assert.That(ConvaiSceneReadiness.HasActiveManager(), Is.False);
            Assert.That(ConvaiSceneReadiness.CheckSetupManager(), Is.Null,
                "General scene setup still includes inactive managers.");
            Object.DestroyImmediate(_manager.gameObject);
            Assert.That(ConvaiSceneReadiness.HasActiveManager(), Is.False);
        }

        // One visible line per rule, including every deliberately unreported scope.
        [Test]
        public void VerdictTable_PinsEveryScopeDisposition()
        {
            Assert.That(ConvaiSceneReadiness.Policies.Select(policy =>
                $"{policy.Rule}|{Cell(policy.Setup)}|{Cell(policy.Conversation)}"), Is.EqualTo(new[]
            {
                "CredentialsMissing|not reported|Error PROJECT_CREDENTIALS_MISSING",
                "ManagerMissing|Error scene.manager.missing|Error MANAGER_MISSING",
                "ManagerDuplicate|not reported|Error MANAGER_DUPLICATE",
                "RoomMissing|Error scene.room-manager.missing|Error ROOM_MISSING",
                "RoomAutoAdded|Info scene.room-manager.auto-added|Info ROOM_AUTO_ADDED",
                "RoomNotOnManager|Warning scene.room-manager.not-on-manager|Warning ROOM_NOT_ON_MANAGER",
                "RoomDuplicate|not reported|Error ROOM_DUPLICATE",
                "PlayerMissing|Error scene.player.none|Error PLAYER_MISSING",
                "PlayerMultiple|Error scene.player.multiple|Error PLAYER_AMBIGUOUS",
                "CharacterMissing|Error scene.character.none|Error CHARACTER_MISSING",
                "CharacterSelectionEmpty|not reported|Error CHARACTER_SELECTION_EMPTY",
                "ConversationTargetDefaulted|not reported|Info CONVERSATION_TARGET_DEFAULTED",
                "ConversationTargetInvalid|not reported|Error CONVERSATION_TARGET_INVALID",
                "CharacterIdMissing|Error scene.character.id-missing|Error CHARACTER_ID_MISSING",
                "CharacterIdInvalid|not reported|Error CHARACTER_ID_INVALID",
                "AudioOutputMissing|Warning scene.character.audio-output-missing|Warning CHARACTER_AUDIO_OUTPUT_MISSING",
                "AudioSourceMissing|Error scene.character.audio-source-missing|Error CHARACTER_AUDIO_SOURCE_MISSING",
                "CharacterIdDuplicate|Error scene.character.id-conflict|Error CHARACTER_ID_DUPLICATE",
                "SingleActiveCharacter|Warning scene.character.single-active|not reported",
                "VisionIncomplete|Warning scene.vision.incomplete|Warning VIDEO_PIPELINE_INCOMPLETE"
            }));
        }

        [TestCase("CredentialsMissing", null, "Error")]
        [TestCase("ManagerMissing", "Error", "Error")]
        [TestCase("ManagerDuplicate", null, "Error")]
        [TestCase("RoomMissing", "Error", "Error")]
        [TestCase("RoomAutoAdded", "Info", "Info")]
        [TestCase("RoomNotOnManager", "Warning", "Warning")]
        [TestCase("RoomDuplicate", null, "Error")]
        [TestCase("PlayerMissing", "Error", "Error")]
        [TestCase("PlayerMultiple", "Error", "Error")]
        [TestCase("CharacterMissing", "Error", "Error")]
        [TestCase("CharacterSelectionEmpty", null, "Error")]
        [TestCase("ConversationTargetDefaulted", null, "Info")]
        [TestCase("ConversationTargetInvalid", null, "Error")]
        [TestCase("CharacterIdMissing", "Error", "Error")]
        [TestCase("CharacterIdInvalid", null, "Error")]
        [TestCase("AudioOutputMissing", "Warning", "Warning")]
        [TestCase("AudioSourceMissing", "Error", "Error")]
        [TestCase("CharacterIdDuplicate", "Error", "Error")]
        [TestCase("SingleActiveCharacter", "Warning", null)]
        [TestCase("VisionIncomplete", "Warning", "Warning")]
        public void TriggeredRule_ReportsItsVerdictInBothScopes(string name, string setupSeverity, string conversationSeverity)
        {
            ConvaiReadinessRule rule = (ConvaiReadinessRule)Enum.Parse(typeof(ConvaiReadinessRule), name);
            Trigger(rule);
            AssertVerdict(rule, ConvaiReadinessScope.Setup, setupSeverity);
            AssertVerdict(rule, ConvaiReadinessScope.Conversation, conversationSeverity);
        }

        [Test]
        public void HealthyScene_HasNoConversationReadinessIssues()
        {
            Assert.That(ConvaiSceneReadiness.Evaluate(ConvaiReadinessScope.Conversation).Verdicts, Is.Empty);
            Assert.That(Diagnose()["data"].Value<bool>("readyToRun"), Is.True);
            Assert.That(ConvaiSceneReadiness.CheckSetupManager(), Is.Null);
        }

        [Test]
        public void InactivePlayersAndExplicitPlayer_GiveBothScopesTheSameVerdict()
        {
            // The runtime counts inactive players when none is assigned, and then selects none.
            ConvaiPlayer alternate = new GameObject("Alternate").AddComponent<ConvaiPlayer>();
            alternate.gameObject.SetActive(false);
            AssertVerdict(ConvaiReadinessRule.PlayerMultiple, ConvaiReadinessScope.Setup, "Error");
            AssertVerdict(ConvaiReadinessRule.PlayerMultiple, ConvaiReadinessScope.Conversation, "Error");
            Assert.That(ConvaiSceneReadiness.Evaluate(ConvaiReadinessScope.Conversation, false).Verdicts
                .Any(v => v.Rule == ConvaiReadinessRule.PlayerMultiple), Is.True,
                "The legacy root query includes its own inactive root even when inactive children are excluded.");
            alternate.transform.SetParent(new GameObject("Player parent").transform);
            Assert.That(ConvaiSceneReadiness.Evaluate(ConvaiReadinessScope.Conversation, false).Verdicts
                .Any(v => v.Rule == ConvaiReadinessRule.PlayerMultiple), Is.False);
            alternate.gameObject.SetActive(true);
            alternate.enabled = false;
            AssertVerdict(ConvaiReadinessRule.PlayerMultiple, ConvaiReadinessScope.Setup, "Error");
            SetReference(_manager, "_explicitPlayer", _player);
            AssertVerdict(ConvaiReadinessRule.PlayerMultiple, ConvaiReadinessScope.Setup, null);
            AssertVerdict(ConvaiReadinessRule.PlayerMultiple, ConvaiReadinessScope.Conversation, null);
        }

        [Test]
        public void Setup_TreatsAPlayerAssignedOnAnyManagerAsAssigned()
        {
            new GameObject("Other player").AddComponent<ConvaiPlayer>();
            SetReference(new GameObject("Other manager").AddComponent<ConvaiManager>(), "_explicitPlayer", _player);
            AssertVerdict(ConvaiReadinessRule.PlayerMultiple, ConvaiReadinessScope.Setup, null);
        }

        [Test]
        public void SetupAudioRules_SkipCharactersThatWillNotJoinTheRoom()
        {
            ConvaiCharacter second = Character("Second", Guid.NewGuid().ToString());
            Object.DestroyImmediate(second.GetComponent<ConvaiAudioOutput>());
            Object.DestroyImmediate(second.GetComponent<AudioSource>());
            AssertVerdict(ConvaiReadinessRule.AudioSourceMissing, ConvaiReadinessScope.Setup, "Error");

            SetField(_manager, "_useCharacterConnectionSelection", true);
            var serialized = new SerializedObject(_manager);
            serialized.FindProperty("_includedCharacters").arraySize = 1;
            serialized.FindProperty("_includedCharacters").GetArrayElementAtIndex(0).objectReferenceValue = _character;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssertVerdict(ConvaiReadinessRule.AudioSourceMissing, ConvaiReadinessScope.Setup, null);
            AssertVerdict(ConvaiReadinessRule.AudioSourceMissing, ConvaiReadinessScope.Conversation, null);

            SetField(_manager, "_useCharacterConnectionSelection", false);
            second.gameObject.SetActive(false);
            AssertVerdict(ConvaiReadinessRule.AudioSourceMissing, ConvaiReadinessScope.Setup, null);
            AssertVerdict(ConvaiReadinessRule.AudioSourceMissing, ConvaiReadinessScope.Conversation, null);
        }

        [Test]
        public void FocusAndInactiveFiltering_ChangeCharacterChecksButDoNotNarrowConflicts()
        {
            ConvaiCharacter alternate = Character("Alternate", CharacterId);
            alternate.gameObject.SetActive(false);
            SetField(alternate, "_characterId", "");
            Assert.That(ConvaiSceneReadiness.Evaluate(ConvaiReadinessScope.Conversation).Verdicts
                .Any(v => v.Rule == ConvaiReadinessRule.CharacterIdMissing), Is.False);
            Assert.That(ConvaiSceneReadiness.Evaluate(ConvaiReadinessScope.Conversation, true, alternate).Verdicts
                .Any(v => v.Rule == ConvaiReadinessRule.CharacterIdMissing), Is.True);
            SetField(alternate, "_characterId", CharacterId);
            Assert.That(ConvaiSceneReadiness.Evaluate(ConvaiReadinessScope.Conversation, true, _character).Verdicts
                .Any(v => v.Rule == ConvaiReadinessRule.CharacterIdDuplicate), Is.True);
            Assert.That(ConvaiSceneReadiness.Evaluate(ConvaiReadinessScope.Conversation, false, _character).Verdicts
                .Any(v => v.Rule == ConvaiReadinessRule.CharacterIdDuplicate), Is.True,
                "Inactive roots remain in the legacy population; inactive descendants do not.");
            alternate.transform.SetParent(new GameObject("Character parent").transform);
            Assert.That(ConvaiSceneReadiness.Evaluate(ConvaiReadinessScope.Conversation, false, _character).Verdicts
                .Any(v => v.Rule == ConvaiReadinessRule.CharacterIdDuplicate), Is.False);
        }

        [Test]
        public void BothTools_ReportAManagerWithoutARoomAsInfo()
        {
            Object.DestroyImmediate(_room);
            JObject setup = Validate();
            Assert.That(setup["data"]["errors"].Values<string>(), Has.None.Contains("ConvaiRoomManager"));
            Assert.That(setup["data"]["warnings"].Values<string>(), Has.None.Contains("Room Manager"));
            JObject diagnosis = Diagnose();
            AssertIssue(diagnosis, "ROOM_AUTO_ADDED", "Info",
                "Convai Manager adds a Room Manager with default settings when the scene starts. Add one now to change those settings.",
                "Room manager count is 0 and manager count is 1.", Id(_manager.gameObject), true, "Convai.ConfigureRoom",
                new { targetInstanceId = Id(_manager.gameObject), dryRun = true });
            Assert.That(diagnosis["data"].Value<bool>("readyToRun"), Is.True);
        }

        [Test]
        public void BothTools_ReportSeveralUnassignedPlayersAsAnError()
        {
            new GameObject("Other player").AddComponent<ConvaiPlayer>();
            const string error = "This scene has 2 Convai Players and none is assigned to Convai Manager > Player, " +
                "so the SDK selects none and the conversation cannot start. Inactive players count too. " +
                "Assign the right one, or call ConvaiManager.SetExplicitPlayer before the room connects.";
            Assert.That(Validate()["data"]["errors"].Values<string>(), Does.Contain(error));
            Assert.That(ConvaiSceneSetupApi.ValidateCurrentScene().NextSteps, Does.Contain("Assign the player to Convai Manager > Player"));
            JObject diagnosis = Diagnose();
            AssertIssue(diagnosis, "PLAYER_AMBIGUOUS", "Error",
                "This scene has more than one Convai Player, so the SDK cannot tell which one is the " +
                "person playing. Assign the right one to Convai Manager > Player.", "Player count is 2.",
                Id(_manager.gameObject), false, "Convai.ConfigurePlayer",
                new { managerInstanceId = Id(_manager.gameObject), dryRun = true });
            Assert.That(diagnosis["data"].Value<bool>("readyToRun"), Is.False);
        }

        [Test]
        public void BothTools_ReportIncompleteVisionAsAWarning()
        {
            SetField(_room, "_visionContextMode", ConvaiVisionContextMode.On);
            const string warning = "Vision is on, but the Room Manager on 'Manager' needs a vision camera source under its GameObject (see the Vision page in the documentation).";
            Assert.That(Validate()["data"]["warnings"].Values<string>(), Does.Contain(warning));
            JObject diagnosis = Diagnose();
            AssertIssue(diagnosis, "VIDEO_PIPELINE_INCOMPLETE", "Warning",
                "Vision is on, but the room is missing its vision publisher or frame source.",
                "Expected IVisionPublisher and IVisionFrameSource under ConvaiRoomManager.",
                Id(_room.gameObject), false, "Convai.GetGuidance", new { topic = "Vision" });
            Assert.That(diagnosis["data"].Value<bool>("readyToRun"), Is.True);
        }

        [Test]
        public void BothTools_ReportMissingAudioComponentsAlike()
        {
            Object.DestroyImmediate(_character.GetComponent<ConvaiAudioOutput>());
            JObject setup = Validate();
            Assert.That(setup["data"]["warnings"].Values<string>(), Does.Contain(
                "Convai Character on 'NPC' has no Convai Audio Output, which sets up and controls the AudioSource its voice plays through"));
            Assert.That(setup["data"]["errors"].Values<string>(), Has.None.Contains("Audio"));
            Assert.That(ConvaiSceneSetupApi.ValidateCurrentScene().NextSteps,
                Does.Contain("Add Convai Audio Output to the character; it adds the AudioSource it needs"));
            JObject diagnosis = Diagnose();
            AssertIssue(diagnosis, "CHARACTER_AUDIO_OUTPUT_MISSING", "Warning",
                "Character 'NPC' cannot play remote audio through the recommended output component.",
                "ConvaiAudioOutput is missing.", Id(_character.gameObject), true, "Convai.ConfigureCharacter",
                new { targetInstanceId = Id(_character.gameObject), addAudioOutput = true, dryRun = true });
            Assert.That(diagnosis["data"].Value<bool>("readyToRun"), Is.True);

            Object.DestroyImmediate(_character.GetComponent<AudioSource>());
            Assert.That(Validate()["data"]["errors"].Values<string>(), Does.Contain(
                "Convai Character on 'NPC' has no AudioSource on its GameObject, so its voice will not play unless your code registers one"));
            Assert.That(Diagnose()["data"].Value<bool>("readyToRun"), Is.False);
        }

        // As in the Character inspector: a character whose voice does not play on start needs no output.
        [Test]
        public void RemoteAudioOff_NeitherToolReportsMissingAudioComponents()
        {
            Object.DestroyImmediate(_character.GetComponent<ConvaiAudioOutput>());
            Object.DestroyImmediate(_character.GetComponent<AudioSource>());
            SetField(_character, "_enableRemoteAudio", false);
            JObject setup = Validate();
            Assert.That(setup["data"]["errors"].Values<string>().Concat(setup["data"]["warnings"].Values<string>()),
                Has.None.Contains("Audio"));
            JObject diagnosis = Diagnose();
            Assert.That(diagnosis["data"]["issues"], Is.Empty);
            Assert.That(diagnosis["data"].Value<bool>("readyToRun"), Is.True);
        }

        [Test]
        public void BothTools_WarnWhenTheRoomManagerIsNotOnTheManager()
        {
            Object.DestroyImmediate(_room);
            ConvaiRoomManager room = new GameObject("Room").AddComponent<ConvaiRoomManager>();
            const string warning = "The Room Manager on 'Room' is not on the Convai Manager's GameObject, so its settings are not used: " +
                "Convai Manager adds its own with default settings when the scene starts. Move the Room Manager onto 'Manager'.";
            Assert.That(Validate()["data"]["warnings"].Values<string>(), Does.Contain(warning));
            Assert.That(ConvaiSceneSetupApi.ValidateCurrentScene().NextSteps,
                Does.Contain("Move the Room Manager onto the Convai Manager's GameObject"));
            JObject diagnosis = Diagnose();
            AssertIssue(diagnosis, "ROOM_NOT_ON_MANAGER", "Warning", warning, "Room manager count is 1; none is on 'Manager'.",
                Id(room.gameObject), false, "Convai.InspectScene", new { includeInactive = true });
            Assert.That(diagnosis["data"].Value<bool>("readyToRun"), Is.True);
        }

        [Test]
        public void PerCharacterIssues_StayInterleavedAndSetupNextStepsStayUnique()
        {
            SetField(_character, "_characterId", "");
            Object.DestroyImmediate(_character.GetComponent<ConvaiAudioOutput>());
            ConvaiCharacter second = Character("Second", "");
            Object.DestroyImmediate(second.GetComponent<ConvaiAudioOutput>());
            second.transform.SetSiblingIndex(0);
            JToken[] issues = Diagnose()["data"]["issues"].ToArray();
            Assert.That(issues.Select(issue => (issue.Value<string>("code"), issue.Value<long>("affectedInstanceId"),
                issue["suggestedArguments"].Value<long>("targetInstanceId"))), Is.EqualTo(new[]
            {
                ("CONVERSATION_TARGET_DEFAULTED", Id(_manager.gameObject), Id(second.gameObject)),
                ("CHARACTER_ID_MISSING", Id(second.gameObject), Id(second.gameObject)),
                ("CHARACTER_AUDIO_OUTPUT_MISSING", Id(second.gameObject), Id(second.gameObject)),
                ("CHARACTER_ID_MISSING", Id(_character.gameObject), Id(_character.gameObject)),
                ("CHARACTER_AUDIO_OUTPUT_MISSING", Id(_character.gameObject), Id(_character.gameObject))
            }));
            ConvaiSceneSetupApi.ValidationReport report = ConvaiSceneSetupApi.ValidateCurrentScene();
            Assert.That(report.Findings.Where(finding => finding.Id.StartsWith("scene.character.id-missing."))
                .Select(finding => (finding.Id, finding.Locate)), Is.EqualTo(
                ConvaiObjectFind.All<ConvaiCharacter>(true).Select(character =>
                    ($"scene.character.id-missing.{character.gameObject.name}", (Object)character))));
            Assert.That(report.NextSteps.Count(step => step == "Add a Convai Character to each NPC and set its Character ID"), Is.EqualTo(1));
        }

        [Test]
        public void DuplicateIds_LocateTheSetupOriginalAndDiagnoseTheHierarchyCopy()
        {
            ConvaiCharacter second = Character("Second", CharacterId);
            second.transform.SetSiblingIndex(0);
            ConvaiCharacter[] setupOrder = ConvaiObjectFind.All<ConvaiCharacter>(true);
            ConvaiReadinessVerdict setup = ConvaiSceneReadiness.Evaluate(ConvaiReadinessScope.Setup).Verdicts
                .Single(verdict => verdict.Rule == ConvaiReadinessRule.CharacterIdDuplicate);
            Assert.That(setup.Finding.Locate, Is.SameAs(setupOrder[0]));
            Assert.That(setup.Finding.Id, Is.EqualTo($"scene.character.id-conflict.{CharacterId}"));
            Assert.That(setup.Finding.Message, Is.EqualTo(
                $"{setupOrder[0].name} and {setupOrder[1].name} both use Character ID {CharacterId}. " +
                "The SDK routes ownership, participants and audio by Character ID, so characters " +
                "sharing one collide instead of each being answered separately."));
            Assert.That(setup.NextStep, Is.EqualTo("Give each Convai Character its own Character ID from the Convai dashboard."));
            JObject diagnosis = Diagnose();
            AssertIssue(diagnosis, "CHARACTER_ID_DUPLICATE", "Error", "Multiple scene characters use the same Character ID.",
                $"{CharacterId} is assigned to Second, NPC. The SDK keys ownership, participants and audio by Character ID, so they collide rather than each being routed separately.",
                Id(_character.gameObject), false, "Convai.InspectScene", new { includeInactive = true });
            AssertIssue(diagnosis, "CONVERSATION_TARGET_DEFAULTED", "Info",
                "The conversation will start on 'Second'. Set Convai Manager > Initial Character to start on a different character.",
                "2 characters can join this room and no Initial Character is assigned.", Id(_manager.gameObject), true,
                "Convai.ConfigureCharacter", new { targetInstanceId = Id(second.gameObject), managerInstanceId = Id(_manager.gameObject), dryRun = true });
        }

        [Test]
        public void MultipleManagersWithoutARoom_SuggestNoManagerTarget()
        {
            Object.DestroyImmediate(_room);
            new GameObject("Other manager").AddComponent<ConvaiManager>();
            AssertIssue(Diagnose(), "ROOM_AUTO_ADDED", "Info",
                "Convai Manager adds a Room Manager with default settings when the scene starts. Add one now to change those settings.",
                "Room manager count is 0 and manager count is 2.", Id(_manager.gameObject), true, "Convai.ConfigureRoom",
                new { targetInstanceId = 0L, dryRun = true });
            AssertVerdict(ConvaiReadinessRule.RoomAutoAdded, ConvaiReadinessScope.Setup, "Info");
        }

        [Test]
        public void EmptySelection_TakesPrecedenceOverAnInvalidInitialCharacter()
        {
            _character.gameObject.SetActive(false);
            SetReference(_manager, "_explicitConversationTarget", _character);
            SetField(_manager, "_useCharacterConnectionSelection", true);
            var serialized = new SerializedObject(_manager);
            serialized.FindProperty("_includedCharacters").arraySize = 1;
            serialized.FindProperty("_includedCharacters").GetArrayElementAtIndex(0).objectReferenceValue = null;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            JObject diagnosis = Diagnose();
            AssertIssue(diagnosis, "CHARACTER_SELECTION_EMPTY", "Error",
                "No active characters are selected for the next room connection. Select at least one active character in the Convai Manager Inspector.",
                "The manager owns 1 characters, but its explicit room selection resolves to none.",
                Id(_manager.gameObject), false, "Convai.InspectScene", new { includeInactive = true });
            Assert.That(diagnosis["data"]["issues"].Select(issue => issue.Value<string>("code")),
                Does.Not.Contain("CONVERSATION_TARGET_INVALID"));
        }

        [Test]
        public void VisionChecks_IncludeDisabledComponentsOnInactiveChildren()
        {
            SetField(_room, "_visionContextMode", ConvaiVisionContextMode.On);
            GameObject child = new("Inactive vision");
            child.transform.SetParent(_room.transform);
            child.SetActive(false);
            child.AddComponent<ReadinessVisionPublisher>().enabled = false;
            child.AddComponent<CameraVisionFrameSource>().enabled = false;
            Assert.That(ConvaiSceneReadiness.VisionComponents(_room.gameObject), Is.EqualTo((true, true)));
            foreach (ConvaiReadinessScope scope in Enum.GetValues(typeof(ConvaiReadinessScope)))
                AssertVerdict(ConvaiReadinessRule.VisionIncomplete, scope, null);
        }

        [Test]
        public void SetupChecksEachRoomWhileDiagnosisRequiresASingleRoom()
        {
            SetField(_room, "_visionContextMode", ConvaiVisionContextMode.On);
            ConvaiRoomManager other = new GameObject("Other room").AddComponent<ConvaiRoomManager>();
            SetField(other, "_visionContextMode", ConvaiVisionContextMode.On);
            Assert.That(ConvaiSceneReadiness.Evaluate(ConvaiReadinessScope.Setup).Verdicts
                .Count(verdict => verdict.Rule == ConvaiReadinessRule.VisionIncomplete), Is.EqualTo(2));
            AssertVerdict(ConvaiReadinessRule.VisionIncomplete, ConvaiReadinessScope.Conversation, null);
            AssertVerdict(ConvaiReadinessRule.RoomDuplicate, ConvaiReadinessScope.Conversation, "Error");
        }

        private void AssertVerdict(ConvaiReadinessRule rule, ConvaiReadinessScope scope, string severity)
        {
            ConvaiReadinessVerdict[] verdicts = ConvaiSceneReadiness.Evaluate(scope).Verdicts.Where(v => v.Rule == rule).ToArray();
            if (severity == null) Assert.That(verdicts, Is.Empty, $"{rule} in {scope}");
            else
            {
                Assert.That(verdicts, Has.Length.EqualTo(1), $"{rule} in {scope}");
                Assert.That(verdicts[0].Finding.Severity.ToString(), Is.EqualTo(severity), $"{rule} in {scope}");
            }
        }

        private void Trigger(ConvaiReadinessRule rule)
        {
            switch (rule)
            {
                case ConvaiReadinessRule.CredentialsMissing: _settings.SetApiKey(""); break;
                case ConvaiReadinessRule.ManagerMissing: Object.DestroyImmediate(_manager); break;
                case ConvaiReadinessRule.ManagerDuplicate: new GameObject("Other manager").AddComponent<ConvaiManager>(); break;
                case ConvaiReadinessRule.RoomMissing: Object.DestroyImmediate(_manager.gameObject); break;
                case ConvaiReadinessRule.RoomAutoAdded: Object.DestroyImmediate(_room); break;
                case ConvaiReadinessRule.RoomNotOnManager:
                    Object.DestroyImmediate(_room);
                    new GameObject("Room").AddComponent<ConvaiRoomManager>();
                    break;
                case ConvaiReadinessRule.RoomDuplicate: new GameObject("Other room").AddComponent<ConvaiRoomManager>(); break;
                case ConvaiReadinessRule.PlayerMissing: Object.DestroyImmediate(_player); break;
                case ConvaiReadinessRule.PlayerMultiple: new GameObject("Other player").AddComponent<ConvaiPlayer>(); break;
                case ConvaiReadinessRule.CharacterMissing: Object.DestroyImmediate(_character.gameObject); break;
                case ConvaiReadinessRule.CharacterSelectionEmpty: SetField(_manager, "_useCharacterConnectionSelection", true); break;
                case ConvaiReadinessRule.ConversationTargetDefaulted: Character("Second", Guid.NewGuid().ToString()); break;
                case ConvaiReadinessRule.ConversationTargetInvalid:
                    Character("Second", Guid.NewGuid().ToString());
                    SetReference(_manager, "_explicitConversationTarget", _character);
                    _character.gameObject.SetActive(false);
                    break;
                case ConvaiReadinessRule.CharacterIdMissing: SetField(_character, "_characterId", ""); break;
                case ConvaiReadinessRule.CharacterIdInvalid: SetField(_character, "_characterId", "invalid"); break;
                case ConvaiReadinessRule.AudioOutputMissing: Object.DestroyImmediate(_character.GetComponent<ConvaiAudioOutput>()); break;
                case ConvaiReadinessRule.AudioSourceMissing:
                    Object.DestroyImmediate(_character.GetComponent<ConvaiAudioOutput>());
                    Object.DestroyImmediate(_character.GetComponent<AudioSource>());
                    break;
                case ConvaiReadinessRule.CharacterIdDuplicate: Character("Second", CharacterId); break;
                case ConvaiReadinessRule.SingleActiveCharacter: Character("Second", Guid.NewGuid().ToString()).gameObject.SetActive(false); break;
                case ConvaiReadinessRule.VisionIncomplete: SetField(_room, "_visionContextMode", ConvaiVisionContextMode.On); break;
                default: throw new ArgumentOutOfRangeException(nameof(rule));
            }
        }

        private static ConvaiCharacter Character(string name, string id)
        {
            ConvaiCharacter character = new GameObject(name).AddComponent<ConvaiCharacter>();
            character.gameObject.AddComponent<ConvaiAudioOutput>();
            SetField(character, "_characterId", id);
            return character;
        }

        private static void SetReference(Object target, string field, Object value)
        {
            var serialized = new SerializedObject(target);
            serialized.FindProperty(field).objectReferenceValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void SetField(object target, string field, object value) =>
            target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
        private static string Cell((string Id, ConvaiModuleFindingSeverity Severity)? value) =>
            value.HasValue ? $"{value.Value.Severity} {value.Value.Id}" : "not reported";
        private static long Id(Object value) => ConvaiMcpEntityRef.ToToolId(value);
        private static JObject Diagnose() => JObject.FromObject(ConvaiMcpTools.DiagnoseConversation(new ConvaiDiagnoseConversationRequest()));
        private static JObject Validate() => JObject.FromObject(ConvaiMcpTools.ValidateSetup(new ConvaiValidationRequest { Scope = ConvaiValidationScope.Scene }));
        private static void AssertIssue(JObject diagnosis, string code, string severity, string message, string evidence,
            long affectedInstanceId, bool autoFixable, string suggestedTool, object suggestedArguments)
        {
            JToken issue = diagnosis["data"]["issues"].Single(value => value.Value<string>("code") == code);
            Assert.That(JToken.DeepEquals(issue, JObject.FromObject(new
                { code, severity, message, evidence, affectedInstanceId, autoFixable, suggestedTool, suggestedArguments })), Is.True, issue.ToString());
        }
    }
    public sealed class ReadinessVisionPublisher : MonoBehaviour, IVisionPublisher
    {
        public string VideoTrackName => "test";
        public IVisionFrameSource FrameSource => null;
    }
}
