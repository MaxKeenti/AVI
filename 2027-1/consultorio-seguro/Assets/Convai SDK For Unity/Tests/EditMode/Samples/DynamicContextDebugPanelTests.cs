using System.Linq;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Sample.UI.DynamicContext;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Samples
{
    public sealed class DynamicContextDebugPanelTests
    {
        private const string ApplyAdvancedUpdate = "Apply Advanced Update";

        [Test]
        public void AdvancedUpdate_ReportsWhetherApplySentIt_AndLeavesAttentionOutByDefault()
        {
            var hub = new EventHub(new ImmediateUnityScheduler());
            var connection = new MockRoomConnectionService();
            var characterObject = new GameObject("Character");
            var panelObject = new GameObject("Panel", typeof(RectTransform));
            try
            {
                ConvaiCharacter character;
                // Edit Mode has no ConvaiManager, so OnValidate warns when the component is added.
                using (QuietConsole.HideWarnings()) character = characterObject.AddComponent<ConvaiCharacter>();
                character.Configure("char-1", "Npc");
                character.InjectDependencies(new ConvaiCharacterDependencies(
                    hub, connection, new MockRoomAudioService(), new MockAgentRegistry(), new TestLogger()));
                var panel = panelObject.AddComponent<DynamicContextDebugPanel>();
                panel.EnsureUiBuilt();
                panel.SetCharacter(character);

                Assert.That(Texts(panelObject), Has.Some.Contains("Delivery: held until the character is ready"));
                Click(panelObject, ApplyAdvancedUpdate);
                Assert.That(Texts(panelObject), Has.Some.StartsWith("Advanced update not sent"),
                    "a raw update before the character is ready is dropped, and the panel must say so");

                connection.RaiseConnected();
                hub.Publish(CharacterReady.Create("char-1", "participant-char-1"));
                connection.NotTarget = _ => true;
                Click(panelObject, "Flush");
                Click(panelObject, ApplyAdvancedUpdate);
                Assert.That(Texts(panelObject), Has.Some.StartsWith("Advanced update not sent"),
                    "a raw update for a character that is not the conversation target is dropped too");
                Assert.That(connection.SentDynamicContextUpdates, Is.Empty);

                connection.NotTarget = null;
                Click(panelObject, ApplyAdvancedUpdate);
                Assert.That(Texts(panelObject), Has.Some.StartsWith("Advanced update sent"));
                Assert.That(connection.SentDynamicContextUpdates, Has.Count.EqualTo(1));
                Assert.That(connection.SentDynamicContextUpdates[0].Text,
                    Is.EqualTo("Scene state: dynamic context debug panel is active."));
                Assert.That(connection.SentDynamicContextUpdates[0].CurrentAttentionObject, Is.Null,
                    "the sample attention name is not an action-config object here and would reject the update");

                panel.SetCharacter(character);
                Assert.That(Texts(panelObject), Has.Some.Contains("Delivery: sent to this character"));
            }
            finally
            {
                Object.DestroyImmediate(panelObject);
                Object.DestroyImmediate(characterObject);
            }
        }

        private static void Click(GameObject root, string label) =>
            root.GetComponentsInChildren<Button>(true)
                .Single(button => button.GetComponentInChildren<TMP_Text>().text == label)
                .onClick.Invoke();

        private static string[] Texts(GameObject root) =>
            root.GetComponentsInChildren<TMP_Text>(true).Select(text => text.text).ToArray();
    }
}
