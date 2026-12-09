using System.Collections.Generic;
using System.Linq;
using Convai.Domain.EventSystem;
using Convai.Runtime;
using Convai.Runtime.Components;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Logging;
using Convai.Runtime.SceneMetadata;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.GroupConversation
{
    /// <summary>
    ///     What a world object logs when the group conversation does not take its scene-event: the status and the
    ///     reason code, and nothing before the conversation starts, since the session has already said so.
    /// </summary>
    public class ObjectMetadataSceneEventLogTests
    {
        private readonly List<GameObject> _spawned = new();
        private GroupConversationSession _session;
        private ActiveRoomScope _room;
        private TestLogSink _sink;

        [SetUp]
        public void SetUp()
        {
            var member = new GameObject("ObjectMetadataSceneEventLogTests_Elena");
            _spawned.Add(member);
            ConvaiCharacter elena = member.AddComponent<ConvaiCharacter>();
            elena.Configure("char-elena", "Elena");
            _session = new GroupConversationSession("room-1", new[] { new GroupMember("m-elena", "char-elena", elena) },
                new RecordingGroupSender(), new RecordingGroupAudio(), new EventHub(new ImmediateUnityScheduler()));

            _room = new ActiveRoomScope();
            _room.SetGroupConversationSession(_session);

            _sink = new TestLogSink();
            ConvaiLogger.RegisterSink(_sink);
        }

        [TearDown]
        public void TearDown()
        {
            ConvaiLogger.UnregisterSink(_sink);
            _room.Dispose();
            _session.Dispose();
            foreach (GameObject go in _spawned)
                if (go != null) Object.DestroyImmediate(go);
            _spawned.Clear();
        }

        [Test]
        public void SceneEventBeforeTheConversationStarted_IsNotLoggedAgain()
        {
            RingAlarm();

            Assert.That(MetadataWarnings(), Is.Empty, "the session has already warned that it is still starting");
        }

        [Test]
        public void SceneEventThatWasNotTaken_LogsItsStatusAndReason()
        {
            _session.Dispose();

            RingAlarm();

            Assert.That(MetadataWarnings().Single(),
                Does.Contain("[ConvaiWorldObject] scene-event NotConnected: session_closed"));
        }

        private List<string> MetadataWarnings() =>
            _sink.Entries.Select(entry => entry.Message).Where(message => message.Contains("[ConvaiWorldObject]"))
                .ToList();

        private void RingAlarm()
        {
            var go = new GameObject("ObjectMetadataSceneEventLogTests_Alarm");
            _spawned.Add(go);
            ConvaiWorldObject metadata = go.AddComponent<ConvaiWorldObject>();
            metadata.ObjectName = "Alarm";
            metadata.SetTrackedPropertyValue("state", "ringing", ConvaiRespondMode.MustRespond, new MockAgentRegistry());
        }
    }
}
