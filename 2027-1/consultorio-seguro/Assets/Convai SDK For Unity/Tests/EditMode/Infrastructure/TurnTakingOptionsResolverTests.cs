using Convai.Runtime.Room;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Infrastructure
{
    [TestFixture]
    public class TurnTakingOptionsResolverTests
    {
        [Test]
        public void Resolve_HandsFreeDefaults_ProducesConcreteSmartTurnAndEnabledStt()
        {
            ResolvedTurnTakingOptions resolved = TurnTakingOptionsResolver.Resolve(
                TurnTakingOptions.CreateHandsFreeDefault(),
                null);

            Assert.That(resolved.Mode, Is.EqualTo(ConversationInputMode.HandsFree));
            Assert.That(resolved.HasTurnDetectionConfig, Is.True);
            Assert.That(resolved.SmartTurnSettings, Is.Not.Null);
            Assert.That(resolved.InitialServerSttEnabled, Is.True);
            Assert.That(resolved.EnableAcousticEchoCancellation, Is.False);
            Assert.That(resolved.EnableNoiseSuppression, Is.True);
            Assert.That(resolved.EnableAutomaticGainControl, Is.False);
        }

        [Test]
        public void Resolve_PushToTalkDefaults_DisablesTurnDetectionAndInitialStt()
        {
            ResolvedTurnTakingOptions resolved = TurnTakingOptionsResolver.Resolve(
                TurnTakingOptions.CreatePushToTalkDefault(),
                null);

            Assert.That(resolved.Mode, Is.EqualTo(ConversationInputMode.PushToTalk));
            Assert.That(resolved.HasTurnDetectionConfig, Is.False);
            Assert.That(resolved.InitialServerSttEnabled, Is.False);
            Assert.That(resolved.PushToTalkStartupMode, Is.EqualTo(PushToTalkMicStartupMode.PrewarmMuted));
            Assert.That(resolved.ReleaseTailMs, Is.EqualTo(PushToTalkPolicy.DefaultReleaseTailMs));
        }

        [Test]
        public void Resolve_PushToTalkReleaseTail_ClampsToSupportedRange()
        {
            TurnTakingOptions configured = TurnTakingOptions.CreatePushToTalkDefault();
            configured.PushToTalkPolicy.ReleaseTailMs = PushToTalkPolicy.MaximumReleaseTailMs + 1;

            ResolvedTurnTakingOptions resolved = TurnTakingOptionsResolver.Resolve(configured, null);

            Assert.That(resolved.ReleaseTailMs, Is.EqualTo(PushToTalkPolicy.MaximumReleaseTailMs));
        }

        [Test]
        public void Resolve_PerCallConnectOptions_OverrideConfiguredDefaults()
        {
            var configured = TurnTakingOptions.CreateHandsFreeDefault();
            var connectOptions = new RoomSessionConnectOptions
            {
                TurnTaking = TurnTakingOptions.CreatePushToTalkDefault()
            };

            ResolvedTurnTakingOptions resolved = TurnTakingOptionsResolver.Resolve(configured, connectOptions);

            Assert.That(resolved.Mode, Is.EqualTo(ConversationInputMode.PushToTalk));
            Assert.That(resolved.InitialServerSttEnabled, Is.False);
        }

        [Test]
        public void ResolveSourceOptions_ClonesPerSessionOverridesWithoutMutatingConfiguredDefaults()
        {
            var configured = TurnTakingOptions.CreateHandsFreeDefault();
            configured.LocalAudioPolicy.EnableAcousticEchoCancellation = false;

            var connectOptions = new RoomSessionConnectOptions
            {
                TurnTaking = TurnTakingOptions.CreatePushToTalkDefault()
            };
            connectOptions.TurnTaking.LocalAudioPolicy.EnableAcousticEchoCancellation = true;

            TurnTakingOptions source = TurnTakingOptionsResolver.ResolveSourceOptions(configured, connectOptions);
            source.Mode = ConversationInputMode.HandsFree;
            source.LocalAudioPolicy.EnableAcousticEchoCancellation = false;

            Assert.That(configured.Mode, Is.EqualTo(ConversationInputMode.HandsFree));
            Assert.That(configured.LocalAudioPolicy.EnableAcousticEchoCancellation, Is.False);
            Assert.That(connectOptions.TurnTaking.Mode, Is.EqualTo(ConversationInputMode.PushToTalk));
            Assert.That(connectOptions.TurnTaking.LocalAudioPolicy.EnableAcousticEchoCancellation, Is.True);
        }

        [Test]
        public void ResolveFromSource_ReusesSessionSourceForRuntimeReresolution()
        {
            var source = TurnTakingOptions.CreatePushToTalkDefault();
            source.LocalAudioPolicy.EnableAcousticEchoCancellation = true;
            source.PushToTalkPolicy.TurnCompletionTimeoutMs = 4200;

            ResolvedTurnTakingOptions resolved = TurnTakingOptionsResolver.ResolveFromSource(source);

            Assert.That(resolved.Mode, Is.EqualTo(ConversationInputMode.PushToTalk));
            Assert.That(resolved.EnableAcousticEchoCancellation, Is.True);
            Assert.That(resolved.TurnCompletionTimeoutMs, Is.EqualTo(4200));
        }

        [Test]
        public void Resolve_PushToTalkTimeoutZero_PreservesDisabledTimeout()
        {
            TurnTakingOptions configured = TurnTakingOptions.CreatePushToTalkDefault();
            configured.PushToTalkPolicy.TurnCompletionTimeoutMs = 0;

            ResolvedTurnTakingOptions resolved = TurnTakingOptionsResolver.Resolve(configured, null);

            Assert.That(resolved.TurnCompletionTimeoutMs, Is.Zero);
        }

        [Test]
        public void Resolve_AcousticEchoCancellationFlag_RoundTripsThroughCloneAndResolver()
        {
            TurnTakingOptions configured = TurnTakingOptions.CreateHandsFreeDefault();
            configured.LocalAudioPolicy.EnableAcousticEchoCancellation = true;

            TurnTakingOptions cloned = configured.Clone();
            ResolvedTurnTakingOptions resolved = TurnTakingOptionsResolver.Resolve(configured, null);

            Assert.That(cloned.LocalAudioPolicy.EnableAcousticEchoCancellation, Is.True);
            Assert.That(resolved.EnableAcousticEchoCancellation, Is.True);
        }

        [Test]
        public void LocalAudioPolicy_Json_UsesNativeDefaultsAndRoundTripsChoices()
        {
            const string aecOnlyPolicy = "{\"<EnableAcousticEchoCancellation>k__BackingField\":true}";
            LocalAudioPolicy restored = JsonUtility.FromJson<LocalAudioPolicy>(aecOnlyPolicy);
            Assert.That(restored.EnableAcousticEchoCancellation, Is.True);
            Assert.That(restored.EnableNoiseSuppression, Is.True);
            Assert.That(restored.EnableAutomaticGainControl, Is.False);

            restored.EnableNoiseSuppression = false;
            restored.EnableAutomaticGainControl = true;
            LocalAudioPolicy roundTrip = JsonUtility.FromJson<LocalAudioPolicy>(JsonUtility.ToJson(restored));
            Assert.That(roundTrip.EnableAcousticEchoCancellation, Is.True);
            Assert.That(roundTrip.EnableNoiseSuppression, Is.False);
            Assert.That(roundTrip.EnableAutomaticGainControl, Is.True);
        }

        [Test]
        public void Resolve_NativeProcessingOverrides_AreClonedAndFrozenUntilNextResolution()
        {
            var configured = TurnTakingOptions.CreateHandsFreeDefault();
            var connect = new RoomSessionConnectOptions();
            connect.TurnTaking.LocalAudioPolicy.EnableNoiseSuppression = false;
            connect.TurnTaking.LocalAudioPolicy.EnableAutomaticGainControl = true;
            ResolvedTurnTakingOptions active = TurnTakingOptionsResolver.Resolve(configured, connect);
            RoomSessionConnectOptions clone = connect.Clone();
            connect.TurnTaking.LocalAudioPolicy.EnableNoiseSuppression = true;
            connect.TurnTaking.LocalAudioPolicy.EnableAutomaticGainControl = false;

            Assert.That(active.EnableNoiseSuppression, Is.False);
            Assert.That(active.EnableAutomaticGainControl, Is.True);
            Assert.That(clone.TurnTaking.LocalAudioPolicy.EnableNoiseSuppression, Is.False);
            Assert.That(clone.TurnTaking.LocalAudioPolicy.EnableAutomaticGainControl, Is.True);
            Assert.That(configured.LocalAudioPolicy.EnableNoiseSuppression, Is.True);
            Assert.That(configured.LocalAudioPolicy.EnableAutomaticGainControl, Is.False);

            ResolvedTurnTakingOptions next = TurnTakingOptionsResolver.Resolve(configured, connect);
            Assert.That(next.EnableNoiseSuppression, Is.True);
            Assert.That(next.EnableAutomaticGainControl, Is.False);
        }

        [Test]
        public void Resolve_BargeInOptions_RoundTripAndClampFadeDuration()
        {
            TurnTakingOptions configured = TurnTakingOptions.CreateHandsFreeDefault();
            configured.BargeIn.SmoothInterruption = false;
            configured.BargeIn.FadeOutSeconds = 10f;
            configured.BargeIn.ClientDetection = ClientBargeInMode.Silero;

            TurnTakingOptions cloned = configured.Clone();
            ResolvedTurnTakingOptions resolved = TurnTakingOptionsResolver.Resolve(configured, null);

            Assert.That(cloned.BargeIn, Is.Not.SameAs(configured.BargeIn));
            Assert.That(cloned.BargeIn.SmoothInterruption, Is.False);
            Assert.That(resolved.SmoothInterruption, Is.False);
            Assert.That(
                resolved.BargeInFadeOutSeconds,
                Is.EqualTo(BargeInOptions.MaximumFadeOutSeconds));
            Assert.That(resolved.ClientBargeInMode, Is.EqualTo(ClientBargeInMode.Silero));
        }

        [Test]
        public void Resolve_PushToTalkCustomTurnDetection_IsIgnoredAndDoesNotCreateTurnDetectionConfig()
        {
            TurnTakingOptions configured = TurnTakingOptions.CreatePushToTalkDefault();
            configured.TurnDetection = TurnDetectionMode.Custom;
            configured.CustomTurnDetection.StopSecs = 1.25f;
            configured.CustomTurnDetection.PreSpeechMs = 250;
            configured.CustomTurnDetection.MaxDurationSecs = 12f;

            ResolvedTurnTakingOptions resolved = TurnTakingOptionsResolver.Resolve(configured, null);

            Assert.That(resolved.Mode, Is.EqualTo(ConversationInputMode.PushToTalk));
            Assert.That(resolved.HasTurnDetectionConfig, Is.False);
            Assert.That(resolved.SmartTurnSettings, Is.Null);
        }
    }
}
