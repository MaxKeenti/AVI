using System.Collections.Generic;
using System.Linq;
using Convai.Editor;
using Convai.Editor.AI;
using Convai.Runtime.Components;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Room;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.AI
{
    /// <summary>
    ///     Covers <c>Convai.ConfigureGroupConversation</c>: a preview writes nothing, an apply writes every named
    ///     field in one undo step, a bad value writes nothing at all, and an omitted field is left alone.
    /// </summary>
    public sealed class ConvaiGroupConversationAuthoringTests
    {
        private const string Brief =
            "Factory floor, line 2. The conveyor stopped ten minutes ago. Elena supervises the shift.";

        private ConvaiMcpSceneFixture _sceneFixture;
        private GameObject _managerObject;
        private ConvaiCharacter _elena;
        private ConvaiCharacter _adrian;
        private GameObject _anchor;

        [SetUp]
        public void SetUp()
        {
            typeof(ConvaiGroupConversation).GetMethod("ResetStatics",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, null);
            _sceneFixture = ConvaiMcpSceneFixture.Begin();
            _sceneFixture.IsolateScenePopulation<ConvaiCharacter>();
            _sceneFixture.IsolateScenePopulation<ConvaiManager>();
            _sceneFixture.IsolateScenePopulation<ConvaiGroupConversation>();

            _managerObject = new GameObject("[Convai Manager]");
            _managerObject.AddComponent<ConvaiManager>();
            _managerObject.AddComponent<ConvaiRoomManager>();
            _elena = new GameObject("Elena").AddComponent<ConvaiCharacter>();
            _adrian = new GameObject("Adrian").AddComponent<ConvaiCharacter>();
            new GameObject("Ryan").AddComponent<ConvaiCharacter>();
            _anchor = new GameObject("Line 2");
        }

        [TearDown]
        public void TearDown() => _sceneFixture.End();

        [Test]
        public void DisplayName_OverContractLimit_IsRejectedBeforeWriting()
        {
            var request = FullRequest(dryRun: false);
            request.PlayerDisplayName = new string('x', 65);
            JObject response = Configure(request);
            Assert.IsFalse(response.Value<bool>("success"));
            Assert.IsNull(_managerObject.GetComponent<ConvaiGroupConversation>());
        }

        [Test]
        public void SharedValidation_ReportsMissingRoomAndInvalidAuthoredValues()
        {
            var component = _managerObject.AddComponent<ConvaiGroupConversation>();
            component.SceneBrief = Brief;
            component.PlayerDisplayName = new string('x', 65);
            component.Topics = new[] { new GroupConversationTopicSettings { Id = "topic", Text = "" } };
            var warnings = new List<string>();
            ConvaiGroupConversationValidation.Collect(_managerObject, component, warnings);
            Assert.That(warnings.Any(item => item.Contains("Player Display Name")), Is.True);
            Assert.That(warnings.Any(item => item.Contains("Topics[0].Text")), Is.True);
            Object.DestroyImmediate(_managerObject.GetComponent<ConvaiRoomManager>());
            warnings.Clear();
            ConvaiGroupConversationValidation.Collect(_managerObject, component, warnings);
            Assert.That(warnings.Any(item => item.Contains("Room Manager is required")), Is.True);
        }

        [Test]
        public void SharedValidation_CountsOnlyTheActiveSelectedCharactersOfTheNextRoom()
        {
            var component = _managerObject.AddComponent<ConvaiGroupConversation>();
            component.SceneBrief = Brief;
            _managerObject.GetComponent<ConvaiManager>().SetCharactersToConnect(new[] { _elena, _adrian });
            var warnings = new List<string>();
            ConvaiGroupConversationValidation.Collect(_managerObject, component, warnings);
            Assert.That(warnings.Any(item => item.Contains("would hold")), Is.False, string.Join("\n", warnings));

            _adrian.gameObject.SetActive(false);
            warnings.Clear();
            ConvaiGroupConversationValidation.Collect(_managerObject, component, warnings);
            Assert.That(warnings, Has.Some.Contains("would hold 1 Convai Character."));
        }

        [Test]
        public void Preview_ReportsTheChangesAndWritesNothing()
        {
            JObject response = Configure(FullRequest(dryRun: true));

            Assert.That(response.Value<bool>("success"), Is.True, response.ToString());
            string[] changes = response["data"]?["changes"]?.Values<string>().ToArray();
            Assert.That(changes, Does.Contain("Add Convai Group Conversation to '[Convai Manager]'"));
            Assert.That(changes, Does.Contain("hearing_range_m: 12"));
            Assert.That(response["data"]?.Value<long>("groupConversationInstanceId"), Is.EqualTo(Id(_managerObject)));
            Assert.That(
                _managerObject.GetComponent<ConvaiGroupConversation>(),
                Is.Null,
                "A preview must not touch the scene.");
        }

        [Test]
        public void Apply_SetsTheNamedFieldsInOneUndoStep()
        {
            JObject applied = Configure(FullRequest(dryRun: false));
            JObject repeated = Configure(FullRequest(dryRun: false));

            var component = _managerObject.GetComponent<ConvaiGroupConversation>();
            Assert.That(applied.Value<bool>("success"), Is.True, applied.ToString());
            Assert.That(applied["data"]?.Value<bool>("complete"), Is.True);
            Assert.That(component, Is.Not.Null);

            var serialized = new SerializedObject(component);
            Assert.That(serialized.FindProperty("_sceneBrief").stringValue, Is.EqualTo(Brief));
            Assert.That(serialized.FindProperty("_playerDisplayName").stringValue, Is.EqualTo("the inspector"));

            SerializedProperty topics = serialized.FindProperty("_topics");
            Assert.That(topics.arraySize, Is.EqualTo(2));
            Assert.That(topics.GetArrayElementAtIndex(0).FindPropertyRelative("Id").stringValue, Is.EqualTo("t1"));
            Assert.That(
                topics.GetArrayElementAtIndex(0).FindPropertyRelative("Starter").objectReferenceValue,
                Is.EqualTo(_elena));
            Assert.That(topics.GetArrayElementAtIndex(1).FindPropertyRelative("Id").stringValue, Is.Empty);
            Assert.That(
                topics.GetArrayElementAtIndex(1).FindPropertyRelative("Starter").objectReferenceValue,
                Is.EqualTo(_adrian),
                "A starter can be named instead of given by instance ID.");

            SerializedProperty member = serialized.FindProperty("_members").GetArrayElementAtIndex(0);
            Assert.That(member.FindPropertyRelative("Character").objectReferenceValue, Is.EqualTo(_elena));
            Assert.That(Strings(member.FindPropertyRelative("Aliases")), Is.EqualTo(new[] { "boss", "supervisor" }));
            Assert.That(serialized.FindProperty("_anchor").objectReferenceValue, Is.EqualTo(_anchor.transform));

            Assert.That(component.HearingRange, Is.EqualTo(12f).Within(0.001f));
            Assert.That(serialized.FindProperty("_timing.LullSeconds.Override").boolValue, Is.True);
            Assert.That(serialized.FindProperty("_timing.LullSeconds.Value").floatValue, Is.EqualTo(45f).Within(0.001f));
            Assert.That(
                serialized.FindProperty("_spatial.GroupRadiusM.Override").boolValue,
                Is.False,
                "A key the request did not name keeps the server's default.");
            Assert.That(component.DriveGaze, Is.False);
            Assert.That(repeated["data"]?["changes"]?.Count(), Is.EqualTo(0));

            Undo.PerformUndo();
            Assert.That(
                _managerObject.GetComponent<ConvaiGroupConversation>(),
                Is.Null,
                "Configuring the group conversation must collapse into a single undo step.");
        }

        [Test]
        public void Apply_LeavesOmittedFieldsAsAuthored()
        {
            Configure(FullRequest(dryRun: false));

            // Zero finds the component the first call added.
            JObject response = Configure(new ConvaiConfigureGroupConversationRequest
            {
                Overrides = new[]
                {
                    new ConvaiGroupConversationOverrideInput { Key = "hearing_range_m", UseServerDefault = true }
                },
                DryRun = false
            });

            var component = _managerObject.GetComponent<ConvaiGroupConversation>();
            var serialized = new SerializedObject(component);
            Assert.That(
                response["data"]?["changes"]?.Values<string>(),
                Is.EqualTo(new[] { "hearing_range_m: the server's default" }));
            Assert.That(component.HearingRange, Is.EqualTo(10f).Within(0.001f));
            Assert.That(serialized.FindProperty("_sceneBrief").stringValue, Is.EqualTo(Brief));
            Assert.That(serialized.FindProperty("_timing.LullSeconds.Override").boolValue, Is.True);
            Assert.That(serialized.FindProperty("_topics").arraySize, Is.EqualTo(2));
        }

        [Test]
        public void Apply_RefusesTooManyAliasesAndWritesNothing()
        {
            ConvaiConfigureGroupConversationRequest request = FullRequest(dryRun: false);
            request.Members[0].Aliases = new[] { "a", "b", "c", "d", "e", "f" };

            JObject response = Configure(request);

            Assert.That(response.Value<bool>("success"), Is.False);
            Assert.That(FailureCode(response), Is.EqualTo("INVALID_ALIAS"));
            Assert.That(
                _managerObject.GetComponent<ConvaiGroupConversation>(),
                Is.Null,
                "A refused request must not apply the half of itself that was valid.");
        }

        [Test]
        public void Apply_RefusesATopicIdReservedForFreeTopicsAndWritesNothing()
        {
            ConvaiConfigureGroupConversationRequest request = FullRequest(dryRun: false);
            request.Topics[0].Id = "free-1";

            JObject response = Configure(request);

            Assert.That(response.Value<bool>("success"), Is.False);
            Assert.That(FailureCode(response), Is.EqualTo("INVALID_TOPIC"));
            Assert.That(_managerObject.GetComponent<ConvaiGroupConversation>(), Is.Null);
        }

        // A missing value must not read as 0: a 0 m hearing range would stop the conversation from ever starting.
        [TestCase("hearing_range", 3f, "UNKNOWN_OVERRIDE")]
        [TestCase("hearing_range_m", null, "INVALID_OVERRIDE")]
        public void Apply_RefusesABadOverrideAndWritesNothing(string key, float? value, string expectedCode)
        {
            ConvaiConfigureGroupConversationRequest request = FullRequest(dryRun: false);
            request.Overrides = new[] { new ConvaiGroupConversationOverrideInput { Key = key, Value = value } };

            JObject response = Configure(request);

            Assert.That(response.Value<bool>("success"), Is.False);
            Assert.That(FailureCode(response), Is.EqualTo(expectedCode));
            Assert.That(_managerObject.GetComponent<ConvaiGroupConversation>(), Is.Null);
        }

        [Test]
        public void Preview_NamesTheMissingBriefAndHandsFreeInput()
        {
            JObject response = Configure(new ConvaiConfigureGroupConversationRequest { DriveGaze = true });

            Assert.That(response.Value<bool>("success"), Is.True, response.ToString());
            Assert.That(response["data"]?.Value<bool>("complete"), Is.False);
            Assert.That(response["data"]?["requiredInputs"]?.Values<string>(), Does.Contain("sceneBrief"));
            Assert.That(response["data"]?["warnings"]?.Values<string>(),
                Does.Not.Contain(ConvaiGroupConversationValidation.MissingBriefWarning),
                "requiredInputs already names the brief");
            Assert.That(
                response["data"]?["warnings"]?.Values<string>().Any(warning => warning.Contains("push-to-talk")),
                Is.True,
                "The room's input mode is the other thing the connect refuses, and nothing else says so before Play Mode.");
        }

        [Test]
        public void Preview_DoesNotWarnAboutTheStoredValueItReplaces()
        {
            var component = _managerObject.AddComponent<ConvaiGroupConversation>();
            component.SceneBrief = Brief;
            component.PlayerDisplayName = new string('x', 70);

            JObject response = Configure(new ConvaiConfigureGroupConversationRequest
            {
                TargetInstanceId = Id(_managerObject), PlayerDisplayName = "Sam", DryRun = true
            });

            Assert.That(response.Value<bool>("success"), Is.True, response.ToString());
            Assert.That(response["data"]?["changes"]?.Values<string>(), Does.Contain("Player Name: Sam"));
            Assert.That(
                response["data"]?["warnings"]?.Values<string>().Any(warning => warning.Contains("Player Display Name")),
                Is.False,
                "the preview replaces the 70-character name, so it is not a problem to report");
            Assert.That(component.PlayerDisplayName, Has.Length.EqualTo(70), "a preview writes nothing");
        }

        private ConvaiConfigureGroupConversationRequest FullRequest(bool dryRun) => new()
        {
            TargetInstanceId = Id(_managerObject),
            SceneBrief = "  " + Brief + "  ",
            PlayerDisplayName = "the inspector",
            Topics = new[]
            {
                new ConvaiGroupConversationTopicInput
                {
                    Id = "t1", Text = "Why did line 2 stop?", StarterCharacterInstanceId = Id(_elena.gameObject)
                },
                new ConvaiGroupConversationTopicInput
                {
                    Text = "Is it safe to restart the line?", StarterCharacterName = "adrian"
                }
            },
            Members = new[]
            {
                new ConvaiGroupConversationMemberInput
                {
                    CharacterInstanceId = Id(_elena.gameObject), Aliases = new[] { "boss", " supervisor ", "" }
                }
            },
            AnchorInstanceId = Id(_anchor),
            Overrides = new[]
            {
                new ConvaiGroupConversationOverrideInput { Key = "hearing_range_m", Value = 12f },
                new ConvaiGroupConversationOverrideInput { Key = "lull_seconds", Value = 45f }
            },
            DriveGaze = false,
            DryRun = dryRun
        };

        private static JObject Configure(ConvaiConfigureGroupConversationRequest request) =>
            JObject.FromObject(ConvaiMcpTools.ConfigureGroupConversation(request));

        private static string FailureCode(JObject response) => response["data"]?.Value<string>("code");

        private static long Id(Object value) => ConvaiMcpEntityRef.ToToolId(value);

        private static IEnumerable<string> Strings(SerializedProperty array)
        {
            for (int i = 0; i < array.arraySize; i++) yield return array.GetArrayElementAtIndex(i).stringValue;
        }
    }
}
