using System;
using System.Collections.Generic;
using System.Reflection;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     A connection that will open an echo-cancelled microphone on its own starts the platform voice-processing
    ///     switch while it connects, and gives it back as soon as nothing is waiting for it.
    /// </summary>
    public class VoiceProcessingPreparationTests
    {
        private readonly List<Object> _createdObjects = new();

        [TearDown]
        public void TearDown()
        {
            foreach (Object created in _createdObjects)
                if (created != null)
                    Object.DestroyImmediate(created);
            _createdObjects.Clear();
        }

        [Test]
        public void Begin_HandsFreeWithEchoCancellation_TakesALease()
        {
            var factory = new PreparingMicrophoneFactory();
            var preparation = new VoiceProcessingPreparation(() => factory);

            preparation.Begin(Options(ConversationInputMode.HandsFree, echoCancellation: true));

            Assert.That(factory.Leases, Has.Count.EqualTo(1));
            Assert.That(preparation.IsHeld, Is.True);
        }

        [Test]
        public void Begin_PushToTalkPrewarmedWithEchoCancellation_TakesALease()
        {
            var factory = new PreparingMicrophoneFactory();
            var preparation = new VoiceProcessingPreparation(() => factory);

            preparation.Begin(Options(ConversationInputMode.PushToTalk, echoCancellation: true,
                PushToTalkMicStartupMode.PrewarmMuted));

            Assert.That(factory.Leases, Has.Count.EqualTo(1));
        }

        [Test]
        public void Begin_WithoutEchoCancellation_TakesNoLease()
        {
            var factory = new PreparingMicrophoneFactory();
            var preparation = new VoiceProcessingPreparation(() => factory);

            preparation.Begin(Options(ConversationInputMode.HandsFree, echoCancellation: false));

            Assert.That(factory.Leases, Is.Empty);
            Assert.That(preparation.IsHeld, Is.False);
        }

        [Test]
        public void Begin_PushToTalkThatOpensOnFirstPress_TakesNoLease()
        {
            // Holding communication mode through an idle push-to-talk session would keep the device's call
            // audio routing for a microphone that may not open for minutes.
            var factory = new PreparingMicrophoneFactory();
            var preparation = new VoiceProcessingPreparation(() => factory);

            preparation.Begin(Options(ConversationInputMode.PushToTalk, echoCancellation: true,
                PushToTalkMicStartupMode.OpenOnFirstPress));

            Assert.That(factory.Leases, Is.Empty);
        }

        [Test]
        public void Begin_WithAFactoryThatCannotPrepare_TakesNoLease()
        {
            var preparation = new VoiceProcessingPreparation(() => new TestMicrophoneSourceFactory<IMicrophoneSource>(_ => null));

            preparation.Begin(Options(ConversationInputMode.HandsFree, echoCancellation: true));

            Assert.That(preparation.IsHeld, Is.False);
        }

        [Test]
        public void Begin_WhenPreparationThrows_HoldsNothingAndDoesNotThrow()
        {
            var factory = new PreparingMicrophoneFactory { ThrowOnBegin = true };
            var preparation = new VoiceProcessingPreparation(() => factory);

            // The failure is logged as a warning by design.
            using (QuietConsole.HideWarnings())
                Assert.DoesNotThrow(() =>
                    preparation.Begin(Options(ConversationInputMode.HandsFree, echoCancellation: true)));
            Assert.That(preparation.IsHeld, Is.False);
        }

        [Test]
        public void Begin_Again_ReleasesThePreviousLeaseFirst()
        {
            var factory = new PreparingMicrophoneFactory();
            var preparation = new VoiceProcessingPreparation(() => factory);

            preparation.Begin(Options(ConversationInputMode.HandsFree, echoCancellation: true));
            preparation.Begin(Options(ConversationInputMode.HandsFree, echoCancellation: true));

            Assert.That(factory.Leases, Has.Count.EqualTo(2));
            Assert.That(factory.Leases[0].DisposeCount, Is.EqualTo(1));
            Assert.That(factory.Leases[1].DisposeCount, Is.Zero);
        }

        [Test]
        public void Release_GivesTheLeaseBackOnce()
        {
            var factory = new PreparingMicrophoneFactory();
            var preparation = new VoiceProcessingPreparation(() => factory);
            preparation.Begin(Options(ConversationInputMode.HandsFree, echoCancellation: true));

            preparation.Release();
            preparation.Release();

            Assert.That(factory.Leases[0].DisposeCount, Is.EqualTo(1));
            Assert.That(preparation.IsHeld, Is.False);
        }

        [Test]
        public void Release_WithAnEarlierGeneration_KeepsTheLaterConnectionsLease()
        {
            // A microphone start from the previous connection that finishes late must not end the switch the
            // next connection has just begun.
            var factory = new PreparingMicrophoneFactory();
            var preparation = new VoiceProcessingPreparation(() => factory);
            preparation.Begin(Options(ConversationInputMode.HandsFree, echoCancellation: true));
            int earlier = preparation.Generation;
            preparation.Begin(Options(ConversationInputMode.HandsFree, echoCancellation: true));

            preparation.Release(earlier);
            Assert.That(factory.Leases[1].DisposeCount, Is.Zero);

            preparation.Release(preparation.Generation);
            Assert.That(factory.Leases[1].DisposeCount, Is.EqualTo(1));
        }

        [Test]
        public void Release_WhenTheLeaseThrows_DoesNotThrow()
        {
            var factory = new PreparingMicrophoneFactory { ThrowOnDispose = true };
            var preparation = new VoiceProcessingPreparation(() => factory);
            preparation.Begin(Options(ConversationInputMode.HandsFree, echoCancellation: true));

            // The failure is logged as a warning by design.
            using (QuietConsole.HideWarnings())
                Assert.DoesNotThrow(preparation.Release);
            Assert.That(preparation.IsHeld, Is.False);
        }

        [Test]
        public void RoomManager_PreparingAConnection_StartsTheSwitchBeforeAnyMicrophoneExists()
        {
            (ConvaiRoomManager roomManager, PreparingMicrophoneFactory factory) = CreateRoomManager();

            roomManager.PrepareSessionTurnTakingState(new TurnTakingOptions(),
                Options(ConversationInputMode.HandsFree, echoCancellation: true));

            Assert.That(factory.Leases, Has.Count.EqualTo(1));
            Assert.That(factory.Leases[0].DisposeCount, Is.Zero);
            Assert.That(factory.RequestedDevices, Is.Empty);
        }

        [Test]
        public void RoomManager_ConnectionEnding_ReleasesTheSwitch()
        {
            // Failure, cancellation, disconnect and error all clear the session's turn-taking state.
            (ConvaiRoomManager roomManager, PreparingMicrophoneFactory factory) = CreateRoomManager();
            roomManager.PrepareSessionTurnTakingState(new TurnTakingOptions(),
                Options(ConversationInputMode.HandsFree, echoCancellation: true));

            roomManager.ConnectionRuntime.ClearActiveSessionTurnTakingState();

            Assert.That(factory.Leases[0].DisposeCount, Is.EqualTo(1));
        }

        [Test]
        public void RoomManager_AutoStartGivingUp_ReleasesTheSwitch()
        {
            (ConvaiRoomManager roomManager, PreparingMicrophoneFactory factory) = CreateRoomManager();
            roomManager.PrepareSessionTurnTakingState(new TurnTakingOptions(),
                Options(ConversationInputMode.HandsFree, echoCancellation: true));

            InvokePrivateMethod(roomManager, "AbandonAutoStartMicrophone");

            Assert.That(factory.Leases[0].DisposeCount, Is.EqualTo(1));
        }

        [Test]
        public void RoomManager_ComposingAgain_ReleasesTheSwitch()
        {
            (ConvaiRoomManager roomManager, PreparingMicrophoneFactory factory) = CreateRoomManager();
            roomManager.PrepareSessionTurnTakingState(new TurnTakingOptions(),
                Options(ConversationInputMode.HandsFree, echoCancellation: true));

            roomManager.DisposeCurrentComposition();

            Assert.That(factory.Leases[0].DisposeCount, Is.EqualTo(1));
        }

        [TestCase(ConversationInputMode.HandsFree)]
        [TestCase(ConversationInputMode.PushToTalk)]
        public void Begin_ForATextOnlySession_TakesNoLease(ConversationInputMode mode)
        {
            // Entering communication mode for a session that never listens would hold the device's call
            // audio routing for nothing.
            var factory = new PreparingMicrophoneFactory();
            var preparation = new VoiceProcessingPreparation(() => factory);
            ResolvedTurnTakingOptions allowed = Options(mode, echoCancellation: true,
                PushToTalkMicStartupMode.PrewarmMuted);

            preparation.Begin(allowed.WithMicrophoneAllowed(false));

            Assert.That(factory.Leases, Is.Empty);
            Assert.That(preparation.IsHeld, Is.False);

            preparation.Begin(allowed);
            Assert.That(factory.Leases, Has.Count.EqualTo(1), "The same session with the microphone allowed takes one.");
        }

        [Test]
        public void RoomManager_PreparingATextOnlyConnection_DoesNotStartTheSwitch()
        {
            (ConvaiRoomManager roomManager, PreparingMicrophoneFactory factory) = CreateRoomManager();
            TurnTakingOptions textOnly = TurnTakingOptions.CreateHandsFreeDefault();
            textOnly.LocalAudioPolicy.EnableAcousticEchoCancellation = true;
            textOnly.LocalAudioPolicy.AllowMicrophone = false;

            roomManager.PrepareSessionTurnTakingState(textOnly, TurnTakingOptionsResolver.ResolveFromSource(textOnly));

            Assert.That(factory.Leases, Is.Empty);
        }

        [Test]
        public void RoomManager_ForbiddingTheMicrophoneWhileConnecting_ReleasesTheSwitch()
        {
            (ConvaiRoomManager roomManager, PreparingMicrophoneFactory factory) = CreateRoomManager();
            roomManager.PrepareSessionTurnTakingState(new TurnTakingOptions(),
                Options(ConversationInputMode.HandsFree, echoCancellation: true));
            Assert.That(factory.Leases, Has.Count.EqualTo(1));

            roomManager.SetMicrophoneAllowed(false);

            Assert.That(factory.Leases[0].DisposeCount, Is.EqualTo(1),
                "No microphone is coming for the switch to be held for.");
        }

        [Test]
        public void RoomManager_AChoiceMadeBeforeConnecting_KeepsTheNextConnectionFromStartingTheSwitch()
        {
            (ConvaiRoomManager roomManager, PreparingMicrophoneFactory factory) = CreateRoomManager();
            roomManager.SetMicrophoneAllowed(false);

            roomManager.PrepareSessionTurnTakingState(new TurnTakingOptions(),
                Options(ConversationInputMode.HandsFree, echoCancellation: true));

            Assert.That(factory.Leases, Is.Empty);
        }

        private (ConvaiRoomManager, PreparingMicrophoneFactory) CreateRoomManager()
        {
            var go = new GameObject("RoomManager");
            _createdObjects.Add(go);
            var roomManager = go.AddComponent<ConvaiRoomManager>();
            var factory = new PreparingMicrophoneFactory();
            FieldInfo field = typeof(ConvaiRoomManager).GetField("_microphoneSourceFactory",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "Missing private field _microphoneSourceFactory.");
            field.SetValue(roomManager, factory);
            return (roomManager, factory);
        }

        private static void InvokePrivateMethod(ConvaiRoomManager target, string methodName)
        {
            MethodInfo method = typeof(ConvaiRoomManager).GetMethod(methodName,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, $"Missing private method {methodName}.");
            method.Invoke(target, null);
        }

        private static ResolvedTurnTakingOptions Options(
            ConversationInputMode mode,
            bool echoCancellation,
            PushToTalkMicStartupMode pushToTalkStartupMode = PushToTalkMicStartupMode.OpenOnFirstPress) =>
            new(
                mode,
                null,
                true,
                echoCancellation,
                pushToTalkStartupMode,
                false,
                false,
                0,
                0,
                false,
                false,
                0f,
                default);

        private sealed class Lease : IDisposable
        {
            private readonly bool _throwOnDispose;

            public Lease(bool throwOnDispose) => _throwOnDispose = throwOnDispose;

            public int DisposeCount { get; private set; }

            public void Dispose()
            {
                DisposeCount++;
                if (_throwOnDispose)
                    throw new InvalidOperationException("Release failed.");
            }
        }

        private sealed class PreparingMicrophoneFactory : TestMicrophoneSourceFactory<IMicrophoneSource>,
            IVoiceProcessingPreparationFactory
        {
            public PreparingMicrophoneFactory() : base(_ => null) => Devices = Array.Empty<string>();

            public readonly List<Lease> Leases = new();
            public bool ThrowOnBegin { get; set; }
            public bool ThrowOnDispose { get; set; }

            public IDisposable BeginVoiceProcessingPreparation()
            {
                if (ThrowOnBegin)
                    throw new InvalidOperationException("The audio service is unavailable.");

                var lease = new Lease(ThrowOnDispose);
                Leases.Add(lease);
                return lease;
            }
        }
    }
}
