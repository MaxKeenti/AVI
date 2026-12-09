using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime;
using Convai.Runtime.Networking.Connection;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Session;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     The room's microphone level follows the published microphone: it is measured from that
    ///     microphone's own samples, and it stops, and says it stopped, when the microphone goes.
    /// </summary>
    internal sealed class MicrophoneLevelRuntimeTests
    {
        private const int SampleRate = 48000;

        [TearDown]
        public void TearDown() => UnityScheduler.Shutdown();

        private static float[] Window(float amplitude)
        {
            var samples = new float[SampleRate / 50];
            for (int i = 0; i < samples.Length; i++) samples[i] = i % 2 == 0 ? amplitude : -amplitude;
            return samples;
        }

        private static (RoomAudioRuntimeAdapter adapter, AudioTrackManager manager) CreateAdapter(
            IMicrophoneSourceFactory factory)
        {
            _ = UnityScheduler.Instance;
            var room = new TestRoomFacade("room") { LocalParticipant = new LocalParticipant() };
            var manager = new AudioTrackManager(() => room, new MockAgentRegistry(), null);
            var adapter = new RoomAudioRuntimeAdapter(() => manager, () => new ConnectedController(),
                () => factory, _ => { }, () => null,
                () => ResolvedTurnTakingOptions.DefaultHandsFree, () => null, () => null, () => null, () => null,
                () => false, permissionService: new MockPermissionService());
            return (adapter, manager);
        }

        [Test]
        public async Task APublishedMicrophone_ReportsTheLevelOfItsOwnSamples()
        {
            var factory = new TestMicrophoneSourceFactory<Microphone>(_ => new PcmMicrophone());
            (RoomAudioRuntimeAdapter adapter, AudioTrackManager manager) = CreateAdapter(factory);
            using (manager)
            {
                Assert.That(adapter.IsMicrophoneLevelAvailable, Is.False, "Nothing is published yet.");
                Assert.That(adapter.MicrophoneLevel, Is.EqualTo(0f));

                await adapter.StartListeningAsync(default);
                Assert.That(adapter.IsMicrophoneLevelAvailable, Is.True);

                factory.Sources[0].Raise(Window(0.25f));
                Assert.That(adapter.MicrophoneLevel, Is.EqualTo(0.25f).Within(1e-4f));

                await adapter.StopListeningAsync(default);
                Assert.That(adapter.IsMicrophoneLevelAvailable, Is.False);
                Assert.That(adapter.MicrophoneLevel, Is.EqualTo(0f),
                    "A closed microphone must not keep showing its last reading.");

                await adapter.StartListeningAsync(default);
                Assert.That(adapter.IsMicrophoneLevelAvailable, Is.True);
                Assert.That(adapter.MicrophoneLevel, Is.EqualTo(0f),
                    "The next microphone has said nothing yet; the last one's reading is not its.");
                await adapter.StopListeningAsync(default);
            }
        }

        [Test]
        public async Task AMicrophoneThatMeasuresItself_ReportsItsOwnReading()
        {
            var factory = new TestMicrophoneSourceFactory<Microphone>(_ => new ProbeMicrophone());
            (RoomAudioRuntimeAdapter adapter, AudioTrackManager manager) = CreateAdapter(factory);
            using (manager)
            {
                await adapter.StartListeningAsync(default);
                var source = (ProbeMicrophone)factory.Sources[0];

                source.Level = 0.3f;
                Assert.That(adapter.IsMicrophoneLevelAvailable, Is.True,
                    "A browser-measured microphone is measurable without the SDK seeing its samples.");
                Assert.That(adapter.MicrophoneLevel, Is.EqualTo(0.3f).Within(1e-6f));

                source.Level = float.NaN;
                Assert.That(adapter.MicrophoneLevel, Is.EqualTo(0f), "A corrupt reading reads as silence.");
                source.Level = 3f;
                Assert.That(adapter.MicrophoneLevel, Is.EqualTo(1f), "Over-range reads as full scale.");

                source.Available = false;
                Assert.That(adapter.IsMicrophoneLevelAvailable, Is.False);
                Assert.That(adapter.MicrophoneLevel, Is.EqualTo(0f));

                source.Available = true;
                await adapter.StopListeningAsync(default);
                Assert.That(adapter.IsMicrophoneLevelAvailable, Is.False, "A closed microphone is not measured.");
                Assert.That(adapter.MicrophoneLevel, Is.EqualTo(0f));
            }
        }

        [Test]
        public async Task AMicrophoneWithoutSamples_ReportsItselfUnavailable()
        {
            var factory = new TestMicrophoneSourceFactory<Microphone>(_ => new Microphone());
            (RoomAudioRuntimeAdapter adapter, AudioTrackManager manager) = CreateAdapter(factory);
            using (manager)
            {
                await adapter.StartListeningAsync(default);

                Assert.That(adapter.IsMicrophoneLevelAvailable, Is.False,
                    "A zero from a microphone the SDK cannot hear must not look like silence.");
                Assert.That(adapter.MicrophoneLevel, Is.EqualTo(0f));
                await adapter.StopListeningAsync(default);
            }
        }

        private class Microphone : IMicrophoneSource
        {
            public string Name => "Test microphone";
            public string DeviceName => Name;
            public int DeviceIndex => 0;
            public bool IsCapturing { get; private set; }
            public bool IsMuted { get; set; }
            public bool EnableAcousticEchoCancellation { get; set; }
            public event Action<IMicrophoneSource, MicrophoneSessionInvalidationReason> SessionInvalidated { add { } remove { } }
            public void StartCapture() => IsCapturing = true;
            public void StopCapture() => IsCapturing = false;
            public void Dispose() { }
            public virtual void Raise(float[] samples) => throw new NotSupportedException();
        }

        private sealed class PcmMicrophone : Microphone, IMicrophonePcmSource
        {
            public event Action<float[], int, int> PcmFrame;
            public bool IsAcousticEchoCancellationActive => false;
            public override void Raise(float[] samples) => PcmFrame?.Invoke(samples, 1, SampleRate);
        }

        private sealed class ProbeMicrophone : Microphone, IMicrophoneLevelProbe
        {
            public bool Available = true;
            public float Level;
            public bool IsLevelAvailable => Available;
            public float ReadLevel() => Level;
        }

        private sealed class LocalParticipant : ILocalParticipant
        {
            public string Sid => "local";
            public string Identity => Sid;
            public string Name => Sid;
            public ParticipantMetadata Metadata => default;
            public IReadOnlyList<ILocalTrack> LocalTracks => Array.Empty<ILocalTrack>();
            public event Action<ILocalTrack> TrackPublished { add { } remove { } }
            public event Action<ILocalTrack> TrackUnpublished { add { } remove { } }
            public Task<ILocalAudioTrack> PublishAudioTrackAsync(IAudioSource source,
                AudioPublishOptions options = default, CancellationToken ct = default) =>
                Task.FromResult<ILocalAudioTrack>(new AudioTrack(source));
            public Task<ILocalVideoTrack> PublishVideoTrackAsync(IVideoSource source,
                VideoPublishOptions options = default, CancellationToken ct = default) => throw new NotSupportedException();
            public Task UnpublishTrackAsync(ILocalTrack track, CancellationToken ct = default) => Task.CompletedTask;
            public void SetAudioMuted(bool muted) { }
            public void SetVideoMuted(bool muted) { }
        }

        private sealed class AudioTrack : ILocalAudioTrack
        {
            public AudioTrack(IAudioSource source) => Source = source;
            public string Sid => "audio";
            public string Name => Sid;
            public TrackKind Kind => TrackKind.Audio;
            public bool IsMuted { get; private set; }
            public bool IsPublished => true;
            public IAudioSource Source { get; }
            public event Action<bool> MuteChanged { add { } remove { } }
            public void SetMuted(bool muted) => IsMuted = muted;
        }

        private sealed class ConnectedController : IConvaiRoomController
        {
            public bool HasRoomDetails => true;
            public bool IsConnectedToRoom => true;
            public string SessionID => "session";
            public string CharacterSessionID => null;
            public string RoomName => "room";
            public string RoomURL => null;
            public string Token => null;
            public string ResolvedSpeakerId => null;
            public string RequestTraceId => null;
            public string ResolvedEndUserId => null;
            public IReadOnlyDictionary<string, object> ResolvedEndUserMetadata => null;
            RTVIHandler IRoomConnectionState.RTVIHandler => null;
            public IRealtimeTransport Transport => null;
            public IRoomFacade CurrentRoom => null;
            public event Action<DisconnectReason> OnUnexpectedRoomDisconnected { add { } remove { } }
            public event Action<IRemoteAudioTrack, string, string> OnRemoteAudioTrackSubscribed { add { } remove { } }
            public event Action<string, string> OnRemoteAudioTrackUnsubscribed { add { } remove { } }
            public Task<RoomConnectionAttemptResult> InitializeAsync(RoomConnectRequest joinOptions, CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
            public Task DisconnectFromRoomAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
            public void SetAudioSubscriptionPolicy(Func<string, bool> policy) { }
            public void ApplyRemoteAudioPreference(string characterId, bool enabled) { }
            public void Dispose() { }
        }
    }
}
