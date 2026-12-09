using System.Collections.Generic;
using System.IO;
using System.Linq;
using Convai.Modules.Emotion.Components;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Convai.Tests.EditMode.Emotion
{
    /// <summary>
    ///     Guards that no serialized field on the Emotion component can be edited by nobody. The
    ///     personality asset's fields are guarded by <see cref="EmotionConfigSectionGuardTests" />.
    /// </summary>
    /// <remarks>
    ///     This is the permanent fix for a defect that shipped: five fields configuring the
    ///     post-action mood reaction were serialized on <see cref="ConvaiEmotionController" />,
    ///     drawn by no inspector, and caught by no fallback iterator — so the feature they
    ///     configured could not be used, changed, or discovered by anyone.
    /// </remarks>
    public sealed class EmotionInspectorReachabilityTests
    {
        private static string PackageRoot => Convai.Editor.ConvaiSdkLocation.SdkRoot;

        /// <summary>
        ///     Reads the Emotion component's serialized field names off a throwaway instance. The
        ///     probe is hosted on an <see cref="EmbodimentTestRig" /> rather than a bare
        ///     <see cref="GameObject" />, so the component finds the context it needs and enables
        ///     cleanly — on a bare object it would correctly report that it is not on a Convai
        ///     character, and every run of this fixture would log a setup error for a probe nobody
        ///     intends to use.
        /// </summary>
        private static List<string> ControllerSerializedFieldNames()
        {
            EmbodimentTestRig rig = EmbodimentTestRig.Create("reachability-probe");
            try
            {
                var instance = rig.Root.AddComponent<ConvaiEmotionController>();
                var names = new List<string>();
                var serialized = new SerializedObject(instance);
                SerializedProperty iterator = serialized.GetIterator();
                bool enterChildren = true;
                while (iterator.NextVisible(enterChildren))
                {
                    enterChildren = false;
                    if (iterator.propertyPath == "m_Script") continue;
                    names.Add(iterator.propertyPath);
                }
                return names;
            }
            finally
            {
                rig.Dispose();
            }
        }

        [Test]
        public void EveryControllerField_IsDrawnByTheInspector()
        {
            string inspector = File.ReadAllText(Path.Combine(PackageRoot,
                "SDK", "Modules", "Emotion", "Editor", "ConvaiEmotionControllerEditor.cs"));

            // Fields the inspector deliberately never draws, each with a reason. Empty today: every
            // serialized field on the component is a user-facing setting.
            var intentionallyHidden = new HashSet<string>();

            List<string> unreachable = ControllerSerializedFieldNames()
                .Where(f => !intentionallyHidden.Contains(f))
                .Where(f => !inspector.Contains($"\"{f}\""))
                .ToList();

            Assert.That(unreachable, Is.Empty,
                "These fields are serialized on the Emotion component but no inspector draws them, " +
                "so nobody can edit the behaviour they configure: " + string.Join(", ", unreachable));
        }
    }
}
