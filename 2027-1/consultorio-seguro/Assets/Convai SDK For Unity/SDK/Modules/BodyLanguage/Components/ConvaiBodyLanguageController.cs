using System;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Modules;
using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Semantics;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Modules.BodyLanguage.Core;
using Convai.Modules.BodyLanguage.Core.Behaviors;
using Convai.Modules.BodyLanguage.Core.Diagnostics;
using Convai.Modules.BodyLanguage.Core.Gestures;
using Convai.Modules.BodyLanguage.Core.Pose;
using Convai.Modules.BodyLanguage.Core.Policy;
using Convai.Modules.BodyLanguage.Data;
using Convai.Modules.BodyLanguage.Integrations;
using Convai.Runtime.Embodiment.Speech;
using Convai.Runtime.Embodiment.ProceduralPose;
using Convai.Runtime.Components;
using Convai.Runtime.Diagnostics;
using Convai.Runtime.Embodiment;
using UnityEngine;
using Unity.Profiling;

namespace Convai.Modules.BodyLanguage.Components
{
    /// <summary>
    ///     The Convai Body Language system: conversational nonverbal direction for the
    ///     character's body. Body Animation moves the body; Body Language makes it speak —
    ///     when to gesture, how to hold the spine, how to breathe, and how the body
    ///     participates in listening. Behavior is authored through one
    ///     <see cref="ConvaiBodyLanguageProfile" /> asset.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The component runs its decision layer in the embodiment
    ///         <see cref="EmbodimentTickPhase.Cognition" /> tick: it reads the dialogue state and
    ///         emotion reading, resolves the profile's per-state policy, smooths policy transitions
    ///         so a state change never snaps, and lets the directors — posture, breathing,
    ///         gesticulation, head gestures, listening posture, fidgets, stance, postural sway,
    ///         idle macro-cycles and one-shot reactions — compute this tick's targets. Actuation
    ///         runs in <c>LateUpdate</c> (execution order
    ///         <see cref="EmbodimentExecutionOrders.BodyPose" />, after the Animator/PlayableGraph
    ///         has posed the skeleton and before Gaze): the solvers spring toward those targets and
    ///         every channel is accumulated onto one shared
    ///         <see cref="ProceduralPoseCompositor" />, which performs exactly one guarded,
    ///         swing-only write per bone per frame.
    ///     </para>
    ///     <para>
    ///         The rig is validated on enable and on every rig rebind: a missing Spine bone
    ///         makes the module inert with a single logged error — it never throws or logs per
    ///         frame. On enable (and on a successful rebind) the posture/breath master weight
    ///         ramps in from zero rather than snapping; on disable the solvers instantly restore
    ///         whatever pose the animator wrote (never a residual delta left on a bone). Call
    ///         <see cref="CaptureSnapshot()" /> for a full live view.
    ///     </para>
    /// </remarks>
    [EmbodimentModule(ModuleIds.BodyLanguage, "Body Language",
        Description = "Posture, breathing and small movements that keep the body alive.",
        Absence = "the body holds a still pose between animations, without breathing or shifting " +
                  "its weight.",
        Order = 40)]
    [AddComponentMenu("Convai/Embodiment/Body Language")]
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(EmbodimentExecutionOrders.BodyPose)]
    public sealed class ConvaiBodyLanguageController :
        ConvaiCharacterModule<ConvaiBodyLanguageProfile>,
        IEmbodimentTickable, IBodyLanguageFrameSources
    {
        // Single writer for the shared spine/shoulder/head-gesture chain: one guard, one restore
        // per frame, one write per bone per apply. Also registered on EmbodimentContext as the
        // BodyPose slot's compositor so Gaze's torso-aim entry routes through this same guard
        // rather than holding a second one (OnEnable/OnDisable below).
        private readonly ProceduralPoseCompositor _poseCompositor = new();
        private readonly BodyLanguageFramePipeline _pipeline;
        // Idle hand/wrist micro-life: owns its own guard (fingers/wrists are
        // BL-exclusive bones, outside the shared compositor's spine/shoulder/head/pelvis/leg
        // scope) — see HandMicroSolver's remarks.
        private readonly HandMicroSolver _handMicroSolver = new();
        private readonly ProceduralArmGestureSolver _coSpeechArmSolver = new();
        private Animator _handMicroAnimator;

        private ModuleTrace _trace;
        private bool _rigHandlerRegistered;

        // The acknowledgment nod on action-batch start. See
        // ActionPerformanceNodReactor remarks; registered/unregistered alongside the other seams.
        private ActionPerformanceNodReactor _actionPerformanceReactor;

        /// <summary>Nod intensity requested for the action acknowledgment beat (0..1).</summary>
        private const float ActionAcknowledgmentNodIntensity = 0.4f;
        private bool _runtimeInitialized;
        private bool _inert;
        private bool _hasSpine;
        private bool _hasChest;
        private bool _hasUpperChest;
        private bool _hasLeftShoulder;
        private bool _hasRightShoulder;

        // ── Conversational intelligence ──────────────────────────────────────
        // The anticipatory inhale and the listening backchannel both subscribe
        // to Domain events — cached delegate fields (assigned once in the constructor, not per
        // OnEnable) so repeated enable/disable cycles never allocate a fresh delegate. Both
        // subscriptions are Domain-only (CharacterAudioPlaybackStateChanged/PlayerSpeakingStateChanged
        // live in Convai.Domain.DomainEvents.Runtime), so this never creates a reference to the
        // LipSync/ConversationFlow module assemblies — module isolation intact.
        private readonly Action<CharacterAudioPlaybackStateChanged> _handleAudioPlaybackStateChanged;
        private readonly Action<PlayerSpeakingStateChanged> _handlePlayerSpeakingStateChanged;
        private ConvaiCharacter _character;
        private IEventHub _subscribedEventHub;
        private SubscriptionToken _audioPlaybackToken;
        private SubscriptionToken _playerSpeakingToken;

        /// <summary>Cached player view lookup — re-probed at most every <see cref="CameraReProbeIntervalSeconds" />, never read per frame.</summary>
        private Transform _playerView;

        private float _cameraProbeTimer;

        /// <summary>This tick's applied camera-distance amplitude LOD scale, slewed — 1 = no-op.</summary>
        private float _cameraLodScale = 1f;

        /// <summary>Minimum seconds between two player view lookups — a lookup, never a per-frame call.</summary>
        private const float CameraReProbeIntervalSeconds = 1f;

        DialogueState IBodyLanguageFrameSources.State => Context.ConversationFlowSource?.Current.Primary ?? DialogueState.Idle;
        EmotionStateFrame IBodyLanguageFrameSources.Emotion => Context.EmotionStateFrameSource?.CurrentFrame ?? EmotionStateFrame.Neutral;
        IExertionSource IBodyLanguageFrameSources.Exertion => Context.ExertionSource;
        IConversationalMotionBudget IBodyLanguageFrameSources.MotionBudget => Context.ConversationalMotionBudget;
        IGazeSource IBodyLanguageFrameSources.Gaze => Context.GazeSource;
        ICoSpeechPerformanceSource IBodyLanguageFrameSources.CoSpeech => Context.CoSpeechPerformanceSource;

        public ConvaiBodyLanguageController()
        {
            _pipeline = new BodyLanguageFramePipeline(_coSpeechArmSolver);
            _handleAudioPlaybackStateChanged = OnAudioPlaybackStateChanged;
            _handlePlayerSpeakingStateChanged = OnPlayerSpeakingStateChanged;
        }

        EmbodimentTickPhase IEmbodimentTickable.Phase => EmbodimentTickPhase.Cognition;

        int IEmbodimentTickable.TickOrder => EmbodimentTickOrders.BodyLanguage;

        /// <inheritdoc />
        protected override string ProfileModuleId => ModuleIds.BodyLanguage;

        /// <inheritdoc />
        protected override Func<ConvaiBodyLanguageProfile> DefaultProfileFactory =>
            ConvaiBodyLanguageProfile.CreateDefault;

        /// <summary>Whether the module is inert (unusable rig; one error logged, no per-tick work).</summary>
        internal bool IsInert => _inert;

        internal ModuleTrace Trace => _trace;

        /// <summary>
        ///     Number of consumers currently registered on the head-gesture channel (diagnostics/tests).
        /// </summary>
        internal int HeadGestureConsumerCount => _pipeline.HeadGestureConsumerCount;

        /// <summary>
        ///     The breathing director's currently active one-shot breath event — test/diagnostic
        ///     seam only (PlayMode coverage of the anticipatory-inhale
        ///     Domain-event subscription).
        /// </summary>
        internal BreathEventKind ActiveBreathEvent => _pipeline.ActiveBreathEvent;

        /// <summary>
        ///     Requests a scripted one-shot head gesture (Nod/Shake/Tilt) at the given intensity
        ///     (0..1, scales amplitude). Returns <c>false</c> when the director's single pending
        ///     slot is already occupied — see <see cref="HeadGestureDirector" />. Handle-free
        ///     request surface used by the tests; <see cref="Nod" /> is the public API.
        /// </summary>
        internal bool RequestHeadGesture(HeadGestureKind kind, float intensity = 1f) =>
            _pipeline.RequestHeadGesture(kind, intensity, out _);

        /// <summary>Latest published body-language reading.</summary>
        public BodyLanguageReading Current => _pipeline.Current;

        /// <summary>
        ///     Runtime expressiveness override, 0..1. Setting it wins over the
        ///     profile until the next profile hot-swap (<see cref="OnProfileApplied" /> clears
        ///     it back to "use the profile"). The getter returns the effective value — the
        ///     override when set, otherwise the profile's own resolved
        ///     <c>ConvaiBodyLanguageProfile.ResolveExpressiveness()</c> — as of the most recent
        ///     Cognition tick.
        /// </summary>
        public float Expressiveness
        {
            get => _pipeline.Expressiveness;
            set => _pipeline.Expressiveness = value;
        }

        /// <summary>
        ///     Whether the controller is in a state where its tick will actually advance and
        ///     drain scripted head-gesture handles. This is exactly the readiness gate the
        ///     Cognition tick and <c>LateUpdate</c> apply before touching the directors: the
        ///     component enabled and playing, the context and runtime present, the rig usable
        ///     (not inert), and an effective profile resolved. When this is <c>false</c> a
        ///     scripted request must NOT be enqueued — nothing would ever complete its handle —
        ///     so the scripted API instead degrades to an already-completed handle.
        /// </summary>
        private bool CanProcessScriptedHandles =>
            isActiveAndEnabled &&
            UnityEngine.Application.isPlaying &&
            Context != null &&
            _runtimeInitialized &&
            !_inert &&
            EffectiveProfile != null;

        /// <summary>
        ///     Requests a scripted one-shot head gesture (Nod/Shake/Tilt) at
        ///     <paramref name="intensity" /> (0..1, scales amplitude). Scripted requests share the
        ///     director's single active/pending slot with automatic programs (co-speech beats,
        ///     listening tilt-holds), so a scripted request can still be refused when that slot is
        ///     already occupied twice over.
        /// </summary>
        /// <returns>
        ///     A handle whose <see cref="HeadGestureHandle.Completion" /> resolves when the
        ///     program ends (naturally, superseded, or cleared via
        ///     <see cref="ClearScriptedOverrides" />). A request that is refused, or made on a
        ///     controller that cannot tick (disabled, not playing, inert from a missing rig, or
        ///     without an effective profile — see <see cref="CanProcessScriptedHandles" />),
        ///     returns an already-completed handle with <see cref="HeadGestureHandle.IsActive" />
        ///     <c>false</c> — never <c>null</c>, never throws, never hangs an <c>await</c>.
        /// </returns>
        public HeadGestureHandle Nod(HeadGestureKind kind, float intensity = 1f)
        {
            // Degrade gracefully: if the controller will not tick, nothing would
            // ever drain the handle, so never enqueue into the director — return an
            // already-completed handle instead of one that hangs forever.
            if (!CanProcessScriptedHandles)
                return CompletedHeadGestureHandle(kind, HeadGestureRefusal.Unavailable);

            bool accepted = _pipeline.RequestHeadGesture(kind, intensity, out int requestId);
            if (!accepted)
                return CompletedHeadGestureHandle(kind, HeadGestureRefusal.Busy);

            var handle = new HeadGestureHandle(this, requestId, kind);
            _pipeline.Track(handle);
            return handle;
        }

        private static HeadGestureHandle CompletedHeadGestureHandle(
            HeadGestureKind kind,
            HeadGestureRefusal refusal)
        {
            var handle = new HeadGestureHandle(null, 0, kind, refusal);
            handle.MarkCompleted();
            return handle;
        }

        /// <summary>
        ///     Requests a scripted semantic gesture cue, routed through the registered
        ///     <see cref="IConversationalGesturePerformer" /> with scripted priority over
        ///     automatic gesticulation.
        /// </summary>
        /// <remarks>
        ///     Dispatch is synchronous, so the result is the dispatch outcome. It does NOT track
        ///     the resulting clip through to its visual end. A refused cue is substituted by a
        ///     head-beat and posture pulse (see <see cref="TryEmitGestureCue" />).
        /// </remarks>
        /// <returns>
        ///     <c>true</c> when the gesture performer accepted the cue; <c>false</c> when it was
        ///     refused or substituted, or the controller cannot act (disabled, not playing, inert).
        ///     Never throws.
        /// </returns>
        public bool PulseGesture(GestureCue cue) => CanProcessScriptedHandles && TryEmitGestureCue(in cue);

        /// <summary>
        ///     Fire-and-forget one-shot bodily reaction. <see cref="ReactionKind.CatchBreath" />/
        ///     <see cref="ReactionKind.Sigh" /> route to the breathing system's own breath events;
        ///     <see cref="ReactionKind.SurpriseFlinch" />/<see cref="ReactionKind.AmusementBounce" />
        ///     route to the reaction system. Safe when the controller cannot tick (no-op — see
        ///     <see cref="CanProcessScriptedHandles" />). No handle: every envelope is sub-2-second
        ///     and not worth an awaitable contract. Respects the profile's own gates
        ///     (<see cref="ConvaiBodyLanguageProfile.EnableCatchBreath" />,
        ///     <see cref="ConvaiBodyLanguageProfile.EnableSigh" />,
        ///     <see cref="ConvaiBodyLanguageProfile.EnableReactions" />) — a disabled category is
        ///     silently dropped, same as the automatic on-entry beats.
        /// </summary>
        /// <param name="kind">The reaction to trigger. <see cref="ReactionKind.None" /> is a no-op.</param>
        /// <param name="intensity">Relative intensity, 0..1.</param>
        public void TriggerReaction(ReactionKind kind, float intensity = 1f)
        {
            if (!CanProcessScriptedHandles) return;
            _pipeline.TriggerReaction(EffectiveProfile, kind, intensity);
        }

        /// <summary>
        ///     Cancels and completes every outstanding handle issued by <see cref="Nod" /> so any
        ///     awaiting caller unblocks, and hands the
        ///     head-gesture channel back to the automatic directors. Idempotent — safe to call
        ///     when nothing is active.
        /// </summary>
        /// <remarks>
        ///     Only the controller's own tracked scripted requests are cancelled (via
        ///     <see cref="HeadGestureDirector.CancelRequest" />, matched by id); an autonomous
        ///     program the directors are running — a co-speech beat or a listening tilt-hold —
        ///     is left untouched and keeps playing. This is why it does NOT call
        ///     <see cref="HeadGestureDirector.Reset" />, which would wipe autonomous state too
        ///     ("directors resume").
        /// </remarks>
        public void ClearScriptedOverrides() => _pipeline.CompleteAllScriptedHandles();

        internal void ReleaseHeadGestureHandle(HeadGestureHandle handle) =>
            _pipeline.ReleaseHeadGestureHandle(handle);

        /// <inheritdoc />
        protected override void OnProfileApplied(ConvaiBodyLanguageProfile newProfile)
        {
            ConvaiBodyLanguageProfile effective = EffectiveProfile;
            _pipeline.ProfileApplied(_runtimeInitialized && effective != null);
            if (_trace != null && effective != null)
                _trace.Verbosity = effective.TraceVerbosity;
            if (_trace != null && _trace.IsEnabled(TraceVerbosity.State))
                _trace.State($"Profile applied: '{(newProfile != null ? newProfile.name : "(runtime default)")}'.");
        }

        /// <summary>
        ///     Makes sure this character has something tracking the beat of the conversation, because
        ///     most of what this module does is keyed off it.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Without it the module reads <see cref="DialogueState.Idle" /> forever: no leaning
        ///         in while the player talks, no breath before the character speaks, no freeze when
        ///         it is cut off. Nothing errors — the body just holds a neutral posture through the
        ///         whole conversation, which reads as the feature being subtle rather than absent.
        ///     </para>
        /// </remarks>
        private void EnsureConversationFlowSource()
        {
            if (Context == null || Context.ConversationFlowSource != null) return;

            Context.MarkConversationFlowDriverDemanded();
            Context.TryEnsureConversationFlowSource();
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            if (!enabled) return;
            if (!UnityEngine.Application.isPlaying) return;

            Context.RigBindingChanged += HandleRigBindingChanged;
            _rigHandlerRegistered = true;

            EnsureConversationFlowSource();
            EnsureRuntimeInitialized();

            // Registered after runtime init so the channel only becomes discoverable once the
            // controller itself is ready to serve TryGetOffset. Every service claimed here is
            // released again by base.OnDisable().
            ProvideService<IHeadGestureChannel>(_pipeline.HeadGestureChannel);

            // Claim the BodyPose slot's compositor so Gaze's torso-aim entry can find it
            // through the context (single owner per character — see the field's remarks).
            ProvideService<ProceduralPoseCompositor>(_poseCompositor);

            // Resolve this character's identity (mirrors
            // ConvaiEmotionController's own GetComponentInParent lookup) and subscribe to the
            // Domain-event seams. A missing EventHub (Context never populated with one — e.g. a
            // bare test rig) leaves both subscriptions unset, which simply means neither the
            // anticipatory inhale nor the listening backchannel fires — see
            // OnAudioPlaybackStateChanged/OnPlayerSpeakingStateChanged's own
            // CanProcessScriptedHandles guard for the same degradation on a live but
            // not-yet-ready controller.
            _character = GetComponentInParent<ConvaiCharacter>(true);
            SubscribeToEventHub();

            // The action acknowledgment reactor registers unconditionally (mirrors every other seam
            // registration above); the dispatcher's own Performance toggle decides whether it is
            // ever notified, so a disabled toggle is a true no-op.
            _actionPerformanceReactor ??= new ActionPerformanceNodReactor(this, ActionAcknowledgmentNodIntensity);
            ContributeService<IActionPerformanceReactor>(_actionPerformanceReactor);
        }

        /// <summary>Paired with <see cref="UnsubscribeFromEventHub" /> — see the fields' remarks.</summary>
        private void SubscribeToEventHub()
        {
            IEventHub hub = Context?.EventHub;
            if (hub == null) return;

            _audioPlaybackToken = hub.Subscribe<CharacterAudioPlaybackStateChanged>(_handleAudioPlaybackStateChanged);
            _playerSpeakingToken = hub.Subscribe<PlayerSpeakingStateChanged>(_handlePlayerSpeakingStateChanged);
            _subscribedEventHub = hub;
        }

        private void UnsubscribeFromEventHub()
        {
            IEventHub hub = _subscribedEventHub;
            if (hub == null) return;

            hub.Unsubscribe(_audioPlaybackToken);
            hub.Unsubscribe(_playerSpeakingToken);
            _audioPlaybackToken = default;
            _playerSpeakingToken = default;
            _subscribedEventHub = null;
        }

        /// <summary>
        ///     The anticipatory inhale fires on the earliest reliable pre-playback
        ///     signal available without a cross-module assembly reference —
        ///     <see cref="CharacterAudioPlaybackStateChanged" />.<c>Started()</c>. Verified
        ///     against the LipSync bridge (<c>ConvaiLipSyncBridge.OnAudioPlaybackStateChanged</c>):
        ///     this event is what OPENS the playback gate that starts the LipSync engine
        ///     producing frames, whose animator blend factor must then ramp up over further
        ///     frames before <c>CompositorDialoguePhaseAdapter.IsSpeechActive</c> (blend &gt;
        ///     0.01) can flip <see cref="DialogueState" /> to <c>Speaking</c> — so on that path
        ///     this signal is guaranteed-earlier by construction, not just usually-earlier.
        ///     A separate server-pushed <c>CharacterSpeechStateChanged</c> event can ALSO flip
        ///     Speaking directly (via <c>ConversationFlowStateMachine.Derive</c>'s
        ///     <c>IsCharacterSpeaking || IsLipSyncSpeaking</c> OR); its ordering relative to this
        ///     signal is not statically provable (platform/network dependent — the LipSync
        ///     bridge's own remarks note server speech state can lag WebGL audio playback, i.e.
        ///     arrive AFTER this signal there, though nothing guarantees the reverse never
        ///     happens on other platforms). The "state is not already Speaking" guard below
        ///     makes a late arrival on that path a safe, silent no-op rather than a
        ///     double-trigger, so the feature degrades gracefully per-utterance (falls back to
        ///     the pipeline's on-entry trigger) instead of failing outright
        ///     when the race is lost.
        /// </summary>
        private void OnAudioPlaybackStateChanged(CharacterAudioPlaybackStateChanged evt)
        {
            if (!evt.IsPlaying) return;
            if (_character == null || !_character.MatchesCharacterIdentity(evt.CharacterId)) return;
            if (!CanProcessScriptedHandles) return;

            ConvaiBodyLanguageProfile profile = EffectiveProfile;
            if (profile == null || !profile.EnableInhaleBeforeSpeaking) return;

            DialogueState state = Context.ConversationFlowSource?.Current.Primary ?? DialogueState.Idle;
            if (state == DialogueState.Speaking) return;

            _pipeline.NotifyAnticipatoryInhale(Time.time);
        }

        /// <summary>
        ///     The listening backchannel: a falling edge (the user just stopped
        ///     speaking) is a pause boundary — no energy/VAD threshold needed, the binary event
        ///     itself is the signal. Forwarded to <see cref="ListeningPostureDirector.NotifyUserPause" />
        ///     only while actually Listening — the director itself is otherwise
        ///     inert outside Listening, but the state check here also avoids probing
        ///     <see cref="CanProcessScriptedHandles" /> needlessly on every rising edge).
        /// </summary>
        private void OnPlayerSpeakingStateChanged(PlayerSpeakingStateChanged evt)
        {
            if (evt.IsSpeaking) return;
            if (!CanProcessScriptedHandles) return;

            DialogueState state = Context.ConversationFlowSource?.Current.Primary ?? DialogueState.Idle;
            if (state != DialogueState.Listening) return;

            _pipeline.NotifyUserPause();
        }

        protected override void OnDisable()
        {
            UnsubscribeFromEventHub();
            _character = null;

            if (_rigHandlerRegistered && Context != null)
            {
                Context.RigBindingChanged -= HandleRigBindingChanged;
                _rigHandlerRegistered = false;
            }

            // The head-gesture channel, the body-language source, the pose compositor and the
            // action-performance reactor are all released by base.OnDisable() below, which owns
            // every service this component provided.

            // Neutral report on disable: the budget owner holds the last
            // reported value indefinitely, so a disabling consumer must explicitly hand back 1f
            // rather than leave a stale non-neutral scale in effect.
            Context?.ConversationalMotionBudget?.ReportConversationalIntensity(1f);

            _pipeline.CompleteAllScriptedHandles();

            _pipeline.ResetDecisions();
            // Instant restore, not a timed fade: LateUpdate stops ticking the instant the
            // component disables, so the only way to guarantee zero residual delta is to
            // unwind whatever was written this frame right now (mirrors the gaze solver
            // chain's own disable/rebind reset). The shared guard's cached post-write value
            // matches this frame's final composite, so restoring it BEFORE either solver
            // resets its own state correctly unwinds the whole chain in one shot — restoring
            // after either Reset() would find the guard already emptied.
            _poseCompositor.RestoreStaleWrites();
            _pipeline.ResetPose();
            _poseCompositor.Clear();
            _handMicroSolver.Reset();
            _coSpeechArmSolver.Reset();
            // Clearing the last-seen co-speech sequence with the solver it gates: a stale value
            // surviving a disable/enable cycle would make the next request whose sequence happens
            // to match it look like one already played, and swallow it.
            _handMicroAnimator = null;
            _inert = false;
            _hasSpine = false;
            _hasChest = false;
            _hasUpperChest = false;
            _hasLeftShoulder = false;
            _hasRightShoulder = false;
            _runtimeInitialized = false;
            _playerView = null;
            _cameraProbeTimer = 0f;
            _cameraLodScale = 1f;

            _pipeline.ResetState();

            base.OnDisable();
        }

        /// <summary>
        ///     Cognition tick: dialogue state → resolved per-state policy → smoothed policy →
        ///     emotion modulation → posture/breathing director targets for this tick's
        ///     <c>LateUpdate</c> solve.
        /// </summary>
        private static readonly ProfilerMarker TickMarker = new("Convai.BodyLanguage.Tick");

        void IEmbodimentTickable.EmbodimentTick(float deltaTime)
        {
            using ProfilerMarker.AutoScope profileScope = TickMarker.Auto();
            if (!UnityEngine.Application.isPlaying || Context == null) return;
            EnsureRuntimeInitialized();
            if (_inert) return;
            ConvaiBodyLanguageProfile profile = EffectiveProfile;
            if (profile == null) return;

            var frame = new BodyLanguageCognitionFrame
            {
                Profile = profile, DeltaTime = deltaTime, Time = Time.time,
                Sources = this
            };
            TickCognition(_pipeline, frame, Context);
        }

        // Speech services are provisioned after posture and before breathing. The optional hook runs
        // right after the first provision so an Edit Mode test can supply a speech source at that same
        // point; EmbodimentContext only creates its real providers in Play Mode.
        internal static void TickCognition(
            BodyLanguageFramePipeline pipeline, BodyLanguageCognitionFrame frame,
            EmbodimentContext context, System.Action<EmbodimentContext> afterPlaybackWitness = null)
        {
            pipeline.BeginCognition(in frame);

            // Keep provisioning after posture and before breathing. Providers may register
            // services here; moving them to the top of the tick changes that observation point.
            context.EnsureSpeechPlaybackWitness();
            afterPlaybackWitness?.Invoke(context);
            frame.SpeechEnergy = context.EnsureSpeechEnergyProvider();
            frame.SpeechPulse = context.EnsureSpeechPulseSource();
            pipeline.CompleteCognition(in frame);
        }

        /// <summary>
        ///     Semantic-channel entry point: routes an explicit
        ///     <see cref="GestureCue" /> through the registered
        ///     <see cref="IConversationalGesturePerformer" />, respecting suppression and the
        ///     profile's semantic-cue refractory. Returns the dispatch outcome directly;
        ///     <see cref="PulseGesture" /> is the public wrapper around it.
        /// </summary>
        internal bool TryEmitGestureCue(in GestureCue cue)
        {
            if (Context == null) return false;
            ConvaiBodyLanguageProfile profile = EffectiveProfile;
            if (profile == null) return false;
            var frame = new BodyLanguageCognitionFrame
            {
                Profile = profile,
                GesturePerformer = Context.ConversationalGesturePerformer,
                Sources = this
            };
            return _pipeline.TryEmitGestureCue(in cue, in frame);
        }

        /// <summary>
        ///     Camera-distance amplitude LOD: resolves and slews
        ///     <see cref="_cameraLodScale" />. The player's view is only ever resolved here, at most
        ///     once every <see cref="CameraReProbeIntervalSeconds" /> — never per frame. Toggled
        ///     off ⇒ the scale snaps to exactly 1, leaving no residual slew behind; a
        ///     resolved-but-currently-null
        ///     camera (e.g. a transient scene-load gap) instead feeds a target of 1 through the
        ///     SAME slew as a real distance change, so it composes with "camera cuts never pop
        ///     amplitude" rather than being a special-cased snap.
        /// </summary>
        private void UpdateCameraDistanceLod(ConvaiBodyLanguageProfile profile, float deltaTime)
        {
            if (!profile.EnableCameraDistanceLod)
            {
                _cameraLodScale = 1f;
                return;
            }

            _cameraProbeTimer -= deltaTime;
            if (_cameraProbeTimer <= 0f)
            {
                _playerView = ConvaiPlayerView.ResolveView();
                _cameraProbeTimer = CameraReProbeIntervalSeconds;
            }

            float target = _playerView != null
                ? CameraDistanceLod.ScaleForDistance(Vector3.Distance(_playerView.position, transform.position))
                : 1f;

            _cameraLodScale = Mathf.MoveTowards(_cameraLodScale, target, CameraDistanceLod.MaxScaleChangePerSecond * deltaTime);
        }

        private static readonly ProfilerMarker LateUpdateMarker = new("Convai.BodyLanguage.LateUpdate");

        private void LateUpdate()
        {
            using ProfilerMarker.AutoScope profileScope = LateUpdateMarker.Auto();
            if (!UnityEngine.Application.isPlaying || Context == null) return;
            if (!_runtimeInitialized || _inert) return;
            ConvaiBodyLanguageProfile profile = EffectiveProfile;
            if (profile == null || !_poseCompositor.IsBound) return;
            float deltaTime = Time.deltaTime;

            _poseCompositor.BeginFrame();
            UpdateCameraDistanceLod(profile, deltaTime);
            var frame = new BodyLanguagePoseFrame
            {
                Profile = profile, DeltaTime = deltaTime, CameraLodScale = _cameraLodScale,
                AnimatedTorsoLocalRotation = _poseCompositor.AnimatedTorsoLocalRotation,
                HasAnimatedPoseSample = _poseCompositor.HasAnimatedPoseSample,
                HasLegChain = _poseCompositor.HasLegChain,
                LegChainNearFullExtension = _poseCompositor.LegChainNearFullExtension,
                HasHeadChain = _poseCompositor.HasHeadChain
            };
            BodyLanguagePose pose = _pipeline.Solve(in frame);
            ApplyPose(in pose, deltaTime);

            _handMicroSolver.MaxFingerCurlDegrees = pose.MaxFingerCurlDegrees;
            _handMicroSolver.MaxWristMicroDegrees = pose.MaxWristMicroDegrees;
            _coSpeechArmSolver.AmplitudeScale = pose.ArmAmplitudeScale;
            GestureSuppression handSuppression = Context.ConversationalMotionBudget?.HardSuppression ?? GestureSuppression.None;
            _handMicroSolver.Tick(Time.time, _coSpeechArmSolver.IsActive ? 0f : pose.HandMicroWeight, deltaTime);
            _coSpeechArmSolver.Tick(deltaTime,
                handSuppression == GestureSuppression.None ? _pipeline.MasterWeight : 0f);
            _pipeline.CompletePose(Context?.ConversationalGesturePerformer?.CurrentSuppression ?? GestureSuppression.None, deltaTime);
        }

        private void ApplyPose(in BodyLanguagePose pose, float deltaTime)
        {
            _poseCompositor.LegCompensationEnabled = pose.LegCompensationEnabled;
            if (pose.WeightShiftsEnabled)
                _poseCompositor.AddPelvis(pose.Pelvis.x, pose.Pelvis.y, pose.Pelvis.z);
            _poseCompositor.AddSpineChainSwing(pose.Spine.x, pose.Spine.y);
            _poseCompositor.AddPostureSilhouette(pose.Posture.x, pose.Posture.y);
            _poseCompositor.AddSpineChainSwingBallistic(pose.BallisticSpine.x, pose.BallisticSpine.y);
            _poseCompositor.AddShoulderLift(pose.ShoulderLift);
            // Preserve the two additions: pre-summing the ballistic lanes changes float rounding.
            _poseCompositor.AddShoulderLiftBallistic(pose.ShoulderShrug);
            _poseCompositor.AddShoulderLiftBallistic(pose.ShoulderFlinch);
            _poseCompositor.AddShoulderTension(pose.ShoulderTension);
            if (pose.StabilizeHead)
                _poseCompositor.AddBreathHeadStabilization(pose.BreathHeadStabilization.x, pose.BreathHeadStabilization.y);
            if (pose.HasHeadGesture)
            {
                if (Mathf.Abs(pose.HeadGesture.x) >= 1e-5f || Mathf.Abs(pose.HeadGesture.y) >= 1e-5f || Mathf.Abs(pose.HeadGesture.z) >= 1e-5f)
                    _poseCompositor.AddHeadGesture(pose.HeadGesture.x, pose.HeadGesture.y, pose.HeadGesture.z);
                _poseCompositor.AddNeckGesture(pose.NeckGesture.x, pose.NeckGesture.y, pose.NeckGesture.z);
            }
            _poseCompositor.ApplyAccumulated(deltaTime);
        }

        /// <summary>Fills <paramref name="snapshot" /> with the live body language state.</summary>
        public void CaptureSnapshot(BodyLanguageSnapshot snapshot)
        {
            if (snapshot == null) return;
            snapshot.Clear();
            _pipeline.CaptureSnapshot(snapshot, EffectiveProfile);
            snapshot.DialogueState = Context?.ConversationFlowSource?.Current.Primary ?? DialogueState.Idle;
            snapshot.IsInert = _inert;
            snapshot.HasSpine = _hasSpine;
            snapshot.HasChest = _hasChest;
            snapshot.HasUpperChest = _hasUpperChest;
            snapshot.HasShoulders = _hasLeftShoulder && _hasRightShoulder;
            snapshot.HasProceduralArmChain = _coSpeechArmSolver.HasArmChain;
            snapshot.HasProceduralFingerChain = _handMicroSolver.HasFingers;
            snapshot.GesticulationSuppression = Context?.ConversationalGesturePerformer?.CurrentSuppression ?? GestureSuppression.None;
            snapshot.CameraLodScale = _cameraLodScale;
            IConversationalMotionBudget budget = Context?.ConversationalMotionBudget;
            snapshot.UsingMotionBudget = budget != null;
            snapshot.UpperBodyOccupancy = budget?.UpperBodyOccupancy01 ?? 0f;
            snapshot.SternumLeverMeters = _poseCompositor.SternumLeverMeters;
            snapshot.AppliedSpineSagittalDegrees = _poseCompositor.AppliedSpineSagittalDegrees;
            snapshot.AppliedSpineLateralDegrees = _poseCompositor.AppliedSpineLateralDegrees;
        }

        /// <summary>Allocating convenience overload of <see cref="CaptureSnapshot(BodyLanguageSnapshot)" />.</summary>
        public BodyLanguageSnapshot CaptureSnapshot()
        {
            var snapshot = new BodyLanguageSnapshot();
            CaptureSnapshot(snapshot);
            return snapshot;
        }

        private void HandleRigBindingChanged(IStandardRigBinding rigBinding)
        {
            // Rebind support: recalibrate weights and reset solver state so the first tick
            // after a rebind produces no residual delta from the old rig. As in OnDisable, the
            // shared guard must be restored BEFORE the compositor rebinds or either solver
            // resets its own state — the guard's cached post-write value only matches this
            // frame's final composite before Bind/Reset() clears it.
            _poseCompositor.RestoreStaleWrites();
            _poseCompositor.Bind(Context?.EnsureRigBinding());
            ValidateRig();
            _handMicroAnimator = GetComponentInChildren<Animator>(true);
            _handMicroSolver.Reset();
            _handMicroSolver.Bind(_handMicroAnimator);
            _coSpeechArmSolver.Reset();
            _coSpeechArmSolver.Bind(_handMicroAnimator);
            _pipeline.RebindPose();
            _trace?.State("Rig binding changed — body language bones re-probed and recalibrated.");
        }

        private void EnsureRuntimeInitialized()
        {
            if (_runtimeInitialized) return;

            ConvaiBodyLanguageProfile p = EffectiveProfile;
            if (p == null) return;

            _trace ??= new ModuleTrace(name, LogCategory.BodyLanguage);
            _trace.Verbosity = p.TraceVerbosity;

            _poseCompositor.Bind(Context?.EnsureRigBinding());
            ValidateRig();
            // Hand micro-life needs the Animator directly (HumanBodyBones wrist/finger lookup);
            // IStandardRigBinding has no Animator accessor, so resolve it the same way
            // ConvaiBodyAnimationController does.
            _handMicroAnimator = GetComponentInChildren<Animator>(true);
            _handMicroSolver.Bind(_handMicroAnimator);
            _coSpeechArmSolver.Bind(_handMicroAnimator);
            var seeds = new BodyLanguageSeeds
            {
                Breath = DeterministicEmbodimentRandom.CreateSeed(this, 0xB0DE1A17u),
                Gesticulation = DeterministicEmbodimentRandom.CreateSeed(this, 0x6E57C01Au),
                Fidget = DeterministicEmbodimentRandom.CreateSeed(this, 0xF1D6E7DEu),
                Listening = DeterministicEmbodimentRandom.CreateSeed(this, 0x715E7E57u),
                Stance = DeterministicEmbodimentRandom.CreateSeed(this, 0x57A2CEDAu),
                Sway = DeterministicEmbodimentRandom.CreateSeed(this, 0x5A755AEDu),
                MacroCycle = DeterministicEmbodimentRandom.CreateSeed(this, 0xC1C1E5EEu)
            };
            _pipeline.Initialize(in seeds, _trace);

            if (_trace.IsEnabled(TraceVerbosity.State))
                _trace.State(
                    $"Body language runtime initialized. inert={_inert} spine={_hasSpine} chest={_hasChest} " +
                    $"upperChest={_hasUpperChest} shoulders={_hasLeftShoulder && _hasRightShoulder} " +
                    $"transition={p.PolicyTransitionSeconds:0.00}s emotionModulation={p.EnableEmotionModulation}");

            _runtimeInitialized = true;
        }

        /// <summary>
        ///     Reads this enable/rebind's inertness and rig-shape flags off the already-bound
        ///     <see cref="_poseCompositor" /> (the caller binds it first — see
        ///     <see cref="EnsureRuntimeInitialized" />/<see cref="HandleRigBindingChanged" />):
        ///     Spine is required (missing ⇒ inert with a single error); Chest/UpperChest/
        ///     Shoulders are optional. Also logs the spine-chain redistribution and shoulder-channel
        ///     notices at bind time, because the compositor itself never logs. Never logs per frame.
        /// </summary>
        private void ValidateRig()
        {
            bool wasInert = _inert;

            _hasSpine = _poseCompositor.IsBound;
            _hasChest = _poseCompositor.HasChest;
            _hasUpperChest = _poseCompositor.HasUpperChest;
            _hasLeftShoulder = _poseCompositor.LeftShoulder != null;
            _hasRightShoulder = _poseCompositor.RightShoulder != null;

            if (Context?.EnsureRigBinding() == null)
            {
                _inert = true;
                if (!wasInert)
                    _trace?.Error(
                        "[ConvaiBodyLanguageController] No Character Rig could be resolved. Body language " +
                        "needs a Humanoid character with a Character Rig (added automatically for " +
                        "Humanoid Animators). Body Language stays inactive.");
                return;
            }

            if (!_hasSpine)
            {
                _inert = true;
                if (!wasInert)
                    _trace?.Error(
                        "[ConvaiBodyLanguageController] The Character Rig has no Spine bone. Check that the " +
                        "Animator avatar is Humanoid and the spine chain is mapped; Body Language stays " +
                        "inactive until a Spine bone exists.");
                return;
            }

            _inert = false;

            if (_trace != null && _trace.IsEnabled(TraceVerbosity.State))
            {
                if (!_hasChest || !_hasUpperChest)
                    _trace.State(
                        $"Posture/breath redistribution — chest={_hasChest} upperChest={_hasUpperChest}: " +
                        $"spine={_poseCompositor.SpineWeight:0.00} chest={_poseCompositor.ChestWeight:0.00} " +
                        $"upperChest={_poseCompositor.UpperChestWeight:0.00}.");
                if (!(_hasLeftShoulder && _hasRightShoulder))
                    _trace.State("Shoulder tension channel disabled — one or both shoulder bones are missing.");
            }
        }
    }
}
