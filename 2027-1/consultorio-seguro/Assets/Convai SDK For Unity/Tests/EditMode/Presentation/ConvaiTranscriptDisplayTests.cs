using System;
using System.Collections.Generic;
using System.Reflection;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Runtime.Components;
using Convai.Runtime.Facades;
using Convai.Runtime.Transcripts;
using Convai.Runtime.UI;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Presentation
{
    public sealed class ConvaiTranscriptDisplayTests
    {
        private readonly List<GameObject> _createdObjects = new();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in _createdObjects)
                if (go != null)
                    Object.DestroyImmediate(go);
            _createdObjects.Clear();
        }

        // Without it a sentence of a reply the game cleared would stay on the character's label.
        [Test]
        public void CaptionsMode_ACaptionClearedWhileItIsSpoken_LeavesTheLabel()
        {
            var hub = new EventHub(new ImmediateUnityScheduler());
            using var engine = new RoomTranscriptEngine(hub);
            using var transcripts = new ConvaiTranscripts(engine);
            GameObject host = Track(new GameObject("Character"));
            ConvaiCharacter character = host.AddComponent<ConvaiCharacter>();
            character.Configure("npc-1", "Camila");
            ConvaiTranscriptDisplay display = host.AddComponent<ConvaiTranscriptDisplay>();
            TextMeshProUGUI label = Track(new GameObject("Label", typeof(RectTransform)))
                .AddComponent<TextMeshProUGUI>();
            display.TranscriptText = label;
            Bind(display, character, transcripts);

            hub.Publish(new CharacterTranscriptReceived(
                "npc-1",
                "Camila",
                "First line. Second line.",
                TranscriptLifecycle.Streaming,
                participantId: "participant-1",
                turnId: "reply-1",
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview));
            hub.Publish(CharacterSpokenLine.Create("participant-1", "First line.", characterId: "npc-1",
                turnId: "reply-1"));
            Assert.AreEqual("First line.", label.text);

            transcripts.ClearHistory();

            Assert.That(label.text, Is.Empty);
        }

        [Test]
        public void CaptionsMode_OptionalTimeoutRestartsOnUpdatesAndClearsWithoutChangingHistory()
        {
            var hub = new EventHub(new ImmediateUnityScheduler());
            using var engine = new RoomTranscriptEngine(hub);
            using var transcripts = new ConvaiTranscripts(engine);
            GameObject host = Track(new GameObject("TimedCharacter"));
            ConvaiCharacter character = host.AddComponent<ConvaiCharacter>();
            character.Configure("npc-1", "Camila");
            ConvaiTranscriptDisplay display = host.AddComponent<ConvaiTranscriptDisplay>();
            TextMeshProUGUI label = Track(new GameObject("Label", typeof(RectTransform)))
                .AddComponent<TextMeshProUGUI>();
            display.TranscriptText = label;
            float now = 10f;
            SetField(display, "_clearAfterSeconds", 3f);
            SetField(display, "_unscaledTime", (Func<float>)(() => now));
            Bind(display, character, transcripts);
            hub.Publish(CharacterSpokenLine.Create("participant-1", "First line.", characterId: "npc-1",
                turnId: "reply-1"));
            now = 12f;
            hub.Publish(CharacterSpokenLine.Create("participant-1", "Next line.", characterId: "npc-1",
                turnId: "reply-1"));
            now = 14f;
            typeof(ConvaiTranscriptDisplay).GetMethod("ExpireCaption", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(display, null);
            Assert.AreEqual("First line. Next line.", label.text, "The update restarted the timeout.");

            now = 15f;
            typeof(ConvaiTranscriptDisplay).GetMethod("ExpireCaption", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(display, null);

            Assert.That(label.text, Is.Empty);
            Assert.That(transcripts.CurrentCaptions.Captions, Has.Length.EqualTo(1),
                "Hiding a view does not clear its source caption.");
        }

        // What the display does once it finds the active manager's transcripts; Awake does not run in Edit Mode.
        private static void Bind(ConvaiTranscriptDisplay display, ConvaiCharacter character,
            ConvaiTranscripts transcripts)
        {
            SetField(display, "_character", character);
            SetField(display, "_boundTranscripts", transcripts);
            MethodInfo resubscribe = typeof(ConvaiTranscriptDisplay).GetMethod("Resubscribe",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(resubscribe);
            resubscribe.Invoke(display, null);
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, name);
            field.SetValue(target, value);
        }

        private GameObject Track(GameObject gameObject)
        {
            _createdObjects.Add(gameObject);
            return gameObject;
        }
    }
}
