using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.EventSystem;
using Convai.Runtime.Core;
using Convai.Runtime.Core.Modules;
using Convai.Runtime.Core.Registry;
using Convai.Tests.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    public sealed class ConvaiRuntimeModuleContextTests
    {
        [Test]
        public async Task AddAndStartModuleAsync_AfterRuntimeStartup_StartsLateModuleWithContext()
        {
            ConvaiRuntime runtime = CreateRuntime();
            await runtime.StartAsync();
            var module = new LateModule("late-module");

            await runtime.AddAndStartModuleAsync(module);

            Assert.That(module.WasRegistered, Is.True);
            Assert.That(module.WasStarted, Is.True);
            Assert.That(module.ObservedEvents, Is.SameAs(runtime.Events));
            Assert.That(runtime.Modules, Does.Contain(module));

            await runtime.DisposeAsync();
        }

        [Test]
        public async Task AddAndStartModuleAsync_AllowsMultipleComponentInstancesWithSameModuleId()
        {
            ConvaiRuntime runtime = CreateRuntime();
            await runtime.StartAsync();
            var first = new LateModule("shared-component-module");
            var second = new LateModule("shared-component-module");

            await runtime.AddAndStartModuleAsync(first);
            await runtime.AddAndStartModuleAsync(second);

            Assert.That(first.WasStarted, Is.True);
            Assert.That(second.WasStarted, Is.True);
            Assert.That(runtime.Modules, Does.Contain(first));
            Assert.That(runtime.Modules, Does.Contain(second));

            await runtime.DisposeAsync();
        }

        private static ConvaiRuntime CreateRuntime() =>
            new ConvaiRuntime(new EventHub(new ImmediateUnityScheduler()), new AgentRegistry());

        private sealed class LateModule : IConvaiModule
        {
            public LateModule(string moduleId) => ModuleId = moduleId;

            public bool WasRegistered { get; private set; }
            public bool WasStarted { get; private set; }
            public IEventHub ObservedEvents { get; private set; }
            public string ModuleId { get; }
            public string DisplayName => ModuleId;
            public IReadOnlyList<string> RequiredModules => Array.Empty<string>();
            public bool IsActive => true;

            public ValueTask RegisterAsync(IModuleContext context, CancellationToken ct = default)
            {
                WasRegistered = true;
                return default;
            }

            public ValueTask StartAsync(IModuleContext context, CancellationToken ct = default)
            {
                WasStarted = true;
                ObservedEvents = context.Events;
                return default;
            }

            public ValueTask PauseAsync(RuntimePauseReason reason, CancellationToken ct = default) => default;
            public ValueTask ResumeAsync(CancellationToken ct = default) => default;
            public ValueTask StopAsync(CancellationToken ct = default) => default;
        }
    }
}
