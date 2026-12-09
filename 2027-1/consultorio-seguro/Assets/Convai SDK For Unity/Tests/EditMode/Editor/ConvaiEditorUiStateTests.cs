using System;
using Convai.Editor.UI;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Editor
{
    internal class ConvaiEditorUiStateTests
    {
        [Test]
        public void KeysIncludeNormalizedOwnerAndNameAndScopeProjectByPath()
        {
            const string key = "Convai.Editor.TestOwner.SelectedPage";
            const string owner = " Test Owner ";
            const string name = "Selected Page";
            Assert.AreEqual(key, ConvaiEditorUiState.BuildKey(owner, name, ConvaiEditorUiScope.Session));
            Assert.AreEqual(key, ConvaiEditorUiState.BuildKey(owner, name, ConvaiEditorUiScope.Machine));
            Assert.AreEqual($"{key}@{Hash128.Compute(UnityEngine.Application.dataPath)}",
                ConvaiEditorUiState.BuildKey(owner, name, ConvaiEditorUiScope.Project));
            Assert.AreEqual("Convai.Editor.Unknown.Unknown",
                ConvaiEditorUiState.BuildKey(null, "  ", ConvaiEditorUiScope.Session));
        }

        [TestCase("Host", "Sec", "Convai.Editor.Host.Sec.Expanded")]
        [TestCase(null, " ", "Convai.Editor.Unknown.Unknown.Expanded")]
        [TestCase(" Host ", " Section Id\t", "Convai.Editor.Host.SectionId.Expanded")]
        public void SectionKeysMatchExistingFolds(string host, string section, string expected)
        {
            Assert.AreEqual(expected, ConvaiEditorSectionState.BuildKey(host, section));
        }

        [TestCase(ConvaiEditorUiScope.Session)]
        [TestCase(ConvaiEditorUiScope.Project)]
        [TestCase(ConvaiEditorUiScope.Machine)]
        public void ValuesRoundTripAndReturnTheirDefaultsAfterDeletion(ConvaiEditorUiScope scope)
        {
            string owner = "UiStateTest" + Guid.NewGuid().ToString("N");
            try
            {
                ConvaiEditorUiState.SetBool(owner, "Bool", true, scope);
                ConvaiEditorUiState.SetInt(owner, "Int", 17, scope);
                ConvaiEditorUiState.SetFloat(owner, "Float", 1.25f, scope);
                ConvaiEditorUiState.SetString(owner, "String", "stored", scope);

                Assert.AreEqual(true, ConvaiEditorUiState.GetBool(owner, "Bool", false, scope));
                Assert.AreEqual(17, ConvaiEditorUiState.GetInt(owner, "Int", -1, scope));
                Assert.AreEqual(1.25f, ConvaiEditorUiState.GetFloat(owner, "Float", -1f, scope));
                Assert.AreEqual("stored", ConvaiEditorUiState.GetString(owner, "String", "missing", scope));

                foreach (string name in new[] { "Bool", "Int", "Float", "String" })
                    ConvaiEditorUiState.Delete(owner, name, scope);

                Assert.AreEqual(false, ConvaiEditorUiState.GetBool(owner, "Bool", false, scope));
                Assert.AreEqual(-1, ConvaiEditorUiState.GetInt(owner, "Int", -1, scope));
                Assert.AreEqual(-1f, ConvaiEditorUiState.GetFloat(owner, "Float", -1f, scope));
                Assert.AreEqual("missing", ConvaiEditorUiState.GetString(owner, "String", "missing", scope));
            }
            finally
            {
                foreach (string name in new[] { "Bool", "Int", "Float", "String" })
                    ConvaiEditorUiState.Delete(owner, name, scope);
            }
        }

        [TestCase(ConvaiEditorUiScope.Session)]
        [TestCase(ConvaiEditorUiScope.Project)]
        [TestCase(ConvaiEditorUiScope.Machine)]
        public void TryGetBoolReportsWhetherAValueIsStored(ConvaiEditorUiScope scope)
        {
            string owner = "UiStateTest" + Guid.NewGuid().ToString("N");
            try
            {
                Assert.IsFalse(ConvaiEditorUiState.TryGetBool(owner, "Bool", scope, out _));

                ConvaiEditorUiState.SetBool(owner, "Bool", false, scope);
                Assert.IsTrue(ConvaiEditorUiState.TryGetBool(owner, "Bool", scope, out bool stored));
                Assert.IsFalse(stored);

                ConvaiEditorUiState.SetBool(owner, "Bool", true, scope);
                Assert.IsTrue(ConvaiEditorUiState.TryGetBool(owner, "Bool", scope, out stored));
                Assert.IsTrue(stored);

                ConvaiEditorUiState.Delete(owner, "Bool", scope);
                Assert.IsFalse(ConvaiEditorUiState.TryGetBool(owner, "Bool", scope, out _));
            }
            finally
            {
                ConvaiEditorUiState.Delete(owner, "Bool", scope);
            }
        }

        [Test]
        public void SameNameCanHoldIndependentSessionProjectAndMachineValues()
        {
            string owner = "UiStateTest" + Guid.NewGuid().ToString("N");
            try
            {
                ConvaiEditorUiState.SetInt(owner, "Value", 1, ConvaiEditorUiScope.Session);
                ConvaiEditorUiState.SetInt(owner, "Value", 2, ConvaiEditorUiScope.Project);
                ConvaiEditorUiState.SetInt(owner, "Value", 3, ConvaiEditorUiScope.Machine);
                Assert.AreEqual(1, ConvaiEditorUiState.GetInt(owner, "Value", 0, ConvaiEditorUiScope.Session));
                Assert.AreEqual(2, ConvaiEditorUiState.GetInt(owner, "Value", 0, ConvaiEditorUiScope.Project));
                Assert.AreEqual(3, ConvaiEditorUiState.GetInt(owner, "Value", 0, ConvaiEditorUiScope.Machine));
            }
            finally
            {
                foreach (ConvaiEditorUiScope scope in Enum.GetValues(typeof(ConvaiEditorUiScope)))
                    ConvaiEditorUiState.Delete(owner, "Value", scope);
            }
        }
    }
}
