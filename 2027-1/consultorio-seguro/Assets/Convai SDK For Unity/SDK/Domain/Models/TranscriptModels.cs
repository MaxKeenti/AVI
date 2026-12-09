using System;
using System.Collections.Generic;

namespace Convai.Domain.Models
{
    /// <summary>
    ///     How much of a character's reply the player heard. Set on character entries; player entries are always
    ///     <see cref="Unknown" />. Final once the entry is final. It never changes the entry's text, which keeps the
    ///     whole reply.
    /// </summary>
    public enum TranscriptSpokenExtent
    {
        /// <summary>
        ///     Not known. An interrupted reply of a voice that reports no word timings, or a reply that has not
        ///     completed yet.
        /// </summary>
        Unknown = 0,

        /// <summary>
        ///     The reply was interrupted before any of it was heard: the character had not started speaking, or
        ///     its voice reports word timings and had reported none for this reply. A text-only reply (character
        ///     speech off) that is interrupted, or still open when the connection ends, also settles here: the SDK
        ///     cannot tell it apart from a voice reply that simply had not started speaking yet.
        /// </summary>
        None = 1,

        /// <summary>
        ///     Part of the reply was heard: it was cut short (interrupted, aborted or ended by a disconnect) after
        ///     its voice reported some of its words. <c>SpokenText</c> holds what the voice reported as spoken;
        ///     <c>Text</c> keeps the whole reply. The spoken text follows the voice's word reports, which can run
        ///     slightly ahead of or behind what the player actually heard, for example when a provider drops word
        ///     timestamps or a transformed span such as a number is only partly spoken.
        /// </summary>
        Partial = 2,

        /// <summary>The whole reply was spoken.</summary>
        Complete = 3,

        /// <summary>
        ///     The reply completed without ever starting to speak, for example with character speech off. See
        ///     <see cref="None" /> for the same case when the reply is cut short instead.
        /// </summary>
        NotSpoken = 4
    }

    public enum TranscriptSpeakerType
    {
        Unknown = -1,
        Player = 0,
        Character = 1,
        System = 2
    }

    /// <summary>Where a caption is in its life. How long a finished caption stays on screen is up to the view.</summary>
    public enum TranscriptCaptionState
    {
        /// <summary>The speaker is still saying it: the player is talking, or the character's reply is speaking.</summary>
        Active = 0,

        /// <summary>The player finished the utterance, or the character's reply completed.</summary>
        Completed = 2,

        /// <summary>The character's reply was cut short.</summary>
        Interrupted = 3,

        /// <summary>
        ///     The caption went away before it finished, for example because the transcript history was cleared.
        ///     Take it down at once. It is not an interruption.
        /// </summary>
        Cleared = 4
    }

    /// <summary>What a character caption's lines follow.</summary>
    public enum TranscriptCaptionTiming
    {
        /// <summary>
        ///     The start of speech: the reply's lines were released once it started speaking, then as the server
        ///     generated them, so a line can run ahead of its audio. Also the timing of player captions.
        /// </summary>
        SpeechActivity = 0,

        /// <summary>The voice's word progress: each line was published as the voice reached it.</summary>
        ServerProgress = 1
    }

    public enum TranscriptExportFormat
    {
        PlainText = 0,
        Markdown = 1,
        Json = 2
    }

    public sealed class TranscriptSpeaker
    {
        public TranscriptSpeaker(
            TranscriptSpeakerType type,
            string id,
            string displayName,
            string participantId = null,
            string speakerId = null)
        {
            Type = type;
            Id = id ?? string.Empty;
            DisplayName = displayName ?? string.Empty;
            ParticipantId = participantId ?? string.Empty;
            SpeakerId = speakerId ?? string.Empty;
        }

        public TranscriptSpeakerType Type { get; }
        public string Id { get; }
        public string DisplayName { get; }
        public string ParticipantId { get; }

        /// <summary>The server's speaker-directory id for a player; empty otherwise.</summary>
        public string SpeakerId { get; }

        public static TranscriptSpeaker FromParticipant(TranscriptParticipantRef participant)
        {
            TranscriptSpeakerType type = participant.Kind == TranscriptParticipantKind.Player
                ? TranscriptSpeakerType.Player
                : TranscriptSpeakerType.Character;

            return new TranscriptSpeaker(
                type,
                participant.PlayerOrCharacterId,
                participant.DisplayName,
                participant.ParticipantId,
                participant.SpeakerId);
        }

        // Entry and caption filters: speakerId matches the player or character id, or a player's server speaker id.
        internal static bool Matches(
            TranscriptSpeaker speaker,
            TranscriptSpeakerType? type,
            string speakerId,
            string participantId)
        {
            if (type.HasValue && speaker?.Type != type.Value) return false;
            if (!string.IsNullOrWhiteSpace(speakerId) &&
                !string.Equals(speaker?.Id, speakerId, StringComparison.Ordinal) &&
                !string.Equals(speaker?.SpeakerId, speakerId, StringComparison.Ordinal))
                return false;
            return string.IsNullOrWhiteSpace(participantId) ||
                   string.Equals(speaker?.ParticipantId, participantId, StringComparison.Ordinal);
        }
    }

    /// <summary>
    ///     Live text of what a speaker is saying: the player's speech as it is recognised, or a character's reply
    ///     one sentence at a time as it is spoken. Captions intentionally remain separate from durable chat history.
    ///     A character caption is built only from the reply's spoken lines, so a reply that never speaks (character
    ///     speech off) has a history entry but no caption. There is one caption per speaker at a time.
    /// </summary>
    public sealed class TranscriptCaption
    {
        public TranscriptCaption(
            string turnId,
            TranscriptSpeaker speaker,
            string text,
            TranscriptCaptionState state,
            DateTime updatedAtUtc,
            TranscriptCaptionTiming timing = TranscriptCaptionTiming.SpeechActivity)
        {
            TurnId = turnId ?? string.Empty;
            Speaker = speaker;
            Text = text ?? string.Empty;
            State = state;
            UpdatedAtUtc = updatedAtUtc;
            Timing = timing;
        }

        /// <summary>
        ///     The turn the caption belongs to: for a character, the reply that owns it, the same id as the reply's
        ///     <c>CharacterTurnCompleted.TurnId</c>. The completion of another reply does not finish it. A caption
        ///     whose lines named no reply has a fallback id starting with <c>caption:</c>; it, and any caption when
        ///     the completion names no reply, is finished by any completion for that speaker.
        /// </summary>
        public string TurnId { get; }

        public TranscriptSpeaker Speaker { get; }
        public string Text { get; }

        /// <summary>
        ///     Where the caption is in its life. <see cref="TranscriptCaptionState.Cleared" /> is final but was
        ///     withdrawn before it finished, so check it before treating <see cref="Text" /> as a finished line.
        /// </summary>
        public TranscriptCaptionState State { get; }

        public DateTime UpdatedAtUtc { get; }

        /// <summary>What the caption's lines follow; see <see cref="TranscriptCaptionTiming" />.</summary>
        public TranscriptCaptionTiming Timing { get; }

        public bool HasText => !string.IsNullOrWhiteSpace(Text);

        /// <summary>
        ///     True once the caption will not change: completed, interrupted or cleared. A
        ///     <see cref="TranscriptCaptionState.Cleared" /> caption was withdrawn before it finished, so check
        ///     <see cref="State" /> before treating its <see cref="Text" /> as a finished line.
        /// </summary>
        public bool IsFinal => State == TranscriptCaptionState.Completed ||
                               State == TranscriptCaptionState.Interrupted ||
                               State == TranscriptCaptionState.Cleared;
        public bool WasInterrupted => State == TranscriptCaptionState.Interrupted;
    }

    public sealed class TranscriptCaptionSnapshot
    {
        public TranscriptCaptionSnapshot(long cursor, IReadOnlyList<TranscriptCaption> captions)
        {
            Cursor = cursor;
            Captions = captions ?? Array.Empty<TranscriptCaption>();
        }

        public static TranscriptCaptionSnapshot Empty { get; } =
            new(0, Array.Empty<TranscriptCaption>());

        public long Cursor { get; }
        public IReadOnlyList<TranscriptCaption> Captions { get; }
    }

    public sealed class TranscriptCaptionSubscriptionOptions
    {
        public bool Replay { get; set; } = true;
        public bool IncludeOpen { get; set; } = true;
        public bool IncludeFinal { get; set; } = true;
        public TranscriptSpeakerType? SpeakerType { get; set; }
        public string SpeakerId { get; set; }
        public string ParticipantId { get; set; }

        public bool Matches(TranscriptCaption caption)
        {
            if (caption == null || !caption.HasText) return false;
            if (!IncludeOpen && !caption.IsFinal) return false;
            if (!IncludeFinal && caption.IsFinal) return false;
            return TranscriptSpeaker.Matches(caption.Speaker, SpeakerType, SpeakerId, ParticipantId);
        }

        internal TranscriptCaptionSubscriptionOptions Copy() => new()
        {
            Replay = Replay,
            IncludeOpen = IncludeOpen,
            IncludeFinal = IncludeFinal,
            SpeakerType = SpeakerType,
            SpeakerId = SpeakerId,
            ParticipantId = ParticipantId
        };
    }
}
