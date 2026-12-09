using System;

namespace Convai.Domain.DomainEvents.Runtime
{
    /// <summary>
    ///     Domain event raised when a character's remote audio stream starts or stops producing audible samples.
    ///     Used to gate lip sync playback so animation starts only when actual audio signal is present (e.g.
    ///     AudioStream.PlaybackStarted).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Unlike <see cref="CharacterSpeechStateChanged" />, which reports what the server is sending, this reports
    ///         what the player hears. On native platforms it follows the rendered samples: it starts on the first
    ///         audible sample and stops only after about half a second without one, so the server's short stops
    ///         between segments do not show, and the stop comes after the last of the reply has played.
    ///     </para>
    ///     <para>
    ///         On WebGL the browser plays the character's audio and the SDK sees only whether its audio element is
    ///         playing, which it is for the whole connection. There this marks the stream starting and stopping, not
    ///         each reply.
    ///     </para>
    /// </remarks>
    public readonly struct CharacterAudioPlaybackStateChanged
    {
        /// <summary>The character's unique identifier.</summary>
        public string CharacterId { get; }

        /// <summary>True when playback (audible signal) has started; false when it has stopped.</summary>
        public bool IsPlaying { get; }

        /// <summary>
        ///     The reply this change belongs to, as <see cref="CharacterTurnCompleted.TurnId" /> names it.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         When playback starts: the reply the server is sending. When playback stops: the reply whose
        ///         audio was playing. Empty when the server named no reply.
        ///     </para>
        ///     <para>
        ///         A stop does not mean the reply is over: a reply can pause and resume, between sentences or
        ///         around a tool call. <see cref="CharacterTurnPlaybackCompleted" /> says when a reply's playback is
        ///         over.
        ///     </para>
        /// </remarks>
        public string TurnId { get; }

        /// <summary>When the playback state changed (UTC).</summary>
        public DateTime Timestamp { get; }

        /// <summary>Creates the event without a reply.</summary>
        public CharacterAudioPlaybackStateChanged(string characterId, bool isPlaying, DateTime timestamp)
            : this(characterId, isPlaying, null, timestamp)
        {
        }

        /// <summary>Creates the event for the reply <paramref name="turnId" />.</summary>
        public CharacterAudioPlaybackStateChanged(string characterId, bool isPlaying, string turnId, DateTime timestamp)
        {
            CharacterId = characterId;
            IsPlaying = isPlaying;
            TurnId = turnId ?? string.Empty;
            Timestamp = timestamp;
        }

        /// <summary>Creates the event without a reply, with the current UTC timestamp.</summary>
        public static CharacterAudioPlaybackStateChanged Create(string characterId, bool isPlaying) =>
            new(characterId, isPlaying, null, DateTime.UtcNow);

        /// <summary>Creates the event for the reply <paramref name="turnId" />, with the current UTC timestamp.</summary>
        public static CharacterAudioPlaybackStateChanged Create(string characterId, bool isPlaying, string turnId) =>
            new(characterId, isPlaying, turnId, DateTime.UtcNow);

        /// <summary>Playback started, without a reply.</summary>
        public static CharacterAudioPlaybackStateChanged Started(string characterId) => Create(characterId, true);

        /// <summary>Playback stopped, without a reply.</summary>
        public static CharacterAudioPlaybackStateChanged Stopped(string characterId) => Create(characterId, false);

        /// <summary>Playback started for the reply <paramref name="turnId" />.</summary>
        public static CharacterAudioPlaybackStateChanged Started(string characterId, string turnId) =>
            Create(characterId, true, turnId);

        /// <summary>Playback of the reply <paramref name="turnId" /> stopped.</summary>
        public static CharacterAudioPlaybackStateChanged Stopped(string characterId, string turnId) =>
            Create(characterId, false, turnId);
    }
}
