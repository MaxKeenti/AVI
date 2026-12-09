using System.Reflection;
using Convai.Editor.Build;
using LiveKit.Editor;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    /// The Mac build processor keeps its own copy of the folder the vendored FFI downloader writes to,
    /// because the downloader only has a private field. Reflection stays here until the fork exposes a constant.
    /// </summary>
    [TestFixture]
    public sealed class LiveKitFfiPluginPathGuardTests
    {
        [Test]
        public void MacBuildProcessorPluginRoot_MatchesFfiDownloaderPluginsPath()
        {
            FieldInfo field = typeof(LiveKitFFIDownloader).GetField("PluginsPath", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(field, Is.Not.Null, "LiveKitFFIDownloader.PluginsPath was renamed; update this guard.");

            string downloaderPath = ((string)field.GetValue(null)).Replace('\\', '/').TrimEnd('/');
            string processorSuffix = ConvaiMacNativePluginBuildProcessor.PluginRoot.Substring("Assets".Length);

            Assert.That(downloaderPath, Does.EndWith(processorSuffix));
        }
    }
}
