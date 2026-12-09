using Convai.Editor.Inspectors.Framework;
using Convai.Runtime.GroupConversation.Simulation;
using UnityEditor;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Convai editor for <see cref="ConvaiGroupConversationSimulator" /> — the offline stand-in for the group
    ///     conversation server.
    /// </summary>
    [CustomEditor(typeof(ConvaiGroupConversationSimulator))]
    internal sealed class ConvaiGroupConversationSimulatorEditor : ConvaiInspectorEditor
    {
        protected override string Title => "Group Conversation Simulator";
        protected override string Subtitle => "Offline rehearsal server";

        protected override string Purpose =>
            "Rehearses the group conversation in Play Mode with no backend: a simulated server runs the " +
            "conversation with placeholder lines, and the push-to-talk key joins it. It runs in the Editor and " +
            "development builds while the room is not connected, and does nothing in release builds.";
    }
}
