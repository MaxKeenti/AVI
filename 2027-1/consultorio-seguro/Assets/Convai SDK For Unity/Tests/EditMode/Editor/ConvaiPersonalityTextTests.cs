using Convai.Editor.Ownership;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Convai.Tests.EditMode.Editor
{
    public class ConvaiPersonalityTextTests
    {
        [Test]
        public void ConfirmTitle_NamesTheTypeInTitleCase() =>
            Assert.AreEqual("Apply The Warm Character Type?", ConvaiPersonalityText.ConfirmTitle("Warm"));

        [Test]
        public void ConfirmMessage_EndsWithTheUndoHint()
        {
            string message = ConvaiPersonalityText.ConfirmMessage("Warm description.", "Replaces the tuning.");
            Assert.That(message, Does.StartWith("Warm description.\n\nReplaces the tuning. "));
            Assert.That(message, Does.EndWith(ConvaiPersonalityText.UndoHint));
        }

        [Test]
        public void CharacterTypes_ReportsIndexAndAppliesByIndex()
        {
            var asset = ScriptableObject.CreateInstance<TestSettings>();
            try
            {
                var types = new ConvaiCharacterTypes<TestSettings>(new[] { new GUIContent("Warm") },
                    value => value.Index, "Replaces the tuning.", (value, index) => value.Index = index);
                asset.Index = -1;
                Assert.AreEqual(-1, types.IndexOf(asset));
                types.Apply(asset, 0);
                Assert.AreEqual(0, types.IndexOf(asset));
            }
            finally { Object.DestroyImmediate(asset); }
        }

        [Test]
        public void OwnedEdit_BeginOnACachedView_UsesThatView()
        {
            var asset = ScriptableObject.CreateInstance<TestSettings>();
            try
            {
                using var view = new SerializedObject(asset);
                using var edit = ConvaiOwnedEdit.Begin(view, null, null);
                Assert.AreSame(view, edit.Serialized);
                Assert.IsNull(ConvaiOwnedEdit.Begin((SerializedObject)null, null, null).Serialized);
            }
            finally { Object.DestroyImmediate(asset); }
        }

        private sealed class TestSettings : ScriptableObject
        {
            public int Index;
        }
    }
}
