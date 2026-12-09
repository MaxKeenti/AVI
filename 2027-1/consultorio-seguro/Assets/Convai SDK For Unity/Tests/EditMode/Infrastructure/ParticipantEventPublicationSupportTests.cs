using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.DomainEvents.Participant;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Networking.Participants;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    [TestFixture]
    public class ParticipantEventPublicationSupportTests
    {
        [Test]
        public void PublishConnected_PublishesParticipantConnectedEvent()
        {
            FakeEventHub eventHub = new(recordPublished: true);
            TestLogger logger = new();
            ParticipantInfo participant = ParticipantInfo.ForCharacter("participant-1", "char-1", "Guide");

            ParticipantEventPublicationSupport.PublishConnected(eventHub, logger, participant, "TestPublisher");

            Assert.That(eventHub.Published<ParticipantConnected>().Single().Participant, Is.EqualTo(participant));
            Assert.That(logger.DebugMessages,
                Has.Some.Contains("Published ParticipantConnected via EventHub: Guide (participant-1)"));
            Assert.That(logger.Entries.Select(entry => entry.Source), Is.All.EqualTo("TestPublisher"));
            Assert.That(logger.Entries.Select(entry => entry.Category), Is.All.EqualTo(LogCategory.Transport));
        }

        [Test]
        public void PublishDisconnected_PublishesParticipantDisconnectedEvent()
        {
            FakeEventHub eventHub = new(recordPublished: true);
            TestLogger logger = new();
            ParticipantInfo participant = ParticipantInfo.ForCharacter("participant-2", "char-2", "Helper");

            ParticipantEventPublicationSupport.PublishDisconnected(eventHub, logger, participant, "TestPublisher");

            Assert.That(eventHub.Published<ParticipantDisconnected>().Single().Participant, Is.EqualTo(participant));
            Assert.That(logger.DebugMessages,
                Has.Some.Contains("Published ParticipantDisconnected via EventHub: Helper (participant-2)"));
            Assert.That(logger.Entries.Select(entry => entry.Source), Is.All.EqualTo("TestPublisher"));
            Assert.That(logger.Entries.Select(entry => entry.Category), Is.All.EqualTo(LogCategory.Transport));
        }

        [Test]
        public void PublishConnected_WhenEventHubUnavailable_LogsSkip()
        {
            TestLogger logger = new();
            ParticipantInfo participant = ParticipantInfo.ForCharacter("participant-3", "char-3", "MissingHub");

            Assert.DoesNotThrow(() =>
                ParticipantEventPublicationSupport.PublishConnected(null, logger, participant, "TestPublisher"));

            Assert.That(logger.DebugMessages,
                Has.Some.Contains("EventHub unavailable; skipping ParticipantConnected event."));
            Assert.That(logger.Entries.Select(entry => entry.Source), Is.All.EqualTo("TestPublisher"));
            Assert.That(logger.Entries.Select(entry => entry.Category), Is.All.EqualTo(LogCategory.Transport));
        }

        [Test]
        public void PublishDisconnected_WhenPublishThrows_LogsFailure()
        {
            ThrowingEventHub eventHub = new(new InvalidOperationException("boom"));
            TestLogger logger = new();
            ParticipantInfo participant = ParticipantInfo.ForCharacter("participant-4", "char-4", "Thrower");

            Assert.DoesNotThrow(() =>
                ParticipantEventPublicationSupport.PublishDisconnected(eventHub, logger, participant, "TestPublisher"));

            Assert.That(logger.DebugMessages,
                Has.Some.Contains("Failed to publish ParticipantDisconnected event: boom"));
            Assert.That(logger.Entries.Select(entry => entry.Source), Is.All.EqualTo("TestPublisher"));
            Assert.That(logger.Entries.Select(entry => entry.Category), Is.All.EqualTo(LogCategory.Transport));
        }

        private sealed class ThrowingEventHub : IEventHub
        {
            private readonly Exception _exception;

            public ThrowingEventHub(Exception exception) => _exception = exception;

            public SubscriptionToken Subscribe<TEvent>(Action<TEvent> handler,
                EventDeliveryPolicy deliveryPolicy = EventDeliveryPolicy.MainThread) where TEvent : notnull =>
                throw new NotSupportedException();

            public void Publish<TEvent>(TEvent @event) where TEvent : notnull => throw _exception;
            public void Unsubscribe(SubscriptionToken token) { }
        }
    }
}