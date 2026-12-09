using System.Collections.Generic;
using System.Linq;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.Models;
using Convai.Runtime.Components;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     <see cref="ConvaiPlayer.PlayerId" /> is the player's local identity. A rename, a reload and the
    ///     migration of IDs saved while an empty ID followed the name must all leave transcripts filed under
    ///     the same ID.
    /// </summary>
    [TestFixture]
    public sealed class PlayerIdentityTests
    {
        private readonly List<GameObject> _objects = new();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject value in _objects)
                Object.DestroyImmediate(value);
            _objects.Clear();
        }

        [Test]
        public void Rename_KeepsTheIdTranscriptsAreFiledUnder()
        {
            ConvaiPlayer player = CreatePlayer();
            player.Configure("Ada");
            string id = player.PlayerId;
            var hub = new FakeEventHub();
            var published = new List<PlayerTranscriptReceived>();
            hub.Subscribe<PlayerTranscriptReceived>(published.Add);
            var session = new PlayerSessionAdapter(player, hub);
            var input = new PlayerConversationInput(session, new RecordingUnityScheduler(), hub, TestLogger.Silent);

            input.HandleInterim("hello");
            player.SetRuntimeDisplayName("Bob");
            input.HandleInterim("hello again");
            player.Configure("Carol");
            input.HandleInterim("and again");

            List<PlayerTranscriptReceived> interims =
                published.Where(e => e.Phase == TranscriptionPhase.Interim).ToList();
            Assert.That(player.PlayerId, Is.EqualTo(id));
            Assert.That(session.PlayerId, Is.EqualTo(id));
            Assert.That(interims.Select(e => e.PlayerId), Is.EqualTo(new[] { id, id, id }));
            Assert.That(interims.Select(e => e.PlayerName), Is.EqualTo(new[] { "Ada", "Bob", "Carol" }));
        }

        [TestCase("Ada", "", "Ada", TestName = "EmptyId_TakesTheNameItUsedToFollow")]
        [TestCase("  Ada  ", "   ", "Ada", TestName = "BlankId_TakesTheTrimmedName")]
        [TestCase("", "", "Player", TestName = "EmptyIdAndName_TakesTheDefault")]
        [TestCase("Ada", "Ada", "Ada", TestName = "IdEqualToTheName_IsKept")]
        [TestCase("Ada", "account-7", "account-7", TestName = "ExplicitId_IsKept")]
        public void Reload_MigratesASavedIdOnce_AndARenameKeepsIt(string savedName, string savedId, string expectedId)
        {
            string saved = JsonUtility.ToJson(new SavedPlayer { _playerName = savedName, _playerId = savedId });
            ConvaiPlayer loaded = CreatePlayer();
            JsonUtility.FromJsonOverwrite(saved, loaded);

            Assert.That(loaded.PlayerId, Is.EqualTo(expectedId));

            loaded.Configure("Bob");
            loaded.SetRuntimeDisplayName("Carol");
            Assert.That(loaded.PlayerId, Is.EqualTo(expectedId), "A rename must not move the ID.");

            ConvaiPlayer reloaded = CreatePlayer();
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(loaded), reloaded);
            Assert.That(reloaded.PlayerId, Is.EqualTo(expectedId), "The migrated ID is what is saved.");
            Assert.That(reloaded.PlayerName, Is.EqualTo("Bob"));

            ConvaiPlayer loadedAgain = CreatePlayer();
            JsonUtility.FromJsonOverwrite(saved, loadedAgain);
            Assert.That(loadedAgain.PlayerId, Is.EqualTo(expectedId), "The migration is deterministic.");
        }

        [Test]
        public void Configure_WithAnId_ReplacesIt_AndWithoutOne_KeepsIt()
        {
            ConvaiPlayer player = CreatePlayer();

            player.Configure("Ada", " account-7 ");
            Assert.That(player.PlayerId, Is.EqualTo("account-7"));

            player.Configure("Bob");
            Assert.That(player.PlayerId, Is.EqualTo("account-7"));
            Assert.That(player.PlayerName, Is.EqualTo("Bob"));
        }

        private ConvaiPlayer CreatePlayer()
        {
            var value = new GameObject("Player");
            _objects.Add(value);
            return value.AddComponent<ConvaiPlayer>();
        }

        /// <summary>The two serialized identity fields of a saved <see cref="ConvaiPlayer" />.</summary>
        [System.Serializable]
        private sealed class SavedPlayer
        {
            public string _playerName;
            public string _playerId;
        }
    }
}
