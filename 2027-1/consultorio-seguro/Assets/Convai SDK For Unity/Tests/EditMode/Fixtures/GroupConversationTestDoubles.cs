using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Components;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>
    ///     Captures what a session sends. Given a shared log, it records each send there as <c>send:{type}</c>, so the
    ///     order of sends against local silencing is visible.
    /// </summary>
    internal sealed class RecordingGroupSender : IGroupConversationSender
    {
        private readonly List<string> _log;

        public RecordingGroupSender(List<string> log = null) => _log = log;

        public List<RTVISendMessageBase> Messages { get; } = new();
        public IEnumerable<string> Types => Messages.Select(m => m.Type);

        /// <summary>How many of the next sends fail, as a dropped transport would.</summary>
        public int FailuresLeft { get; set; }

        public Task SendAsync(RTVISendMessageBase message, CancellationToken ct = default)
        {
            _log?.Add("send:" + message.Type);
            Messages.Add(message);
            if (FailuresLeft <= 0) return Task.CompletedTask;

            FailuresLeft--;
            return Task.FromException(new InvalidOperationException("transport down"));
        }
    }

    /// <summary>Records local silencing as <c>silence:{id}</c> and <c>unsilence:{id}</c>, in a shared log when given.</summary>
    internal sealed class RecordingGroupAudio : IGroupConversationAudio
    {
        public RecordingGroupAudio(List<string> log = null) => Calls = log ?? new List<string>();

        public List<string> Calls { get; }

        public void Silence(string characterId) => Calls.Add("silence:" + characterId);
        public void Unsilence(string characterId) => Calls.Add("unsilence:" + characterId);
    }

    /// <summary>
    ///     The scene's manager and room, for Edit Mode, which runs no <c>Awake</c>: the manager is made
    ///     <c>ConvaiManager.ActiveManager</c>, through which <c>ConvaiCharacter.ActiveGroupConversation</c> finds the
    ///     room's session. Disposing clears <c>ActiveManager</c> and destroys what the scope created.
    /// </summary>
    internal sealed class ActiveRoomScope : IDisposable
    {
        private readonly GameObject _host;

        public ActiveRoomScope(ConvaiRoomManager room = null)
        {
            _host = new GameObject("ActiveRoomScope_Manager");
            Room = room != null ? room : _host.AddComponent<ConvaiRoomManager>();
            Manager = _host.AddComponent<ConvaiManager>();
            typeof(ConvaiManager).GetField("_roomManager", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(Manager, Room);
            SetActiveManager(Manager);
        }

        public ConvaiManager Manager { get; }
        public ConvaiRoomManager Room { get; }

        /// <summary>Attaches an offline session through the same lifecycle as the simulator; null detaches it.</summary>
        public void SetGroupConversationSession(GroupConversationSession session)
        {
            if (ReferenceEquals(Room.GroupConversationSession, session)) return;
            if (Room.GroupConversationSession != null)
                Room.DetachSimulatedGroupConversationSession(Room.GroupConversationSession);
            if (session != null && !Room.TryAttachSimulatedGroupConversationSession(session))
                throw new InvalidOperationException("The fixture requires an offline room with no live group session.");
            if (!ReferenceEquals(Room.GroupConversationSession, session))
                throw new InvalidOperationException("The fixture cannot detach a live group session.");
        }

        public void Dispose()
        {
            if (ConvaiManager.ActiveManager == Manager) SetActiveManager(null);
            Object.DestroyImmediate(_host);
        }

        private static void SetActiveManager(ConvaiManager manager) =>
            typeof(ConvaiManager).GetProperty(nameof(ConvaiManager.ActiveManager))!.SetValue(null, manager);
    }
}
