using System.Collections.Generic;
using System.Reflection;
using Convai.CoreApi;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Room;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.GroupConversation
{
    /// <summary>
    ///     A group conversation hears the player only through push-to-talk, so the room refuses typed text with a
    ///     reason a chat field can show.
    /// </summary>
    public class ConvaiPlayerGroupConversationTests
    {
        private readonly List<GameObject> _spawned = new();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in _spawned)
                if (go != null)
                    Object.DestroyImmediate(go);
            _spawned.Clear();
        }

        [Test]
        public void TrySendTextMessage_InAGroupConversationRoom_IsRefusedWithThePushToTalkReason()
        {
            ConvaiRoomManager room = Spawn("PlayerGroupTests_Room").AddComponent<ConvaiRoomManager>();
            ConvaiPlayer player = Spawn("PlayerGroupTests_Player").AddComponent<ConvaiPlayer>();
            player.InjectDependencies(new ConvaiPlayerDependencies(sendText: room.TrySendText));
            var sent = new List<string>();
            player.OnTextMessageSent += sent.Add;
            SetActiveGroupConversationRequest(room, new GroupConversationConnectRequest());

            Assert.IsFalse(player.TrySendTextMessage("where is valve 2?", out string reason));
            Assert.AreEqual("typed text is not available in a group conversation; use push-to-talk.", reason);
            Assert.That(sent, Is.Empty);
        }

        private GameObject Spawn(string name)
        {
            var go = new GameObject(name);
            _spawned.Add(go);
            return go;
        }

        // What a group-mode connect records.
        private static void SetActiveGroupConversationRequest(ConvaiRoomManager room,
            GroupConversationConnectRequest request) =>
            room.ConnectionRuntime.ActiveGroupConversationRequest = request;
    }
}
