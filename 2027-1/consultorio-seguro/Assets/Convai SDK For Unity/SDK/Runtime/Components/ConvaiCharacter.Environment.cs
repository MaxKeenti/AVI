using LogLevel = Convai.Domain.Logging.LogLevel;
using System;
using System.Collections.Generic;
using Convai.Runtime.Room;
using Convai.Runtime.SceneMetadata;
using RtviSceneMetadata = Convai.Runtime.Protocol.Messages.SceneMetadata;

namespace Convai.Runtime.Components
{
    public partial class ConvaiCharacter
    {
        // The scene description the room holds for this character: what its connect request carried, then
        // each update the room accepted. Null when unknown, so the first flush sends the whole list.
        private List<RtviSceneMetadata> _roomSceneMetadata;
        private bool _hasPendingSceneMetadataSync;

        internal void MarkPendingSceneMetadataSync()
        {
            _hasPendingSceneMetadataSync = true;
            ScheduleDynamicContextFlush();
        }

        /// <summary>
        ///     Records the scene metadata this character's connect request carried. The request travels over
        ///     HTTP, so a scene of any size arrives whole; afterwards only a change is sent, as a data message.
        /// </summary>
        internal void SetConnectSceneMetadata(List<RtviSceneMetadata> metadata) => _roomSceneMetadata = metadata;

        internal void SeedWorldObjectTrackedState(ConvaiWorldObject metadata)
        {
            if (metadata == null) return;
            metadata.SeedTrackedStateOntoCharacter(this);
        }

        private void SeedAllWorldObjectTrackedState()
        {
            if (ConvaiWorldObjectRegistry.Count > 0) ConvaiWorldObjectPollDriver.EnsureStarted();
            ConvaiWorldObject[] objects = ConvaiWorldObjectRegistry.GetAllMetadata();
            for (int i = 0; i < objects.Length; i++)
            {
                if (objects[i] != null)
                    objects[i].SeedTrackedStateOntoCharacter(this);
            }
        }

        private void ClearEnvironmentSnapshotAtConnect()
        {
            _roomSceneMetadata = null;
            _hasPendingSceneMetadataSync = false;
        }

        /// <summary>
        ///     Sends every world object's name and description when they differ from what the room holds.
        /// </summary>
        /// <remarks>
        ///     Action targets are sent here too. The service shows an action config's objects to the model
        ///     only while the character has actions, so leaving them out of the scene description lost their
        ///     descriptions for a character without any.
        /// </remarks>
        private void FlushPendingSceneMetadata()
        {
            if (!_hasPendingSceneMetadataSync || ConnectionService is not IConvaiRoomConnectionService roomService)
                return;

            if (!CanSendDynamicContext || !roomService.IsConnected)
                return;

            List<RtviSceneMetadata> payload = ConvaiWorldObjectRegistry.GetSceneMetadataList();
            _hasPendingSceneMetadataSync = false;

            if (SameSceneMetadata(payload, _roomSceneMetadata)) return;

            ServerCommandStatus? unsent = ServerCommandResult.UnsentStatus(roomService.UpdateSceneMetadata(this, payload));
            if (unsent != null)
            {
                // Refused by the connected room, which has logged it; a retry would be refused again. The room
                // keeps the list it had.
                if (!IsHeld(unsent)) return;

                _hasPendingSceneMetadataSync = true;
                if (unsent == ServerCommandStatus.NotConnected && Logger?.IsEnabled(LogLevel.Warning) == true)
                    Logger?.Warning(
                    $"[{_characterName}] Failed to send post-connect scene metadata update");
            }
            else _roomSceneMetadata = payload;
        }

        // An unknown room list counts as empty, so an empty scene sends nothing until something appears.
        private static bool SameSceneMetadata(List<RtviSceneMetadata> current, List<RtviSceneMetadata> room)
        {
            if (current.Count != (room?.Count ?? 0)) return false;

            for (int i = 0; i < current.Count; i++)
            {
                if (!string.Equals(current[i]?.Name, room[i]?.Name, StringComparison.Ordinal) ||
                    !string.Equals(current[i]?.Description, room[i]?.Description, StringComparison.Ordinal))
                    return false;
            }

            return true;
        }
    }
}
