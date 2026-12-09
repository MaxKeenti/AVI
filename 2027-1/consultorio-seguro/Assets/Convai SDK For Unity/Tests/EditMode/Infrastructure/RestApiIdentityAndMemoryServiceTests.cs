using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.CharacterApi;
using Convai.CharacterApi.Contracts.Model;
using Convai.CharacterApi.Runtime;
using Convai.Editor.Services;
using Convai.PlatformApi;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    [TestFixture]
    public class RestApiIdentityAndMemoryServiceTests
    {
        private RecordingApiTransport _transport = null!;
        private ConvaiPlatformClient _client = null!;

        [SetUp]
        public void SetUp()
        {
            _transport = new RecordingApiTransport();
            _client = new ConvaiPlatformClient(
                new ConvaiPlatformOptions(new Uri("https://api.convai.com/"), ConvaiCredential.ApiKey("test-api-key")),
                _transport);
        }

        [TearDown]
        public void TearDown() => _client.Dispose();

        [Test]
        public async Task EndUsers_ListAsync_SendsExpectedIdentityListPayload()
        {
            _transport.Respond = request => RecordingApiTransport.Reply(request, "{\"end_users\":[],\"total_count\":0,\"has_more\":false}");

            await _client.ListEndUsersAsync(limit: 25, cursor: "cursor-1", activeAfter: "2026-01-01");

            ConvaiApiRequest request = _transport.LastRequest
                                        ?? throw new AssertionException("Expected captured end-user list request.");

            Assert.That(request.Uri.AbsolutePath, Is.EqualTo("/user/end-users/list"));
            JObject payload = JObject.Parse(RecordingApiTransport.BodyText(request) ?? "{}");
            Assert.That(payload["limit"]?.Value<int>(), Is.EqualTo(25));
            Assert.That(payload["cursor"]?.Value<string>(), Is.EqualTo("cursor-1"));
            Assert.That(payload["active_after"]?.Value<string>(), Is.EqualTo("2026-01-01"));
            Assert.That(payload["active_before"], Is.Null);
        }

        [Test]
        public async Task Memory_GetSettingsAsync_ReadsCharacterMemoryFlag()
        {
            _transport.Respond = request => RecordingApiTransport.Reply(request, "{\"response\":{\"character_id\":\"char-123\",\"memory_settings\":{\"enabled\":true}}}");

            MemorySettings settings = await _client.GetMemorySettingsAsync("char-123");

            ConvaiApiRequest request = _transport.LastRequest
                                        ?? throw new AssertionException("Expected captured character details request.");

            Assert.That(request.Uri.AbsolutePath, Is.EqualTo("/character/get"));
            Assert.That(settings.IsEnabled, Is.True);
        }

        [Test]
        public async Task CharacterNameRead_ProjectFactoryReadsFromProductionCharacterApi()
        {
            _transport.Respond = request => RecordingApiTransport.Reply(request, CharacterReadJson(editable: false, initialized: false));

            string name = await ReadCharacterNameAsync("production-key", "character-42");

            ConvaiApiRequest request = _transport.LastRequest
                                        ?? throw new AssertionException("Expected Character API request.");
            Assert.That(name, Is.EqualTo("Test"));
            Assert.That(_transport.RequestCount, Is.EqualTo(1));
            Assert.That(request.Method, Is.EqualTo(ConvaiApiHttpMethod.Get));
            Assert.That(request.Uri.Host, Is.EqualTo("api2.convai.com"));
            Assert.That(request.Uri.PathAndQuery, Is.EqualTo("/character/get?character_id=character-42"));
            Assert.That(request.Headers["CONVAI-API-KEY"], Is.EqualTo("production-key"));
        }

        [Test]
        public async Task CharacterNameRead_FallsBackToLegacyApiWhenCharacterApiDeniesTheRead()
        {
            _transport.Respond = request => request.Uri.Host == "api2.convai.com"
                ? RecordingApiTransport.Reply(request, "{\"detail\":\"plan\"}", (int)HttpStatusCode.Forbidden)
                : RecordingApiTransport.Reply(request, "{\"response\":{\"character_id\":\"character-42\",\"character_name\":\"Legacy\"}}");

            string name = await ReadCharacterNameAsync("test-api-key", "character-42");

            ConvaiApiRequest request = _transport.LastRequest
                                        ?? throw new AssertionException("Expected legacy Character API request.");
            Assert.That(_transport.RequestCount, Is.EqualTo(2));
            Assert.That(name, Is.EqualTo("Legacy"));
            Assert.That(request.Method, Is.EqualTo(ConvaiApiHttpMethod.Post));
            Assert.That(request.Uri.Host, Is.EqualTo("api.convai.com"));
            Assert.That(request.Uri.AbsolutePath, Is.EqualTo("/character/get"));
            Assert.That(JObject.Parse(RecordingApiTransport.BodyText(request) ?? "{}")["charID"]?.Value<string>(),
                Is.EqualTo("character-42"));
        }

        [TestCase("character-42", HttpStatusCode.Unauthorized)]
        [TestCase("00000000-0000-4000-8000-000000000001-1.0", HttpStatusCode.Forbidden)]
        public void CharacterNameRead_DoesNotFallBackForOtherFailuresOrQualifiedReferences(
            string characterReference, HttpStatusCode status)
        {
            _transport.Respond = request => RecordingApiTransport.Reply(request, "{}", (int)status);

            var error = Assert.ThrowsAsync<ConvaiApiException>(() =>
                ReadCharacterNameAsync("test-api-key", characterReference));

            Assert.That(error!.StatusCode, Is.EqualTo((int)status));
            Assert.That(_transport.RequestCount, Is.EqualTo(1));
            Assert.That(_transport.LastRequest!.Uri.Host, Is.EqualTo("api2.convai.com"));
        }

        private static ConvaiCharacterApiOptions ProjectCharacterOptions(string apiKey) =>
            ConvaiRestOptionsFactory.CreateCharacterApiOptions(apiKey, ConvaiApiEnvironment.Production);

        private static ConvaiPlatformOptions ProjectPlatformOptions(string apiKey) =>
            ConvaiRestOptionsFactory.CreatePlatformOptions(apiKey, ConvaiApiEnvironment.Production, null);

        private Task<string> ReadCharacterNameAsync(string apiKey, string characterReference) =>
            ConvaiEditorRest.ReadCharacterNameAsync(ProjectCharacterOptions(apiKey), () => ProjectPlatformOptions(apiKey),
                characterReference, transport: _transport);

        private async Task<CharacterResponse> ReadCharacterAsync(ConvaiCharacterApiOptions options,
            string characterReference, CancellationToken cancellationToken = default)
        {
            using var client = new ConvaiCharacterNarrativeClient(options, _transport);
            return await client.GetCharacterAsync(characterReference, cancellationToken);
        }

        private void UseProjectFactory()
        {
            _client.Dispose();
            _client = new ConvaiPlatformClient(ProjectPlatformOptions("test-api-key"), _transport);
        }

        [Test]
        public async Task Memory_UpdateSettingsAsync_SendsTheCharacterIdAndKeepsTheEndUserIdRequirement()
        {
            _transport.Respond = request => RecordingApiTransport.Reply(request, request.Uri.AbsolutePath == "/character/get"
                    ? "{\"response\":{\"memory_settings\":{\"enabled\":false,\"end_user_mode\":\"optional\"}}}"
                    : "{}");

            await _client.UpdateMemorySettingsAsync("char-123", enabled: true);

            ConvaiApiRequest request = _transport.LastRequest
                                        ?? throw new AssertionException("Expected captured character update request.");

            Assert.That(request.Uri.AbsolutePath, Is.EqualTo("/character/update"));
            JObject payload = JObject.Parse(RecordingApiTransport.BodyText(request) ?? "{}");
            Assert.That(payload["charID"]?.Value<string>(), Is.EqualTo("char-123"));
            Assert.That(payload["memorySettings"]?["enabled"]?.Value<bool>(), Is.True);
            Assert.That(payload["memorySettings"]?["end_user_mode"]?.Value<string>(), Is.EqualTo("optional"));
        }

        [Test]
        public async Task Memory_UpdateSettingsAsync_WritesBackEverySettingExceptTheCostFields()
        {
            RespondToSettingsRead(
                "{\"response\":{\"memory_settings\":{\"enabled\":false,\"end_user_mode\":\"optional\",\"custom\":\"kept\"," +
                "\"kb_min_credit_cost_e8\":5,\"ltm_min_credit_cost_e8\":7}}}");

            MemorySettings result = await _client.UpdateMemorySettingsAsync("char-123", enabled: true);

            Assert.That(_transport.RequestCount, Is.EqualTo(2));
            Assert.That(_transport.Requests[0].Uri.AbsolutePath, Is.EqualTo("/character/get"));
            Assert.That(_transport.Requests[1].Uri.AbsolutePath, Is.EqualTo("/character/update"));
            JObject settings = (JObject)JObject.Parse(RecordingApiTransport.BodyText(_transport.Requests[1])!)["memorySettings"]!;
            Assert.That(settings["enabled"]!.Value<bool>(), Is.True);
            Assert.That(settings["end_user_mode"]!.Value<string>(), Is.EqualTo("optional"));
            Assert.That(settings["custom"]!.Value<string>(), Is.EqualTo("kept"));
            Assert.That(settings.ContainsKey("kb_min_credit_cost_e8"), Is.False);
            Assert.That(settings.ContainsKey("ltm_min_credit_cost_e8"), Is.False);
            Assert.That(result.IsEnabled, Is.True);
            Assert.That(result.EndUserIdRequirement, Is.EqualTo(EndUserIdRequirement.Optional));
        }

        [Test]
        public async Task Memory_UpdateSettingsAsync_SetsTheRequirementAndSendsAMissingEnabledAsFalse()
        {
            RespondToSettingsRead("{\"memory_settings\":null}");

            await _client.UpdateMemorySettingsAsync("char-123", endUserIdRequirement: EndUserIdRequirement.Optional);

            JObject settings = (JObject)JObject.Parse(RecordingApiTransport.BodyText(_transport.LastRequest)!)["memorySettings"]!;
            Assert.That(settings["enabled"]!.Type, Is.EqualTo(JTokenType.Boolean));
            Assert.That(settings["enabled"]!.Value<bool>(), Is.False);
            Assert.That(settings["end_user_mode"]!.Value<string>(), Is.EqualTo("optional"));
        }

        [Test]
        public async Task Memory_UpdateSettingsAsync_KeepsAModeTheSdkDoesNotNameWhenTheRequirementIsUnchanged()
        {
            RespondToSettingsRead("{\"memory_settings\":{\"enabled\":false,\"end_user_mode\":\"mandate_auth\"}}");

            await _client.UpdateMemorySettingsAsync("char-123", true, EndUserIdRequirement.Required);

            JObject settings = (JObject)JObject.Parse(RecordingApiTransport.BodyText(_transport.LastRequest)!)["memorySettings"]!;
            Assert.That(settings["end_user_mode"]!.Value<string>(), Is.EqualTo("mandate_auth"));
            Assert.That(settings["enabled"]!.Value<bool>(), Is.True);
        }

        [Test]
        public async Task Memory_UpdateSettingsAsync_WithNoChange_OnlyReads()
        {
            RespondToSettingsRead("{\"memory_settings\":{\"enabled\":true}}");

            MemorySettings result = await _client.UpdateMemorySettingsAsync("char-123");

            Assert.That(_transport.RequestCount, Is.EqualTo(1));
            Assert.That(_transport.LastRequest!.Uri.AbsolutePath, Is.EqualTo("/character/get"));
            Assert.That(result.IsEnabled, Is.True);
        }

        [TestCase(null, EndUserIdRequirement.Required)]
        [TestCase("mandate", EndUserIdRequirement.Required)]
        [TestCase(" Optional ", EndUserIdRequirement.Optional)]
        [TestCase("OPTIONAL", EndUserIdRequirement.Optional)]
        [TestCase("mandate_auth", EndUserIdRequirement.Required)]
        [TestCase("unknown", EndUserIdRequirement.Required)]
        public async Task Memory_GetSettingsAsync_ReadsTheRequirementLikeTheService(
            string? mode,
            EndUserIdRequirement expected)
        {
            var settings = new JObject { ["enabled"] = true };
            if (mode != null) settings["end_user_mode"] = mode;
            RespondToSettingsRead(new JObject { ["memory_settings"] = settings }.ToString());

            MemorySettings result = await _client.GetMemorySettingsAsync("char-123");

            Assert.That(result.IsEnabled, Is.True);
            Assert.That(result.EndUserIdRequirement, Is.EqualTo(expected));
        }

        [Test]
        public async Task Memory_GetSettingsAsync_TreatsMissingSettingsAsOffAndRequired()
        {
            RespondToSettingsRead("{\"response\":{\"character_id\":\"char-123\"}}");

            MemorySettings result = await _client.GetMemorySettingsAsync("char-123");

            Assert.That(result.IsEnabled, Is.False);
            Assert.That(result.EndUserIdRequirement, Is.EqualTo(EndUserIdRequirement.Required));
        }

        [Test]
        public async Task Memory_ListOwnedCharactersAsync_ReadsIdsAndNamesWithoutAMetadataFilter()
        {
            _transport.Respond = request => RecordingApiTransport.Reply(request, "{\"characters\":[{\"character_id\":\"a\",\"character_name\":\"Guide\"},{\"character_name\":\"No id\"}]}");

            IReadOnlyList<OwnedCharacter> characters = await _client.ListOwnedCharactersAsync();

            Assert.That(_transport.LastRequest!.Uri.AbsolutePath, Is.EqualTo("/character/list"));
            Assert.That(JObject.Parse(RecordingApiTransport.BodyText(_transport.LastRequest)!).ContainsKey("metadata_filter"), Is.False);
            Assert.That(characters, Has.Count.EqualTo(1));
            Assert.That(characters[0].Id, Is.EqualTo("a"));
            Assert.That(characters[0].Name, Is.EqualTo("Guide"));
        }

        private void RespondToSettingsRead(string characterGetBody) =>
            _transport.Respond = request => RecordingApiTransport.Reply(request, request.Uri.AbsolutePath == "/character/get" ? characterGetBody : "{}");

        [TestCase(false, false, 1)]
        [TestCase(false, true, 1)]
        [TestCase(true, false, 1)]
        [TestCase(true, true, 2)]
        public async Task AuthoringCharacter_ChoosesAccessibleDraftWithoutBreakingPublicOrUnversionedReads(
            bool editable, bool initialized, int expectedRequests)
        {
            const string id = "00000000-0000-4000-8000-000000000001";
            _transport.Respond = request =>
            {
                Assert.That(request.Uri.Query, Does.Contain("workspace_id=workspace"));
                return RecordingApiTransport.Reply(request, CharacterReadJson(editable, initialized));
            };
            CharacterResponse result = await ReadCharacterAsync(
                ConvaiCharacterApiOptions.Production("key").WithReadContext("workspace", useDraft: true), id);
            Assert.That(_transport.RequestCount, Is.EqualTo(expectedRequests));
            Assert.That(_transport.LastRequest!.Uri.Query,
                Does.Contain("character_id=" + id + (expectedRequests == 2 ? "-draft&" : "&")));
            Assert.That(result.CharacterId, Is.EqualTo(id));
        }

        [TestCase("-draft")]
        [TestCase("-latest")]
        [TestCase("-1.0")]
        public void ExplicitReference_PreservesBackendErrorWithoutProbingOrRetrying(string selector)
        {
            _transport.Respond = request => RecordingApiTransport.Reply(request, @"{""code"":""character_versioning_not_initialized""}", (int)HttpStatusCode.Conflict);
            var error = Assert.ThrowsAsync<ConvaiApiException>(() => ReadCharacterAsync(
                ConvaiCharacterApiOptions.Production("key").WithReadContext(null, useDraft: true),
                "00000000-0000-4000-8000-000000000001" + selector));
            Assert.That(error!.Category, Is.EqualTo(ConvaiApiErrorCategory.Conflict));
            Assert.That(_transport.RequestCount, Is.EqualTo(1));
        }

        [Test]
        public async Task MemoryReadAndWrite_StayOnTheSameMutableLegacyRecord()
        {
            UseProjectFactory();
            bool enabled = false;
            _transport.Respond = request =>
            {
                Assert.That(request.Uri.Host, Is.EqualTo("api.convai.com"));
                Assert.That(request.Method, Is.EqualTo(ConvaiApiHttpMethod.Post));
                if (request.Uri.AbsolutePath.EndsWith("update"))
                    enabled = JObject.Parse(RecordingApiTransport.BodyText(request)!).SelectToken("memorySettings.enabled")!.Value<bool>();
                return RecordingApiTransport.Reply(request, new JObject { ["memory_settings"] = new JObject { ["enabled"] = enabled } }.ToString());
            };
            await _client.UpdateMemorySettingsAsync("character", enabled: true);
            Assert.That((await _client.GetMemorySettingsAsync("character")).IsEnabled, Is.True);
        }

        private static string CharacterReadJson(bool editable, bool initialized)
        {
            var json = JObject.Parse(@"{""user_id"":""u"",""character_id"":""00000000-0000-4000-8000-000000000001"",""character_name"":""Test"",""voice_type"":""test"",""language_code"":""en"",""description"":"""",""model_type"":"""",""is_narrative_driven"":false,""timestamp"":""2026-01-01T00:00:00Z"",""memory_settings"":{},""character_traits"":{},""metadata_filter"":{}}");
            json["edit_character_access"] = editable;
            json["resolved_revision_id"] = initialized ? "revision" : null;
            return json.ToString();
        }

        [TestCase(401, ConvaiApiErrorCategory.Authentication)]
        [TestCase(409, ConvaiApiErrorCategory.Conflict)]
        [TestCase(422, ConvaiApiErrorCategory.BadRequest)]
        [TestCase(429, ConvaiApiErrorCategory.RateLimited)]
        [TestCase(500, ConvaiApiErrorCategory.Server)]
        public void CharacterApiRead_PreservesErrorBodyAndHeadersWithoutLegacyRetry(int status, ConvaiApiErrorCategory category)
        {
            _transport.Respond = request => RecordingApiTransport.Reply(request, @"{""detail"":""backend failure""}", status,
                new Dictionary<string, string>
                {
                    ["x-request-id"] = "trace-123",
                    ["Retry-After"] = "17"
                });
            var error = Assert.ThrowsAsync<ConvaiApiException>(() =>
                ReadCharacterAsync(ProjectCharacterOptions("test-api-key"), "character"));
            Assert.That(error!.Category, Is.EqualTo(category));
            Assert.That(error.StatusCode, Is.EqualTo(status));
            Assert.That(error.ResponseBody, Does.Contain("backend failure"));
            Assert.That(error.RequestTraceId, Is.EqualTo("trace-123"));
            Assert.That(error.RetryAfter, Is.EqualTo(TimeSpan.FromSeconds(17)));
            Assert.That(error.RequestUri, Is.EqualTo(_transport.LastRequest!.Uri));
            Assert.That(_transport.RequestCount, Is.EqualTo(1));
        }

        [Test]
        public void CharacterApiRead_FailuresPreserveExactRequestUri(
            [Values("", "-draft", "-1.0")] string suffix,
            [Values("http", "parse", "transport", "timeout")] string failure)
        {
            const string characterId = "00000000-0000-4000-8000-000000000001";
            ConvaiCharacterApiOptions options = ConvaiCharacterApiOptions.Production("key")
                .WithReadContext("workspace & 1", useDraft: suffix == "-draft");
            _transport.Respond = request =>
            {
                if (suffix == "-draft" && _transport.RequestCount == 1)
                    return RecordingApiTransport.Reply(request, CharacterReadJson(editable: true, initialized: true));

                return failure switch
                {
                    "http" => RecordingApiTransport.Reply(request, "{}", (int)HttpStatusCode.NotFound),
                    "parse" => RecordingApiTransport.Reply(request, "not-json"),
                    "timeout" => throw new ConvaiApiException("deadline", ConvaiApiErrorCategory.Timeout, requestUri: request.Uri),
                    _ => throw new ConvaiApiException("connection failed", ConvaiApiErrorCategory.Transport, requestUri: request.Uri)
                };
            };

            var error = Assert.ThrowsAsync<ConvaiApiException>(() =>
                ReadCharacterAsync(options, characterId + (suffix == "-1.0" ? suffix : "")));

            var expectedUri = new Uri("https://api2.convai.com/character/get" +
                                      "?character_id=" + characterId + suffix +
                                      "&workspace_id=workspace%20%26%201");
            Assert.That(_transport.LastRequest!.Uri, Is.EqualTo(expectedUri));
            Assert.That(error!.RequestUri, Is.EqualTo(expectedUri));
            Assert.That(_transport.RequestCount, Is.EqualTo(suffix == "-draft" ? 2 : 1));
            Assert.That(error.Category, Is.EqualTo(failure switch
            {
                "http" => ConvaiApiErrorCategory.NotFound,
                "parse" => ConvaiApiErrorCategory.Serialization,
                "timeout" => ConvaiApiErrorCategory.Timeout,
                _ => ConvaiApiErrorCategory.Transport
            }));
        }

        [Test]
        public void CharacterApiDraftRead_ProbeFailureReportsCharacterRequestUri()
        {
            const string characterId = "00000000-0000-4000-8000-000000000001";
            _transport.Respond = request =>
                RecordingApiTransport.Reply(request, "{}", (int)HttpStatusCode.NotFound);

            var error = Assert.ThrowsAsync<ConvaiApiException>(() => ReadCharacterAsync(
                ConvaiCharacterApiOptions.Production("key").WithReadContext("workspace-1", useDraft: true),
                characterId));

            Assert.That(error!.RequestUri, Is.EqualTo(new Uri("https://api2.convai.com/character/get?character_id=" +
                                                            characterId + "&workspace_id=workspace-1")));
            Assert.That(error.RequestUri, Is.EqualTo(_transport.LastRequest!.Uri));
            Assert.That(_transport.RequestCount, Is.EqualTo(1));
        }

        [Test]
        public void CharacterApiRead_TimeoutAndCallerCancellationRemainDistinct()
        {
            ConvaiCharacterApiOptions options = ProjectCharacterOptions("test-api-key");
            _transport.Respond = request =>
                throw new ConvaiApiException("deadline", ConvaiApiErrorCategory.Timeout, requestUri: request.Uri);
            var error = Assert.ThrowsAsync<ConvaiApiException>(() => ReadCharacterAsync(options, "character"));
            Assert.That(error!.Category, Is.EqualTo(ConvaiApiErrorCategory.Timeout));
            using var source = new CancellationTokenSource();
            source.Cancel();
            _transport.Respond = null;
            _transport.Handler = (_, token) => Task.FromCanceled<ConvaiApiResponse>(token);
            Assert.CatchAsync<OperationCanceledException>(() => ReadCharacterAsync(options, "character", source.Token));
        }

        [Test]
        public void EndUsers_ListAsync_PreservesBackendErrorDetails()
        {
            const string body = "{\"error\":\"identity service unavailable\"}";
            _transport.Respond = request => RecordingApiTransport.Reply(request, body, (int)HttpStatusCode.ServiceUnavailable);

            ConvaiApiException error = Assert.ThrowsAsync<ConvaiApiException>(
                async () => await _client.ListEndUsersAsync());

            Assert.That(error.Category, Is.EqualTo(ConvaiApiErrorCategory.Server));
            Assert.That(error.StatusCode, Is.EqualTo((int)HttpStatusCode.ServiceUnavailable));
            Assert.That(error.ResponseBody, Is.EqualTo(body));
        }
    }
}
