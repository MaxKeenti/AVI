using System.Collections;
using System.Collections.Generic;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyLanguage.Components;
using Convai.Modules.ConversationFlow.Components;
using Convai.Modules.Emotion.Components;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Providers;
using Convai.Runtime.Embodiment;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Convai.Tests.PlayMode.Embodiment
{
    public sealed class EmbodimentTickSchedulerTests
    {
        private GameObject _host;
        private EmbodimentTickScheduler _scheduler;

        [SetUp]
        public void SetUp()
        {
            _host = new GameObject(nameof(EmbodimentTickSchedulerTests));
            _scheduler = _host.AddComponent<EmbodimentTickScheduler>();
        }

        [TearDown]
        public void TearDown()
        {
            if (_host != null) Object.DestroyImmediate(_host);
        }

        [UnityTest]
        public IEnumerator Update_TicksCognitionBeforeExpression()
        {
            var order = new List<string>();
            var cognition = new Recorder(EmbodimentTickPhase.Cognition, "cog", order);
            var expression = new Recorder(EmbodimentTickPhase.Expression, "exp", order);

            _scheduler.Register(expression);
            _scheduler.Register(cognition);

            yield return null;

            Assert.That(order, Is.EqualTo(new List<string> { "cog", "exp" }),
                "Scheduler must tick Cognition → Expression per frame.");
        }

        [UnityTest]
        public IEnumerator Unregister_StopsTickingAfterNextFrame()
        {
            var order = new List<string>();
            var recorder = new Recorder(EmbodimentTickPhase.Expression, "t", order);

            _scheduler.Register(recorder);
            yield return null;
            Assert.That(order.Count, Is.EqualTo(1));

            _scheduler.Unregister(recorder);
            yield return null;

            Assert.That(order.Count, Is.EqualTo(1), "Unregistered tickable must not be ticked.");
        }

        [UnityTest]
        public IEnumerator RegistrationDuringTick_IsDeferredToNextFrame()
        {
            var order = new List<string>();
            var late = new Recorder(EmbodimentTickPhase.Cognition, "late", order);
            var registrar = new SelfRegisteringTickable(_scheduler, late);

            _scheduler.Register(registrar);
            yield return null;

            Assert.That(order, Does.Not.Contain("late"),
                "Mid-tick registrations must be deferred to the next frame.");

            yield return null;
            Assert.That(order, Contains.Item("late"));
        }

        [Test]
        public void BuiltInTickables_TickInTheDeclaredOrder()
        {
            // Inactive, so no component wakes or registers itself; only the declared orders are measured.
            var character = new GameObject(nameof(BuiltInTickables_TickInTheDeclaredOrder));
            character.SetActive(false);
            try
            {
                var expectedCognition = new List<IEmbodimentTickable>
                {
                    character.AddComponent<ConvaiNavMeshLocomotion>(),
                    character.AddComponent<ConvaiTravelIntent>(),
                    character.AddComponent<PlayerAttentionSensor>(),
                    character.AddComponent<GazeJointAttention>(),
                    character.AddComponent<GazeReferentialGlances>(),
                    new AudioLevelSpeechEnergyProvider(null),
                    character.AddComponent<ConvaiConversationFlowController>(),
                    character.AddComponent<ConvaiEmotionController>(),
                    character.AddComponent<ConvaiBodyLanguageController>(),
                    character.AddComponent<ConvaiGazeController>(),
                    character.AddComponent<GazeDynamicContextBridge>()
                };
                IEmbodimentTickable bodyAnimation = character.AddComponent<ConvaiBodyAnimationController>();

                _scheduler.Register(bodyAnimation);
                for (int i = expectedCognition.Count - 1; i >= 0; i--) _scheduler.Register(expectedCognition[i]);

                var cognition = new List<IEmbodimentTickable>();
                _scheduler.GetPhaseOrder(EmbodimentTickPhase.Cognition, cognition);
                Assert.That(cognition, Is.EqualTo(expectedCognition),
                    "Producers must tick before their consumers whatever order the modules registered in.");

                var expression = new List<IEmbodimentTickable>();
                _scheduler.GetPhaseOrder(EmbodimentTickPhase.Expression, expression);
                Assert.That(expression, Is.EqualTo(new List<IEmbodimentTickable> { bodyAnimation }));
            }
            finally
            {
                Object.DestroyImmediate(character);
            }
        }

        private sealed class Recorder : IEmbodimentTickable
        {
            private readonly string _id;
            private readonly List<string> _sink;
            public Recorder(EmbodimentTickPhase phase, string id, List<string> sink)
            {
                Phase = phase;
                _id = id;
                _sink = sink;
            }

            public EmbodimentTickPhase Phase { get; }
            public void EmbodimentTick(float deltaTime) => _sink.Add(_id);
        }

        private sealed class SelfRegisteringTickable : IEmbodimentTickable
        {
            private readonly EmbodimentTickScheduler _scheduler;
            private readonly IEmbodimentTickable _target;
            private bool _registered;

            public SelfRegisteringTickable(EmbodimentTickScheduler scheduler, IEmbodimentTickable target)
            {
                _scheduler = scheduler;
                _target = target;
            }

            public EmbodimentTickPhase Phase => EmbodimentTickPhase.Cognition;

            public void EmbodimentTick(float deltaTime)
            {
                if (_registered) return;
                _scheduler.Register(_target);
                _registered = true;
            }
        }
    }
}
