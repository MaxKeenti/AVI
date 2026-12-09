using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Runtime.Actions;
using UnityEngine;

namespace Convai.Modules.BodyAnimation.Core.Locomotion
{
    /// <summary>
    ///     The eased root rotation behind <c>ConvaiTurnStyle.SmoothRotation</c>. Usable without a
    ///     body animation controller, so a character with only NavMesh locomotion still turns the
    ///     same way.
    /// </summary>
    internal static class SmoothFacingTurn
    {
        /// <summary>
        ///     Turns <paramref name="root" /> to face <paramref name="worldDirection" /> over
        ///     <paramref name="seconds" />, re-reading the direction every frame so a target that
        ///     moves mid-turn is still faced at the end. <paramref name="drive" />, when present, is
        ///     held still with path-follow rotation suspended until the turn ends or is cancelled.
        ///     Eased rather than linear, because a constant-speed turn starts and stops abruptly and
        ///     that is most of what makes direct rotation look robotic.
        /// </summary>
        internal static async Task RunAsync(
            Transform root,
            ILocomotionDrive drive,
            Func<Vector3> worldDirection,
            float seconds,
            CancellationToken cancellationToken)
        {
            float turnSeconds = Mathf.Max(0.05f, seconds);
            Quaternion from = root.rotation;
            float elapsed = 0f;
            var clock = new ConvaiActionFrameClock();

            drive?.FreezeAgent(true);
            if (drive != null) drive.RotationDrivenExternally = true;
            try
            {
                while (elapsed < turnSeconds)
                {
                    elapsed += await clock.TickAsync(cancellationToken);
                    if (root == null)
                        return;

                    Vector3 direction = worldDirection();
                    direction.y = 0f;
                    if (direction.sqrMagnitude < 0.0001f)
                        return;

                    Quaternion to = Quaternion.LookRotation(direction.normalized, Vector3.up);
                    root.rotation = Quaternion.Slerp(from, to, Mathf.SmoothStep(0f, 1f, elapsed / turnSeconds));
                }
            }
            finally
            {
                drive?.FreezeAgent(false);
                if (drive != null) drive.RotationDrivenExternally = false;
            }
        }
    }
}
