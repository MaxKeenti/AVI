using System.Collections.Generic;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Data;
using Convai.Modules.BodyAnimation.Executors;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;

namespace Convai.Modules.BodyAnimation.Editor
{
    /// <summary>
    ///     Checks, before Play Mode, that every Play Gesture action authored on a character names
    ///     a gesture its Animation Set has. A mismatch is otherwise found only at run time, when
    ///     the character performs the action and nothing moves.
    /// </summary>
    /// <remarks>
    ///     Runs inside the <see cref="BodyAnimationTroubleshooter" />'s gather step, which runs on
    ///     every inspector repaint, so it neither allocates nor binds, clones or logs anything. It
    ///     audits what the runtime would run: the Convai Actions component
    ///     <see cref="ConvaiCharacter.GetActionConfigSource" /> returns, its definitions as the
    ///     dispatcher resolves them (<see cref="ConvaiActionConfigSource.CollectAuthoredDefinitions" />),
    ///     and each definition's own Executor.
    /// </remarks>
    internal static class BodyAnimationGestureActionAudit
    {
        // Editor main thread only; cleared at the start of every use.
        private static readonly List<ConvaiActionDefinition> DefinitionsScratch = new();
        private static readonly List<string> GestureNamesScratch = new();

        /// <summary>
        ///     Clears <paramref name="results" />, then adds one issue per gesture name an enabled
        ///     Play Gesture action can ask for that <paramref name="animationSet" /> cannot resolve.
        ///     Issues of one action are added next to each other. Adds nothing when there is no set or
        ///     no Convai Actions component.
        /// </summary>
        internal static void Collect(
            ConvaiBodyAnimationController controller,
            ConvaiBodyAnimationSet animationSet,
            List<BodyAnimationGestureActionIssue> results)
        {
            if (results == null)
                return;

            results.Clear();
            if (controller == null || animationSet == null)
                return;

            ConvaiCharacter character = controller.GetComponentInParent<ConvaiCharacter>(true);
            ConvaiActionConfigSource actions = character != null ? character.GetActionConfigSource() : null;
            if (actions == null)
                return;

            actions.CollectAuthoredDefinitions(DefinitionsScratch);
            try
            {
                for (int i = 0; i < DefinitionsScratch.Count; i++)
                {
                    ConvaiActionDefinition definition = DefinitionsScratch[i];
                    if (definition == null || !definition.Enabled)
                        continue;

                    if (definition.Executor is not ConvaiPlayGestureActionExecutor executor)
                        continue;

                    GestureNamesScratch.Clear();
                    GestureNameSource source = ConvaiPlayGestureActionExecutor.CollectAuthoredGestureNames(
                        definition, executor.DefaultGesture, GestureNamesScratch);
                    for (int n = 0; n < GestureNamesScratch.Count; n++)
                    {
                        string gesture = GestureNamesScratch[n];
                        if (!animationSet.TryGetAction(gesture, out _))
                            results.Add(new BodyAnimationGestureActionIssue(definition.ActionName, gesture, source));
                    }
                }
            }
            finally
            {
                DefinitionsScratch.Clear();
                GestureNamesScratch.Clear();
            }
        }
    }
}
