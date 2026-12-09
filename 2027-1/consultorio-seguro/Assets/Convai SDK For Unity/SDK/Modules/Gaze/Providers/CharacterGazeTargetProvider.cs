using Convai.Modules.Gaze.Components;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment;
using UnityEngine;

namespace Convai.Modules.Gaze.Providers
{
    /// <summary>
    ///     Tunes how a Convai character looks at, and is looked at by, other Convai characters
    ///     (character-to-character mutual gaze). Every character that runs gaze is already
    ///     lookable and already looks at the others with this component's defaults; add it only
    ///     to change them. <c>publishSelf</c> off keeps other characters from looking at this one,
    ///     and <c>lookAtOthers</c> off keeps this one from looking at them. Listeners look at
    ///     whoever is speaking; idle characters exchange occasional glances. The player anchor
    ///     (priority 10) still outranks characters (priority 7) whenever the character is engaged.
    /// </summary>
    /// <remarks>
    ///     The settings land on the character's one gaze presence, which its gaze controller and
    ///     its group also hold, so a character with this component and no gaze controller can
    ///     still be looked at. It can be added or enabled at any time (before or after the
    ///     <see cref="ConvaiGazeController" />); the gaze point upgrades from the eye-line fallback
    ///     to the head bone automatically once the rig binds.
    /// </remarks>
    [AddComponentMenu("Convai/Gaze/Optional/Looks At Other Characters")]
    [DisallowMultipleComponent]
    public sealed class CharacterGazeTargetProvider : MonoBehaviour
    {
        // No [Header] on serialized fields: the Convai inspector groups these into its own
        // sections, and a Header decorator would draw a second, unstyled title inside them.
        [SerializeField]
        [Tooltip("Let other characters look at this character.")]
        private bool publishSelf = true;

        [SerializeField]
        [Tooltip("Generate gaze candidates for the other registered characters (look at them).")]
        private bool lookAtOthers = true;

        [SerializeField]
        [Tooltip("Priority tier. Keep between the player anchor (10) and world objects (5) so the " +
                 "player wins during conversation but characters beat background props.")]
        private int priority = 7;

        [SerializeField]
        [Tooltip("Priority tier used while this character is the one speaking. Above the idle tier " +
                 "so a listener that has settled on the speaker is not pulled away to a bystander " +
                 "by the arbiter's interest budget, and still below the player anchor (10).")]
        private int speakingPriority = 9;

        [SerializeField, Min(0f)]
        [Tooltip("Distance (meters) beyond which another character is not a gaze candidate (0 = unlimited).")]
        private float maxDistance = 12f;

        [SerializeField, Min(0f)]
        [Tooltip("Distance (meters) below which another character is at full relevance.")]
        private float fullRelevanceDistance = 4f;

        [SerializeField, Range(0f, 1f)]
        [Tooltip("Relevance of a NON-speaking character (a speaking character is always fully " +
                 "relevant, so listeners turn to the active speaker).")]
        private float idleGlanceRelevance = 0.35f;

        [SerializeField, Min(0f)]
        [Tooltip("Eye-line height (meters) other characters aim at until this character's head bone " +
                 "is resolved from the Character Rig.")]
        private float eyeLineOffset = 1.6f;

        [SerializeField]
        [Tooltip("While idle (no engaged target), exchange occasional brief glances with nearby " +
                 "characters. Off leaves idle characters to their ambient life.")]
        private bool enableIdleGlances = true;

        [SerializeField, Range(1f, 30f)]
        [Tooltip("Minimum seconds between idle character glances.")]
        private float idleGlanceIntervalMin = 5f;

        [SerializeField, Range(2f, 60f)]
        [Tooltip("Maximum seconds between idle character glances.")]
        private float idleGlanceIntervalMax = 12f;

        [SerializeField, Range(0.3f, 4f)]
        [Tooltip("Duration (seconds) of one idle character glance.")]
        private float idleGlanceDuration = 1.4f;

        [SerializeField, Range(0f, 1f)]
        [Tooltip("Engagement of an idle character glance (idle policy engagement is 0, so a glance " +
                 "needs its own commitment to actually land).")]
        private float idleGlanceEngagement = 0.5f;

        private EmbodimentContext _context;
        private CharacterGazePresence _entry;

        /// <summary>How this character looks at the others, as authored here.</summary>
        internal CharacterGazeTuning Tuning => new(
            lookAtOthers, priority, speakingPriority, maxDistance, fullRelevanceDistance, idleGlanceRelevance,
            enableIdleGlances, idleGlanceIntervalMin, idleGlanceIntervalMax, idleGlanceDuration,
            idleGlanceEngagement);

        /// <summary>Whether this character generates candidates for other characters.</summary>
        internal bool LookAtOthers => lookAtOthers;

        /// <summary>
        ///     Whether this character is published as somebody other characters can look at.
        ///     Read by editor tooling to explain a room where nobody turns to the speaker.
        /// </summary>
        internal bool PublishesSelf => publishSelf;

        private void OnEnable() => HandleEnable();

        private void OnDisable() => HandleDisable();

        private void OnValidate()
        {
            idleGlanceIntervalMax = Mathf.Max(idleGlanceIntervalMax, idleGlanceIntervalMin);
            if (maxDistance > 0f) fullRelevanceDistance = Mathf.Min(fullRelevanceDistance, maxDistance);
            if (_entry != null) WriteEntry();
        }

        /// <summary>
        ///     Full enable path (gaze presence reference, controller announce).
        ///     Internal seam so EditMode tests can drive the lifecycle explicitly — Unity does
        ///     not invoke <c>OnEnable</c> for plain MonoBehaviours outside play mode.
        /// </summary>
        internal void HandleEnable()
        {
            if (_entry != null || !EmbodimentContext.TryResolveFor(this, out _context)) return;

            // The character's one gaze presence, shared with its gaze controller and its group, so a
            // character with only this component (no controller) can still be looked at.
            _entry = CharacterGazePresence.EnsureFor(_context, GetComponentInParent<ConvaiCharacter>(true));
            WriteEntry();

            // A gaze controller that enabled before this provider existed re-scans here, so
            // adding the component to a live character picks up its tuning without a manual
            // RefreshProviders call.
            ConvaiGazeController controller = GetComponentInParent<ConvaiGazeController>(true);
            if (controller != null) controller.RefreshProviders();
        }

        /// <summary>Disable counterpart of <see cref="HandleEnable" /> (test seam).</summary>
        internal void HandleDisable()
        {
            if (_entry == null) return;

            // The presence can outlive this component (its controller still holds it), so it goes back to
            // what a character without a Character Target is.
            _entry.Published = true;
            _entry.EyeLineOffset = CharacterGazePresence.DefaultEyeLineOffset;
            CharacterGazePresence.ReleaseFor(_context);
            _entry = null;
        }

        private void WriteEntry()
        {
            _entry.Published = publishSelf;
            _entry.EyeLineOffset = eyeLineOffset;
        }
    }
}
