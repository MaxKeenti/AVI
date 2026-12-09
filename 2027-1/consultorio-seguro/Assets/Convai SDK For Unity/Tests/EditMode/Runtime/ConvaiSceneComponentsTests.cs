using System.Collections.Generic;
using Convai.Runtime.Core.DependencyInjection;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    public sealed class ConvaiSceneComponentsTests
    {
        [SetUp]
        public void SetUp() => ConvaiSceneComponents.Reset();

        [TearDown]
        public void TearDown() => ConvaiSceneComponents.Reset();

        [Test]
        public void AComponentEnabledBeforeTheManager_IsInjectedWhenTheManagerAttaches()
        {
            var component = new RecordingComponent();
            ConvaiSceneComponents.Register(component);
            Assert.That(component.Received, Is.Empty, "Nothing to inject before a manager attaches.");

            var services = new ConvaiSceneServices();
            ConvaiSceneComponents.Attach(services);

            Assert.That(component.Received, Is.EqualTo(new[] { services }));
        }

        [Test]
        public void AComponentSpawnedAfterTheManager_IsInjectedWhenItRegisters()
        {
            var services = new ConvaiSceneServices();
            ConvaiSceneComponents.Attach(services);

            var component = new RecordingComponent();
            ConvaiSceneComponents.Register(component);
            ConvaiSceneComponents.Register(component);

            Assert.That(component.Received, Is.EqualTo(new[] { services }), "A repeated register injects once.");
        }

        [Test]
        public void AnUnregisteredComponent_IsNotInjectedByTheNextManager()
        {
            var component = new RecordingComponent();
            ConvaiSceneComponents.Register(component);
            ConvaiSceneComponents.Unregister(component);

            ConvaiSceneComponents.Attach(new ConvaiSceneServices());

            Assert.That(component.Received, Is.Empty);
        }

        [Test]
        public void ASceneSpecificManagerReplacement_UnbindsFromTheOldManagerAndBindsToTheNewOne()
        {
            var component = new RecordingComponent();
            ConvaiSceneComponents.Register(component);
            var first = new ConvaiSceneServices();
            var second = new ConvaiSceneServices();

            // The new manager's Awake destroys the old one before it attaches.
            ConvaiSceneComponents.Attach(first);
            ConvaiSceneComponents.Detach(first);
            ConvaiSceneComponents.Attach(second);

            Assert.That(component.Received, Is.EqualTo(new[] { first, ConvaiSceneServices.Empty, second }));
            Assert.That(ConvaiSceneComponents.Services, Is.SameAs(second));
        }

        [Test]
        public void DetachingAManagerThatIsNotAttached_LeavesTheAttachedOneInPlace()
        {
            var component = new RecordingComponent();
            ConvaiSceneComponents.Register(component);
            var attached = new ConvaiSceneServices();
            ConvaiSceneComponents.Attach(attached);

            ConvaiSceneComponents.Detach(new ConvaiSceneServices());
            ConvaiSceneComponents.Detach(null);

            Assert.That(ConvaiSceneComponents.Services, Is.SameAs(attached));
            Assert.That(component.Received, Is.EqualTo(new[] { attached }));
        }

        [Test]
        public void Reset_ForgetsRegistrationsAndTheAttachedManager_SoDisabledDomainReloadStartsClean()
        {
            var stale = new RecordingComponent();
            ConvaiSceneComponents.Register(stale);
            ConvaiSceneComponents.Attach(new ConvaiSceneServices());

            ConvaiSceneComponents.Reset();

            Assert.That(ConvaiSceneComponents.Services, Is.Null);
            ConvaiSceneComponents.Attach(new ConvaiSceneServices());
            Assert.That(stale.Received, Has.Count.EqualTo(1), "A component from the previous Play session stays out.");
        }

        private sealed class RecordingComponent : IInjectable<IConvaiSceneServices>
        {
            public List<IConvaiSceneServices> Received { get; } = new();

            public void InjectDependencies(IConvaiSceneServices dependencies) => Received.Add(dependencies);
        }
    }
}
