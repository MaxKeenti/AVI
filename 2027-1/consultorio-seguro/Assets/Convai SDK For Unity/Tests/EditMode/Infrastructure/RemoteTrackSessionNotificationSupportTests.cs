using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.Logging;
using Convai.Runtime.Networking.Participants;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using LogCategory = Convai.Domain.Logging.LogCategory;

namespace Convai.Tests.EditMode.Infrastructure
{
    [TestFixture]
    public class RemoteTrackSessionNotificationSupportTests
    {
        [Test]
        public void NotifyAudioTrackSubscribed_InvokesListenerAndLogsSuccess()
        {
            TestLogger logger = new();
            TestRemoteAudioTrack audioTrack = new();
            IRemoteAudioTrack notifiedTrack = null;
            string notifiedParticipantSid = null;
            string notifiedCharacterId = null;

            RemoteTrackSessionNotificationSupport.NotifyAudioTrackSubscribed(
                (track, participantSid, characterId) =>
                {
                    notifiedTrack = track;
                    notifiedParticipantSid = participantSid;
                    notifiedCharacterId = characterId;
                },
                audioTrack,
                "participant-1",
                "char-1",
                logger,
                "TestPublisher");

            Assert.That(notifiedTrack, Is.SameAs(audioTrack));
            Assert.That(notifiedParticipantSid, Is.EqualTo("participant-1"));
            Assert.That(notifiedCharacterId, Is.EqualTo("char-1"));
            Assert.That(logger.DebugMessages,
                Has.Some.Contains("Notified OnRemoteAudioTrackSubscribed: participant-1 (char-1)"));
            Assert.That(logger.Entries.Select(entry => entry.Source), Is.All.EqualTo("TestPublisher"));
            Assert.That(logger.Entries.Select(entry => entry.Category), Is.All.EqualTo(LogCategory.Audio));
        }

        [Test]
        public void NotifyAudioTrackUnsubscribed_InvokesListenerAndLogsSuccess()
        {
            TestLogger logger = new();
            string notifiedParticipantSid = null;
            string notifiedCharacterId = null;

            RemoteTrackSessionNotificationSupport.NotifyAudioTrackUnsubscribed(
                (participantSid, characterId) =>
                {
                    notifiedParticipantSid = participantSid;
                    notifiedCharacterId = characterId;
                },
                "participant-2",
                "char-2",
                logger,
                "TestPublisher");

            Assert.That(notifiedParticipantSid, Is.EqualTo("participant-2"));
            Assert.That(notifiedCharacterId, Is.EqualTo("char-2"));
            Assert.That(logger.DebugMessages,
                Has.Some.Contains("Notified OnRemoteAudioTrackUnsubscribed: participant-2 (char-2)"));
            Assert.That(logger.Entries.Select(entry => entry.Source), Is.All.EqualTo("TestPublisher"));
            Assert.That(logger.Entries.Select(entry => entry.Category), Is.All.EqualTo(LogCategory.Audio));
        }

        [Test]
        public void NotifyAudioTrackSubscribed_WhenTrackMissing_LogsNoOp()
        {
            TestLogger logger = new();

            RemoteTrackSessionNotificationSupport.NotifyAudioTrackSubscribed(
                (_, _, _) => Assert.Fail("Listener should not be invoked when track is unavailable."),
                null,
                "participant-3",
                "char-3",
                logger,
                "TestPublisher");

            Assert.That(logger.DebugMessages,
                Has.Some.Contains(
                    "Remote audio track unavailable; skipping OnRemoteAudioTrackSubscribed notification for participant: participant-3."));
            Assert.That(logger.Entries.Select(entry => entry.Source), Is.All.EqualTo("TestPublisher"));
            Assert.That(logger.Entries.Select(entry => entry.Category), Is.All.EqualTo(LogCategory.Audio));
        }

        [Test]
        public void NotifyAudioTrackUnsubscribed_WhenNoListenersRegistered_LogsNoOp()
        {
            TestLogger logger = new();

            RemoteTrackSessionNotificationSupport.NotifyAudioTrackUnsubscribed(
                null,
                "participant-4",
                "char-4",
                logger,
                "TestPublisher");

            Assert.That(logger.DebugMessages,
                Has.Some.Contains(
                    "No listeners registered; skipping OnRemoteAudioTrackUnsubscribed notification."));
            Assert.That(logger.Entries.Select(entry => entry.Source), Is.All.EqualTo("TestPublisher"));
            Assert.That(logger.Entries.Select(entry => entry.Category), Is.All.EqualTo(LogCategory.Audio));
        }

        [Test]
        public void NotifyAudioTrackSubscribed_WhenDispatchReturnsFalse_LogsFailure()
        {
            TestLogger logger = new();

            RemoteTrackSessionNotificationSupport.NotifyAudioTrackSubscribed(
                (_, _, _) => Assert.Fail("Listener should not run when dispatch fails."),
                new TestRemoteAudioTrack(),
                "participant-5",
                "char-5",
                logger,
                "TestPublisher",
                _ => false);

            Assert.That(logger.DebugMessages,
                Has.Some.Contains("Failed to dispatch OnRemoteAudioTrackSubscribed notification."));
            Assert.That(logger.Entries.Select(entry => entry.Source), Is.All.EqualTo("TestPublisher"));
            Assert.That(logger.Entries.Select(entry => entry.Category), Is.All.EqualTo(LogCategory.Audio));
        }

        private sealed class TestRemoteAudioTrack : IRemoteAudioTrack
        {
            public string Sid => "track-1";
            public string Name => "Remote Audio";
            public TrackKind Kind => TrackKind.Audio;
            public bool IsMuted => false;
            public IRemoteParticipant Participant => null;
            public bool IsSubscribed => true;
#pragma warning disable CS0067
            public event Action<bool> MuteChanged;
#pragma warning restore CS0067
        }
    }
}
