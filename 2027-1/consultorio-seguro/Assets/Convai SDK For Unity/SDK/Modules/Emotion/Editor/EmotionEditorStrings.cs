using Convai.Modules.Emotion.Components;
using Convai.Editor.UI;
using UnityEngine;

namespace Convai.Modules.Emotion.Editor
{
    /// <summary>
    ///     Every user-visible string in the Emotion editor window, in one place.
    /// </summary>
    /// <remarks>
    ///     Separated from the drawing code for the same reason the other module windows do it: so
    ///     the product's wording can be reviewed as prose, without reading GUI layout around it.
    /// </remarks>
    internal static class EmotionEditorStrings
    {
        /// <summary>
        ///     The personality slot, drawn as the first row of the Personality section. It used to
        ///     live under <c>Advanced</c>, a section that starts collapsed — so the one fact that
        ///     identifies this component was the one thing a user had to go looking for.
        /// </summary>
        internal static readonly GUIContent ProfileField = new(
            "Emotion Profile",
            "The asset holding this character's emotional temperament. Can be shared with other " +
            "characters.");

        internal static readonly GUIContent DetectionField = new(
            "Emotion Detection", "How the character's feelings are worked out from what is being said.");

        internal const string LiveFeeling = "Feeling";
        internal const string LiveStrength = "Strength";
        internal const string LiveMood = "Mood";
        internal const string LiveHeldFor = "Held For";
        internal const string ShapesAvailable = "Shapes Available";
        internal const string WindowTitle = "Emotion Editor";

        internal static readonly GUIContent HeroSubtitle =
            new("Facial expression, mood and reactions");

        internal static readonly GUIContent ModeSetup = new("Setup",
            "Is this character ready, and what is missing.");
        internal static readonly GUIContent ModeFeel = new("Feel",
            "Every setting behind the inspector's handful of controls.");
        internal static readonly GUIContent ModeExpressions = new("Expressions",
            "What each emotion does to this character's face.");
        internal static readonly GUIContent ModeLive = new("Live",
            "What the character is feeling right now.");

        internal const string NoControllersTitle = "No Characters With Emotion";
        internal static readonly string NoControllersBody =
            "Select a character and use " + ConvaiEditorMenu.AddComponentPath(typeof(ConvaiEmotionController)) + ", then come back here.";

        internal const string BlockedCardHint =
            "Emotions cannot run on this character yet. Select it to see why.";
        internal const string NotSetUpCardHint =
            "This character is not set up yet. Select it to see what is left.";

        internal const string SetupBlockedConsequence =
            "Setup can create and assign a profile, but it cannot give the character a face or move it onto a Convai character. Resolve what is marked Blocked above, then run setup.";
        internal const string FeelIntro =
            "Tune this character's expressions, mood and reactions.";
        internal const string ExpressionsIntro =
            "Expressions describe what should move — a smile, a raised brow — rather than naming " +
            "blendshapes on one particular mesh. Convai resolves them against whichever shapes this " +
            "character's own face has, so one profile works across every supported face rig.";
        internal const string LiveIntro =
            "Live readings come from the running character. Enter Play Mode to see them.";

    }
}
