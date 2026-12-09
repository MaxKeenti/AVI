using System.Collections.Generic;
using Convai.Runtime.Networking.Media;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     When a reply's playback is over: the reply has completed and its audio has stopped, whichever comes
    ///     last. A playback stop alone, or the server's speech stop, is not an end.
    /// </summary>
    internal sealed class CharacterPlaybackTurnTrackerTests
    {
        private const string Character = "character-1";
        private const string First = "participant-1:character-response-000101";
        private const string Second = "participant-1:character-response-000102";

        private CharacterPlaybackTurnTracker _tracker;

        [SetUp]
        public void SetUp() => _tracker = new CharacterPlaybackTurnTracker();

        [Test]
        public void AReplyCompletedWhileItStillPlays_IsOverWhenItsPlaybackStops()
        {
            _tracker.ObserveSpeech(Character, First, true);
            Assert.AreEqual(First, _tracker.PlaybackStarted(Character));

            Assert.IsNull(Complete(First), "Its audio is still playing.");

            Assert.That(Stop(out string playing), Is.EqualTo(new[] { First }));
            Assert.AreEqual(First, playing);
        }

        [Test]
        public void AReplyCompletedAfterItsAudioStopped_IsOverAtItsCompletion()
        {
            _tracker.ObserveSpeech(Character, First, true);
            _tracker.PlaybackStarted(Character);

            Assert.That(Stop(out string playing), Is.Empty, "The reply has not completed; it may resume.");
            Assert.AreEqual(First, playing, "The stop still says whose audio it was.");

            Assert.AreEqual(First, Complete(First), "No later stop will come to report it.");
        }

        [Test]
        public void AReplyThatPausesAndResumes_IsOverOnce_AtItsRealEnd()
        {
            // A reply speaks, pauses longer than the playback silence window (a tool call), and speaks again.
            _tracker.ObserveSpeech(Character, First, true);
            _tracker.PlaybackStarted(Character);
            _tracker.ObserveSpeech(Character, First, false);
            Assert.That(Stop(out _), Is.Empty, "A speech stop and a playback stop are not the reply's end.");

            _tracker.ObserveSpeech(Character, First, true);
            Assert.AreEqual(First, _tracker.PlaybackStarted(Character));
            Assert.IsNull(Complete(First));

            Assert.That(Stop(out _), Is.EqualTo(new[] { First }));
            Assert.That(Stop(out _), Is.Empty, "A reply is over once.");
        }

        [Test]
        public void ACompletionDuringAPause_BeforeTheAnnouncedAudioPlays_WaitsForThatAudio()
        {
            _tracker.ObserveSpeech(Character, First, true);
            _tracker.PlaybackStarted(Character);
            Stop(out _);
            // The last segment is announced and the reply completes before that segment's audio starts playing.
            _tracker.ObserveSpeech(Character, First, true);

            Assert.IsNull(Complete(First), "Audio the server announced has not played yet.");

            _tracker.PlaybackStarted(Character);
            Assert.That(Stop(out _), Is.EqualTo(new[] { First }));
        }

        [Test]
        public void AReplyWithoutSpeech_IsNeverReported()
        {
            Assert.IsNull(Complete(First), "A reply with no audio has no playback to end.");

            _tracker.PlaybackStarted(Character);
            Assert.That(Stop(out string playing), Is.Empty);
            Assert.AreEqual(string.Empty, playing);
        }

        [Test]
        public void AReplyWhoseAudioNeverPlayed_IsNotReported()
        {
            // The server spoke, but nothing was played: the character's audio is off.
            _tracker.ObserveSpeech(Character, First, true);

            Assert.IsNull(Complete(First));
        }

        [Test]
        public void TheNextReplyStartingWhileTheFirstStillPlays_DoesNotEndWithIt()
        {
            _tracker.ObserveSpeech(Character, First, true);
            _tracker.PlaybackStarted(Character);
            Complete(First);
            // The next reply starts sending before the first reply's audio has gone quiet long enough to stop.
            _tracker.ObserveSpeech(Character, Second, true);

            Assert.That(Stop(out _), Is.EqualTo(new[] { First }), "The second reply has not completed.");

            _tracker.PlaybackStarted(Character);
            Complete(Second);
            Assert.That(Stop(out _), Is.EqualTo(new[] { Second }));
        }

        [Test]
        public void RepliesPlayingBackToBack_AreBothOverAtTheOneStop_OldestFirst()
        {
            _tracker.ObserveSpeech(Character, First, true);
            _tracker.PlaybackStarted(Character);
            Complete(First);
            _tracker.ObserveSpeech(Character, Second, true);
            Complete(Second);

            Assert.That(Stop(out string playing), Is.EqualTo(new[] { First, Second }));
            Assert.AreEqual(Second, playing);
        }

        [Test]
        public void RepliesPlayingBackToBack_WithALateFinalCompletion_AreEachOverOnce()
        {
            _tracker.ObserveSpeech(Character, First, true);
            _tracker.PlaybackStarted(Character);
            _tracker.ObserveSpeech(Character, First, false);
            Assert.IsNull(Complete(First));
            // Both replies share one local playback interval, so the second has no playback start of its own.
            _tracker.ObserveSpeech(Character, Second, true);
            _tracker.ObserveSpeech(Character, Second, false);

            Assert.That(Stop(out string playing), Is.EqualTo(new[] { First }));
            Assert.AreEqual(Second, playing);
            Assert.AreEqual(Second, Complete(Second), "Its final audio stopped before the terminal completion arrived.");
            Assert.IsNull(Complete(First));
            Assert.IsNull(Complete(Second));
            Assert.That(Stop(out _), Is.Empty);
        }

        [Test]
        public void AReplyAnnouncedAfterPlaybackStops_WaitsForItsOwnPlayback()
        {
            _tracker.ObserveSpeech(Character, First, true);
            _tracker.PlaybackStarted(Character);
            Assert.That(Stop(out _), Is.Empty);
            _tracker.ObserveSpeech(Character, Second, true);

            Assert.AreEqual(First, Complete(First));
            Assert.IsNull(Complete(Second), "The second reply was announced after the stop; none of it has played.");
            Assert.AreEqual(Second, _tracker.PlaybackStarted(Character));
            Assert.That(Stop(out _), Is.EqualTo(new[] { Second }));
            Assert.IsNull(Complete(Second));
        }

        [Test]
        public void ManyRepliesPlayingContinuously_AreAllReportedAtTheFinalStop()
        {
            var turns = new List<string>();
            for (int i = 0; i < 9; i++)
            {
                string turn = $"participant-1:character-response-{200 + i:000000}";
                turns.Add(turn);
                _tracker.ObserveSpeech(Character, turn, true);
                if (i == 0) _tracker.PlaybackStarted(Character);
                Assert.IsNull(Complete(turn), "Playback is still continuous.");
            }

            Assert.That(Stop(out _), Is.EqualTo(turns), "Played replies must not be evicted before their final stop.");
            Assert.That(Stop(out _), Is.Empty);
        }

        [Test]
        public void AReplyAlreadyOver_IsNotReportedAgain()
        {
            _tracker.ObserveSpeech(Character, First, true);
            _tracker.PlaybackStarted(Character);
            Complete(First);
            Stop(out _);

            Assert.IsNull(Complete(First));
            _tracker.ObserveSpeech(Character, First, true);
            _tracker.PlaybackStarted(Character);
            Assert.That(Stop(out _), Is.Empty);
        }

        [Test]
        public void AReplyClosedBecauseTheConnectionEnded_IsNeverReported()
        {
            _tracker.ObserveSpeech(Character, First, true);
            _tracker.PlaybackStarted(Character);
            Stop(out _);
            _tracker.Reset();

            // The SDK closes replies still open when the connection ends, after the connection's state was cleared.
            Assert.IsNull(_tracker.ObserveTurnCompleted(Character, First, endedWithConnection: true));
            Assert.IsNull(Complete(First), "The previous connection's replies are forgotten.");
        }

        [Test]
        public void Characters_AreTrackedApart()
        {
            _tracker.ObserveSpeech(Character, First, true);
            _tracker.PlaybackStarted(Character);
            Complete(First);

            Assert.That(_tracker.PlaybackStopped("character-2", out _), Is.Empty);
            Assert.That(Stop(out _), Is.EqualTo(new[] { First }));
        }

        [Test]
        public void RepliesThatNeverPlay_DoNotAccumulate()
        {
            // Nine replies spoken with the character's audio off: only the latest eight are kept.
            for (int i = 0; i < 9; i++)
                _tracker.ObserveSpeech(Character, $"participant-1:character-response-{200 + i:000000}", true);

            _tracker.PlaybackStarted(Character);
            _tracker.ObserveTurnCompleted(Character, "participant-1:character-response-000200", false);
            _tracker.ObserveTurnCompleted(Character, "participant-1:character-response-000201", false);

            Assert.That(Stop(out _), Is.EqualTo(new[] { "participant-1:character-response-000201" }),
                "The oldest reply made room and is no longer tracked.");
        }

        private string Complete(string turnId) =>
            _tracker.ObserveTurnCompleted(Character, turnId, endedWithConnection: false);

        private IReadOnlyList<string> Stop(out string playing) => _tracker.PlaybackStopped(Character, out playing);
    }
}
