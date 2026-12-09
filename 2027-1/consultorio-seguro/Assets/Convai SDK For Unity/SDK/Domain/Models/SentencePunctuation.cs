namespace Convai.Domain.Models
{
    /// <summary>
    ///     Sentence-ending and closing-mark punctuation shared by transcript text joining
    ///     (<c>TranscriptTextMerge</c>) and speech-line cutting (<c>SpokenLineProjector</c>).
    /// </summary>
    internal static class SentencePunctuation
    {
        /// <summary>
        ///     The server's sentence ends (Pipecat SENTENCE_ENDING_PUNCTUATION) for scripts whose sentence end is
        ///     not followed by a space, unlike the Latin ".", "!", "?".
        /// </summary>
        internal const string OtherSentenceEnds = "。？！；．｡।॥؟؛۔؏၊။។៕໌༎།։՜՞።፧፨";

        /// <summary>Closing punctuation that can trail a sentence end, such as a closing quote or bracket.</summary>
        internal const string ClosingMarks = "\"'”’)]}»」』";
    }
}
