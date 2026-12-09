using System;
using System.Collections.Generic;
using System.Linq;
using Convai.CoreApi;
using Convai.Runtime.Identity;
using Convai.Runtime.Room;
using Convai.Shared.Actions;

namespace Convai.Runtime.Networking.Models
{
    /// <summary>
    ///     One resolved connect invocation. Retry changes produce another value; mutable input and transport
    ///     objects never share the value's private snapshots. Credentials remain with the transport.
    /// </summary>
    public sealed class RoomConnectRequest
    {
        private RoomJoinOptions _joinOptions;
        private IReadOnlyList<RoomConnectionCharacterRequest> _characterRoster;
        private readonly ConnectionIdentity _identity;
        private readonly ResolvedTurnTakingOptions _turnTakingOptions;
        private readonly UserVadSettings _userVadSettings;
        private readonly RoomEmotionConfig _emotionConfig;
        private readonly ConvaiActionConfig _actionConfig;
        private List<ConvaiActionObjectDefinition> _sceneDescription;
        private readonly RoomVisionInputConfig _visionInputConfig;
        private readonly RoomRespondModesConfig _respondModes;
        private GroupConversationConnectRequest _groupConversation;

        internal RoomConnectRequest(
            string connectionType,
            string coreServerUrl,
            string characterId,
            string storedSessionId = null,
            bool enableSessionResume = false,
            string dynamicInfoText = "",
            bool keepDynamicInfoInContext = false,
            RoomJoinOptions joinOptions = null,
            ConnectionIdentity identity = null,
            ResolvedTurnTakingOptions turnTakingOptions = null,
            UserVadSettings userVadSettings = null,
            RoomEmotionConfig emotionConfig = null,
            string characterReference = null,
            string resumeServiceScope = null,
            string sharedSessionKey = null,
            string roomSessionId = null,
            bool joinExistingMultiCharacterRoom = false,
            IReadOnlyList<RoomConnectionCharacterRequest> characterRoster = null,
            int? maxNumParticipants = null,
            ConvaiActionConfig actionConfig = null,
            List<ConvaiActionObjectDefinition> sceneDescription = null,
            RoomVisionInputConfig visionInputConfig = null,
            RoomRespondModesConfig respondModes = null,
            GroupConversationConnectRequest groupConversation = null)
        {
            ConnectionType = connectionType;
            CoreServerUrl = coreServerUrl;
            CharacterId = characterId;
            StoredSessionId = storedSessionId;
            EnableSessionResume = enableSessionResume;
            DynamicInfoText = dynamicInfoText;
            KeepDynamicInfoInContext = keepDynamicInfoInContext;
            _joinOptions = joinOptions == null ? null : new RoomJoinOptions(joinOptions.RoomName,
                joinOptions.CharacterSessionId, joinOptions.SpawnAgent, joinOptions.MaxNumParticipants, joinOptions.CharacterId);
            _identity = Copy(identity);
            _turnTakingOptions = Copy(turnTakingOptions ?? ResolvedTurnTakingOptions.DefaultHandsFree);
            _userVadSettings = userVadSettings?.Clone();
            _emotionConfig = Copy(emotionConfig);
            CharacterReference = characterReference;
            ResumeServiceScope = resumeServiceScope;
            SharedSessionKey = sharedSessionKey;
            RoomSessionId = roomSessionId;
            IsMultiCharacterJoin = joinExistingMultiCharacterRoom;
            _characterRoster = CopyRoster(characterRoster);
            MaxNumParticipants = maxNumParticipants ?? joinOptions?.MaxNumParticipants;
            _actionConfig = Copy(actionConfig);
            _sceneDescription = sceneDescription?.ConvertAll(item => item?.Clone());
            _visionInputConfig = Copy(visionInputConfig);
            _respondModes = Copy(respondModes);
            _groupConversation = Copy(groupConversation);
        }

        public string ConnectionType { get; }
        public string CoreServerUrl { get; }
        public string CharacterId { get; }
        public string StoredSessionId { get; private set; }
        public bool EnableSessionResume { get; }
        public string DynamicInfoText { get; }
        public bool KeepDynamicInfoInContext { get; }
        /// <summary>The authored join inputs, without resolved transport state.</summary>
        public RoomJoinOptions JoinOptions => _joinOptions;
        internal string RoomName => _joinOptions?.RoomName;
        internal string CharacterSessionId => _joinOptions?.CharacterSessionId;
        internal bool SpawnAgent => _joinOptions?.SpawnAgent ?? true;
        internal int? MaxNumParticipants { get; }
        /// <summary>Join intent, including topology-free joins and roster creates inside the rejoin window.</summary>
        public bool IsJoinRequest => !string.IsNullOrEmpty(RoomName) || IsMultiCharacterJoin;
        internal bool IsMultiCharacterJoin { get; private set; }
        internal bool IsMultiCharacterCreate => _characterRoster != null;
        internal bool MayJoinRunningAgent => (IsJoinRequest && !SpawnAgent) || !string.IsNullOrWhiteSpace(SharedSessionKey);
        internal string CharacterReference { get; }
        internal string ResumeServiceScope { get; }
        internal string SharedSessionKey { get; }
        internal string RoomSessionId { get; private set; }
        internal string EndUserId => _identity?.EndUserId;
        internal ConnectionIdentity Identity => Copy(_identity);
        internal ResolvedTurnTakingOptions TurnTakingOptions => Copy(_turnTakingOptions);
        internal UserVadSettings UserVadSettings => _userVadSettings?.Clone();
        internal RoomEmotionConfig EmotionConfig => Copy(_emotionConfig);
        internal IReadOnlyList<RoomConnectionCharacterRequest> CharacterRoster => CopyRoster(_characterRoster);
        internal ConvaiActionConfig ActionConfig => Copy(_actionConfig);
        internal List<ConvaiActionObjectDefinition> SceneDescription => _sceneDescription?.ConvertAll(item => item?.Clone());
        internal RoomVisionInputConfig VisionInputConfig => Copy(_visionInputConfig);
        internal RoomRespondModesConfig RespondModes => Copy(_respondModes);
        internal GroupConversationConnectRequest GroupConversation => Copy(_groupConversation);

        internal RoomConnectRequest WithStoredSessionId(string sessionId)
        {
            if (StoredSessionId == sessionId) return this;
            var copy = (RoomConnectRequest)MemberwiseClone();
            copy.StoredSessionId = sessionId;
            return copy;
        }

        internal RoomConnectRequest WithResumeIds(string sessionId, IReadOnlyList<RoomConnectionCharacterRequest> roster)
        {
            var copy = (RoomConnectRequest)MemberwiseClone();
            copy._joinOptions = new RoomJoinOptions(RoomName, sessionId, SpawnAgent, _joinOptions?.MaxNumParticipants,
                _joinOptions?.CharacterId);
            copy.StoredSessionId = null;
            copy._characterRoster = CopyRoster(roster);
            return copy;
        }

        internal RoomConnectRequest AsCreate(string sessionId, List<ConvaiActionObjectDefinition> sceneDescription)
        {
            var copy = (RoomConnectRequest)MemberwiseClone();
            copy._joinOptions = RoomJoinOptions.CreateNew(sessionId, _joinOptions?.MaxNumParticipants);
            copy.IsMultiCharacterJoin = false;
            copy.RoomSessionId = null;
            copy._characterRoster = null;
            copy._groupConversation = null;
            copy._sceneDescription = sceneDescription?.ConvertAll(item => item?.Clone());
            return copy;
        }

        internal string FormatModeLogMessage(string prefix = null)
        {
            string message = IsJoinRequest
                ? $"Room join mode: room={RoomName}, spawnAgent={SpawnAgent}"
                : "Room create mode (new room)";
            return string.IsNullOrWhiteSpace(prefix) ? message : $"{prefix} {message}";
        }

        private static ConnectionIdentity Copy(ConnectionIdentity identity) => identity == null ? null :
            ConnectionIdentity.Create(identity.EndUserId, identity.Metadata);

        private static IReadOnlyList<RoomConnectionCharacterRequest> CopyRoster(
            IReadOnlyList<RoomConnectionCharacterRequest> roster) => roster?.Select(Copy).ToArray();

        private static ConvaiActionConfig Copy(ConvaiActionConfig value) => value == null ? null : new ConvaiActionConfig
        {
            Actions = value.Actions == null ? null : new List<string>(value.Actions),
            Objects = value.Objects?.ConvertAll(item => item?.Clone()),
            Characters = value.Characters?.ConvertAll(item => item?.Clone()),
            CurrentAttentionObject = value.CurrentAttentionObject
        };

        private static ResolvedTurnTakingOptions Copy(ResolvedTurnTakingOptions value) => value == null ? null :
            new(value.Mode, value.SmartTurnSettings, value.InitialServerSttEnabled,
                value.EnableAcousticEchoCancellation, value.PushToTalkStartupMode, value.InterruptBotOnPress,
                value.RequireTurnCompletionBeforeNextPress, value.TurnCompletionTimeoutMs, value.ReleaseTailMs,
                value.AllowSpeechStoppedFallbackAfterSpeechStart, value.SmoothInterruption, value.BargeInFadeOutSeconds,
                value.ClientBargeInMode, value.EnableNoiseSuppression, value.EnableAutomaticGainControl, value.MicrophoneAllowed);

        private static RoomEmotionConfig Copy(RoomEmotionConfig value) => value == null ? null :
            new RoomEmotionConfig
            {
                Provider = value.Provider
            };

        private static RoomVisionInputConfig Copy(RoomVisionInputConfig value) => value == null ? null :
            new RoomVisionInputConfig
            {
                Enabled = value.Enabled,
                SampleIntervalSecs = value.SampleIntervalSecs,
                FramesPerTurn = value.FramesPerTurn,
                BufferFrames = value.BufferFrames,
                SamplingWindows = value.SamplingWindows?.ConvertAll(item => Copy(item)),
                StalenessSeconds = value.StalenessSeconds,
                MaxResolution = value.MaxResolution,
                ReplacePreviousVisionContext = value.ReplacePreviousVisionContext
            };

        private static RoomVisionSamplingWindow Copy(RoomVisionSamplingWindow value) => value == null ? null :
            new RoomVisionSamplingWindow
            {
                Count = value.Count,
                IntervalMs = value.IntervalMs
            };

        private static RoomRespondModesConfig Copy(RoomRespondModesConfig value) => value == null ? null :
            new RoomRespondModesConfig
            {
                Text = value.Text,
                Audio = value.Audio,
                Vision = value.Vision,
                ContextUpdate = value.ContextUpdate,
                Trigger = value.Trigger,
                SceneMetadata = value.SceneMetadata
            };

        private static GroupConversationConnectRequest Copy(GroupConversationConnectRequest value) => value == null ? null :
            new GroupConversationConnectRequest
            {
                Version = value.Version,
                Player = Copy(value.Player),
                Scene = Copy(value.Scene),
                Spatial = Copy(value.Spatial),
                Timing = Copy(value.Timing)
            };

        private static GroupConversationPlayer Copy(GroupConversationPlayer value) => value == null ? null :
            new GroupConversationPlayer
            {
                DisplayName = value.DisplayName
            };

        private static GroupConversationScene Copy(GroupConversationScene value) => value == null ? null :
            new GroupConversationScene
            {
                Brief = value.Brief,
                Topics = value.Topics?.ConvertAll(item => Copy(item))
            };

        private static GroupConversationTopic Copy(GroupConversationTopic value) => value == null ? null :
            new GroupConversationTopic
            {
                Id = value.Id,
                Text = value.Text,
                StarterCharacterId = value.StarterCharacterId
            };

        private static GroupConversationSpatialOverrides Copy(GroupConversationSpatialOverrides value) => value == null ? null :
            new GroupConversationSpatialOverrides
            {
                HearingRangeM = value.HearingRangeM,
                PauseHysteresisM = value.PauseHysteresisM,
                AddressRadiusM = value.AddressRadiusM,
                GroupRadiusM = value.GroupRadiusM,
                GazeDwellThreshold = value.GazeDwellThreshold
            };

        private static GroupConversationTimingOverrides Copy(GroupConversationTimingOverrides value) => value == null ? null :
            new GroupConversationTimingOverrides
            {
                LullSeconds = value.LullSeconds,
                PlayerReplyWaitSeconds = value.PlayerReplyWaitSeconds,
                ReplyToQuestionWindowSeconds = value.ReplyToQuestionWindowSeconds,
                EmptyTranscriptTimeoutSeconds = value.EmptyTranscriptTimeoutSeconds,
                GreetingReentrySeconds = value.GreetingReentrySeconds,
                LineTimeoutSeconds = value.LineTimeoutSeconds
            };

        private static RoomConnectionCharacterRequest Copy(RoomConnectionCharacterRequest value) => value == null ? null :
            new RoomConnectionCharacterRequest
            {
                CharacterId = value.CharacterId,
                CharacterSessionId = value.CharacterSessionId,
                ActionConfig = Copy(value.ActionConfig),
                Aliases = value.Aliases?.ConvertAll(item => item)
            };
    }
}
