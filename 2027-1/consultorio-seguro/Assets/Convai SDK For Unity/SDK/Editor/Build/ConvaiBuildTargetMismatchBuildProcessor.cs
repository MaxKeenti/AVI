using System;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace Convai.Editor.Build
{
    /// <summary>
    ///     Stops a player build that crosses the WebGL boundary: a WebGL player built while the Editor's active
    ///     build target is another platform, or another platform's player built while it is WebGL.
    /// </summary>
    /// <remarks>
    ///     Unity collects a player's <c>RuntimeInitializeOnLoadMethod</c> methods only from the assemblies that fit
    ///     the Editor's active build target, not the target being built. The SDK's browser transport and its native
    ///     transport live in assemblies limited to one side of that boundary, so a build across it compiles them
    ///     into the player without their start-up methods: a WebGL player halts on its first connection, and a
    ///     native player never starts LiveKit. The build itself reports success, which is why it is stopped here.
    ///     Measured on Unity 6000.0.80f1 and 6000.6.3f1.
    /// </remarks>
    internal sealed class ConvaiBuildTargetMismatchBuildProcessor : IPreprocessBuildWithReport
    {
        // Early, so the reason is among the first errors a stopped build logs.
        private const int CallbackOrder = -20000;

        /// <inheritdoc />
        public int callbackOrder => CallbackOrder;

        /// <inheritdoc />
        public void OnPreprocessBuild(BuildReport report)
        {
            if (TryDescribeMismatch(EditorUserBuildSettings.activeBuildTarget, report.summary.platform,
                    out string message))
            {
                throw new BuildFailedException(message);
            }
        }

        /// <summary>
        ///     Whether a player for <paramref name="playerTarget" /> built while <paramref name="activeTarget" /> is
        ///     the Editor's active build target would lose the SDK's start-up methods, and what to do about it.
        /// </summary>
        /// <remarks>
        ///     Unity still calls the remaining preprocessors of a build after this one has failed it, so a
        ///     preprocessor that changes the project asks here first.
        /// </remarks>
        internal static bool TryDescribeMismatch(BuildTarget activeTarget, BuildTarget playerTarget, out string message)
        {
            if ((activeTarget == BuildTarget.WebGL) == (playerTarget == BuildTarget.WebGL))
            {
                message = null;
                return false;
            }

            string player = CurrentName(playerTarget);
            string playerGroup = CurrentName(BuildPipeline.GetBuildTargetGroup(playerTarget));
            message =
                $"Convai stopped this {player} build because the Editor's active build target is " +
                $"{CurrentName(activeTarget)}. " +
                "Unity leaves the SDK's LiveKit start-up code out of a player built that way, and the player then " +
                "fails on its first connection. " +
                $"Start the Editor with -buildTarget {player}, or call " +
                $"EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.{playerGroup}, " +
                $"BuildTarget.{player}) before BuildPipeline.BuildPlayer. " +
                "When you build with a Build Profile, switch to that profile first.";
            return true;
        }

        // The name to write in code. Several values of both enums also carry an obsolete name (iOS is iPhone as
        // well), and ToString may pick that one, which no longer compiles.
        private static string CurrentName<TEnum>(TEnum value) where TEnum : Enum
        {
            foreach (FieldInfo field in typeof(TEnum).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                if (value.Equals(field.GetValue(null)) && !field.IsDefined(typeof(ObsoleteAttribute), false))
                {
                    return field.Name;
                }
            }

            return value.ToString();
        }
    }
}
