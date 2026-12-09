
namespace Convai.Runtime.Room
{
    internal sealed class ResolvedTurnTakingOptions
    {
        public ResolvedTurnTakingOptions(
            ConversationInputMode mode,
            SmartTurnSettings smartTurnSettings,
            bool initialServerSttEnabled,
            bool enableAcousticEchoCancellation,
            PushToTalkMicStartupMode pushToTalkStartupMode,
            bool interruptBotOnPress,
            bool requireTurnCompletionBeforeNextPress,
            int turnCompletionTimeoutMs,
            int releaseTailMs,
            bool allowSpeechStoppedFallbackAfterSpeechStart,
            bool smoothInterruption,
            float bargeInFadeOutSeconds,
            ClientBargeInMode clientBargeInMode,
            bool enableNoiseSuppression = true,
            bool enableAutomaticGainControl = false,
            bool microphoneAllowed = true)
        {
            MicrophoneAllowed = microphoneAllowed;
            Mode = mode;
            SmartTurnSettings = smartTurnSettings?.Clone();
            InitialServerSttEnabled = initialServerSttEnabled;
            EnableAcousticEchoCancellation = enableAcousticEchoCancellation;
            EnableNoiseSuppression = enableNoiseSuppression;
            EnableAutomaticGainControl = enableAutomaticGainControl;
            PushToTalkStartupMode = pushToTalkStartupMode;
            InterruptBotOnPress = interruptBotOnPress;
            RequireTurnCompletionBeforeNextPress = requireTurnCompletionBeforeNextPress;
            TurnCompletionTimeoutMs = turnCompletionTimeoutMs;
            ReleaseTailMs = releaseTailMs;
            AllowSpeechStoppedFallbackAfterSpeechStart = allowSpeechStoppedFallbackAfterSpeechStart;
            SmoothInterruption = smoothInterruption;
            BargeInFadeOutSeconds = bargeInFadeOutSeconds;
            ClientBargeInMode = clientBargeInMode;
        }

        public ConversationInputMode Mode { get; }
        public SmartTurnSettings SmartTurnSettings { get; }
        public bool InitialServerSttEnabled { get; }
        public bool EnableAcousticEchoCancellation { get; }
        public bool EnableNoiseSuppression { get; }
        public bool EnableAutomaticGainControl { get; }
        public PushToTalkMicStartupMode PushToTalkStartupMode { get; }
        public bool InterruptBotOnPress { get; }
        public bool RequireTurnCompletionBeforeNextPress { get; }
        public int TurnCompletionTimeoutMs { get; }
        public int ReleaseTailMs { get; }
        public bool AllowSpeechStoppedFallbackAfterSpeechStart { get; }
        public bool SmoothInterruption { get; }
        public float BargeInFadeOutSeconds { get; }
        public ClientBargeInMode ClientBargeInMode { get; }

        /// <summary>
        ///     Whether the session may open the microphone: <see cref="LocalAudioPolicy.AllowMicrophone" />, or what
        ///     <see cref="ConvaiRoomManager.SetMicrophoneAllowed" /> last chose for the session. False is a text-only
        ///     session.
        /// </summary>
        public bool MicrophoneAllowed { get; }

        public bool HasTurnDetectionConfig => SmartTurnSettings != null;

        /// <summary>
        ///     Whether the microphone opens by itself once the session is connected. Never for a text-only session,
        ///     which is also what keeps the platform voice-processing session from being entered for it.
        /// </summary>
        public bool ShouldAutoStartMicrophoneAfterConnect =>
            MicrophoneAllowed &&
            (Mode == ConversationInputMode.HandsFree || PushToTalkStartupMode == PushToTalkMicStartupMode.PrewarmMuted);

        public bool ShouldStartMutedAfterAutoStart =>
            Mode == ConversationInputMode.PushToTalk &&
            PushToTalkStartupMode == PushToTalkMicStartupMode.PrewarmMuted;

        /// <summary>These options with <see cref="MicrophoneAllowed" /> replaced; this instance when it already matches.</summary>
        public ResolvedTurnTakingOptions WithMicrophoneAllowed(bool microphoneAllowed) =>
            microphoneAllowed == MicrophoneAllowed
                ? this
                : new ResolvedTurnTakingOptions(
                    Mode,
                    SmartTurnSettings,
                    InitialServerSttEnabled,
                    EnableAcousticEchoCancellation,
                    PushToTalkStartupMode,
                    InterruptBotOnPress,
                    RequireTurnCompletionBeforeNextPress,
                    TurnCompletionTimeoutMs,
                    ReleaseTailMs,
                    AllowSpeechStoppedFallbackAfterSpeechStart,
                    SmoothInterruption,
                    BargeInFadeOutSeconds,
                    ClientBargeInMode,
                    EnableNoiseSuppression,
                    EnableAutomaticGainControl,
                    microphoneAllowed);

        public static ResolvedTurnTakingOptions DefaultHandsFree { get; } =
            TurnTakingOptionsResolver.Resolve(null, null);
    }

    internal static class TurnTakingOptionsResolver
    {
        internal static TurnTakingOptions ResolveSourceOptions(
            TurnTakingOptions configuredOptions,
            RoomSessionConnectOptions connectOptions)
        {
            TurnTakingOptions source = connectOptions?.TurnTaking?.Clone() ??
                                       configuredOptions?.Clone() ??
                                       TurnTakingOptions.CreateHandsFreeDefault();

            // Connect options replace the room's turn-taking settings as a whole, and they carry default
            // settings even when the caller only meant to name the player. A room that turned the microphone
            // off must not get it back that way: its setting is a floor that connect options can keep or
            // lower, never raise. ConvaiManager.Audio.SetMicrophoneAllowed(true) is how it is opened.
            if (configuredOptions?.LocalAudioPolicy is { AllowMicrophone: false })
            {
                source.LocalAudioPolicy ??= LocalAudioPolicy.CreateDefault();
                source.LocalAudioPolicy.AllowMicrophone = false;
            }

            return source;
        }

        internal static ResolvedTurnTakingOptions Resolve(
            TurnTakingOptions configuredOptions,
            RoomSessionConnectOptions connectOptions) =>
            ResolveFromSource(ResolveSourceOptions(configuredOptions, connectOptions));

        internal static ResolvedTurnTakingOptions ResolveFromSource(TurnTakingOptions source)
        {
            source = source?.Clone() ?? TurnTakingOptions.CreateHandsFreeDefault();
            source.CustomTurnDetection ??= SmartTurnSettings.CreateDefault();
            source.LocalAudioPolicy ??= LocalAudioPolicy.CreateDefault();
            source.PushToTalkPolicy ??= PushToTalkPolicy.CreateDefault();
            source.BargeIn ??= BargeInOptions.CreateDefault();

            SmartTurnSettings smartTurnSettings = ResolveTurnDetection(source);
            bool initialServerSttEnabled = ResolveInitialServerStt(source);
            PushToTalkPolicy pushToTalkPolicy = source.PushToTalkPolicy;
            LocalAudioPolicy localAudioPolicy = source.LocalAudioPolicy;
            BargeInOptions bargeIn = source.BargeIn;
            int timeoutMs = pushToTalkPolicy.TurnCompletionTimeoutMs;
            int releaseTailMs = UnityEngine.Mathf.Clamp(
                pushToTalkPolicy.ReleaseTailMs,
                0,
                PushToTalkPolicy.MaximumReleaseTailMs);

            return new ResolvedTurnTakingOptions(
                source.Mode,
                smartTurnSettings,
                initialServerSttEnabled,
                localAudioPolicy.EnableAcousticEchoCancellation,
                localAudioPolicy.PushToTalkStartupMode,
                pushToTalkPolicy.InterruptBotOnPress,
                pushToTalkPolicy.RequireTurnCompletionBeforeNextPress,
                timeoutMs,
                releaseTailMs,
                pushToTalkPolicy.AllowSpeechStoppedFallbackAfterSpeechStart,
                bargeIn.SmoothInterruption,
                UnityEngine.Mathf.Clamp(
                    bargeIn.FadeOutSeconds,
                    BargeInOptions.MinimumFadeOutSeconds,
                    BargeInOptions.MaximumFadeOutSeconds),
                bargeIn.ClientDetection,
                localAudioPolicy.EnableNoiseSuppression,
                localAudioPolicy.EnableAutomaticGainControl,
                localAudioPolicy.AllowMicrophone);
        }

        private static SmartTurnSettings ResolveTurnDetection(TurnTakingOptions source)
        {
            if (source.Mode == ConversationInputMode.PushToTalk)
                return null;

            switch (source.TurnDetection)
            {
                case TurnDetectionMode.Custom:
                    return source.CustomTurnDetection?.Clone() ?? SmartTurnSettings.CreateDefault();
                case TurnDetectionMode.Disabled:
                    return null;
                case TurnDetectionMode.UseDefault:
                default:
                    return source.Mode == ConversationInputMode.HandsFree
                        ? SmartTurnSettings.CreateDefault()
                        : null;
            }
        }

        private static bool ResolveInitialServerStt(TurnTakingOptions source)
        {
            switch (source.InitialServerStt)
            {
                case ServerSttInitialState.Enabled:
                    return true;
                case ServerSttInitialState.Disabled:
                    return false;
                case ServerSttInitialState.UseDefault:
                default:
                    return source.Mode == ConversationInputMode.HandsFree;
            }
        }
    }
}
