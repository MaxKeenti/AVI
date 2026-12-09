using System;
using System.Linq;
using System.Reflection;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.Models;
using Convai.Editor.AI;
using Convai.Modules.LipSync.Editor.AI;
using Convai.Modules.Narrative;
using Convai.Modules.Narrative.Editor.AI;
using Convai.Runtime.Components;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Convai.Tests.EditMode.AI
{
    public sealed class ConvaiMcpAdvancedToolTests
    {
        private ConvaiMcpSceneFixture _sceneFixture;

        /// <summary>The scene this test owns, opened and put back by the fixture.</summary>
        private Scene TestScene => _sceneFixture.TestScene;

        [SetUp]
        public void SetUp()
        {
            _sceneFixture = ConvaiMcpSceneFixture.Begin();
            ConvaiMcpTools.TraceRuntimeEvents(new ConvaiRuntimeTraceRequest { Operation = ConvaiRuntimeTraceOperation.Clear });
        }

        [TearDown]
        public void TearDown()
        {
            _sceneFixture.End();
        }

        [Test]
        public void ConfigureNarrative_DryRunApplyAndRepeatPreserveEntries()
        {
            // The character has no ConvaiManager, so ConvaiCharacter.OnValidate warns by design.
            using QuietConsole quiet = QuietConsole.HideWarnings();
            GameObject target = new("NPC");
            target.AddComponent<ConvaiCharacter>();
            var request = new ConfigureNarrativeRequest
            {
                CharacterInstanceId = ConvaiMcpEntityRef.ToToolId(target),
                Sections = new[] { new NarrativeSectionInput { SectionId = " intro ", SectionName = "Introduction" } },
                TemplateKeys = new[] { new NarrativeTemplateKeyInput { Key = " coin_count ", Value = "0" } },
                Triggers = new[] { new NarrativeTriggerInput { TriggerId = " celebrate ", TriggerName = "Celebrate", ActivationMode = TriggerActivationMode.Manual } },
                DryRun = true
            };

            JObject preview = Json(ConvaiNarrativeMcpTools.Configure(request));
            Assert.That(preview.Value<bool>("success"), Is.True);
            Assert.That(target.GetComponent<ConvaiNarrativeDesignManager>(), Is.Null);

            request.DryRun = false;
            JObject applied = Json(ConvaiNarrativeMcpTools.Configure(request));
            JObject repeated = Json(ConvaiNarrativeMcpTools.Configure(request));
            ConvaiNarrativeDesignManager manager = target.GetComponent<ConvaiNarrativeDesignManager>();
            Assert.That(applied.Value<bool>("success"), Is.True);
            Assert.That(manager, Is.Not.Null);
            Assert.That(manager.SectionConfigs.Single().SectionId, Is.EqualTo("intro"));
            Assert.That(manager.TemplateKeyConfigs.Single().Key, Is.EqualTo("coin_count"));
            Assert.That(target.GetComponents<ConvaiNarrativeDesignTrigger>(), Has.Length.EqualTo(1));
            Assert.That(repeated["data"]?["changes"]?.Count(), Is.EqualTo(0));
        }

        [Test]
        public void DiagnoseNarrative_CharacterWithoutManager_IsNotReadyWithManagerMissingError()
        {
            using QuietConsole quiet = QuietConsole.HideWarnings();
            GameObject target = new("NPC");
            target.AddComponent<ConvaiCharacter>();

            JObject result = Json(ConvaiNarrativeMcpTools.Diagnose(
                new DiagnoseNarrativeRequest { CharacterInstanceId = ConvaiMcpEntityRef.ToToolId(target) }));

            Assert.That(result.Value<bool>("success"), Is.True);
            Assert.That(result["data"]?.Value<bool>("ready"), Is.False);
            JToken issue = result["data"]?["issues"]?.Single();
            Assert.That(issue?.Value<string>("code"), Is.EqualTo("convai.narrative.manager.missing"));
            Assert.That(issue?.Value<string>("severity"), Is.EqualTo("Error"));
        }

        [Test]
        public void DiagnoseLipSync_CharacterWithoutComponent_IsNotReadyWithNotInstalledFinding()
        {
            using QuietConsole quiet = QuietConsole.HideWarnings();
            GameObject target = new("NPC");
            target.AddComponent<ConvaiCharacter>();

            JObject result = Json(ConvaiLipSyncMcpTools.Diagnose(
                new DiagnoseLipSyncRequest { CharacterInstanceId = ConvaiMcpEntityRef.ToToolId(target) }));

            Assert.That(result.Value<bool>("success"), Is.True);
            Assert.That(result["data"]?.Value<bool>("ready"), Is.False);
            JToken issue = result["data"]?["issues"]?.Single();
            Assert.That(issue?.Value<string>("code"), Is.EqualTo("convai.lipsync.not-installed"));
            Assert.That(issue?.Value<string>("severity"), Is.EqualTo("Error"));
            Assert.That(issue?.Value<bool>("autoFixable"), Is.True);
        }

        [Test]
        public void RuntimeTrace_IsBoundedAndTranscriptCaptureDefaultsOff()
        {
            Type traceType = typeof(ConvaiMcpTools).Assembly.GetType("Convai.Editor.AI.ConvaiRuntimeEventTrace");
            MethodInfo add = traceType?.GetMethod("Add", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(add, Is.Not.Null);
            for (int i = 0; i < 300; i++) add.Invoke(null, new object[] { "CharacterReady", "Session", null });

            JObject response = Json(ConvaiMcpTools.TraceRuntimeEvents(new ConvaiRuntimeTraceRequest
            {
                Operation = ConvaiRuntimeTraceOperation.Read,
                Limit = 256
            }));

            Assert.That(response["data"]?.Value<int>("capacity"), Is.EqualTo(256));
            Assert.That(response["data"]?.Value<int>("count"), Is.EqualTo(256));
            Assert.That(response["data"]?.Value<bool>("captureTranscripts"), Is.False);
            Assert.That(response.ToString(), Does.Not.Contain("transcriptText\": \"secret"));
        }

        [Test]
        public void RuntimeTrace_NeverRecordsSpokenLineText_AndRecordsEntryTextOnlyWithTranscriptCapture()
        {
            const BindingFlags Private = BindingFlags.Static | BindingFlags.NonPublic;
            MethodInfo handleSpokenLine = typeof(ConvaiRuntimeEventTrace).GetMethod("HandleSpokenLine", Private);
            MethodInfo handleBatch = typeof(ConvaiRuntimeEventTrace).GetMethod("HandleTranscriptBatch", Private);
            FieldInfo capture = typeof(ConvaiRuntimeEventTrace).GetField("_captureTranscripts", Private);
            Assert.That(new object[] { handleSpokenLine, handleBatch, capture }, Has.None.Null);

            const string lineText = "<line-placeholder>";
            const string entryText = "<entry-placeholder>";
            TranscriptChangeBatch batch = TranscriptBatchFixture.TypedMessageBatch(entryText);
            Assert.That(batch, Is.Not.Null);
            try
            {
                handleSpokenLine.Invoke(null, new object[]
                {
                    CharacterSpokenLine.Create("participant-1", lineText, characterId: "char-1")
                });
                handleBatch.Invoke(null, new object[] { batch });
                string withoutCapture = Json(ConvaiMcpTools.TraceRuntimeEvents(new ConvaiRuntimeTraceRequest())).ToString();

                capture.SetValue(null, true);
                handleSpokenLine.Invoke(null, new object[]
                {
                    CharacterSpokenLine.Create("participant-1", lineText, characterId: "char-1")
                });
                handleBatch.Invoke(null, new object[] { batch });
                JObject withCapture = Json(ConvaiMcpTools.TraceRuntimeEvents(new ConvaiRuntimeTraceRequest()));

                Assert.That(withoutCapture, Does.Not.Contain(lineText).And.Not.Contain(entryText));
                Assert.That(withCapture.ToString(), Does.Not.Contain(lineText));
                JToken[] entries = withCapture["data"]?["entries"]?.ToArray() ?? Array.Empty<JToken>();
                Assert.That(entries.Where(entry => entry.Value<string>("eventType") ==
                        ConvaiRuntimeEventTrace.CharacterSpokenLineEvent)
                    .Select(entry => entry.Value<int>("textLength")),
                    Is.EqualTo(new[] { lineText.Length, lineText.Length }));
                Assert.That(entries.Where(entry => entry.Value<string>("eventType") ==
                        ConvaiRuntimeEventTrace.TranscriptEntryChangedEvent)
                    .Select(entry => entry.Value<string>("transcriptText")),
                    Is.EqualTo(Enumerable.Repeat(string.Empty, batch.Changes.Count)
                        .Concat(Enumerable.Repeat(entryText, batch.Changes.Count))),
                    "Entry text is kept only for changes recorded while transcript capture is on.");
            }
            finally
            {
                capture.SetValue(null, false);
            }
        }

        [Test]
        public void RuntimeTrace_StartInEditModeRefusesWithoutChangingPlayMode()
        {
            bool wasPlaying = EditorApplication.isPlaying;

            JObject response = Json(ConvaiMcpTools.TraceRuntimeEvents(new ConvaiRuntimeTraceRequest
            {
                Operation = ConvaiRuntimeTraceOperation.Start
            }));

            Assert.That(response.Value<bool>("success"), Is.False);
            Assert.That(response["data"]?.Value<string>("code"), Is.EqualTo("PLAY_MODE_REQUIRED"));
            Assert.That(EditorApplication.isPlaying, Is.EqualTo(wasPlaying));
        }

        private static JObject Json(object value) => JObject.FromObject(value);

    }
}
