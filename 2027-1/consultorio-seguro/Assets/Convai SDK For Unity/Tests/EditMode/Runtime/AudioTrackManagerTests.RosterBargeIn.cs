using System.Collections.Generic;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Room;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     In a multi-character room only the conversation target's actor stops when the player barges in; the others
    ///     keep talking, so only the target's audio fades.
    /// </summary>
    public partial class AudioTrackManagerTests
    {
        [Test]
        public void BargeInCoordinator_InARosterRoom_FadesOnlyTheConversationTarget()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStreams(
                new[] { "character-a", "character-b" },
                out Dictionary<string, TestPlaybackAudioStream> playbackStreams);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree,
                isInterruptTarget: characterId => characterId == "character-a");

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("character-a", "response-a-1"));
            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("character-b", "response-b-1"));

            Assert.IsTrue(coordinator.Duck(BargeInTrigger.ClientVoiceActivity));
            Assert.IsTrue(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));

            Assert.AreEqual(1, playbackStreams["character-a"].CommitCount);
            Assert.AreEqual(0, playbackStreams["character-b"].DuckCount);
            Assert.AreEqual(0, playbackStreams["character-b"].CommitCount);
        }

        [Test]
        public void BargeInCoordinator_WhenOnlyAnotherCharacterSpeaks_HasNothingToInterrupt()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStreams(
                new[] { "character-a", "character-b" },
                out Dictionary<string, TestPlaybackAudioStream> playbackStreams);
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree,
                isInterruptTarget: characterId => characterId == "character-a");

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("character-b", "response-b-1"));

            Assert.IsFalse(coordinator.HasActivePlayback);
            Assert.IsFalse(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));
            Assert.AreEqual(0, playbackStreams["character-b"].CommitCount);
        }

        [Test]
        public void BargeInCoordinator_WhenTheTargetMovesBetweenDuckAndCommit_RestoresTheDuckedCharacterOnce()
        {
            using AudioTrackManager manager = CreateManagerWithContinuouslyPlayingStreams(
                new[] { "character-a", "character-b" },
                out Dictionary<string, TestPlaybackAudioStream> playbackStreams);
            string target = "character-a";
            using var coordinator = new BargeInCoordinator(
                () => manager,
                () => ResolvedTurnTakingOptions.DefaultHandsFree,
                isInterruptTarget: characterId => characterId == target);

            coordinator.ObserveCharacterSpeech(
                CharacterSpeechStateChanged.StartedSpeaking("character-a", "response-a-1"));
            Assert.IsTrue(coordinator.Duck(BargeInTrigger.ClientVoiceActivity));

            target = "character-b";
            Assert.IsFalse(coordinator.Commit(BargeInTrigger.ServerVoiceActivity));

            Assert.AreEqual(0, playbackStreams["character-a"].CommitCount);
            Assert.AreEqual(1, playbackStreams["character-a"].RestoreCount);
            Assert.IsFalse(coordinator.IsDucked);
        }
    }
}
