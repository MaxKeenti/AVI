using Convai.Domain.Abstractions;
using Convai.Domain.EventSystem;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Room;
using Convai.Shared.Notifications;

namespace Convai.Runtime.Core.DependencyInjection
{
    /// <summary>Concrete <see cref="IConvaiSceneServices" />; every member is optional.</summary>
    internal sealed class ConvaiSceneServices : IConvaiSceneServices
    {
        /// <summary>No manager: what components receive when the manager they were bound to goes away.</summary>
        internal static readonly ConvaiSceneServices Empty = new();

        public ConvaiSceneServices(
            ConvaiManager manager = null,
            IEventHub eventHub = null,
            IAgentRegistry agentRegistry = null,
            IConvaiRoomConnectionService roomConnection = null,
            IConvaiSettingsPanelController settingsPanel = null,
            IConvaiRuntimeSettingsService runtimeSettings = null,
            IMicrophoneDeviceService microphoneDevices = null,
            IConvaiPermissionService permissions = null,
            IConvaiNotificationService notifications = null,
            IConvaiRoomAudioService roomAudio = null)
        {
            Manager = manager;
            EventHub = eventHub;
            AgentRegistry = agentRegistry;
            RoomConnection = roomConnection;
            SettingsPanel = settingsPanel;
            RuntimeSettings = runtimeSettings;
            MicrophoneDevices = microphoneDevices;
            Permissions = permissions;
            Notifications = notifications;
            RoomAudio = roomAudio;
        }

        public ConvaiManager Manager { get; }
        public IEventHub EventHub { get; }
        public IAgentRegistry AgentRegistry { get; }
        public IConvaiRoomConnectionService RoomConnection { get; }
        public IConvaiRoomAudioService RoomAudio { get; }
        public IConvaiSettingsPanelController SettingsPanel { get; }
        public IConvaiRuntimeSettingsService RuntimeSettings { get; }
        public IMicrophoneDeviceService MicrophoneDevices { get; }
        public IConvaiPermissionService Permissions { get; }
        public IConvaiNotificationService Notifications { get; }
    }
}
