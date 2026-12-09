using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Runs one of the JavaScript tests under <c>Tests/EditMode/WebGL~</c> with Node.js, so the part of a
    ///     WebGL feature that lives in the browser is checked with the rest of the suite.
    /// </summary>
    /// <remarks>
    ///     The files of the LiveKit web plugin (<c>livekit-bridge.jslib</c>, <c>livekit-client.jspre</c>) only
    ///     execute in a WebGL player, so their tests are JavaScript files that load one of them against a fake
    ///     browser. Node.js is taken from <c>CONVAI_NODE</c>, then PATH, then the usual install folders, because
    ///     an Editor started from the Dock or Hub does not inherit the shell's PATH. Without Node.js the calling
    ///     test is ignored, not passed, so a missing runtime is visible in the results; a gate sets
    ///     <c>CONVAI_REQUIRE_NODE=1</c> to fail instead.
    /// </remarks>
    internal static class WebGLNodeTest
    {
        private const string NodeOverrideVariable = "CONVAI_NODE";
        private const string RequireNodeVariable = "CONVAI_REQUIRE_NODE";
        private const string PackageName = "com.convai.convai-sdk-for-unity";
        private const string BridgeLibrary = "livekit-bridge.jslib";
        private const int TimeoutMilliseconds = 30000;

        /// <summary>
        ///     Runs <paramref name="scriptName" /> against the WebGL bridge (<c>livekit-bridge.jslib</c>) and
        ///     fails the calling test unless it exits with 0.
        /// </summary>
        /// <param name="scriptName">The script's file name in <c>Tests/EditMode/WebGL~</c>.</param>
        /// <param name="arguments">
        ///     What the script is told after the library's path, for a script that checks the library against
        ///     values only C# knows. Each must need no quoting on a command line.
        /// </param>
        internal static void Run(string scriptName, params string[] arguments) =>
            RunAgainst(BridgeLibrary, scriptName, arguments);

        /// <summary>
        ///     Runs <paramref name="scriptName" /> against <paramref name="webPluginFile" /> and fails the calling
        ///     test unless it exits with 0.
        /// </summary>
        /// <param name="webPluginFile">
        ///     The file of the LiveKit web plugin's <c>Runtime/Plugins</c> folder the script tests. Its path is
        ///     the script's first argument.
        /// </param>
        /// <param name="scriptName">The script's file name in <c>Tests/EditMode/WebGL~</c>.</param>
        /// <param name="arguments">
        ///     What the script is told after the library's path. Each must need no quoting on a command line.
        /// </param>
        internal static void RunAgainst(string webPluginFile, string scriptName, params string[] arguments)
        {
            string node = FindNode();
            if (node == null)
            {
                const string missing = "Node.js was not found in " + NodeOverrideVariable +
                                       ", PATH or the usual install folders, so the WebGL JavaScript test cannot run here.";
                if (Environment.GetEnvironmentVariable(RequireNodeVariable) == "1")
                    Assert.Fail(missing);
                Assert.Ignore(missing);
            }

            string package = Convai.Editor.ConvaiSdkLocation.SdkRoot;
            Assert.IsNotNull(package, $"Could not resolve the {PackageName} package.");
            string script = Path.Combine(package, "Tests", "EditMode", "WebGL~", scriptName);
            string library = Path.Combine(package, "Plugins", "client-sdk-unity-web", "Runtime", "Plugins", webPluginFile);
            Assert.IsTrue(File.Exists(script), $"Missing {script}.");
            Assert.IsTrue(File.Exists(library), $"Missing {library}.");

            string commandLine = $"\"{script}\" \"{library}\"";
            foreach (string argument in arguments)
            {
                StringAssert.IsMatch("^[A-Za-z0-9=,_.-]+$", argument, "An argument must need no quoting.");
                commandLine += " " + argument;
            }

            var start = new ProcessStartInfo(node, commandLine)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using Process process = Process.Start(start);
            Assert.IsNotNull(process, "Node.js could not be started.");
            // Both streams are drained concurrently, so neither can fill and stall the process.
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeoutMilliseconds))
            {
                process.Kill();
                Assert.Fail($"{scriptName} did not finish in time.");
            }

            process.WaitForExit();
            Assert.AreEqual(0, process.ExitCode, $"{scriptName} failed:\n{output.Result}\n{error.Result}");
        }

        private static string FindNode()
        {
            string overridden = Environment.GetEnvironmentVariable(NodeOverrideVariable);
            if (!string.IsNullOrWhiteSpace(overridden) && File.Exists(overridden)) return overridden;

            bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
            string executable = windows ? "node.exe" : "node";
            string path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            var directories = new List<string>(path.Split(Path.PathSeparator));
            if (windows)
            {
                directories.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs"));
            }
            else
            {
                directories.Add("/opt/homebrew/bin");
                directories.Add("/usr/local/bin");
                directories.AddRange(NvmBinDirectories());
            }

            foreach (string directory in directories)
            {
                if (string.IsNullOrWhiteSpace(directory)) continue;
                try
                {
                    string candidate = Path.Combine(directory.Trim().Trim('"'), executable);
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException)
                {
                    // A malformed PATH entry names nothing to run.
                }
            }

            return null;
        }

        // nvm installs each version under ~/.nvm/versions/node/<version>/bin; tried in reverse name order.
        private static IEnumerable<string> NvmBinDirectories()
        {
            string versions = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nvm", "versions", "node");
            if (!Directory.Exists(versions)) return Array.Empty<string>();

            string[] installed = Directory.GetDirectories(versions);
            Array.Sort(installed, StringComparer.Ordinal);
            Array.Reverse(installed);
            for (int i = 0; i < installed.Length; i++) installed[i] = Path.Combine(installed[i], "bin");
            return installed;
        }
    }
}
