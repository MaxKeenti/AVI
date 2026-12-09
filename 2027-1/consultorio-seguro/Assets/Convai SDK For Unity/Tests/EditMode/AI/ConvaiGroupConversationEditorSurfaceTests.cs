using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Convai.Editor.Diagnostics;
using Convai.Editor;
using Convai.Editor.Inspectors;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Runtime.Components;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Room;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.AI
{
    /// <summary>
    ///     Covers how group conversation setup problems reach the developer: the inspector's status chip and
    ///     warning cache, and the scene validation report.
    /// </summary>
    public sealed class ConvaiGroupConversationEditorSurfaceTests
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
        private const string BriefRequired = "A Scene Brief is required for group conversation.";

        private ConvaiMcpSceneFixture _sceneFixture;
        private UnityEditor.Editor _editor;

        [SetUp]
        public void SetUp()
        {
            typeof(ConvaiGroupConversation).GetMethod("ResetStatics", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, null);
            _sceneFixture = ConvaiMcpSceneFixture.Begin();
            _sceneFixture.IsolateScenePopulation<ConvaiCharacter>();
            _sceneFixture.IsolateScenePopulation<ConvaiManager>();
            _sceneFixture.IsolateScenePopulation<ConvaiGroupConversation>();

            var managerObject = new GameObject("[Convai Manager]");
            managerObject.AddComponent<ConvaiManager>();
            managerObject.AddComponent<ConvaiRoomManager>();
        }

        [TearDown]
        public void TearDown()
        {
            if (_editor != null) Object.DestroyImmediate(_editor);
            _sceneFixture.End();
        }

        [Test]
        public void ValidateCurrentScene_ListsEachGroupWarningOnce()
        {
            new GameObject("Group A").AddComponent<ConvaiGroupConversation>();
            new GameObject("Group B").AddComponent<ConvaiGroupConversation>();

            IReadOnlyList<string> warnings = ConvaiSceneSetupApi.ValidateCurrentScene().Warnings;

            Assert.That(warnings.Count(warning => warning.Contains("another enabled Convai Group Conversation")),
                Is.EqualTo(1), string.Join("\n", warnings));
            Assert.That(warnings.Count(warning => warning == BriefRequired), Is.EqualTo(1),
                string.Join("\n", warnings));
        }

        [Test]
        public void Inspector_ShowsActionNeededWithItsOwnTintWhileSetupIsIncomplete()
        {
            OpenInspector(new GameObject("Group").AddComponent<ConvaiGroupConversation>());

            Assert.That(Warnings(), Does.Contain(BriefRequired));
            ConvaiChipFacts facts = Read<ConvaiChipFacts?>("ChipFacts").Value;
            Assert.That(facts.Chip.Content.text, Is.EqualTo(ConvaiEditorChips.ActionNeeded.Content.text));
            Assert.That(facts.Chip.Tint, Is.EqualTo(ConvaiEditorChips.ActionNeeded.Tint),
                "Each problem refuses the connect, so the chip must be Action Needed, matching the error boxes.");
        }

        [Test]
        public void Inspector_ReusesItsWarningsBetweenPassesAndRevalidatesWhenReopened()
        {
            var group = new GameObject("Group").AddComponent<ConvaiGroupConversation>();
            OpenInspector(group);
            group.SceneBrief = "Factory floor, line 2. The conveyor stopped ten minutes ago.";

            Assert.That(RefreshTimer().ShouldRefresh(true), Is.False,
                "Outside a Layout event the template must not refresh an inspector that already validated.");
            Assert.That(Warnings(), Does.Contain(BriefRequired),
                "A pass that is not a refresh must reuse the cached warnings instead of scanning the scene.");

            OpenInspector(group);
            Assert.That(Warnings(), Does.Not.Contain(BriefRequired),
                "A newly opened inspector must validate at once.");
        }

        private void OpenInspector(ConvaiGroupConversation group)
        {
            if (_editor != null) Object.DestroyImmediate(_editor);
            _editor = UnityEditor.Editor.CreateEditor(group);
            Assert.That(_editor, Is.TypeOf<ConvaiGroupConversationEditor>());
            Assert.That(
                typeof(ConvaiInspectorEditor).GetField("_refreshedSinceEnable", Instance).GetValue(_editor),
                Is.False, "A newly enabled inspector must refresh on its first pass.");

            // The template refreshes on the first pass after enable; stand in for that pass, which
            // needs a GUI context a test does not have.
            _editor.GetType().GetMethod("OnRefresh", Instance).Invoke(_editor, null);
        }

        private ConvaiEditorRefreshTimer RefreshTimer() =>
            (ConvaiEditorRefreshTimer)typeof(ConvaiInspectorEditor).GetField("_refreshTimer", Instance)
                .GetValue(_editor);

        private List<string> Warnings() =>
            ((List<ConvaiSetupFinding>)_editor.GetType().GetField("_findings", Instance).GetValue(_editor))
            .Select(warning => warning.Message).ToList();

        private T Read<T>(string property) =>
            (T)_editor.GetType().GetProperty(property, Instance).GetValue(_editor);
    }
}
