using Convai.Modules.BodyAnimation.Components;
using Convai.Editor.UI;
using Convai.Modules.BodyAnimation.Core.Diagnostics;
using UnityEngine;

namespace Convai.Modules.BodyAnimation.Editor
{
    /// <summary>
    ///     Every user-facing string <see cref="ConvaiBodyAnimationEditorWindow" /> draws, in one place —
    ///     the same separation <c>ConvaiActionsEditorStrings</c> uses, so wording changes never
    ///     require hunting through draw code and every label stays in professional, plain language
    ///     (no engine jargon).
    /// </summary>
    internal static class BodyAnimationEditorStrings
    {
        // ------------------------------------------------------------------ window / hero

        /// <summary>The profile slot, drawn as the first row of the Content section.</summary>
        internal static readonly GUIContent ProfileField = new(
            "Profile",
            "Routes an Animation Set + Config pair to this character. When assigned (or delivered " +
            "by an Embodiment Preset) it overrides the two fields below.");
        internal static readonly GUIContent SpeedModeLabel = new("Speed Mode",
            "Choose how fast the character travels: always walk, always jog, or jog only " +
            "when the destination is far enough away (Auto).");
        internal static readonly GUIContent NavMeshAgentLabel = new("Nav Mesh Agent",
                    "The NavMeshAgent this character moves with. Leave empty and Convai will use " +
                    "(or add) one automatically.");
        internal static readonly GUIContent JogBeyondLabel = new("Jog Beyond (m)",
                        "Used only by the Auto mode: destinations farther away than this are " +
                        "jogged to, nearer ones are walked.");
        internal static readonly GUIContent NeverJogUnderLabel = new("Never Jog Under (m)",
                    "Destinations closer than this are always walked, even on the Jog mode — a jog " +
                    "needs room to speed up, cruise, and come to a stop convincingly.");
        internal static readonly GUIContent AccelerationLabel = new("Acceleration",
                    "How quickly the character speeds up or slows down. Lower values feel more " +
                    "human; higher values snap to speed almost instantly.");
        internal static readonly GUIContent RotationSpeedLabel = new("Rotation Speed",
                    "How fast the character turns to face its direction of travel, in degrees per " +
                    "second, while following a path.");
        internal static readonly GUIContent DrawPathGizmosLabel = new("Draw Path Gizmos",
                    "Shows the character's planned path, destination, and velocity as lines in the " +
                    "Scene view. For debugging only — has no effect on gameplay.");

        internal const string WindowTitle = "Body Animation Editor";
        internal const string HeroSubtitle = "Idle, talk, locomotion and gestures";

        internal static readonly GUIContent ModeSetup = new("Setup", "Rig, content and movement checklist — the same one the component inspector shows.");
        internal static readonly GUIContent ModeContent = new("Content", "Author pools, locomotion, actions, gestures and pointing directions.");
        internal static readonly GUIContent ModeFeel = new("Feel", "Character Type and every Body Animation Config setting.");
        internal static readonly GUIContent ModeLive = new("Live", "Play Mode only: layer weights, foot slide, the last action request, and the transition log.");

        // ------------------------------------------------------------------ left pane

        internal const string NoControllersTitle = "No Body Animation Characters";

        internal static readonly string NoControllersBody =
            "No character in the open scenes has a Body Animation component yet. Select a character's " +
            "GameObject and use " + ConvaiEditorMenu.AddComponentPath(typeof(ConvaiBodyAnimationController)) + " — that is Unity's " +
            "own gesture, not something this window does for you.";

        internal const string BlockedCardHint =
            "Body Animation cannot run on this character yet. Select it to see why.";
        internal const string NotSetUpCardHint =
            "This character is not set up yet. Select it to see what is left.";

        // ------------------------------------------------------------------ setup mode

        internal const string SetupBlockedConsequence =
            "Setup can assign content and add movement, but it cannot author a rig or move this component onto a Convai character. Resolve what is marked Blocked above, then run setup.";

        internal const string SetupIncludeMovementLabel = "Include Movement (Walking, Turns, Stops)";

        internal const string SetupIncludeMovementTooltip =
            "Adds NavMesh movement so the character can walk to places. Leave off for a stationary " +
            "character — it will still idle, talk, gesture, and point.";

        internal const string SetupRunButton = "Set Up This Character";

        // ------------------------------------------------------------------ content mode

        internal const string ContentModeNoSet =
            "No animation content is assigned yet. Assign a Profile or Animation Set on the component " +
            "inspector, or create one from a clip folder below.";

        internal const string PoolIdleTitle = "Idle";
        internal const string PoolTalkTitle = "Talk";
        internal const string PoolListenTitle = "Listen";
        internal const string PoolThinkTitle = "Think";

        internal const string PoolListenEmptyHint = "No Listen clips authored — listening acting stays inactive.";
        internal const string PoolThinkEmptyHint = "No Think clips authored — thinking acting stays inactive.";
        internal const string PoolTalkEmptyHint = "No Talk clips authored — the character stays in its idle pose while speaking.";
        internal const string PoolIdleEmptyHint = "No Idle clips authored — the base layer has nothing to play.";

        internal const string WeightFieldLabel = "Weight";
        internal const string AdditiveFieldLabel = "Additive";
        internal const string MovingTalkClipLabel = "Walk-And-Talk Clip";

        internal const string MovingTalkTierAdditive =
            "Additive twin assigned — while the character walks, this gesture layers over the arm swing.";

        internal const string MovingTalkTierSelfAdditive =
            "The main clip is already additive — it is used directly while the character walks.";

        internal const string MovingTalkTierFallback =
            "No additive twin — while the character walks, the gesture is blended into the walk at reduced " +
            "weight instead. Bake an additive twin here for the stronger walk-and-talk result.";

        internal const string LoopOkLabel = "Loops";
        internal const string LoopBadLabel = "Not set to loop";
        internal const string LoopNoneLabel = "—";

        internal static readonly GUIContent PreviewButton = new("Preview", "Samples this clip on the character in Edit Mode.");
        internal static readonly GUIContent StopPreviewButton = new("Stop", "Stops the Edit-Mode preview and restores the original pose.");
        internal static readonly GUIContent LayeredPreviewButton = new("Preview With Idle", "Previews this clip layered over the resolved idle pose through the upper-body mask.");

        internal const string AddEntryButton = "+ Add";
        internal static readonly GUIContent RemoveEntryButton = new(ConvaiEditorGlyphs.Affordance.Remove, "Remove this entry.");

        internal const string LocomotionGridTitle = "Locomotion Coverage";

        internal const string LocomotionGridIntro =
            "Only Walk is required for basic movement. Every other cell unlocks one advanced feature — " +
            "an empty cell states what stays off instead of listing 26 bare fields.";

        internal const string LocomotionColLoop = "Loop";
        internal const string LocomotionColStarts = "Starts";
        internal const string LocomotionColStops = "Stops";
        internal const string LocomotionColSpeed = "Speed Changes";
        internal const string LocomotionColTurns = "Turns";
        internal const string LocomotionRowWalk = "Walk";
        internal const string LocomotionRowJog = "Jog";
        internal const string LocomotionTurnsSharedNote = "Shared with the Walk row above — one set of turn-in-place clips serves both gaits.";

        internal const string ActionsListTitle = "Action Clips & Gestures";
        internal const string ActionsColName = "Name";
        internal const string ActionsColClip = "Clip";
        internal const string ActionsColCue = "Cue";
        internal const string AddActionButton = "+ Add Action Clip";
        internal const string ActionsEmptyHint = "No action clips authored yet — Play Gesture actions and beat/referential gestures have nothing to play.";

        internal const string PointingTitle = "Pointing";
        internal const string AddDirectionButton = "+ Add Direction";

        internal const string PointingEmptyHint =
            "No pointing directions authored — pointing requests fall back to a straight-arm procedural aim.";

        internal const string PointingCompassFront = "Front";
        internal const string PointingCompassBack = "Back";
        internal const string PointingCompassLeft = "Left";
        internal const string PointingCompassRight = "Right";

        internal static readonly GUIContent CreateAnimationSetButton =
            new("Create Animation Set…", "Opens the set-authoring wizard: pick a clip folder, auto-match names to slots, generate a mask, and measure clip motion.");

        internal static readonly GUIContent MeasureClipsButton =
            new("Measure Clips", "Measures the root motion of every assigned locomotion clip — required for zero-slide NavMesh sync.");

        internal const string MeasureClipsDoneBody = "Locomotion clip motion has been measured and saved.";

        internal const string MeasureClipsNoneBody =
            "No locomotion clip could be measured. The Console lists each clip and why it failed.";

        // ------------------------------------------------------------------ feel mode

        internal const string FeelIntro =
            "Tune how this character stands, talks, moves and gestures.";

        // ------------------------------------------------------------------ live mode

        internal const string LiveNotPlayingMessage = "Enter Play Mode to see live layer weights, foot slide, and the transition log.";

        internal const string LiveNotBuiltMessage =
            "The animation graph has not been built for this character yet — check the Setup tab for a missing rig or content.";

        internal const string LiveLayerWeightsHeader = "Layer Weights";
        internal const string LiveFootSlideLabel = "Foot Slide";
        internal const string LiveLocomotionStateLabel = "Movement";
        internal const string LiveDesiredSpeedLabel = "Desired Speed";
        internal const string LiveRemainingDistanceLabel = "Remaining Distance";
        internal const string LiveTransitionLogHeader = "Recent Transitions";
        internal const string LiveTransitionLogEmpty = "No transitions recorded yet.";
        internal const string LiveLastActionHeader = "Last Action Request";

        internal const string LiveLastActionNone =
            "No action has been requested yet. When the character performs an action or gesture, or " +
            "code calls PlayAction, this shows what was asked for and what became of it.";

        /// <summary>
        ///     One sentence on what became of a by-name action request, for the Live tab. Names the
        ///     action that resolved, or the reason none played, because "the Action layer stayed at
        ///     0%" has several causes that look the same from the weight bar alone.
        /// </summary>
        internal static string DescribeActionRequest(in BodyAnimationActionRequest request)
        {
            string requested = request.RequestedName;
            switch (request.Outcome)
            {
                case BodyAnimationActionRequestOutcome.Accepted when request.PlaysInvisibly:
                    return $"'{requested}' plays as '{request.ActionName}' at {request.PeakStrength:P0} strength, " +
                           "so it cannot be seen. Its strength is Action Strength (config) × the action's Target " +
                           "Weight (set) × any WeightMultiplier passed from code × where Blend Easing ends, and " +
                           "one of them is too low. The Setup checklist reports an Action Strength or Target " +
                           "Weight of 0.";

                case BodyAnimationActionRequestOutcome.Accepted:
                    return $"'{requested}' played as '{request.ActionName}' at {request.PeakStrength:P0} strength.";

                case BodyAnimationActionRequestOutcome.Approaching:
                    return $"'{requested}' resolved to '{request.ActionName}'. The character is walking to the " +
                           "anchor and plays it on arrival.";

                case BodyAnimationActionRequestOutcome.ApproachCanceled:
                    return $"'{requested}' did not play: the approach was cancelled before the action started.";

                case BodyAnimationActionRequestOutcome.Expired:
                    return $"'{requested}' did not play: it was requested before the animation graph was built " +
                           "and was dropped, either after the deferred timeout or because a later early request " +
                           "replaced it. Request it after the RuntimeReady event.";

                case BodyAnimationActionRequestOutcome.Deferred:
                    return $"'{requested}' was requested before the animation graph was built. It is queued " +
                           "and plays once the graph is ready.";

                case BodyAnimationActionRequestOutcome.NoAnimationSet:
                    return $"'{requested}' did not play: this character has no Animation Set.";

                case BodyAnimationActionRequestOutcome.NotInAnimationSet:
                    return $"'{requested}' did not play: the Animation Set has no action with that name or " +
                           "alias. The console warning lists the actions it has.";

                case BodyAnimationActionRequestOutcome.BlockedByActiveAction:
                    return $"'{requested}' did not play: '{request.ActionName}' was still playing and cannot " +
                           "be interrupted.";

                case BodyAnimationActionRequestOutcome.MissingAnchor:
                    return $"'{requested}' did not play: PlayActionAt was given no anchor to walk to.";

                case BodyAnimationActionRequestOutcome.NoLocomotion:
                    return $"'{requested}' did not play: PlayActionAt needs a Convai NavMesh Locomotion " +
                           "on the character.";

                default:
                    return LiveLastActionNone;
            }
        }

        /// <summary>True when <see cref="DescribeActionRequest" /> reports something the user should fix.</summary>
        internal static bool IsActionRequestProblem(in BodyAnimationActionRequest request) =>
            request.PlaysInvisibly ||
            request.Outcome is not (BodyAnimationActionRequestOutcome.None
                or BodyAnimationActionRequestOutcome.Accepted
                or BodyAnimationActionRequestOutcome.Approaching
                or BodyAnimationActionRequestOutcome.Deferred);

        // ------------------------------------------------------------------ builders

        internal static string BuildLocomotionCellLabel(int filled, int total) => $"{filled}/{total}";

    }
}
