using System;
using System.Linq;
using Convai.Transport.WebGL;
using NUnit.Framework;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace Convai.Tests.EditMode.Infrastructure
{
    /// <summary>
    ///     The tick that draws a published texture is a step at the head of the player loop's EarlyUpdate, there
    ///     only while something ticks.
    /// </summary>
    [TestFixture]
    public class WebGLFrameTickerTests
    {
        private PlayerLoopSystem _loopBefore;

        [SetUp]
        public void SetUp() => _loopBefore = PlayerLoop.GetCurrentPlayerLoop();

        [TearDown]
        public void TearDown() => PlayerLoop.SetPlayerLoop(_loopBefore);

        private static PlayerLoopSystem[] EarlyUpdateSteps() =>
            PlayerLoop.GetCurrentPlayerLoop().subSystemList.Single(phase => phase.type == typeof(EarlyUpdate)).subSystemList;

        private static PlayerLoopSystem[] TickSteps() =>
            EarlyUpdateSteps().Where(step => step.type == typeof(WebGLFrameTicker)).ToArray();

        [Test]
        public void WhileSomethingTicks_TheStepIsFirstInEarlyUpdate_AndEveryOtherStepIsKept()
        {
            Type[] stepsBefore = EarlyUpdateSteps().Select(step => step.type).ToArray();
            Assert.That(stepsBefore, Is.Not.Empty, "the loop under test has an EarlyUpdate to be first in");
            int calls = 0;

            IDisposable ticking = new WebGLFrameTicker().Start(() => calls++);

            PlayerLoopSystem[] steps = EarlyUpdateSteps();
            Assert.That(steps[0].type, Is.EqualTo(typeof(WebGLFrameTicker)), "before every other step of the frame");
            Assert.That(steps.Skip(1).Select(step => step.type), Is.EqualTo(stepsBefore));

            steps[0].updateDelegate();
            steps[0].updateDelegate();
            Assert.That(calls, Is.EqualTo(2), "once per frame");

            ticking.Dispose();

            Assert.That(EarlyUpdateSteps().Select(step => step.type), Is.EqualTo(stepsBefore), "the loop is as it was found");
        }

        [Test]
        public void TwoTickers_ShareOneStep_ThatStaysUntilTheLastOneStops()
        {
            int first = 0, second = 0;
            IDisposable tickingFirst = new WebGLFrameTicker().Start(() => first++);
            IDisposable tickingSecond = new WebGLFrameTicker().Start(() => second++);

            Assert.That(TickSteps(), Has.Length.EqualTo(1));
            PlayerLoopSystem.UpdateFunction tick = TickSteps()[0].updateDelegate;
            tick();
            Assert.That((first, second), Is.EqualTo((1, 1)));

            tickingFirst.Dispose();
            tickingFirst.Dispose();
            Assert.That(TickSteps(), Has.Length.EqualTo(1), "the other one still ticks");
            tick();
            Assert.That((first, second), Is.EqualTo((1, 2)), "a stopped one is not called again");

            tickingSecond.Dispose();
            Assert.That(TickSteps(), Is.Empty);
            tick();
            Assert.That((first, second), Is.EqualTo((1, 2)), "a frame that was already under way calls nothing");
        }

        [Test]
        public void ACallbackMayStopItsOwnTicking()
        {
            IDisposable ticking = null;
            int calls = 0;
            ticking = new WebGLFrameTicker().Start(() =>
            {
                calls++;
                ticking.Dispose();
            });
            PlayerLoopSystem.UpdateFunction tick = TickSteps()[0].updateDelegate;

            Assert.DoesNotThrow(() => tick());
            tick();

            Assert.That(calls, Is.EqualTo(1));
            Assert.That(TickSteps(), Is.Empty);
        }

        [Test]
        public void Start_WithoutACallback_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => new WebGLFrameTicker().Start(null));
            Assert.That(TickSteps(), Is.Empty);
        }
    }
}
