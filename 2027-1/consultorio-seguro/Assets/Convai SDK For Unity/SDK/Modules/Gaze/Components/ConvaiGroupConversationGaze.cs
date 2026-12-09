using System;
using System.Collections.Generic;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Modules.Gaze.Core.Conversation;
using Convai.Modules.Gaze.Providers;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Embodiment;
using Convai.Runtime.Facades;
using Convai.Runtime.GroupConversation;
using UnityEngine;
using UnityEngine.Scripting;

namespace Convai.Modules.Gaze.Components
{
    /// <summary>
    ///     Lets a group conversation drive its members' conversation gaze from what the player actually hears: who
    ///     is audibly speaking, which line that is, and who the line is addressed to. Every member's ordinary
    ///     conversation director then decides where it looks, in a room of the group's own.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Added at runtime to every <see cref="ConvaiGroupConversation" /> with Drive Gaze on. Runtime cannot
    ///         reference this module, so the module installs the hook at load.
    ///     </para>
    ///     <para>
    ///         <b>Heard, not announced.</b> A member is speaking while its <see cref="CharacterSpeechReporter" />
    ///         hears it, never from <c>conversation-line-started</c> or the floor in a state update: those describe
    ///         what the server is sending, which runs seconds ahead of the voice, and an invitation the member
    ///         declines never makes a sound. A member the conversation has muted for a press, or whose line was cut
    ///         off, is not speaking even while its audio fades. A member whose voice is already playing when gaze
    ///         is turned on is heard from its playback state then, not from the next start.
    ///     </para>
    ///     <para>
    ///         <b>The line supplies the addressee, nothing else.</b> The line a member is heard saying is its own
    ///         newest one that can have audio (not declined, failed or cut off), since another member's line can
    ///         start while this one is still playing. Its addressee (a member, the player, or everyone) tells the
    ///         speaker where to look and tells the room who is expected to answer; until the addressee arrives
    ///         the line's own words stand in for it when they call somebody by name (<see cref="SpokenAddressParser" />:
    ///         "Ryan, what do you think?"), and otherwise the line it replies to does. The service usually names
    ///         the addressee only when the line ends, if at all, so while a member speaks its words are most
    ///         often what says who it is talking to. When one member's lines follow each other without a
    ///         playback stop, the next line takes over once the server has ended the previous one, which can be
    ///         a little before its last words are heard.
    ///     </para>
    ///     <para>
    ///         <b>Turns end where lines end.</b> A member whose line is over and whose voice has stopped gives the
    ///         floor up at once, so whoever answers takes an empty floor rather than talking over a held one. A
    ///         stop in the middle of a line keeps the floor for the profile's hold, as a pause should.
    ///     </para>
    ///     <para>
    ///         A group holds at most <see cref="GroupConversationLimits.MaxCharacters" /> characters, so its room
    ///         (characters plus the player) stays inside the eight people a conversation director tracks.
    ///     </para>
    /// </remarks>
    [DisallowMultipleComponent]
    [AddComponentMenu("")]
    [DefaultExecutionOrder(EmbodimentExecutionOrders.GroupGaze)]
    internal sealed class ConvaiGroupConversationGaze : MonoBehaviour, IInjectable<IConvaiSceneServices>
    {
        /// <summary>How many lines' named addressees are kept; a group speaks a handful of lines at a time.</summary>
        private const int MaxSpokenAddresses = 64;

        /// <summary>How often a member that has no gaze controller or audio output looks for one again.</summary>
        private const float ResolveRetrySeconds = 1f;

        private readonly List<Member> _members = new(GroupConversationLimits.MaxCharacters);
        private ConvaiGroupConversation _group;
        private ConvaiManager _manager;
        private IEventHub _hub;
        private ConvaiManager _hubManager;
        private ConvaiTranscripts _transcripts;
        private IDisposable _transcriptSubscription;
        private readonly SpokenAddressParser _addressParser = new();
        private readonly Dictionary<string, SpokenAddress> _spokenAddresses = new(StringComparer.Ordinal);
        private int _preparedFrame = -1;
        private bool _suspended;
        private int _unlinedRuns;

        /// <summary>The group's own room: lines name their addressees, and the addressee is expected to answer.</summary>
        internal ConversationRoomModel Room { get; } = new() { ResponderFromAddressee = true };

        [Preserve]
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Install() => ConvaiGroupConversation.GazeDirectorInstaller = EnsureOn;

        internal static void EnsureOn(ConvaiGroupConversation group)
        {
            if (group == null) return;

            group.TryGetComponent(out ConvaiGroupConversationGaze director);
            if (!group.DriveGaze)
            {
                if (director != null) director.Bind(null);
                return;
            }

            if (director == null) director = group.gameObject.AddComponent<ConvaiGroupConversationGaze>();
            // A director outlives a group component that is destroyed and replaced, so it follows the new one.
            if (director.enabled && director._group != group) director.Bind(group);
        }

        private void OnEnable()
        {
            ConvaiSceneComponents.Register(this);
            Bind(GetComponent<ConvaiGroupConversation>());
        }

        private void OnDisable()
        {
            ConvaiSceneComponents.Unregister(this);
            Bind(null);
        }

        void IInjectable<IConvaiSceneServices>.InjectDependencies(IConvaiSceneServices services)
        {
            _manager = services.Manager;
            Subscribe();
        }

        private void Bind(ConvaiGroupConversation group)
        {
            if (_group != null)
            {
                _group.SessionChanged -= OnSessionChanged;
                _group.StateChanged -= OnStateChanged;
            }

            _group = group != null && group.DriveGaze ? group : null;
            if (_group != null)
            {
                _group.SessionChanged += OnSessionChanged;
                _group.StateChanged += OnStateChanged;
            }

            OnSessionChanged(_group != null ? _group.Session : null);
        }

        private void OnSessionChanged(GroupConversationSession session)
        {
            Unsubscribe();
            foreach (Member member in _members) member.Detach(this);
            _members.Clear();
            Room.Reset();
            _spokenAddresses.Clear();
            _addressParser.Clear();
            _preparedFrame = -1;
            _suspended = false;
            if (session == null) return;

            foreach (GroupMember member in session.Members)
                if (member.Character != null)
                {
                    _members.Add(new Member(member));
                    _addressParser.AddMember(member.MembershipId, member.Character.CharacterName,
                        _group.GetAliases(member.Character));
                }

            _addressParser.SetPlayer(_group.PlayerDisplayName);
            BindMembers(Time.time);
            Subscribe();
            OnStateChanged(_group.Status);
        }

        private void Subscribe()
        {
            ConvaiManager manager = _manager;
            if (_group == null || _group.Session == null) return;

            // By reference: Unity takes a destroyed manager for null, which would keep its hub and go on to ask a
            // manager that is not there for its transcripts.
            if (!ReferenceEquals(manager, _hubManager) || _hub == null)
            {
                Unsubscribe();
                if (manager == null || !manager.TryGetEventHub(out _hub)) return;

                _hubManager = manager;
                foreach (Member member in _members) member.Listen(_hub);
            }

            if (manager.TryGetTranscripts(out ConvaiTranscripts transcripts) && transcripts != _transcripts)
                BindTranscripts(transcripts);
        }

        private void Unsubscribe()
        {
            _hub = null;
            _hubManager = null;
            BindTranscripts(null);
        }

        /// <summary>
        ///     Reads each character reply's words for the addressee they name. The facade ties a reply to its group
        ///     line (<see cref="TranscriptCorrelation.ConversationLineId" />). A seam for EditMode tests.
        /// </summary>
        internal void BindTranscripts(ConvaiTranscripts transcripts)
        {
            _transcriptSubscription?.Dispose();
            _transcriptSubscription = null;
            _transcripts = transcripts;
            if (transcripts == null) return;

            // The replayed history covers a line already under way when gaze is turned on.
            _transcriptSubscription = transcripts.Subscribe(OnTranscripts,
                new TranscriptSubscriptionOptions { SpeakerType = TranscriptSpeakerType.Character });
        }

        private void OnTranscripts(TranscriptChangeBatch batch)
        {
            GroupConversationSession session = _group != null ? _group.Session : null;
            foreach (TranscriptChange change in batch.Changes)
            {
                if (change.Kind == TranscriptChangeKind.Reset)
                {
                    _spokenAddresses.Clear();
                    continue;
                }

                TranscriptEntry entry = change.Entry;
                string lineId = entry?.Correlation?.ConversationLineId;
                if (session == null || string.IsNullOrEmpty(lineId) || _spokenAddresses.ContainsKey(lineId) ||
                    !session.TryGetLine(lineId, out ConversationLine line)) continue;

                // The reply must be the line's own speaker's; the facade matches it by speaker and order.
                Member speaker = FindByMembershipId(line.SpeakerMembershipId);
                if (speaker == null || entry.Speaker?.Id != speaker.CharacterId) continue;

                // The first sentence that calls somebody decides the line, so a found address is kept.
                SpokenAddress address = _addressParser.Find(entry.Text, speaker.MembershipId, entry.IsFinal);
                if (address.Kind == SpokenAddressKind.None) continue;

                if (_spokenAddresses.Count >= MaxSpokenAddresses) _spokenAddresses.Clear();
                _spokenAddresses[lineId] = address;
            }
        }

        private void BindMembers(float now)
        {
            foreach (Member member in _members) member.Bind(this, now);
        }

        private void Update()
        {
            if (_group == null) return;
            if (!_group.DriveGaze || !_group.isActiveAndEnabled)
            {
                Bind(null);
                return;
            }

            PrepareFrame(Time.frameCount, Time.time);
        }

        private void OnStateChanged(GroupConversationStatus status)
        {
            bool suspended = status != null && status.State is GroupConversationState.Paused or GroupConversationState.Idle;
            if (suspended && !_suspended) ResetAttention();
            _suspended = suspended;
            // Running, Lull, PlayerTurn and WaitingForPlayer keep what was heard: the room decays it, and the
            // player's own voice reaches the room through each controller's microphone path, not a state name.
        }

        private void ResetAttention()
        {
            Room.Reset();
            foreach (Member member in _members)
            {
                member.ForgetSpeech();
                if (member.Gaze != null) member.Gaze.ResetGroupAttention();
            }

            _preparedFrame = -1;
        }

        /// <summary>Whether <paramref name="gaze" />'s character is in the group and may follow it.</summary>
        internal bool CanAttend(ConvaiGazeController gaze)
        {
            Member member = Find(gaze);
            return !_suspended && member != null && member.InGroup;
        }

        /// <summary>What the group knows about <paramref name="gaze" />'s character as a speaker this frame.</summary>
        internal ConversationGroupSpeech SpeechOf(ConvaiGazeController gaze)
        {
            Member member = Find(gaze);
            return member != null && member.Heard && member.Speech != null
                ? new ConversationGroupSpeech(member.LineId, member.AddresseeKey, member.AddressesEveryone,
                    member.Speech.VoiceTracked, member.Speech.Pausing)
                : default;
        }

        /// <summary>
        ///     Brings every member's account up to date and reports it to <see cref="Room" />. Once per frame.
        ///     This director's own <c>Update</c> is the only runtime caller; tests call it directly.
        /// </summary>
        internal void PrepareFrame(int frame, float now)
        {
            if (_preparedFrame == frame || _group == null || _group.Session == null) return;

            _preparedFrame = frame;
            GroupConversationSession session = _group.Session;
            BindMembers(now);

            foreach (Member member in _members)
            {
                bool inGroup = !_suspended && IsInGroup(member);
                if (!inGroup)
                {
                    // Out of the circle, disabled or gone: out of the room.
                    if (member.InGroup)
                    {
                        member.ForgetSpeech();
                        Room.RemoveParticipant(member.Key);
                    }

                    member.InGroup = false;
                    continue;
                }

                member.InGroup = true;
                member.Speech?.Sample(frame, now);
                UpdateSpeech(member, session);
                if (!member.TryGetFacePoint(out Vector3 face)) face = member.Character.transform.position;
                Room.ReportParticipant(member.Key, face, member.Character.transform.forward,
                    member.Heard, member.Speech != null ? member.Speech.VoiceLevel : 0f, null, member.Character.transform,
                    member.AddresseeKey, yieldsFloor: !member.Heard && member.Line != null && member.Line.HasEnded);
            }

            Room.PlayerAddresseeOverride = PlayerResponderKey(session);
        }

        // Who answers the player's last press, by the server's queue rather than the input target; null while a
        // newer press has been opened (held, or released and not yet decided) or before any decision, which leaves
        // the input target standing in.
        private int? PlayerResponderKey(GroupConversationSession session)
        {
            GroupConversationPlayerUtterance utterance = _group.LastPlayerUtterance;
            if (_suspended || utterance == null || session.HasPressAfter(utterance.PressId)) return null;

            return utterance.Queue.Count > 0
                ? KeyOfMember(utterance.Queue[0], null)
                : ConversationRoomModel.NobodyKey;
        }

        // Whether the member is heard, which line that is, and who it is for.
        private void UpdateSpeech(Member member, GroupConversationSession session)
        {
            CharacterSpeechReporter speech = member.Speech;
            bool audible = speech != null && speech.Heard && !session.IsSuppressed(member.CharacterId);

            if (audible && !member.Heard)
            {
                // A voice that comes back inside the same line is a pause ending, not a new line. A new playback
                // turn is a new reply, though, never a pause: if its line has not started yet, the member's last
                // line is not it, and the run stays unlined until a newer line arrives. A run whose turn is not
                // known (its voice was already playing when gaze was turned on) is judged by its line alone.
                ConversationLine latest = LatestLineOf(member, session);
                string playbackTurn = speech.PlaybackTurn;
                bool newReply = !string.IsNullOrEmpty(playbackTurn) && !string.IsNullOrEmpty(member.HeardTurn) &&
                                playbackTurn != member.HeardTurn;
                if (newReply && latest != null && latest == member.Line)
                {
                    member.RefusedSeq = latest.Seq;
                    latest = null;
                }

                if (latest == null || latest != member.Line)
                {
                    member.Line = latest;
                    member.LineId = latest != null ? latest.LineId : "unlined-" + ++_unlinedRuns;
                    // An unlined run is for nobody yet; whoever the last line was for is not its addressee.
                    if (latest == null)
                    {
                        member.AddresseeKey = ConversationRoomModel.NobodyKey;
                        member.AddressesEveryone = false;
                    }
                }

                member.HeardTurn = speech.PlaybackTurn;
            }
            else if (member.Heard && (member.Line == null || member.Line.HasEnded))
            {
                // Lines that follow each other without a stop: the next one is heard once this one is over. A
                // voice heard before its line-started arrived takes that line when it comes.
                ConversationLine latest = LatestLineOf(member, session);
                if (latest != null && (member.Line == null || latest.Seq > member.Line.Seq))
                {
                    member.Line = latest;
                    member.LineId = latest.LineId;
                }
            }

            // A press mutes the member before the server hears of it, and a line cut off or left behind by a
            // newer generation is being silenced: neither is speech, however long the fade takes.
            ConversationLine line = member.Line;
            member.Heard = audible && (line == null || !line.IsCutOff && line.Generation >= session.Generation);
            // Kept after the voice stops: whoever the line was for is who the room expects to answer it.
            if (line != null) ResolveAddressee(member, session);
        }

        // The member's newest line that can have audio. A line a new reply refused is never taken back, nor is
        // any older one: only a newer line can be that reply's.
        private static ConversationLine LatestLineOf(Member member, GroupConversationSession session)
        {
            ConversationLine latest = session.LatestLineOf(member.MembershipId, voicedOnly: true);
            return latest != null && latest.Seq > member.RefusedSeq ? latest : null;
        }

        private void ResolveAddressee(Member member, GroupConversationSession session)
        {
            ConversationLine line = member.Line;
            member.AddressesEveryone = false;
            switch (line.AddresseeKind)
            {
                case ConversationAddresseeKind.Player:
                    member.AddresseeKey = ConversationRoomModel.PlayerKey;
                    return;
                case ConversationAddresseeKind.Everyone:
                    member.AddresseeKey = ConversationRoomModel.NobodyKey;
                    member.AddressesEveryone = true;
                    return;
                case ConversationAddresseeKind.Character:
                    member.AddresseeKey = KeyOfMember(line.AddresseeMembershipId, member);
                    return;
            }

            // Until the service names one, the line's own words can: "Ryan, what do you think?".
            if (_spokenAddresses.TryGetValue(line.LineId, out SpokenAddress spoken))
                switch (spoken.Kind)
                {
                    case SpokenAddressKind.Player:
                        member.AddresseeKey = ConversationRoomModel.PlayerKey;
                        return;
                    case SpokenAddressKind.Everyone:
                        member.AddresseeKey = ConversationRoomModel.NobodyKey;
                        member.AddressesEveryone = true;
                        return;
                    case SpokenAddressKind.Member:
                        // A named member who has left the group is nobody to look at; the reply context stands in.
                        int key = KeyOfMember(spoken.MembershipId, member);
                        if (key == ConversationRoomModel.NobodyKey) break;
                        member.AddresseeKey = key;
                        return;
                }

            // Until the addressee arrives, a reply is for whoever it replies to.
            if (line.InReplyToKind == ConversationReplyToKind.Player)
                member.AddresseeKey = ConversationRoomModel.PlayerKey;
            else if (line.InReplyToKind == ConversationReplyToKind.Line &&
                     session.TryGetLine(line.InReplyToLineId, out ConversationLine previous))
                member.AddresseeKey = KeyOfMember(previous.SpeakerMembershipId, member);
            else
                member.AddresseeKey = ConversationRoomModel.NobodyKey;
        }

        private int KeyOfMember(string membershipId, Member speaker)
        {
            // Asked afresh rather than read from InGroup, which a member later in the list has not had set yet
            // this frame: a stale answer on a session's first frame sent the speaker to somebody else for a frame.
            foreach (Member member in _members)
                if (member != speaker && member.MembershipId == membershipId)
                    return IsInGroup(member) ? member.Key : ConversationRoomModel.NobodyKey;
            return ConversationRoomModel.NobodyKey;
        }

        private bool IsInGroup(Member member)
        {
            if (member.Character == null || !member.Character.isActiveAndEnabled) return false;

            // A member missing from the snapshot, or with no snapshot yet, counts as in the group: not being
            // measured is no reason to look away.
            IReadOnlyList<SpatialCharacter> characters = _group.LastSnapshot?.Characters;
            if (characters == null) return true;

            for (int i = 0; i < characters.Count; i++)
                if (characters[i].MembershipId == member.MembershipId)
                    return characters[i].DistanceToGroupM <= _group.GroupRadius;
            return true;
        }

        private Member Find(ConvaiGazeController gaze)
        {
            if (gaze == null) return null;

            foreach (Member member in _members)
                if (member.Gaze == gaze)
                    return member;
            return null;
        }

        private Member FindByMembershipId(string membershipId)
        {
            foreach (Member member in _members)
                if (member.MembershipId == membershipId)
                    return member;
            return null;
        }

        private sealed class Member
        {
            internal readonly string MembershipId, CharacterId;
            internal readonly ConvaiCharacter Character;

            internal ConvaiGazeController Gaze;
            internal int Key;
            internal bool InGroup;

            // What the member's reporter hears, and the speech the room should take from it.
            internal CharacterSpeechReporter Speech;
            internal string HeardTurn;
            internal bool Heard;
            internal ConversationLine Line;
            internal long RefusedSeq = long.MinValue;
            internal string LineId;
            internal int AddresseeKey;
            internal bool AddressesEveryone;

            private float _resolveAt = float.NegativeInfinity;
            private CharacterGazePresence _entry;

            internal Member(GroupMember member)
            {
                MembershipId = member.MembershipId;
                CharacterId = member.CharacterId;
                Character = member.Character;
                // Stands in until the member's controller is found, whose key replaces it (Bind), so the room and
                // the controller agree on who the character is.
                Key = CharacterGazePresence.RoomKeyOf(Character.transform);
            }

            /// <summary>
            ///     Finds the member's gaze presence, speech reporter, gaze controller and audio output, when it has
            ///     none yet.
            /// </summary>
            internal void Bind(ConvaiGroupConversationGaze owner, float now)
            {
                if (Character == null) return;

                bool missing = _entry == null || Gaze == null || Speech == null || !Speech.HasOutput;
                if (!missing || now < _resolveAt) return;
                _resolveAt = now + ResolveRetrySeconds;

                Speech?.ResolveOutput();

                if (Gaze == null)
                {
                    // Usually on the character or below it; a rig root above the character component also works.
                    ConvaiGazeController gaze = Character.GetComponentInChildren<ConvaiGazeController>(true);
                    if (gaze == null) gaze = Character.GetComponentInParent<ConvaiGazeController>(true);
                    if (gaze != null)
                    {
                        Gaze = gaze;
                        int key = gaze.ConversationRoomKey;
                        if (key != Key)
                        {
                            owner.Room.RemoveParticipant(Key);
                            Key = key;
                        }

                        gaze.SetGroupGaze(owner);
                    }
                }

                // The presence its controller holds, so the room and the presence agree on who it is; the character's
                // own until a controller is found. A member can be looked at whether or not it has either, or a
                // Character Target.
                Component identity = Gaze != null ? (Component)Gaze : Character;
                if (EmbodimentContext.TryResolve(identity, out EmbodimentContext context) &&
                    (_entry == null || !ReferenceEquals(_entry.Context, context)))
                {
                    if (_entry != null) CharacterGazePresence.ReleaseFor(_entry.Context);
                    _entry = CharacterGazePresence.EnsureFor(context, Character);

                    // The reporter its controller shares. It starts again from the voice's playback state, since
                    // a voice already playing sent its start before this member listened, and what it heard for
                    // anyone before is not this member's.
                    ReleaseSpeech();
                    Speech = CharacterSpeechReporter.EnsureFor(context, Character);
                    if (Speech != null)
                    {
                        Speech.Restart();
                        Speech.PlaybackStopped += OnPlaybackStopped;
                        Speech.Listen(owner._hub);
                    }
                }

                // Without a controller the key is the entry's, whose root can sit above the character component, so a
                // look at this member finds its entry.
                if (Gaze == null && _entry != null && _entry.Key != Key)
                {
                    owner.Room.RemoveParticipant(Key);
                    Key = _entry.Key;
                }
            }

            /// <summary>
            ///     Gives the member's controller back to the shared room and drops its gaze presence and reporter
            ///     references.
            /// </summary>
            internal void Detach(ConvaiGroupConversationGaze owner)
            {
                if (Gaze != null && Gaze.GroupGaze == owner) Gaze.SetGroupGaze(null);
                Gaze = null;
                if (_entry != null) CharacterGazePresence.ReleaseFor(_entry.Context);
                _entry = null;
                ReleaseSpeech();
            }

            internal void Listen(IEventHub hub) => Speech?.Listen(hub);

            private void ReleaseSpeech()
            {
                if (Speech == null) return;

                Speech.PlaybackStopped -= OnPlaybackStopped;
                Speech.Release();
                Speech = null;
            }

            // A stop names the reply playing at its end, which is a later one than its start named when that
            // reply's speech began while the voice played; that reply coming back after this is a pause ending,
            // not a new reply.
            private void OnPlaybackStopped(string turnId)
            {
                if (Heard && !string.IsNullOrEmpty(turnId)) HeardTurn = turnId;
            }

            /// <summary>The point between the member's eyes, from its gaze presence.</summary>
            internal bool TryGetFacePoint(out Vector3 point)
            {
                point = default;
                if (_entry == null) return false;

                // The first rig bind does not raise RigBindingChanged, so a fallback anchor is upgraded here.
                if (_entry.HeadIsFallback) _entry.RefreshHeadAnchor();
                return _entry.TryGetGazePoint(out point);
            }

            internal void ForgetSpeech()
            {
                Heard = false;
                HeardTurn = null;
                Line = null;
                RefusedSeq = long.MinValue;
                LineId = null;
                AddresseeKey = ConversationRoomModel.NobodyKey;
                AddressesEveryone = false;
                Speech?.Forget();
            }
        }
    }
}
