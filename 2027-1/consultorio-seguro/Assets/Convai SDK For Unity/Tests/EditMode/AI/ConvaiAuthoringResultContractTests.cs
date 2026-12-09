using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.Embodiment.Semantics;
using Convai.Domain.Types;
using Convai.Editor.AI;
using Convai.Editor.Embodiment.AI;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Data;
using Convai.Modules.BodyAnimation.Editor.AI;
using Convai.Modules.BodyLanguage.Editor.AI;
using Convai.Modules.Emotion.Components;
using Convai.Modules.Emotion.Editor.AI;
using Convai.Modules.Emotion.Profiles;
using Convai.Modules.Gaze.Editor.AI;
using Convai.Modules.LipSync.Editor.AI;
using Convai.Modules.Narrative.Editor.AI;
using Convai.Runtime;
using Convai.Runtime.Components;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.AI
{
    public sealed class ConvaiAuthoringResultContractTests
    {
        private ConvaiMcpSceneFixture _scene;
        private QuietConsole _quiet;
        private readonly List<Object> _assets = new();

        [SetUp]
        public void SetUp()
        {
            _quiet = QuietConsole.HideWarnings();
            _scene = ConvaiMcpSceneFixture.Begin();
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                _scene.End();
                foreach (Object asset in _assets)
                    if (asset != null) Object.DestroyImmediate(asset);
                _assets.Clear();
            }
            finally { _quiet.Dispose(); }
        }

        [Test]
        public void EveryFeatureAuthoringToolReturnsTheSameOrderedSuccessFields() => AssertEveryToolShape(true);

        [Test]
        public void EveryFeatureAuthoringToolReturnsTheSameOrderedFailureFields() => AssertEveryToolShape(false);

        private void AssertEveryToolShape(bool success)
        {
            ConvaiCharacter character = Character("Contract", humanoid: true);
            long id = Id(character.gameObject);
            var manager = new GameObject("Manager").AddComponent<ConvaiManager>();
            long managerId = Id(manager.gameObject);
            var body = character.gameObject.AddComponent<ConvaiBodyAnimationController>();
            var config = Keep(ScriptableObject.CreateInstance<ConvaiBodyAnimationConfig>());
            var bodyProfile = Keep(ScriptableObject.CreateInstance<ConvaiBodyAnimationProfile>());
            bodyProfile.Initialize(null, config);
            AssignProfile(body, bodyProfile);
            var emotion = character.gameObject.AddComponent<ConvaiEmotionController>();
            var emotionProfile = Keep(ConvaiEmotionProfile.CreatePreset(CharacterDemeanor.Warm, null));
            AssignProfile(emotion, emotionProfile);
            const string lipProfile = "arkit";

            var calls = new (string Name, Func<long, object> Call)[]
            {
                ("ConfigureLipSync", target => ConvaiLipSyncMcpTools.Configure(new ConfigureLipSyncRequest { CharacterInstanceId = target, Profile = lipProfile })),
                ("ConfigureNarrative", target => ConvaiNarrativeMcpTools.Configure(new ConfigureNarrativeRequest { CharacterInstanceId = target })),
                ("ConfigureGaze", target => ConvaiGazeMcpTools.Configure(new ConfigureGazeRequest { CharacterInstanceId = target })),
                ("MarkGazeTarget", target => ConvaiGazeMcpTools.MarkTarget(new MarkGazeTargetRequest { GameObjectInstanceIds = new[] { target } })),
                ("ConfigureBodyLanguage", target => ConvaiBodyLanguageMcpTools.Configure(new ConfigureBodyLanguageRequest { CharacterInstanceId = target })),
                ("ConfigureBodyAnimation", target => ConvaiBodyAnimationMcpTools.Configure(new ConfigureBodyAnimationRequest { CharacterInstanceId = target, IncludeMovement = false })),
                ("ConfigureEmotion", target => ConvaiEmotionMcpTools.Configure(new ConfigureEmotionRequest { CharacterInstanceId = target })),
                ("ConfigureEmbodiment", target => ConvaiEmbodimentMcpTools.Configure(new ConfigureEmbodimentRequest { CharacterInstanceId = target, SetUpRig = false })),
                ("ConfigureActions", target => ConvaiMcpTools.ConfigureActions(new ConvaiConfigureActionsRequest { CharacterInstanceId = target })),
                ("ConfigureTranscripts", target => ConvaiMcpTools.ConfigureTranscripts(new ConvaiConfigureTranscriptsRequest { ManagerInstanceId = target == id ? managerId : target })),
                ("TuneBodyAnimationPersonality", target => ConvaiBodyAnimationMcpTools.Tune(new TuneBodyAnimationPersonalityRequest { CharacterInstanceId = target })),
                ("TuneEmotionPersonality", target => ConvaiEmotionMcpTools.Tune(new TuneEmotionPersonalityRequest { CharacterInstanceId = target }))
            };
            foreach ((string name, Func<long, object> call) in calls)
            {
                if (!success)
                {
                    AssertFailureShape(JObject.FromObject(call(long.MaxValue)), name);
                    continue;
                }

                JObject response = JObject.FromObject(call(id));
                AssertSuccessShape(response, name);
                var data = (JObject)response["data"];
                Assert.That(((JObject)data["details"]).Properties().Select(p => p.Name), Is.EqualTo(DetailKeys[name]), name);
                // The selector names the character GameObject in every tool that has one, never a component.
                if (data["characterInstanceId"].Type != JTokenType.Null)
                    Assert.That(data.Value<long>("characterInstanceId"), Is.EqualTo(id), name);
            }
        }

        private static readonly Dictionary<string, string[]> DetailKeys = new()
        {
            ["ConfigureLipSync"] = Array.Empty<string>(),
            ["ConfigureNarrative"] = new[] { "managerInstanceId", "backendWrites" },
            ["ConfigureGaze"] = new[] { "capabilities", "requestedCapabilities" },
            ["MarkGazeTarget"] = new[] { "results" },
            ["ConfigureBodyLanguage"] = new[] { "personality", "availablePersonalities" },
            ["ConfigureBodyAnimation"] = new[] { "checks", "movement" },
            ["ConfigureEmotion"] = new[] { "detection", "restingMood", "personality", "availablePersonalities" },
            ["ConfigureEmbodiment"] = new[] { "rig", "capabilities", "preset" },
            ["ConfigureActions"] = Array.Empty<string>(),
            ["ConfigureTranscripts"] = Array.Empty<string>(),
            ["TuneBodyAnimationPersonality"] = new[] { "current", "sharing" },
            ["TuneEmotionPersonality"] = new[] { "applied", "ownership", "requiresConsent", "createdAssetPath", "behaviour" }
        };

        [Test]
        public void CompletionDescribesTheRequestedWorkRatherThanCurrentRuntimeReadiness()
        {
            ConvaiCharacter supported = Character("Supported", humanoid: true);
            long id = Id(supported.gameObject);
            AssertComplete(ConvaiGazeMcpTools.Configure(new ConfigureGazeRequest { CharacterInstanceId = id }), true);
            AssertComplete(ConvaiBodyLanguageMcpTools.Configure(new ConfigureBodyLanguageRequest { CharacterInstanceId = id }), true);
            AssertComplete(ConvaiBodyAnimationMcpTools.Configure(new ConfigureBodyAnimationRequest
                { CharacterInstanceId = id, IncludeMovement = false, AutoJogDistanceMeters = 12f }), false);

            ConvaiCharacter bare = Character("Bare");
            long bareId = Id(bare.gameObject);
            AssertComplete(ConvaiEmbodimentMcpTools.Configure(new ConfigureEmbodimentRequest
                { CharacterInstanceId = bareId, SetUpRig = false }), true);
            AssertComplete(ConvaiEmbodimentMcpTools.Configure(new ConfigureEmbodimentRequest
                { CharacterInstanceId = bareId, SetUpRig = true }), true);
            foreach (bool dryRun in new[] { true, false })
                AssertComplete(ConvaiGazeMcpTools.Configure(new ConfigureGazeRequest
                    { CharacterInstanceId = bareId, DryRun = dryRun }), false);

            ConvaiCharacter face = Character("Face");
            var mesh = Keep(new Mesh { vertices = new[] { Vector3.zero, Vector3.up, Vector3.right }, triangles = new[] { 0, 1, 2 } });
            mesh.AddBlendShapeFrame("jawOpen", 100f, new Vector3[3], new Vector3[3], new Vector3[3]);
            face.gameObject.AddComponent<SkinnedMeshRenderer>().sharedMesh = mesh;
            foreach (bool dryRun in new[] { true, false })
            {
                JObject response = JObject.FromObject(ConvaiEmotionMcpTools.Configure(new ConfigureEmotionRequest
                    { CharacterInstanceId = Id(face.gameObject), EmotionDetection = EmotionDetectionMode.Off, DryRun = dryRun }));
                AssertComplete(response, true);
                Assert.That(response["data"]?["readiness"]?.Value<string>("state"),
                    Is.EqualTo(dryRun ? "NotInstalled" : "Inert"));
            }
        }

        internal static void AssertSuccessShape(JObject response, string tool)
        {
            Assert.That(response.Value<bool>("success"), Is.True, tool + ": " + response);
            var data = (JObject)response["data"];
            Assert.That(data.Properties().Select(p => p.Name), Is.EqualTo(new[]
            {
                "dryRun", "complete", "changes", "blockers", "requiredInputs", "warnings", "notes", "readiness",
                "characterInstanceId", "componentInstanceId", "affectedInstanceIds", "details", "sceneDirty", "sceneSaved", "nextSteps"
            }), tool);
            foreach (string key in new[] { "changes", "blockers", "requiredInputs", "warnings", "notes", "affectedInstanceIds", "nextSteps" })
                Assert.That(data[key].Type, Is.EqualTo(JTokenType.Array), tool + "." + key);
            Assert.That(data["details"].Type, Is.EqualTo(JTokenType.Object), tool);
            Assert.That(data["affectedInstanceIds"]!.Values<long>().Distinct().Count(), Is.EqualTo(data["affectedInstanceIds"]!.Count()), tool);
            Assert.That(data["affectedInstanceIds"]!.Values<long>(), Has.None.EqualTo(0L), tool);
            if (data["readiness"].Type != JTokenType.Null)
                Assert.That(((JObject)data["readiness"]).Properties().Select(p => p.Name),
                    Is.EqualTo(new[] { "state", "isWorking", "blocker", "message" }), tool);
        }

        internal static void AssertFailureShape(JObject response, string tool)
        {
            Assert.That(response.Value<bool>("success"), Is.False, tool + ": " + response);
            var data = (JObject)response["data"];
            Assert.That(data.Properties().Select(p => p.Name), Is.EqualTo(new[] { "code", "details", "nextSteps" }), tool);
            Assert.That(data.Value<string>("code"), Is.Not.Null.And.Not.Empty, tool);
            Assert.That(data["details"].Type, Is.EqualTo(JTokenType.Object), tool);
            Assert.That(data["nextSteps"].Type, Is.EqualTo(JTokenType.Array), tool);
        }

        private static void AssertComplete(object result, bool expected)
        {
            JObject response = result as JObject ?? JObject.FromObject(result);
            AssertSuccessShape(response, "completion");
            Assert.That(response["data"]?.Value<bool>("complete"), Is.EqualTo(expected), response.ToString());
        }

        private ConvaiCharacter Character(string name, bool humanoid = false)
        {
            var host = new GameObject(name);
            var character = host.AddComponent<ConvaiCharacter>();
            if (humanoid)
            {
                Avatar avatar = Keep(HumanoidRigFixture.BuildAvatar(host, _scene.TestScene));
                Assert.That(avatar, Is.Not.Null);
                host.AddComponent<Animator>().avatar = avatar;
            }
            return character;
        }

        private T Keep<T>(T asset) where T : Object { _assets.Add(asset); return asset; }
        private static long Id(Object value) => ConvaiMcpEntityRef.ToToolId(value);
        private static void AssignProfile(Component controller, Object profile)
        {
            var serialized = new SerializedObject(controller);
            serialized.FindProperty("profile").objectReferenceValue = profile;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
