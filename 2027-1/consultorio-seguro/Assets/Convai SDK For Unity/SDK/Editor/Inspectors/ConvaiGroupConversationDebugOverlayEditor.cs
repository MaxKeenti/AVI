using Convai.Editor.Inspectors.Framework;
using Convai.Runtime.GroupConversation.Diagnostics;
using UnityEditor;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Convai editor for <see cref="ConvaiGroupConversationDebugOverlay" /> — the rehearsal readout of the
    ///     scene's group conversation.
    /// </summary>
    [CustomEditor(typeof(ConvaiGroupConversationDebugOverlay))]
    internal sealed class ConvaiGroupConversationDebugOverlayEditor : ConvaiInspectorEditor
    {
        protected override string Title => "Group Conversation Debug Overlay";
        protected override string Subtitle => "On-screen rehearsal readout";

        protected override string Purpose =>
            "Shows the group conversation on screen while you play: its state, topic, who has the floor, who is " +
            "muted, what each character's distance and visibility are, and who the player's last words went to. " +
            "The toggle key (F9 by default) shows or hides it; player builds start with it hidden.";
    }
}
