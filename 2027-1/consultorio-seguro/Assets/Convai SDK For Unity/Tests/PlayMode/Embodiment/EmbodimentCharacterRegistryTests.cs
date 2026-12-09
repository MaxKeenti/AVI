using Convai.Runtime.Embodiment;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.PlayMode.Embodiment
{
    public sealed class EmbodimentCharacterRegistryTests
    {
        private GameObject _host;

        [SetUp]
        public void SetUp() => EmbodimentCharacterRegistry.Clear();

        [TearDown]
        public void TearDown()
        {
            if (_host != null) Object.DestroyImmediate(_host);
            EmbodimentCharacterRegistry.Clear();
        }

        private EmbodimentContext NewContext(string name)
        {
            _host = new GameObject(name);
            return _host.AddComponent<EmbodimentContext>();
        }

        [Test]
        public void Context_RegistersOnEnable_AndUnregistersOnDisable()
        {
            EmbodimentContext context = NewContext("Character");
            CollectionAssert.AreEqual(new[] { context }, EmbodimentCharacterRegistry.All);

            context.enabled = false;
            Assert.That(EmbodimentCharacterRegistry.All, Is.Empty);

            context.enabled = true;
            CollectionAssert.AreEqual(new[] { context }, EmbodimentCharacterRegistry.All);
        }

        [Test]
        public void DestroyedContext_LeavesTheRegistry()
        {
            NewContext("Destroyed");

            Object.DestroyImmediate(_host);

            Assert.That(EmbodimentCharacterRegistry.All, Is.Empty);
        }

        [Test]
        public void DoubleRegister_AddsOnce()
        {
            EmbodimentContext context = NewContext("Character");

            EmbodimentCharacterRegistry.Register(context);

            Assert.That(EmbodimentCharacterRegistry.All.Count, Is.EqualTo(1));
        }

        [Test]
        public void Clear_EmptiesRegistry()
        {
            NewContext("Character");

            EmbodimentCharacterRegistry.Clear();

            Assert.That(EmbodimentCharacterRegistry.All, Is.Empty);
        }
    }
}
