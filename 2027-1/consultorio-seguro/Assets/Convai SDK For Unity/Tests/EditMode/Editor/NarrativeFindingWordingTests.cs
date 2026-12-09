using System.Linq;
using Convai.Editor.Inspectors;
using Convai.Modules.Narrative;
using Convai.Runtime.Components;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Convai.Tests.EditMode.Editor
{
    public sealed class NarrativeFindingWordingTests
    {
        [SetUp]
        public void SetUp() => EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        [TearDown]
        public void TearDown() => EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        [Test]
        public void UnboundTrigger_InspectorAndSceneUseTheToggleLabel()
        {
            var trigger = new GameObject("Unbound Trigger").AddComponent<ConvaiNarrativeDesignTrigger>();
            using var serialized = new SerializedObject(trigger);
            serialized.FindProperty("_autoFindCharacter").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            string message = NarrativeSetupTroubleshooter.EvaluateTrigger(trigger)
                .Single(f => f.Id == NarrativeSetupTroubleshooter.TriggerUnboundId).Message;
            StringAssert.Contains("Auto Resolve Character is off", message);
            StringAssert.Contains("turn on Auto Resolve Character", message);
            Assert.That(NarrativeSetupTroubleshooter.EvaluateScene()
                .Single(f => f.Id == "scene.narrative.trigger-unbound.Unbound Trigger").Message, Is.EqualTo(message));
        }

        [Test]
        public void MissingCharacter_DoesNotPointToDisabledRefresh()
        {
            var trigger = new GameObject("Unbound Trigger").AddComponent<ConvaiNarrativeDesignTrigger>();
            string message = NarrativeSetupTroubleshooter.EvaluateTrigger(trigger)
                .Single(f => f.Id == NarrativeSetupTroubleshooter.TriggerIdMissingId).Message;
            StringAssert.Contains("Assign a Convai Character with a Character ID", message);
            StringAssert.DoesNotContain("Refresh", message);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MissingTriggerId_OnlyAsksForRefreshWhenIdle(bool isFetching)
        {
            var host = new GameObject("No Trigger");
            host.SetActive(false);
            var character = host.AddComponent<ConvaiCharacter>();
            using (var characterView = new SerializedObject(character))
            {
                characterView.FindProperty("_characterId").stringValue = "00000000-0000-4000-8000-000000000001";
                characterView.ApplyModifiedPropertiesWithoutUndo();
            }
            var trigger = host.AddComponent<ConvaiNarrativeDesignTrigger>();
            using (var triggerView = new SerializedObject(trigger))
            {
                triggerView.FindProperty("_characterComponent").objectReferenceValue = character;
                triggerView.ApplyModifiedPropertiesWithoutUndo();
            }
            string message = NarrativeSetupTroubleshooter.EvaluateTrigger(trigger, isFetching)
                .Single(f => f.Id == NarrativeSetupTroubleshooter.TriggerIdMissingId).Message;
            if (isFetching)
            {
                StringAssert.Contains("Wait for the refresh to finish, then pick a trigger.", message);
                StringAssert.DoesNotContain("Refresh", message);
            }
            else StringAssert.Contains("Refresh", message);
            StringAssert.DoesNotContain("Fetch", message);
        }
    }
}
