using Convai.Transport.WebGL;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    public class WebGLDataPublishOptionsTests
    {
        [Test]
        public void ReliableTargetedPublish_BuildsLiveKitOptionsObject()
        {
            JObject options = JObject.Parse(WebGLDataPublishOptions.ToJson(true, new[] { "agent-1" }, "rtvi"));

            Assert.That(options.Value<bool>("reliable"), Is.True);
            Assert.That(options["destinationIdentities"].ToObject<string[]>(), Is.EqualTo(new[] { "agent-1" }));
            Assert.That(options.Value<string>("topic"), Is.EqualTo("rtvi"));
        }

        [Test]
        public void LossyBroadcast_OmitsDestinationAndTopic()
        {
            JObject options = JObject.Parse(WebGLDataPublishOptions.ToJson(false, null, null));

            Assert.That(options.Value<bool>("reliable"), Is.False);
            Assert.That(options.ContainsKey("destinationIdentities"), Is.False);
            Assert.That(options.ContainsKey("topic"), Is.False);
        }
    }
}
