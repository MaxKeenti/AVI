using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Convai.Api.Transport;
using Convai.PlatformApi;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     Per-method endpoint policy for the legacy-host client's end-user, memory and memory-setting calls: which
    ///     base URL the project environment selects, which credential header is sent, and the exact wire payload.
    /// </summary>
    public class RestApiEndpointRoutingTests
    {
        private const string Credential = "routing-credential";
        private const string CharacterId = "00000000-0000-4000-8000-000000000042";
        private const string EndUserId = "player-42";
        private const string MemoryId = "00000000-0000-4000-8000-0000000000aa";
        private const string CustomRestBaseUrl = "https://rest.example.com/convai/";

        private static readonly string[] CredentialHeaders = { "CONVAI-API-KEY", "API-AUTH-TOKEN", "x-api-key", "Authorization" };

        private static readonly Dictionary<string, RestCall> Calls = new()
        {
            ["EndUsers.Get"] = RestCall.Create("user/end-users/get",
                client => client.GetEndUserAsync(EndUserId),
                "{'end_user_id':'player-42'}"),
            ["EndUsers.List"] = RestCall.Create("user/end-users/list",
                client => client.ListEndUsersAsync(25, "cursor-1", "2026-01-01", "2026-02-01"),
                "{'limit':25,'cursor':'cursor-1','active_after':'2026-01-01','active_before':'2026-02-01'}"),
            ["EndUsers.UpdateMetadata"] = RestCall.Create("user/end-users/update",
                client => client.UpdateEndUserMetadataAsync(EndUserId,
                    new Dictionary<string, object> { ["name"] = "Player 42" }),
                "{'end_user_id':'player-42','end_user_metadata':{'name':'Player 42'}}"),
            ["EndUsers.Delete"] = RestCall.Create("user/end-users/delete",
                client => client.DeleteEndUserAsync(EndUserId),
                "{'end_user_id':'player-42'}"),
            ["Memory.Add"] = RestCall.Create("memory/add",
                client => client.AddMemoriesAsync(CharacterId, EndUserId, new[] { "Likes tea" },
                    new Dictionary<string, object> { ["source"] = "test" }),
                "{'character_id':'" + CharacterId + "','end_user_id':'player-42','memories':['Likes tea']," +
                "'metadata':{'source':'test'}}"),
            ["Memory.List"] = RestCall.Create("memory/list",
                client => client.ListMemoriesAsync(CharacterId, EndUserId, 2, 10),
                "{'character_id':'" + CharacterId + "','end_user_id':'player-42','page':2,'page_size':10}"),
            ["Memory.Get"] = RestCall.Create("memory/get",
                client => client.GetMemoryAsync(CharacterId, EndUserId, MemoryId),
                "{'character_id':'" + CharacterId + "','end_user_id':'player-42','memory_id':'" + MemoryId + "'}"),
            ["Memory.Delete"] = RestCall.Create("memory/delete",
                client => client.DeleteMemoryAsync(CharacterId, EndUserId, MemoryId),
                "{'character_id':'" + CharacterId + "','end_user_id':'player-42','memory_id':'" + MemoryId + "'}"),
            ["Memory.DeleteAll"] = RestCall.Create("memory/delete-all",
                client => client.DeleteAllMemoriesAsync(CharacterId, EndUserId),
                "{'character_id':'" + CharacterId + "','end_user_id':'player-42'}"),
            ["Memory.GetSettings"] = RestCall.Create("character/get",
                client => client.GetMemorySettingsAsync(CharacterId),
                "{'charID':'" + CharacterId + "'}"),
            // Reads the settings first, then writes them back whole.
            ["Memory.UpdateSettings"] = RestCall.Create("character/update",
                client => client.UpdateMemorySettingsAsync(CharacterId, false, EndUserIdRequirement.Optional),
                "{'charID':'" + CharacterId + "','memorySettings':{'enabled':false,'end_user_mode':'optional'}}",
                requests: 2)
        };

        private RecordingApiTransport _transport;

        private static IEnumerable<string> CallNames => Calls.Keys;

        [SetUp]
        public void SetUp()
        {
            _transport = new RecordingApiTransport
            {
                Respond = request => RecordingApiTransport.Reply(request,
                    request.Uri.AbsolutePath.EndsWith("character/get", StringComparison.Ordinal)
                        ? "{\"response\":{\"character_id\":\"" + CharacterId + "\",\"memory_settings\":{\"enabled\":true}}}"
                        : "{}")
            };
        }

        [Test]
        public async Task ProjectSettings_RouteEachCallToTheEnvironmentHostWithOneCredentialAndUnchangedPayload(
            [ValueSource(nameof(CallNames))] string callName,
            [Values] ConvaiApiEnvironment environment,
            [Values] bool usesAuthToken)
        {
            RestCall call = Calls[callName];
            ConvaiPlatformOptions options = CreateProjectOptions(environment, usesAuthToken);

            IReadOnlyList<ConvaiApiRequest> requests = await SendAsync(call, options);

            foreach (ConvaiApiRequest each in requests)
            {
                Assert.That(each.Uri.AbsoluteUri, Does.StartWith(EnvironmentBaseUrl(environment)));
                Assert.That(each.Method, Is.EqualTo(ConvaiApiHttpMethod.Post));
                AssertSingleCredential(each, usesAuthToken ? "API-AUTH-TOKEN" : "CONVAI-API-KEY");
            }

            ConvaiApiRequest request = requests[requests.Count - 1];
            Assert.That(request.Uri.AbsoluteUri, Is.EqualTo(EnvironmentBaseUrl(environment) + call.Route));
            AssertPayload(request, call);
        }

        private static ConvaiPlatformOptions CreateProjectOptions(ConvaiApiEnvironment environment,
            bool usesAuthToken)
        {
            // The custom URL is passed for every preset too: only Custom may use it.
            ConvaiPlatformOptions options =
                ConvaiRestOptionsFactory.CreatePlatformOptions(Credential, environment, CustomRestBaseUrl);
            return usesAuthToken
                ? new ConvaiPlatformOptions(options.BaseUri,
                    new ConvaiCredential(Credential, ConvaiCredentialKind.AuthToken))
                : options;
        }

        private async Task<IReadOnlyList<ConvaiApiRequest>> SendAsync(RestCall call, ConvaiPlatformOptions options)
        {
            using (var client = new ConvaiPlatformClient(options, _transport)) await call.Invoke(client);

            Assert.That(_transport.RequestCount, Is.EqualTo(call.ExpectedRequests),
                $"The call must send exactly {call.ExpectedRequests} request(s).");
            return _transport.Requests;
        }

        private static string EnvironmentBaseUrl(ConvaiApiEnvironment environment) => environment switch
        {
            ConvaiApiEnvironment.Preview => "https://api-preview.convai.com/",
            ConvaiApiEnvironment.Staging => "https://api-stg.convai.com/",
            ConvaiApiEnvironment.Custom => CustomRestBaseUrl,
            _ => "https://api.convai.com/"
        };

        private static void AssertSingleCredential(ConvaiApiRequest request, string expectedHeader)
        {
            string[] sent = request.Headers.Keys
                .Where(key => CredentialHeaders.Contains(key, StringComparer.OrdinalIgnoreCase))
                .ToArray();
            Assert.That(sent, Is.EqualTo(new[] { expectedHeader }));
            Assert.That(request.Headers[expectedHeader], Is.EqualTo(Credential));
        }

        private static void AssertPayload(ConvaiApiRequest request, RestCall call)
        {
            JToken actual = JToken.Parse(RecordingApiTransport.BodyText(request) ?? "null");
            JToken expected = JToken.Parse(call.Payload);
            Assert.That(JToken.DeepEquals(actual, expected), Is.True,
                $"Payload changed.\nExpected: {expected.ToString(Newtonsoft.Json.Formatting.None)}\n" +
                $"Actual:   {actual.ToString(Newtonsoft.Json.Formatting.None)}");
        }

        private sealed class RestCall
        {
            private RestCall(string route, Func<ConvaiPlatformClient, Task> invoke, string payload, int requests)
            {
                Route = route;
                Invoke = invoke;
                Payload = payload;
                ExpectedRequests = requests;
            }

            /// <summary>The route and payload of the call's last request.</summary>
            public string Route { get; }
            public Func<ConvaiPlatformClient, Task> Invoke { get; }
            public string Payload { get; }
            public int ExpectedRequests { get; }

            public static RestCall Create(string route, Func<ConvaiPlatformClient, Task> invoke, string payload,
                int requests = 1) =>
                new(route, invoke, payload, requests);
        }
    }
}
