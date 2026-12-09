using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Core;
using Convai.Modules.Gaze.Editor;
using Convai.Modules.Gaze.Editor.AI;
using Convai.Modules.Gaze.Providers;
using Convai.Runtime.Embodiment.Rig;
using Convai.Runtime.Components;
using Convai.Runtime.SceneMetadata;
using Convai.Tests.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Convai.Tests.EditMode.AI
{
    /// <summary>
    ///     Contract and behaviour coverage for the Convai Gaze MCP tools.
    /// </summary>
    /// <remarks>
    ///     The load-bearing test here is
    ///     <see cref="DiagnoseReportsExactlyWhatTheSetupServiceReports" />: it is what keeps the
    ///     assistant-facing surface a projection of <c>GazeSetupService</c> rather than a second
    ///     opinion about the same character. Adding a check to the MCP layer alone fails it.
    /// </remarks>
    public sealed class ConvaiGazeMcpToolTests
    {
        private ConvaiMcpSceneFixture _sceneFixture;

        /// <summary>The scene this test owns, opened and put back by the fixture.</summary>
        private Scene TestScene => _sceneFixture.TestScene;
        private QuietConsole _quiet;

        [SetUp]
        public void SetUp()
        {
            _sceneFixture = ConvaiMcpSceneFixture.Begin();
            // Test characters have no ConvaiManager, so ConvaiCharacter.OnValidate warns by design.
            _quiet = QuietConsole.HideWarnings();
        }

        [TearDown]
        public void TearDown()
        {
            _quiet?.Dispose();
            _sceneFixture.End();
        }

        // ------------------------------------------------------------------ contract

        [Test]
        public void CatalogCarriesEveryGazeTool()
        {
            Assert.That(Convai.Editor.ConvaiMcpToolCatalog.All, Does.Contain("Convai.ConfigureGaze"));
            Assert.That(Convai.Editor.ConvaiMcpToolCatalog.All, Does.Contain("Convai.DiagnoseGaze"));
            Assert.That(Convai.Editor.ConvaiMcpToolCatalog.All, Does.Contain("Convai.MarkGazeTarget"));
        }

        // ------------------------------------------------------------------ configure

        [Test]
        public void ConfigurePreviewChangesNothing()
        {
            ConvaiCharacter character = CreateCharacter("Preview");

            JObject response = Json(ConvaiGazeMcpTools.Configure(new ConfigureGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject),
                EyeContactMode = GazeEyeContactMode.ConversationLock
            }));

            Assert.That(response.Value<bool>("success"), Is.True);
            Assert.That(response["data"]?.Value<bool>("dryRun"), Is.True);
            Assert.That(response["data"]?["changes"]?.Values<string>(), Is.Not.Empty);
            Assert.That(character.GetComponent<ConvaiGazeController>(), Is.Null,
                "A preview added the Gaze component.");
        }

        [Test]
        public void ConfigureApplyAddsGazeAndIsUndoneInOneStep()
        {
            ConvaiCharacter character = CreateCharacter("Applied");

            JObject response = Json(ConvaiGazeMcpTools.Configure(new ConfigureGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject),
                EyeContactMode = GazeEyeContactMode.ConversationLock,
                DryRun = false
            }));

            var controller = character.GetComponent<ConvaiGazeController>();
            Assert.That(response.Value<bool>("success"), Is.True);
            Assert.That(controller, Is.Not.Null);
            Assert.That(controller.EyeContactMode, Is.EqualTo(GazeEyeContactMode.ConversationLock));

            Undo.PerformUndo();
            Assert.That(character.GetComponent<ConvaiGazeController>(), Is.Null,
                "Configuring gaze must collapse into a single undo step.");
        }

        [Test]
        public void ConfigureWritesOnlyTheSettingsTheRequestNames()
        {
            ConvaiCharacter character = CreateCharacter("Untouched");
            var controller = Undo.AddComponent<ConvaiGazeController>(character.gameObject);
            controller.LockBlocksGlances = false;
            controller.FocusFidelity = GazeFocusFidelity.Exact;

            ConvaiGazeMcpTools.Configure(new ConfigureGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject),
                EyeContactMode = GazeEyeContactMode.AlwaysLock,
                DryRun = false
            });

            Assert.That(controller.EyeContactMode, Is.EqualTo(GazeEyeContactMode.AlwaysLock));
            Assert.That(controller.LockBlocksGlances, Is.False, "An unnamed setting was reset.");
            Assert.That(controller.FocusFidelity, Is.EqualTo(GazeFocusFidelity.Exact), "An unnamed setting was reset.");
        }

        [Test]
        public void ConfigureGivesAFirstTimeCharacterTheRecommendedExtras()
        {
            ConvaiCharacter character = CreateCharacter("Recommended");

            ConvaiGazeMcpTools.Configure(new ConfigureGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject),
                DryRun = false
            });

            Assert.That(Present(character, GazeCapabilityId.PlayerAttention), Is.True);
            Assert.That(Present(character, GazeCapabilityId.AttentionGrounding), Is.True);
        }

        [Test]
        public void ConfigureLeavesExtrasAloneWhenTheFieldIsOmitted()
        {
            ConvaiCharacter character = CreateCharacter("Kept");
            Undo.AddComponent<ConvaiGazeController>(character.gameObject);
            Undo.AddComponent<GazeJointAttention>(character.gameObject);

            ConvaiGazeMcpTools.Configure(new ConfigureGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject),
                EyeContactMode = GazeEyeContactMode.Natural,
                DryRun = false
            });

            Assert.That(Present(character, GazeCapabilityId.JointAttention), Is.True,
                "Omitting 'capabilities' stripped an extra the project had turned on.");
            Assert.That(Present(character, GazeCapabilityId.PlayerAttention), Is.False,
                "Omitting 'capabilities' added the recommended set to an already-configured character.");
        }

        [Test]
        public void ConfigureWithAnEmptyCapabilityArrayRemovesThemAll()
        {
            ConvaiCharacter character = CreateCharacter("Stripped");
            Undo.AddComponent<ConvaiGazeController>(character.gameObject);
            Undo.AddComponent<GazeJointAttention>(character.gameObject);

            ConvaiGazeMcpTools.Configure(new ConfigureGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject),
                Capabilities = Array.Empty<string>(),
                DryRun = false
            });

            Assert.That(Present(character, GazeCapabilityId.JointAttention), Is.False);
        }

        [Test]
        public void ConfigureRejectsAProfilePathThatDoesNotExistAndNamesTheMenuPath()
        {
            ConvaiCharacter character = CreateCharacter("NoProfile");

            JObject response = Json(ConvaiGazeMcpTools.Configure(new ConfigureGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject),
                ProfileAssetPath = "Assets/Nothing/Here.asset",
                DryRun = false
            }));

            Assert.That(response.Value<bool>("success"), Is.False);
            Assert.That(response["data"]?.Value<string>("code"), Is.EqualTo("INVALID_PROFILE"));
            Assert.That(response.ToString(), Does.Contain("Assets → Create → Convai → Embodiment → Gaze Profile"));
            Assert.That(character.GetComponent<ConvaiGazeController>(), Is.Null,
                "A rejected request still mutated the scene.");
        }

        [Test]
        public void ConfigureRejectsAnUnknownCapabilityWithoutTouchingTheScene()
        {
            ConvaiCharacter character = CreateCharacter("BadCapability");

            JObject response = Json(ConvaiGazeMcpTools.Configure(new ConfigureGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject),
                Capabilities = new[] { "TelepathicAwareness" },
                DryRun = false
            }));

            Assert.That(response.Value<bool>("success"), Is.False);
            Assert.That(response["data"]?.Value<string>("code"), Is.EqualTo("INVALID_CAPABILITY"));
            Assert.That(character.GetComponent<ConvaiGazeController>(), Is.Null);
        }

        [Test]
        public void ConfigureOnARigThatCannotHostGazeReportsTheBlockerAndDoesNotThrow()
        {
            ConvaiCharacter character = CreateCharacter("NoHead");

            JObject response = Json(ConvaiGazeMcpTools.Configure(new ConfigureGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject),
                DryRun = false
            }));

            Assert.That(response.Value<bool>("success"), Is.True);
            Assert.That(response["data"]?.Value<bool>("complete"), Is.False);
            Assert.That(response["data"]?["blockers"], Is.Not.Empty);
            Assert.That(response["data"]?["blockers"]?[0]?.Value<string>("message"),
                Does.Contain("head bone").IgnoreCase);
        }

        // ------------------------------------------------------------------ diagnose

        [Test]
        public void DiagnoseOnACharacterWithoutGazeSaysWhatToDoNext()
        {
            ConvaiCharacter character = CreateCharacter("Bare");

            JObject response = Json(ConvaiGazeMcpTools.Diagnose(new DiagnoseGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject)
            }));

            Assert.That(response.Value<bool>("success"), Is.True);
            Assert.That(response["data"]?.Value<bool>("present"), Is.False);
            Assert.That(string.Join(" ", response["data"]?["nextSteps"]?.Values<string>() ?? Enumerable.Empty<string>()),
                Does.Contain("Add Component → Convai → Embodiment → Gaze"));
        }

        [Test]
        public void DiagnoseWithNoCharacterInTheSceneReportsRatherThanThrows()
        {
            JObject response = Json(ConvaiGazeMcpTools.Diagnose(new DiagnoseGazeRequest()));

            Assert.That(response.Value<bool>("success"), Is.False);
            Assert.That(response["data"]?.Value<string>("code"), Is.EqualTo(ConvaiMcpResolvers.CharacterErrorCode));
        }

        [Test]
        public void DiagnoseNamesTheResolvedBonesAndTheEyeBackend()
        {
            ConvaiCharacter character = CreateCharacter("Rigged");
            AddHeadBone(character.gameObject, "Head");
            Undo.AddComponent<ConvaiGazeController>(character.gameObject);

            JObject response = Json(ConvaiGazeMcpTools.Diagnose(new DiagnoseGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject)
            }));

            Assert.That(response["data"]?["rig"]?.Value<string>("headBone"), Is.EqualTo("Head"));
            Assert.That(response["data"]?["rig"]?.Value<string>("eyeBackend"), Is.EqualTo("Head only"));
            Assert.That(response["data"]?["rig"]?.Value<string>("eyeBackendMessage"),
                Does.Contain("Character Rig"));
        }

        [Test]
        public void ConfiguredPlayerAnchorIsSavedOnThePlayerAnchorAndDiagnoseNamesIt()
        {
            ConvaiCharacter character = CreateCharacter("Watcher");
            AddHeadBone(character.gameObject, "Head");
            var controller = Undo.AddComponent<ConvaiGazeController>(character.gameObject);

            var target = new GameObject("Split Screen Camera");
            Undo.RegisterCreatedObjectUndo(target, "test");
            SceneManager.MoveGameObjectToScene(target, TestScene);

            ConvaiGazeMcpTools.Configure(new ConfigureGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject),
                PlayerAnchorInstanceId = Id(target),
                DryRun = false
            });

            var provider = character.GetComponentInChildren<PlayerAnchorTargetProvider>(true);
            Assert.That(provider, Is.Not.Null, "The anchor must be saved on a Player Anchor component.");
            Assert.That(provider.ExplicitAnchor, Is.EqualTo(target.transform));
            Assert.That(controller.PlayerAnchorOverride, Is.EqualTo(target.transform),
                "The controller property reads the provider it forwards to.");

            JObject response = Json(ConvaiGazeMcpTools.Diagnose(new DiagnoseGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject)
            }));

            JToken watches = response["data"]?["watches"];
            Assert.That(watches?.Value<string>("resolvedBy"), Is.EqualTo("PlayerAnchorProvider"));
            Assert.That(watches?.Value<string>("anchorName"), Is.EqualTo("Split Screen Camera"));
            Assert.That(watches?.Value<string>("message"), Does.Contain("Explicit Anchor"));
        }

        /// <summary>
        ///     Found by driving the tool for real: an issue points at the Gaze component, but the
        ///     repair it suggests takes a <em>character</em>. Building the suggestion from the
        ///     component id sends an assistant straight into INVALID_CHARACTER.
        /// </summary>
        [Test]
        public void SuggestedRepairArgumentsAddressTheCharacterNotTheComponent()
        {
            ConvaiCharacter character = CreateCharacter("Suggested");
            var controller = Undo.AddComponent<ConvaiGazeController>(character.gameObject);
            long characterId = Id(character.gameObject);

            JObject response = Json(ConvaiGazeMcpTools.Diagnose(new DiagnoseGazeRequest
            {
                CharacterInstanceId = characterId
            }));

            JToken[] issues = response["data"]?["issues"]?.ToArray() ?? Array.Empty<JToken>();
            Assert.That(issues, Is.Not.Empty, "A character with no head bone must report issues.");

            foreach (JToken issue in issues)
            {
                Assert.That(
                    issue["suggestedArguments"]?.Value<long>("characterInstanceId"),
                    Is.EqualTo(characterId),
                    $"Issue {issue.Value<string>("code")} suggests a repair addressed to the wrong object.");
            }

            // And the suggestion must actually resolve, rather than merely look plausible.
            JObject followUp = Json(ConvaiGazeMcpTools.Configure(new ConfigureGazeRequest
            {
                CharacterInstanceId = issues[0]["suggestedArguments"].Value<long>("characterInstanceId")
            }));
            Assert.That(followUp.Value<bool>("success"), Is.True,
                "Following the tool's own suggested repair failed to resolve the character.");
            Assert.That(controller, Is.Not.Null);
        }

        [Test]
        public void DiagnoseIsReadOnly()
        {
            ConvaiCharacter character = CreateCharacter("ReadOnly");
            Undo.AddComponent<ConvaiGazeController>(character.gameObject);
            int before = TestScene.GetRootGameObjects().Sum(root => root.GetComponentsInChildren<Component>(true).Length);

            ConvaiGazeMcpTools.Diagnose(new DiagnoseGazeRequest { CharacterInstanceId = Id(character.gameObject) });

            int after = TestScene.GetRootGameObjects().Sum(root => root.GetComponentsInChildren<Component>(true).Length);
            Assert.That(after, Is.EqualTo(before));
        }

        /// <summary>
        ///     The load-bearing test: the MCP surface must be a projection of the setup service, not
        ///     a second check engine. If this fails, someone added a condition to the tool layer, and
        ///     an assistant can now describe a character differently from the editor.
        /// </summary>
        [Test]
        public void DiagnoseReportsExactlyWhatTheSetupServiceReports()
        {
            ConvaiCharacter character = CreateCharacter("Parity");
            AddHeadBone(character.gameObject, "Head");
            var controller = Undo.AddComponent<ConvaiGazeController>(character.gameObject);

            JObject response = Json(ConvaiGazeMcpTools.Diagnose(new DiagnoseGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject)
            }));

            GazePreflight preflight = GazeSetupService.Inspect(controller);
            var serialized = new SerializedObject(controller);
            GazeSetupInput input = GazeSetupTroubleshooter.GatherFrom(
                controller, serialized.FindProperty("profile"),
                serialized.FindProperty("autoCreatePlayerAnchor").boolValue);
            var findings = new List<ConvaiSetupFinding>(8);
            GazeSetupTroubleshooter.Evaluate(controller, in input, findings);

            string[] reportedChecks = response["data"]?["checks"]?
                .Select(check => $"{check.Value<string>("label")}|{check.Value<string>("detail")}|{check.Value<string>("state")}")
                .ToArray();
            string[] serviceChecks = preflight.Checks
                .Select(check => $"{check.Title}|{check.Message}|{check.Severity}")
                .ToArray();
            Assert.That(reportedChecks, Is.EqualTo(serviceChecks),
                "The tool's checks drifted from GazeSetupService.Inspect.");

            string[] reportedIssues = response["data"]?["issues"]?
                .Select(issue => $"{issue.Value<string>("severity")}|{issue.Value<string>("message")}")
                .ToArray();
            string[] serviceIssues = findings
                .Where(finding => finding.Severity != ConvaiModuleFindingSeverity.Ok)
                .Select(finding => $"{finding.Severity}|{finding.Message}")
                .ToArray();
            Assert.That(reportedIssues, Is.EqualTo(serviceIssues),
                "The tool's issues drifted from GazeSetupTroubleshooter.Evaluate.");

            Assert.That(response["data"]?.Value<bool>("ready"), Is.EqualTo(preflight.IsReady));
            Assert.That(response["data"]?.Value<bool>("isWorking"), Is.EqualTo(preflight.IsFunctional));
        }

        [Test]
        public void SceneSurveyAgreesWithDiagnose()
        {
            ConvaiCharacter character = CreateCharacter("Surveyed");
            AddHeadBone(character.gameObject, "Head");
            Undo.AddComponent<ConvaiGazeController>(character.gameObject);

            JObject diagnose = Json(ConvaiGazeMcpTools.Diagnose(new DiagnoseGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject)
            }));
            JObject inspect = Json(ConvaiMcpTools.InspectScene(new ConvaiSceneInspectionRequest()));

            JToken surveyed = inspect["data"]?["characters"]?
                .First(entry => entry.Value<string>("name") == character.gameObject.name)["modules"]?
                .FirstOrDefault(module => module.Value<string>("moduleId") == "convai.gaze");

            Assert.That(surveyed, Is.Not.Null, "InspectScene does not report the Gaze module.");
            Assert.That(surveyed.Value<bool>("present"), Is.True);
            Assert.That(surveyed.Value<bool>("working"), Is.EqualTo(diagnose["data"]?.Value<bool>("isWorking")));
        }

        [Test]
        public void DiagnoseCountsWorldObjectsTheSceneTaggerMadeGazeTargets()
        {
            ConvaiCharacter character = CreateCharacter("Glancer");
            Undo.AddComponent<ConvaiGazeController>(character.gameObject);
            AddWorldObjectTarget("lamp_mesh_01", "Reading lamp", gazeEnabled: true);
            AddWorldObjectTarget("crate_mesh_02", "Crate", gazeEnabled: false);
            AddWorldObjectTarget("blank_mesh_03", " ", gazeEnabled: true);

            JObject response = Json(ConvaiGazeMcpTools.Diagnose(new DiagnoseGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject)
            }));

            JToken targets = response["data"]?["sceneTargets"];
            Assert.That(targets, Is.Not.Null, response.ToString());
            Assert.That(targets.Value<int>("count"), Is.EqualTo(1));
            Assert.That(targets["names"]?.Values<string>(), Is.EqualTo(new[] { "Reading lamp" }),
                "Named by the World Object, and only while it has a name and its gaze is enabled.");
            Assert.That(targets.Value<string>("message"), Does.Not.Contain("Nothing in this scene"));
        }

        // ------------------------------------------------------------------ mark target

        [Test]
        public void MarkTargetPreviewAddsNothingAndApplyIsIdempotent()
        {
            var prop = new GameObject("Painting");
            Undo.RegisterCreatedObjectUndo(prop, "test");
            SceneManager.MoveGameObjectToScene(prop, TestScene);
            var request = new MarkGazeTargetRequest { GameObjectInstanceIds = new[] { Id(prop) } };

            JObject preview = Json(ConvaiGazeMcpTools.MarkTarget(request));
            Assert.That(preview["data"]?["details"]?["results"]?[0]?.Value<string>("action"), Is.EqualTo("Added"));
            Assert.That(prop.GetComponent<ConvaiGazeTarget>(), Is.Null);

            request.DryRun = false;
            JObject first = Json(ConvaiGazeMcpTools.MarkTarget(request));
            JObject second = Json(ConvaiGazeMcpTools.MarkTarget(request));

            Assert.That(first["data"]?["details"]?["results"]?[0]?.Value<string>("action"), Is.EqualTo("Added"));
            Assert.That(second["data"]?["details"]?["results"]?[0]?.Value<string>("action"), Is.EqualTo("AlreadyMarked"));
            Assert.That(prop.GetComponents<ConvaiGazeTarget>().Length, Is.EqualTo(1));

            request.Remove = true;
            JObject removed = Json(ConvaiGazeMcpTools.MarkTarget(request));
            Assert.That(removed["data"]?["details"]?["results"]?[0]?.Value<string>("action"), Is.EqualTo("Removed"));
            Assert.That(prop.GetComponent<ConvaiGazeTarget>(), Is.Null);
        }

        [Test]
        public void MarkTargetWarnsWhenAPropWouldOutrankThePlayer()
        {
            var prop = new GameObject("Attention Hog");
            Undo.RegisterCreatedObjectUndo(prop, "test");
            SceneManager.MoveGameObjectToScene(prop, TestScene);

            JObject response = Json(ConvaiGazeMcpTools.MarkTarget(new MarkGazeTargetRequest
            {
                GameObjectInstanceIds = new[] { Id(prop) },
                Priority = 20
            }));

            Assert.That(
                string.Join(" ", response["data"]?["warnings"]?.Values<string>() ?? Enumerable.Empty<string>()),
                Does.Contain("instead of the player"));
        }

        [Test]
        public void MarkTargetWithoutObjectsAsksForThem()
        {
            JObject response = Json(ConvaiGazeMcpTools.MarkTarget(new MarkGazeTargetRequest()));

            Assert.That(response.Value<bool>("success"), Is.False);
            Assert.That(response["data"]?.Value<string>("code"), Is.EqualTo("NO_TARGETS"));
        }

        // ------------------------------------------------------------------ service extensions

        [Test]
        public void AnchorReportNamesThePlayerAnchorProviderBeforeTheCamera()
        {
            ConvaiCharacter character = CreateCharacter("Provider");
            var controller = Undo.AddComponent<ConvaiGazeController>(character.gameObject);
            var provider = Undo.AddComponent<PlayerAnchorTargetProvider>(character.gameObject);

            var anchorObject = new GameObject("Cutscene Rig");
            Undo.RegisterCreatedObjectUndo(anchorObject, "test");
            SceneManager.MoveGameObjectToScene(anchorObject, TestScene);
            provider.ExplicitAnchor = anchorObject.transform;

            GazeAnchorReport report = GazeSetupService.InspectAnchor(controller);

            Assert.That(report.Source, Is.EqualTo(GazeAnchorSource.PlayerAnchorProvider));
            Assert.That(report.Anchor, Is.EqualTo(anchorObject.transform));
            Assert.That(report.ProviderPresent, Is.True);
        }

        [Test]
        public void AnchorReportPrefersTheManagerPlayerCameraOverTheMainCamera()
        {
            _sceneFixture.IsolateScenePopulation<ConvaiManager>();
            _sceneFixture.IsolateScenePopulation<Camera>();

            ConvaiCharacter character = CreateCharacter("ManagerCamera");
            var controller = Undo.AddComponent<ConvaiGazeController>(character.gameObject);

            var mainObject = new GameObject("Tagged Main Camera") { tag = "MainCamera" };
            Undo.RegisterCreatedObjectUndo(mainObject, "test");
            SceneManager.MoveGameObjectToScene(mainObject, TestScene);
            mainObject.AddComponent<Camera>();

            var playerCameraObject = new GameObject("Authored View");
            Undo.RegisterCreatedObjectUndo(playerCameraObject, "test");
            SceneManager.MoveGameObjectToScene(playerCameraObject, TestScene);
            Camera playerCamera = playerCameraObject.AddComponent<Camera>();

            var managerObject = new GameObject("Manager");
            Undo.RegisterCreatedObjectUndo(managerObject, "test");
            SceneManager.MoveGameObjectToScene(managerObject, TestScene);
            var manager = managerObject.AddComponent<ConvaiManager>();
            var serialized = new SerializedObject(manager);
            serialized.FindProperty("_conversationViewCamera").objectReferenceValue = playerCamera;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            GazeAnchorReport report = GazeSetupService.InspectAnchor(controller);

            Assert.That(report.Source, Is.EqualTo(GazeAnchorSource.MainCamera));
            Assert.That(report.Anchor, Is.EqualTo(playerCamera.transform),
                "Gaze follows ConvaiPlayerView, where the Convai Manager's Player Camera wins over MainCamera.");
            Assert.That(report.Detail, Does.Contain("Convai Manager's Player Camera"));
        }

        [Test]
        public void FacingCheckMeasuresInEditModeAndFailsARigTurnedSideways()
        {
            ConvaiCharacter forward = CreateCharacter("FacesForward");
            AddHeadBone(forward.gameObject, "Head");
            var forwardController = Undo.AddComponent<ConvaiGazeController>(forward.gameObject);

            ConvaiCharacter sideways = CreateCharacter("FacesSideways");
            Transform head = AddHeadBone(sideways.gameObject, "Head");
            head.localRotation = Quaternion.Euler(0f, 90f, 0f);
            var sidewaysController = Undo.AddComponent<ConvaiGazeController>(sideways.gameObject);

            GazeFacingReport pass = GazeSetupService.InspectFacing(forwardController);
            GazeFacingReport fail = GazeSetupService.InspectFacing(sidewaysController);

            Assert.That(pass.State, Is.EqualTo(GazeFacingState.Pass),
                "The facing check no longer measures outside Play Mode.");
            Assert.That(pass.AngleDegrees, Is.LessThan(1f));
            Assert.That(fail.State, Is.EqualTo(GazeFacingState.Fail));
            Assert.That(fail.AngleDegrees, Is.EqualTo(90f).Within(1f));
        }

        [Test]
        public void EveryTroubleshooterFindingWithAKnownRepairCarriesIt()
        {
            var input = new GazeSetupInput { AutoCreatePlayerAnchor = false };
            var findings = new List<ConvaiSetupFinding>(8);
            GazeSetupTroubleshooter.Evaluate(null, in input, findings);

            ConvaiSetupFinding headBone = findings.Single(finding => finding.Title == "Head Bone");
            ConvaiSetupFinding profile = findings.Single(finding => finding.Title == "Profile");

            Assert.That(headBone.FixLabel, Is.EqualTo(GazeSetupService.DescribeFix(GazeFixId.AddRigBinding)));
            Assert.That(profile.FixLabel, Is.EqualTo("Assign Default Profile"));
            Assert.That(headBone.IsFixable && profile.IsFixable, Is.True);
        }

        // ------------------------------------------------------------------ helpers

        private ConvaiCharacter CreateCharacter(string name)
        {
            var host = new GameObject(name);
            Undo.RegisterCreatedObjectUndo(host, "test");
            SceneManager.MoveGameObjectToScene(host, TestScene);
            return Undo.AddComponent<ConvaiCharacter>(host);
        }

        // What the Scene Auto Tagger adds to a World Object when gaze is on.
        private void AddWorldObjectTarget(string gameObjectName, string objectName, bool gazeEnabled)
        {
            var go = new GameObject(gameObjectName);
            Undo.RegisterCreatedObjectUndo(go, "test");
            SceneManager.MoveGameObjectToScene(go, TestScene);
            var metadata = Undo.AddComponent<ConvaiWorldObject>(go);
            metadata.ObjectName = objectName;
            metadata.GazeEnabled = gazeEnabled;
            Undo.AddComponent<ConvaiGazeTarget>(go);
        }

        private static Transform AddHeadBone(GameObject character, string boneName)
        {
            var binding = character.GetComponent<StandardRigBinding>() ??
                          Undo.AddComponent<StandardRigBinding>(character);
            var bone = new GameObject(boneName);
            Undo.RegisterCreatedObjectUndo(bone, "test");
            bone.transform.SetParent(character.transform, false);

            SerializedObject serialized = new(binding);
            SerializedProperty headOverride = serialized.FindProperty("headOverride");
            Assert.That(headOverride, Is.Not.Null, "StandardRigBinding no longer serialises headOverride.");
            headOverride.objectReferenceValue = bone.transform;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return bone.transform;
        }

        private static bool Present(ConvaiCharacter character, GazeCapabilityId id) =>
            GazeCapabilities.IsPresentUnder(character.transform, GazeCapabilities.ProviderTypeOf(id));

        private static long Id(GameObject value) => ConvaiMcpEntityRef.ToToolId(value);

        private static JObject Json(object response) => JObject.FromObject(response);

        [Test]
        public void ConfigureGaze_CreatesNoAsset_AndSaysWhereProfilesComeFrom()
        {
            ConvaiCharacter character = CreateCharacter("Gaze_NoAssetWrites");
            string[] before = AssetDatabase.FindAssets("t:ConvaiGazeProfile");

            JObject applied = Json(ConvaiGazeMcpTools.Configure(new ConfigureGazeRequest
            {
                CharacterInstanceId = Id(character.gameObject),
                DryRun = false
            }));

            Assert.That(applied.Value<bool>("success"), Is.True);
            Assert.That(
                AssetDatabase.FindAssets("t:ConvaiGazeProfile").Length, Is.EqualTo(before.Length),
                "Configure wrote a Gaze Profile asset. It must never author one.");

            Assert.That(
                character.GetComponent<ConvaiGazeController>(), Is.Not.Null,
                "Configure still has to add the component it promised.");

            string notes = applied["data"]?["notes"]?.ToString() ?? string.Empty;
            Assert.That(
                notes, Does.Contain("Create → Convai → Embodiment → Gaze Profile"),
                "A character left without a profile must be told where profiles come from.");
        }

    }
}
