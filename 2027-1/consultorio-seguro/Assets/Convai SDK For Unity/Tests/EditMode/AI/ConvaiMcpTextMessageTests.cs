using Convai.Editor.AI;
using Convai.Runtime.Components;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Convai.Tests.EditMode.AI
{
    public sealed class ConvaiMcpTextMessageTests
    {
        private ConvaiMcpSceneFixture _scene;

        [SetUp]
        public void SetUp() => _scene = ConvaiMcpSceneFixture.Begin();

        [TearDown]
        public void TearDown() => _scene.End();

        [TestCase(null, "TEXT_REQUIRED")]
        [TestCase("", "TEXT_REQUIRED")]
        [TestCase(" \t\r\n", "TEXT_REQUIRED")]
        [TestCase("private-message\0", "INVALID_TEXT")]
        public void InvalidTextFailsWithoutEchoingInput(string text, string code)
        {
            JObject response = Send(text);
            AssertFailure(response, code);
            Assert.That(response.ToString(), Does.Not.Contain("private-message"));
        }

        [TestCase(0xD800)]
        [TestCase(0xDC00)]
        public void UnpairedSurrogateFailsWithoutEchoingInput(int codePoint)
        {
            // Attribute strings pass through UTF-8 metadata, which replaces lone surrogates.
            JObject response = Send("private-message" + (char)codePoint);
            AssertFailure(response, "INVALID_TEXT");
            Assert.That(response.ToString(), Does.Not.Contain("private-message"));
        }

        [Test]
        public void OverlongTextIsRejectedRatherThanTruncated()
        {
            AssertFailure(Send(new string('x', ConvaiMcpTools.MaxToolTextMessageLength + 1)), "TEXT_TOO_LONG");
            AssertFailure(Send(new string('x', ConvaiMcpTools.MaxToolTextMessageLength)), "INVALID_PLAYER");
        }

        [Test]
        public void ValidUnicodeAndWhitespaceReachTargetValidation() =>
            AssertFailure(Send("Hello \U0001F44B\nSecond line\twith tab"), "INVALID_PLAYER");

        [Test]
        public void NoPlayerOrAmbiguousPlayersNeverChooseAnArbitraryTarget()
        {
            AssertFailure(Send("Hello"), "INVALID_PLAYER");
            CreatePlayer();
            CreatePlayer();
            AssertFailure(Send("Hello"), "INVALID_PLAYER");
        }

        [Test]
        public void ExplicitTargetMustCarryAPlayer()
        {
            var target = new GameObject("Not a player");
            SceneManager.MoveGameObjectToScene(target, _scene.TestScene);
            AssertFailure(Send("Hello", ConvaiMcpEntityRef.ToToolId(target)), "INVALID_PLAYER");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DisabledPlayerIsNotUsable(bool disableGameObject)
        {
            ConvaiPlayer player = CreatePlayer();
            if (disableGameObject) player.gameObject.SetActive(false);
            else player.enabled = false;
            AssertFailure(Send("Hello", ConvaiMcpEntityRef.ToToolId(player)), "PLAYER_INACTIVE");
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void GameObjectAndComponentTargetsNeverSendInEditMode(bool useGameObject, bool dryRun)
        {
            ConvaiPlayer player = CreatePlayer();
            CreatePlayer(); // The explicit ID must resolve even when inference would be ambiguous.
            int submissions = 0;
            player.OnTextMessageSent += _ => submissions++;
            long id = useGameObject ? ConvaiMcpEntityRef.ToToolId(player.gameObject) : ConvaiMcpEntityRef.ToToolId(player);
            JObject response = Send("private-message", id, dryRun);
            AssertFailure(response, "PLAY_MODE_REQUIRED");
            Assert.That(submissions, Is.Zero);
            Assert.That(response.ToString(), Does.Not.Contain("private-message"));
        }

        [Test]
        public void UniquePlayerWithDefaultRequestDoesNotSend()
        {
            ConvaiPlayer player = CreatePlayer();
            int submissions = 0;
            player.OnTextMessageSent += _ => submissions++;
            var request = new ConvaiSendTextMessageRequest { Text = "Hello" };
            Assert.That(request.DryRun, Is.True);
            AssertFailure(JObject.FromObject(ConvaiMcpTools.SendTextMessage(request)), "PLAY_MODE_REQUIRED");
            Assert.That(submissions, Is.Zero);
        }

        private ConvaiPlayer CreatePlayer()
        {
            var host = new GameObject("Tool test player");
            SceneManager.MoveGameObjectToScene(host, _scene.TestScene);
            return host.AddComponent<ConvaiPlayer>();
        }

        private static JObject Send(string text, long playerId = 0, bool dryRun = true) =>
            JObject.FromObject(ConvaiMcpTools.SendTextMessage(new ConvaiSendTextMessageRequest
            {
                Text = text, PlayerInstanceId = playerId, DryRun = dryRun
            }));

        private static void AssertFailure(JObject response, string code)
        {
            Assert.That(response.Value<bool>("success"), Is.False);
            Assert.That(response["data"]?.Value<string>("code"), Is.EqualTo(code));
        }
    }
}
