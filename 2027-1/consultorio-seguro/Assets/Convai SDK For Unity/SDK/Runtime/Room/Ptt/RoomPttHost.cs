using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Protocol;

namespace Convai.Runtime.Room
{
    // What room push-to-talk needs from its room. Every member is read when it is used, never cached: the room
    // replaces its collaborators on each composition and connection. The microphone operations stay with the room
    // because they carry its routing intent, holds and IsListening bookkeeping.
    internal abstract class RoomPttHost
    {
        internal abstract IRoomPttCapture Audio { get; }
        internal abstract BargeInCoordinator BargeIn { get; }
        internal abstract IEventHub Events { get; }
        internal abstract ILogger Logger { get; }
        internal abstract GroupConversationSession Group { get; }
        internal abstract ResolvedTurnTakingOptions Policy { get; }
        internal abstract ConversationInputMode InputMode { get; }
        internal abstract bool TryAdmitCapture(out RTVIHandler handler, out string refusal);
        internal abstract bool TryAdmitGroupCapture(GroupConversationSession group, string characterId,
            out string membershipId, out string refusal);
        internal abstract void SetMicMuted(bool muted);
        internal abstract Task StartListeningAsync(CancellationToken ct);
        internal abstract Task StopListeningAsync(CancellationToken ct);
        internal abstract void InterruptBot();
    }
}
