using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Convai.Editor.ConfigurationWindow.Components.Sections.LongTermMemory;
using Convai.Api.Transport;
using Convai.PlatformApi;
using Convai.Tests.EditMode.Fixtures;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Editor
{
    public sealed class ConvaiMemorySettingsAuthoringTests
    {
        private const string CharacterId = "char-1";

        [Test]
        public async Task Get_ReportsEnabledAndRequirementInPlainValues()
        {
            using var service = ConvaiMemorySettingsServiceFake.Install("{\"enabled\":true,\"end_user_mode\":\"optional\"}");

            ConvaiMemorySettingsSnapshot settings =
                await ConvaiMemorySettingsAuthoring.GetAsync(CharacterId, CancellationToken.None);

            Assert.That(settings.Succeeded, Is.True);
            Assert.That(settings.Enabled, Is.True);
            Assert.That(settings.EndUserIdRequired, Is.False);
            Assert.That(service.RequestPaths, Is.EqualTo(new[] { "character/get" }));
        }

        [Test]
        public async Task Update_WritesOnlyTheChangeAndKeepsTheOtherSettings()
        {
            using var service = ConvaiMemorySettingsServiceFake.Install(
                "{\"enabled\":false,\"end_user_mode\":\"optional\",\"ltm_min_credit_cost_e8\":5}");

            ConvaiMemorySettingsSnapshot settings =
                await ConvaiMemorySettingsAuthoring.UpdateAsync(CharacterId, true, null, CancellationToken.None);

            Assert.That(settings.Succeeded, Is.True);
            Assert.That(settings.Enabled, Is.True);
            Assert.That(settings.EndUserIdRequired, Is.False);
            Assert.That(service.RequestPaths, Is.EqualTo(new[] { "character/get", "character/update" }));
            JObject written = JObject.Parse(service.LastBody)["memorySettings"]!.Value<JObject>();
            Assert.That(written.Value<bool>("enabled"), Is.True);
            Assert.That(written.Value<string>("end_user_mode"), Is.EqualTo("optional"));
            Assert.That(written.Property("ltm_min_credit_cost_e8"), Is.Null);
        }

        [Test]
        public async Task NoApiKey_FailsWithoutARequest()
        {
            Func<ConvaiPlatformClient> original = ConvaiMemorySettingsAuthoring.CreateClient;
            ConvaiMemorySettingsAuthoring.CreateClient = () => null;
            try
            {
                ConvaiMemorySettingsSnapshot settings =
                    await ConvaiMemorySettingsAuthoring.GetAsync(CharacterId, CancellationToken.None);

                Assert.That(settings.Succeeded, Is.False);
                Assert.That(settings.Error, Is.EqualTo(ConvaiMemorySettingsAuthoring.MissingApiKeyError));
            }
            finally
            {
                ConvaiMemorySettingsAuthoring.CreateClient = original;
            }
        }

        [TestCase(HttpStatusCode.NotFound)]
        [TestCase(HttpStatusCode.Forbidden)]
        public async Task CharacterNotOwned_SaysItCannotBeEdited(HttpStatusCode status)
        {
            using var service = ConvaiMemorySettingsServiceFake.Install("{}", (int)status);

            ConvaiMemorySettingsSnapshot settings =
                await ConvaiMemorySettingsAuthoring.UpdateAsync(CharacterId, true, null, CancellationToken.None);

            Assert.That(settings.Succeeded, Is.False);
            Assert.That(settings.Error, Is.EqualTo(ConvaiMemorySettingsAuthoring.NotEditableError));
            Assert.That(service.RequestPaths, Is.EqualTo(new[] { "character/get" }));
        }
    }

    /// <summary>
    ///     Answers the memory settings calls the editor makes, in place of the Convai service, and records them.
    ///     Public with plain types so the AI tool tests can use it.
    /// </summary>
    public sealed class ConvaiMemorySettingsServiceFake : IDisposable
    {
        private readonly Func<ConvaiPlatformClient> _original;
        private readonly List<string> _requestPaths = new();
        private string _memorySettingsJson;

        private ConvaiMemorySettingsServiceFake(string memorySettingsJson, int getStatus)
        {
            _memorySettingsJson = memorySettingsJson;
            var transport = new RecordingApiTransport
            {
                Respond = request =>
                {
                    string path = request.Uri.AbsolutePath.TrimStart('/');
                    _requestPaths.Add(path);
                    LastBody = RecordingApiTransport.BodyText(request);
                    if (path == "character/get" && getStatus != 200)
                        return RecordingApiTransport.Reply(request, "{\"ERROR\":\"no\"}", getStatus);
                    if (path == "character/update")
                        _memorySettingsJson = JObject.Parse(RecordingApiTransport.BodyText(request)!)["memorySettings"]!.ToString();
                    return RecordingApiTransport.Reply(request,
                        path == "character/get" ? $"{{\"memory_settings\":{_memorySettingsJson}}}" : "{}");
                }
            };

            _original = ConvaiMemorySettingsAuthoring.CreateClient;
            ConvaiMemorySettingsAuthoring.CreateClient = () =>
                new ConvaiPlatformClient(
                    new ConvaiPlatformOptions(new Uri("https://api.convai.com/"), ConvaiCredential.ApiKey("test-api-key")),
                    transport);
        }

        /// <summary>The paths requested, in order, without the host.</summary>
        public IReadOnlyList<string> RequestPaths => _requestPaths.ToList();

        /// <summary>The body of the last request.</summary>
        public string LastBody { get; private set; }

        /// <param name="memorySettingsJson">The character's <c>memory_settings</c> object.</param>
        /// <param name="getStatus">The HTTP status <c>character/get</c> answers with.</param>
        public static ConvaiMemorySettingsServiceFake Install(string memorySettingsJson, int getStatus = 200) =>
            new(memorySettingsJson, getStatus);

        public void Dispose() => ConvaiMemorySettingsAuthoring.CreateClient = _original;
    }
}
