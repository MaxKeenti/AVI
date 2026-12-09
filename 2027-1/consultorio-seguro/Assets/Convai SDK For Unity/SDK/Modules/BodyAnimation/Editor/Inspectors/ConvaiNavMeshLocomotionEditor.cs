using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Modules.BodyAnimation.Components;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Modules.BodyAnimation.Editor.Inspectors
{
    /// <summary>Inspector for <see cref="ConvaiNavMeshLocomotion" /> — movement settings and live state.</summary>
    [CustomEditor(typeof(ConvaiNavMeshLocomotion))]
    internal sealed class ConvaiNavMeshLocomotionEditor : ConvaiInspectorEditor
    {
        private const string SectionMovement = "Movement";

        private const string PurposeText =
            "Owns the character's movement: call MoveTo(position) from any script and the " +
            "NavMeshAgent walks or jogs there while the Body Animation controller keeps the " +
            "animation in perfect sync (no foot slide, animated turns, starts, and stops). " +
            "Rotation is animation-driven — the agent only moves the capsule.";

        /// <summary>One segment per <see cref="LocomotionSpeedProfile" /> value, in declaration order.</summary>
        private static readonly GUIContent[] SpeedProfileOptions =
        {
            new("Walk", "Always walk."),
            new("Jog", "Always jog."),
            new("Auto", "Jog for far destinations, walk for near ones.")
        };

        private static readonly GUIContent CommandedSpeedLabel = new(BodyAnimationEditorStrings.LiveDesiredSpeedLabel);
        private static readonly GUIContent DestinationLabel = new("Destination");

        private SerializedProperty _agent;
        private SerializedProperty _speedProfile;
        private SerializedProperty _autoJogDistance;
        private SerializedProperty _minJogDistance;
        private SerializedProperty _acceleration;
        private SerializedProperty _rotationDegreesPerSecond;
        private SerializedProperty _drawGizmos;

        protected override void OnEnable()
        {
            base.OnEnable();
            _agent = serializedObject.FindProperty("_agent");
            _speedProfile = serializedObject.FindProperty("_speedProfile");
            _autoJogDistance = serializedObject.FindProperty("_autoJogDistance");
            _minJogDistance = serializedObject.FindProperty("_minJogDistance");
            _acceleration = serializedObject.FindProperty("_acceleration");
            _rotationDegreesPerSecond = serializedObject.FindProperty("_rotationDegreesPerSecond");
            _drawGizmos = serializedObject.FindProperty("_drawGizmos");
        }

        protected override string Title => "NavMesh Locomotion";

        protected override string Subtitle => "Walks on a NavMesh";

        protected override string Purpose => PurposeText;

        protected override ConvaiChipFacts? ChipFacts => SetupFacts(true, ConvaiModuleFindingSeverity.Ok, busy: ((ConvaiNavMeshLocomotion)target).IsMoving);

        protected override void DrawBody() => DrawMovementSection();

        private void DrawMovementSection()
        {
            DrawSection(SectionMovement, "Movement", ConvaiEditorGlyphs.Motion, () =>
            {
                EditorGUILayout.PropertyField(_agent, BodyAnimationEditorStrings.NavMeshAgentLabel);
                Theme.EnumSegments(BodyAnimationEditorStrings.SpeedModeLabel, SpeedProfileOptions, _speedProfile);
                // Labels kept short enough to survive a narrow inspector; the condition each one
                // describes lives in the tooltip, which has room for it. Jog Beyond is read only by
                // the Auto profile, so it is shown only when Auto is (or might be) selected.
                if (_speedProfile.hasMultipleDifferentValues ||
                    _speedProfile.enumValueIndex == (int)LocomotionSpeedProfile.Auto)
                    EditorGUILayout.PropertyField(_autoJogDistance, BodyAnimationEditorStrings.JogBeyondLabel);
                EditorGUILayout.PropertyField(_minJogDistance, BodyAnimationEditorStrings.NeverJogUnderLabel);
                EditorGUILayout.PropertyField(_acceleration, BodyAnimationEditorStrings.AccelerationLabel);
                EditorGUILayout.PropertyField(_rotationDegreesPerSecond, BodyAnimationEditorStrings.RotationSpeedLabel);
                EditorGUILayout.PropertyField(_drawGizmos, BodyAnimationEditorStrings.DrawPathGizmosLabel);

                Theme.InfoBox(
                    "Speeds Are Animation-Synced",
                    "Walk and jog speeds come from the Body Animation controller. The clips' measured " +
                    "ground speeds keep the feet from sliding, and the config's Walk Speed and Jog " +
                    "Speed cover unanalyzed clips. Tune gait choice with the speed mode and distances above.");
            });
        }

        protected override bool HasLiveRows => true;

        protected override void DrawLiveRows()
        {
            var locomotion = (ConvaiNavMeshLocomotion)target;
            NavMeshAgent agent = locomotion.Agent;
            using (new EditorGUILayout.HorizontalScope())
            {
                Theme.LiveCell(BodyAnimationEditorStrings.LiveLocomotionStateLabel, locomotion.IsMoving ? "Moving" : "Idle",
                    locomotion.IsMoving ? Theme.AccentBright : Theme.StatusIdle, 110f);
                Theme.LiveCell("Speed", $"{locomotion.Speed:0.00} m/s", Theme.StatusInfo, 110f);
                Theme.LiveCell(BodyAnimationEditorStrings.LiveRemainingDistanceLabel, $"{locomotion.RemainingDistance:0.00} m", Theme.TextPrimary, 110f);
            }

            Theme.KeyValueRow(CommandedSpeedLabel, $"{locomotion.DesiredSpeed:0.00} m/s");
            if (locomotion.IsMoving)
                Theme.KeyValueRow(DestinationLabel, FormatVector3(locomotion.Destination));
            if (agent != null && !agent.isOnNavMesh)
                Theme.WarningBox(
                    "Not On NavMesh",
                    "The agent is not standing on a baked NavMesh — MoveTo() calls will fail. " +
                    "Bake a NavMesh that covers the character's position.");
        }
        /// <summary>Compact three-component vector readout for live cells.</summary>
        private static string FormatVector3(Vector3 value) => $"{value.x:0.00}, {value.y:0.00}, {value.z:0.00}";
    }
}
