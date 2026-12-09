using System.Reflection;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Modules.Gaze.Core.Conversation;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Gaze
{
    /// <summary>
    ///     The one heard-speech signal every room, the focus scope and the nods read: playback on native
    ///     platforms, the measured voice level in a browser, the speaking state while a browser cannot measure.
    /// </summary>
    public sealed class CharacterSpeechReporterTests
    {
        private const string CharacterId = "char-elena";

        private GameObject _go;
        private ConvaiCharacter _character;
        private EmbodimentContext _context;
        private CharacterSpeechReporter _reporter;
        private int _frame;
        private float _now;

        [SetUp]
        public void SetUp()
        {
            _frame = 0;
            _now = 0f;
            _go = new GameObject("CharacterSpeechReporterTests");
            _character = _go.AddComponent<ConvaiCharacter>();
            SetField(_character, "_characterId", CharacterId);
            _context = _go.AddComponent<EmbodimentContext>();
        }

        [TearDown]
        public void TearDown()
        {
            CharacterSpeechReporter.SetBrowserPlaybackForTests(false);
            CharacterSpeechReporter.VoiceLevelReader = null;
            CharacterSpeechReporter.PlaybackReader = null;
            _reporter?.Release();
            Object.DestroyImmediate(_go);
        }

        [Test]
        public void EnsureFor_SharesOneReporterPerContext_UntilTheLastRelease()
        {
            _reporter = CharacterSpeechReporter.EnsureFor(_context, _character);
            CharacterSpeechReporter second = CharacterSpeechReporter.EnsureFor(_context, _character);
            Assert.That(second, Is.SameAs(_reporter));
            Assert.That(_context.GetService<CharacterSpeechReporter>(), Is.SameAs(_reporter));

            second.Release();
            Assert.That(_context.GetService<CharacterSpeechReporter>(), Is.SameAs(_reporter), "one reference is left");

            _reporter.Release();
            _reporter = null;
            Assert.That(_context.GetService<CharacterSpeechReporter>(), Is.Null, "the last release withdraws it");
        }

        [Test]
        public void Native_IsHeardFromPlaybackStartToStop()
        {
            _reporter = CharacterSpeechReporter.EnsureFor(_context, _character);
            SetField(_character, "_isSpeaking", true);
            Step(.2f);
            Assert.That(_reporter.Heard, Is.False, "announced speech is not heard speech");

            Playback(true);
            Step(.2f);
            Assert.That(_reporter.Heard, Is.True);

            Playback(true, "char-adrian");
            Playback(false, "char-adrian");
            Assert.That(_reporter.Heard, Is.True, "another character's playback is not this one's");

            Playback(false);
            Assert.That(_reporter.Heard, Is.False);
        }

        [Test]
        public void Native_AVoiceAlreadyPlayingAtStart_IsHeard()
        {
            CharacterSpeechReporter.PlaybackReader = id => id == CharacterId;
            _reporter = CharacterSpeechReporter.EnsureFor(_context, _character);
            Assert.That(_reporter.Heard, Is.True);
        }

        [Test]
        public void Browser_FollowsTheVoiceLevel_NotTheStreamStart()
        {
            CharacterSpeechReporter.SetBrowserPlaybackForTests(true);
            float level = 0f;
            CharacterSpeechReporter.VoiceLevelReader = _ => level;
            _reporter = CharacterSpeechReporter.EnsureFor(_context, _character);

            Playback(true);
            Step(.5f);
            Assert.That(_reporter.Heard, Is.False, "in a browser the stream starts once for the connection");

            level = 0.2f;
            Step(.1f);
            Assert.That(_reporter.Heard, Is.True, "a measured voice is heard");
            Assert.That(_reporter.VoiceLevel, Is.EqualTo(0.2f));

            level = 0f;
            Step(.3f);
            Assert.That(_reporter.Heard, Is.True, "a breath is not the end of the voice");
            Step(.3f);
            Assert.That(_reporter.Heard, Is.False, "half a second of silence is");
        }

        [Test]
        public void Browser_WithNoMeasurableLevel_IsHeardWhileTheCharacterIsSpeaking()
        {
            // No Web Audio, or audio not unlocked by a gesture yet.
            CharacterSpeechReporter.SetBrowserPlaybackForTests(true);
            CharacterSpeechReporter.VoiceLevelReader = _ => -1f;
            _reporter = CharacterSpeechReporter.EnsureFor(_context, _character);

            SetField(_character, "_isSpeaking", true);
            Step(.1f);
            Assert.That(_reporter.Heard, Is.True);
            Assert.That(_reporter.VoiceLevel, Is.Zero);

            SetField(_character, "_isSpeaking", false);
            Step(.1f);
            Assert.That(_reporter.Heard, Is.False);
        }

        [Test]
        public void PlaybackEdgesRemainLiveBetweenTwoReadsOfTheSameFrame()
        {
            int levelReads = 0;
            CharacterSpeechReporter.VoiceLevelReader = _ => { levelReads++; return 0.2f; };
            _reporter = CharacterSpeechReporter.EnsureFor(_context, _character);
            _reporter.Sample(1, 0f);
            Assert.That(_reporter.Heard, Is.False);

            Playback(true);
            _reporter.Sample(1, 0.1f);
            Assert.That(_reporter.Heard, Is.True, "Native playback is live even when level sampling is deduplicated.");
            Playback(false);
            Assert.That(_reporter.Heard, Is.False);
            Assert.That(levelReads, Is.EqualTo(1));
        }

        [Test]
        public void SharedRestartAndForgetDoNotWaitForTheNextSample()
        {
            bool alreadyPlaying = false;
            CharacterSpeechReporter.PlaybackReader = _ => alreadyPlaying;
            _reporter = CharacterSpeechReporter.EnsureFor(_context, _character);
            CharacterSpeechReporter second = CharacterSpeechReporter.EnsureFor(_context, _character);
            try
            {
                _reporter.Sample(1, 0f);
                Assert.That(_reporter.Heard, Is.False);
                alreadyPlaying = true;
                second.Restart();
                Assert.That(_reporter.Heard, Is.True);
                second.Forget();
                Assert.That(_reporter.Heard, Is.False);
                Assert.That(_reporter.PlaybackTurn, Is.Null);
            }
            finally { second.Release(); }
        }

        [Test]
        public void HubReplacementPreservesPlaybackAndStopObserversSeeTheUpdatedFlag()
        {
            var firstHub = new EventHub(new ImmediateUnityScheduler());
            var secondHub = new EventHub(new ImmediateUnityScheduler());
            _reporter = CharacterSpeechReporter.EnsureFor(_context, _character);
            _reporter.Listen(firstHub);
            firstHub.Publish(CharacterAudioPlaybackStateChanged.Create(CharacterId, true, "start-turn"));
            _reporter.Listen(secondHub);
            firstHub.Publish(CharacterAudioPlaybackStateChanged.Create(CharacterId, false, "old-stop"));
            Assert.That(_reporter.Heard, Is.True);

            int stops = 0;
            bool allStopsSawTheUpdatedFlag = true;
            string observedStartTurn = null, observedStopTurn = null;
            _reporter.PlaybackStopped += turn =>
            {
                stops++;
                allStopsSawTheUpdatedFlag &= !_reporter.Playing;
                observedStartTurn = _reporter.PlaybackTurn;
                observedStopTurn = turn;
            };
            secondHub.Publish(CharacterAudioPlaybackStateChanged.Create(CharacterId, false, "stop-turn"));
            secondHub.Publish(CharacterAudioPlaybackStateChanged.Create(CharacterId, false, "stop-turn"));
            Assert.That(stops, Is.EqualTo(2), "Repeated stop events retain their callback semantics.");
            Assert.That(allStopsSawTheUpdatedFlag, Is.True);
            Assert.That(observedStartTurn, Is.EqualTo("start-turn"));
            Assert.That(observedStopTurn, Is.EqualTo("stop-turn"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SharedSpeechSamplingAndReadsAllocateNothing(bool browser)
        {
            _go.AddComponent<ConvaiAudioOutput>();
            CharacterSpeechReporter.SetBrowserPlaybackForTests(browser);
            float level = 0f;
            CharacterSpeechReporter.VoiceLevelReader = _ => level;
            _reporter = CharacterSpeechReporter.EnsureFor(_context, _character);
            _reporter.Sample(0, 0f);
            level = 0.2f;
            Playback(true);
            int frame = 0, heardFrames = 0;
            void Read()
            {
                _reporter.Sample(++frame, frame / 60f);
                if (_reporter.Heard && _reporter.VoiceLevel > 0f && _reporter.VoiceTracked && !_reporter.Pausing)
                    heardFrames++;
            }

            for (int i = 0; i < 2000; i++) Read();
            heardFrames = 0;
            long allocations = AllocationCounter.Measure(() =>
            {
                for (int i = 0; i < 2000; i++) Read();
            });

            Assert.That(allocations, Is.EqualTo(0L));
            Assert.That(heardFrames, Is.GreaterThan(0));
        }

        private void Step(float seconds)
        {
            const float tick = 0.05f;
            for (float t = 0f; t < seconds - 1e-4f; t += tick)
            {
                _now += tick;
                _reporter.Sample(++_frame, _now);
            }
        }

        private void Playback(bool playing, string characterId = CharacterId) =>
            _reporter.OnPlayback(CharacterAudioPlaybackStateChanged.Create(characterId, playing, "turn-1"));

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"expected private field '{name}' on {target.GetType().Name}");
            field.SetValue(target, value);
        }
    }
}
