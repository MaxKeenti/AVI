using Convai.Domain.Abstractions;
using Convai.Domain.EventSystem;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Room;
using Convai.Shared.Notifications;

namespace Convai.Runtime.Core.DependencyInjection
{
    /// <summary>
    ///     Services the active <see cref="ConvaiManager" /> gives to scene-level SDK components that register
    ///     with <see cref="ConvaiSceneComponents" />.
    /// </summary>
    /// <remarks>
    ///     Built by the manager's runtime host. <see cref="Notifications" /> is null when the default
    ///     notification service is turned off; a test bundle may leave any member null.
    /// </remarks>
    internal interface IConvaiSceneServices
    {
        /// <summary>The manager whose facades, conversation state and player these services belong to.</summary>
        ConvaiManager Manager { get; }

        IEventHub EventHub { get; }
        IAgentRegistry AgentRegistry { get; }
        IConvaiRoomConnectionService RoomConnection { get; }
        IConvaiRoomAudioService RoomAudio { get; }
        IConvaiSettingsPanelController SettingsPanel { get; }
        IConvaiRuntimeSettingsService RuntimeSettings { get; }
        IMicrophoneDeviceService MicrophoneDevices { get; }
        IConvaiPermissionService Permissions { get; }
        IConvaiNotificationService Notifications { get; }
    }
}
