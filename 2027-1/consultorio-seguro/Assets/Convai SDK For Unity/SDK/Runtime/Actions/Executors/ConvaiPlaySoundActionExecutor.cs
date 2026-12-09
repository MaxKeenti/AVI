using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Logging;
using Convai.Runtime.Components;
using Convai.Runtime.Logging;
using UnityEngine;

namespace Convai.Runtime.Actions
{
    /// <summary>
    ///     Plays a sound when the character performs the action — a doorbell, a machine starting up,
    ///     a chime that confirms something worked. It uses an ordinary Unity
    ///     <see cref="AudioSource" />, so nothing else has to be set up on the object making the noise.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Works with or without a target, and that is your choice when you author the
    ///         action.</b> Author it with no target and assign an Audio Source below, and it simply
    ///         plays — "play a chime". Author it with a target and leave the Audio Source empty, and
    ///         the sound comes from whatever the character was asked to act on — "play a sound from
    ///         the machine". Same behavior, two actions.
    ///     </para>
    ///     <para>
    ///         <b>It never plays through a character's voice.</b> The Audio Source is either the one
    ///         assigned below or one on the object the action points at. A character's voice Audio
    ///         Source (the one with a <see cref="ConvaiAudioOutput" />) is never picked up
    ///         automatically, whether it belongs to this character or to the character the action
    ///         points at, because a sound mixed into it disturbs that character's voice. With no other
    ///         Audio Source available the action declines and says what to assign.
    ///     </para>
    ///     <para>
    ///         When <c>Wait for the sound to finish</c> is on and the action is cancelled — because a
    ///         newer action replaced it, or it timed out — the Audio Source is stopped as the action
    ///         unwinds, so a cancelled action leaves no sound hanging behind it. A voice Audio Source
    ///         assigned below is never stopped, since that would silence the character for the rest of
    ///         the session.
    ///     </para>
    /// </remarks>
    [AddComponentMenu("Convai/Actions/Play Sound")]
    [ConvaiActionArchetype(
        "Play Sound",
        ActionName = "Play Sound",
        Description = "Plays a sound. Give the action a target and the sound comes from that object; " +
                      "author it with no target and assign an Audio Source instead.",
        TargetRequirement = ConvaiActionTargetRequirement.Either,
        Parameters = new[] { "volume,Number" },
        ParameterDescriptions = new[]
        {
            "Playback volume from 0 (silent) to 1 (full authored volume). Omit it to use the " +
            "executor's Inspector setting."
        })]
    public sealed class ConvaiPlaySoundActionExecutor : ConvaiTargetedActionExecutor
    {
        /// <summary>
        ///     Extra time allowed on top of the clip's own length before the wait gives up. Covers a
        ///     source playing slower than normal pitch and ordinary frame jitter, so a clip that did
        ///     finish is never reported as stuck.
        /// </summary>
        private const float WaitGraceSeconds = 0.5f;

        [SerializeField]
        [Tooltip("The Audio Source to play through. Leave empty to use one on the object the action " +
                 "points at. A character's voice Audio Source is never picked automatically.")]
        private AudioSource _audioSource;

        [SerializeField]
        [Tooltip("The sound to play. Leave empty to play whatever clip the Audio Source already has.")]
        private AudioClip _clip;

        [SerializeField]
        [Range(0f, 1f)]
        [Tooltip("How loud to play it, relative to the Audio Source's own volume. The character can " +
                 "ask for a different level per call with the 'volume' parameter.")]
        private float _volume = 1f;

        [SerializeField]
        [Tooltip("Hold the action open until the sound finishes. Turn this on when the next action " +
                 "should not start until the sound is done.")]
        private bool _waitForSoundToFinish;

        private bool _voiceSourceWarned;

        /// <inheritdoc />
        protected override bool RequiresTarget => false;

        /// <inheritdoc />
        protected override async Task<ConvaiActionExecutionResult> ExecuteCoreAsync(
            ConvaiActionInvocation invocation,
            CancellationToken cancellationToken)
        {
            AudioSource source = ResolveAudioSource(invocation);
            if (source == null)
            {
                return ConvaiActionExecutionResult.Unhandled(
                    "No Audio Source to play through. Assign one on this behavior, or add an Audio " +
                    "Source to the object this action points at.");
            }

            // A runtime-only clip is not a sound the author chose: a character's voice source plays
            // the LiveKit stream's constant carrier, which would be a loud thump as a one-shot.
            AudioClip sourceClip = source.clip != null && (source.clip.hideFlags & HideFlags.DontSave) == 0
                ? source.clip
                : null;
            AudioClip clip = _clip != null ? _clip : sourceClip;
            if (clip == null)
            {
                return ConvaiActionExecutionResult.Failed(
                    "No sound to play. Assign a clip on this behavior or on the Audio Source.",
                    ConvaiActionFailureReason.InvalidState);
            }

            float volume = Mathf.Clamp01(GetOverride(invocation, "volume", _volume));

            // PlayOneShot for both cases: it layers on top of the source instead of replacing its
            // authored clip, and it scales volume per call, so playing a sound never leaves the
            // Audio Source configured differently than the scene author left it.
            source.PlayOneShot(clip, volume);

            if (!_waitForSoundToFinish)
                return ConvaiActionExecutionResult.Succeeded();

            float pitch = Mathf.Abs(source.pitch);
            float clipSeconds = pitch > 0.01f ? clip.length / pitch : clip.length;

            // Stopping on cancellation is registered only around the wait: outside it the sound is
            // fire-and-forget by design, and stopping the source then would silence audio this action
            // is no longer responsible for. A voice source is never stopped: that ends its stream.
            using (IsVoiceSource(source) ? default : cancellationToken.Register(source.Stop))
            {
                await ConvaiActionAsyncUtility.WaitSecondsAsync(clipSeconds + WaitGraceSeconds, cancellationToken);
            }

            return ConvaiActionExecutionResult.Succeeded();
        }

        /// <summary>
        ///     Finds the Audio Source to use: the explicitly assigned one first, then the first one on
        ///     the object this action points at (including its children) that is not a character's
        ///     voice. Never searches the character — see the note on this class.
        /// </summary>
        private AudioSource ResolveAudioSource(ConvaiActionInvocation invocation)
        {
            if (_audioSource != null)
            {
                if (!_voiceSourceWarned && IsVoiceSource(_audioSource))
                {
                    _voiceSourceWarned = true;
                    ConvaiLogger.Warning(
                        $"[{nameof(ConvaiPlaySoundActionExecutor)}] The Audio Source assigned on '{name}' is a " +
                        "character's voice, so sounds played through it mix into that voice. Assign a separate " +
                        "Audio Source for sounds.",
                        LogCategory.Actions);
                }

                return _audioSource;
            }

            GameObject targetObject = ResolvePhysicalTarget(invocation, CharacterTransform.position, out _);
            if (targetObject == null) return null;

            foreach (AudioSource candidate in targetObject.GetComponentsInChildren<AudioSource>(true))
                if (!IsVoiceSource(candidate))
                    return candidate;

            return null;
        }

        private static bool IsVoiceSource(AudioSource source) => source.TryGetComponent(out ConvaiAudioOutput _);

        /// <summary>
        ///     Keeps the volume inside 0–1. The <c>Range</c> attribute only constrains the Inspector
        ///     slider, so a script or a stale asset can still write something outside it.
        /// </summary>
        private void OnValidate() => _volume = Mathf.Clamp01(_volume);
    }
}
