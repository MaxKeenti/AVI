using System.Threading.Tasks;
using Convai.Editor.AI;
using Convai.Runtime.Components;
using Convai.Tests.EditMode.Editor;
using Convai.Tests.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Convai.Tests.EditMode.AI
{
    public sealed class ConvaiMcpLongTermMemoryToolTests
    {
        private const string CharacterId = "69090ea4-0c5e-11f1-9d63-42010a7be02c";
        private ConvaiMcpSceneFixture _sceneFixture;

        [SetUp]
        public void SetUp() => _sceneFixture = ConvaiMcpSceneFixture.Begin();

        [TearDown]
        public void TearDown() => _sceneFixture.End();

        [Test]
        public async Task Get_ReadsTheSceneCharactersSettings()
        {
            CreateCharacter();
            using var service = ConvaiMemorySettingsServiceFake.Install("{\"enabled\":true}");

            JObject response = Json(await ConvaiMcpTools.GetCharacterMemorySettings(
                new ConvaiGetCharacterMemorySettingsRequest()));

            Assert.That(response.Value<bool>("success"), Is.True, response.ToString());
            Assert.That(response.SelectToken("data.characterId")!.Value<string>(), Is.EqualTo(CharacterId));
            Assert.That(response.SelectToken("data.memoryEnabled")!.Value<bool>(), Is.True);
            Assert.That(response.SelectToken("data.endUserIdRequirement")!.Value<string>(), Is.EqualTo("required"));
        }

        [Test]
        public async Task Set_PreviewsByDefaultAndWritesNothing()
        {
            using var service = ConvaiMemorySettingsServiceFake.Install("{\"enabled\":false}");

            JObject response = Json(await ConvaiMcpTools.SetCharacterMemorySettings(
                new ConvaiSetCharacterMemorySettingsRequest
                {
                    CharacterId = CharacterId,
                    Enabled = true,
                    EndUserIdRequirement = "optional"
                }));

            Assert.That(response.Value<bool>("success"), Is.True, response.ToString());
            Assert.That(response.SelectToken("data.dryRun")!.Value<bool>(), Is.True);
            Assert.That(response.SelectToken("data.changes")!.ToObject<string[]>(), Is.EqualTo(new[]
            {
                "memoryEnabled: false -> true",
                "endUserIdRequirement: required -> optional"
            }));
            Assert.That(response.SelectToken("data.warnings")!.ToString(), Does.Contain("every app"));
            Assert.That(service.RequestPaths, Is.EqualTo(new[] { "character/get" }));
        }

        [Test]
        public async Task Set_AppliesOnlyWithDryRunFalse()
        {
            using var service = ConvaiMemorySettingsServiceFake.Install("{\"enabled\":false,\"end_user_mode\":\"optional\"}");

            JObject response = Json(await ConvaiMcpTools.SetCharacterMemorySettings(
                new ConvaiSetCharacterMemorySettingsRequest { CharacterId = CharacterId, Enabled = true, DryRun = false }));

            Assert.That(response.Value<bool>("success"), Is.True, response.ToString());
            Assert.That(response.SelectToken("data.dryRun")!.Value<bool>(), Is.False);
            Assert.That(response.SelectToken("data.memoryEnabled")!.Value<bool>(), Is.True);
            Assert.That(response.SelectToken("data.endUserIdRequirement")!.Value<string>(), Is.EqualTo("optional"));
            Assert.That(service.RequestPaths, Is.EqualTo(new[] { "character/get", "character/get", "character/update" }));
        }

        [Test]
        public async Task Set_WritesNothingWhenNothingChanges()
        {
            using var service = ConvaiMemorySettingsServiceFake.Install("{\"enabled\":true}");

            JObject response = Json(await ConvaiMcpTools.SetCharacterMemorySettings(
                new ConvaiSetCharacterMemorySettingsRequest { CharacterId = CharacterId, Enabled = true, DryRun = false }));

            Assert.That(response.Value<bool>("success"), Is.True, response.ToString());
            Assert.That(response.SelectToken("data.changes")!.ToObject<string[]>(), Is.Empty);
            Assert.That(service.RequestPaths, Is.EqualTo(new[] { "character/get" }));
        }

        [TestCase(null, null, "NO_MEMORY_CHANGE")]
        [TestCase(null, "sometimes", "INVALID_END_USER_ID_REQUIREMENT")]
        public async Task Set_RefusesBadInputWithoutARequest(bool? enabled, string requirement, string code)
        {
            using var service = ConvaiMemorySettingsServiceFake.Install("{\"enabled\":false}");

            JObject response = Json(await ConvaiMcpTools.SetCharacterMemorySettings(
                new ConvaiSetCharacterMemorySettingsRequest
                {
                    CharacterId = CharacterId,
                    Enabled = enabled,
                    EndUserIdRequirement = requirement,
                    DryRun = false
                }));

            Assert.That(response.Value<bool>("success"), Is.False);
            Assert.That(response.SelectToken("data.code")!.Value<string>(), Is.EqualTo(code));
            Assert.That(service.RequestPaths, Is.Empty);
        }

        private static void CreateCharacter()
        {
            // The scene has no ConvaiManager, so ConvaiCharacter.OnValidate warns by design.
            using QuietConsole quiet = QuietConsole.HideWarnings();
            ConvaiCharacter character = new GameObject("NPC").AddComponent<ConvaiCharacter>();
            var serialized = new SerializedObject(character);
            serialized.FindProperty("_characterId").stringValue = CharacterId;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static JObject Json(object response) => JObject.FromObject(response);
    }
}
