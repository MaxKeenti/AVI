using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Types;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Core.Diagnostics;
using Convai.Modules.BodyAnimation.Data;
using Convai.Runtime.Actions;
using UnityEngine;

namespace Convai.Modules.BodyAnimation.Executors
{
    /// <summary>
    ///     Plays one of the character's own gestures by name — a wave, a shrug, a bow, whatever the
    ///     character's Animation Set contains. The gesture blends in over the character's current
    ///     posture and blends back out, so it reads as the same person moving rather than a clip
    ///     being swapped in.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This behavior plays content, so it can only do what the character has been given. A
    ///         name with no matching gesture is declined rather than failed, so another behavior on
    ///         the character still gets its turn. The decline says where the name came from (the
    ///         <c>gesture</c> parameter, the Default Gesture, or the action's own name) and which
    ///         gestures the Animation Set does have, so the fix is in the message rather than a guess.
    ///         The Body Animation Troubleshooter runs the same check before Play Mode.
    ///     </para>
    ///     <para>
    ///         Characters that use a plain Animator Controller rather than the Body Animation module
    ///         want <c>Play Animator State</c> instead.
    ///     </para>
    /// </remarks>
    [AddComponentMenu("Convai/Actions/Play Gesture")]
    [ConvaiActionArchetype(
        "Play Gesture",
        ActionName = "Play Gesture",
        Description = "Play a gesture by name from the character's assigned Animation Set when a " +
                      "physical response naturally supports what the character is saying.",
        FeaturedDescription = "Play a gesture by name from the character's assigned Animation Set.",
        TargetRequirement = ConvaiActionTargetRequirement.None,
        Parameters = new[] { "gesture,String" },
        ParameterDescriptions = new[]
        {
            "Name the gesture to play using a gesture name or alias available in this character's " +
            "Animation Set. Always provide a gesture name."
        },
        RequiredPeerHint = typeof(ConvaiBodyAnimationController),
        TimeoutSeconds = 15f,
        FailurePolicyOverride = ConvaiActionFailurePolicyOverride.ContinueBatch,
        FeaturedOrder = 4)]
    public sealed class ConvaiPlayGestureActionExecutor : ConvaiCharacterActionExecutor<ConvaiBodyAnimationController>
    {
        [SerializeField]
        [Tooltip("The gesture to play when the character does not name one. Matched against the " +
                 "Animation Set's gesture names and their aliases, ignoring capitalisation and spacing.")]
        private string _defaultGesture = string.Empty;

        [SerializeField]
        [Min(0f)]
        [Tooltip("How long to hold gestures that would otherwise continue indefinitely (a dance, a " +
                 "thinking pose), in seconds. 0 holds until something else stops it.")]
        private float _holdSeconds = 8f;

        private const int MaxGestureNamesInMessage = 8;

        /// <summary>The gesture played when the action has no <c>gesture</c> parameter; empty when unset.</summary>
        internal string DefaultGesture => _defaultGesture ?? string.Empty;

        /// <inheritdoc />
        protected override bool RequiresTarget => false;

        /// <inheritdoc />
        protected override async Task<ConvaiActionExecutionResult> ExecuteCoreAsync(
            ConvaiBodyAnimationController bodyAnimation,
            ConvaiActionInvocation invocation,
            CancellationToken cancellationToken)
        {
            string gesture = ResolveGestureName(invocation, _defaultGesture, out GestureNameSource source);
            if (string.IsNullOrWhiteSpace(gesture))
            {
                // Two different situations, and telling somebody the wrong one sends them to the
                // wrong place: an action that never asks for a gesture needs one set here, while an
                // action that asks and was not answered needs its wording looked at. Saying "this
                // behavior has no default one" while a default sits in the Inspector is the kind of
                // message that costs an hour.
                return ConvaiActionExecutionResult.Unhandled(
                    DeclaredButNotSent(invocation, "gesture")
                        ? "This action asks the Convai Character which gesture to make, and it sent " +
                          "none. The behavior's Default Gesture is deliberately not used here — it " +
                          "answers which gesture this behavior is for, which is only a question when " +
                          "the action has no gesture parameter of its own. If this keeps happening, " +
                          "the parameter's wording may not make clear that a value is always needed."
                        : "No gesture was named, and this behavior has no default one.");
            }

            float holdSeconds = Mathf.Max(0f, GetOverride(invocation, "duration", _holdSeconds));

            BodyAnimationActionHandle handle = bodyAnimation.PlayAction(
                gesture, new ActionPlayOptions { HoldSeconds = holdSeconds });

            if (handle.Failed)
            {
                return ConvaiActionExecutionResult.Unhandled(DescribeDecline(
                    gesture,
                    source,
                    ActionNameOf(invocation),
                    bodyAnimation.LastActionRequest,
                    handle.FailureReason,
                    bodyAnimation.AnimationSet));
            }

            using (cancellationToken.Register(handle.Stop))
            {
                bool finished = await handle.Completion;
                cancellationToken.ThrowIfCancellationRequested();

                return finished
                    ? ConvaiActionExecutionResult.Succeeded()
                    : ConvaiActionExecutionResult.Failed(
                        $"The '{gesture}' gesture was cut short by something else.",
                        ConvaiActionFailureReason.Interrupted);
            }
        }

        /// <summary>
        ///     Works out which gesture was asked for: the <c>gesture</c> parameter first, then this
        ///     behavior's default, and finally the action's own name — which is what makes a
        ///     one-action-per-gesture setup ("Wave", "Bow") work without any parameters at all.
        /// </summary>
        /// <remarks>
        ///     <b>An action that declares the parameter gets no default.</b> The default answers
        ///     "which gesture is this behavior for", which is only a question when the action has no
        ///     gesture parameter of its own. Where it does, a missing value is the Convai Character
        ///     failing to say which — and answering that with a stored gesture is how "thanks,
        ///     goodbye" became a hello wave on a live run, with nothing anywhere reporting it. See
        ///     <see cref="ConvaiActionExecutorBase.DeclaredButNotSent" />.
        /// </remarks>
        internal static string ResolveGestureName(ConvaiActionInvocation invocation, string defaultGesture) =>
            ResolveGestureName(invocation, defaultGesture, out _);

        /// <inheritdoc cref="ResolveGestureName(ConvaiActionInvocation,string)" />
        /// <param name="source">Where the returned name came from; <see cref="GestureNameSource.None" /> when it is empty.</param>
        internal static string ResolveGestureName(
            ConvaiActionInvocation invocation,
            string defaultGesture,
            out GestureNameSource source)
        {
            string requested = GetOverride(invocation, "gesture", string.Empty);
            if (!string.IsNullOrWhiteSpace(requested))
            {
                source = GestureNameSource.Parameter;
                return requested;
            }

            if (DeclaredButNotSent(invocation, "gesture"))
            {
                source = GestureNameSource.None;
                return string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(defaultGesture))
            {
                source = GestureNameSource.DefaultGesture;
                return defaultGesture;
            }

            string actionName = invocation?.Command?.Name ?? string.Empty;
            source = string.IsNullOrWhiteSpace(actionName) ? GestureNameSource.None : GestureNameSource.ActionName;
            return actionName;
        }

        /// <summary>
        ///     The gesture names an authored action can ask for, known before Play Mode, following
        ///     the same order as <see cref="ResolveGestureName(ConvaiActionInvocation,string)" />.
        ///     An action with a <c>gesture</c> parameter yields its Choice values; one without yields
        ///     the Default Gesture, or failing that the action's own name.
        /// </summary>
        /// <returns>
        ///     Where the names came from. <see cref="GestureNameSource.None" /> with no names added
        ///     when they are picked at run time (a free-text <c>gesture</c> parameter) and so cannot
        ///     be checked ahead of time.
        /// </returns>
        internal static GestureNameSource CollectAuthoredGestureNames(
            ConvaiActionDefinition definition,
            string defaultGesture,
            List<string> results)
        {
            if (definition == null || results == null)
                return GestureNameSource.None;

            ConvaiActionParameterDefinition parameter = definition.FindParameter("gesture");
            if (parameter != null)
            {
                if (parameter.Type != ConvaiActionParameterType.Choice || parameter.Choices == null)
                    return GestureNameSource.None;

                int before = results.Count;
                for (int i = 0; i < parameter.Choices.Count; i++)
                {
                    string choice = parameter.Choices[i];
                    if (!string.IsNullOrWhiteSpace(choice))
                        results.Add(choice.Trim());
                }

                return results.Count > before ? GestureNameSource.Parameter : GestureNameSource.None;
            }

            if (!string.IsNullOrWhiteSpace(defaultGesture))
            {
                results.Add(defaultGesture.Trim());
                return GestureNameSource.DefaultGesture;
            }

            string actionName = ConvaiActionDefinition.NormalizeActionName(definition.ActionName);
            if (string.IsNullOrEmpty(actionName))
                return GestureNameSource.None;

            results.Add(actionName);
            return GestureNameSource.ActionName;
        }

        /// <summary>
        ///     Why a gesture this behavior asked for did not play, worded for the person who has to
        ///     fix it: what was asked for and where the name came from, what the character's Body
        ///     Animation did with it, and what to change.
        /// </summary>
        /// <param name="request">The controller's record of the request that failed.</param>
        /// <param name="failureReason">The failed handle's reason, used when the record does not explain it.</param>
        internal static string DescribeDecline(
            string gesture,
            GestureNameSource source,
            string actionName,
            in BodyAnimationActionRequest request,
            string failureReason,
            ConvaiBodyAnimationSet animationSet)
        {
            switch (request.Outcome)
            {
                case BodyAnimationActionRequestOutcome.NoAnimationSet:
                    return $"'{gesture}' was not played because this character has no Animation Set, so it " +
                           "has no gestures. Assign one on its Body Animation controller.";

                case BodyAnimationActionRequestOutcome.NotInAnimationSet:
                    return DescribeMissingGesture(gesture, source, actionName, animationSet);

                case BodyAnimationActionRequestOutcome.Deferred:
                    return $"'{gesture}' was asked for before the character's body animation was ready. " +
                           "It plays once the animation graph is built, but this action could not wait for it.";

                case BodyAnimationActionRequestOutcome.BlockedByActiveAction:
                    return $"'{gesture}' could not start because '{request.ActionName}' is still playing " +
                           "and cannot be interrupted.";

                default:
                    return $"'{gesture}' could not be played ({failureReason}).";
            }
        }

        private static string DescribeMissingGesture(
            string gesture,
            GestureNameSource source,
            string actionName,
            ConvaiBodyAnimationSet animationSet)
        {
            string setName = animationSet != null ? animationSet.DisplayName : "(none)";
            string available = animationSet != null
                ? animationSet.DescribeActionNames(MaxGestureNamesInMessage)
                : "(none)";
            string missing = $"Animation Set '{setName}' has no gesture called '{gesture}'";

            switch (source)
            {
                case GestureNameSource.DefaultGesture:
                    return $"{missing}, which is this behavior's Default Gesture. Change the Default " +
                           $"Gesture to one the set has: {available}.";

                case GestureNameSource.ActionName:
                    return $"{missing}. The action '{actionName}' has no 'gesture' parameter and this " +
                           "behavior has no Default Gesture, so the action's own name was used as the " +
                           "gesture. Set a Default Gesture, add a 'gesture' parameter to the action, or " +
                           $"rename the action after a gesture the set has: {available}.";

                default:
                    return $"{missing}, the gesture the Convai Character asked for. Gestures the set has: " +
                           $"{available}.";
            }
        }

        private static string ActionNameOf(ConvaiActionInvocation invocation) =>
            invocation?.Definition?.ActionName ?? invocation?.Command?.Name ?? string.Empty;

        private void OnValidate() => _holdSeconds = Mathf.Max(0f, _holdSeconds);
    }
}
