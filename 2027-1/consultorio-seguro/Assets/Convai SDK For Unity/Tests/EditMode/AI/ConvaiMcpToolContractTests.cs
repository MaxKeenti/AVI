using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Convai.Runtime.Configuration;
using Convai.Runtime.Facades;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor.Events;
using UnityEngine.Events;

namespace Convai.Tests.EditMode.AI
{
    public sealed class ConvaiMcpToolContractTests
    {
        [Test]
        public void UnityEventUnwiredQueryHandlesNullEmptyAndPersistentListeners()
        {
            Assert.That(Convai.Editor.Actions.ConvaiActionsAuthoringDefaults.IsUnityEventUnwired(null), Is.True);

            var emptyEvent = new UnityEvent();
            Assert.That(Convai.Editor.Actions.ConvaiActionsAuthoringDefaults.IsUnityEventUnwired(emptyEvent), Is.True);

            var wiredEvent = new UnityEvent();
            UnityEventTools.AddPersistentListener(wiredEvent, PersistentListener);
            Assert.That(Convai.Editor.Actions.ConvaiActionsAuthoringDefaults.IsUnityEventUnwired(wiredEvent), Is.False);
        }

        [Test]
        public void PackagedDocumentationNamesEveryCatalogTool()
        {
            string packageRoot = Convai.Editor.ConvaiSdkLocation.SdkRoot;
            Assert.That(packageRoot, Is.Not.Null.And.Not.Empty);

            const string relativePath = "AgentSkills/convai-unity-sdk/resources/foundation-tools.md";
            string contents = File.ReadAllText(Path.Combine(packageRoot, relativePath));
            foreach (string toolId in Convai.Editor.ConvaiMcpToolCatalog.All)
                Assert.That(contents, Does.Contain(toolId), $"{relativePath} is missing {toolId}.");
        }

        [Test]
        public void RuntimeTraceSubscribesOnlyToExistingConvaiEventsMembers()
        {
            string[] missingEventNames = Convai.Editor.AI.ConvaiRuntimeEventTrace.SubscribedEventNames
                .Where(eventName => typeof(ConvaiEvents).GetEvent(eventName) == null)
                .ToArray();

            Assert.That(
                missingEventNames,
                Is.Empty,
                $"Runtime trace references missing ConvaiEvents members: {string.Join(", ", missingEventNames)}");
            Assert.That(Convai.Editor.AI.ConvaiRuntimeEventTrace.SubscribedEventNames,
                Has.None.Contains("Transcript"),
                "Transcript capture reads ConvaiManager.Transcripts and spoken lines, not raw transcript events.");
        }

        [Test]
        public void ProjectStatusReturnsCredentialStateWithoutApiKeyField()
        {
            object response = Convai.Editor.AI.ConvaiMcpTools.GetProjectStatus();
            object data = ReadProperty(response, "data");
            string[] propertyNames = data.GetType()
                .GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Select(property => property.Name)
                .ToArray();

            Assert.That((bool)ReadProperty(response, "success"), Is.True);
            Assert.That(propertyNames, Does.Contain("credentialsConfigured"));
            Assert.That(propertyNames, Does.Contain("pipelineVersion"));
            Assert.That(propertyNames, Does.Not.Contain("apiKey").IgnoreCase);
            // The version and accepted input fingerprint are pinned together by
            // ConvaiMcpInputContractTests against skill-manifest.json.
        }

        [TestCase("", ConvaiAuthMode.AuthToken, "https://auth.example.com/convai-token", true)]
        [TestCase("", ConvaiAuthMode.AuthToken, "", false)]
        [TestCase("stored-editor-key", ConvaiAuthMode.AuthToken, "", false)]
        [TestCase("stored-editor-key", ConvaiAuthMode.ApiKey, "", true)]
        [TestCase("", ConvaiAuthMode.ApiKey, "https://auth.example.com/convai-token", false)]
        public void CredentialReadinessFollowsTheSelectedAuthMode(
            string apiKey, ConvaiAuthMode authMode, string authTokenEndpoint, bool expectedConfigured)
        {
            WithCredentials(apiKey, authMode, authTokenEndpoint, () =>
            {
                object status = ReadProperty(Convai.Editor.AI.ConvaiMcpTools.GetProjectStatus(), "data");
                Assert.That((bool)ReadProperty(status, "credentialsConfigured"), Is.EqualTo(expectedConfigured));

                // Project scope holds only the credential check; scene scope reports unrelated scene findings too.
                JObject validation = JObject.FromObject(Convai.Editor.AI.ConvaiMcpTools.ValidateSetup(
                    new Convai.Editor.AI.ConvaiValidationRequest
                    {
                        Scope = Convai.Editor.AI.ConvaiValidationScope.Project
                    }));
                string[] warnings = validation["data"]?["warnings"]?.Values<string>().ToArray() ?? Array.Empty<string>();
                string[] nextSteps = validation["data"]?["nextSteps"]?.Values<string>().ToArray() ?? Array.Empty<string>();
                Assert.That(warnings.Length, Is.EqualTo(expectedConfigured ? 0 : 1));
                Assert.That(nextSteps.Count(step => step.Contains("Auth Token")), Is.EqualTo(expectedConfigured ? 0 : 1));

                JObject diagnosis = JObject.FromObject(Convai.Editor.AI.ConvaiMcpTools.DiagnoseConversation(
                    new Convai.Editor.AI.ConvaiDiagnoseConversationRequest()));
                string[] issueCodes = diagnosis["data"]?["issues"]?.Select(issue => issue.Value<string>("code")).ToArray()
                                      ?? Array.Empty<string>();
                Assert.That(
                    diagnosis["data"]?["configuration"]?.Value<bool>("credentialsConfigured"),
                    Is.EqualTo(expectedConfigured));
                Assert.That(issueCodes.Contains("PROJECT_CREDENTIALS_MISSING"), Is.EqualTo(!expectedConfigured));

                JObject setup = JObject.FromObject(Convai.Editor.AI.ConvaiMcpTools.SetupConversationScene(
                    new Convai.Editor.AI.ConvaiSetupConversationSceneRequest
                    {
                        CharacterId = "69090ea4-0c5e-11f1-9d63-42010a7be02c",
                        DryRun = true
                    }));
                string[] setupWarnings = setup["data"]?["warnings"]?.Values<string>().ToArray() ?? Array.Empty<string>();
                Assert.That(setup["data"]?.Value<bool>("complete"), Is.EqualTo(expectedConfigured));
                Assert.That(setupWarnings.Count(warning => warning.Contains("credentials")), Is.EqualTo(expectedConfigured ? 0 : 1));
            });
        }

        [Test]
        public void ProjectValidationWarnsWhenTheCachedKeyValidationFailed()
        {
            const string apiKey = "failed-validation-test-key";
            WithCredentials(apiKey, ConvaiAuthMode.ApiKey, "", () =>
            {
                Convai.Runtime.Configuration.ConvaiSettings settings = Convai.Runtime.Configuration.ConvaiSettings.Instance;
                string cacheKey = Convai.Editor.Settings.Services.ApiKeyValidationService.CacheKey(
                    apiKey, settings.ApiEnvironment, settings.RestBaseUrlOverride);
                Convai.Editor.Settings.Services.ApiKeyValidationService.StoreResult(
                    apiKey, settings.ApiEnvironment, settings.RestBaseUrlOverride,
                    new Convai.Editor.Settings.Services.ApiKeyValidationResult(false, "Unauthorized"));
                try
                {
                    JObject validation = JObject.FromObject(Convai.Editor.AI.ConvaiMcpTools.ValidateSetup(
                        new Convai.Editor.AI.ConvaiValidationRequest
                        {
                            Scope = Convai.Editor.AI.ConvaiValidationScope.Project
                        }));
                    Assert.That(validation["data"]?["warnings"]?.Values<string>().ToArray(), Has.Length.EqualTo(1));
                }
                finally
                {
                    UnityEditor.SessionState.EraseString(cacheKey);
                    UnityEditor.EditorPrefs.DeleteKey(cacheKey);
                }
            });
        }

        [Test]
        public void SharedResponseBuildersPreserveSerializedContracts()
        {
            Assert.That(Compact(Convai.Editor.AI.ConvaiMcpResponses.Success("ok", new { value = 1 })),
                Is.EqualTo("{\"success\":true,\"message\":\"ok\",\"data\":{\"value\":1}}"));
            Assert.That(Compact(Convai.Editor.AI.ConvaiMcpResponses.Failure("E", "bad")),
                Is.EqualTo("{\"success\":false,\"message\":\"bad\",\"data\":{\"code\":\"E\"}}"));
            Assert.That(Compact(Convai.Editor.AI.ConvaiMcpResponses.Failure("E", "bad", new { value = 1 })),
                Is.EqualTo("{\"success\":false,\"message\":\"bad\",\"data\":{\"code\":\"E\",\"details\":{\"value\":1}}}"));
            Assert.That(Compact(Convai.Editor.AI.ConvaiMcpResponses.Issue(
                    "I", "Warning", "message", "evidence", 7, true, "Convai.Fix", new { dryRun = true })),
                Is.EqualTo("{\"code\":\"I\",\"severity\":\"Warning\",\"message\":\"message\",\"evidence\":\"evidence\",\"affectedInstanceId\":7,\"autoFixable\":true,\"suggestedTool\":\"Convai.Fix\",\"suggestedArguments\":{\"dryRun\":true}}"));
        }

        [Test]
        public void SetupGuidanceExposesEveryConvaiTool()
        {
            object response = Convai.Editor.AI.ConvaiMcpTools.GetGuidance(
                new Convai.Editor.AI.ConvaiGuidanceRequest
                {
                    Topic = Convai.Editor.AI.ConvaiGuidanceTopic.Setup
                });
            JObject json = JObject.FromObject(response);
            string[] tools = json["data"]?["ConvaiTools"]?.Values<string>().ToArray() ?? Array.Empty<string>();

            Assert.That(tools, Is.EquivalentTo(Convai.Editor.ConvaiMcpToolCatalog.All));
        }

        /// <summary>
        ///     Every topic in the enum answers with real guidance.
        /// </summary>
        /// <remarks>
        ///     A topic added to the enum and forgotten in the switch falls through to the Overview
        ///     answer, which reads as working guidance rather than as a missing case — the assistant
        ///     gets sensible-looking text about the wrong subject and has no way to tell.
        /// </remarks>
        [Test]
        public void EveryGuidanceTopicReturnsItsOwnAnswer()
        {
            string overview = Summary(Convai.Editor.AI.ConvaiGuidanceTopic.Overview);

            foreach (Convai.Editor.AI.ConvaiGuidanceTopic topic in
                     Enum.GetValues(typeof(Convai.Editor.AI.ConvaiGuidanceTopic))
                         .Cast<Convai.Editor.AI.ConvaiGuidanceTopic>())
            {
                string summary = Summary(topic);
                Assert.That(summary, Is.Not.Null.And.Not.Empty, $"{topic} has no guidance.");
                if (topic != Convai.Editor.AI.ConvaiGuidanceTopic.Overview)
                    Assert.That(
                        summary,
                        Is.Not.EqualTo(overview),
                        $"{topic} falls through to the Overview answer.");
            }
        }

        [Test]
        public void EveryGuidancePathExistsAndEveryToolIsInTheCatalog()
        {
            string projectRoot = Convai.Editor.ConvaiSdkLocation.ProjectRoot;
            foreach (Convai.Editor.AI.ConvaiGuidanceTopic topic in
                     Enum.GetValues(typeof(Convai.Editor.AI.ConvaiGuidanceTopic))
                         .Cast<Convai.Editor.AI.ConvaiGuidanceTopic>())
            {
                JToken data = Guidance(topic);
                string skillReference = data.Value<string>("SkillReference");
                string[] documentation = data["Documentation"]?.Values<string>().ToArray() ?? Array.Empty<string>();
                string[] tools = data["ConvaiTools"]?.Values<string>().ToArray() ?? Array.Empty<string>();

                Assert.That(skillReference, Does.Contain("AgentSkills/convai-unity-sdk/"), $"{topic} names no skill file.");
                Assert.That(documentation, Is.Not.Empty, $"{topic} names no documentation.");
                foreach (string path in documentation.Prepend(skillReference))
                    Assert.That(File.Exists(Path.Combine(projectRoot, path)), Is.True, $"{topic} points to missing {path}.");
                Assert.That(tools, Is.Not.Empty, $"{topic} names no Convai tools.");
                Assert.That(tools, Is.SubsetOf(Convai.Editor.ConvaiMcpToolCatalog.All), $"{topic} names a tool outside the catalog.");
            }
        }

        [Test]
        public void MultiCharacterGuidanceLeadsWithDiagnosisAndTheAccountGate()
        {
            JToken data = Guidance(Convai.Editor.AI.ConvaiGuidanceTopic.MultiCharacter);
            string[] tools = data["ConvaiTools"]?.Values<string>().ToArray() ?? Array.Empty<string>();
            string skillReference = data.Value<string>("SkillReference");
            string reference = File.ReadAllText(Path.Combine(Convai.Editor.ConvaiSdkLocation.ProjectRoot, skillReference));

            Assert.That(skillReference, Does.EndWith("references/multiple-characters.md"));
            Assert.That(reference, Does.Contain("Convai.DiagnoseConversation"));
            Assert.That(
                reference,
                Does.Contain("multi-character access"),
                "The account gate is the one thing that stops a correct scene from working.");
            Assert.That(tools, Does.Contain("Convai.ConfigureConversationTargeting"));
        }

        private static JToken Guidance(Convai.Editor.AI.ConvaiGuidanceTopic topic) =>
            JObject.FromObject(Convai.Editor.AI.ConvaiMcpTools.GetGuidance(
                new Convai.Editor.AI.ConvaiGuidanceRequest { Topic = topic }))["data"];

        private static string Summary(Convai.Editor.AI.ConvaiGuidanceTopic topic) =>
            Guidance(topic)?.Value<string>("Summary");

        // Swaps in a throwaway settings object so the project's real credentials are never touched.
        private static void WithCredentials(
            string apiKey, ConvaiAuthMode authMode, string authTokenEndpoint, Action assertions)
        {
            FieldInfo instance = typeof(Convai.Runtime.Configuration.ConvaiSettings).GetField(
                "_instance", BindingFlags.Static | BindingFlags.NonPublic);
            Convai.Runtime.Configuration.ConvaiSettings previous = Convai.Runtime.Configuration.ConvaiSettings.Instance;
            ConvaiMcpSceneFixture sceneFixture = ConvaiMcpSceneFixture.Begin();
            var settings = UnityEngine.ScriptableObject.CreateInstance<Convai.Runtime.Configuration.ConvaiSettings>();
            settings.SetApiKey(apiKey);
            SetPrivateField(settings, "_authMode", authMode);
            SetPrivateField(settings, "_authTokenEndpointUrl", authTokenEndpoint);
            ConvaiAuthTokenProviderRegistry.Clear();
            instance.SetValue(null, settings);
            try
            {
                assertions();
            }
            finally
            {
                instance.SetValue(null, previous);
                ConvaiAuthTokenProviderRegistry.Clear();
                UnityEngine.Object.DestroyImmediate(settings);
                sceneFixture.End();
            }
        }

        private static void SetPrivateField(object target, string fieldName, object value) =>
            target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);

        private static string Compact(object value) => JsonConvert.SerializeObject(value, Formatting.None);

        private static object ReadProperty(object value, string propertyName)
        {
            Assert.That(value, Is.Not.Null);
            PropertyInfo property = value.GetType().GetProperty(
                propertyName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);
            Assert.That(property, Is.Not.Null, $"Missing property {propertyName} on {value.GetType().Name}");
            return property.GetValue(value);
        }

        private static void PersistentListener()
        {
        }
    }
}
