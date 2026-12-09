using System;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment;
using Convai.Runtime.Embodiment.Speech;
using Convai.Runtime.Permissions;
using UnityEngine;

namespace Convai.Modules.Gaze.Core.Conversation
{
    /// <summary>
    ///     Whether one character is audibly speaking, from what the player hears: the character's voice playback
    ///     and its measured voice level. One per <see cref="EmbodimentContext" />, shared by everything that asks.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A character is heard from its first audible sample to its playback stop
    ///         (<see cref="CharacterAudioPlaybackStateChanged" />, the same signal that starts lip sync), never from
    ///         <see cref="ConvaiCharacter.IsSpeaking" />, which follows what the server is sending and runs seconds
    ///         ahead of the voice. A voice already playing when the reporter starts is heard from its playback
    ///         state then, not from the next start.
    ///     </para>
    ///     <para>
    ///         <b>Platforms.</b> On native platforms the playback event follows the rendered samples. On WebGL it
    ///         marks the browser stream for the whole connection, so there a character is heard while its measured
    ///         voice level is above silence (<see cref="ConvaiAudioOutput.VoiceLevel" />, judged against the output's
    ///         Volume, since the browser measures the voice as played), with a half-second hangover. While the
    ///         output is muted (a character mute included) or at volume 0, or the browser cannot measure (no Web
    ///         Audio, audio not yet unlocked), the level says nothing, and the character is heard while
    ///         <see cref="ConvaiCharacter.IsSpeaking" /> says it speaks. A custom audio output is heard when it
    ///         publishes the same playback event. On native platforms Volume and Mute do not decide whether a
    ///         character is heard: they decide what the player hears, not whether the character is talking in the
    ///         scene. The level is measured as the player hears it everywhere, though, so a speaker whose voice is
    ///         silenced (muted, at volume 0, or on native platforms a listener at volume 0 or paused) has no
    ///         pauses to time looks by.
    ///     </para>
    /// </remarks>
    internal sealed class CharacterSpeechReporter
    {
        /// <summary>Voice level a WebGL character must exceed to count as heard: about -80 dBFS.</summary>
        private const float BrowserAudibleLevel = 0.0001f;

        /// <summary>How long a WebGL voice must stay silent before it stops counting, as native playback does.</summary>
        private const float BrowserStopSeconds = 0.5f;

        /// <summary>How quickly the remembered voice peak falls, so a pause is judged against the recent phrase.</summary>
        private const float VoicePeakDecaySeconds = 1.5f;

        /// <summary>A voice below this share of its recent peak is between phrases rather than inside a word.</summary>
        private const float PauseLevelShare = 0.2f;

        /// <summary>How long the voice has to stay low before it is a pause and not the gap between two words.</summary>
        private const float PauseMinSeconds = 0.15f;

        /// <summary>A level below this (about -40 dBFS) while the character is not heard shows the level follows its voice.</summary>
        private const float SilentLevel = 0.01f;

        /// <summary>Whether this player hears characters through the browser.</summary>
        internal static bool BrowserPlayback { get; private set; } = ConvaiPlatform.IsBrowserPlayer;

#if UNITY_INCLUDE_TESTS
        internal static void SetBrowserPlaybackForTests(bool browserPlayback) => BrowserPlayback = browserPlayback;

        /// <summary>
        ///     Replaces each character's <see cref="ConvaiAudioOutput.VoiceLevel" /> by character id, a negative value
        ///     meaning unavailable.
        /// </summary>
        internal static Func<string, float> VoiceLevelReader;

        /// <summary>Replaces whether each character's voice is playing when its reporter starts, by character id.</summary>
        internal static Func<string, bool> PlaybackReader;
#endif

        private readonly EmbodimentContext _context;
        private ConvaiCharacter _character;
        private ConvaiAudioOutput _output;
        private int _references;
        private IEventHub _hub;
        private SubscriptionToken _playbackToken;
        private int _sampledFrame = -1;
        private float _sampledAt;
        private float _voicePeak;
        private float _quietFor;
        private bool _levelFollowsVoice;
        private float _lastVoiceAt = float.NegativeInfinity;

        private CharacterSpeechReporter(EmbodimentContext context) => _context = context;

        /// <summary>Raised when the voice stops, with the reply the stop names, or null.</summary>
        internal event Action<string> PlaybackStopped;

        /// <summary>Whether the voice is playing, as the playback event reports it.</summary>
        internal bool Playing { get; private set; }

        /// <summary>The reply the last playback start named, or null.</summary>
        internal string PlaybackTurn { get; private set; }

        /// <summary>Whether the character is audibly speaking: the playback, or in a browser the measured voice.</summary>
        internal bool Heard => BrowserPlayback ? BrowserAudible : Playing;

        /// <summary>The voice level as the player hears it, 0 while it cannot be measured.</summary>
        internal float VoiceLevel { get; private set; }

        /// <summary>Whether the level follows the voice, so pauses can be taken from it.</summary>
        internal bool VoiceTracked { get; private set; }

        /// <summary>Whether the voice is between phrases.</summary>
        internal bool Pausing { get; private set; }

        /// <summary>Whether a browser player hears the character.</summary>
        internal bool BrowserAudible { get; private set; }

        /// <summary>Whether the character's audio output has been found.</summary>
        internal bool HasOutput => _output != null;

        private string CharacterId => _character != null ? _character.CharacterId : null;

        /// <summary>
        ///     Takes a reference on the one reporter for <paramref name="context" />, creating it on the first
        ///     reference. Returns <c>null</c> without a context. Pair with <see cref="Release" />.
        /// </summary>
        /// <param name="context">The character's embodiment context.</param>
        /// <param name="character">The character whose voice is reported, when the caller knows it.</param>
        internal static CharacterSpeechReporter EnsureFor(EmbodimentContext context, ConvaiCharacter character)
        {
            if (context == null) return null;

            CharacterSpeechReporter reporter = context.GetService<CharacterSpeechReporter>();
            if (reporter == null)
            {
                reporter = new CharacterSpeechReporter(context);
                context.Provide<CharacterSpeechReporter>(reporter);
            }

            if (character != null && reporter._character != character)
            {
                reporter._character = character;
                reporter._output = null;
            }

            if (reporter._references++ == 0) reporter.Restart();
            return reporter;
        }

        /// <summary>Drops one reference taken by <see cref="EnsureFor" />; the last one retires the reporter.</summary>
        internal void Release()
        {
            if (--_references > 0) return;

            _references = 0;
            _hub?.Unsubscribe(_playbackToken);
            _hub = null;
            if (_context != null) _context.Withdraw<CharacterSpeechReporter>(this);
        }

        /// <summary>Hears playback events from <paramref name="hub" />; a null hub keeps the current one.</summary>
        internal void Listen(IEventHub hub)
        {
            if (hub == null || ReferenceEquals(hub, _hub)) return;

            _hub?.Unsubscribe(_playbackToken);
            _hub = hub;
            _playbackToken = hub.Subscribe<CharacterAudioPlaybackStateChanged>(OnPlayback);
        }

        /// <summary>Looks for the character's audio output, when it has none yet.</summary>
        internal void ResolveOutput()
        {
            if (_output == null && _character != null)
                _output = _character.GetComponentInChildren<ConvaiAudioOutput>(true);
        }

        /// <summary>The character's audible playback started or stopped.</summary>
        internal void OnPlayback(CharacterAudioPlaybackStateChanged change)
        {
            string characterId = CharacterId;
            if (string.IsNullOrEmpty(characterId) || change.CharacterId != characterId) return;

            if (!change.IsPlaying)
            {
                // Starts and stops alternate, so every stop ends the playback.
                Playing = false;
                PlaybackStopped?.Invoke(change.TurnId);
                return;
            }

            // In a browser this marks the stream starting once for the connection, so it is kept but not used:
            // there the voice level says when the character is heard.
            Playing = true;
            PlaybackTurn = change.TurnId;
        }

        /// <summary>Forgets everything heard so far, as when nobody should be taken to be speaking any more.</summary>
        internal void Forget()
        {
            Playing = BrowserAudible = Pausing = false;
            PlaybackTurn = null;
            _quietFor = 0f;
            _voicePeak = 0f;
            _lastVoiceAt = float.NegativeInfinity;
            _sampledFrame = -1;
        }

        /// <summary>
        ///     Forgets everything heard and starts again from the voice's playback state now: a voice already
        ///     playing sent its start before anyone listened, so the state stands in for it.
        /// </summary>
        internal void Restart()
        {
            Forget();
            _levelFollowsVoice = false;
            ResolveOutput();
#if UNITY_INCLUDE_TESTS
            if (PlaybackReader != null)
            {
                Playing = PlaybackReader(CharacterId);
                return;
            }
#endif
            Playing = _output != null && _output.IsVoicePlaying;
        }

        /// <summary>Measures the voice for <paramref name="frame" />. Once per frame however many ask.</summary>
        internal void Sample(int frame, float now)
        {
            if (frame == _sampledFrame) return;

            float deltaTime = _sampledFrame >= 0 ? Mathf.Max(0f, now - _sampledAt) : 0f;
            _sampledFrame = frame;
            _sampledAt = now;
            bool heard = Heard;

            bool available;
#if UNITY_INCLUDE_TESTS
            if (VoiceLevelReader != null)
            {
                float read = VoiceLevelReader(CharacterId);
                available = read >= 0f;
                VoiceLevel = available ? read : 0f;
            }
            else
#endif
            {
                available = _output != null && _output.IsVoiceLevelAvailable;
                VoiceLevel = available ? _output.VoiceLevel : 0f;
            }

            // The voice is measured as it is played, so whatever keeps the player from hearing it reads as
            // silence while the character talks: Mute, a volume of 0, a character mute (a muted source) and,
            // on native platforms, a listener at volume 0 or paused (a browser applies neither). A page whose
            // audio is not unlocked cannot measure at all. The level then says nothing: no pauses are taken
            // from it, and in a browser the server's speaking state says when the character is heard.
            bool silenced = SpeechOutput.IsSilenced(_output, BrowserPlayback);
            if (!available || silenced)
            {
                VoiceTracked = Pausing = false;
                BrowserAudible = _character != null && _character.IsSpeaking;
                return;
            }

            // The reading falls with Volume; the threshold falls with it, so a quiet output still hears.
            float volume = _output != null ? _output.Volume : 1f;
            if (VoiceLevel > BrowserAudibleLevel * volume) _lastVoiceAt = now;
            BrowserAudible = now - _lastVoiceAt < BrowserStopSeconds;

            // A level that reads the same in silence as in speech does not follow the voice (read ahead of the
            // filter that writes it, a native voice is its stream's constant carrier), so pauses are taken
            // from it only once it has been seen near silence while the character was not heard.
            if (!heard && VoiceLevel < SilentLevel) _levelFollowsVoice = true;
            VoiceTracked = _levelFollowsVoice;
            if (!VoiceTracked)
            {
                Pausing = false;
                return;
            }

            // A pause is judged against the phrase just spoken, so a quiet voice and a loud one both have them.
            _voicePeak = Mathf.Max(VoiceLevel, _voicePeak * Mathf.Exp(-deltaTime / VoicePeakDecaySeconds));
            bool low = VoiceLevel < _voicePeak * PauseLevelShare;
            _quietFor = low ? _quietFor + deltaTime : 0f;
            Pausing = _voicePeak > BrowserAudibleLevel && _quietFor >= PauseMinSeconds;
        }
    }
}
