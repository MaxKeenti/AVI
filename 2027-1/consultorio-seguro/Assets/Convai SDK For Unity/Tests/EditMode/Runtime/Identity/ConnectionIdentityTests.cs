using System;
using System.Collections.Generic;
using Convai.Runtime.Identity;
using Convai.Runtime.Room;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Runtime.Identity
{
    /// <summary>
    ///     The end-user identity a connect sends is resolved and checked once. These pin who names the end
    ///     user, what the service would refuse, and that nothing the caller still holds can change the
    ///     snapshot afterwards.
    /// </summary>
    [TestFixture]
    public sealed class ConnectionIdentityTests
    {
        private const string Absent = "<absent>";

        [TestCase("Ada", "Old", "Player", "Ada", TestName = "TypedName_WinsOverMetadataAndPlayer")]
        [TestCase(null, "Old", "Player", "Old", TestName = "MetadataName_WinsOverPlayerName")]
        [TestCase("  ", " Old ", "Player", "Old", TestName = "BlankTypedName_LeavesTheMetadataName")]
        [TestCase(null, Absent, " Player ", "Player", TestName = "PlayerName_NamesMetadataWithoutAName")]
        [TestCase(null, "  ", "Player", "Player", TestName = "PlayerName_ReplacesABlankMetadataName")]
        public void Name_FollowsTypedThenMetadataThenPlayer(
            string typedName, string metadataName, string playerName, string expected)
        {
            var metadata = new Dictionary<string, object> { ["tier"] = "gold" };
            if (metadataName != Absent) metadata["name"] = metadataName;

            ConnectionIdentity identity = ConnectionIdentity.Create("user-1", metadata, typedName, playerName);

            Assert.That(identity.Metadata["name"], Is.EqualTo(expected));
            Assert.That(identity.Metadata["tier"], Is.EqualTo("gold"));
        }

        [Test]
        public void NoNameAnywhere_SendsNoMetadata_AndABlankIdSendsNoId()
        {
            ConnectionIdentity identity = ConnectionIdentity.Create("   ", new Dictionary<string, object> { [" "] = 1 });

            Assert.That(identity.EndUserId, Is.Null);
            Assert.That(identity.Metadata, Is.Null);
        }

        [Test]
        public void TypedName_IsSentWithoutChangingTheCallersDictionary()
        {
            var metadata = new Dictionary<string, object> { ["name"] = "Old" };

            ConnectionIdentity identity = ConnectionIdentity.Create(" user-1 ", metadata, "  Ada  ");

            Assert.That(identity.EndUserId, Is.EqualTo("user-1"));
            Assert.That(identity.Metadata["name"], Is.EqualTo("Ada"));
            Assert.That(metadata["name"], Is.EqualTo("Old"));
        }

        [TestCase(ConnectionIdentity.MaxEndUserIdLength, true)]
        [TestCase(ConnectionIdentity.MaxEndUserIdLength + 1, false)]
        public void EndUserId_IsLimitedToWhatTheServiceStores(int length, bool accepted)
        {
            string id = new string('i', length);

            bool created = ConnectionIdentity.TryCreate(id, null, null, null, out ConnectionIdentity identity,
                out string error);

            Assert.That(created, Is.EqualTo(accepted));
            if (accepted)
            {
                Assert.That(identity.EndUserId, Is.EqualTo(id));
                return;
            }

            Assert.That(error, Does.Contain(ConnectionIdentity.MaxEndUserIdLength.ToString()));
            Assert.That(error, Does.Not.Contain(id), "A refusal must not repeat the identifier.");
        }

        [TestCase("typed")]
        [TestCase("metadata")]
        [TestCase("player")]
        public void Name_IsLimitedToWhatTheServiceStores_WhereverItComesFrom(string source)
        {
            string longest = new string('n', ConnectionIdentity.MaxNameLength);
            string tooLong = longest + "n";

            Assert.That(CreateNamed(source, longest, out _), Is.True);
            Assert.That(CreateNamed(source, tooLong, out string error), Is.False);
            Assert.That(error, Does.Contain(ConnectionIdentity.MaxNameLength.ToString()));
            Assert.That(error, Does.Not.Contain(tooLong));
        }

        [Test]
        public void InvalidMetadata_IsRefusedWithTheKeyButNotTheValue()
        {
            var cyclic = new Cyclic();
            cyclic.Self = cyclic;

            AssertRefused(new Dictionary<string, object> { ["name"] = 42 }, "'name' must be text");
            AssertRefused(new Dictionary<string, object> { ["loop"] = cyclic }, "'loop' cannot be sent as JSON");
            AssertRefused(new Dictionary<string, object> { ["tier"] = "gold", [" tier "] = "silver" },
                "two entries named 'tier'");

            // A typed name replaces a name the service would refuse.
            Assert.That(ConnectionIdentity.TryCreate("user-1", new Dictionary<string, object> { ["name"] = 42 },
                "Ada", null, out ConnectionIdentity identity, out _), Is.True);
            Assert.That(identity.Metadata["name"], Is.EqualTo("Ada"));
        }

        [Test]
        public void Snapshot_IsADeepReadOnlyCopy()
        {
            var nested = new Dictionary<string, object> { ["level"] = 7 };
            var tags = new List<string> { "a" };
            var metadata = new Dictionary<string, object>
            {
                ["name"] = "Ada", ["profile"] = nested, ["tags"] = tags, ["joined"] = "2026-10-23T10:00:00Z"
            };
            ConnectionIdentity identity = ConnectionIdentity.Create("user-1", metadata);
            string before = Newtonsoft.Json.JsonConvert.SerializeObject(identity.Metadata);

            metadata["name"] = "Mallory";
            metadata["extra"] = true;
            nested["level"] = 99;
            tags.Add("b");

            Assert.That(Newtonsoft.Json.JsonConvert.SerializeObject(identity.Metadata), Is.EqualTo(before));
            Assert.That(identity.Metadata["joined"], Is.EqualTo("2026-10-23T10:00:00Z"),
                "A date-like string stays the string the caller wrote.");
            Assert.Throws<NotSupportedException>(() =>
                ((IDictionary<string, object>)identity.Metadata).Add("late", 1));
        }

        [Test]
        public void EndUserNameOption_SurvivesClone()
        {
            Assert.That(new RoomSessionConnectOptions { EndUserName = "Ada" }.Clone().EndUserName, Is.EqualTo("Ada"));
        }

        private static bool CreateNamed(string source, string name, out string error) =>
            ConnectionIdentity.TryCreate(
                "user-1",
                source == "metadata" ? new Dictionary<string, object> { ["name"] = name } : null,
                source == "typed" ? name : null,
                source == "player" ? name : null,
                out _,
                out error);

        private static void AssertRefused(IReadOnlyDictionary<string, object> metadata, string expectedError)
        {
            Assert.That(ConnectionIdentity.TryCreate("user-1", metadata, null, "Player",
                out ConnectionIdentity identity, out string error), Is.False);
            Assert.That(identity, Is.Null);
            Assert.That(error, Does.Contain(expectedError));
        }

        private sealed class Cyclic
        {
            public Cyclic Self { get; set; }
        }
    }
}
