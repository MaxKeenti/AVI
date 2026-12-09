namespace Convai.Runtime.Room
{
    // Registered input controls are prepared from a snapshot, including controls that are disabled.
    internal interface IRoomPttController
    {
        bool IsCapturingOrFinalizing { get; }
        bool PrepareForConversationInputModeTransition(ResolvedTurnTakingOptions policy, string reason);
        bool PrepareForConversationTargetRouting(string reason, bool preservesCurrentTurnBoundary);
        bool PrepareForMicrophoneAllowedChange(ResolvedTurnTakingOptions policy, string reason);
        void CommitConversationTargetChange(string reason);
    }
}
