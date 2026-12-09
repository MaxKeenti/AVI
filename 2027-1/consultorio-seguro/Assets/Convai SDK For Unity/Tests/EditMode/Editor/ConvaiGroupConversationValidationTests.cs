using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Convai.Domain.Types;
using Convai.Editor;
using Convai.Editor.Diagnostics;
using Convai.Runtime.Components;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Context;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Convai.Tests.EditMode.Editor
{
    public sealed class ConvaiGroupConversationValidationTests
    {
        private ConvaiRoomManager _room;
        private ConvaiGroupConversation _group;
        private ConvaiCharacter _secondCharacter;

        [SetUp]
        public void SetUp()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            ResetStatics();
            var host = new GameObject("Group Room");
            var manager = host.AddComponent<ConvaiManager>();
            _room = host.AddComponent<ConvaiRoomManager>();
            _group = host.AddComponent<ConvaiGroupConversation>();
            _group.SceneBrief = "Factory floor. Elena and Adrian discuss the stalled conveyor.";
            var first = new GameObject("Elena").AddComponent<ConvaiCharacter>();
            _secondCharacter = new GameObject("Adrian").AddComponent<ConvaiCharacter>();
            manager.SetCharactersToConnect(new[] { first, _secondCharacter });
            SetEnum("_turnTakingOptions.<Mode>k__BackingField", (int)ConversationInputMode.HandsFree);
            SetEnum("_visionContextMode", (int)ConvaiVisionContextMode.Off);
        }

        [TearDown]
        public void TearDown()
        {
            if (_room != null) Undo.ClearUndo(_room);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            ResetStatics();
        }

        [Test]
        public void HandsFreeRoom_OffersUsePushToTalk_AndTheFixIsUndoable()
        {
            ConvaiSetupFinding finding = Findings().Single(f => f.Id == "convai.group.push-to-talk");
            StringAssert.Contains("How The Player Talks", finding.Message);
            StringAssert.Contains("Push To Talk", finding.Message);
            foreach (string internalName in new[] { "PushToTalk", "HandsFree", "inputMode", "ConfigureRoom" })
                StringAssert.DoesNotContain(internalName, finding.Message);
            Assert.That(finding.FixLabel, Is.EqualTo("Use Push To Talk"));
            Assert.That(finding.Locate, Is.SameAs(_room));
            Assert.That(finding.LocateHint, Is.EqualTo("Conversation"));
            Undo.IncrementCurrentGroup();
            finding.Fix();
            Undo.FlushUndoRecordObjects();
            Assert.That(_room.EffectiveTurnTakingOptions.Mode, Is.EqualTo(ConversationInputMode.PushToTalk));
            Undo.PerformUndo();
            Assert.That(_room.EffectiveTurnTakingOptions.Mode, Is.EqualTo(ConversationInputMode.HandsFree));
        }

        [Test]
        public void VisionOnRoom_OffersTurnVisionOff_AndTheFixIsUndoable()
        {
            SetEnum("_visionContextMode", (int)ConvaiVisionContextMode.On);
            ConvaiSetupFinding finding = Findings().Single(f => f.Id == "convai.group.vision");
            Assert.That(finding.FixLabel, Is.EqualTo("Turn Vision Off"));
            Assert.That(finding.LocateHint, Is.EqualTo("Connection"));
            Undo.IncrementCurrentGroup();
            finding.Fix();
            Undo.FlushUndoRecordObjects();
            Assert.That(_room.EffectiveVisionContextEnabled, Is.False);
            Undo.PerformUndo();
            Assert.That(_room.EffectiveVisionContextEnabled, Is.True);
        }

        [Test]
        public void OneCharacter_IsCountedWithoutAPluralMarker()
        {
            _secondCharacter.gameObject.SetActive(false);
            string message = Findings().Single(f => f.Id == "convai.group.character-count").Message;
            StringAssert.Contains("would hold 1 Convai Character.", message);
            StringAssert.DoesNotContain("(s)", message);
        }

        [Test]
        public void Collect_WordsTheRoomFindingsForToolCallers()
        {
            SetEnum("_visionContextMode", (int)ConvaiVisionContextMode.On);
            var warnings = new List<string>();
            ConvaiGroupConversationValidation.Collect(_group.gameObject, _group, warnings);
            List<ConvaiSetupFinding> findings = Findings();

            // One message per finding, in order. Only the two Room Manager findings differ: a tool
            // caller is told which tool and argument fix them, a person which field.
            Assert.That(warnings.Count, Is.EqualTo(findings.Count));
            for (int i = 0; i < findings.Count; i++)
            {
                if (findings[i].Id is "convai.group.push-to-talk" or "convai.group.vision")
                    StringAssert.Contains("Convai.ConfigureRoom", warnings[i]);
                else
                    Assert.That(warnings[i], Is.EqualTo(findings[i].Message));
            }

            Assert.That(warnings, Has.Some.Contains("set inputMode to PushToTalk"));
            Assert.That(warnings, Has.Some.Contains("set visionMode to Off"));
        }

        [Test]
        public void Repair_AfterRoomDestroyed_DoesNothing()
        {
            ConvaiSetupFinding finding = Findings().Single(f => f.Id == "convai.group.push-to-talk");
            Object.DestroyImmediate(_room);
            Assert.DoesNotThrow(() => finding.Fix());
        }

        private List<ConvaiSetupFinding> Findings()
        {
            var findings = new List<ConvaiSetupFinding>();
            ConvaiGroupConversationValidation.CollectFindings(_group.gameObject, _group, findings);
            return findings;
        }

        private void SetEnum(string path, int value)
        {
            using var serialized = new SerializedObject(_room);
            SerializedProperty property = serialized.FindProperty(path);
            Assert.That(property, Is.Not.Null, path);
            property.intValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void ResetStatics() => typeof(ConvaiGroupConversation)
            .GetMethod("ResetStatics", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
    }
}
