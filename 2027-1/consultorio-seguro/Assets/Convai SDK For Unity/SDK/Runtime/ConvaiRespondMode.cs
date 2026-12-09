namespace Convai.Runtime
{
    /// <summary>
    ///     How an input lane (dynamic-context updates, vision frames, triggers, scene metadata)
    ///     should affect the character's speech. Maps to the backend <c>run_llm</c> policy and is
    ///     the single respond-mode vocabulary across dynamic context and dynamic vision.
    /// </summary>
    public enum ConvaiRespondMode
    {
        /// <summary>Absorb into awareness; never speak (<c>run_llm = false</c>).</summary>
        Silent = 0,

        /// <summary>Let the model decide whether to speak; it may abstain (<c>run_llm = auto</c>).</summary>
        Auto = 1,

        /// <summary>Always produce speech (<c>run_llm = true</c>).</summary>
        MustRespond = 2
    }

    /// <summary>
    ///     The runtime-adjustable input lanes whose respond mode can be changed mid-session via
    ///     <see cref="Convai.Runtime.Components.ConvaiManager.UpdateRespondModeAsync" />.
    ///     User text and voice always respond and cannot be changed.
    /// </summary>
    public enum ConvaiRespondModeLane
    {
        /// <summary>
        ///     Vision triggers that set no respond mode (backend modality <c>vision</c>). Sampled frames never
        ///     start a reply on their own.
        /// </summary>
        Vision = 0,

        /// <summary>Dynamic-context text updates (backend modality <c>context_update</c>).</summary>
        ContextUpdate = 1,

        /// <summary>Narrative Design trigger messages, such as <c>NarrativeDesign.InvokeTrigger</c> (backend modality <c>trigger</c>).</summary>
        Trigger = 2,

        /// <summary>Scene-metadata updates (backend modality <c>scene_metadata</c>).</summary>
        SceneMetadata = 3
    }

    /// <summary>Conversions between <see cref="ConvaiRespondModeLane" /> and its backend modality strings.</summary>
    public static class ConvaiRespondModeLaneExtensions
    {
        /// <summary>Maps a runtime-adjustable lane to the exact backend modality string.</summary>
        public static string ToWireString(this ConvaiRespondModeLane lane) =>
            lane switch
            {
                ConvaiRespondModeLane.ContextUpdate => "context_update",
                ConvaiRespondModeLane.Trigger => "trigger",
                ConvaiRespondModeLane.SceneMetadata => "scene_metadata",
                _ => "vision"
            };
    }

    /// <summary>Conversions between <see cref="ConvaiRespondMode" /> and its backend wire strings.</summary>
    public static class ConvaiRespondModeExtensions
    {
        /// <summary>Maps a respond mode to the exact backend wire string.</summary>
        public static string ToWireString(this ConvaiRespondMode mode) =>
            mode switch
            {
                ConvaiRespondMode.Auto => "auto",
                ConvaiRespondMode.MustRespond => "must_respond",
                _ => "silent"
            };

        /// <summary>
        ///     Parses a backend wire string (<c>silent</c>, <c>auto</c>, <c>must_respond</c>; whitespace
        ///     and case tolerant) back into a respond mode. Returns false for anything else.
        /// </summary>
        public static bool TryParseWireString(string value, out ConvaiRespondMode mode)
        {
            switch (value?.Trim().ToLowerInvariant())
            {
                case "silent":
                    mode = ConvaiRespondMode.Silent;
                    return true;
                case "auto":
                    mode = ConvaiRespondMode.Auto;
                    return true;
                case "must_respond":
                    mode = ConvaiRespondMode.MustRespond;
                    return true;
                default:
                    mode = ConvaiRespondMode.Silent;
                    return false;
            }
        }
    }
}
