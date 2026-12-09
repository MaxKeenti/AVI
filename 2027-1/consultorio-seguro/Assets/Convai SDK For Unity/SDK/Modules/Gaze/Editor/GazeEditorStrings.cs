using Convai.Modules.Gaze.Components;
using Convai.Editor.UI;
using UnityEngine;

namespace Convai.Modules.Gaze.Editor
{
    /// <summary>
    ///     Every user-visible string in the Gaze editor window, in one place.
    /// </summary>
    /// <remarks>
    ///     Separated from the drawing code for the same reason
    ///     <c>ConvaiActionsEditorStrings</c> and <c>BodyAnimationEditorStrings</c> are: wording is
    ///     the part of this surface most likely to be reviewed and revised, and hunting it through
    ///     layout code guarantees the wording quietly drifts between surfaces.
    /// </remarks>
    internal static class GazeEditorStrings
    {
        internal const string WindowTitle = "Gaze Editor";

        internal static readonly GUIContent HeroSubtitle = new("Where your characters look, and how it feels");

        internal static readonly GUIContent ModeSetup = new("Setup", "What is missing, and the optional components.");
        internal static readonly GUIContent ModeFeel = new("Feel", "The full personality surface behind the three dials.");
        internal static readonly GUIContent ModeTargets = new("Targets", "Everything in the scene worth looking at.");
        internal static readonly GUIContent ModeLive = new("Live", "What the character is doing right now.");

        internal const string NoControllersTitle = "No Characters With Gaze";
        internal static readonly string NoControllersBody =
            "Select a Convai character and use " + ConvaiEditorMenu.AddComponentPath(typeof(ConvaiGazeController)) + ". " +
            "That is the only step — the character will look at the player as soon as you press Play.";

        internal const string BlockedCardHint =
            "Gaze cannot run on this character yet. Select it to see why.";

        // ------------------------------------------------------------------ setup mode

        internal const string SetupBlockedConsequence =
            "Gaze cannot run on this character until what is marked Blocked above is resolved.";
        internal const string SetupRigTitle = "Rig Report";
        internal const string SetupRigBody =
            "The bones gaze drives and the head's facing direction are checked in the Embodiment " +
            "Editor's Rig section, which every feature shares.";
        internal const string SetupExtrasTitle = "Optional Components";
        internal const string SetupExtrasBody =
            "Gaze already gives this character eyes, a head, idle life, blinking and body turns. " +
            "Each of these is a small optional component, and none is added unless you ask.";

        internal const string ForwardAxisPass =
            "The head bone faces the same way the character does. This is the convention gaze needs.";
        internal const string ForwardAxisFail =
            "The head bone's forward axis does not match the character's. Gaze will aim in the wrong " +
            "direction. Re-export the rig with the head's local +Z pointing out of the face and +Y up.";
        internal const string ForwardAxisUnknown =
            "No head bone resolved yet, so there is nothing to measure. Assign Head on the " +
            "character's Character Rig, or use a Humanoid avatar.";
        internal const string ForwardAxisCalibrated =
            "This rig has authored gaze axes, so its facing direction is whatever the Character " +
            "Rig says it is. Nothing to infer here.";

        internal static readonly GUIContent EyeContactStyle = new(
            "Eye Contact Style", "How much the character commits to holding your gaze.");

        internal static readonly GUIContent FocusStyle = new(
            "Focus Style",
            "Relaxed keeps subtle eye life while focused. Locked suppresses look-aways entirely, " +
            "for presenter and kiosk characters.");

        internal static readonly GUIContent AimPoint = new(
            "Aim Point",
            "Where on the player the character actually looks. Automatic suits every normal camera rig.");

        internal static readonly GUIContent GazeProfileField = new("Gaze Profile",
            "The asset holding how this character looks around. Can be shared with other characters; leave empty to use the SDK defaults.");
        internal static readonly GUIContent AimOffset = new("Aim Offset",
            "Used when Aim Point is set to an offset, authored in the anchor's own space.");
        internal static readonly GUIContent CreatePlayerAnchorAutomatically = new("Create A Player Anchor Automatically",
            "On by default. Turn this off only if you provide your own gaze target source.");
        internal static readonly GUIContent LetScriptsOverrideLockedFocus = new("Let Scripts Override A Locked Focus",
            "Whether a GazeAt() call from your code can pull a locked character's gaze away.");
        internal static readonly GUIContent IgnoreGlancesWhileFocused = new("Ignore Glances While Focused",
            "While focus is held, brief glances are absorbed so nothing tugs the gaze off the player.");
        internal static readonly GUIContent PlayerGazeRaySource = new("Player Gaze Ray Source",
            "A component implementing IPlayerGazeRaySource, such as an XR eye-tracking adapter. " +
                "Empty aims from the player camera. Notices When You Look and Notices What You Look At both read it.");
        internal const string LiveLookingAt = "Looking At";
        internal const string LiveHowCommitted = "How Committed";
        internal const string LiveEyes = "Eyes";
        internal const string LiveBlink = "Blink";
        internal const string LiveBodyTurning = "Body Turning";
        internal const string LiveOffTarget = "Off Target";
        internal const string LiveLookingAtAFace = "Looking At A Face";
        internal const string LiveLook = "Look";
        internal const string LivePlayer = "Player";
        internal const string LiveHead = "Head";
        internal const string LiveChest = "Chest";
        internal const string LiveLeftEye = "Left Eye";
        internal const string LiveRightEye = "Right Eye";
        internal const string LiveYes = "Yes";
        internal const string LiveNo = "No";

        // ------------------------------------------------------------------ targets mode

        internal const string TargetsTitle = "Worth Looking At";
        internal const string TargetsBody =
            "Characters glance at these while idle. The player still wins during a conversation, " +
            "unless a target is marked more important.";
        internal const string TargetsEmpty =
            "Nothing in this scene is marked as worth looking at. Select an object and press the " +
            "button below — a vase, a painting, a screen. Characters will notice it.";
        internal const string TargetsAddButton = "Mark The Selected Object";
        internal const string TargetsAdvancedTitle = "Advanced Targeting";
        internal const string TargetsAdvancedBody =
            "Settings almost no project needs. They are here rather than on the component so the " +
            "common path stays two controls.";

        // ------------------------------------------------------------------ live mode

        internal const string LiveOfflineBody = "Enter Play Mode to watch what this character is looking at.";
    }
}
