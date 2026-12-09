using System;
using Convai.Domain.Models.LipSync;

namespace Convai.Domain.DomainEvents.LipSync
{
    /// <summary>
    ///     Raised when the backend reports end-of-turn blendshape generation statistics.
    /// </summary>
    public readonly struct BlendshapeTurnStatsReceived
    {
        internal BlendshapeTurnStatsReceived(
            string characterId,
            string participantId,
            int totalBlendshapes,
            int receivedBlendshapeFrames,
            int totalAudioBytes,
            double totalTurnDurationMs,
            double totalAudioDurationMs,
            double fps,
            LipSyncResponseOwner owner,
            DateTime timestamp,
            bool wasInterrupted = false,
            double? ttfbMs = null,
            double? ttfeMs = null,
            double? ttfaMs = null)
        {
            CharacterId = characterId ?? string.Empty;
            ParticipantId = participantId ?? string.Empty;
            TotalBlendshapes = totalBlendshapes;
            ReceivedBlendshapeFrames = receivedBlendshapeFrames;
            TotalAudioBytes = totalAudioBytes;
            TotalTurnDurationMs = totalTurnDurationMs;
            TotalAudioDurationMs = totalAudioDurationMs;
            Fps = fps;
            Owner = owner;
            Timestamp = timestamp;
            WasInterrupted = wasInterrupted;
            TtfbMs = ttfbMs;
            TtfeMs = ttfeMs;
            TtfaMs = ttfaMs;
        }

        public string CharacterId { get; }
        public string ParticipantId { get; }
        public int TotalBlendshapes { get; }
        public int ReceivedBlendshapeFrames { get; }
        public int TotalAudioBytes { get; }
        public double TotalTurnDurationMs { get; }
        public double TotalAudioDurationMs { get; }
        public double Fps { get; }
        /// <summary>The response the stats belong to, so the bridge ends only the turn that finished.</summary>
        internal LipSyncResponseOwner Owner { get; }
        public DateTime Timestamp { get; }

        /// <summary>Whether the user interrupted the turn before its animation finished.</summary>
        public bool WasInterrupted { get; }

        /// <summary>
        ///     Milliseconds from the turn's first audio sent to NeuroSync to its first blendshape frame
        ///     received (NeuroSync service latency); null when the server does not report it.
        /// </summary>
        public double? TtfbMs { get; }

        /// <summary>
        ///     Milliseconds from the turn's first audio sent to NeuroSync to its first blendshape frame
        ///     sent to the client; null when the server does not report it.
        /// </summary>
        public double? TtfeMs { get; }

        /// <summary>
        ///     Milliseconds from the turn's first audio sent to NeuroSync to its first audio sent to the
        ///     client; null when the server does not report it.
        /// </summary>
        public double? TtfaMs { get; }

        public bool FrameCountMatches => TotalBlendshapes == ReceivedBlendshapeFrames;

        internal static BlendshapeTurnStatsReceived Create(
            string characterId,
            string participantId,
            int totalBlendshapes,
            int receivedBlendshapeFrames,
            int totalAudioBytes,
            double totalTurnDurationMs,
            double totalAudioDurationMs,
            double fps,
            LipSyncResponseOwner owner = default,
            bool wasInterrupted = false,
            double? ttfbMs = null,
            double? ttfeMs = null,
            double? ttfaMs = null)
        {
            return new BlendshapeTurnStatsReceived(
                characterId,
                participantId,
                totalBlendshapes,
                receivedBlendshapeFrames,
                totalAudioBytes,
                totalTurnDurationMs,
                totalAudioDurationMs,
                fps,
                owner,
                DateTime.UtcNow,
                wasInterrupted,
                ttfbMs,
                ttfeMs,
                ttfaMs);
        }
    }
}
