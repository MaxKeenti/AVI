using System;
using Convai.Runtime.Room;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>A registered input control, so tests exercise the real room fan-out.</summary>
    internal sealed class RecordingPttController : IRoomPttController
    {
        private readonly ConvaiRoomManager _room;
        private readonly Func<ResolvedTurnTakingOptions, string, bool> _prepare;
        internal Action<string, bool> Routing;
        internal Action<string> Commit;
        public bool IsCapturingOrFinalizing { get; set; }

        private RecordingPttController(ConvaiRoomManager room,
            Func<ResolvedTurnTakingOptions, string, bool> prepare)
        {
            _room = room;
            _prepare = prepare;
        }

        internal static RecordingPttController Register(ConvaiRoomManager room,
            Func<ResolvedTurnTakingOptions, string, bool> prepare)
        {
            var controller = new RecordingPttController(room, prepare);
            room.PushToTalk.RegisterController(controller);
            return controller;
        }

        public bool PrepareForConversationInputModeTransition(ResolvedTurnTakingOptions policy, string reason) =>
            _prepare(policy, reason);
        public bool PrepareForConversationTargetRouting(string reason, bool preservesCurrentTurnBoundary)
        {
            Routing?.Invoke(reason, preservesCurrentTurnBoundary);
            return _prepare(_room.CurrentResolvedTurnTakingOptions, reason);
        }
        public bool PrepareForMicrophoneAllowedChange(ResolvedTurnTakingOptions policy, string reason) =>
            _prepare(policy, reason);
        public void CommitConversationTargetChange(string reason) => Commit?.Invoke(reason);
    }
}
