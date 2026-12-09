using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Convai.Transport.WebGL
{
    /// <summary>
    ///     Builds the options object that livekit-client's <c>LocalParticipant.publishData(data, options)</c> reads.
    ///     Positional arguments made every packet lossy and dropped its destination and topic.
    /// </summary>
    internal static class WebGLDataPublishOptions
    {
        internal static string ToJson(bool reliable, string[] destinationIdentities, string topic)
        {
            var options = new JObject { ["reliable"] = reliable };
            if (destinationIdentities is { Length: > 0 })
                options["destinationIdentities"] = new JArray(destinationIdentities);
            if (!string.IsNullOrEmpty(topic))
                options["topic"] = topic;
            return options.ToString(Formatting.None);
        }
    }
}
