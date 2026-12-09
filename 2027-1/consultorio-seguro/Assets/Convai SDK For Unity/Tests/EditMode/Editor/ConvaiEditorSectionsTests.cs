using System;
using Convai.Editor.UI;
using NUnit.Framework;
using UnityEditor;

namespace Convai.Tests.EditMode.Editor
{
    /// <summary>
    ///     Covers the section module's expansion cache: the caller's default when nothing is stored,
    ///     on every read, a stored value over either default, a set value read back and written
    ///     through to the store, the store read once and memory after, and the session scope kept
    ///     apart from the persistent one.
    /// </summary>
    [TestFixture]
    public class ConvaiEditorSectionsTests
    {
        private static readonly string[] SectionIds = { "First", "Second" };

        /// <summary>A host no other test or editor uses, so the static cache starts empty for it.</summary>
        private string _host;

        [SetUp]
        public void SetUp() => _host = "ConvaiEditorSectionsTests" + Guid.NewGuid().ToString("N");

        [TearDown]
        public void TearDown()
        {
            foreach (string sectionId in SectionIds)
            {
                string key = ConvaiEditorSectionState.BuildKey(_host, sectionId);
                EditorPrefs.DeleteKey(key);
                SessionState.EraseBool(key);
            }
        }

        [Test]
        public void GetExpanded_NothingStored_ReturnsTheDefault()
        {
            Assert.IsTrue(ConvaiEditorSections.GetExpanded(_host, "First", true));
            Assert.IsFalse(ConvaiEditorSections.GetExpanded(_host, "Second", false));
            Assert.IsTrue(ConvaiEditorSections.GetExpanded(_host, "First", true, sessionScoped: true));
            Assert.IsFalse(ConvaiEditorSections.GetExpanded(_host, "Second", false, sessionScoped: true));
        }

        [Test]
        public void GetExpanded_NothingStored_ReturnsEachDefaultInTurn()
        {
            // A default that depends on data (open while there is an issue) must still apply after a
            // pass that used the other default: the cache holds what is stored, not the default.
            Assert.IsFalse(ConvaiEditorSections.GetExpanded(_host, "First", false));
            Assert.IsTrue(ConvaiEditorSections.GetExpanded(_host, "First", true));
            Assert.IsFalse(ConvaiEditorSections.GetExpanded(_host, "First", false));

            Assert.IsFalse(ConvaiEditorSections.GetExpanded(_host, "Second", false, sessionScoped: true));
            Assert.IsTrue(ConvaiEditorSections.GetExpanded(_host, "Second", true, sessionScoped: true));
        }

        [Test]
        public void GetExpanded_StoredValue_WinsOverBothDefaults()
        {
            ConvaiEditorSectionState.Set(_host, "First", false);
            ConvaiEditorSectionState.SetSession(_host, "Second", true);

            Assert.IsFalse(ConvaiEditorSections.GetExpanded(_host, "First", true));
            Assert.IsFalse(ConvaiEditorSections.GetExpanded(_host, "First", false));
            Assert.IsTrue(ConvaiEditorSections.GetExpanded(_host, "Second", false, sessionScoped: true));
            Assert.IsTrue(ConvaiEditorSections.GetExpanded(_host, "Second", true, sessionScoped: true));
        }

        [Test]
        public void SetExpanded_AfterANothingStoredRead_IsSeenByTheNextRead()
        {
            Assert.IsTrue(ConvaiEditorSections.GetExpanded(_host, "First", true));
            Assert.IsTrue(ConvaiEditorSections.GetExpanded(_host, "Second", true, sessionScoped: true));

            ConvaiEditorSections.SetExpanded(_host, "First", false);
            ConvaiEditorSections.SetExpanded(_host, "Second", false, sessionScoped: true);

            Assert.IsFalse(ConvaiEditorSections.GetExpanded(_host, "First", true));
            Assert.IsFalse(ConvaiEditorSections.GetExpanded(_host, "Second", true, sessionScoped: true));
        }

        [Test]
        public void SetExpanded_IsReadBackAndWrittenThrough()
        {
            ConvaiEditorSections.SetExpanded(_host, "First", false);

            Assert.IsFalse(ConvaiEditorSections.GetExpanded(_host, "First", true));
            Assert.IsFalse(ConvaiEditorSectionState.Get(_host, "First", true),
                "A toggle must reach the persistent store at once, not on disable.");
        }

        [Test]
        public void GetExpanded_ReadsTheStoreOnceThenMemory()
        {
            ConvaiEditorSectionState.Set(_host, "First", false);
            Assert.IsFalse(ConvaiEditorSections.GetExpanded(_host, "First", true));

            ConvaiEditorSectionState.Set(_host, "First", true);

            Assert.IsFalse(ConvaiEditorSections.GetExpanded(_host, "First", true),
                "A second read must come from memory: a repaint never reads EditorPrefs.");
        }

        [Test]
        public void SessionScope_IsKeptApartFromPersistentScope()
        {
            ConvaiEditorSections.SetExpanded(_host, "First", false, sessionScoped: true);
            ConvaiEditorSections.SetExpanded(_host, "Second", false);

            Assert.IsFalse(ConvaiEditorSections.GetExpanded(_host, "First", true, sessionScoped: true));
            Assert.IsTrue(ConvaiEditorSections.GetExpanded(_host, "First", true));
            Assert.IsTrue(ConvaiEditorSectionState.Get(_host, "First", true));
            Assert.IsFalse(ConvaiEditorSectionState.GetSession(_host, "First", true));

            Assert.IsFalse(ConvaiEditorSections.GetExpanded(_host, "Second", true));
            Assert.IsTrue(ConvaiEditorSections.GetExpanded(_host, "Second", true, sessionScoped: true));
        }
    }
}
