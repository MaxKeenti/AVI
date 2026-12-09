using System.Reflection;
using Convai.Api.Transport;
using Convai.CharacterApi;
using Convai.CoreApi;
using Convai.PlatformApi;
using Convai.Runtime;
using Convai.Runtime.Configuration;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Settings
{
    public class ConvaiRestOptionsFactoryTests
    {
        private const string DefaultProductionBaseUrl = "https://api.convai.com/";

        [Test]
        public void Create_Production_UsesProductionEnvironment()
        {
            ConvaiPlatformOptions options =
                ConvaiRestOptionsFactory.CreatePlatformOptions("key", ConvaiApiEnvironment.Production, null);
            ConvaiCharacterApiOptions character =
                ConvaiRestOptionsFactory.CreateCharacterApiOptions("key", ConvaiApiEnvironment.Production);

            Assert.AreEqual("key", options.Credential.Value);
            Assert.AreEqual(ConvaiCredentialKind.ApiKey, options.Credential.Kind);
            Assert.AreEqual(DefaultProductionBaseUrl, options.BaseUri.AbsoluteUri);
            Assert.That(character.BaseUri.ToString(), Is.EqualTo("https://api2.convai.com/"));
        }

        [TestCase(ConvaiApiEnvironment.Preview, "https://api-preview.convai.com/", "https://api2-preview.convai.com/")]
        [TestCase(ConvaiApiEnvironment.Staging, "https://api-stg.convai.com/", "https://api2-stg.convai.com/")]
        public void Create_ManagedEnvironment_UsesThatEnvironmentsHosts(ConvaiApiEnvironment environment,
            string restBaseUrl, string characterApiBaseUrl)
        {
            ConvaiPlatformOptions options =
                ConvaiRestOptionsFactory.CreatePlatformOptions("key", environment, "https://ignored.example/");
            ConvaiCharacterApiOptions character =
                ConvaiRestOptionsFactory.CreateCharacterApiOptions("key", environment, "https://ignored.example/");

            Assert.AreEqual(restBaseUrl, options.BaseUri.AbsoluteUri);
            Assert.That(character.BaseUri.ToString(), Is.EqualTo(characterApiBaseUrl));
        }

        [Test]
        public void SavedEnvironmentValues_KeepTheirMeaning()
        {
            // Project settings store the number: 1 was Beta (a Preview REST alias) and 2 was Custom.
            Assert.That((int)ConvaiApiEnvironment.Production, Is.EqualTo(0));
            Assert.That((int)ConvaiApiEnvironment.Preview, Is.EqualTo(1));
            Assert.That((int)ConvaiApiEnvironment.Custom, Is.EqualTo(2));
            Assert.That((int)ConvaiApiEnvironment.Staging, Is.EqualTo(3));
        }

        [Test]
        public void Create_Custom_UsesCustomBaseUrl()
        {
            ConvaiPlatformOptions options =
                ConvaiRestOptionsFactory.CreatePlatformOptions("key", ConvaiApiEnvironment.Custom, " https://rest.example.com/ ");

            Assert.AreEqual("https://rest.example.com/", options.BaseUri.AbsoluteUri);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        public void Create_Custom_WithEmptyOverride_KeepsProductionBaseUrl(string overrideUrl)
        {
            ConvaiPlatformOptions options =
                ConvaiRestOptionsFactory.CreatePlatformOptions("key", ConvaiApiEnvironment.Custom, overrideUrl);
            ConvaiCharacterApiOptions character =
                ConvaiRestOptionsFactory.CreateCharacterApiOptions("key", ConvaiApiEnvironment.Custom, overrideUrl);

            Assert.AreEqual(DefaultProductionBaseUrl, options.BaseUri.AbsoluteUri);
            Assert.That(character.BaseUri.ToString(), Is.EqualTo("https://api2.convai.com/"));
        }

        [Test]
        public void CreatePlatformOptions_RejectsACustomUrlThatIsNotAbsolute()
        {
            ConvaiApiException error = Assert.Throws<ConvaiApiException>(() =>
                ConvaiRestOptionsFactory.CreatePlatformOptions("key", ConvaiApiEnvironment.Custom, "rest.example.com"));

            Assert.AreEqual(ConvaiApiErrorCategory.BadRequest, error.Category);
        }

        [Test]
        public void Create_CustomCharacterHostIsIndependentOfTheRestHost()
        {
            ConvaiPlatformOptions options =
                ConvaiRestOptionsFactory.CreatePlatformOptions("key", ConvaiApiEnvironment.Custom, "https://legacy.example/");
            ConvaiCharacterApiOptions character = ConvaiRestOptionsFactory.CreateCharacterApiOptions("key",
                ConvaiApiEnvironment.Custom, "https://character.example/api", "workspace");

            Assert.That(options.BaseUri.AbsoluteUri, Is.EqualTo("https://legacy.example/"));
            Assert.That(character.BaseUri.AbsoluteUri, Is.EqualTo("https://character.example/api/"));
            Assert.That(character.WorkspaceId, Is.EqualTo("workspace"));
        }

        [Test]
        public void CreateCharacterApiOptions_UsesTheEnvironmentAndWorkspace()
        {
            var settings = UnityEngine.ScriptableObject.CreateInstance<ConvaiSettings>();
            try
            {
                settings.SetApiKey("key");
                typeof(ConvaiSettings)
                    .GetField("_apiEnvironment", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.SetValue(settings, ConvaiApiEnvironment.Staging);
                typeof(ConvaiSettings)
                    .GetField("_characterWorkspaceId", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.SetValue(settings, "workspace");

                ConvaiCharacterApiOptions options = ConvaiRestOptionsFactory.CreateCharacterApiOptions(settings);

                Assert.That(options.BaseUri.ToString(), Is.EqualTo("https://api2-stg.convai.com/"));
                Assert.That(options.WorkspaceId, Is.EqualTo("workspace"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(settings);
            }
        }

        [TestCase(false, ConvaiCredentialKind.ApiKey)]
        [TestCase(true, ConvaiCredentialKind.AuthToken)]
        public void CreateCoreApiOptions_UsesTheConnectUrlCredentialTimeoutAndSdkVersion(
            bool usesAuthToken,
            ConvaiCredentialKind expectedKind)
        {
            var settings = UnityEngine.ScriptableObject.CreateInstance<ConvaiSettings>();
            try
            {
                typeof(ConvaiSettings)
                    .GetField("_connectionTimeout", BindingFlags.Instance | BindingFlags.NonPublic)
                    ?.SetValue(settings, 47f);

                ConvaiCoreApiOptions options = ConvaiRestOptionsFactory.CreateCoreApiOptions(
                    "https://live.convai.com/connect", "credential", usesAuthToken, settings);

                Assert.AreEqual("https://live.convai.com/connect", options.ConnectUri.AbsoluteUri);
                Assert.AreEqual("credential", options.Credential.Value);
                Assert.AreEqual(expectedKind, options.Credential.Kind);
                Assert.AreEqual(47d, options.Timeout.TotalSeconds);
                Assert.AreEqual(ConvaiSDK.Version.ToString(), options.ClientVersion);
                Assert.AreEqual(ConvaiCoreApiOptions.DefaultInvocationSource, options.InvocationSource);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(settings);
            }
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("live.convai.com/connect")]
        public void CreateCoreApiOptions_RejectsAConnectUrlThatIsNotAbsolute(string connectUrl)
        {
            ConvaiApiException error = Assert.Throws<ConvaiApiException>(() =>
                ConvaiRestOptionsFactory.CreateCoreApiOptions(connectUrl, "credential", false, null));

            Assert.AreEqual(ConvaiApiErrorCategory.BadRequest, error.Category);
        }
    }
}
