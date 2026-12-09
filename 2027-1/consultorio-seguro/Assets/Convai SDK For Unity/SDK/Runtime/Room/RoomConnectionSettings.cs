using Convai.CoreApi;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Types;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Networking.Models;
using Convai.Runtime.Networking.Session;

namespace Convai.Runtime.Room
{
    /// <summary>
    /// Authored connection settings. The Unity view reads the serialized settings at their original
    /// resolution points; tests supply values. This view never contains mutable session state.
    /// </summary>
    internal class RoomConnectionSettings
    {
        public virtual ConvaiConnectionType ConnectionType { get; set; } = ConvaiConnectionType.Audio;
        public virtual string CoreServerUrl { get; set; }
        public virtual string ResumeEnvironment { get; set; }
        public virtual string ResumeDeveloperNamespace { get; set; }
        public virtual TurnTakingOptions TurnTakingOptions { get; set; } = TurnTakingOptions.CreateHandsFreeDefault();
        public virtual bool ConfiguredMicrophoneAllowed => TurnTakingOptions?.LocalAudioPolicy?.AllowMicrophone ?? true;
        public virtual UserVadSettings UserVadSettings { get; set; } = UserVadSettings.CreateDefault();
        public virtual RoomVisionInputConfig VisionInputConfig { get; set; }
        public virtual RoomRespondModesConfig RespondModes { get; set; }
        public virtual ReconnectPolicy ReconnectPolicy { get; set; } = ReconnectPolicy.Default;
    }

    /// <summary>
    /// Synchronous Unity effects at connection boundaries. The connection module owns all state;
    /// the host owns composition, media preparation and the existing scene notifications.
    /// </summary>
    internal class RoomConnectionHost
    {
        public virtual bool CanConnect => true;
        public virtual bool PrepareConnection() => true;
        public virtual void ResetBargeIn() { }
        public virtual void Connecting() { }
        public virtual void StateChanged(SessionStateChanged change) { }
        public virtual void JoinAttemptStarting(RoomConnectRequest options) { }
        public virtual void ResetConnectionEffects() { }
        public virtual void ObserveConnectedRoom() { }
        public virtual void RequestMicrophoneStart() { }
        public virtual void StartGroupConversation() { }
        public virtual void ConnectionFailed(ConnectionFailure failure) { }
        public virtual void Disconnected() { }
        public virtual void PrepareVoiceProcessing(ResolvedTurnTakingOptions options) { }
        public virtual void ReleaseVoiceProcessing() { }
        public virtual void ConversationInputModeChanged(ConversationInputMode mode) { }
        public virtual void MicrophoneAllowedChanged(bool allowed) { }
    }
}
