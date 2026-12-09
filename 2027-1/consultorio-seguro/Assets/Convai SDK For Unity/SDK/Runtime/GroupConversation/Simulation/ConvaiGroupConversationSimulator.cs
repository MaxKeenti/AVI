using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Logging;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using Convai.Shared.Compatibility;
using UnityEngine;

namespace Convai.Runtime.GroupConversation.Simulation
{
    /// <summary>
    ///     Rehearses a group conversation in Play Mode with no backend. A simulated server answers the scene's
    ///     <see cref="ConvaiGroupConversation" /> with the same room events the real one sends, so its events, the
    ///     characters' head-turns and the debug overlay behave as they would live.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         It runs only in the Editor and development builds, and only while the room has no live connection or
    ///         conversation; it turns itself off when the room connects. In a release build it does nothing. Its
    ///         session is the room's group conversation while it runs. The characters do not speak: lines are canned
    ///         text, and the push-to-talk key (the Convai Manager's, T by default) presses for the character a live
    ///         press would address, else the first member.
    ///     </para>
    ///     <para>
    ///         The roster is the characters the Convai Manager would connect, else every active character; it must
    ///         be 2 to 4, each with its own Character ID. The simulator uses synthetic membership ids distinct from character ids.
    ///     </para>
    /// </remarks>
    [DisallowMultipleComponent]
    [AddComponentMenu("Convai/Group Conversation Simulator")]
    public sealed class ConvaiGroupConversationSimulator : MonoBehaviour
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        , IInjectable<IConvaiSceneServices>
#endif
    {
        private const string LogPrefix = "[Convai Group Conversation Simulator]";

#if !UNITY_EDITOR && !DEVELOPMENT_BUILD
        private void OnEnable()
        {
            ConvaiLogger.Warning($"{LogPrefix} Runs only in the Editor and development builds.", LogCategory.SDK);
            enabled = false;
        }
#else
        private const string RoomSessionId = "simulated-room";

        // What the session sent, read by the simulated server in Update, as though it crossed the network.
        private readonly Queue<RTVISendMessageBase> _outbound = new();
        private ConvaiPushToTalkInputReader _pushToTalkReader;
        private GroupConversationSession _session;
        private SimulatedGroupConversationServer _server;
        private bool _pushToTalkHeld;
        private ConvaiManager _manager;
        private ConvaiRoomManager _attachedRoom;

        private void OnEnable() => ConvaiSceneComponents.Register(this);

        private void OnDisable()
        {
            ConvaiSceneComponents.Unregister(this);
            StopSimulation();
        }

        void IInjectable<IConvaiSceneServices>.InjectDependencies(IConvaiSceneServices services) =>
            _manager = services.Manager;

        private void Update()
        {
            // A reconnecting room is not connected, but its conversation still lives; the simulator must not take
            // the component from it. A connect also takes back the room the simulator attached to.
            ConvaiManager manager = _manager;
            ConvaiRoomManager room = manager != null ? manager.RoomManager : null;
            GroupConversationSession roomSession = room != null ? room.GroupConversationSession : null;
            bool released = _attachedRoom != null && !ReferenceEquals(_attachedRoom.GroupConversationSession, _session);
            if (released || (room != null && (room.IsConnected ||
                                              (roomSession != null && !ReferenceEquals(roomSession, _session)))))
            {
                ConvaiLogger.Info($"{LogPrefix} The room has a live connection, so the simulation stops.",
                    LogCategory.SDK);
                enabled = false;
                return;
            }

            if (_session == null && !TryStartSimulation())
            {
                enabled = false;
                return;
            }

            // The component lets go of the session while it is disabled; follow it back when it returns.
            ConvaiGroupConversation conversation = ConvaiGroupConversation.Active;
            if (conversation != null && conversation.Session == null) conversation.AttachSession(_session);

            ReadPushToTalk(manager);
            while (_outbound.Count > 0) _server.Receive(_outbound.Dequeue());
            _server.Tick();
            _session.Tick();
        }

        private bool TryStartSimulation()
        {
            ConvaiGroupConversation conversation = ConvaiGroupConversation.Active;
            if (conversation == null)
            {
                ConvaiLogger.Warning($"{LogPrefix} Add an enabled Convai Group Conversation to the scene first.",
                    LogCategory.SDK);
                return false;
            }

            List<ConvaiCharacter> roster = ResolveRoster();
            if (roster.Count < GroupConversationLimits.MinCharacters || roster.Count > GroupConversationLimits.MaxCharacters)
            {
                ConvaiLogger.Warning($"{LogPrefix} A group conversation needs 2 to 4 active characters; found " +
                                     $"{roster.Count}.", LogCategory.SDK);
                return false;
            }

            var members = new List<GroupMember>(roster.Count);
            var named = new (string MembershipId, string Name)[roster.Count];
            for (int i = 0; i < roster.Count; i++)
            {
                ConvaiCharacter character = roster[i];
                string id = character.CharacterId;
                if (string.IsNullOrEmpty(id) || members.Exists(member => member.CharacterId == id))
                {
                    ConvaiLogger.Warning($"{LogPrefix} '{character.name}' needs a Character ID no other character " +
                                         "in the conversation uses.", LogCategory.SDK);
                    return false;
                }

                string membershipId = $"sim-member-{i + 1}";
                members.Add(new GroupMember(membershipId, id, character));
                string displayName = character.CharacterName;
                named[i] = (membershipId, string.IsNullOrWhiteSpace(displayName) ? character.name : displayName);
            }

            // The same request a live connect sends, so topics, starters and overrides match.
            GroupConversationConnectRequest request =
                ((IGroupConversationConnectSource)conversation).BuildConnectRequest(roster, out string error);
            if (request == null)
            {
                ConvaiLogger.Warning($"{LogPrefix} {error ?? "The group conversation is not set up."}", LogCategory.SDK);
                return false;
            }

            // Connect topics use character ids; the server resolves them to memberships before use.
            if (request.Scene?.Topics != null)
                foreach (GroupConversationTopic topic in request.Scene.Topics)
                    if (topic != null && !string.IsNullOrEmpty(topic.StarterCharacterId))
                    {
                        GroupMember starter = members.Find(member => member.CharacterId == topic.StarterCharacterId);
                        topic.StarterCharacterId = starter.MembershipId;
                    }

            Func<double> clock = () => Time.unscaledTimeAsDouble;
            var hub = new EventHub(UnityScheduler.Instance);
            _server = new SimulatedGroupConversationServer(RoomSessionId, named, request,
                evt => hub.Publish(evt), clock, answer => hub.Publish(answer));
            _session = new GroupConversationSession(RoomSessionId, members, new QueueSender(_outbound),
                new SilentAudio(), hub, ConvaiLogger.Instance, clock);
            // The component follows the room's session; a rehearsal scene with no manager has no room to attach to.
            ConvaiRoomManager room = _manager != null ? _manager.RoomManager : null;
            if (room != null && room.TryAttachSimulatedGroupConversationSession(_session)) _attachedRoom = room;
            if (conversation.Session == null) conversation.AttachSession(_session);

            // Nobody joins a room here, so every member is ready at once and client-ready goes out now.
            foreach (GroupMember member in members) _session.NotifyMemberReady(member.MembershipId);
            ConvaiLogger.Info($"{LogPrefix} Simulating a group conversation of {members.Count} characters. Hold " +
                              "the push-to-talk key to join in.", LogCategory.SDK);
            return true;
        }

        private void StopSimulation()
        {
            _pushToTalkHeld = false;
            if (_session == null) return;

            ConvaiGroupConversation conversation = ConvaiGroupConversation.Active;
            // Forward each open line's end before the component unsubscribes from this session.
            _session.Dispose();
            if (_attachedRoom != null) _attachedRoom.DetachSimulatedGroupConversationSession(_session);
            _attachedRoom = null;
            if (conversation != null && ReferenceEquals(conversation.Session, _session)) conversation.AttachSession(null);
            _session = null;
            _server = null;
            _outbound.Clear();
        }

        // The characters the manager would connect; without a manager, every active one.
        private List<ConvaiCharacter> ResolveRoster()
        {
            if (_manager != null) return _manager.ResolveNextConnectionRoster();

            // A rehearsal scene can have no manager, and so no agent registry, which is why this searches the scene.
            var roster = new List<ConvaiCharacter>();
            foreach (ConvaiCharacter character in ConvaiObjectFind.All<ConvaiCharacter>(FindObjectsInactive.Exclude))
                if (character.isActiveAndEnabled)
                    roster.Add(character);
            // The scene query has no order; the speaking order should not change from run to run.
            roster.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            return roster;
        }

        // Presses the session directly: the room's push-to-talk needs a transport and a microphone.
        private void ReadPushToTalk(ConvaiManager manager)
        {
            _pushToTalkReader ??= new ConvaiPushToTalkInputReader(ConvaiInputSystem.IsKeyHeld);
            bool held = _pushToTalkReader.IsHeld(manager != null ? manager.PushToTalkKey : KeyCode.T);
            if (held == _pushToTalkHeld) return;

            _pushToTalkHeld = held;
            if (!held)
            {
                _session.EndPress();
                return;
            }

            _session.BeginPress(ResolvePressMembership(manager));
        }

        // The character a live press addresses, else the first member.
        internal string ResolvePressMembership(ConvaiManager manager)
        {
            ConvaiCharacter addressed = manager != null ? manager.AddressedCharacter : null;
            return addressed != null &&
                   _session.TryGetMembershipIdByCharacterId(addressed.CharacterId, out string membershipId)
                ? membershipId
                : _session.Members[0].MembershipId;
        }

        private sealed class QueueSender : IGroupConversationSender
        {
            private readonly Queue<RTVISendMessageBase> _queue;

            public QueueSender(Queue<RTVISendMessageBase> queue) => _queue = queue;

            public Task SendAsync(RTVISendMessageBase message, CancellationToken ct = default)
            {
                _queue.Enqueue(message);
                return Task.CompletedTask;
            }
        }

        // No character audio plays in a simulation, so there is nothing to silence.
        private sealed class SilentAudio : IGroupConversationAudio
        {
            public void Silence(string characterId)
            {
            }

            public void Unsilence(string characterId)
            {
            }
        }
#endif
    }
}
