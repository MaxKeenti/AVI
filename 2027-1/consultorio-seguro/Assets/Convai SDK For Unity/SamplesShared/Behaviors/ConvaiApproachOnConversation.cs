using System;
using System.Threading;
using Convai.Domain.Logging;
using Convai.Modules.BodyAnimation.Components;
using Convai.Runtime.Components;
using Convai.Runtime.Logging;
using UnityEngine;

namespace Convai.Sample.Behaviors
{
    /// <summary>
    ///     Recipe sample for a "social approach": when the Character becomes ready to converse,
    ///     it walks up to the player (stopping at a proxemics-friendly distance) and turns to
    ///     face them. Composed entirely from public API — <see cref="ConvaiNavMeshLocomotion.MoveToAsync" />
    ///     and <see cref="ConvaiBodyAnimationController.FaceTowards" /> — so it ships as sample
    ///     policy rather than a module capability.
    /// </summary>
    /// <remarks>
    ///     Place this on a <see cref="ConvaiCharacter" /> that also carries <see cref="ConvaiBodyAnimationController" /> and
    ///     <see cref="ConvaiNavMeshLocomotion" />. If either is missing, or no
    ///     <see cref="ConvaiPlayer" /> can be found, the behaviour logs once and stays inert.
    /// </remarks>
    [AddComponentMenu("Convai/Samples/Approach On Conversation")]
    [RequireComponent(typeof(ConvaiCharacter))]
    public sealed class ConvaiApproachOnConversation : MonoBehaviour
    {
        [SerializeField]
        [Tooltip("Master switch — disable to stop approaching on conversation start without removing the component.")]
        private bool _approachOnConversationStart = true;

        [SerializeField]
        [Tooltip("When enabled, the Character only turns to face the player and never walks over.")]
        private bool _faceOnlyNoWalk;

        [SerializeField, Min(0f)]
        [Tooltip("Stop this far (meters) from the player instead of walking into them.")]
        private float _stoppingDistance = 1.8f;

        [SerializeField]
        [Tooltip("Body animation controller driving this character. When empty, resolved from this hierarchy.")]
        private ConvaiBodyAnimationController _bodyAnimation;

        [SerializeField]
        [Tooltip("NavMesh locomotion used to walk toward the player. When empty, resolved from this hierarchy.")]
        private ConvaiNavMeshLocomotion _locomotion;

        [SerializeField]
        [Tooltip("Player to approach. When empty, resolved from the first ConvaiPlayer found in the scene.")]
        private ConvaiPlayer _player;

        private CancellationTokenSource _approach;
        private ConvaiCharacter _character;
        private bool _loggedInert;

        private void OnEnable()
        {
            _character = GetComponent<ConvaiCharacter>();
            _character.OnCharacterReady += HandleCharacterReady;
        }

        private void OnDisable()
        {
            _character.OnCharacterReady -= HandleCharacterReady;
            CancelApproach();
        }

        private void HandleCharacterReady()
        {
            if (!_approachOnConversationStart) return;
            if (!ResolveDependencies()) return;

            Vector3 toPlayer = _player.transform.position - transform.position;
            toPlayer.y = 0f;
            float distance = toPlayer.magnitude;

            if (_faceOnlyNoWalk || _locomotion == null || distance <= _stoppingDistance)
            {
                FacePlayer();
                return;
            }

            Vector3 destination = _player.transform.position - toPlayer.normalized * _stoppingDistance;
            ApproachAsync(destination);
        }

        private async void ApproachAsync(Vector3 destination)
        {
            CancelApproach();
            var approach = new CancellationTokenSource();
            _approach = approach;

            try
            {
                ConvaiMoveResult result = await _locomotion.MoveToAsync(destination, approach.Token);
                if (result != ConvaiMoveResult.Interrupted)
                    FacePlayer();
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                if (_approach == approach)
                    _approach = null;
                approach.Dispose();
            }
        }

        /// <summary>Cancels an in-flight approach cleanly (e.g. the conversation ends mid-walk).</summary>
        private void CancelApproach() => _approach?.Cancel();

        private void FacePlayer()
        {
            if (_bodyAnimation == null || _player == null) return;

            Vector3 direction = _player.transform.position - transform.position;
            direction.y = 0f;
            if (direction.sqrMagnitude < 1e-6f) return;

            _bodyAnimation.FaceTowards(direction, "ApproachOnConversation");
        }

        private bool ResolveDependencies()
        {
            if (_bodyAnimation == null)
            {
                _bodyAnimation = GetComponentInParent<ConvaiBodyAnimationController>(true)
                                  ?? GetComponentInChildren<ConvaiBodyAnimationController>(true);
            }

            if (_locomotion == null)
            {
                _locomotion = GetComponentInParent<ConvaiNavMeshLocomotion>(true)
                              ?? GetComponentInChildren<ConvaiNavMeshLocomotion>(true);
            }

            if (_player == null)
                _player = FindAnyObjectByType<ConvaiPlayer>();

            if (_bodyAnimation != null && _player != null) return true;

            if (!_loggedInert)
            {
                _loggedInert = true;
                ConvaiLogger.Warning(
                    $"[ConvaiApproachOnConversation] '{name}' missing " +
                    $"{(_bodyAnimation == null ? "ConvaiBodyAnimationController" : "a ConvaiPlayer in the scene")} " +
                    "— staying inert.",
                    LogCategory.Animation);
            }

            return false;
        }
    }
}
