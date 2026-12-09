using Convai.Domain.Embodiment.Interfaces;
using Convai.Modules.BodyLanguage.Components;
using NUnit.Framework;

namespace Convai.Tests.EditMode.BodyLanguage
{
    /// <summary>
    ///     T1: scripted-API handle lifecycle. Exercises the idempotence guarantees of
    ///     <see cref="HeadGestureHandle" />, which need no director at all.
    /// </summary>
    public sealed class ScriptedApiHandleLifecycleTests
    {
        [Test]
        public void DoubleRelease_NeverThrows_AndCompletionResolvesExactlyOnce()
        {
            var handle = new HeadGestureHandle(null, 1, HeadGestureKind.Nod);

            Assert.DoesNotThrow(() => handle.Release());
            Assert.DoesNotThrow(() => handle.Release());
            Assert.DoesNotThrow(() => handle.Release());

            // Release() with a null owner is a documented no-op (never throws), so completion
            // must be driven explicitly here to assert the "exactly once" contract on
            // MarkCompleted itself — TrySetResult must tolerate repeat calls without faulting.
            Assert.DoesNotThrow(() => handle.MarkCompleted());
            Assert.DoesNotThrow(() => handle.MarkCompleted());
            Assert.IsTrue(handle.Completion.IsCompleted);
            Assert.IsFalse(handle.Completion.IsFaulted);
        }
    }
}
