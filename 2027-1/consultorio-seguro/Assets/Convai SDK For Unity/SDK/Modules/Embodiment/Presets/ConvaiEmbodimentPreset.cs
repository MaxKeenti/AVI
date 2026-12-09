using System;
using System.Collections.Generic;
using UnityEngine;

namespace Convai.Modules.Embodiment.Presets
{
    /// <summary>
    ///     Optional bundle of embodiment-module profiles. Modules remain independently usable;
    ///     this asset only maps stable module ids to ScriptableObject profiles.
    /// </summary>
    [CreateAssetMenu(
        fileName = "ConvaiEmbodimentPreset",
        menuName = "Convai/Embodiment/Preset",
        order = 100)]
    public sealed class ConvaiEmbodimentPreset : ScriptableObject
    {
        // No [Header] on serialized fields: ConvaiEmbodimentPresetInspector draws each of them into
        // its own named sections and never falls back to the default inspector, so a header here
        // renders nowhere and can only drift away from the section it was meant to name.
        [SerializeField]
        [Tooltip("Short identifier referenced from a ConvaiEmbodimentPresetLibrary.")]
        private string presetId = "default";

        [SerializeField, TextArea]
        [Tooltip("Human-readable description for the library picker.")]
        private string description;

        [SerializeField]
        [Tooltip("Profile entries keyed by stable embodiment module id.")]
        private List<EmbodimentProfileSlot> profileSlots = new();

        public string PresetId => presetId;
        public string Description => description;
        public IReadOnlyList<EmbodimentProfileSlot> ProfileSlots => profileSlots;

        public bool TryGetProfile(string moduleId, out ScriptableObject profile)
        {
            profile = null;
            if (string.IsNullOrWhiteSpace(moduleId) || profileSlots == null) return false;

            for (int i = 0; i < profileSlots.Count; i++)
            {
                EmbodimentProfileSlot slot = profileSlots[i];
                if (slot == null) continue;
                if (!string.Equals(slot.ModuleId, moduleId, StringComparison.OrdinalIgnoreCase)) continue;

                profile = slot.Profile;
                return true;
            }

            return false;
        }

        public void SetProfileSlots(IReadOnlyList<EmbodimentProfileSlot> slots)
        {
            profileSlots.Clear();
            if (slots == null) return;

            for (int i = 0; i < slots.Count; i++)
            {
                EmbodimentProfileSlot slot = slots[i];
                if (slot != null) profileSlots.Add(slot);
            }
        }
    }

    [Serializable]
    public sealed class EmbodimentProfileSlot
    {
        [SerializeField]
        [Tooltip("Stable id exposed by the target embodiment module.")]
        private string moduleId;

        [SerializeField]
        [Tooltip("Profile asset consumed by the target embodiment module.")]
        private ScriptableObject profile;

        public EmbodimentProfileSlot(string moduleId, ScriptableObject profile)
        {
            this.moduleId = moduleId;
            this.profile = profile;
        }

        public string ModuleId => moduleId;
        public ScriptableObject Profile => profile;
    }
}
