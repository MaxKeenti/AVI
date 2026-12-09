using UnityEngine;

namespace Convai.Runtime.Embodiment
{
    /// <summary>
    ///     Centralized execution order contract for every Convai embodiment component. Orders are
    ///     grouped into three bands so the Animator pass always sees embodiment state in the right
    ///     order: composition root and lifecycle helpers run first (negative band), per-frame
    ///     cognition runs during <c>Update</c> (positive band), and procedural pose drivers plus the
    ///     facial compositor run after the humanoid pass (high positive band).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Which loop each band runs in.</b> The negative and positive bands are reached from
    ///         <c>Update</c>: the tick scheduler at <see cref="TickScheduler" /> drives every
    ///         <c>IEmbodimentTickable</c> through cognition → expression there, in the order
    ///         <see cref="EmbodimentTickOrders" /> declares within each phase. The high band acts
    ///         from each component's own <c>LateUpdate</c>, which is the only place a write can land
    ///         after the Animator has posed the skeleton: <see cref="BodyPose" /> layers posture and
    ///         breath onto the spine, <see cref="Gaze" /> aims the head and eyes on top of it, and
    ///         <see cref="FacialCompositor" /> flushes the composed blendshape weights last. Execution
    ///         order is global, so every character's pose runs before any character's gaze, and every
    ///         flush runs last.
    ///     </para>
    ///     <para>
    ///         Adding a new embodiment component? Place its execution order constant here and
    ///         reference it via <c>[DefaultExecutionOrder(EmbodimentExecutionOrders.X)]</c> rather
    ///         than a magic number so the cross-module ordering stays auditable in one file.
    ///     </para>
    /// </remarks>
    internal static class EmbodimentExecutionOrders
    {
        // Composition root + lifecycle band ----------------------------------
        /// <summary>Embodiment context — runs first so modules can resolve it during Awake.</summary>
        public const int Context = -1000;

        /// <summary>Preset binding — subscribes to receiver registration before any module enables.</summary>
        public const int Binding = -500;

        // Late pose + compositor band ----------------------------------------
        /// <summary>
        ///     Group conversation gaze director — prepares the group's room once per frame from its own
        ///     <c>Update</c>, after every default-order script and before the scheduler ticks Gaze.
        /// </summary>
        public const int GroupGaze = TickScheduler - 100;

        /// <summary>Embodiment tick scheduler — flushes deterministic per-frame ticks before pose actuators.</summary>
        public const int TickScheduler = 18000;

        /// <summary>Procedural body pose adjustments.</summary>
        public const int BodyPose = 19300;

        /// <summary>Gaze solver chain — runs after the Animator pose, before the facial compositor flushes.</summary>
        public const int Gaze = 19400;

        /// <summary>Facial blendshape compositor host — flushes composed weights to the meshes.</summary>
        public const int FacialCompositor = 20000;
    }
}
