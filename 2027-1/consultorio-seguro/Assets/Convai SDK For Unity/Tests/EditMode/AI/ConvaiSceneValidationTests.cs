using System.Linq;
using Convai.Editor;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Runtime.Components;
using Convai.Runtime.Room;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Convai.Tests.EditMode.AI
{
    /// <summary>
    ///     Covers <see cref="ConvaiSceneSetupApi.ValidateCurrentScene" />, the one scene report behind
    ///     Welcome, the Room Manager inspector, the Validate Scene Setup dialog and Convai.ValidateSetup.
    /// </summary>
    public sealed class ConvaiSceneValidationTests
    {
        private ConvaiMcpSceneFixture _sceneFixture;

        [SetUp]
        public void SetUp()
        {
            _sceneFixture = ConvaiMcpSceneFixture.Begin();
            _sceneFixture.IsolateScenePopulation<ConvaiManager>();
            _sceneFixture.IsolateScenePopulation<ConvaiRoomManager>();
            _sceneFixture.IsolateScenePopulation<ConvaiPlayer>();
            _sceneFixture.IsolateScenePopulation<ConvaiCharacter>();
        }

        [TearDown]
        public void TearDown() => _sceneFixture.End();

        [Test]
        public void ManagerWithoutRoomManager_IsInfoBecauseTheManagerAddsOne()
        {
            new GameObject("[Convai Manager]").AddComponent<ConvaiManager>();

            ConvaiSceneSetupApi.ValidationReport report = ConvaiSceneSetupApi.ValidateCurrentScene();

            ConvaiSetupFinding finding = report.Findings.Single(f => f.Id == "scene.room-manager.auto-added");
            Assert.That(finding.Severity, Is.EqualTo(ConvaiModuleFindingSeverity.Info));
            Assert.That(report.Findings.Any(f => f.Id == "scene.room-manager.missing"), Is.False);
            Assert.That(report.Errors, Has.None.Contains("ConvaiRoomManager"));
        }

        [Test]
        public void NoManagerAndNoRoomManager_AreBothErrors()
        {
            ConvaiSceneSetupApi.ValidationReport report = ConvaiSceneSetupApi.ValidateCurrentScene();

            Assert.That(report.Errors, Does.Contain("No Convai Manager in the scene"));
            Assert.That(report.Errors, Does.Contain("No Room Manager in the scene"));
            Assert.That(report.Findings.Any(f => f.Id == "scene.room-manager.auto-added"), Is.False);
        }

        [Test]
        public void InactiveCharacterWithoutId_IsAnError()
        {
            var npc = new GameObject("Dormant NPC");
            npc.SetActive(false);
            ConvaiCharacter character = npc.AddComponent<ConvaiCharacter>();

            ConvaiSceneSetupApi.ValidationReport report = ConvaiSceneSetupApi.ValidateCurrentScene();

            ConvaiSetupFinding finding = report.Findings.Single(f => f.Id == "scene.character.id-missing.Dormant NPC");
            Assert.That(finding.Severity, Is.EqualTo(ConvaiModuleFindingSeverity.Error));
            Assert.That(finding.Locate, Is.SameAs(character));
        }

        [Test]
        public void SeveralPlayersWithNoneAssigned_AreAnError_IncludingADisabledAlternate()
        {
            new GameObject("Player A").AddComponent<ConvaiPlayer>();
            var alternate = new GameObject("Player B");
            alternate.SetActive(false);
            ConvaiPlayer assigned = alternate.AddComponent<ConvaiPlayer>();

            // With no player assigned the runtime counts inactive players too, and then selects none.
            ConvaiSetupFinding finding = ConvaiSceneSetupApi.ValidateCurrentScene().Findings
                .Single(f => f.Id == "scene.player.multiple");
            Assert.That(finding.Severity, Is.EqualTo(ConvaiModuleFindingSeverity.Error));

            ConvaiManager manager = new GameObject("[Convai Manager]").AddComponent<ConvaiManager>();
            var serialized = new SerializedObject(manager);
            serialized.FindProperty("_explicitPlayer").objectReferenceValue = assigned;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(ConvaiSceneSetupApi.ValidateCurrentScene().Findings.Any(f => f.Id == "scene.player.multiple"),
                Is.False);
        }

        [Test]
        public void StringViews_AreTheErrorAndWarningFindings()
        {
            new GameObject("Player A").AddComponent<ConvaiPlayer>();
            new GameObject("Player B").AddComponent<ConvaiPlayer>();

            ConvaiSceneSetupApi.ValidationReport report = ConvaiSceneSetupApi.ValidateCurrentScene();

            Assert.That(report.Errors, Is.EqualTo(report.Findings
                .Where(f => f.Severity == ConvaiModuleFindingSeverity.Error).Select(f => f.Message)));
            Assert.That(report.Warnings, Is.EqualTo(report.Findings
                .Where(f => f.Severity == ConvaiModuleFindingSeverity.Warning).Select(f => f.Message)));
            Assert.That(report.NextSteps, Is.Unique);
        }

        [Test]
        public void SetupHealthRows_StartWithCredentialsThenFollowTheSceneReport()
        {
            new GameObject("[Convai Manager]").AddComponent<ConvaiManager>();

            var rows = ConvaiProjectSetupReport.CredentialsAndScene();

            Assert.That(rows[0].Id, Is.EqualTo("api-key"));
            Assert.That(rows.Skip(1).Select(row => row.Id),
                Is.EqualTo(ConvaiSceneSetupApi.ValidateCurrentScene().Findings.Select(f => f.Id)));
        }
    }
}
