using System;
using System.Collections.Generic;
using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Readings;
using Convai.Runtime.Embodiment;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Embodiment
{
    public sealed class EmbodimentSourceRegistrationTests
    {
        // ── Named accessors ────────────────────────────────────────────────────
        // Provide/Withdraw semantics are covered once in CharacterServiceRegistryTests; this pins
        // that each named accessor reads its own contract.

        [Test]
        public void NamedAccessors_ResolveAndClearTheProviderOfTheirContract()
        {
            GameObject root = new("SrcReg_NamedAccessors");
            try
            {
                EmbodimentContext ctx = root.AddComponent<EmbodimentContext>();
                StubFlowSource flow = new();
                StubEmotionSource emotion = new();
                StubHeadGestureChannel headGesture = new();
                StubConversationalGesturePerformer gesturePerformer = new();

                ctx.Provide<IConversationFlowSource>(flow);
                ctx.Provide<IEmotionStateFrameSource>(emotion);
                ctx.Provide<IHeadGestureChannel>(headGesture);
                ctx.Provide<IConversationalGesturePerformer>(gesturePerformer);

                Assert.AreSame(flow, ctx.ConversationFlowSource);
                Assert.AreSame(emotion, ctx.EmotionStateFrameSource);
                Assert.AreSame(headGesture, ctx.HeadGestureChannel);
                Assert.AreSame(gesturePerformer, ctx.ConversationalGesturePerformer);

                ctx.Withdraw<IConversationFlowSource>(flow);
                ctx.Withdraw<IEmotionStateFrameSource>(emotion);
                ctx.Withdraw<IHeadGestureChannel>(headGesture);
                ctx.Withdraw<IConversationalGesturePerformer>(gesturePerformer);

                Assert.IsNull(ctx.ConversationFlowSource);
                Assert.IsNull(ctx.EmotionStateFrameSource);
                Assert.IsNull(ctx.HeadGestureChannel);
                Assert.IsNull(ctx.ConversationalGesturePerformer);
            }
            finally { Object.DestroyImmediate(root); }
        }

        // ── ProfileReceiver ────────────────────────────────────────────────────

        [Test]
        public void RegisterProfileReceiver_FiresRegisteredEvent()
        {
            GameObject root = new("SrcReg_ReceiverRegister");
            try
            {
                EmbodimentContext ctx = root.AddComponent<EmbodimentContext>();
                EmbodimentProfileReceiverRegistration? received = null;
                ctx.ProfileReceiverRegistered += r => received = r;

                StubReceiver receiver = root.AddComponent<StubReceiver>();
                ctx.RegisterProfileReceiver(receiver, receiver);

                Assert.IsTrue(received.HasValue);
                Assert.AreSame(receiver, received.Value.Receiver);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void RegisterProfileReceiver_SameReceiverTwice_IsIdempotent()
        {
            GameObject root = new("SrcReg_ReceiverDuplicate");
            try
            {
                EmbodimentContext ctx = root.AddComponent<EmbodimentContext>();
                int callCount = 0;
                ctx.ProfileReceiverRegistered += _ => callCount++;

                StubReceiver receiver = root.AddComponent<StubReceiver>();
                ctx.RegisterProfileReceiver(receiver, receiver);
                ctx.RegisterProfileReceiver(receiver, receiver);

                Assert.AreEqual(1, callCount, "Second registration of same receiver must be ignored");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void UnregisterProfileReceiver_RemovesFromGetProfileReceivers()
        {
            GameObject root = new("SrcReg_ReceiverUnregister");
            try
            {
                EmbodimentContext ctx = root.AddComponent<EmbodimentContext>();
                StubReceiver receiver = root.AddComponent<StubReceiver>();
                ctx.RegisterProfileReceiver(receiver, receiver);

                ctx.UnregisterProfileReceiver(receiver);

                var results = new List<EmbodimentProfileReceiverRegistration>();
                ctx.GetProfileReceivers(results);
                Assert.AreEqual(0, results.Count);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void GetProfileReceivers_AfterRegister_ContainsReceiver()
        {
            GameObject root = new("SrcReg_GetReceivers");
            try
            {
                EmbodimentContext ctx = root.AddComponent<EmbodimentContext>();
                StubReceiver receiver = root.AddComponent<StubReceiver>();
                ctx.RegisterProfileReceiver(receiver, receiver);

                var results = new List<EmbodimentProfileReceiverRegistration>();
                ctx.GetProfileReceivers(results);

                Assert.AreEqual(1, results.Count);
                Assert.AreSame(receiver, results[0].Receiver);
            }
            finally { Object.DestroyImmediate(root); }
        }

        // ── Stubs ──────────────────────────────────────────────────────────────

        private sealed class StubHeadGestureChannel : IHeadGestureChannel
        {
            public void RegisterConsumer(object consumer) { }
            public void UnregisterConsumer(object consumer) { }
            public bool TryGetOffset(out HeadGestureOffset offset)
            {
                offset = HeadGestureOffset.None;
                return false;
            }
        }

        private sealed class StubConversationalGesturePerformer : IConversationalGesturePerformer
        {
            public GestureSuppression CurrentSuppression => GestureSuppression.None;
            public bool TryPerform(in GestureCue cue) => false;
            public event Action<GestureCue, GesturePerformanceResult> Completed
            {
                add { }
                remove { }
            }
        }

        private sealed class StubFlowSource : IConversationFlowSource
        {
            public DialogueStateReading Current => DialogueStateReading.Idle;
            public event Action<DialogueStateReading> Changed
            {
                add { }
                remove { }
            }
        }

        private sealed class StubEmotionSource : IEmotionStateFrameSource
        {
            public EmotionStateFrame CurrentFrame => EmotionStateFrame.Neutral;
        }

        private sealed class StubReceiver : MonoBehaviour, IEmbodimentProfileReceiver
        {
            public string ModuleId => "test.src-reg-stub";
            public ScriptableObject Profile => null;
            public bool CanApplyProfile(ScriptableObject candidate) => true;
            public bool ApplyProfile(ScriptableObject candidate) => true;
        }
    }
}
