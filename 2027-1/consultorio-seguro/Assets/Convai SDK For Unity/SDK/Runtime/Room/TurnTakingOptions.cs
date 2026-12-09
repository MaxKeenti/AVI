using System;
using System.Collections.Generic;
using Convai.CoreApi;
using UnityEngine;

namespace Convai.Runtime.Room
{
    public enum ConversationInputMode
    {
        HandsFree = 0,
        PushToTalk = 1
    }

    public enum TurnDetectionMode
    {
        UseDefault = 0,
        Disabled = 1,
        Custom = 2
    }

    public enum ServerSttInitialState
    {
        UseDefault = 0,
        Enabled = 1,
        Disabled = 2
    }

    public enum PushToTalkMicStartupMode
    {
        PrewarmMuted = 0,
        OpenOnFirstPress = 1
    }

    public enum ClientBargeInMode
    {
        Disabled = 0,
        Silero = 1
    }

    [Serializable]
    public sealed class BargeInOptions
    {
        public const float DefaultFadeOutSeconds = 0.12f;
        public const float MinimumFadeOutSeconds = 0.04f;
        public const float MaximumFadeOutSeconds = 0.25f;

        [field: SerializeField]
        [field:
            Tooltip(
                "Fade character audio locally when an interruption is requested or confirmed, instead of waiting for playback to stop abruptly.")]
        public bool SmoothInterruption { get; set; } = true;

        [field: SerializeField]
        [field: Range(MinimumFadeOutSeconds, MaximumFadeOutSeconds)]
        [field:
            Tooltip(
                "How long character audio takes to fade to silence after an interruption is committed.")]
        public float FadeOutSeconds { get; set; } = DefaultFadeOutSeconds;

        [field: SerializeField]
        [field:
            Tooltip(
                "Optional native client-side speech detection. Automatic client interruption requires acoustic echo cancellation; otherwise detection only ducks character audio and server voice activity remains authoritative.")]
        public ClientBargeInMode ClientDetection { get; set; } = ClientBargeInMode.Disabled;

        public BargeInOptions Clone() =>
            new()
            {
                SmoothInterruption = SmoothInterruption,
                FadeOutSeconds = Mathf.Clamp(
                    FadeOutSeconds,
                    MinimumFadeOutSeconds,
                    MaximumFadeOutSeconds),
                ClientDetection = ClientDetection
            };

        public static BargeInOptions CreateDefault() => new();
    }

    [Serializable]
    public sealed class SmartTurnSettings
    {
        public const float DefaultStopSecs = 3f;
        public const int DefaultPreSpeechMs = 0;
        public const float DefaultMaxDurationSecs = 8f;

        [field: SerializeField]
        [field: Tooltip("How long the player needs to stay silent before the SDK treats the turn as finished.")]
        public float StopSecs { get; set; } = DefaultStopSecs;

        [field: SerializeField]
        [field: Tooltip("How much audio just before speech starts should be kept, in milliseconds.")]
        public int PreSpeechMs { get; set; } = DefaultPreSpeechMs;

        [field: SerializeField]
        [field: Tooltip("The maximum length of a single user turn before the SDK forces it to end.")]
        public float MaxDurationSecs { get; set; } = DefaultMaxDurationSecs;

        public SmartTurnSettings Clone() =>
            new() { StopSecs = StopSecs, PreSpeechMs = PreSpeechMs, MaxDurationSecs = MaxDurationSecs };

        public static SmartTurnSettings CreateDefault() => new();
    }

    [Serializable]
    public sealed class UserVadSettings
    {
        public const float DefaultConfidence = VadParams.DefaultConfidence;
        public const float DefaultStartSecs = VadParams.DefaultStartSecs;
        public const float DefaultStopSecs = VadParams.DefaultStopSecs;
        public const float DefaultMinVolume = VadParams.DefaultMinVolume;

        [field: SerializeField]
        [field: Tooltip("If enabled, the SDK omits vad_params and core-service applies ConnectRequest defaults.")]
        public bool UseServerDefault { get; set; } = true;

        [field: SerializeField]
        [field: Range(0f, 1f)]
        [field: Min(0f)]
        [field: Tooltip("Confidence threshold used by backend voice activity detection.")]
        public float Confidence { get; set; } = DefaultConfidence;

        [field: SerializeField]
        [field: Min(0f)]
        [field: Tooltip("Speech duration in seconds before backend VAD treats user speech as started.")]
        public float StartSecs { get; set; } = DefaultStartSecs;

        [field: SerializeField]
        [field: Min(0f)]
        [field: Tooltip("Silence duration in seconds before backend VAD treats user speech as stopped. Core-service may clamp this to 0.2 seconds when hands-free smart turn is active.")]
        public float StopSecs { get; set; } = DefaultStopSecs;

        [field: SerializeField]
        [field: Range(0f, 1f)]
        [field: Min(0f)]
        [field: Tooltip("Minimum volume threshold used by backend voice activity detection.")]
        public float MinVolume { get; set; } = DefaultMinVolume;

        /// <summary>
        ///     Maps runtime settings to the REST payload. Returns null when server defaults should be used.
        /// </summary>
        public VadParams ToTransportVadParams()
        {
            if (UseServerDefault)
                return null;

            return new VadParams
            {
                Confidence = Confidence,
                StartSecs = StartSecs,
                StopSecs = StopSecs,
                MinVolume = MinVolume
            };
        }

        public UserVadSettings Clone() =>
            new()
            {
                UseServerDefault = UseServerDefault,
                Confidence = Confidence,
                StartSecs = StartSecs,
                StopSecs = StopSecs,
                MinVolume = MinVolume
            };

        public static UserVadSettings CreateDefault() => new();
    }

    [Serializable]
    public sealed class LocalAudioPolicy
    {
        [field: SerializeField]
        [field:
            Tooltip(
                "Enable native acoustic echo cancellation for speaker playback. Default: off. Changes apply on the next connection; WebGL uses browser processing.")]
        public bool EnableAcousticEchoCancellation { get; set; }

        [field: SerializeField]
        [field: Tooltip("Reduce background noise in native microphone capture. Default: on, including when echo cancellation is off. Changes apply on the next connection; WebGL uses browser processing.")]
        public bool EnableNoiseSuppression { get; set; } = true;

        [field: SerializeField]
        [field: Tooltip("Adjust native microphone gain automatically. Default: off. Changes apply on the next connection; WebGL uses browser processing.")]
        public bool EnableAutomaticGainControl { get; set; }

        [field: SerializeField]
        [field:
            Tooltip(
                "Choose whether the microphone is prepared in advance or opened only when the player presses the push-to-talk key.")]
        public PushToTalkMicStartupMode PushToTalkStartupMode { get; set; } = PushToTalkMicStartupMode.PrewarmMuted;

        /// <summary>
        ///     Whether the session may open the local microphone at all. Default: true. When false the
        ///     session is text-only: the SDK does not open or publish the microphone after connecting, on
        ///     a push-to-talk press, on a switch of input mode or on a device change, so the session does
        ///     not make the platform or the browser ask for microphone permission. Typed messages and the
        ///     character's replies work as usual.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Change it for a session that is already running with
        ///         <c>ConvaiManager.Audio.SetMicrophoneAllowed</c>, and read the value in force from
        ///         <c>ConvaiManager.Audio.IsMicrophoneAllowed</c>.
        ///     </para>
        ///     <para>
        ///         On the room this setting is a floor. Connect options replace the room's other turn-taking
        ///         settings as a whole, but cannot turn the microphone on in a room that has it off; they
        ///         can turn it off for one session in a room that allows it.
        ///     </para>
        /// </remarks>
        [field: SerializeField]
        [field:
            Tooltip(
                "Turn it off for a text-only session: the microphone stays closed, and typed messages and the character's voice still work. Your code can open it later with ConvaiManager.Audio.SetMicrophoneAllowed(true). Default: on. Applies on the next connection.")]
        public bool AllowMicrophone { get; set; } = true;

        public LocalAudioPolicy Clone() =>
            new()
            {
                EnableAcousticEchoCancellation = EnableAcousticEchoCancellation,
                EnableNoiseSuppression = EnableNoiseSuppression,
                EnableAutomaticGainControl = EnableAutomaticGainControl,
                PushToTalkStartupMode = PushToTalkStartupMode,
                AllowMicrophone = AllowMicrophone
            };

        public static LocalAudioPolicy CreateDefault() => new();
    }

    [Serializable]
    public sealed class PushToTalkPolicy
    {
        public const int DefaultTurnCompletionTimeoutMs = 5000;
        public const int DefaultReleaseTailMs = 1000;
        public const int MaximumReleaseTailMs = 5000;

        [field: SerializeField]
        [field: Range(0, MaximumReleaseTailMs)]
        [field:
            Tooltip(
                "How long the microphone keeps capturing after a push-to-talk release when it cannot report that its sent audio has drained, as on WebGL. Then it mutes, and the release is sent to the server. Microphones that can drain ignore it. Set to 0 to mute at once.")]
        public int ReleaseTailMs { get; set; } = DefaultReleaseTailMs;

        [field: SerializeField]
        [field:
            Tooltip(
                "If enabled, pressing push-to-talk while the character is speaking interrupts the character so the player can talk immediately.")]
        public bool InterruptBotOnPress { get; set; } = true;

        [field: SerializeField]
        [field:
            Tooltip(
                "If enabled, the player must wait for the current character response to finish before starting another push-to-talk turn.")]
        public bool RequireTurnCompletionBeforeNextPress { get; set; } = true;

        [field: SerializeField]
        [field:
            Tooltip(
                "How long push-to-talk waits while nothing of the character's answer is heard before it unlocks " +
                "anyway. The wait pauses while the answer is speaking. 0 turns it off.")]
        public int TurnCompletionTimeoutMs { get; set; } = DefaultTurnCompletionTimeoutMs;

        [field: SerializeField]
        [field:
            Tooltip(
                "If enabled, the character going silent for 1.5 s after it started speaking also ends push-to-talk's wait for its reply.")]
        public bool AllowSpeechStoppedFallbackAfterSpeechStart { get; set; }

        public PushToTalkPolicy Clone() =>
            new()
            {
                ReleaseTailMs = ReleaseTailMs,
                InterruptBotOnPress = InterruptBotOnPress,
                RequireTurnCompletionBeforeNextPress = RequireTurnCompletionBeforeNextPress,
                TurnCompletionTimeoutMs = TurnCompletionTimeoutMs,
                AllowSpeechStoppedFallbackAfterSpeechStart = AllowSpeechStoppedFallbackAfterSpeechStart
            };

        public static PushToTalkPolicy CreateDefault() => new();
    }

    [Serializable]
    public sealed class TurnTakingOptions
    {
        [field: SerializeField]
        [field: Tooltip("Choose between hands-free conversation and push-to-talk behavior for this room.")]
        public ConversationInputMode Mode { get; set; } = ConversationInputMode.HandsFree;

        [field: SerializeField]
        [field:
            Tooltip(
                "Controls automatic end-of-turn detection in Hands Free mode. Push To Talk ends the turn when the player releases the push-to-talk control.")]
        public TurnDetectionMode TurnDetection { get; set; } = TurnDetectionMode.UseDefault;

        [field: SerializeField]
        [field: Tooltip("Fine-tune how the SDK decides that the player has finished speaking.")]
        public SmartTurnSettings CustomTurnDetection { get; set; } = SmartTurnSettings.CreateDefault();

        [field: SerializeField]
        [field:
            Tooltip(
                "Controls whether backend speech-to-text starts enabled when the session begins. SDK Default is enabled for Hands Free and disabled for Push To Talk.")]
        public ServerSttInitialState InitialServerStt { get; set; } = ServerSttInitialState.UseDefault;

        [field: SerializeField]
        [field: Tooltip("Controls local microphone behavior on this device, including push-to-talk startup and optional AEC for speakerphone use.")]
        public LocalAudioPolicy LocalAudioPolicy { get; set; } = LocalAudioPolicy.CreateDefault();

        [field: SerializeField]
        [field:
            Tooltip(
                "Controls how push-to-talk behaves when talking, releasing, waiting for responses, and handling fallback rules.")]
        public PushToTalkPolicy PushToTalkPolicy { get; set; } = PushToTalkPolicy.CreateDefault();

        [field: SerializeField]
        [field:
            Tooltip(
                "Controls how character playback reacts when the player interrupts, including smooth local fading and optional client-side speech detection.")]
        public BargeInOptions BargeIn { get; set; } = BargeInOptions.CreateDefault();

        public TurnTakingOptions Clone() =>
            new()
            {
                Mode = Mode,
                TurnDetection = TurnDetection,
                CustomTurnDetection = CustomTurnDetection?.Clone() ?? SmartTurnSettings.CreateDefault(),
                InitialServerStt = InitialServerStt,
                LocalAudioPolicy = LocalAudioPolicy?.Clone() ?? LocalAudioPolicy.CreateDefault(),
                PushToTalkPolicy = PushToTalkPolicy?.Clone() ?? PushToTalkPolicy.CreateDefault(),
                BargeIn = BargeIn?.Clone() ?? BargeInOptions.CreateDefault()
            };

        public static TurnTakingOptions CreateHandsFreeDefault() => new()
        {
            Mode = ConversationInputMode.HandsFree,
            TurnDetection = TurnDetectionMode.UseDefault,
            InitialServerStt = ServerSttInitialState.UseDefault,
            LocalAudioPolicy = LocalAudioPolicy.CreateDefault(),
            PushToTalkPolicy = PushToTalkPolicy.CreateDefault(),
            BargeIn = BargeInOptions.CreateDefault()
        };

        public static TurnTakingOptions CreatePushToTalkDefault() => new()
        {
            Mode = ConversationInputMode.PushToTalk,
            TurnDetection = TurnDetectionMode.UseDefault,
            InitialServerStt = ServerSttInitialState.UseDefault,
            LocalAudioPolicy = LocalAudioPolicy.CreateDefault(),
            PushToTalkPolicy = PushToTalkPolicy.CreateDefault(),
            BargeIn = BargeInOptions.CreateDefault()
        };
    }

    [Serializable]
    public sealed class RoomSessionConnectOptions
    {
        [NonSerialized] private string _explicitAuthToken;

        [field: SerializeField]
        public TurnTakingOptions TurnTaking { get; set; } = TurnTakingOptions.CreateHandsFreeDefault();

        /// <summary>The metadata key the service reads the end user's display name from.</summary>
        internal const string EndUserNameMetadataKey = "name";

        [field: SerializeField] public string EndUserId { get; set; }

        /// <summary>
        ///     Optional display name of the end user, sent as the <c>name</c> entry of the end-user metadata.
        ///     When set it wins over a <c>name</c> in <see cref="EndUserMetadata" /> and over
        ///     <c>ConvaiPlayer.PlayerName</c>. Leading and trailing white space is removed.
        /// </summary>
        [field: SerializeField] public string EndUserName { get; set; }

        /// <summary>
        ///     Optional character_session_id to resume for the active character on this connect.
        /// </summary>
        [field: SerializeField] public string CharacterSessionId { get; set; }

        /// <summary>
        ///     Optional character_session_ids to resume for the other characters of a multi-character roster,
        ///     keyed by Character ID. The active character's id comes from <see cref="CharacterSessionId" />.
        /// </summary>
        public IReadOnlyDictionary<string, string> RosterCharacterSessionIds { get; set; }

        /// <summary>
        ///     Optional shared session key used to group multiplayer participants into the same room.
        /// </summary>
        [field: SerializeField] public string SharedSessionKey { get; set; }

        /// <summary>
        ///     Durable multi-character room identifier used when joining an existing room with
        ///     <see cref="JoinExistingMultiCharacterRoom" />.
        /// </summary>
        [field: SerializeField] public string RoomSessionId { get; set; }

        /// <summary>
        ///     Selects a topology-free human join rather than creating a roster.
        /// </summary>
        [field: SerializeField] public bool JoinExistingMultiCharacterRoom { get; set; }

        /// <summary>
        ///     Optional maximum number of participants for the shared session.
        /// </summary>
        [field: SerializeField] public int MaxNumParticipants { get; set; }

        public IReadOnlyDictionary<string, object> EndUserMetadata { get; set; }

        public RoomSessionConnectOptions Clone()
        {
            var clone = new RoomSessionConnectOptions
            {
                TurnTaking = TurnTaking?.Clone() ?? TurnTakingOptions.CreateHandsFreeDefault(),
                EndUserId = EndUserId,
                EndUserName = EndUserName,
                CharacterSessionId = CharacterSessionId,
                RosterCharacterSessionIds = RosterCharacterSessionIds == null
                    ? null
                    : new Dictionary<string, string>(RosterCharacterSessionIds),
                SharedSessionKey = SharedSessionKey,
                RoomSessionId = RoomSessionId,
                JoinExistingMultiCharacterRoom = JoinExistingMultiCharacterRoom,
                MaxNumParticipants = MaxNumParticipants,
                EndUserMetadata = EndUserMetadata == null
                    ? null
                    : new Dictionary<string, object>(EndUserMetadata)
            };

            clone._explicitAuthToken = _explicitAuthToken;
            return clone;
        }

        /// <summary>
        ///     Sets a short-lived Convai <c>apiAuthToken</c> for the next connect made with these options.
        /// </summary>
        /// <remarks>
        ///     Select Auth Token mode in Convai Project Settings first. The token is never serialized, cached or
        ///     reused: connecting with these options takes it, and a later connect needs a fresh one. A connect
        ///     with a token also needs a non-empty end-user ID and name, from these options or the providers.
        /// </remarks>
        /// <param name="authToken">The token. Leading and trailing white space is removed.</param>
        public void SetAuthToken(string authToken) =>
            _explicitAuthToken = authToken?.Trim() ?? string.Empty;

        internal bool HasExplicitAuthToken => _explicitAuthToken != null;

        internal string ConsumeExplicitAuthToken()
        {
            string authToken = _explicitAuthToken;
            _explicitAuthToken = null;
            return authToken;
        }

        internal void ClearExplicitAuthToken() => _explicitAuthToken = null;
    }
}
