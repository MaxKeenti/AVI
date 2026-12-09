using System;
using System.Reflection;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Editor
{
    /// <summary>
    ///     Chips and status words are read in the static initializers of inspectors and windows,
    ///     which run inside a ScriptableObject constructor, where Unity forbids reading the editor
    ///     skin. A chip that read its tint when created threw there and left the type unusable until
    ///     the next reload. These tests construct a ScriptableObject whose field initializer does
    ///     what those statics do. A canary first reads the skin directly, so a pass also proves the
    ///     environment still enforces the rule.
    /// </summary>
    internal class ConvaiEditorStaticsSafetyTests
    {
        /// <summary>Runs the probe from an instance field initializer, so it runs in the constructor.</summary>
        private sealed class ProbeAsset : ScriptableObject
        {
            internal readonly Exception Canary = ReadSkin();
            internal readonly Exception Failure = Probe();
            internal readonly int ChipsRead = s_chipsRead;
        }

        private static int s_chipsRead;

        /// <summary>Reads a skin-dependent colour directly; this must throw in a constructor.</summary>
        private static Exception ReadSkin()
        {
            try
            {
                _ = ConvaiEditorTheme.StatusIdle;
                return null;
            }
            catch (Exception exception)
            {
                return exception;
            }
        }

        private static Exception Probe()
        {
            try
            {
                s_chipsRead = 0;
                var created = new ConvaiEditorChip(
                    "Probe", "Created in a constructor.", () => ConvaiEditorTheme.StatusIdle);
                Touch(created.Content);

                // The entries were built long before this test runs. Run their static initializers
                // again here, in the constructor, so an entry that evaluates a colour when created
                // throws now. The fresh entries replace the old ones until the next script reload.
                typeof(ConvaiEditorChips).TypeInitializer?.Invoke(null, null);
                typeof(ConvaiSetupStatus).TypeInitializer?.Invoke(null, null);

                foreach (FieldInfo field in typeof(ConvaiEditorChips).GetFields(
                             BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (field.FieldType != typeof(ConvaiEditorChip)) continue;
                    Touch(((ConvaiEditorChip)field.GetValue(null)).Content);
                    s_chipsRead++;
                }

                foreach (ConvaiModuleFindingSeverity severity in Enum.GetValues(typeof(ConvaiModuleFindingSeverity)))
                foreach (ConvaiSetupTone tone in Enum.GetValues(typeof(ConvaiSetupTone)))
                {
                    _ = ConvaiSetupStatus.Word(severity, tone);
                    Touch(ConvaiSetupStatus.Chip(true, severity, tone).Content);
                    Touch(ConvaiSetupStatus.Chip(false, severity, tone).Content);
                }

                return null;
            }
            catch (Exception exception)
            {
                return exception;
            }
        }

        private static void Touch(GUIContent content)
        {
            if (content == null) throw new InvalidOperationException("A chip has no content.");
            _ = content.text;
        }

        [TearDown]
        public void TearDown() => LogAssert.NoUnexpectedReceived();

        [Test]
        public void ChipsAndStatusWords_AreSafeToReadWhileAScriptableObjectIsConstructed()
        {
            var probe = ScriptableObject.CreateInstance<ProbeAsset>();
            try
            {
                Assert.That(probe, Is.Not.Null);
                Assert.That(probe.Canary, Is.Not.Null,
                    "Reading the skin in a constructor did not throw, so this test cannot catch a regression.");
                Assert.That(probe.Failure, Is.Null, probe.Failure?.ToString());
                Assert.That(probe.ChipsRead, Is.GreaterThan(0), "The probe found no chips to read.");
            }
            finally
            {
                Object.DestroyImmediate(probe);
            }
        }
    }
}
