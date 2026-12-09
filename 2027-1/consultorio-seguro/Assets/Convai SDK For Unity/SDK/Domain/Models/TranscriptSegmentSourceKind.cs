namespace Convai.Domain.Models
{
    /// <summary>
    ///     Identifies the normalized source for a transcript segment.
    /// </summary>
    public enum TranscriptSegmentSourceKind
    {
        Unknown = 0,
        PlayerAsr = 1,
        PlayerProcessedFinal = 2,
        PlayerTypedText = 3,
        BotOutput = 4,
        BotLlmPreview = 5
    }
}
