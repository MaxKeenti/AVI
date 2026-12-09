using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Modules.ConversationFlow.Profiles;
using UnityEditor;

namespace Convai.Editor.Embodiment.Inspectors
{
    [CustomEditor(typeof(ConvaiConversationFlowProfile))]
    internal sealed class ConversationFlowProfileInspector : ConvaiEmbodimentProfileEditorBase<ConvaiConversationFlowProfile>
    {
        internal const string SectionTransition = "Transition";
        internal const string SectionDialogueBeats = "DialogueBeats";
        internal const string SectionEnergy = "Energy";

        protected override string HeaderTitle => "Conversation Flow Profile";
        protected override string HeaderSubtitle => "Dialogue state timing";

        protected override string Purpose =>
            "How long the character waits, thinks, listens and settles in each dialogue state, and how much energy it speaks with. Several characters can share one profile.";

        protected override void DrawProfileInspector()
        {
            DrawSection(SectionTransition, "Transition", ConvaiEditorGlyphs.Motion,
                () => DrawProperty("transitionDuration"));

            DrawSection(SectionDialogueBeats, "Dialogue Beats", ConvaiEditorGlyphs.Content, () =>
            {
                DrawProperty("thinkingMinHold");
                DrawProperty("thinkingMaxHold");
                DrawProperty("attendingGracePeriod");
                DrawProperty("settlingDuration");
                DrawProperty("idleReturnDelay");
                DrawProperty("interruptedFreezeDuration");
            });

            DrawSection(SectionEnergy, "Energy", ConvaiEditorGlyphs.Range,
                () => DrawProperty("speakingBaseEnergy"));
        }
    }
}
