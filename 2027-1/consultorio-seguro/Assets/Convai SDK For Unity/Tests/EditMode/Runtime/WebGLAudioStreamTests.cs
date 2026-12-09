using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using Convai.Runtime.Networking.Audio;
using Convai.Transport.WebGL;
using LiveKit;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    public class WebGLAudioStreamTests
    {
        private static readonly BindingFlags s_instanceFlags =
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private Func<JSHandle, string, JSNative.JSDelegate, JSHandle, JSRef> _originalRegistrar;
        private Action<JSHandle, string, JSRef> _originalRemover;
        private Action<UnityEngine.Texture2D> _originalTextureDestroyer;
        private Action<int> _originalNativeTextureDestroyer;
        private Func<HTMLAudioElement, bool> _originalElementPlayingEvaluator;
        private Func<RemoteTrack, UnityEngine.AudioSource, IDisposable> _originalStreamCreator;

        [SetUp]
        public void SetUp()
        {
            _originalRegistrar = HTMLElement.EventListenerRegistrar;
            _originalRemover = HTMLElement.EventListenerRemover;
            _originalTextureDestroyer = HTMLVideoElement.TextureDestroyer;
            _originalNativeTextureDestroyer = HTMLVideoElement.NativeTextureDestroyer;
            _originalElementPlayingEvaluator = WebGLAudioStream.ElementPlayingEvaluator;
            _originalStreamCreator = WebGLAudioStreamFactory.StreamCreator;
        }

        [TearDown]
        public void TearDown()
        {
            HTMLElement.EventListenerRegistrar = _originalRegistrar;
            HTMLElement.EventListenerRemover = _originalRemover;
            HTMLVideoElement.TextureDestroyer = _originalTextureDestroyer;
            HTMLVideoElement.NativeTextureDestroyer = _originalNativeTextureDestroyer;
            WebGLAudioStream.ElementPlayingEvaluator = _originalElementPlayingEvaluator;
            WebGLAudioStreamFactory.StreamCreator = _originalStreamCreator;
            HTMLElement.ResetEventListenerHooks();
            HTMLVideoElement.ResetTestHooks();
            WebGLAudioStream.ResetTestHooks();
            WebGLAudioStreamFactory.ResetTestHooks();
        }

        [Test]
        public void ShouldInvokePlaybackStartedImmediately_WhenTrackingWasJustInitialized_ReturnsFalse()
        {
            Assert.IsFalse(WebGLAudioStream.ShouldInvokePlaybackStartedImmediately(false, 1));
        }

        [Test]
        public void ShouldInvokePlaybackStartedImmediately_WhenTrackingWasAlreadyInitializedAndPlaying_ReturnsTrue()
        {
            Assert.IsTrue(WebGLAudioStream.ShouldInvokePlaybackStartedImmediately(true, 1));
        }

        [Test]
        public void PlaybackStarted_WhenLateSubscriberAddedWhileAlreadyPlaying_InvokesOnce()
        {
            WebGLAudioStream stream = CreateUninitializedStream();
            SetField(stream, "_playbackTrackingInitialized", true);
            GetPlayingElementHandles(stream).Add((IntPtr)101);

            int invokeCount = 0;

            stream.PlaybackStarted += () => invokeCount++;

            Assert.AreEqual(1, invokeCount);
        }

        [Test]
        public void RegisterAndUnregisterElement_RemovesAllEventListeners()
        {
            List<string> addedEvents = new();
            List<(string eventName, JSRef listenerRef)> removedEvents = new();
            Dictionary<string, JSRef> createdRefs = new();

            HTMLElement.EventListenerRegistrar = (_, eventName, _, _) =>
            {
                JSRef listenerRef = CreateListenerRef();
                addedEvents.Add(eventName);
                createdRefs[eventName] = listenerRef;
                return listenerRef;
            };

            HTMLElement.EventListenerRemover = (_, eventName, listenerRef) =>
            {
                removedEvents.Add((eventName, listenerRef));
            };

            WebGLAudioStream.ElementPlayingEvaluator = _ => false;

            WebGLAudioStream stream = CreateUninitializedStream();
            HTMLAudioElement audioElement = CreateAudioElement((IntPtr)201);

            InvokePrivate(stream, "RegisterAttachedElement", audioElement);
            InvokePrivate(stream, "UnregisterElement", (IntPtr)201);

            CollectionAssert.AreEquivalent(new[] { "playing", "pause", "ended" }, addedEvents);
            Assert.AreEqual(3, removedEvents.Count);
            CollectionAssert.AreEquivalent(new[] { "playing", "pause", "ended" }, removedEvents.ConvertAll(x => x.eventName));
            Assert.AreSame(createdRefs["playing"], removedEvents.Find(x => x.eventName == "playing").listenerRef);
            Assert.AreSame(createdRefs["pause"], removedEvents.Find(x => x.eventName == "pause").listenerRef);
            Assert.AreSame(createdRefs["ended"], removedEvents.Find(x => x.eventName == "ended").listenerRef);
        }

        [Test]
        public void RepeatedRegisterAndUnregister_DoesNotAccumulateListenerRemovals()
        {
            int addCount = 0;
            int removeCount = 0;

            HTMLElement.EventListenerRegistrar = (_, _, _, _) =>
            {
                addCount++;
                return CreateListenerRef();
            };

            HTMLElement.EventListenerRemover = (_, _, _) => removeCount++;
            WebGLAudioStream.ElementPlayingEvaluator = _ => false;

            WebGLAudioStream stream = CreateUninitializedStream();
            HTMLAudioElement audioElement = CreateAudioElement((IntPtr)301);

            InvokePrivate(stream, "RegisterAttachedElement", audioElement);
            InvokePrivate(stream, "UnregisterElement", (IntPtr)301);
            InvokePrivate(stream, "RegisterAttachedElement", audioElement);
            InvokePrivate(stream, "UnregisterElement", (IntPtr)301);

            Assert.AreEqual(6, addCount);
            Assert.AreEqual(6, removeCount);
        }

        [Test]
        public void MediaTimingProbe_ExposesSnapshot_AndDisposesAfterLastElementDetaches()
        {
            ConfigureElementListenerStubs();
            int disposeCount = 0;
            WebGLAudioStream.TimingProbeCreator = _ => 42;
            WebGLAudioStream.TimingProbeReader = id => id == 42
                ? new AudioMediaTimelineSnapshot(
                    12.5d,
                    AudioTimelinePlaybackState.Playing,
                    12.25d,
                    signalGeneration: 3,
                    discontinuityGeneration: 1,
                    analyserAvailable: true)
                : null;
            WebGLAudioStream.TimingProbeDisposer = id =>
            {
                Assert.AreEqual(42, id);
                disposeCount++;
            };

            WebGLAudioStream stream = CreateUninitializedStream();
            HTMLAudioElement element = CreateAudioElement((IntPtr)501);
            InvokePrivate(stream, "RegisterAttachedElement", element);

            Assert.IsTrue(((IAudioMediaTimelineSnapshotSource)stream)
                .TryGetAudioMediaTimelineSnapshot(out AudioMediaTimelineSnapshot snapshot));
            Assert.AreEqual(12.5d, snapshot.LogicalPositionSeconds, 0.0001d);
            Assert.AreEqual(12.25d, snapshot.SignalStartPositionSeconds, 0.0001d);
            Assert.IsTrue(snapshot.AnalyserAvailable);

            InvokePrivate(stream, "UnregisterElement", (IntPtr)501);
            Assert.AreEqual(1, disposeCount);
            Assert.IsFalse(((IAudioMediaTimelineSnapshotSource)stream)
                .TryGetAudioMediaTimelineSnapshot(out _));
        }

        [Test]
        public void OutputLevel_IsTheTimingProbesReading_WhileAnElementIsAttached()
        {
            ConfigureElementListenerStubs();
            WebGLAudioStream.TimingProbeCreator = _ => 42;
            WebGLAudioStream.TimingProbeDisposer = _ => { };
            var askedProbes = new List<int>();
            WebGLAudioStream.TimingProbeLevelReader = id =>
            {
                askedProbes.Add(id);
                return 0.37f;
            };

            WebGLAudioStream stream = CreateUninitializedStream();
            var level = (IAudioOutputLevelSource)stream;
            Assert.IsFalse(level.IsOutputLevelAvailable, "no element, so nothing to measure");
            Assert.AreEqual(0f, level.ReadOutputLevel());
            CollectionAssert.IsEmpty(askedProbes, "a stream with no probe asks the browser nothing");

            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)501));

            Assert.IsTrue(level.IsOutputLevelAvailable);
            Assert.AreEqual(0.37f, level.ReadOutputLevel(), 1e-6f);
            CollectionAssert.AreEqual(new[] { 42 }, askedProbes);

            InvokePrivate(stream, "UnregisterElement", (IntPtr)501);

            Assert.IsFalse(level.IsOutputLevelAvailable, "the probe went with its last element");
            Assert.AreEqual(0f, level.ReadOutputLevel());
        }

        [Test]
        public void OutputLevel_WhenTheBrowserCannotMeasure_IsUnavailableAndZero()
        {
            ConfigureElementListenerStubs();
            WebGLAudioStream.TimingProbeCreator = _ => 42;
            WebGLAudioStream.TimingProbeDisposer = _ => { };
            WebGLAudioStream.TimingProbeLevelReader = _ => null;

            WebGLAudioStream stream = CreateUninitializedStream();
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)501));

            // The probe exists, but the page has no running audio context or no analyser yet.
            Assert.IsFalse(((IAudioOutputLevelSource)stream).IsOutputLevelAvailable,
                "a reading the browser could not take must not pass for silence");
            Assert.AreEqual(0f, ((IAudioOutputLevelSource)stream).ReadOutputLevel());
        }

        [Test]
        public void OutputLevel_AsksTheBrowserOncePerFrame_ForAvailabilityAndLevel()
        {
            ConfigureElementListenerStubs();
            WebGLAudioStream.TimingProbeCreator = _ => 42;
            WebGLAudioStream.TimingProbeDisposer = _ => { };
            int asked = 0;
            WebGLAudioStream.TimingProbeLevelReader = _ =>
            {
                asked++;
                return 0.37f;
            };
            WebGLAudioStream stream = CreateUninitializedStream();
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)501));
            var level = (IAudioOutputLevelSource)stream;

            for (int i = 0; i < 3; i++)
            {
                Assert.IsTrue(level.IsOutputLevelAvailable);
                Assert.AreEqual(0.37f, level.ReadOutputLevel(), 1e-6f);
            }

            Assert.AreEqual(1, asked);
        }

        [Test]
        public void OutputLevel_AllocatesNothingPerRead()
        {
            ConfigureElementListenerStubs();
            WebGLAudioStream.TimingProbeCreator = _ => 42;
            WebGLAudioStream.TimingProbeDisposer = _ => { };
            WebGLAudioStream.TimingProbeLevelReader = _ => 0.37f;
            WebGLAudioStream stream = CreateUninitializedStream();
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)501));
            var level = (IAudioOutputLevelSource)stream;
            // A new frame for every read, so each one asks the probe rather than the frame's cache.
            int frame = 0;
            int asked = 0;
            WebGLAudioStream.FrameCounter = () => frame;
            WebGLAudioStream.TimingProbeLevelReader = _ =>
            {
                asked++;
                return 0.37f;
            };
            float sum = level.ReadOutputLevel();

            long allocations = Convai.Tests.Fixtures.AllocationCounter.Measure(() =>
            {
                for (int i = 0; i < 1000; i++)
                {
                    frame++;
                    sum += level.IsOutputLevelAvailable ? level.ReadOutputLevel() : 0f;
                }
            });

            Assert.AreEqual(0L, allocations);
            Assert.GreaterOrEqual(asked, 2000, "every measured frame must have asked the probe");
        }

        [Test]
        public void OutputLevel_IsReadAgain_OnTheNextFrame()
        {
            ConfigureElementListenerStubs();
            WebGLAudioStream.TimingProbeCreator = _ => 42;
            WebGLAudioStream.TimingProbeDisposer = _ => { };
            int frame = 7;
            float? browserReading = 0.2f;
            WebGLAudioStream.FrameCounter = () => frame;
            WebGLAudioStream.TimingProbeLevelReader = _ => browserReading;
            WebGLAudioStream stream = CreateUninitializedStream();
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)501));
            var level = (IAudioOutputLevelSource)stream;
            Assert.AreEqual(0.2f, level.ReadOutputLevel(), 1e-6f);

            browserReading = 0.6f;
            Assert.AreEqual(0.2f, level.ReadOutputLevel(), 1e-6f, "one reading serves the whole frame");

            frame++;
            Assert.AreEqual(0.6f, level.ReadOutputLevel(), 1e-6f, "the next frame measures again");

            browserReading = null;
            frame++;
            Assert.IsFalse(level.IsOutputLevelAvailable, "and notices a browser that stopped measuring");
        }

        [Test]
        public void OutputLevel_IsReadAgain_AfterAMuteAVolumeOrADuckInTheSameFrame()
        {
            ConfigureElementListenerStubs();
            WebGLAudioStream.TimingProbeCreator = _ => 42;
            WebGLAudioStream.TimingProbeDisposer = _ => { };
            WebGLAudioStream.ElementMutedSetter = (_, _) => { };
            WebGLAudioStream.ElementVolumeSetter = (_, _) => { };
            WebGLAudioStream.TimingProbeBaseVolumeSetter = (_, _) => { };
            WebGLAudioStream.TimingProbeGainSetter = (_, _, _) => { };
            WebGLAudioStream.FrameCounter = () => 7;
            float? browserReading = 0.4f;
            WebGLAudioStream.TimingProbeLevelReader = _ => browserReading;
            WebGLAudioStream stream = CreateUninitializedStream();
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)501));
            var level = (IAudioOutputLevelSource)stream;
            Assert.AreEqual(0.4f, level.ReadOutputLevel(), 1e-6f);

            // What the browser would measure once each change has reached the element.
            browserReading = 0f;
            ((IPlaybackMuteControl)stream).SetPlaybackMuted(true);
            Assert.AreEqual(0f, level.ReadOutputLevel(), 1e-6f, "a mute is read in the frame it is set");

            browserReading = 0.4f;
            ((IPlaybackMuteControl)stream).SetPlaybackMuted(false);
            Assert.AreEqual(0.4f, level.ReadOutputLevel(), 1e-6f, "and so is lifting it");

            browserReading = 0.2f;
            ((IPlaybackVolumeControl)stream).SetPlaybackVolume(0.5f);
            Assert.AreEqual(0.2f, level.ReadOutputLevel(), 1e-6f, "a volume is read in the frame it is set");

            browserReading = 0.05f;
            ((IBargeInPlaybackControl)stream).Duck(0.25f, 0f);
            Assert.AreEqual(0.05f, level.ReadOutputLevel(), 1e-6f, "a duck is read in the frame it is set");
        }

        [Test]
        public void OutputLevel_IsReadAgain_WhenTheVoiceMovesToAnotherElement()
        {
            ConfigureElementListenerStubs();
            WebGLAudioStream.TimingProbeCreator = _ => 42;
            WebGLAudioStream.TimingProbeDisposer = _ => { };
            WebGLAudioStream.TimingProbeElementUpdater = (_, _) => { };
            WebGLAudioStream.FrameCounter = () => 7;
            float? browserReading = 0.2f;
            WebGLAudioStream.TimingProbeLevelReader = _ => browserReading;
            WebGLAudioStream stream = CreateUninitializedStream();
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)501));
            var level = (IAudioOutputLevelSource)stream;
            Assert.AreEqual(0.2f, level.ReadOutputLevel(), 1e-6f);

            // The first element goes and the probe follows the voice to the second, in the same frame.
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)502));
            browserReading = 0.6f;
            InvokePrivate(stream, "UnregisterElement", (IntPtr)501);

            Assert.AreEqual(0.6f, level.ReadOutputLevel(), 1e-6f, "a reading of the old element is not the new one's");
        }

        [Test]
        public void OutputLevel_WithNoTimingProbe_IsUnavailable()
        {
            ConfigureElementListenerStubs();
            WebGLAudioStream.TimingProbeCreator = _ => 0;
            WebGLAudioStream.TimingProbeLevelReader = _ => 0.37f;

            WebGLAudioStream stream = CreateUninitializedStream();
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)501));

            Assert.IsFalse(((IAudioOutputLevelSource)stream).IsOutputLevelAvailable);
            Assert.AreEqual(0f, ((IAudioOutputLevelSource)stream).ReadOutputLevel());
        }

        [Test]
        public void MediaTimingProbe_FirstTurnAnalyserWarmsWithinFrame_RefreshesColdSnapshot()
        {
            ConfigureElementListenerStubs();
            WebGLAudioStream.ElementPlayingEvaluator = _ => true;
            WebGLAudioStream.TimingProbeCreator = _ => 42;
            int readCount = 0;
            AudioMediaTimelineSnapshot browserSnapshot = new(
                10d,
                AudioTimelinePlaybackState.Playing,
                analyserAvailable: false);
            WebGLAudioStream.TimingProbeReader = _ =>
            {
                readCount++;
                return browserSnapshot;
            };

            WebGLAudioStream stream = CreateUninitializedStream();
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)551));
            SetField(stream, "_playbackTrackingInitialized", true);

            AudioMediaTimelineSnapshot callbackSnapshot = default;
            stream.PlaybackStarted += () =>
                Assert.IsTrue(((IAudioMediaTimelineSnapshotSource)stream)
                    .TryGetAudioMediaTimelineSnapshot(out callbackSnapshot));
            Assert.IsFalse(callbackSnapshot.AnalyserAvailable);
            Assert.AreEqual(1, readCount);

            // AudioContext.resume() and the analyser graph can become ready later in the same
            // Unity frame as WebGL's immediate playback callback.
            browserSnapshot = new AudioMediaTimelineSnapshot(
                10.016d,
                AudioTimelinePlaybackState.Playing,
                signalStartPositionSeconds: 10d,
                signalGeneration: 1,
                analyserAvailable: true);

            Assert.IsTrue(((IAudioMediaTimelineSnapshotSource)stream)
                .TryGetAudioMediaTimelineSnapshot(out AudioMediaTimelineSnapshot refreshed));
            Assert.IsTrue(refreshed.AnalyserAvailable);
            Assert.AreEqual(1, refreshed.SignalGeneration);
            Assert.AreEqual(10d, refreshed.SignalStartPositionSeconds, 0.0001d);
            Assert.AreEqual(2, readCount,
                "a cold first-turn snapshot must not hide analyser readiness for the rest of the frame");
        }

        [Test]
        public void MediaTimingProbe_ElementReplacement_PreservesSingleProbeAndUpdatesCanonicalElement()
        {
            ConfigureElementListenerStubs();
            int createCount = 0;
            int disposeCount = 0;
            var updatedHandles = new List<IntPtr>();
            WebGLAudioStream.TimingProbeCreator = _ =>
            {
                createCount++;
                return 7;
            };
            WebGLAudioStream.TimingProbeElementUpdater = (id, element) =>
            {
                Assert.AreEqual(7, id);
                updatedHandles.Add(element.NativeHandle.DangerousGetHandle());
            };
            WebGLAudioStream.TimingProbeDisposer = _ => disposeCount++;

            WebGLAudioStream stream = CreateUninitializedStream();
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)601));
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)602));

            Assert.AreEqual(1, createCount);
            Assert.IsEmpty(updatedHandles, "a second attached element must not replace the audible clock source");

            InvokePrivate(stream, "UnregisterElement", (IntPtr)601);
            CollectionAssert.AreEqual(new[] { (IntPtr)602 }, updatedHandles);
            Assert.AreEqual(0, disposeCount);

            InvokePrivate(stream, "UnregisterElement", (IntPtr)602);
            Assert.AreEqual(1, disposeCount);
        }

        [Test]
        public void BargeInPlayback_ForwardsDuckCommitAndRestoreToBrowserGainEnvelope()
        {
            var commands = new List<(int probeId, float gain, float duration)>();
            WebGLAudioStream.TimingProbeGainSetter =
                (probeId, gain, duration) => commands.Add((probeId, gain, duration));

            WebGLAudioStream stream = CreateUninitializedStream();
            SetField(stream, "_timingProbeId", 17);
            GetPlayingElementHandles(stream).Add((IntPtr)17);
            var playback = (IBargeInPlaybackControl)stream;

            playback.Duck(0.25f, 0.05f);
            playback.CommitInterruption(0.12f);
            bool playbackAlreadyActive = playback.Restore(0.1f);

            Assert.That(commands.Count, Is.EqualTo(3));
            Assert.That(commands[0], Is.EqualTo((17, 0.25f, 0.05f)));
            Assert.That(commands[1], Is.EqualTo((17, 0f, 0.12f)));
            Assert.That(commands[2], Is.EqualTo((17, 1f, 0.1f)));
            Assert.IsTrue(
                playbackAlreadyActive,
                "WebGL keeps the HTML media element active while its gain is muted");
        }

        [Test]
        public void PlaybackMute_ReachesEveryElement_IncludingOnesAttachedLater()
        {
            ConfigureElementListenerStubs();
            var muted = new Dictionary<IntPtr, bool>();
            WebGLAudioStream.ElementMutedSetter = (element, value) =>
                muted[element.NativeHandle.DangerousGetHandle()] = value;

            WebGLAudioStream stream = CreateUninitializedStream();
            // The stream itself keeps the track on one element, but an app can attach the track to more.
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)701));
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)702));
            var playback = (IPlaybackMuteControl)stream;

            playback.SetPlaybackMuted(true);
            Assert.That(muted, Is.EquivalentTo(new Dictionary<IntPtr, bool> { [(IntPtr)701] = true, [(IntPtr)702] = true }));

            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)703));
            Assert.IsTrue(muted[(IntPtr)703], "An element attached while muted must start muted.");

            playback.SetPlaybackMuted(false);
            Assert.That(muted.Values, Is.All.False);
        }

        [Test]
        public void PlaybackVolume_ReachesEveryElement_IncludingOnesAttachedLater()
        {
            ConfigureElementListenerStubs();
            var volumes = new Dictionary<IntPtr, float>();
            WebGLAudioStream.ElementVolumeSetter = (element, value) =>
                volumes[element.NativeHandle.DangerousGetHandle()] = value;

            WebGLAudioStream stream = CreateUninitializedStream();
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)801));
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)802));
            Assert.IsEmpty(volumes, "Until a volume is set, the elements keep the volume the page gave them.");
            var playback = (IPlaybackVolumeControl)stream;

            playback.SetPlaybackVolume(0.3f);
            Assert.That(volumes,
                Is.EquivalentTo(new Dictionary<IntPtr, float> { [(IntPtr)801] = 0.3f, [(IntPtr)802] = 0.3f }));

            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)803));
            Assert.AreEqual(0.3f, volumes[(IntPtr)803], "An element attached later must start at the volume.");

            playback.SetPlaybackVolume(4f);
            Assert.That(volumes.Values, Is.All.EqualTo(1f), "The volume is clamped to what an element accepts.");

            playback.SetPlaybackVolume(float.NaN);
            Assert.That(volumes.Values, Is.All.EqualTo(1f), "A value that is not a number changes nothing.");
        }

        [Test]
        public void PlaybackVolume_OnTheTimingElement_IsTheBargeInEnvelopesBaseVolume()
        {
            ConfigureElementListenerStubs();
            var direct = new List<(IntPtr element, float volume)>();
            var baseVolumes = new List<(int probeId, float volume)>();
            WebGLAudioStream.ElementVolumeSetter = (element, value) =>
                direct.Add((element.NativeHandle.DangerousGetHandle(), value));
            WebGLAudioStream.TimingProbeBaseVolumeSetter = (probeId, value) => baseVolumes.Add((probeId, value));
            WebGLAudioStream.TimingProbeCreator = _ => 7;
            WebGLAudioStream.TimingProbeElementUpdater = (_, _) => { };
            WebGLAudioStream.TimingProbeDisposer = _ => { };

            WebGLAudioStream stream = CreateUninitializedStream();
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)811));
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)812));
            var playback = (IPlaybackVolumeControl)stream;

            playback.SetPlaybackVolume(0.3f);
            Assert.That(baseVolumes, Is.EqualTo(new[] { (7, 0.3f) }),
                "The envelope multiplies its base volume; a direct write would be lost at its next step.");
            Assert.That(direct, Is.EqualTo(new[] { ((IntPtr)812, 0.3f) }),
                "An element the envelope does not write gets the volume itself.");

            // The timing element goes away and the other element takes its place.
            InvokePrivate(stream, "UnregisterElement", (IntPtr)811);
            direct.Clear();
            baseVolumes.Clear();
            playback.SetPlaybackVolume(0.5f);
            Assert.That(baseVolumes, Is.EqualTo(new[] { (7, 0.5f) }));
            Assert.IsEmpty(direct);
        }

        [Test]
        public void PlaybackVolume_IsOnAnElementBeforeTheTimingProbeAdoptsIt()
        {
            ConfigureElementListenerStubs();
            var order = new List<(string step, IntPtr element, float volume)>();
            WebGLAudioStream.ElementVolumeSetter = (element, value) =>
                order.Add(("volume", element.NativeHandle.DangerousGetHandle(), value));
            WebGLAudioStream.TimingProbeCreator = element =>
            {
                order.Add(("probe", element.NativeHandle.DangerousGetHandle(), 0f));
                return 7;
            };
            WebGLAudioStream.TimingProbeBaseVolumeSetter = (_, value) => order.Add(("base volume", IntPtr.Zero, value));

            WebGLAudioStream stream = CreateUninitializedStream();
            ((IPlaybackVolumeControl)stream).SetPlaybackVolume(0.25f);
            Assert.IsEmpty(order, "With no element yet there is nothing to write.");

            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)821));

            // The probe reads the element's volume as its envelope's base volume when it adopts it.
            Assert.That(order, Is.EqualTo(new[] { ("volume", (IntPtr)821, 0.25f), ("probe", (IntPtr)821, 0f) }));
        }

        [Test]
        public void PlaybackVolume_IsTakenOffAnElementTheStreamLetsGo()
        {
            ConfigureElementListenerStubs();
            var steps = new List<(string step, IntPtr element, float volume)>();
            WebGLAudioStream.ElementVolumeSetter = (element, value) =>
                steps.Add(("volume", element.NativeHandle.DangerousGetHandle(), value));
            WebGLAudioStream.TimingProbeBaseVolumeSetter = (_, _) => { };
            WebGLAudioStream.TimingProbeCreator = _ => 7;
            WebGLAudioStream.TimingProbeElementUpdater = (_, element) =>
                steps.Add(("probe moves to", element.NativeHandle.DangerousGetHandle(), 0f));
            WebGLAudioStream.TimingProbeDisposer = _ => steps.Add(("probe disposed", IntPtr.Zero, 0f));

            WebGLAudioStream stream = CreateUninitializedStream();
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)831));
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)832));
            ((IPlaybackVolumeControl)stream).SetPlaybackVolume(0.3f);
            steps.Clear();

            // The browser client reuses a detached element for the next track that attaches. The probe
            // lets go first, because letting go writes the stream's volume back to the element.
            InvokePrivate(stream, "UnregisterElement", (IntPtr)831);
            Assert.That(steps, Is.EqualTo(new[] { ("probe moves to", (IntPtr)832, 0f), ("volume", (IntPtr)831, 1f) }));

            steps.Clear();
            InvokePrivate(stream, "UnregisterElement", (IntPtr)832);
            Assert.That(steps, Is.EqualTo(new[] { ("probe disposed", IntPtr.Zero, 0f), ("volume", (IntPtr)832, 1f) }));
        }

        [Test]
        public void AnElementTheStreamNeverSetAVolumeOn_IsLetGoUntouched()
        {
            ConfigureElementListenerStubs();
            int writes = 0;
            WebGLAudioStream.ElementVolumeSetter = (_, _) => writes++;

            WebGLAudioStream stream = CreateUninitializedStream();
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)841));
            InvokePrivate(stream, "UnregisterElement", (IntPtr)841);

            Assert.AreEqual(0, writes);
        }

        [Test]
        public void AVolumeOfZero_AlsoMutesTheElements_AndNeitherReasonLiftsTheOther()
        {
            ConfigureElementListenerStubs();
            var muted = new Dictionary<IntPtr, bool>();
            int mutedWrites = 0;
            WebGLAudioStream.ElementMutedSetter = (element, value) =>
            {
                muted[element.NativeHandle.DangerousGetHandle()] = value;
                mutedWrites++;
            };
            WebGLAudioStream.ElementVolumeSetter = (_, _) => { };

            WebGLAudioStream stream = CreateUninitializedStream();
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)851));
            var volume = (IPlaybackVolumeControl)stream;
            var mute = (IPlaybackMuteControl)stream;
            // An element whose flag was never written is not muted.
            Func<IntPtr, bool> isMuted = handle => muted.TryGetValue(handle, out bool value) && value;

            volume.SetPlaybackVolume(0.5f);
            volume.SetPlaybackVolume(0.3f);
            Assert.AreEqual(0, mutedWrites, "A volume above 0 leaves the muted flag alone.");

            // A browser that ignores a page's volume keeps playing at a volume of 0; the flag stops it.
            volume.SetPlaybackVolume(0f);
            Assert.IsTrue(isMuted((IntPtr)851));

            mute.SetPlaybackMuted(true);
            volume.SetPlaybackVolume(0.5f);
            Assert.IsTrue(isMuted((IntPtr)851), "Raising the volume must not lift a mute.");

            volume.SetPlaybackVolume(0f);
            mute.SetPlaybackMuted(false);
            Assert.IsTrue(isMuted((IntPtr)851), "Lifting the mute must not bring back a volume of 0.");

            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)852));
            Assert.IsTrue(isMuted((IntPtr)852), "An element attached at a volume of 0 must start muted.");

            volume.SetPlaybackVolume(0.5f);
            Assert.That(muted.Values, Is.All.False, "With neither reason left, the elements are heard.");
        }

        [Test]
        public void PlaybackVolume_AfterDispose_WritesNothing()
        {
            ConfigureElementListenerStubs();
            int writes = 0;
            WebGLAudioStream.ElementVolumeSetter = (_, _) => writes++;
            WebGLAudioStream.ElementMutedSetter = (_, _) => writes++;
            WebGLAudioStream.TimingProbeBaseVolumeSetter = (_, _) => writes++;

            WebGLAudioStream stream = CreateUninitializedStream();
            InvokePrivate(stream, "RegisterAttachedElement", CreateAudioElement((IntPtr)861));
            SetField(stream, "_disposed", true);

            ((IPlaybackVolumeControl)stream).SetPlaybackVolume(0f);

            Assert.AreEqual(0, writes);
        }

        [Test]
        public void WebGLAudioStreamFactory_Create_AttachesStreamBeforeReturning()
        {
            int createCount = 0;
            UnityEngine.AudioSource capturedSource = null;
            IDisposable returnedStream = new TestDisposable();
            WebGLAudioStreamFactory.StreamCreator = (_, source) =>
            {
                createCount++;
                capturedSource = source;
                return returnedStream;
            };
            var track = (WebGLRemoteAudioTrack)FormatterServices.GetUninitializedObject(typeof(WebGLRemoteAudioTrack));
            SetField(track, "<UnderlyingTrack>k__BackingField", null);
            var sourceObject = new UnityEngine.GameObject("WebGLAudioStreamFactoryTestSource");
            UnityEngine.AudioSource source = sourceObject.AddComponent<UnityEngine.AudioSource>();

            try
            {
                IDisposable result = new WebGLAudioStreamFactory().Create(track, source);

                Assert.AreSame(returnedStream, result);
                Assert.AreEqual(1, createCount);
                Assert.AreSame(source, capturedSource);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(sourceObject);
            }
        }

        [Test]
        public void AttachToAudioSource_WhenTheTrackAlreadyHasAnElement_PlaysThroughItWithoutAttachingAgain()
        {
            ConfigureElementListenerStubs();
            int attachCount = 0;
            var probedHandles = new List<IntPtr>();
            var gains = new List<(int probeId, float gain)>();
            // The transport attached the track when it was subscribed, before the stream existed.
            WebGLAudioStream.TrackElementsReader = _ => new[] { CreateAudioElement((IntPtr)801) };
            WebGLAudioStream.TrackAttacher = _ =>
            {
                attachCount++;
                return CreateAudioElement((IntPtr)802);
            };
            WebGLAudioStream.TimingProbeCreator = element =>
            {
                probedHandles.Add(element.NativeHandle.DangerousGetHandle());
                return 9;
            };
            WebGLAudioStream.TimingProbeGainSetter = (probeId, gain, _) => gains.Add((probeId, gain));

            WebGLAudioStream stream = CreateUninitializedStream();
            SetField(stream, "_track", FormatterServices.GetUninitializedObject(typeof(RemoteTrack)));

            stream.AttachToAudioSource(null);
            ((IBargeInPlaybackControl)stream).Duck(0.25f, 0f);

            Assert.AreEqual(0, attachCount,
                "A second element would play the voice twice, and the barge-in envelope reaches only one.");
            Assert.IsTrue(stream.IsActive);
            CollectionAssert.AreEqual(new[] { (IntPtr)801 }, GetRegisteredElementHandles(stream));
            CollectionAssert.AreEqual(new[] { (IntPtr)801 }, probedHandles);
            CollectionAssert.AreEqual(new[] { (9, 0.25f) }, gains);
        }

        [Test]
        public void AttachToAudioSource_WhenTheTrackHasNoElement_AttachesOne()
        {
            ConfigureElementListenerStubs();
            int attachCount = 0;
            WebGLAudioStream.TrackElementsReader = _ => Array.Empty<HTMLMediaElement>();
            WebGLAudioStream.TrackAttacher = _ =>
            {
                attachCount++;
                return CreateAudioElement((IntPtr)811);
            };

            WebGLAudioStream stream = CreateUninitializedStream();
            SetField(stream, "_track", FormatterServices.GetUninitializedObject(typeof(RemoteTrack)));

            stream.AttachToAudioSource(null);

            Assert.AreEqual(1, attachCount);
            Assert.IsTrue(stream.IsActive);
            CollectionAssert.AreEqual(new[] { (IntPtr)811 }, GetRegisteredElementHandles(stream));
        }

        [Test]
        public void HTMLVideoElement_Dispose_RemovesResizeListener()
        {
            JSRef resizeListenerRef = CreateListenerRef();
            List<(string eventName, JSRef listenerRef)> removedEvents = new();

            HTMLElement.EventListenerRemover = (_, eventName, listenerRef) =>
            {
                removedEvents.Add((eventName, listenerRef));
            };
            HTMLVideoElement.TextureDestroyer = _ => { };
            HTMLVideoElement.NativeTextureDestroyer = _ => { };

            HTMLVideoElement element = CreateVideoElement((IntPtr)401);
            SetField(element, "_resizeListenerRef", resizeListenerRef);
            SetField(element, "m_TextureId", 0);

            InvokeDispose(element);

            Assert.AreEqual(1, removedEvents.Count);
            Assert.AreEqual("resize", removedEvents[0].eventName);
            Assert.AreSame(resizeListenerRef, removedEvents[0].listenerRef);
        }

        private static WebGLAudioStream CreateUninitializedStream()
        {
            var stream = (WebGLAudioStream)FormatterServices.GetUninitializedObject(typeof(WebGLAudioStream));
            SetField(stream, "_registeredElements",
                Activator.CreateInstance(GetFieldInfo(typeof(WebGLAudioStream), "_registeredElements").FieldType));
            SetField(stream, "_playingElementHandles", new HashSet<IntPtr>());
            SetField(stream, "_disposed", false);
            SetField(stream, "_playbackTrackingInitialized", false);
            return stream;
        }

        private static void ConfigureElementListenerStubs()
        {
            HTMLElement.EventListenerRegistrar = (_, _, _, _) => CreateListenerRef();
            HTMLElement.EventListenerRemover = (_, _, _) => { };
            WebGLAudioStream.ElementPlayingEvaluator = _ => false;
        }

        private static HTMLAudioElement CreateAudioElement(IntPtr handleValue)
        {
            var element = (HTMLAudioElement)FormatterServices.GetUninitializedObject(typeof(HTMLAudioElement));
            SetNativeHandle(element, handleValue);
            return element;
        }

        private static HTMLVideoElement CreateVideoElement(IntPtr handleValue)
        {
            var element = (HTMLVideoElement)FormatterServices.GetUninitializedObject(typeof(HTMLVideoElement));
            SetNativeHandle(element, handleValue);
            return element;
        }

        private static void SetNativeHandle(object target, IntPtr handleValue)
        {
            SetField(target, "NativeHandle", new JSHandle(handleValue, false), typeof(JSRef));
        }

        private static HashSet<IntPtr> GetPlayingElementHandles(WebGLAudioStream stream) =>
            (HashSet<IntPtr>)GetFieldInfo(typeof(WebGLAudioStream), "_playingElementHandles").GetValue(stream);

        private static List<IntPtr> GetRegisteredElementHandles(WebGLAudioStream stream)
        {
            var handles = new List<IntPtr>();
            var registered = (System.Collections.IDictionary)GetFieldInfo(typeof(WebGLAudioStream),
                "_registeredElements").GetValue(stream);
            foreach (object handle in registered.Keys)
                handles.Add((IntPtr)handle);
            return handles;
        }

        private static JSRef CreateListenerRef() =>
            (JSRef)FormatterServices.GetUninitializedObject(typeof(JSRef));

        private sealed class TestDisposable : IDisposable
        {
            public void Dispose() { }
        }

        private static void InvokeDispose(HTMLVideoElement element)
        {
            MethodInfo disposeMethod = typeof(HTMLVideoElement).GetMethod("Dispose", s_instanceFlags);
            disposeMethod.Invoke(element, new object[] { true });
        }

        private static void InvokePrivate(object target, string methodName, params object[] args)
        {
            MethodInfo method = target.GetType().GetMethod(methodName, s_instanceFlags);
            Assert.NotNull(method, $"Could not find method '{methodName}'.");
            method.Invoke(target, args);
        }

        private static void SetField(object target, string fieldName, object value, Type declaringType = null)
        {
            GetFieldInfo(declaringType ?? target.GetType(), fieldName).SetValue(target, value);
        }

        private static FieldInfo GetFieldInfo(Type type, string fieldName)
        {
            FieldInfo field = type.GetField(fieldName, s_instanceFlags);
            Assert.NotNull(field, $"Could not find field '{fieldName}' on '{type.Name}'.");
            return field;
        }
    }
}
