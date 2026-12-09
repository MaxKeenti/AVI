using Convai.Domain.Logging;
using Convai.Runtime.Actions;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Logging;
using Convai.Runtime.Room;
using UnityEngine;

namespace Convai.Runtime.Components
{
    /// <summary>
    ///     Optional companion component for audio output. Auto-discovers ConvaiCharacter.
    ///     Handles AudioSource configuration and playback control for character speech.
    /// </summary>
    /// <remarks>
    ///     This component follows the composition pattern:
    ///     - Must be attached to the same GameObject as ConvaiCharacter
    ///     - Auto-discovers and subscribes to ConvaiCharacter events
    ///     - Manages AudioSource volume and mute state
    ///     - Registers with room audio service for track routing
    /// </remarks>
    [AddComponentMenu("Convai/Convai Audio Output")]
    [RequireComponent(typeof(ConvaiCharacter))]
    [RequireComponent(typeof(AudioSource))]
    public class ConvaiAudioOutput : MonoBehaviour, IInjectable<IConvaiSceneServices>
    {
        #region Serialized Fields

        [SerializeField]
        [ConvaiInspectorSection("Audio Settings")]
        [Range(0f, 1f)]
        [Tooltip("Output volume for this character's speech, from silent (0) to full (1).")]
        private float _volume = 1.0f;

        [SerializeField]
        [ConvaiInspectorSection("Audio Settings")]
        [Tooltip("When enabled, this character's speech is silenced regardless of Volume.")]
        private bool _isMuted;

        [SerializeField]
        [ConvaiInspectorSection("3D Audio")]
        [Tooltip("Whether this character's speech attenuates with distance and direction, like a 3D sound source.")]
        private bool _use3DAudio = true;

        [SerializeField]
        [ConvaiInspectorSection("3D Audio")]
        [Tooltip("Distance within which 3D audio plays at full volume; it attenuates beyond this. The 5 m default keeps normal conversation distance at full volume.")]
        private float _minDistance = 5f;

        [SerializeField]
        [ConvaiInspectorSection("3D Audio")]
        [Tooltip("Distance at which 3D audio has fully attenuated to silence.")]
        private float _maxDistance = 50f;

        #endregion

        #region Components

        private ConvaiCharacter _character;
        private IConvaiRoomAudioService _roomAudioService;
        private IAgentRegistry _agentRegistry;

        #endregion

        #region Public Properties

        /// <summary>Audio output volume (0-1).</summary>
        /// <remarks>
        ///     Applies on every platform. In a WebGL player the browser plays the voice outside the
        ///     <see cref="AudioSource" />, and the room this character talks in carries the volume to
        ///     the browser's playback as well. A barge-in duck scales this volume and restores to it.
        ///     A browser that does not let a page set media volume (iOS Safari) plays at its own
        ///     volume whatever this is; <see cref="IsMuted" /> and a volume of 0 still silence it.
        /// </remarks>
        public float Volume
        {
            get => _volume;
            set
            {
                _volume = Mathf.Clamp01(value);
                ApplyOutputVolume();
            }
        }

        /// <summary>Whether audio output is muted.</summary>
        /// <remarks>
        ///     Silences this output on every platform, WebGL included, and keeps <see cref="Volume" />
        ///     to return to. It is separate from a character mute
        ///     (<see cref="Convai.Runtime.Facades.ConvaiAudio.SetCharacterMuted" />): the voice is heard only
        ///     while neither is set.
        /// </remarks>
        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                _isMuted = value;
                ApplyOutputVolume();
            }
        }

        /// <summary>The AudioSource used for playback.</summary>
        public AudioSource AudioSource { get; private set; }

        /// <summary>
        ///     How loud this character's voice is playing right now: the root-mean-square amplitude of
        ///     the last 20 ms it played, from 0 (silence) to 1 (full scale).
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         For voice-reactive visuals and per-character level meters. It is measured where the
        ///         voice is played, at the gain it is played, so it is the level the player hears from
        ///         this character rather than the level of the voice itself. On native platforms that is
        ///         this component's <see cref="AudioSource" />: the reading falls with
        ///         <see cref="Volume" />, with <see cref="AudioListener.volume" />, with a barge-in duck
        ///         and, when 3D audio is on, with the listener's distance. A voice that is beside the
        ///         listener, or panned to one speaker, still reads at its level.
        ///     </para>
        ///     <para>
        ///         On WebGL the browser plays the voice outside Unity's audio and measures it through a
        ///         Web Audio analyser. There it falls with <see cref="Volume" /> and a barge-in duck, and
        ///         reads 0 under <see cref="IsMuted" /> or a character mute
        ///         (<see cref="Convai.Runtime.Facades.ConvaiAudio.SetCharacterMuted" />). The
        ///         distance rolloff and <see cref="AudioListener.volume" /> do not change it, because the
        ///         browser applies neither to the voice: the voice stays as loud as it was, and so does
        ///         this reading.
        ///     </para>
        ///     <para>
        ///         The value is linear and unsmoothed, and how high speech reads depends on the voice.
        ///         Convert with <c>20 * log10(level)</c> for decibels, and smooth it before drawing.
        ///         Poll it once per frame from the main thread; polling it costs no allocation per frame.
        ///     </para>
        ///     <para>
        ///         It reads 0 while the character is silent or its voice is muted, and while there is
        ///         nothing to measure: before the character's voice track has arrived and after the
        ///         session ends. Check <see cref="IsVoiceLevelAvailable" /> before treating 0 as silence.
        ///         On native platforms it also reads 0 until the audio output has played its first block
        ///         after the voice track arrives.
        ///     </para>
        ///     <para>
        ///         This is a continuous reading. Whether the character is speaking is a separate
        ///         question, answered by <see cref="ConvaiCharacter.IsSpeaking" /> and its speech events.
        ///     </para>
        /// </remarks>
        public float VoiceLevel =>
            TryGetVoiceLevelService(out IConvaiRoomAudioService service, out string characterId)
                ? service.GetCharacterAudioLevel(characterId)
                : 0f;

        /// <summary>
        ///     True while this character's voice track is playing through the SDK and its level can be
        ///     measured, muted or not. False before the track arrives and after the session ends. In a
        ///     WebGL player it is also false while the browser cannot measure: without Web Audio,
        ///     before the voice's media element has its stream, and until the page's audio is unlocked
        ///     by a user gesture.
        /// </summary>
        public bool IsVoiceLevelAvailable =>
            TryGetVoiceLevelService(out IConvaiRoomAudioService service, out string characterId) &&
            service.IsCharacterAudioLevelAvailable(characterId);

        /// <summary>
        ///     Whether this character's voice is playing now: between the playback-started and playback-stopped
        ///     events (<c>CharacterAudioPlaybackStateChanged</c>), for a listener that starts after the started one
        ///     went out. False without a room or a voice track.
        /// </summary>
        internal bool IsVoicePlaying =>
            ResolveRoomAudioService() is { } service && _character != null &&
            service.IsCharacterAudioPlaying(_character.CharacterId);

        #endregion

        #region Dependency Injection

        void IInjectable<IConvaiSceneServices>.InjectDependencies(IConvaiSceneServices services)
        {
            _roomAudioService = services.RoomAudio;
            if (ReferenceEquals(_agentRegistry, services.AgentRegistry)) return;

            // The AudioSource moves to the new manager's registry, so AudioTrackManager can find it there.
            UnregisterAudioSourceFromRegistry();
            _agentRegistry = services.AgentRegistry;
            if (isActiveAndEnabled) RegisterAudioSourceWithRegistry();
        }

        private bool TryGetVoiceLevelService(out IConvaiRoomAudioService service, out string characterId)
        {
            service = ResolveRoomAudioService();
            characterId = _character != null ? _character.CharacterId : null;
            return service != null && !string.IsNullOrEmpty(characterId);
        }

        private void ApplyOutputVolume()
        {
            if (AudioSource == null) return;

            AudioSource.volume = _isMuted ? 0f : _volume;

            // A voice that plays outside the AudioSource, as the browser's does in a WebGL player,
            // does not follow it by itself: the room carries the new volume to it.
            ResolveRoomAudioService()?.SyncAudioOutputVolume(AudioSource);
        }

        /// <summary>The room that plays this character's voice, or null when it is gone.</summary>
        private IConvaiRoomAudioService ResolveRoomAudioService()
        {
            // A scene's own manager is destroyed with its scene while a character that outlives it still holds it.
            if (_roomAudioService is Object room && room == null)
                _roomAudioService = null;

            return _roomAudioService;
        }

        private void RegisterAudioSourceWithRegistry()
        {
            if (_agentRegistry == null || _character == null || AudioSource == null) return;

            // Bound to the instance, so the binding follows the character through any later Configure
            // and is made even before the character has an id.
            _agentRegistry.SetAudioSource(_character, AudioSource);
            ConvaiLogger.Debug($"Registered AudioSource for character '{_character.CharacterId}'",
                LogCategory.Audio);
        }

        private void UnregisterAudioSourceFromRegistry()
        {
            if (_agentRegistry == null || _character == null) return;

            _agentRegistry.SetAudioSource(_character, null);
        }

        #endregion

        #region Unity Lifecycle

        private void Awake()
        {
            _character = GetComponent<ConvaiCharacter>();
            AudioSource = GetComponent<AudioSource>();
            ConfigureAudioSource();
        }

        private void OnEnable()
        {
            if (_character == null)
            {
                ConvaiLogger.Error($"ConvaiCharacter component not found on {gameObject.name}",
                    LogCategory.Audio);
                enabled = false;
                return;
            }

            ConvaiSceneComponents.Register(this);

            // Registered here rather than only as a side effect of dependency injection. OnDisable
            // takes the registration out, and an injection that brings the same registry changes
            // nothing — so on a second enable nothing would put it back, and the character would
            // rejoin the room with no AudioSource the track manager could find. Registration is
            // idempotent, so doing it on every enable costs a dictionary write and makes the pair
            // symmetric.
            RegisterAudioSourceWithRegistry();
            SubscribeToEvents();
        }

        private void OnDisable()
        {
            ConvaiSceneComponents.Unregister(this);
            UnsubscribeFromEvents();
            UnregisterAudioSourceFromRegistry();
        }

        private void OnValidate()
        {
            if (AudioSource != null) ConfigureAudioSource();
        }

        #endregion

        #region Private Helpers

        private void ConfigureAudioSource()
        {
            if (AudioSource == null) return;

            AudioSource.playOnAwake = false;
            AudioSource.volume = _isMuted ? 0f : _volume;
            AudioSource.spatialBlend = _use3DAudio ? 1f : 0f;
            AudioSource.minDistance = _minDistance;
            AudioSource.maxDistance = _maxDistance;
            AudioSource.rolloffMode = AudioRolloffMode.Logarithmic;
        }

        private void SubscribeToEvents()
        {
            if (_character == null) return;

            _character.OnSpeechStarted += OnCharacterSpeechStarted;
            _character.OnSpeechStopped += OnCharacterSpeechStopped;
        }

        private void UnsubscribeFromEvents()
        {
            if (_character == null) return;

            _character.OnSpeechStarted -= OnCharacterSpeechStarted;
            _character.OnSpeechStopped -= OnCharacterSpeechStopped;
        }

        private void OnCharacterSpeechStarted()
        {
            // AudioSource is already playing via LiveKit's AudioStream
            // This hook is for future extensions (visual indicators, etc.)
        }

        private void OnCharacterSpeechStopped()
        {
            // AudioSource playback stops automatically when track ends
            // This hook is for future extensions (cleanup, etc.)
        }

        #endregion
    }
}
