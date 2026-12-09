using System;
using System.Collections.Generic;
using Convai.Domain.Abstractions;
using Convai.Transport.WebGL;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Runs the JavaScript test of the WebGL microphone permission bridge exports
    ///     (<c>Tests/EditMode/WebGL~/livekit-bridge-microphone-permission.test.js</c>) against a fake browser;
    ///     see <see cref="WebGLNodeTest" />. It is what stands behind the permission service in a WebGL
    ///     player.
    /// </summary>
    internal sealed class WebGLMicrophonePermissionBridgeTests
    {
        [Test]
        public void TheBridgeReportsTheBrowsersAnswer_AndARequestAsksWithoutKeepingTheMicrophone()
        {
            // The JavaScript side has no way to read C#, so it is handed what C# expects of the bridge: the
            // codes of MicrophoneAccess, and the error names WebGLMicrophoneFailure sorts a failed capture by.
            // The script fails when these are not the values it tests the bridge against.
            var contract = new List<string>();
            foreach (MicrophoneAccess access in Enum.GetValues(typeof(MicrophoneAccess)))
                contract.Add($"{access}={(int)access}");
            contract.Add($"PermissionDenial={string.Join(",", WebGLMicrophoneFailure.PermissionDenialNames)}");
            contract.Add($"MissingDevice={string.Join(",", WebGLMicrophoneFailure.MissingDeviceNames)}");

            WebGLNodeTest.Run("livekit-bridge-microphone-permission.test.js", contract.ToArray());
        }
    }
}
