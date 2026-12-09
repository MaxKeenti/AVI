using System.Linq;
using Convai.Editor.AI;
using Convai.Runtime.Components;
using Convai.Runtime.Room;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.AI
{
    /// <summary>
    ///     Diagnosis tools say whether the player has a name and an id, not what they are: in Play Mode both
    ///     can come from the player's account, and tool results end up in chat transcripts.
    /// </summary>
    public sealed class ConvaiMcpPrivacyTests
    {
        private const string PlayerName = "SENTINEL-PLAYER-NAME";
        private const string PlayerId = "SENTINEL-PLAYER-ID";
        private ConvaiMcpSceneFixture _sceneFixture;

        [SetUp]
        public void SetUp() => _sceneFixture = ConvaiMcpSceneFixture.Begin();

        [TearDown]
        public void TearDown() => _sceneFixture.End();

        [Test]
        public void DiagnoseConversationAndInspectScene_ReportThePlayersNameAndIdOnlyAsPresent()
        {
            GameObject managerObject = new("[Convai Manager]");
            managerObject.AddComponent<ConvaiManager>();
            managerObject.AddComponent<ConvaiRoomManager>();
            new GameObject("Player").AddComponent<ConvaiPlayer>().Configure(PlayerName, PlayerId);

            JObject diagnosis = JObject.FromObject(
                ConvaiMcpTools.DiagnoseConversation(new ConvaiDiagnoseConversationRequest()));
            JObject inspection = JObject.FromObject(ConvaiMcpTools.InspectScene(new ConvaiSceneInspectionRequest()));

            string text = diagnosis.ToString() + inspection.ToString();
            Assert.That(text, Does.Not.Contain(PlayerName).And.Not.Contain(PlayerId));
            Assert.That(diagnosis.SelectTokens("$..hasPlayerName").Select(token => (bool)token), Is.EqualTo(new[] { true }));
            Assert.That(diagnosis.SelectTokens("$..hasPlayerId").Select(token => (bool)token), Is.EqualTo(new[] { true }));
            Assert.That(inspection.SelectTokens("$..hasPlayerName").Select(token => (bool)token), Is.EqualTo(new[] { true }));
        }
    }
}
