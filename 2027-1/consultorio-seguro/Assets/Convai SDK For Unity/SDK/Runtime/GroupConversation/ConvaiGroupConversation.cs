using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Convai.CoreApi;
using Convai.Domain.Logging;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Room;
using Convai.Runtime.Logging;
using Convai.Runtime.Utilities;
using UnityEngine;

namespace Convai.Runtime.GroupConversation
{
    /// <summary>
    ///     Turns a multi-character room into a group voice conversation: the characters talk among themselves,
    ///     the server decides who speaks next, and the player overhears and joins with push-to-talk.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The mode is opt-in: a room is a group conversation only when this component is enabled at connect.
    ///         It supplies the scene brief, topics, aliases and setting overrides to the connect, then follows the
    ///         room's <see cref="GroupConversationSession" />: it streams spatial updates, feeds gaze to
    ///         push-to-talk, and re-raises the session's events.
    ///     </para>
    ///     <para>
    ///         Events are raised on the main thread with immutable snapshots. Commands complete when the server
    ///         answers, or return a timed-out, refused, or disconnected result. Canceling an operation stops
    ///         waiting for its answer; it cannot retract a command already sent.
    ///     </para>
    /// </remarks>
    [DisallowMultipleComponent]
    [AddComponentMenu("Convai/Group Conversation")]
    public sealed class ConvaiGroupConversation : MonoBehaviour, IGroupConversationConnectSource,
        IInjectable<IConvaiSceneServices>
    {
        private const float DefaultHearingRangeM = 10f;
        private const float DefaultGroupRadiusM = 4f;
        private const string LogPrefix = "[Convai Group Conversation]";

        [SerializeField]
        [ConvaiInspectorSection("Scene")]
        [Tooltip("How the characters refer to the player. Leave empty for the server's default, \"the visitor\".")]
        private string _playerDisplayName = string.Empty;

        [SerializeField]
        [TextArea(3, 10)]
        [ConvaiInspectorSection("Scene")]
        [Tooltip("The situation every character knows: where they are, who they are to each other, what just " +
                 "happened. Required; at most 4000 characters.")]
        private string _sceneBrief;

        [SerializeField]
        [ConvaiInspectorSection("Topics")]
        [Tooltip("What the characters talk about, in order. The server moves to the next one after a lull. At most 20.")]
        private List<GroupConversationTopicSettings> _topics = new();

        [SerializeField]
        [ConvaiInspectorSection("Members")]
        [Tooltip("Optional per-character settings. Every character listed here must be in the room's roster.")]
        private List<MemberSettings> _members = new();

        [SerializeField]
        [ConvaiInspectorSection("Spatial")]
        [Tooltip("The center of the group; distance to the group is measured from it. Leave empty to use the " +
                 "characters' center when the conversation starts.")]
        private Transform _anchor;

        [SerializeField]
        [ConvaiInspectorSection("Spatial Overrides", Advanced = true)]
        [Tooltip("Distances the server uses. Only the ones you override are sent; the rest keep the server's defaults.")]
        private SpatialOverrides _spatial = new();

        [SerializeField]
        [ConvaiInspectorSection("Timing Overrides", Advanced = true)]
        [Tooltip("Timings the server uses. Only the ones you override are sent; the rest keep the server's defaults.")]
        private TimingOverrides _timing = new();

        [SerializeField]
        [ConvaiInspectorSection("Gaze")]
        [Tooltip("Let each character's gaze follow the conversation as the player hears it: listeners watch whoever " +
                 "is speaking, and a speaker looks at whoever its line is for. Needs a Gaze Controller on each character.")]
        private bool _driveGaze = true;

        [SerializeField]
        [ConvaiInspectorSection("Spatial")]
        [Tooltip("Layers used to test visibility and what the player is looking at.")]
        private LayerMask _spatialQueryLayers = Physics.DefaultRaycastLayers;

        // Enabled components, oldest first. Only the newest drives the room; the next takes over when it goes.
        private static readonly List<ConvaiGroupConversation> Enabled = new();

        private readonly SpatialUpdateScheduler _scheduler = new();
        private ConvaiManager _manager;
        private ConvaiRoomManager _room;
        private GroupConversationSession _session;
        private GroupConversationSpatialSampler _sampler;
        private double _nextSpatialSampleAt;
        private bool _warnedLateEnable;
        // The snapshot of the session's newest player-utterance, rebuilt only when that payload changes.
        private PlayerUtterancePayload _lastPlayerUtterancePayload;
        private GroupConversationPlayerUtterance _lastPlayerUtterance;
        private const double SpatialSampleIntervalSeconds = 0.1d;

        // The session _sampler was built for. Re-attaching it keeps the default anchor at the members' start
        // positions instead of wherever they stand now.
        private GroupConversationSession _samplerSession;
        private float _sessionGroupRadiusM;
        private float _sessionHearingRangeM;

        /// <summary>The enabled group conversation component in the scene; null when there is none.</summary>
        public static ConvaiGroupConversation Active { get; private set; }

        /// <summary>
        ///     Puts the Gaze module's head-turn director on a component that drives gaze. Runtime cannot reference
        ///     that module, so it installs this at load; null when the module is absent.
        /// </summary>
        internal static Action<ConvaiGroupConversation> GazeDirectorInstaller { get; set; }

        /// <summary>The running conversation; null until a group-mode connect succeeds and after the room goes.</summary>
        internal GroupConversationSession Session => _session;

        /// <summary>The last server state, or null until a state arrives.</summary>
        public GroupConversationStatus Status { get; private set; }

        /// <summary>The last player addressing decision, or null until one arrives.</summary>
        public GroupConversationPlayerUtterance LastPlayerUtterance
        {
            get
            {
                PlayerUtterancePayload last = _session?.LastPlayerUtterance;
                if (last == null) return null;
                if (!ReferenceEquals(last, _lastPlayerUtterancePayload))
                {
                    _lastPlayerUtterancePayload = last;
                    _lastPlayerUtterance = new GroupConversationPlayerUtterance(last);
                }

                return _lastPlayerUtterance;
            }
        }

        /// <summary>The server state; Unknown when no state has arrived.</summary>
        public GroupConversationState State => _session?.State ?? GroupConversationState.Unknown;

        /// <summary>The newest spatial measurement, sampled at 10 Hz or every frame during a press; not necessarily the last one sent.</summary>
        public SpatialSnapshot LastSnapshot { get; private set; }

        /// <summary>
        ///     The distance from the anchor, in metres, within which a character is part of the group: the value the
        ///     session connected with, else the next connect's. Without an override it is the SDK's copy of the
        ///     service default, 4 m.
        /// </summary>
        public float GroupRadius => _session != null ? _sessionGroupRadiusM :
            _spatial.GroupRadiusM.Sent ?? DefaultGroupRadiusM;

        /// <summary>
        ///     The distance from the player, in metres, within which the conversation runs: the value the session
        ///     connected with, else the next connect's. Without an override it is the SDK's copy of the service
        ///     default, 10 m.
        /// </summary>
        public float HearingRange => _session != null ? _sessionHearingRangeM :
            _spatial.HearingRangeM.Sent ?? DefaultHearingRangeM;

        /// <summary>Whether the characters' heads follow the conversation.</summary>
        public bool DriveGaze
        {
            get => _driveGaze;
            set
            {
                _driveGaze = value;
                if (isActiveAndEnabled) GazeDirectorInstaller?.Invoke(this);
            }
        }

        /// <summary>The shared situation, applied at the next connect.</summary>
        public string SceneBrief { get => _sceneBrief; set { WarnNextConnect(); _sceneBrief = value; } }

        /// <summary>How characters refer to the player at the next connect. Empty uses the server default.</summary>
        public string PlayerDisplayName { get => _playerDisplayName; set { WarnNextConnect(); _playerDisplayName = value; } }

        /// <summary>The spatial anchor used when the next session starts.</summary>
        public Transform Anchor { get => _anchor; set { WarnNextConnect(); _anchor = value; } }

        /// <summary>Topics for the next connect. Assign a new list to change the authored topics.</summary>
        public IReadOnlyList<GroupConversationTopicSettings> Topics
        {
            get => _topics.AsReadOnly();
            set
            {
                WarnNextConnect();
                _topics = value == null ? new List<GroupConversationTopicSettings>() :
                    new List<GroupConversationTopicSettings>(value);
            }
        }

        /// <summary>Layers queried for visibility and gaze when the next session starts.</summary>
        public LayerMask SpatialQueryLayers
        {
            get => _spatialQueryLayers;
            set { WarnNextConnect(); _spatialQueryLayers = value; }
        }

        /// <summary>Whether client-ready has been sent after member readiness or the readiness timeout.</summary>
        public bool IsStarted => _session?.IsStarted == true;

        /// <summary>Room events of the current session that never arrived; 0 without a session.</summary>
        public int MissedEventCount => _session?.MissedEventCount ?? 0;

        /// <summary>Room events of the current session that arrived after a newer one; 0 without a session.</summary>
        public int LateEventCount => _session?.LateEventCount ?? 0;

        /// <summary>Raised once the attached session sends client-ready.</summary>
        public event Action Started;

        /// <summary>
        ///     Raised when the attached session ends, is replaced, or this component stops following it.
        ///     <see cref="State" />, <see cref="Status" /> and <see cref="IsStarted" /> are already reset. Treat
        ///     every <see cref="LineStarted" /> without a <see cref="LineEnded" /> as over.
        /// </summary>
        public event Action Stopped;

        /// <summary>
        ///     Replaces the words that address a character at the next connect. Null or no aliases removes the
        ///     character's entry, so it no longer has to be in the room's roster.
        /// </summary>
        public void SetAliases(ConvaiCharacter character, IEnumerable<string> aliases)
        {
            if (character == null) throw new ArgumentNullException(nameof(character));
            var replacement = aliases == null ? new List<string>() : new List<string>(aliases);
            WarnNextConnect();
            if (replacement.Count == 0)
            {
                _members.RemoveAll(m => m != null && m.Character == character);
                return;
            }

            MemberSettings member = _members.Find(item => item != null && item.Character == character);
            if (member == null) _members.Add(new MemberSettings { Character = character, Aliases = replacement });
            else member.Aliases = replacement;
        }

        /// <summary>The trimmed, nonempty aliases authored for a character.</summary>
        public IReadOnlyList<string> GetAliases(ConvaiCharacter character) =>
            ((IGroupConversationConnectSource)this).GetAliases(character);

        private void WarnNextConnect()
        {
            if (_session != null)
                ConvaiLogger.Warning($"{LogPrefix} Configuration changes apply at the next connection.", LogCategory.SDK);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void ResetStatics()
        {
            Enabled.Clear();
            Active = null;
        }

        /// <summary>Raised with the session when one starts, and with null when it ends.</summary>
        internal event Action<GroupConversationSession> SessionChanged;

        /// <summary>The server sent a newer conversation state; <see cref="Status" /> already holds it.</summary>
        public event Action<GroupConversationStatus> StateChanged;

        /// <summary>A member got the floor. Later events carry new snapshots with the same LineId.</summary>
        public event Action<GroupConversationLine> LineStarted;

        /// <summary>
        ///     A line's addressee arrived, at most once per addressee, after its <see cref="LineStarted" /> and
        ///     before its <see cref="LineEnded" />. It can arrive at any point while the line plays.
        /// </summary>
        public event Action<GroupConversationLine> LineAddresseeResolved;

        /// <summary>A line finished. Its <see cref="GroupConversationLine.Text" /> is what was said; do not log it.</summary>
        public event Action<GroupConversationLine> LineEnded;

        /// <summary>The server resolved what the player said, and to whom. Its transcript must not be logged.</summary>
        public event Action<GroupConversationPlayerUtterance> PlayerUtteranceResolved;

        /// <summary>The server refused a command: its message type, its code and its message.</summary>
        public event Action<GroupConversationCommandFailure> CommandFailed;

        /// <summary>Override for <c>hearing_range_m</c>, in metres, at the next connect; null uses the service default.</summary>
        public float? HearingRangeOverride
        {
            get => _spatial.HearingRangeM.Sent;
            set => SetOverride(ref _spatial.HearingRangeM, value, "hearing_range_m");
        }

        /// <summary>Override for <c>pause_hysteresis_m</c>, in metres, at the next connect; null uses the service default.</summary>
        public float? PauseHysteresisOverride
        {
            get => _spatial.PauseHysteresisM.Sent;
            set => SetOverride(ref _spatial.PauseHysteresisM, value, "pause_hysteresis_m");
        }

        /// <summary>Override for <c>address_radius_m</c>, in metres, at the next connect; null uses the service default.</summary>
        public float? AddressRadiusOverride
        {
            get => _spatial.AddressRadiusM.Sent;
            set => SetOverride(ref _spatial.AddressRadiusM, value, "address_radius_m");
        }

        /// <summary>Override for <c>group_radius_m</c>, in metres, at the next connect; null uses the service default.</summary>
        public float? GroupRadiusOverride
        {
            get => _spatial.GroupRadiusM.Sent;
            set => SetOverride(ref _spatial.GroupRadiusM, value, "group_radius_m");
        }

        /// <summary>Override for <c>gaze_dwell_threshold</c> at the next connect; null uses the service default.</summary>
        public float? GazeDwellThresholdOverride
        {
            get => _spatial.GazeDwellThreshold.Sent;
            set => SetOverride(ref _spatial.GazeDwellThreshold, value, "gaze_dwell_threshold");
        }

        /// <summary>Override for <c>lull_seconds</c> at the next connect; null uses the service default.</summary>
        public float? LullSecondsOverride
        {
            get => _timing.LullSeconds.Sent;
            set => SetOverride(ref _timing.LullSeconds, value, "lull_seconds");
        }

        /// <summary>Override for <c>player_reply_wait_seconds</c> at the next connect; null uses the service default.</summary>
        public float? PlayerReplyWaitSecondsOverride
        {
            get => _timing.PlayerReplyWaitSeconds.Sent;
            set => SetOverride(ref _timing.PlayerReplyWaitSeconds, value, "player_reply_wait_seconds");
        }

        /// <summary>Override for <c>reply_to_question_window_seconds</c> at the next connect; null uses the service default.</summary>
        public float? ReplyToQuestionWindowSecondsOverride
        {
            get => _timing.ReplyToQuestionWindowSeconds.Sent;
            set => SetOverride(ref _timing.ReplyToQuestionWindowSeconds, value, "reply_to_question_window_seconds");
        }

        /// <summary>Override for <c>empty_transcript_timeout_seconds</c> at the next connect; null uses the service default.</summary>
        public float? EmptyTranscriptTimeoutSecondsOverride
        {
            get => _timing.EmptyTranscriptTimeoutSeconds.Sent;
            set => SetOverride(ref _timing.EmptyTranscriptTimeoutSeconds, value, "empty_transcript_timeout_seconds");
        }

        /// <summary>Override for <c>greeting_reentry_seconds</c> at the next connect; null uses the service default.</summary>
        public float? GreetingReentrySecondsOverride
        {
            get => _timing.GreetingReentrySeconds.Sent;
            set => SetOverride(ref _timing.GreetingReentrySeconds, value, "greeting_reentry_seconds");
        }

        /// <summary>Override for <c>line_timeout_seconds</c> at the next connect; null uses the service default.</summary>
        public float? LineTimeoutSecondsOverride
        {
            get => _timing.LineTimeoutSeconds.Sent;
            set => SetOverride(ref _timing.LineTimeoutSeconds, value, "line_timeout_seconds");
        }

        private void SetOverride(ref FloatOverride setting, float? value, string key)
        {
            string error = value.HasValue ? GroupConversationLimits.DescribeInvalidOverride(key, value.Value) : null;
            if (error != null) throw new ArgumentOutOfRangeException(nameof(value), $"{key} {error}.");
            WarnNextConnect();
            setting.Override = value.HasValue;
            if (value.HasValue) setting.Value = value.Value;
        }

        private void OnValidate()
        {
            _topics ??= new List<GroupConversationTopicSettings>();
            _members ??= new List<MemberSettings>();
            _spatial ??= new SpatialOverrides();
            _timing ??= new TimingOverrides();
            _spatial.HearingRangeM.Value = ClampSerializedOverride(_spatial.HearingRangeM.Value, GroupConversationLimits.MaxDistanceM);
            _spatial.PauseHysteresisM.Value = ClampSerializedOverride(_spatial.PauseHysteresisM.Value, GroupConversationLimits.MaxDistanceM);
            _spatial.AddressRadiusM.Value = ClampSerializedOverride(_spatial.AddressRadiusM.Value, GroupConversationLimits.MaxDistanceM);
            _spatial.GroupRadiusM.Value = ClampSerializedOverride(_spatial.GroupRadiusM.Value, GroupConversationLimits.MaxDistanceM);
            _spatial.GazeDwellThreshold.Value = ClampSerializedOverride(_spatial.GazeDwellThreshold.Value, 1f);
            _timing.LullSeconds.Value = ClampSerializedOverride(_timing.LullSeconds.Value, GroupConversationLimits.MaxDurationSeconds);
            _timing.PlayerReplyWaitSeconds.Value = ClampSerializedOverride(_timing.PlayerReplyWaitSeconds.Value, GroupConversationLimits.MaxDurationSeconds);
            _timing.ReplyToQuestionWindowSeconds.Value = ClampSerializedOverride(_timing.ReplyToQuestionWindowSeconds.Value, GroupConversationLimits.MaxDurationSeconds);
            _timing.EmptyTranscriptTimeoutSeconds.Value = ClampSerializedOverride(_timing.EmptyTranscriptTimeoutSeconds.Value, GroupConversationLimits.MaxDurationSeconds);
            _timing.GreetingReentrySeconds.Value = ClampSerializedOverride(_timing.GreetingReentrySeconds.Value, GroupConversationLimits.MaxDurationSeconds);
            _timing.LineTimeoutSeconds.Value = ClampSerializedOverride(_timing.LineTimeoutSeconds.Value, GroupConversationLimits.MaxDurationSeconds);
            // Ticking Drive Gaze during Play installs or unbinds the director, as the property does.
            if (UnityEngine.Application.isPlaying && isActiveAndEnabled) GazeDirectorInstaller?.Invoke(this);
        }

        private static float ClampSerializedOverride(float value, float maximum) =>
            float.IsNaN(value) ? 0f : Mathf.Clamp(value, 0f, maximum);

        private void OnEnable()
        {
            ConvaiGroupConversation previous = Active;
            if (previous != null && previous != this)
            {
                ConvaiLogger.Warning(
                    $"{LogPrefix} '{previous.name}' and '{name}' both have an enabled group conversation; " +
                    $"'{name}' is used.", LogCategory.SDK);
                // One driver per room: two would double the spatial-update rate and alternate their anchors.
                previous.UnbindRoom();
                previous.AttachSession(null);
            }

            Enabled.Remove(this);
            Enabled.Add(this);
            Active = this;
            if (_driveGaze) GazeDirectorInstaller?.Invoke(this);
            ConvaiSceneComponents.Register(this);
            BindRoom();
        }

        private void OnDisable()
        {
            ConvaiSceneComponents.Unregister(this);
            Enabled.Remove(this);
            bool wasActive = Active == this;
            if (wasActive) Active = Enabled.Count > 0 ? Enabled[Enabled.Count - 1] : null;

            UnbindRoom();
            AttachSession(null);
            // The component still enabled takes over the room at once, so the next connect still finds a source.
            if (wasActive && Active != null) Active.BindRoom();
        }

        private void Update()
        {
            if (Active != this) return;

            BindRoom();
            GroupConversationSession session = _session;
            if (session == null) return;

            double now = Time.unscaledTimeAsDouble;
            bool pressing = session.ActivePressId != null;
            if (pressing || LastSnapshot == null || now >= _nextSpatialSampleAt)
            {
                LastSnapshot = _sampler.Sample();
                _nextSpatialSampleAt = now + SpatialSampleIntervalSeconds;
            }

            SpatialSnapshot snapshot = LastSnapshot;
            if (pressing) session.ObserveGaze(snapshot?.GazeMembershipId, Mathf.Min(Time.unscaledDeltaTime, 0.1f));
            if (!session.IsStarted) return;
            if (!_scheduler.ShouldSend(snapshot, now)) return;

            _scheduler.MarkSent(snapshot, now);
            _ = SendSpatialUpdateAsync(session, snapshot);
        }

        /// <summary>
        ///     Pauses the conversation after the current line; it stays <see cref="GroupConversationState.Paused" />
        ///     until resumed. Before <see cref="Started" /> the newest pause or resume is held and sent once it starts.
        /// </summary>
        public IConvaiOperation<ServerCommandResult> PauseAsync() => _session?.PauseAsync() ?? NoSession("conversation-control");

        /// <summary>Resumes a paused conversation. Before <see cref="Started" /> it is held, like <see cref="PauseAsync" />.</summary>
        public IConvaiOperation<ServerCommandResult> ResumeAsync() => _session?.ResumeAsync() ?? NoSession("conversation-control");

        /// <summary>Moves on to the next authored topic. Refused with <c>conversation_not_started</c> before <see cref="Started" />.</summary>
        public IConvaiOperation<ServerCommandResult> NextTopicAsync() => _session?.NextTopicAsync() ?? NoSession("conversation-control");

        /// <summary>Switches to a topic once the current line finishes.</summary>
        /// <param name="starter">The member who opens it; null lets the server choose.</param>
        public IConvaiOperation<ServerCommandResult> SetTopicAsync(string id, string text, ConvaiCharacter starter = null)
        {
            if (_session == null) return NoSession("conversation-control");

            string starterMembershipId = null;
            if (starter != null && !_session.TryGetMembershipId(starter, out starterMembershipId))
                return NotAMember(starter, nameof(starter));

            return _session.SetTopicAsync(id, text, starterMembershipId);
        }

        /// <summary>Tells the characters that something happened in the world.</summary>
        /// <param name="reaction">Whether characters may react at the next free moment, rather than just know it.</param>
        /// <param name="audience">The members who learn of it; none means everyone.</param>
        public IConvaiOperation<ServerCommandResult> SendSceneEventAsync(string text, SceneEventReaction reaction, params ConvaiCharacter[] audience)
        {
            if (reaction != SceneEventReaction.None && reaction != SceneEventReaction.Volunteer)
                return ConvaiOperation<ServerCommandResult>.Failed(new ArgumentOutOfRangeException(nameof(reaction)));
            if (_session == null) return NoSession("scene-event");
            if (audience == null || audience.Length == 0) return _session.SendSceneEventAsync(text, reaction == SceneEventReaction.Volunteer);

            // An unknown character is refused rather than dropped: dropping them all would tell everyone.
            var membershipIds = new string[audience.Length];
            for (int i = 0; i < audience.Length; i++)
                if (!_session.TryGetMembershipId(audience[i], out membershipIds[i]))
                    return NotAMember(audience[i], nameof(audience));

            return _session.SendSceneEventAsync(text, reaction == SceneEventReaction.Volunteer, membershipIds);
        }

        /// <summary>The scene character seated as <paramref name="membershipId" />.</summary>
        public bool TryGetCharacter(string membershipId, out ConvaiCharacter character)
        {
            character = null;
            if (_session == null || !_session.TryGetMember(membershipId, out GroupMember member) ||
                member.Character == null) return false;

            character = member.Character;
            return true;
        }

        /// <summary>
        ///     Follows <paramref name="session" />, or nothing when it is null: re-raises its events, samples
        ///     its members at 10 Hz or every frame during a press, and sends their spatial updates once it has started.
        /// </summary>
        internal void AttachSession(GroupConversationSession session)
        {
            if (ReferenceEquals(session, _session)) return;

            bool hadSession = _session != null;
            if (hadSession)
            {
                _session.Started -= OnStarted;
                _session.StateChanged -= OnStateChanged;
                _session.LineStarted -= OnLineStarted;
                _session.LineAddressee -= OnLineAddressee;
                _session.LineEnded -= OnLineEnded;
                _session.PlayerUtterance -= OnPlayerUtterance;
                _session.CommandFailed -= OnCommandFailed;
            }

            _session = session;
            Status = session?.LastState == null ? null : new GroupConversationStatus(session.LastState);
            LastSnapshot = null;
            _nextSpatialSampleAt = 0;
            // The first snapshot of a new session goes out at once.
            _scheduler.Reset();
            if (hadSession)
                SafeEventInvoker.Invoke(Stopped, null, "ConvaiGroupConversation.Stopped", LogCategory.Events);

            if (session != null)
            {
                session.Started += OnStarted;
                session.StateChanged += OnStateChanged;
                session.LineStarted += OnLineStarted;
                session.LineAddressee += OnLineAddressee;
                session.LineEnded += OnLineEnded;
                session.PlayerUtterance += OnPlayerUtterance;
                session.CommandFailed += OnCommandFailed;

                if (!ReferenceEquals(session, _samplerSession))
                {
                    _sessionGroupRadiusM = _spatial.GroupRadiusM.Sent ?? DefaultGroupRadiusM;
                    _sessionHearingRangeM = _spatial.HearingRangeM.Sent ?? DefaultHearingRangeM;
                    session.LineTimeoutSeconds = _timing.LineTimeoutSeconds.Sent ?? 20f;
                    var members = new (string MembershipId, ConvaiCharacter Character)[session.Members.Count];
                    for (int i = 0; i < members.Length; i++)
                        members[i] = (session.Members[i].MembershipId, session.Members[i].Character);
                    _sampler = new GroupConversationSpatialSampler(members, () => ConvaiPlayerView.ResolveView(), _anchor, ResolvePlayerRoot(), _spatialQueryLayers, _manager);
                    _samplerSession = session;
                }
            }

            SafeEventInvoker.Invoke(SessionChanged, session, null, "ConvaiGroupConversation.SessionChanged",
                LogCategory.Events);
        }

        GroupConversationConnectRequest IGroupConversationConnectSource.BuildConnectRequest(
            IReadOnlyList<ConvaiCharacter> roster, out string error)
        {
            GroupConversationConnectRequest request = BuildRequest(roster, out error);
            return error == null ? request : null;
        }

        /// <summary>
        ///     The request a connect with <paramref name="roster" /> sends. It is built even when
        ///     <paramref name="error" /> names a problem, so the Editor can check the rest of it too.
        /// </summary>
        internal GroupConversationConnectRequest BuildRequest(IReadOnlyList<ConvaiCharacter> roster, out string error)
        {
            // GroupConversationRequestValidator checks the limits; this reports the first problem that only the
            // authored references can show.
            error = null;
            for (int i = 0; i < _members.Count; i++)
            {
                ConvaiCharacter character = _members[i]?.Character;
                if (character == null) continue;

                if (!Contains(roster, character))
                {
                    error ??= $"Members[{i}]: '{character.name}' is not one of the room's characters.";
                    continue;
                }

                for (int j = 0; j < i; j++)
                {
                    if (_members[j]?.Character != character) continue;

                    error ??= $"Members[{i}]: '{character.name}' is already listed at Members[{j}].";
                    break;
                }
            }

            // A default id (t1, t2, ... by position) skips ids taken by an authored id or an earlier default.
            var takenIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (GroupConversationTopicSettings topic in _topics)
            {
                string id = Trimmed(topic?.Id);
                if (id != null) takenIds.Add(id);
            }

            var topics = new List<GroupConversationTopic>(_topics.Count);
            for (int i = 0; i < _topics.Count; i++)
            {
                GroupConversationTopicSettings topic = _topics[i];
                string text = Trimmed(topic?.Text);
                if (text == null) error ??= $"Topics[{i}].Text is required.";

                ConvaiCharacter starter = topic?.Starter;
                if (starter != null && !Contains(roster, starter))
                {
                    error ??= $"Topics[{i}].Starter: '{starter.name}' is not one of the room's characters.";
                    starter = null;
                }

                string topicId = Trimmed(topic?.Id);
                if (topicId == null)
                {
                    int n = i + 1;
                    while (takenIds.Contains($"t{n}")) n++;
                    topicId = $"t{n}";
                    takenIds.Add(topicId);
                }

                topics.Add(new GroupConversationTopic
                {
                    Id = topicId,
                    Text = text ?? string.Empty,
                    StarterCharacterId = starter != null ? starter.CharacterId : null
                });
            }

            string displayName = Trimmed(_playerDisplayName);
            return new GroupConversationConnectRequest
            {
                Player = displayName != null ? new GroupConversationPlayer { DisplayName = displayName } : null,
                Scene = new GroupConversationScene { Brief = Trimmed(_sceneBrief) ?? string.Empty, Topics = topics },
                Spatial = _spatial.ToRequest(),
                Timing = _timing.ToRequest()
            };
        }

        IReadOnlyList<string> IGroupConversationConnectSource.GetAliases(ConvaiCharacter character)
        {
            for (int i = 0; i < _members.Count; i++)
            {
                MemberSettings member = _members[i];
                if (member == null || member.Character == null || member.Character != character) continue;
                if (member.Aliases == null) break;

                var aliases = new List<string>(member.Aliases.Count);
                foreach (string alias in member.Aliases)
                {
                    string trimmed = Trimmed(alias);
                    if (trimmed != null) aliases.Add(trimmed);
                }

                return aliases;
            }

            return Array.Empty<string>();
        }

        void IInjectable<IConvaiSceneServices>.InjectDependencies(IConvaiSceneServices services)
        {
            _manager = services.Manager;
            // A manager that wakes after this component connects in its Start, before this component's next Update.
            if (Active == this) BindRoom();
        }

        // Runs every frame: the manager can appear after this component, and can be replaced or destroyed.
        private void BindRoom()
        {
            ConvaiManager manager = _manager;
            ConvaiRoomManager room = manager != null && manager.RoomManager != null ? manager.RoomManager : null;
            if (ReferenceEquals(room, _room)) return;

            UnbindRoom();
            if (room == null) return;

            _room = room;
            room.GroupConversationConnectSource = this;
            if (Active == this && room.IsConnected && !room.IsGroupConversationRoom && !_warnedLateEnable)
            {
                _warnedLateEnable = true;
                ConvaiLogger.Warning($"{LogPrefix} Enable Group Conversation before connecting. " +
                                    "This room is already connected in ordinary multi-character mode.", LogCategory.SDK);
            }
            room.GroupConversationSessionChanged += AttachSession;
            if (room.GroupConversationSession != null) AttachSession(room.GroupConversationSession);
        }

        private void UnbindRoom()
        {
            ConvaiRoomManager room = _room;
            if (ReferenceEquals(room, null)) return;

            _room = null;
            if (ReferenceEquals(room.GroupConversationConnectSource, this)) room.GroupConversationConnectSource = null;
            room.GroupConversationSessionChanged -= AttachSession;
            // The room's session goes with it; one attached another way (the simulator) stays.
            if (_session != null && ReferenceEquals(_session, room.GroupConversationSession)) AttachSession(null);
        }

        private Transform ResolvePlayerRoot()
        {
            ConvaiPlayer player = _manager != null ? _manager.Player : null;
            return player != null ? player.transform : null;
        }

        private static async Task SendSpatialUpdateAsync(GroupConversationSession session, SpatialSnapshot snapshot)
        {
            try
            {
                await session.SendSpatialUpdateAsync(snapshot);
            }
            catch (Exception ex)
            {
                // Nothing awaits this send. The next change or heartbeat sends a fresh full snapshot.
                ConvaiLogger.Warning($"{LogPrefix} A spatial-update was not sent: {ex.GetType().Name}",
                    LogCategory.SDK);
            }
        }

        private void OnStarted() =>
            SafeEventInvoker.Invoke(Started, null, "ConvaiGroupConversation.Started", LogCategory.Events);

        private void OnStateChanged(ConversationStatePayload state)
        {
            Status = new GroupConversationStatus(state);
            SafeEventInvoker.Invoke(StateChanged, Status, null, "ConvaiGroupConversation.StateChanged", LogCategory.Events);
        }

        private void OnLineStarted(ConversationLine line) =>
            SafeEventInvoker.Invoke(LineStarted, new GroupConversationLine(line), null,
                "ConvaiGroupConversation.LineStarted", LogCategory.Events);

        private void OnLineAddressee(ConversationLine line) =>
            SafeEventInvoker.Invoke(LineAddresseeResolved, new GroupConversationLine(line), null,
                "ConvaiGroupConversation.LineAddresseeResolved", LogCategory.Events);

        private void OnLineEnded(ConversationLine line) =>
            SafeEventInvoker.Invoke(LineEnded, new GroupConversationLine(line), null,
                "ConvaiGroupConversation.LineEnded", LogCategory.Events);

        private void OnPlayerUtterance(PlayerUtterancePayload utterance)
        {
            GroupConversationPlayerUtterance snapshot = ReferenceEquals(utterance, _session?.LastPlayerUtterance)
                ? LastPlayerUtterance
                : new GroupConversationPlayerUtterance(utterance);
            SafeEventInvoker.Invoke(PlayerUtteranceResolved, snapshot, null,
                "ConvaiGroupConversation.PlayerUtteranceResolved", LogCategory.Events);
        }

        private void OnCommandFailed(string type, string code, string message) =>
            SafeEventInvoker.Invoke(CommandFailed, new GroupConversationCommandFailure(type, code, message), null,
                "ConvaiGroupConversation.CommandFailed", LogCategory.Events);

        private static IConvaiOperation<ServerCommandResult> NoSession(string commandType) =>
            ConvaiOperation<ServerCommandResult>.Succeeded(new ServerCommandResult(
                commandType, ServerCommandStatus.NotConnected, "no_session"));

        private static IConvaiOperation<ServerCommandResult> NotAMember(ConvaiCharacter character, string parameterName) =>
            ConvaiOperation<ServerCommandResult>.Failed(new ArgumentException(
                $"'{(character != null ? character.name : "null")}' is not a member of this group conversation.",
                parameterName));

        private static bool Contains(IReadOnlyList<ConvaiCharacter> roster, ConvaiCharacter character)
        {
            if (roster == null) return false;

            for (int i = 0; i < roster.Count; i++)
                if (roster[i] == character)
                    return true;

            return false;
        }

        private static string Trimmed(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        [Serializable]
        internal sealed class MemberSettings
        {
            [Tooltip("A character in the room's roster.")]
            public ConvaiCharacter Character;

            [Tooltip("Other words the player may use for this character, such as \"boss\". At most 5, each at " +
                     "most 32 characters.")]
            public List<string> Aliases = new();
        }

        [Serializable]
        internal struct FloatOverride
        {
            [Tooltip("Send Value instead of the server's default.")]
            public bool Override;

            [Tooltip("The value sent when Override is on. It starts at the server's default.")]
            public float Value;

            public FloatOverride(float serverDefault)
            {
                Override = false;
                Value = serverDefault;
            }

            public float? Sent => Override ? Value : (float?)null;
        }

        /// <summary>Overrides for <c>group_conversation.spatial</c>; each starts at the contract default (§8).</summary>
        [Serializable]
        internal sealed class SpatialOverrides
        {
            [Tooltip("Meters. Within this distance of the player, the conversation runs. Default 10.")]
            public FloatOverride HearingRangeM = new(DefaultHearingRangeM);

            [Tooltip("Meters beyond the hearing range the player must go before the conversation goes idle. Default 2.")]
            public FloatOverride PauseHysteresisM = new(2f);

            [Tooltip("Meters. The characters within this distance of the player count as \"everyone\". Default 5.")]
            public FloatOverride AddressRadiusM = new(5f);

            [Tooltip("Meters. A character within this distance of the anchor is part of the group. Default 4.")]
            public FloatOverride GroupRadiusM = new(DefaultGroupRadiusM);

            [Tooltip("The share of a push-to-talk press spent looking at a character that addresses them. Default 0.6.")]
            public FloatOverride GazeDwellThreshold = new(0.6f);

            internal GroupConversationSpatialOverrides ToRequest() =>
                HearingRangeM.Override || PauseHysteresisM.Override || AddressRadiusM.Override ||
                GroupRadiusM.Override || GazeDwellThreshold.Override
                    ? new GroupConversationSpatialOverrides
                    {
                        HearingRangeM = HearingRangeM.Sent,
                        PauseHysteresisM = PauseHysteresisM.Sent,
                        AddressRadiusM = AddressRadiusM.Sent,
                        GroupRadiusM = GroupRadiusM.Sent,
                        GazeDwellThreshold = GazeDwellThreshold.Sent
                    }
                    : null;
        }

        /// <summary>Overrides for <c>group_conversation.timing</c>; each starts at the contract default (§8).</summary>
        [Serializable]
        internal sealed class TimingOverrides
        {
            [Tooltip("Seconds of quiet before the next topic. Default 30.")]
            public FloatOverride LullSeconds = new(30f);

            [Tooltip("Seconds the floor is held for the player after a character asks them something. Default 8.")]
            public FloatOverride PlayerReplyWaitSeconds = new(8f);

            [Tooltip("Seconds after a character asks the player something during which the player's next words " +
                     "answer that character. Default 8.")]
            public FloatOverride ReplyToQuestionWindowSeconds = new(8f);

            [Tooltip("Seconds to wait for a transcript after a release. The SDK uses 4 to allow microphone drain; turn off Override for the service default.")]
            public FloatOverride EmptyTranscriptTimeoutSeconds = new(4f) { Override = true };

            [Tooltip("Seconds the player must be away before the characters may greet them again. Default 60.")]
            public FloatOverride GreetingReentrySeconds = new(60f);

            [Tooltip("Seconds the service waits for a line's first audio before skipping it. Once the audio plays, the " +
                     "line runs while it keeps playing, up to 60 seconds. Default 20.")]
            public FloatOverride LineTimeoutSeconds = new(20f);

            internal GroupConversationTimingOverrides ToRequest() =>
                LullSeconds.Override || PlayerReplyWaitSeconds.Override || ReplyToQuestionWindowSeconds.Override ||
                EmptyTranscriptTimeoutSeconds.Override || GreetingReentrySeconds.Override || LineTimeoutSeconds.Override
                    ? new GroupConversationTimingOverrides
                    {
                        LullSeconds = LullSeconds.Sent,
                        PlayerReplyWaitSeconds = PlayerReplyWaitSeconds.Sent,
                        ReplyToQuestionWindowSeconds = ReplyToQuestionWindowSeconds.Sent,
                        EmptyTranscriptTimeoutSeconds = EmptyTranscriptTimeoutSeconds.Sent,
                        GreetingReentrySeconds = GreetingReentrySeconds.Sent,
                        LineTimeoutSeconds = LineTimeoutSeconds.Sent
                    }
                    : null;
        }
    }

    /// <summary>One authored topic, sent with the connect.</summary>
    [Serializable]
    public sealed class GroupConversationTopicSettings
    {
        [Tooltip("Unique, at most 64 characters. Leave empty to use t1, t2, ... by position.")]
        public string Id;

        [Tooltip("What the characters discuss, at most 500 characters.")]
        public string Text;

        [Tooltip("The character who opens this topic. Leave empty to let the server choose.")]
        public ConvaiCharacter Starter;
    }

}
