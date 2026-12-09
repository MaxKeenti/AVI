using System;
using Convai.CoreApi;
using UnityEngine;

namespace Convai.Runtime
{
    /// <summary>
    ///     Per-lane respond-mode defaults sent as <c>respond_modes</c> on room connect. Only the
    ///     overridable lanes are exposed: user text and voice always respond and cannot be lowered.
    /// </summary>
    [Serializable]
    public sealed class ConvaiRespondModeSettings
    {
        [SerializeField] [Tooltip("Default for a TriggerVisionAsync request that sets no respond mode. Usually Silent.")]
        private ConvaiRespondMode _vision = ConvaiRespondMode.Silent;

        [SerializeField] [Tooltip("How a dynamic-context text update affects speech. Usually Auto.")]
        private ConvaiRespondMode _contextUpdate = ConvaiRespondMode.Auto;

        [SerializeField] [Tooltip("How a Narrative Design trigger affects speech. Usually MustRespond.")]
        private ConvaiRespondMode _trigger = ConvaiRespondMode.MustRespond;

        [SerializeField] [Tooltip("How scene-metadata updates affect speech. Usually Silent.")]
        private ConvaiRespondMode _sceneMetadata = ConvaiRespondMode.Silent;

        /// <summary>
        ///     Default mode for vision triggers when the request doesn't set one (default Silent: attach the
        ///     frames, never speak).
        /// </summary>
        public ConvaiRespondMode Vision => _vision;

        /// <summary>How dynamic-context text updates affect speech (default Auto: model decides when idle).</summary>
        public ConvaiRespondMode ContextUpdate => _contextUpdate;

        /// <summary>How Narrative Design trigger messages affect speech (default MustRespond).</summary>
        public ConvaiRespondMode Trigger => _trigger;

        /// <summary>How scene-metadata updates affect speech (default Silent).</summary>
        public ConvaiRespondMode SceneMetadata => _sceneMetadata;

        /// <summary>Creates settings with the backend's default lane policy.</summary>
        public static ConvaiRespondModeSettings CreateDefault() => new();

        /// <summary>Copies these settings.</summary>
        public ConvaiRespondModeSettings Clone() =>
            new()
            {
                _vision = _vision,
                _contextUpdate = _contextUpdate,
                _trigger = _trigger,
                _sceneMetadata = _sceneMetadata
            };

        /// <summary>Converts to the wire DTO sent on connect. User text/audio lanes are never included.</summary>
        public RoomRespondModesConfig ToRoomRespondModesConfig() =>
            new()
            {
                Vision = _vision.ToWireString(),
                ContextUpdate = _contextUpdate.ToWireString(),
                Trigger = _trigger.ToWireString(),
                SceneMetadata = _sceneMetadata.ToWireString()
            };
    }
}
