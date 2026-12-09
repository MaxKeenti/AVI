using System;
using System.Collections.Generic;
using System.Reflection;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Runtime.Facades;
using Convai.Runtime.Transcripts;
using Convai.Sample.Events;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Samples
{
    /// <summary>
    ///     The reference transcript listener renders plain text, follows the player's Transcript setting and
    ///     rebinds when the manager's transcripts change.
    /// </summary>
    public sealed class TranscriptListenerSampleTests
    {
        private readonly List<GameObject> _createdObjects = new();
        private readonly List<IDisposable> _disposables = new();
        private TranscriptListenerSample _sample;
        private TextMeshProUGUI _label;

        [SetUp]
        public void SetUp()
        {
            _sample = Track(new GameObject("TranscriptListenerSample")).AddComponent<TranscriptListenerSample>();
            _label = Track(new GameObject("Label", typeof(RectTransform))).AddComponent<TextMeshProUGUI>();
            FieldInfo field = typeof(TranscriptListenerSample).GetField("transcriptText",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field);
            field.SetValue(_sample, _label);
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _disposables.Count - 1; i >= 0; i--) _disposables[i].Dispose();
            _disposables.Clear();
            foreach (GameObject go in _createdObjects)
                if (go != null)
                    Object.DestroyImmediate(go);
            _createdObjects.Clear();
        }

        [Test]
        public void Enabled_ShowsTranscriptTextAsPlainText()
        {
            _label.richText = true;

            InvokeLifecycle("OnEnable");

            Assert.IsFalse(_label.richText, "Model output must not be read as markup.");
        }

        [Test]
        public void PresentationOff_EmptiesTheLabelAndStopsUpdating_AndOnReplaysTheHistory()
        {
            ConvaiTranscripts transcripts = CreateTranscripts(out EventHub hub);
            _sample.Bind(transcripts);
            Reply(hub, "First reply.", "reply-1");
            StringAssert.EndsWith(": First reply.", _label.text);

            transcripts.SetPresentationEnabled(false);
            Assert.That(_label.text, Is.Empty);
            Reply(hub, "Second reply.", "reply-2");
            Assert.That(_label.text, Is.Empty, "Nothing shows while the player has transcripts turned off.");

            transcripts.SetPresentationEnabled(true);
            StringAssert.EndsWith(": Second reply.", _label.text);
        }

        [Test]
        public void Rebound_ShowsOnlyTheNewTranscripts()
        {
            ConvaiTranscripts first = CreateTranscripts(out EventHub firstHub);
            ConvaiTranscripts second = CreateTranscripts(out EventHub secondHub);

            _sample.Bind(first);
            _sample.Bind(second);
            Reply(firstHub, "From the old manager.", "reply-old");

            Assert.That(_label.text, Is.Empty);
            Reply(secondHub, "From the new manager.", "reply-new");
            StringAssert.EndsWith(": From the new manager.", _label.text);
        }

        private ConvaiTranscripts CreateTranscripts(out EventHub hub)
        {
            hub = new EventHub(new ImmediateUnityScheduler());
            var engine = new RoomTranscriptEngine(hub);
            var transcripts = new ConvaiTranscripts(engine);
            _disposables.Add(engine);
            _disposables.Add(transcripts);
            return transcripts;
        }

        private static void Reply(EventHub hub, string text, string turnId)
        {
            hub.Publish(CharacterTranscriptReceived.Create("npc-1", "Camila", text, true, turnId: turnId));
            hub.Publish(CharacterTurnCompleted.Create("npc-1", string.Empty, false, turnId: turnId));
        }

        private void InvokeLifecycle(string name)
        {
            MethodInfo method = typeof(TranscriptListenerSample).GetMethod(name,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, name);
            method.Invoke(_sample, null);
        }

        private GameObject Track(GameObject gameObject)
        {
            _createdObjects.Add(gameObject);
            return gameObject;
        }
    }
}
