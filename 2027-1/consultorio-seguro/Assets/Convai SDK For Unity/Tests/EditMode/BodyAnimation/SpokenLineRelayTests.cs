using System;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Modules.BodyAnimation.Core.Lifecycle;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.BodyAnimation
{
    /// <summary>
    ///     Coverage for <see cref="SpokenLineRelay" />, extracted from
    ///     <see cref="ConvaiBodyAnimationController" />'s spoken-line feed: its one subscription
    ///     (<see cref="ConvaiCharacter.OnSpokenLine" />, fed by routed <see cref="CharacterSpokenLine" />
    ///     events), the pending slot, and the identity filter.
    /// </summary>
    public sealed class SpokenLineRelayTests
    {
        private static ConvaiCharacter CreateCharacter(out GameObject root, IEventHub hub, string characterId)
        {
            root = new GameObject("SpokenLineRelayTestCharacter");
            var character = root.AddComponent<ConvaiCharacter>();
            character.Configure(characterId, "Npc");
            var registry = new MockAgentRegistry();
            registry.SetParticipantId(characterId, "participant-1");
            character.InjectDependencies(new ConvaiCharacterDependencies(
                hub,
                new MockRoomConnectionService(),
                new MockRoomAudioService(),
                registry,
                new TestLogger()));
            return character;
        }

        private static EventHub CreateHub() => new(new ImmediateUnityScheduler());

        private static CharacterSpokenLine Line(string text, string participantId = "participant-1",
            string characterId = "char-1") =>
            CharacterSpokenLine.Create(participantId, text, characterId: characterId);

        [Test]
        public void TryConsumePending_NothingQueued_ReturnsFalse()
        {
            var relay = new SpokenLineRelay();
            Assert.IsFalse(relay.TryConsumePending(out string text));
            Assert.IsNull(text);
        }

        [Test]
        public void SpokenLine_IsConsumedOnce()
        {
            EventHub hub = CreateHub();
            ConvaiCharacter character = CreateCharacter(out GameObject root, hub, "char-1");
            var relay = new SpokenLineRelay();
            try
            {
                relay.SetCharacter(character);
                relay.Attach();

                hub.Publish(Line("hello there"));

                Assert.IsTrue(relay.TryConsumePending(out string text));
                Assert.AreEqual("hello there", text);

                // Single slot: a second consume finds nothing.
                Assert.IsFalse(relay.TryConsumePending(out string second));
                Assert.IsNull(second);
            }
            finally
            {
                relay.Detach();
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void AttachTwice_SubscribesOnce()
        {
            EventHub hub = CreateHub();
            ConvaiCharacter character = CreateCharacter(out GameObject root, hub, "char-1");
            var relay = new SpokenLineRelay();
            try
            {
                relay.SetCharacter(character);
                relay.Attach();
                relay.Attach();
                relay.Detach();

                hub.Publish(Line("after one detach"));

                Assert.IsFalse(relay.TryConsumePending(out _),
                    "A second Attach must not add a second subscription that outlives Detach.");
            }
            finally
            {
                relay.Detach();
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void SpokenLine_KeyedByCharacterId_IsQueued()
        {
            EventHub hub = CreateHub();
            ConvaiCharacter character = CreateCharacter(out GameObject root, hub, "char-1");
            var relay = new SpokenLineRelay();
            try
            {
                relay.SetCharacter(character);
                relay.Attach();

                hub.Publish(Line("from the hub", participantId: "unbound-participant"));

                Assert.IsTrue(relay.TryConsumePending(out string text));
                Assert.AreEqual("from the hub", text);
            }
            finally
            {
                relay.Detach();
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ReplyText_IsNotQueuedForCoSpeech()
        {
            EventHub hub = CreateHub();
            ConvaiCharacter character = CreateCharacter(out GameObject root, hub, "char-1");
            var relay = new SpokenLineRelay();
            try
            {
                relay.SetCharacter(character);
                relay.Attach();

                hub.Publish(CharacterTranscriptReceived.Create("char-1", "Display", "streamed reply text", true));

                Assert.IsFalse(relay.TryConsumePending(out _),
                    "Reply text runs ahead of the voice; only spoken lines drive gestures and co-speech timing.");
            }
            finally
            {
                relay.Detach();
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void AnotherCharactersLine_IsIgnored()
        {
            EventHub hub = CreateHub();
            ConvaiCharacter character = CreateCharacter(out GameObject root, hub, "char-1");
            var relay = new SpokenLineRelay();
            try
            {
                relay.SetCharacter(character);
                relay.Attach();

                hub.Publish(Line("not mine", "participant-2", "some-other-character"));

                Assert.IsFalse(relay.TryConsumePending(out _));
            }
            finally
            {
                relay.Detach();
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void Detach_ClearsPendingAndStopsFurtherQueuing()
        {
            EventHub hub = CreateHub();
            ConvaiCharacter character = CreateCharacter(out GameObject root, hub, "char-1");
            var relay = new SpokenLineRelay();
            try
            {
                relay.SetCharacter(character);
                relay.Attach();
                hub.Publish(Line("about to be dropped"));

                relay.Detach();

                Assert.IsFalse(relay.TryConsumePending(out _),
                    "Detach must drop any not-yet-consumed pending line.");

                // The character event is unsubscribed — a line after detach must not queue.
                hub.Publish(Line("after detach"));
                Assert.IsFalse(relay.TryConsumePending(out _));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void SetCharacter_RecordsCharacter_WithoutSubscribing()
        {
            EventHub hub = CreateHub();
            ConvaiCharacter character = CreateCharacter(out GameObject root, hub, "char-1");
            var relay = new SpokenLineRelay();
            try
            {
                relay.SetCharacter(character);

                Assert.AreSame(character, relay.Character);

                // Not yet attached — the character event must not be wired up.
                hub.Publish(Line("too early"));
                Assert.IsFalse(relay.TryConsumePending(out _));
            }
            finally
            {
                relay.Detach();
                Object.DestroyImmediate(root);
            }
        }
    }
}
