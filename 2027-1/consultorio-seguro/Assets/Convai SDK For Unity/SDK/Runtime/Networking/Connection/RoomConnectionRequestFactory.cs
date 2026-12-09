using System;
using Convai.Runtime.Diagnostics;
using Convai.Runtime.Identity;
using Convai.Runtime.Networking.Session;
using System.Collections.Generic;
using Convai.CoreApi;
using Convai.Runtime.Networking.Models;
using Convai.Shared.Actions;
using Convai.Runtime.Room;
using Convai.Domain.Types;

namespace Convai.Runtime.Networking.Connection
{
    /// <summary>
    ///     Builds the canonical room-connect request shared by native and WebGL transports.
    /// </summary>
    internal static class RoomConnectionRequestFactory
    {
        private const string DynamicLlmProvider = "dynamic";

        internal static RoomSessionStartupPlan Create(
            RoomConnectRequest input,
            string videoTrackName,
            in LipSyncTransportOptions lipSyncTransportOptions,
            bool debug = false)
        {
            ConnectionIdentity identity = input?.Identity ?? throw new InvalidOperationException(
                "The connect attempt has no resolved end-user identity. The connection adapter must resolve it before calling the transport.");
            ConvaiConnectResponseLog.Clear();
            string characterId = input.CharacterId;
            string connectionType = input.ConnectionType;
            string characterSessionId = !string.IsNullOrEmpty(input.CharacterSessionId)
                ? input.CharacterSessionId
                : input.StoredSessionId;
            string endUserId = identity.EndUserId;
            IReadOnlyDictionary<string, object> endUserMetadata = identity.Metadata;
            ResolvedTurnTakingOptions turnTakingOptions = input.TurnTakingOptions;
            var roomRequest = new RoomConnectionRequest
            {
                CharacterId = input?.CharacterReference ??
                              (string.IsNullOrWhiteSpace(characterId) ? null : characterId),
                Transport = "livekit",
                ConnectionType = connectionType,
                LlmProvider = DynamicLlmProvider,
                CharacterSessionId = string.IsNullOrWhiteSpace(characterSessionId) ? null : characterSessionId,
                EndUserId = string.IsNullOrWhiteSpace(endUserId) ? null : endUserId.Trim(),
                EndUserMetadata = endUserMetadata == null || endUserMetadata.Count == 0
                    ? null
                    : new Dictionary<string, object>(endUserMetadata),
                TurnDetectionConfig = CreateTransportTurnDetectionConfig(turnTakingOptions),
                DefaultSttEnabled = turnTakingOptions?.InitialServerSttEnabled,
                VadParams = CreateTransportVadParams(input.UserVadSettings),
                EmotionConfig = input.EmotionConfig,
                Debug = debug ? true : null,
                DynamicInfo = new RoomDynamicInfo
                {
                    Text = input.KeepDynamicInfoInContext ? input.DynamicInfoText ?? string.Empty : string.Empty,
                    KeepInContext = input.KeepDynamicInfoInContext
                },
                ActionConfig = input?.ActionConfig?.Clone(),
                SceneDescription = input?.SceneDescription,
                VisionInputConfig = input.VisionInputConfig,
                // Vision On connects with video and lets the backend pick its vision path; audio rooms disable it.
                VisionPromptMode = string.Equals(connectionType, "video", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : "disabled",
                RespondModes = input.RespondModes
            };

            ApplyVideoTrackName(roomRequest, connectionType, videoTrackName);
            ApplyJoinOptions(roomRequest, input);
            RoomConnectionRequestLipSyncMapper.Apply(roomRequest, lipSyncTransportOptions);
            return new RoomSessionStartupPlan(roomRequest, input);
        }

        private static TurnDetectionConfig CreateTransportTurnDetectionConfig(
            ResolvedTurnTakingOptions turnTakingOptions)
        {
            if (turnTakingOptions == null || !turnTakingOptions.HasTurnDetectionConfig)
                return null;

            SmartTurnSettings smartTurnSettings = turnTakingOptions.SmartTurnSettings;
            return new TurnDetectionConfig
            {
                Type = "smart_turn",
                Params = new TurnDetectionParams
                {
                    StopSecs = smartTurnSettings.StopSecs,
                    PreSpeechMs = smartTurnSettings.PreSpeechMs,
                    MaxDurationSecs = smartTurnSettings.MaxDurationSecs
                }
            };
        }

        private static VadParams CreateTransportVadParams(UserVadSettings userVadSettings) =>
            (userVadSettings ?? UserVadSettings.CreateDefault()).ToTransportVadParams();

        private static void ApplyVideoTrackName(
            RoomConnectionRequest roomRequest,
            string connectionType,
            string videoTrackName)
        {
            if (!string.Equals(connectionType, "video", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(videoTrackName))
                return;

            roomRequest.VideoTrackName = videoTrackName.Trim();
        }

        private static void ApplyJoinOptions(RoomConnectionRequest roomRequest, RoomConnectRequest input)
        {
            ApplySharedSessionKey(roomRequest, input);

            if (input?.IsMultiCharacterJoin == true)
            {
                roomRequest.CharacterId = null;
                roomRequest.CharacterSessionId = null;
                roomRequest.Characters = null;
                roomRequest.RoomName = null;
                roomRequest.RoomSessionId = input.RoomSessionId;
                roomRequest.Mode = "join";
                roomRequest.SpawnAgent = null;
                roomRequest.MaxNumParticipants = null;
                return;
            }

            if (input?.IsMultiCharacterCreate == true)
            {
                roomRequest.CharacterId = null;
                roomRequest.CharacterSessionId = null;
                roomRequest.Characters = new List<RoomConnectionCharacterRequest>(
                    input.CharacterRoster);
                roomRequest.Mode = "create";
                roomRequest.SpawnAgent = true;
                roomRequest.GroupConversation = input.GroupConversation;
                ApplyMaxNumParticipants(roomRequest, input);
                return;
            }

            if (input != null && input.IsJoinRequest)
            {
                roomRequest.RoomName = input.RoomName;
                roomRequest.Mode = "join";
                roomRequest.SpawnAgent = input.SpawnAgent;
                ApplyMaxNumParticipants(roomRequest, input);
                return;
            }

            roomRequest.Mode = "create";
            roomRequest.SpawnAgent = true;
            ApplyMaxNumParticipants(roomRequest, input);
        }

        private static void ApplySharedSessionKey(RoomConnectionRequest roomRequest, RoomConnectRequest input)
        {
            string sharedSessionKey = input?.SharedSessionKey;
            if (string.IsNullOrWhiteSpace(sharedSessionKey))
                return;

            roomRequest.SharedSessionKey = sharedSessionKey.Trim();
        }

        private static void ApplyMaxNumParticipants(RoomConnectionRequest roomRequest, RoomConnectRequest input)
        {
            int? maxNumParticipants = input?.MaxNumParticipants;
            if (maxNumParticipants is int value)
                roomRequest.MaxNumParticipants = value;
        }
    }

    internal static class RoomConnectionRequestLipSyncMapper
    {
        internal static void Apply(RoomConnectionRequest roomRequest, in LipSyncTransportOptions options)
        {
            if (roomRequest == null) throw new ArgumentNullException(nameof(roomRequest));

            if (!options.IsValid)
            {
                roomRequest.BlendshapeProvider = null;
                roomRequest.BlendshapeConfig = null;
                return;
            }

            roomRequest.BlendshapeProvider = options.Provider;
            roomRequest.BlendshapeConfig = new ConvaiBlendshapeConfig(
                options.OutputFps,
                options.Format,
                options.FramesBufferDuration);
        }
    }
}
