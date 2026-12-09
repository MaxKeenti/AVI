using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Convai.Editor.Actions;
using Convai.Editor.AI;
using Convai.Runtime;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Context;
using Convai.Shared.Compatibility;
using Convai.Domain.Types;
using Newtonsoft.Json.Linq;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.AI
{
    public sealed class ConvaiMcpAuthoringTests
    {
        private const string CharacterId = "69090ea4-0c5e-11f1-9d63-42010a7be02c";
        private ConvaiMcpSceneFixture _sceneFixture;

        /// <summary>The scene this test owns, opened and put back by the fixture.</summary>
        private Scene TestScene => _sceneFixture.TestScene;
        private string _temporaryTestScenePath;
        private QuietConsole _quiet;

        [SetUp]
        public void SetUp()
        {
            _sceneFixture = ConvaiMcpSceneFixture.Begin();
            // Characters built before a ConvaiManager exists warn from OnValidate by design.
            _quiet = QuietConsole.HideWarnings();
        }

        [TearDown]
        public void TearDown()
        {
            _quiet?.Dispose();
            _sceneFixture.End();

            if (!string.IsNullOrEmpty(_temporaryTestScenePath))
            {
                AssetDatabase.DeleteAsset(_temporaryTestScenePath);
                _temporaryTestScenePath = null;
            }

            TestAssetSandbox.Clear(nameof(ConvaiMcpAuthoringTests));
        }

        [Test]
        public void SetupConversationScene_DryRunDoesNotMutateEmptyScene()
        {
            JObject response = Json(ConvaiMcpTools.SetupConversationScene(
                new ConvaiSetupConversationSceneRequest
                {
                    CharacterId = CharacterId,
                    DryRun = true
                }));

            Assert.That(response.Value<bool>("success"), Is.True);
            Assert.That(response["data"]?.Value<bool>("dryRun"), Is.True);
            Assert.That(TestScene.GetRootGameObjects(), Is.Empty);
            Assert.That(response["data"]?["changes"]?.Values<string>(),
                Does.Contain("Create standalone Convai Player with ConvaiPlayer."));
        }

        [Test]
        public void SetupConversationScene_ApplyCreatesRunnableFoundationAndIsIdempotent()
        {
            var request = new ConvaiSetupConversationSceneRequest
            {
                CharacterId = CharacterId,
                DryRun = false
            };

            JObject first = Json(ConvaiMcpTools.SetupConversationScene(request));
            JObject second = Json(ConvaiMcpTools.SetupConversationScene(request));

            Assert.That(first.Value<bool>("success"), Is.True);
            Assert.That(TestScene.GetRootGameObjects().Count(root => root.name == "[Convai Manager]"), Is.EqualTo(1));
            Assert.That(TestScene.GetRootGameObjects().Count(root => root.name == "Convai Player"), Is.EqualTo(1));
            Assert.That(TestScene.GetRootGameObjects().Count(root => root.name == "Convai Character"), Is.EqualTo(1));
            Assert.That(ConvaiObjectFind.All<ConvaiManager>(FindObjectsInactive.Include).Count(item => item.gameObject.scene == TestScene), Is.EqualTo(1));
            Assert.That(ConvaiObjectFind.All<ConvaiRoomManager>(FindObjectsInactive.Include).Count(item => item.gameObject.scene == TestScene), Is.EqualTo(1));
            Assert.That(ConvaiObjectFind.All<ConvaiPlayer>(FindObjectsInactive.Include).Count(item => item.gameObject.scene == TestScene), Is.EqualTo(1));
            ConvaiCharacter character = ConvaiObjectFind.All<ConvaiCharacter>(FindObjectsInactive.Include)
                .Single(item => item.gameObject.scene == TestScene);
            Assert.That(character.GetComponent<AudioSource>(), Is.Not.Null);
            Assert.That(character.GetComponent<ConvaiAudioOutput>(), Is.Not.Null);
            Assert.That(character.CharacterId, Is.EqualTo(request.CharacterId));
            Assert.That(second["data"]?["changes"]?.Count(), Is.EqualTo(0));
        }

        [Test]
        public void ConfigureCharacter_MissingIdAuthorsComponentsButReportsIncomplete()
        {
            GameObject managerObject = new("[Convai Manager]");
            managerObject.AddComponent<ConvaiManager>();
            GameObject characterObject = new("NPC");

            JObject response = Json(ConvaiMcpTools.ConfigureCharacter(new ConvaiConfigureCharacterRequest
            {
                TargetInstanceId = Id(characterObject),
                ManagerInstanceId = Id(managerObject),
                CharacterName = "NPC",
                DryRun = false
            }));

            Assert.That(response.Value<bool>("success"), Is.True);
            Assert.That(response["data"]?.Value<bool>("complete"), Is.False);
            Assert.That(response["data"]?["requiredInputs"]?.Values<string>(), Does.Contain("characterId"));
            Assert.That(characterObject.GetComponent<ConvaiCharacter>(), Is.Not.Null);
            Assert.That(characterObject.GetComponent<ConvaiAudioOutput>(), Is.Not.Null);
        }

        [Test]
        public void ConfigureCharacter_InvalidIdFailsWithoutMutation()
        {
            GameObject target = new("NPC");

            JObject response = Json(ConvaiMcpTools.ConfigureCharacter(new ConvaiConfigureCharacterRequest
            {
                TargetInstanceId = Id(target),
                CharacterId = "not-a-character-id",
                DryRun = false
            }));

            Assert.That(response.Value<bool>("success"), Is.False);
            Assert.That(target.GetComponent<ConvaiCharacter>(), Is.Null);
        }

        [Test]
        public void ConfigureActions_DryRunApplyAndRepeatStayConsistent()
        {
            GameObject target = new("NPC");
            target.AddComponent<ConvaiCharacter>();
            var request = new ConvaiConfigureActionsRequest
            {
                CharacterInstanceId = Id(target),
                Definitions = new[]
                {
                    new ConvaiActionDefinitionDto { Name = "Wave", Description = "Wave to the player" }
                },
                DryRun = true
            };

            JObject preview = Json(ConvaiMcpTools.ConfigureActions(request));
            Assert.That(preview.Value<bool>("success"), Is.True);
            Assert.That(preview["data"]?.Value<bool>("complete"), Is.False);
            Assert.That(preview["data"]?["blockers"]?.Values<string>().Single(), Does.Contain("Wave"));
            Assert.That(target.GetComponent<ConvaiActionConfigSource>(), Is.Null);

            request.DryRun = false;
            JObject applied = Json(ConvaiMcpTools.ConfigureActions(request));
            JObject repeated = Json(ConvaiMcpTools.ConfigureActions(request));

            Assert.That(applied.Value<bool>("success"), Is.True);
            Assert.That(target.GetComponent<ConvaiActionConfigSource>(), Is.Not.Null);
            Assert.That(target.GetComponent<ConvaiActionDispatcher>(), Is.Not.Null);
            Assert.That(target.GetComponents<ConvaiUnityEventActionExecutor>(), Has.Length.EqualTo(1));
            Assert.That(repeated["data"]?["changes"]?.Count(), Is.EqualTo(0));
            Assert.That(target.GetComponents<ConvaiUnityEventActionExecutor>(), Has.Length.EqualTo(1));
        }

        [Test]
        public void ConfigureActions_EnabledWritesApplyAndOmissionLeavesTheFlagUnchanged()
        {
            GameObject target = new("NPC");
            target.AddComponent<ConvaiCharacter>();
            var request = new ConvaiConfigureActionsRequest
            {
                CharacterInstanceId = Id(target),
                Definitions = new[]
                {
                    new ConvaiActionDefinitionDto { Name = "Wave", Description = "Wave to the player", Enabled = false }
                },
                DryRun = false
            };

            JObject disabledResponse = Json(ConvaiMcpTools.ConfigureActions(request));
            ConvaiActionConfigSource source = target.GetComponent<ConvaiActionConfigSource>();

            Assert.That(disabledResponse.Value<bool>("success"), Is.True);
            Assert.That(source.Definitions.Single().Enabled, Is.False);

            // Omitting enabled must be a no-op on the authored flag: the repeat reports no changes.
            request.Definitions[0].Enabled = null;
            JObject omitted = Json(ConvaiMcpTools.ConfigureActions(request));
            Assert.That(omitted["data"]?["changes"]?.Count(), Is.EqualTo(0));
            Assert.That(source.Definitions.Single().Enabled, Is.False);

            request.Definitions[0].Enabled = true;
            JObject reEnabled = Json(ConvaiMcpTools.ConfigureActions(request));
            Assert.That(reEnabled.Value<bool>("success"), Is.True);
            Assert.That(source.Definitions.Single().Enabled, Is.True);
        }

        [Test]
        public void ConfigureActions_WritesOptionalSettingsAndNewActionsStartFromDefaults()
        {
            GameObject target = new("NPC");
            target.AddComponent<ConvaiCharacter>();
            var request = new ConvaiConfigureActionsRequest
            {
                CharacterInstanceId = Id(target),
                Definitions = new[]
                {
                    new ConvaiActionDefinitionDto
                    {
                        Name = "Read Gauge",
                        Enabled = false,
                        Category = "  Counter ",
                        FailurePolicy = ConvaiActionFailurePolicyOverride.StopBatch,
                        AnswerDelivery = ConvaiActionAnswerDelivery.TellThePlayer
                    }
                },
                DryRun = false
            };
            Json(ConvaiMcpTools.ConfigureActions(request));

            request.Definitions = new[] { new ConvaiActionDefinitionDto { Name = "Nod" } };
            Json(ConvaiMcpTools.ConfigureActions(request));

            ConvaiActionConfigSource source = target.GetComponent<ConvaiActionConfigSource>();
            ConvaiActionDefinition gauge = source.Definitions.Single(item => item.ActionName == "Read Gauge");
            Assert.That(gauge.Enabled, Is.False);
            Assert.That(gauge.Category, Is.EqualTo("Counter"));
            Assert.That(gauge.FailurePolicyOverride, Is.EqualTo(ConvaiActionFailurePolicyOverride.StopBatch));
            Assert.That(gauge.AnswerDelivery, Is.EqualTo(ConvaiActionAnswerDelivery.TellThePlayer));
            ConvaiActionDefinition nod = source.Definitions.Single(item => item.ActionName == "Nod");
            Assert.That(nod.Enabled, Is.True);
            Assert.That(nod.Category, Is.Empty);
            Assert.That(nod.FailurePolicyOverride, Is.EqualTo(ConvaiActionFailurePolicyOverride.UseDispatcherDefault));
            Assert.That(nod.AnswerDelivery, Is.EqualTo(ConvaiActionAnswerDelivery.UseCharacterSetting));
        }

        [Test]
        public void SimulateAction_OutsidePlayMode_AnswersFromTheIngressRead()
        {
            GameObject target = new("NPC");
            target.AddComponent<ConvaiCharacter>();
            Json(ConvaiMcpTools.ConfigureActions(new ConvaiConfigureActionsRequest
            {
                CharacterInstanceId = Id(target),
                Definitions = new[]
                {
                    new ConvaiActionDefinitionDto
                    {
                        Name = "Set Volume",
                        Description = "Change the music volume",
                        Parameters = new List<ConvaiActionParameterDto>
                        {
                            new()
                            {
                                Name = "level",
                                Type = ConvaiActionParameterType.Choice,
                                Choices = new List<string> { "low", "high" }
                            }
                        }
                    }
                },
                DryRun = false
            }));

            JObject Simulate(string actionName, string parameter, string value) =>
                Json(ConvaiMcpTools.SimulateAction(new ConvaiSimulateActionRequest
                {
                    CharacterInstanceId = Id(target),
                    ActionName = actionName,
                    Parameters = new System.Collections.Generic.Dictionary<string, string> { [parameter] = value }
                }).GetAwaiter().GetResult());

            JObject valid = Simulate("Set Volume", "level", "high");
            Assert.That(valid.Value<bool>("success"), Is.True, valid.ToString());
            Assert.That(valid["data"]?.Value<bool>("valid"), Is.True);
            Assert.That(valid["data"]?.Value<bool>("requiresPlayMode"), Is.True);
            Assert.That(valid["data"]?.Value<bool>("executed"), Is.False);

            JObject outsideChoices = Simulate("Set Volume", "level", "loud");
            Assert.That(outsideChoices.Value<bool>("success"), Is.False);
            Assert.That(outsideChoices["data"]?.Value<string>("code"), Is.EqualTo("INVALID_PARAMETERS"));

            JObject unknownParameter = Simulate("Set Volume", "speed", "fast");
            Assert.That(unknownParameter["data"]?.Value<string>("code"), Is.EqualTo("INVALID_PARAMETERS"));

            JObject unknownAction = Simulate("Dance", "level", "high");
            Assert.That(unknownAction["data"]?.Value<string>("code"), Is.EqualTo("ACTION_NOT_FOUND"));
        }

        [Test]
        public void DiagnoseActions_ReportsPerActionEnabledState()
        {
            GameObject target = new("NPC");
            target.AddComponent<ConvaiCharacter>();
            Json(ConvaiMcpTools.ConfigureActions(new ConvaiConfigureActionsRequest
            {
                CharacterInstanceId = Id(target),
                Definitions = new[]
                {
                    new ConvaiActionDefinitionDto { Name = "Wave", Description = "Wave to the player", Enabled = false },
                    new ConvaiActionDefinitionDto { Name = "Nod", Description = "Nod once", Enabled = true }
                },
                DryRun = false
            }));

            JObject response = Json(ConvaiMcpTools.DiagnoseActions(new ConvaiDiagnoseActionsRequest
            {
                CharacterInstanceId = Id(target)
            }));

            Assert.That(response.Value<bool>("success"), Is.True);
            JToken actions = response["data"]?["configuration"]?["actions"];
            Assert.That(actions, Is.Not.Null);
            JToken wave = actions.Single(item => item.Value<string>("name") == "Wave");
            JToken nod = actions.Single(item => item.Value<string>("name") == "Nod");
            Assert.That(wave.Value<bool>("enabled"), Is.False);
            Assert.That(nod.Value<bool>("enabled"), Is.True);
            Assert.That(response["data"]?["configuration"]?["actionSets"], Is.Null);
        }

        [Test]
        public void DiagnoseActions_MissingDispatcherIsOneWarning()
        {
            GameObject target = new("NPC");
            target.AddComponent<ConvaiCharacter>();
            target.AddComponent<ConvaiActionConfigSource>();

            JObject response = Json(ConvaiMcpTools.DiagnoseActions(new ConvaiDiagnoseActionsRequest
            {
                CharacterInstanceId = Id(target)
            }));

            Assert.That(response.Value<bool>("success"), Is.True);
            Assert.That(response["data"]?.Value<bool>("ready"), Is.False);
            Assert.That(IssueCodes(response).Count(code => code.Contains("dispatcher") || code.Contains("running-actions")),
                Is.EqualTo(1));
            Assert.That(IssueSeverity(response, "convai.actions.dispatcher.missing"), Is.EqualTo("Warning"));
        }

        [Test]
        public void DiagnoseActions_DispatcherOnChildCharacterDoesNotCountForParent()
        {
            GameObject parent = new("NPC");
            parent.AddComponent<ConvaiCharacter>();
            parent.AddComponent<ConvaiActionConfigSource>();
            GameObject child = new("Companion");
            child.transform.SetParent(parent.transform);
            child.AddComponent<ConvaiCharacter>();
            child.AddComponent<ConvaiActionDispatcher>();

            JObject response = Json(ConvaiMcpTools.DiagnoseActions(new ConvaiDiagnoseActionsRequest
            {
                CharacterInstanceId = Id(parent)
            }));

            Assert.That(IssueCodes(response), Does.Contain("convai.actions.dispatcher.missing"));
            Assert.That(response["data"]?["configuration"]?.Value<bool>("dispatcherPresent"), Is.False);
        }

        [Test]
        public void DiagnoseActions_UnwiredPlaceholderIsAWarningOnThePlaceholder()
        {
            GameObject target = new("NPC");
            target.AddComponent<ConvaiCharacter>();
            Json(ConvaiMcpTools.ConfigureActions(new ConvaiConfigureActionsRequest
            {
                CharacterInstanceId = Id(target),
                Definitions = new[]
                {
                    new ConvaiActionDefinitionDto { Name = "Wave", Description = "Wave to the player" }
                },
                DryRun = false
            }));
            ConvaiUnityEventActionExecutor placeholder = target.GetComponentInChildren<ConvaiUnityEventActionExecutor>(true);

            JObject response = Json(ConvaiMcpTools.DiagnoseActions(new ConvaiDiagnoseActionsRequest
            {
                CharacterInstanceId = Id(target)
            }));

            JToken issue = response["data"]?["issues"]?
                .SingleOrDefault(item => item.Value<string>("code").StartsWith("convai.actions.behavior.unwired.", StringComparison.Ordinal));
            Assert.That(issue, Is.Not.Null);
            Assert.That(issue.Value<string>("severity"), Is.EqualTo("Warning"));
            Assert.That(issue.Value<long>("affectedInstanceId"), Is.EqualTo(Id(placeholder)));
            Assert.That(response["data"]?.Value<bool>("ready"), Is.False);
        }

        [Test]
        public void ConfigureActions_InvalidExecutorFailsBeforeMutation()
        {
            GameObject target = new("NPC");
            ConvaiCharacter character = target.AddComponent<ConvaiCharacter>();
            var request = new ConvaiConfigureActionsRequest
            {
                CharacterInstanceId = Id(target),
                Definitions = new[]
                {
                    new ConvaiActionDefinitionDto
                    {
                        Name = "Wave",
                        ExecutorInstanceId = Id(character)
                    }
                },
                DryRun = false
            };

            JObject response = Json(ConvaiMcpTools.ConfigureActions(request));

            Assert.That(response.Value<bool>("success"), Is.False);
            Assert.That(target.GetComponent<ConvaiActionConfigSource>(), Is.Null);
            Assert.That(target.GetComponent<ConvaiActionDispatcher>(), Is.Null);
            Assert.That(target.GetComponent<ConvaiUnityEventActionExecutor>(), Is.Null);
        }

        [Test]
        public void ConfigureTranscripts_ApplyIsIdempotent()
        {
            GameObject target = new("[Convai Manager]");
            target.AddComponent<ConvaiManager>();
            var request = new ConvaiConfigureTranscriptsRequest
            {
                ManagerInstanceId = Id(target),
                HostInstanceId = Id(target),
                Mode = ConvaiTranscriptToolMode.EventRelay,
                DryRun = false
            };

            JObject applied = Json(ConvaiMcpTools.ConfigureTranscripts(request));
            JObject repeated = Json(ConvaiMcpTools.ConfigureTranscripts(request));

            Assert.That(applied.Value<bool>("success"), Is.True);
            Assert.That(target.GetComponents<Convai.Runtime.Events.ConvaiTranscriptEventRelay>(), Has.Length.EqualTo(1));
            Assert.That(repeated["data"]?["changes"]?.Count(), Is.EqualTo(0));
        }

        [Test]
        public void ConfigureTranscripts_EveryAdvertisedModeProducesDryRunChanges()
        {
            GameObject target = new("[Convai Manager]");
            target.AddComponent<ConvaiManager>();

            foreach (ConvaiTranscriptToolMode mode in Enum.GetValues(typeof(ConvaiTranscriptToolMode)))
            {
                JObject response = Json(ConvaiMcpTools.ConfigureTranscripts(
                    new ConvaiConfigureTranscriptsRequest
                    {
                        ManagerInstanceId = Id(target),
                        HostInstanceId = Id(target),
                        Mode = mode,
                        DryRun = true
                    }));

                Assert.That(response.Value<bool>("success"), Is.True, $"{mode} should have a handler.");
                Assert.That(response["data"]?.Value<bool>("dryRun"), Is.True, $"{mode} should produce a dry-run plan.");
                Assert.That(response["data"]?["changes"]?.Count(), Is.GreaterThan(0),
                    $"{mode} should produce at least one planned change.");
            }
        }

        [Test]
        public void ConfigureRoom_DryRunApplyIdempotencyUndoAndNoSave()
        {
            GameObject target = new("Room");
            var request = new ConvaiConfigureRoomRequest
            {
                TargetInstanceId = Id(target),
                PushToTalkKey = "T",
                DryRun = true
            };

            JObject preview = Json(ConvaiMcpTools.ConfigureRoom(request));
            Assert.That(preview.Value<bool>("success"), Is.True);
            Assert.That(target.GetComponent<ConvaiManager>(), Is.Null);
            Assert.That(target.GetComponent<ConvaiRoomManager>(), Is.Null);

            request.DryRun = false;
            JObject applied = Json(ConvaiMcpTools.ConfigureRoom(request));
            JObject repeated = Json(ConvaiMcpTools.ConfigureRoom(request));
            ConvaiRoomManager room = target.GetComponent<ConvaiRoomManager>();

            Assert.That(applied.Value<bool>("success"), Is.True);
            Assert.That(target.GetComponent<ConvaiManager>(), Is.Not.Null);
            Assert.That(room, Is.Not.Null);
            Assert.That(room.PushToTalkKey, Is.EqualTo(KeyCode.T));
            Assert.That(repeated["data"]?["changes"]?.Count(), Is.EqualTo(0));
            Assert.That(TestScene.path, Is.Empty);
            Assert.That(applied["data"]?.Value<bool>("sceneSaved"), Is.False);

            Undo.PerformUndo();
            Assert.That(target.GetComponent<ConvaiManager>(), Is.Null);
            Assert.That(target.GetComponent<ConvaiRoomManager>(), Is.Null);
        }

        // UNITY-2527 / #346: updating a room used to reset echo cancellation, client barge-in and the
        // rest of the microphone and interruption options to their defaults.
        [TestCase(true)]
        [TestCase(false)]
        public void ConfigureRoom_UpdateChangesOnlyTheSettingsItNames(bool echoCancellation)
        {
            GameObject target = new("Room");
            JObject created = Json(ConvaiMcpTools.ConfigureRoom(new ConvaiConfigureRoomRequest
            {
                TargetInstanceId = Id(target),
                VisionMode = ConvaiVisionContextMode.Off,
                InputMode = ConversationInputMode.PushToTalk,
                ConnectOnStart = false,
                ServerEndpoint = ConvaiServerEndpoint.RoomSession,
                PushToTalkKey = "K",
                DryRun = false
            }));
            Assert.That(created.Value<bool>("success"), Is.True);
            ConvaiRoomManager room = target.GetComponent<ConvaiRoomManager>();
            // What a developer sets on the room inspector; the tool has no parameters for these.
            SetField(room, "_turnTakingOptions", CustomTurnTaking(echoCancellation, ConversationInputMode.PushToTalk));

            JObject emptyUpdate = Json(ConvaiMcpTools.ConfigureRoom(new ConvaiConfigureRoomRequest
            {
                TargetInstanceId = Id(target),
                DryRun = false
            }));
            JObject connectOnStart = Json(ConvaiMcpTools.ConfigureRoom(new ConvaiConfigureRoomRequest
            {
                TargetInstanceId = Id(target),
                ConnectOnStart = true,
                DryRun = false
            }));

            Assert.That(emptyUpdate.Value<bool>("success"), Is.True);
            Assert.That(emptyUpdate["data"]?["changes"]?.Count(), Is.EqualTo(0));
            Assert.That(connectOnStart.Value<bool>("success"), Is.True);
            Assert.That(connectOnStart["data"]?["changes"]?.Values<string>(),
                Is.EqualTo(new[] { "Set inline room connectOnStart=True." }));
            Assert.That(room.ConnectOnStart, Is.True);
            Assert.That(room.EffectiveConnectionType, Is.EqualTo(ConvaiConnectionType.Audio));
            Assert.That(room.EffectiveVisionContextMode, Is.EqualTo(ConvaiVisionContextMode.Off));
            Assert.That(room.ServerEndpoint, Is.EqualTo(ConvaiServerEndpoint.RoomSession));
            Assert.That(room.PushToTalkKey, Is.EqualTo(KeyCode.K));
            TurnTakingOptions kept = room.EffectiveTurnTakingOptions;
            Assert.That(kept.LocalAudioPolicy.EnableAcousticEchoCancellation, Is.EqualTo(echoCancellation));
            Assert.That(kept.BargeIn.ClientDetection, Is.EqualTo(ClientBargeInMode.Silero));
            Assert.That(JsonUtility.ToJson(kept), Is.EqualTo(JsonUtility.ToJson(
                CustomTurnTaking(echoCancellation, ConversationInputMode.PushToTalk))));

            JObject handsFree = Json(ConvaiMcpTools.ConfigureRoom(new ConvaiConfigureRoomRequest
            {
                TargetInstanceId = Id(target),
                InputMode = ConversationInputMode.HandsFree,
                DryRun = false
            }));

            Assert.That(handsFree.Value<bool>("success"), Is.True);
            Assert.That(JsonUtility.ToJson(room.EffectiveTurnTakingOptions), Is.EqualTo(JsonUtility.ToJson(
                CustomTurnTaking(echoCancellation, ConversationInputMode.HandsFree))));
            Assert.That(room.PushToTalkKey, Is.EqualTo(KeyCode.K));
        }

        [Test]
        public void ConfigureRoom_NewRoomStartsFromRoomManagerDefaults()
        {
            GameObject target = new("Room");

            JObject applied = Json(ConvaiMcpTools.ConfigureRoom(new ConvaiConfigureRoomRequest
            {
                TargetInstanceId = Id(target),
                InputMode = ConversationInputMode.PushToTalk,
                DryRun = false
            }));
            ConvaiRoomManager room = target.GetComponent<ConvaiRoomManager>();

            Assert.That(applied.Value<bool>("success"), Is.True);
            Assert.That(room.EffectiveConnectionType, Is.EqualTo(ConvaiConnectionType.Audio));
            Assert.That(room.ConnectOnStart, Is.True);
            Assert.That(room.ServerEndpoint, Is.EqualTo(ConvaiServerEndpoint.Connect));
            Assert.That(room.EffectiveVisionContextMode, Is.EqualTo(ConvaiVisionContextMode.Off));
            Assert.That(room.PushToTalkKey, Is.EqualTo(KeyCode.T));
            Assert.That(JsonUtility.ToJson(room.EffectiveTurnTakingOptions),
                Is.EqualTo(JsonUtility.ToJson(TurnTakingOptions.CreatePushToTalkDefault())));
        }

        [TestCase(ConvaiVisionContextMode.Off, true)]
        [TestCase(ConvaiVisionContextMode.On, false)]
        public void VisionMode_DecidesWhetherAuthoringNeedsACamera(ConvaiVisionContextMode visionMode, bool succeeds)
        {
            var host = new GameObject("[Convai Manager]");
            var room = host.AddComponent<ConvaiRoomManager>();
            var settings = new SerializedObject(room);
            settings.FindProperty("_visionContextMode").intValue = (int)visionMode;
            settings.ApplyModifiedPropertiesWithoutUndo();

            JObject response = Json(ConvaiMcpTools.ConfigureRoom(new ConvaiConfigureRoomRequest
            {
                TargetInstanceId = Id(host), DryRun = false
            }));

            Assert.That(response.Value<bool>("success"), Is.EqualTo(succeeds), response.ToString());
            if (!succeeds)
                Assert.That(response.ToString(), Does.Contain("VISION_COMPONENTS_REQUIRED"));
        }

        [Test]
        public void ConfigurePlayer_DryRunApplyIdempotencyUndoAndLeavesCameraAlone()
        {
            GameObject managerObject = new("[Convai Manager]");
            ConvaiManager manager = managerObject.AddComponent<ConvaiManager>();
            GameObject target = new("Player Target");
            GameObject cameraObject = new("Main Camera");
            cameraObject.AddComponent<Camera>();
            var request = new ConvaiConfigurePlayerRequest
            {
                TargetInstanceId = Id(target),
                ManagerInstanceId = Id(managerObject),
                PlayerName = "Player",
                DryRun = true
            };

            Assert.That(Json(ConvaiMcpTools.ConfigurePlayer(request)).Value<bool>("success"), Is.True);
            Assert.That(target.GetComponent<ConvaiPlayer>(), Is.Null);

            request.DryRun = false;
            JObject applied = Json(ConvaiMcpTools.ConfigurePlayer(request));
            JObject repeated = Json(ConvaiMcpTools.ConfigurePlayer(request));
            ConvaiPlayer player = target.GetComponent<ConvaiPlayer>();

            Assert.That(applied.Value<bool>("success"), Is.True);
            Assert.That(player, Is.Not.Null);
            Assert.That(ReadReference(manager, "_explicitPlayer"), Is.EqualTo(player));
            Assert.That(cameraObject.GetComponent<ConvaiPlayer>(), Is.Null);
            Assert.That(repeated["data"]?["changes"]?.Count(), Is.EqualTo(0));

            Undo.PerformUndo();
            Assert.That(target.GetComponent<ConvaiPlayer>(), Is.Null);
            Assert.That(ReadReference(manager, "_explicitPlayer"), Is.Null);
        }

        [Test]
        public void ConfigurePlayer_RenameWithoutIdKeepsThePlayerIdAndAnExplicitIdReplacesIt()
        {
            GameObject managerObject = new("[Convai Manager]");
            managerObject.AddComponent<ConvaiManager>();
            GameObject target = new("Player Target");
            ConvaiPlayer player = target.AddComponent<ConvaiPlayer>();
            player.Configure("Ada", "player-ada");
            var rename = new ConvaiConfigurePlayerRequest
            {
                TargetInstanceId = Id(target), ManagerInstanceId = Id(managerObject), PlayerName = "Grace",
                DryRun = false
            };

            JObject renamed = Json(ConvaiMcpTools.ConfigurePlayer(rename));
            JObject repeated = Json(ConvaiMcpTools.ConfigurePlayer(rename));

            Assert.That(renamed.Value<bool>("success"), Is.True);
            Assert.That(player.PlayerName, Is.EqualTo("Grace"));
            Assert.That(player.PlayerId, Is.EqualTo("player-ada"));
            Assert.That(repeated["data"]?["changes"]?.Count(), Is.EqualTo(0));

            rename.PlayerId = "player-grace";
            Assert.That(Json(ConvaiMcpTools.ConfigurePlayer(rename)).Value<bool>("success"), Is.True);
            Assert.That(player.PlayerId, Is.EqualTo("player-grace"));
        }

        [Test]
        public void ConfigurePlayer_NewPlayerUnderTheDefaultNameKeepsItsIdThroughARename()
        {
            GameObject managerObject = new("[Convai Manager]");
            managerObject.AddComponent<ConvaiManager>();
            GameObject target = new("Player Target");
            var request = new ConvaiConfigurePlayerRequest
            {
                TargetInstanceId = Id(target), ManagerInstanceId = Id(managerObject), PlayerName = "Player",
                DryRun = false
            };

            Assert.That(Json(ConvaiMcpTools.ConfigurePlayer(request)).Value<bool>("success"), Is.True);
            ConvaiPlayer player = target.GetComponent<ConvaiPlayer>();
            Assert.That(new SerializedObject(player).FindProperty("_playerId").stringValue, Is.EqualTo("Player"));

            request.PlayerName = "Ada";
            Assert.That(Json(ConvaiMcpTools.ConfigurePlayer(request)).Value<bool>("success"), Is.True);
            Assert.That(player.PlayerName, Is.EqualTo("Ada"));
            Assert.That(new SerializedObject(player).FindProperty("_playerId").stringValue, Is.EqualTo("Player"));
        }

        [Test]
        public void ConfigureCharacter_DryRunApplyIdempotencyUndoAndOwnership()
        {
            GameObject managerObject = new("[Convai Manager]");
            ConvaiManager manager = managerObject.AddComponent<ConvaiManager>();
            GameObject target = new("NPC");
            var request = new ConvaiConfigureCharacterRequest
            {
                TargetInstanceId = Id(target),
                ManagerInstanceId = Id(managerObject),
                CharacterId = CharacterId,
                CharacterName = "NPC",
                DryRun = true
            };

            Assert.That(Json(ConvaiMcpTools.ConfigureCharacter(request)).Value<bool>("success"), Is.True);
            Assert.That(target.GetComponent<ConvaiCharacter>(), Is.Null);

            request.DryRun = false;
            JObject applied = Json(ConvaiMcpTools.ConfigureCharacter(request));
            JObject repeated = Json(ConvaiMcpTools.ConfigureCharacter(request));
            ConvaiCharacter character = target.GetComponent<ConvaiCharacter>();

            Assert.That(applied.Value<bool>("success"), Is.True);
            Assert.That(character, Is.Not.Null);
            Assert.That(target.GetComponent<AudioSource>(), Is.Not.Null);
            Assert.That(target.GetComponent<ConvaiAudioOutput>(), Is.Not.Null);
            Assert.That(ReadReference(manager, "_explicitConversationTarget"), Is.EqualTo(character));
            Assert.That(repeated["data"]?["changes"]?.Count(), Is.EqualTo(0));

            Undo.PerformUndo();
            Assert.That(target.GetComponent<ConvaiCharacter>(), Is.Null);
            Assert.That(target.GetComponent<ConvaiAudioOutput>(), Is.Null);
            Assert.That(ReadReference(manager, "_explicitConversationTarget"), Is.Null);
        }

        [Test]
        public void ConfigureCharacter_AddsTheCharacterToAnExplicitConnectionSelection()
        {
            GameObject managerObject = new("[Convai Manager]");
            ConvaiManager manager = managerObject.AddComponent<ConvaiManager>();
            manager.SetCharactersToConnect(new ConvaiCharacter[0]);
            GameObject target = new("NPC");
            var request = new ConvaiConfigureCharacterRequest
            {
                TargetInstanceId = Id(target),
                ManagerInstanceId = Id(managerObject),
                CharacterId = CharacterId,
                CharacterName = "NPC",
                DryRun = false
            };

            Assert.That(Json(ConvaiMcpTools.ConfigureCharacter(request)).Value<bool>("success"), Is.True);
            JObject repeated = Json(ConvaiMcpTools.ConfigureCharacter(request));
            ConvaiCharacter character = target.GetComponent<ConvaiCharacter>();

            Assert.That(manager.UsesCharacterConnectionSelection, Is.True);
            Assert.That(manager.CharactersToConnect, Is.EqualTo(new[] { character }));
            Assert.That(ReadReference(manager, "_explicitConversationTarget"), Is.EqualTo(character));
            Assert.That(repeated["data"]?["changes"]?.Count(), Is.EqualTo(0));
        }

        [Test]
        public void MutatorRejectsTargetFromNonActiveSceneBeforeMutation()
        {
            GameObject target = new("Wrong Scene Target");

            // A second scene that is not the active one. The test's own scene is saved first
            // because Unity refuses to create any additive scene while an untitled one is loaded
            // (see ConvaiMcpSceneFixture). This used to borrow whatever scene the developer had
            // open when there was one, so the test exercised a different path for them than in CI.
            _temporaryTestScenePath = AssetDatabase.GenerateUniqueAssetPath(
                TestAssetSandbox.Path(nameof(ConvaiMcpAuthoringTests), "ActiveTest.unity"));
            Assert.That(EditorSceneManager.SaveScene(TestScene, _temporaryTestScenePath), Is.True);
            Scene wrongScene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);

            try
            {
                SceneManager.MoveGameObjectToScene(target, wrongScene);
                SceneManager.SetActiveScene(TestScene);

                JObject response = Json(ConvaiMcpTools.ConfigureRoom(new ConvaiConfigureRoomRequest
                {
                    TargetInstanceId = Id(target),
                    DryRun = false
                }));

                Assert.That(response.Value<bool>("success"), Is.False);
                Assert.That(response.Value<string>("message"), Does.Contain("active scene"));
                Assert.That(target.GetComponent<ConvaiManager>(), Is.Null);
            }
            finally
            {
                if (target != null) Object.DestroyImmediate(target);
                if (wrongScene.IsValid() && wrongScene.isLoaded)
                    EditorSceneManager.CloseScene(wrongScene, true);
            }
        }

        [Test]
        public void ConfigureCharacter_InvalidCharacterIdFailsBeforeMutation()
        {
            GameObject managerObject = new("[Convai Manager]");
            managerObject.AddComponent<ConvaiManager>();
            GameObject invalidTarget = new("Invalid NPC");

            JObject invalidResponse = Json(ConvaiMcpTools.ConfigureCharacter(
                new ConvaiConfigureCharacterRequest
                {
                    TargetInstanceId = Id(invalidTarget),
                    ManagerInstanceId = Id(managerObject),
                    CharacterId = "invalid",
                    DryRun = false
                }));

            Assert.That(invalidResponse.Value<bool>("success"), Is.False);
            Assert.That(invalidTarget.GetComponent<ConvaiCharacter>(), Is.Null);
        }

        [Test]
        public void DiagnoseConversation_DefaultSceneNamesTheStartingCharacterWithoutBlocking()
        {
            GameObject managerObject = new("[Convai Manager]");
            managerObject.AddComponent<ConvaiManager>();
            managerObject.AddComponent<ConvaiRoomManager>();
            new GameObject("Player").AddComponent<ConvaiPlayer>();
            CreateConfiguredCharacter("NPC A", CharacterId);
            CreateConfiguredCharacter("NPC B", CharacterId);

            JObject response = Json(ConvaiMcpTools.DiagnoseConversation(
                new ConvaiDiagnoseConversationRequest()));
            string[] codes = IssueCodes(response);

            Assert.That(codes, Does.Not.Contain("PLAYER_OWNERSHIP_MISSING"));
            Assert.That(codes, Does.Not.Contain("CHARACTER_OWNERSHIP_MISSING"));
            Assert.That(codes, Does.Contain("CONVERSATION_TARGET_DEFAULTED"));
            Assert.That(codes, Does.Contain("CHARACTER_ID_DUPLICATE"));
            Assert.That(
                IssueSeverity(response, "CONVERSATION_TARGET_DEFAULTED"),
                Is.EqualTo("Info"),
                "An unassigned Initial Character no longer stops the room, so it must not read as an error.");
        }

        [Test]
        public void DiagnoseConversation_SingleCharacterNeedsNoExplicitOwnershipOrTarget()
        {
            GameObject managerObject = new("[Convai Manager]");
            managerObject.AddComponent<ConvaiManager>();
            managerObject.AddComponent<ConvaiRoomManager>();
            new GameObject("Player").AddComponent<ConvaiPlayer>();
            CreateConfiguredCharacter("NPC", CharacterId);

            JObject response = Json(ConvaiMcpTools.DiagnoseConversation(
                new ConvaiDiagnoseConversationRequest()));
            string[] codes = IssueCodes(response);

            Assert.That(codes, Does.Not.Contain("PLAYER_OWNERSHIP_MISSING"));
            Assert.That(codes, Does.Not.Contain("CHARACTER_OWNERSHIP_MISSING"));
            Assert.That(codes, Does.Not.Contain("CONVERSATION_TARGET_DEFAULTED"));
        }

        [Test]
        public void DiagnoseConversation_ExplicitSelectionReportsOnlyChosenCharactersAsConnectable()
        {
            GameObject managerObject = new("[Convai Manager]");
            ConvaiManager manager = managerObject.AddComponent<ConvaiManager>();
            managerObject.AddComponent<ConvaiRoomManager>();
            new GameObject("Player").AddComponent<ConvaiPlayer>();
            ConvaiCharacter included = CreateConfiguredCharacter("Included NPC", CharacterId);
            ConvaiCharacter excluded = CreateConfiguredCharacter(
                "Excluded NPC", "8e9729c2-ed90-11f0-9d63-42010a7be027");

            var serialized = new SerializedObject(manager);
            serialized.FindProperty("_useCharacterConnectionSelection").boolValue = true;
            SerializedProperty includedCharacters = serialized.FindProperty("_includedCharacters");
            includedCharacters.arraySize = 1;
            includedCharacters.GetArrayElementAtIndex(0).objectReferenceValue = included;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            JObject response = Json(ConvaiMcpTools.DiagnoseConversation(
                new ConvaiDiagnoseConversationRequest()));
            string[] codes = IssueCodes(response);
            JToken configuration = response["data"]?["configuration"];

            Assert.That(codes, Does.Not.Contain("CHARACTER_SELECTION_EMPTY"));
            Assert.That(codes, Does.Not.Contain("CONVERSATION_TARGET_DEFAULTED"));
            Assert.That(configuration?["connectableCharacterInstanceIds"]?.Values<long>(),
                Is.EqualTo(new[] { Id(included.gameObject) }));
            Assert.That(configuration?["characters"]?
                .Single(character => character.Value<long>("instanceId") == Id(excluded.gameObject))
                .Value<bool>("includedInRoom"), Is.False);
        }

        [Test]
        public void DiagnoseConversation_EmptyExplicitSelectionIsNotReadyToRun()
        {
            GameObject managerObject = new("[Convai Manager]");
            ConvaiManager manager = managerObject.AddComponent<ConvaiManager>();
            managerObject.AddComponent<ConvaiRoomManager>();
            new GameObject("Player").AddComponent<ConvaiPlayer>();
            CreateConfiguredCharacter("NPC", CharacterId);

            var serialized = new SerializedObject(manager);
            serialized.FindProperty("_useCharacterConnectionSelection").boolValue = true;
            serialized.FindProperty("_includedCharacters").arraySize = 0;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            JObject response = Json(ConvaiMcpTools.DiagnoseConversation(
                new ConvaiDiagnoseConversationRequest()));

            Assert.That(IssueCodes(response), Does.Contain("CHARACTER_SELECTION_EMPTY"));
            Assert.That(response["data"]?.Value<bool>("readyToRun"), Is.False);
        }

        [Test]
        public void DiagnoseConversation_IncludesCharactersFromAdditivelyLoadedScenes()
        {
            GameObject managerObject = new("[Convai Manager]");
            managerObject.AddComponent<ConvaiManager>();
            managerObject.AddComponent<ConvaiRoomManager>();
            new GameObject("Player").AddComponent<ConvaiPlayer>();
            CreateConfiguredCharacter("NPC A", CharacterId);

            _temporaryTestScenePath = AssetDatabase.GenerateUniqueAssetPath(
                TestAssetSandbox.Path(nameof(ConvaiMcpAuthoringTests), "LoadedScenesTest.unity"));
            Assert.That(EditorSceneManager.SaveScene(TestScene, _temporaryTestScenePath), Is.True);
            Scene additiveScene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            try
            {
                ConvaiCharacter additiveCharacter = CreateConfiguredCharacter(
                    "NPC B", "8e9729c2-ed90-11f0-9d63-42010a7be027");
                SceneManager.MoveGameObjectToScene(additiveCharacter.gameObject, additiveScene);
                SceneManager.SetActiveScene(TestScene);

                JObject response = Json(ConvaiMcpTools.DiagnoseConversation(
                    new ConvaiDiagnoseConversationRequest()));

                Assert.That(IssueCodes(response), Does.Contain("CONVERSATION_TARGET_DEFAULTED"));
                Assert.That(response["data"]?["configuration"]?.Value<int>("characterCount"), Is.EqualTo(2));
                Assert.That(response["data"]?["configuration"]?["connectableCharacterInstanceIds"]?.Count(),
                    Is.EqualTo(2));
            }
            finally
            {
                EditorSceneManager.CloseScene(additiveScene, true);
                SceneManager.SetActiveScene(TestScene);
            }
        }

        [Test]
        public void DiagnoseConversation_ReportsIncompleteVideoPipeline()
        {
            GameObject managerObject = new("[Convai Manager]");
            ConvaiManager manager = managerObject.AddComponent<ConvaiManager>();
            ConvaiRoomManager room = managerObject.AddComponent<ConvaiRoomManager>();
            GameObject playerObject = new("Player");
            ConvaiPlayer player = playerObject.AddComponent<ConvaiPlayer>();
            ConvaiCharacter character = CreateConfiguredCharacter("NPC", CharacterId);
            Bind(manager, player, character);
            var serialized = new SerializedObject(room);
            serialized.FindProperty("_visionContextMode").intValue = (int)ConvaiVisionContextMode.On;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            JObject response = Json(ConvaiMcpTools.DiagnoseConversation(
                new ConvaiDiagnoseConversationRequest()));

            Assert.That(IssueCodes(response), Does.Contain("VIDEO_PIPELINE_INCOMPLETE"));
        }

        [Test]
        public void DiagnoseConversation_ReturnsStableMissingFoundationCodes()
        {
            JObject response = Json(ConvaiMcpTools.DiagnoseConversation(
                new ConvaiDiagnoseConversationRequest()));
            string[] codes = response["data"]?["issues"]?
                .Select(issue => issue.Value<string>("code"))
                .ToArray();

            Assert.That(response.Value<bool>("success"), Is.True);
            Assert.That(codes, Does.Contain("MANAGER_MISSING"));
            Assert.That(codes, Does.Contain("ROOM_MISSING"));
            Assert.That(codes, Does.Contain("PLAYER_MISSING"));
            Assert.That(codes, Does.Contain("CHARACTER_MISSING"));
        }

        private static JObject Json(object value) => JObject.FromObject(value);

        private static long Id(Object value) => ConvaiMcpEntityRef.ToToolId(value);

        private static string[] IssueCodes(JObject response) => response["data"]?["issues"]?
            .Select(issue => issue.Value<string>("code"))
            .ToArray() ?? Array.Empty<string>();

        private static string IssueSeverity(JObject response, string code) => response["data"]?["issues"]?
            .FirstOrDefault(issue => issue.Value<string>("code") == code)?
            .Value<string>("severity");

        private static Object ReadReference(ConvaiManager manager, string propertyName) =>
            new SerializedObject(manager).FindProperty(propertyName).objectReferenceValue;

        /// <summary>Every option away from its default, so a reset of any one of them shows.</summary>
        private static TurnTakingOptions CustomTurnTaking(bool echoCancellation, ConversationInputMode mode) => new()
        {
            Mode = mode,
            TurnDetection = TurnDetectionMode.Custom,
            CustomTurnDetection = new SmartTurnSettings { StopSecs = 1.5f, PreSpeechMs = 200, MaxDurationSecs = 12f },
            InitialServerStt = ServerSttInitialState.Enabled,
            LocalAudioPolicy = new LocalAudioPolicy
            {
                EnableAcousticEchoCancellation = echoCancellation,
                EnableNoiseSuppression = false,
                EnableAutomaticGainControl = true,
                PushToTalkStartupMode = PushToTalkMicStartupMode.OpenOnFirstPress,
                AllowMicrophone = false
            },
            PushToTalkPolicy = new PushToTalkPolicy
            {
                ReleaseTailMs = 250,
                InterruptBotOnPress = false,
                RequireTurnCompletionBeforeNextPress = false,
                TurnCompletionTimeoutMs = 1500,
                AllowSpeechStoppedFallbackAfterSpeechStart = true
            },
            BargeIn = new BargeInOptions
            {
                SmoothInterruption = false,
                FadeOutSeconds = 0.2f,
                ClientDetection = ClientBargeInMode.Silero
            }
        };

        private static void SetField(object target, string name, object value) =>
            target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);

        private static ConvaiCharacter CreateConfiguredCharacter(string name, string characterId)
        {
            GameObject target = new(name);
            ConvaiCharacter character = target.AddComponent<ConvaiCharacter>();
            target.AddComponent<AudioSource>();
            target.AddComponent<ConvaiAudioOutput>();
            var serialized = new SerializedObject(character);
            serialized.FindProperty("_characterId").stringValue = characterId;
            serialized.FindProperty("_characterName").stringValue = name;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return character;
        }

        private static void Bind(ConvaiManager manager, ConvaiPlayer player, ConvaiCharacter character)
        {
            var serialized = new SerializedObject(manager);
            serialized.FindProperty("_explicitPlayer").objectReferenceValue = player;
            serialized.FindProperty("_explicitConversationTarget").objectReferenceValue = character;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
