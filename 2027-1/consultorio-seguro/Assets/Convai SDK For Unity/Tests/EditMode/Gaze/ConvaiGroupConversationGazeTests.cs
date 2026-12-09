using System;
using System.Collections.Generic;
using System.Reflection;
using Convai.Domain.DomainEvents.GroupConversation;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Core.Conversation;
using Convai.Modules.Gaze.Core.Targeting;
using Convai.Modules.Gaze.Data;
using Convai.Modules.Gaze.Providers;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment;
using Convai.Runtime.Facades;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Protocol.Messages;
using Convai.Runtime.Transcripts;
using Convai.Shared.Compatibility;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Gaze
{
    /// <summary>
    ///     Where the members of a group conversation look, driven by what is heard: listeners react to audible
    ///     playback rather than to room events, a speaker holds its addressee or shares a line addressed to nobody
    ///     in particular, turns end where lines end, and every look is let go when the member, the session or
    ///     Drive Gaze goes. The cast stands in a circle facing its middle, the player outside it.
    /// </summary>
    public sealed class ConvaiGroupConversationGazeTests
    {
        private const string RoomId = "room-1";
        private const float Tick = 0.02f;

        private readonly List<GameObject> _spawned = new();
        private Cast _elena, _adrian, _ryan;
        private Transform _player;
        private ConvaiGroupConversation _group;
        private ConvaiGroupConversationGaze _director;
        private GroupConversationSession _session;
        private ConvaiGazeProfile _profile;
        private readonly List<Cast> _cast = new();
        private float _now;
        private int _frame;
        private long _seq;
        private EventHub _hub;
        private RoomTranscriptEngine _engine;
        private ConvaiTranscripts _transcripts;

        [SetUp]
        public void SetUp()
        {
            _now = 0f;
            _frame = 0;
            _seq = 0;
            _cast.Clear();
            _profile = ScriptableObject.CreateInstance<ConvaiGazeProfile>();
            ConvaiGroupConversation.ResetStatics();
            EmbodimentCharacterRegistry.Clear();
            _player = Spawn("Player").transform;
            _player.position = new Vector3(0f, 1.7f, 6.2f);
            _elena = NewCast("Elena", 0, 3);
            _adrian = NewCast("Adrian", 1, 3);
            _ryan = NewCast("Ryan", 2, 3);

            _group = Spawn("Group").AddComponent<ConvaiGroupConversation>();
            ConvaiGroupConversationGaze.EnsureOn(_group);
            _director = _group.GetComponent<ConvaiGroupConversationGaze>();
            // Edit Mode runs no lifecycle callbacks.
            Invoke(_director, "OnEnable");
            // The real transcript engine, fed the session's line events, ties each reply to its group line.
            _hub = new EventHub(new ImmediateUnityScheduler());
            _engine = new RoomTranscriptEngine(_hub, null, membershipId =>
                _session != null && _session.TryGetMember(membershipId, out GroupMember member)
                    ? (member.CharacterId, "agent-" + member.MembershipId)
                    : default);
            _transcripts = new ConvaiTranscripts(_engine);
            Attach(NewSession(_elena, _adrian, _ryan));
        }

        [TearDown]
        public void TearDown()
        {
            CharacterSpeechReporter.SetBrowserPlaybackForTests(false);
            CharacterSpeechReporter.VoiceLevelReader = null;
            CharacterSpeechReporter.PlaybackReader = null;
            Invoke(_director, "OnDisable");
            _transcripts.Dispose();
            _engine.Dispose();
            foreach (GameObject go in _spawned)
                if (go != null)
                    Object.DestroyImmediate(go);

            Object.DestroyImmediate(_profile);
            _spawned.Clear();
            EmbodimentCharacterRegistry.Clear();
        }

        // ── Heard, not announced ─────────────────────────────────────────────

        [Test]
        public void LineAndFloorWithoutLocalPlayback_DoNotTurnListeners()
        {
            LineStarted("line-1", "m-elena");
            RunningState("line-1", "m-elena");
            Advance(3f);
            AssertNobodyLooks("a server invitation is not audible speech");
        }

        [Test]
        public void AudibleOnset_UsesDifferentListenerReactions_AndRetainsPriorityAndFaceLife()
        {
            LineStarted("line-1", "m-elena");
            Advance(.1f);
            Playback("elena");
            float adrianAt = -1, ryanAt = -1;
            for (int i = 0; i < 150; i++)
            {
                Advance(Tick);
                if (adrianAt < 0 && ActiveLook(_adrian) != null) adrianAt = _now;
                if (ryanAt < 0 && ActiveLook(_ryan) != null) ryanAt = _now;
            }

            Assert.That(adrianAt, Is.GreaterThan(.1f));
            Assert.That(ryanAt, Is.GreaterThan(.1f));
            Assert.That(Mathf.Abs(adrianAt - ryanAt), Is.GreaterThanOrEqualTo(.1f), "listeners never turn as one");
            AssertLooksAt(_adrian, _elena.Head, "heard voice");
            AssertLooksAt(_ryan, _elena.Head, "heard voice");
            Assert.That(ActiveLook(_adrian).Priority, Is.EqualTo(CharacterGazeTuning.Default.SpeakingPriority),
                "the attended speaker is offered at the speaking tier");
            Assert.That(ActiveLook(_adrian).HasFace, Is.True, "face scanning remains available");
            Assert.That(ActiveLook(_adrian).AllowBodyTurn, Is.False, "the profile's listener body turn is off");
        }

        [Test]
        public void AudioOfAnEarlierSpeaker_AfterTheNextLineStarted_StillTurnsListenersAndKeepsItsAddressee()
        {
            // The server is ahead of the voice: Ryan's line has started before Elena's audio is heard.
            LineStarted("line-1", "m-elena");
            Addressee("line-1", "character", "m-ryan");
            LineStarted("line-2", "m-ryan", inReplyToLineId: "line-1");
            Playback("elena");
            Advance(1.5f);

            AssertLooksAt(_adrian, _elena.Head, "Elena is the one heard, whatever line the server is on");
            AssertLooksAt(_elena, _ryan.Head, "her own line names Ryan");
            ConversationGroupSpeech speech = _director.SpeechOf(_elena.Gaze);
            Assert.That(speech.LineId, Is.EqualTo("line-1"), "the line heard is Elena's own newest");
            Assert.That(speech.AddresseeKey, Is.EqualTo(_ryan.Gaze.ConversationRoomKey));
        }

        [Test]
        public void AudioHeardBeforeItsLineStarted_TakesTheLineAndItsAddresseeWhenTheyArrive()
        {
            Playback("elena");
            Advance(Tick);
            Assert.That(_director.SpeechOf(_elena.Gaze).LineId, Does.StartWith("unlined-"), "no line has started yet");

            LineStarted("line-1", "m-elena");
            Addressee("line-1", "character", "m-adrian");
            Advance(Tick);
            ConversationGroupSpeech speech = _director.SpeechOf(_elena.Gaze);
            Assert.That(speech.LineId, Is.EqualTo("line-1"), "the voice already heard is this line");
            Assert.That(speech.AddresseeKey, Is.EqualTo(_adrian.Gaze.ConversationRoomKey));
        }

        [Test]
        public void NewPlaybackTurn_BeforeItsLine_IsNotThePreviousLine()
        {
            LineStarted("line-1", "m-elena");
            Addressee("line-1", "character", "m-adrian");
            Playback("elena", true, "turn-1");
            Advance(1f);
            Playback("elena", false, "turn-1");
            Advance(.2f);
            Playback("elena", true, "turn-1");
            Advance(Tick);
            Assert.That(_director.SpeechOf(_elena.Gaze).LineId, Is.EqualTo("line-1"), "the same turn back is a pause");

            Ended("line-1");
            Playback("elena", false, "turn-1");
            Advance(1f);
            // Her next reply is heard before the service has said which line it is.
            Playback("elena", true, "turn-2");
            Advance(.5f);
            ConversationGroupSpeech speech = _director.SpeechOf(_elena.Gaze);
            Assert.That(speech.LineId, Does.StartWith("unlined-"), "a new turn is a new reply, frame after frame");
            Assert.That(speech.AddresseeKey, Is.Not.EqualTo(_adrian.Gaze.ConversationRoomKey),
                "and does not inherit the finished line's addressee");

            // A pause inside the new reply does not take the finished line back either.
            Playback("elena", false, "turn-2");
            Advance(.2f);
            Playback("elena", true, "turn-2");
            Advance(.5f);
            speech = _director.SpeechOf(_elena.Gaze);
            Assert.That(speech.LineId, Does.StartWith("unlined-"), "the same new reply, back from a pause");
            Assert.That(speech.AddresseeKey, Is.Not.EqualTo(_adrian.Gaze.ConversationRoomKey));

            LineStarted("line-2", "m-elena");
            Addressee("line-2", "character", "m-ryan");
            Advance(Tick);
            speech = _director.SpeechOf(_elena.Gaze);
            Assert.That(speech.LineId, Is.EqualTo("line-2"));
            Assert.That(speech.AddresseeKey, Is.EqualTo(_ryan.Gaze.ConversationRoomKey));
        }

        [Test]
        public void VoiceAlreadyPlaying_WhenGazeIsTurnedOn_IsHeard()
        {
            // Turning Drive Gaze on mid-line binds the members after the playback started event went out.
            CharacterSpeechReporter.PlaybackReader = id => id == "char-elena";
            Attach(NewSession(_elena, _adrian, _ryan));
            LineStarted("line-1", "m-elena");
            Advance(1.5f);
            Assert.That(Participant(_elena).IsSpeaking, Is.True, "her voice was already playing");
            AssertLooksAt(_adrian, _elena.Head, "and is looked at");
            Assert.That(Participant(_ryan).IsSpeaking, Is.False, "a silent member is not");

            Playback("elena", false);
            Advance(1f);
            Assert.That(Participant(_elena).IsSpeaking, Is.False, "the next stop is the event's own");
        }

        [TestCase("turn-1")]
        [TestCase("")]
        public void VoiceAlreadyPlaying_WhenGazeIsTurnedOn_KeepsItsLineThroughAPause(string stopTurn)
        {
            // Its start went out before gaze listened, so the run has no turn of its own; the same reply coming
            // back after a pause is still the line, whether or not the stop named it.
            CharacterSpeechReporter.PlaybackReader = id => id == "char-elena";
            Attach(NewSession(_elena, _adrian, _ryan));
            LineStarted("line-1", "m-elena");
            Addressee("line-1", "character", "m-adrian");
            Advance(1f);
            Assert.That(_director.SpeechOf(_elena.Gaze).LineId, Is.EqualTo("line-1"));

            Playback("elena", false, stopTurn);
            Advance(.2f);
            Playback("elena", true, "turn-1");
            Advance(.5f);
            ConversationGroupSpeech speech = _director.SpeechOf(_elena.Gaze);
            Assert.That(speech.LineId, Is.EqualTo("line-1"), "a pause, not a new reply");
            Assert.That(speech.AddresseeKey, Is.EqualTo(_adrian.Gaze.ConversationRoomKey), "and it keeps its addressee");
        }

        [Test]
        public void LineEndAndLull_HoldLastAudibleSpeaker_WithoutDefaultPlayerReturn()
        {
            // Idle social glances are on by default; this test is about the hold decaying, not about glances.
            foreach (Cast cast in _cast)
            {
                CharacterGazeTargetProvider target = cast.Character.gameObject.AddComponent<CharacterGazeTargetProvider>();
                SetField(target, "enableIdleGlances", false);
                cast.Gaze.RefreshProviders();
            }

            LineStarted("line-1", "m-elena");
            Playback("elena");
            Advance(2f);
            Ended("line-1");
            State("lull");
            Playback("elena", false);
            Advance(1f);

            AssertLooksAt(_adrian, _elena.Head, "a short gap keeps the look");
            AssertNotAttendingPlayer(_adrian, "a line addressed to nobody is not a question to the player");
            Advance(25f);
            AssertNobodyLooks("quiet decays to rest without cycling through people");
            AssertNotAttendingPlayer(_adrian, "and rest is not the player");
        }

        [Test]
        public void NextInvitation_KeepsPreviousSpeakerUntilNewAudio()
        {
            LineStarted("line-1", "m-elena");
            Playback("elena");
            Advance(2f);
            Ended("line-1");
            Playback("elena", false);
            LineStarted("line-2", "m-ryan");
            RunningState("line-2", "m-ryan");
            Advance(.6f);
            AssertLooksAt(_adrian, _elena.Head, "the next speaker is still silent");

            Playback("ryan", true, "turn-2");
            Advance(2f);
            AssertLooksAt(_adrian, _ryan.Head, "new audio earns the turn");
        }

        [TestCase("declined")]
        [TestCase("failed")]
        public void DeclinedOrFailedInvitation_TurnsNobody_AndLendsNoAddresseeToLaterAudio(string status)
        {
            LineStarted("line-1", "m-elena");
            Addressee("line-1", "character", "m-adrian");
            Ingest("conversation-line-ended", new ConversationLineEndedPayload { LineId = "line-1", Status = status });
            Advance(3f);
            AssertNobodyLooks("a line that never had audio cannot earn a look");

            Playback("elena");
            Advance(1f);
            Assert.That(_director.SpeechOf(_elena.Gaze).AddresseeKey, Is.EqualTo(ConversationRoomModel.NobodyKey),
                "audio is not the declined line's");
        }

        [Test]
        public void CompletedLineWithBufferedAudio_CanFinishLocally()
        {
            LineStarted("line-1", "m-elena");
            Ended("line-1");
            Playback("elena");
            Advance(2f);
            AssertLooksAt(_adrian, _elena.Head, "server completion is not playback completion");
        }

        [Test]
        public void PlaybackStoppedBeforeReaction_DoesNotCompletePendingTurn()
        {
            LineStarted("line-1", "m-elena");
            Advance(.1f);
            Playback("elena");
            Advance(Tick);
            Playback("elena", false);
            Advance(2f);
            AssertLooksAtNothing(_adrian, "a reaction that had not landed is not paid later");
            AssertLooksAtNothing(_ryan, "a reaction that had not landed is not paid later");
        }

        [Test]
        public void PlaybackStop_NamingALaterReplyThanItsStart_EndsThePlayback()
        {
            // The native stream names a start by the reply being sent then and its stop by the reply playing at
            // the end: her next reply's speech began while her voice played, so it joined that playback.
            var turns = new Convai.Runtime.Networking.Media.CharacterPlaybackTurnTracker();
            LineStarted("line-1", "m-elena");
            turns.ObserveSpeech("char-elena", "turn-1", true);
            Playback("elena", true, turns.PlaybackStarted("char-elena"));
            Advance(1f);
            Ended("line-1");
            LineStarted("line-2", "m-elena");
            turns.ObserveSpeech("char-elena", "turn-2", true);
            Advance(1f);
            Assert.That(_director.SpeechOf(_elena.Gaze).LineId, Is.EqualTo("line-2"), "her lines follow without a stop");

            Ended("line-2");
            turns.PlaybackStopped("char-elena", out string stopped);
            Assert.That(stopped, Is.EqualTo("turn-2"), "the stop names the later reply");
            Playback("elena", false, stopped);
            Advance(Tick * 2);
            Assert.That(Participant(_elena).IsSpeaking, Is.False, "her voice has stopped");
            Assert.That(_director.Room.Current.FloorKey, Is.EqualTo(ConversationRoomModel.NobodyKey),
                "and her turn is over, so she does not hold the floor");
        }

        [Test]
        public void BrowserPlayback_FollowsTheVoiceLevel_NotTheStreamStart()
        {
            CharacterSpeechReporter.SetBrowserPlaybackForTests(true);
            LineStarted("line-1", "m-elena");
            Playback("elena");
            Advance(2f);
            AssertNobodyLooks("in a browser the stream starts once for the connection");
        }

        [Test]
        public void BrowserPlayback_HearsAMemberWhileItsVoiceLevelIsAboveSilence()
        {
            CharacterSpeechReporter.SetBrowserPlaybackForTests(true);
            float elena = 0f;
            CharacterSpeechReporter.VoiceLevelReader = id => id == "char-elena" ? elena : 0f;
            LineStarted("line-1", "m-elena");
            Advance(.5f);
            Assert.That(Participant(_elena).IsSpeaking, Is.False, "silence is not speech");

            elena = 0.2f;
            Advance(1.5f);
            Assert.That(Participant(_elena).IsSpeaking, Is.True, "a measured voice is heard");
            AssertLooksAt(_adrian, _elena.Head, "and looked at");

            elena = 0f;
            Advance(.3f);
            Assert.That(Participant(_elena).IsSpeaking, Is.True, "a breath is not the end of the voice");
            Advance(.4f);
            Assert.That(Participant(_elena).IsSpeaking, Is.False, "half a second of silence is");
        }

        [Test]
        public void BrowserPlayback_OnAMutedOutput_HearsAMemberWhileItIsSpeaking()
        {
            // The browser measures the voice as played: muted, it reads 0 while Elena talks.
            ConvaiAudioOutput output = _elena.Character.gameObject.AddComponent<ConvaiAudioOutput>();
            output.IsMuted = true;
            Attach(NewSession(_elena, _adrian, _ryan));
            CharacterSpeechReporter.SetBrowserPlaybackForTests(true);
            CharacterSpeechReporter.VoiceLevelReader = _ => 0f;
            LineStarted("line-1", "m-elena");

            SetField(_elena.Character, "_isSpeaking", true);
            Advance(.5f);
            Assert.That(Participant(_elena).IsSpeaking, Is.True, "a muted voice is still a character talking");

            SetField(_elena.Character, "_isSpeaking", false);
            Advance(.3f);
            Assert.That(Participant(_elena).IsSpeaking, Is.False, "and stops with its speaking state");
        }

        [Test]
        public void BrowserPlayback_WithNoMeasurableLevel_HearsAMemberWhileItIsSpeaking()
        {
            // No Web Audio, or audio not unlocked by a gesture yet: the browser cannot measure the voice.
            CharacterSpeechReporter.SetBrowserPlaybackForTests(true);
            CharacterSpeechReporter.VoiceLevelReader = _ => -1f;
            LineStarted("line-1", "m-elena");

            SetField(_elena.Character, "_isSpeaking", true);
            Advance(.5f);
            Assert.That(Participant(_elena).IsSpeaking, Is.True, "an unmeasured voice is still a character talking");

            SetField(_elena.Character, "_isSpeaking", false);
            Advance(.3f);
            Assert.That(Participant(_elena).IsSpeaking, Is.False, "and stops with its speaking state");
        }

        [Test]
        public void BrowserPlayback_OnAQuietOutput_JudgesTheLevelAgainstItsVolume()
        {
            ConvaiAudioOutput output = _elena.Character.gameObject.AddComponent<ConvaiAudioOutput>();
            output.Volume = 0.5f;
            Attach(NewSession(_elena, _adrian, _ryan));
            CharacterSpeechReporter.SetBrowserPlaybackForTests(true);
            // Above silence at half volume (0.0001 x 0.5), below it at full volume.
            CharacterSpeechReporter.VoiceLevelReader = id => id == "char-elena" ? 0.00007f : 0f;
            LineStarted("line-1", "m-elena");
            Advance(.5f);
            Assert.That(Participant(_elena).IsSpeaking, Is.True, "a voice played at half volume reads half as loud");
        }

        [Test]
        public void ALevelThatNeverFallsSilent_IsNotUsedForPauses()
        {
            // A level read ahead of the filter that writes the voice is the stream's constant carrier: the same
            // level in speech and in silence.
            CharacterSpeechReporter.VoiceLevelReader = _ => 0.75f;
            LineStarted("line-1", "m-elena");
            Playback("elena");
            Advance(1f);
            Assert.That(_director.SpeechOf(_elena.Gaze).VoiceTracked, Is.False, "a level that never falls silent measures nothing");
        }

        [Test]
        public void ALevelThatFallsSilentBetweenLines_MarksThePausesInTheVoice()
        {
            float elena = 0f;
            CharacterSpeechReporter.VoiceLevelReader = id => id == "char-elena" ? elena : 0f;
            Advance(.2f);
            LineStarted("line-1", "m-elena");
            Playback("elena");
            elena = 0.3f;
            Advance(1f);
            ConversationGroupSpeech speech = _director.SpeechOf(_elena.Gaze);
            Assert.That(speech.VoiceTracked, Is.True, "the level was seen silent before the line");
            Assert.That(speech.Pausing, Is.False, "a voice at its own level is not pausing");

            elena = 0.03f;
            Advance(.1f);
            Assert.That(_director.SpeechOf(_elena.Gaze).Pausing, Is.False, "the gap between two words is not a pause");
            Advance(.1f);
            Assert.That(_director.SpeechOf(_elena.Gaze).Pausing, Is.True, "0.2 s well below the phrase's level is");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SilencedVoice_IsNotTakenForOneLongPause(bool silenceTheListener)
        {
            // The level is measured as the player hears it: a character mute or a silent listener reads 0 while
            // the voice plays on.
            ConvaiAudioOutput output = _elena.Character.gameObject.AddComponent<ConvaiAudioOutput>();
            Invoke(output, "Awake");
            Attach(NewSession(_elena, _adrian, _ryan));
            float elena = 0f;
            CharacterSpeechReporter.VoiceLevelReader = id => id == "char-elena" ? elena : 0f;
            Advance(.2f);
            LineStarted("line-1", "m-elena");
            Playback("elena");
            elena = 0.3f;
            Advance(1f);
            Assert.That(_director.SpeechOf(_elena.Gaze).VoiceTracked, Is.True, "a voice the player hears times her looks");

            float listenerVolume = AudioListener.volume;
            try
            {
                if (silenceTheListener) AudioListener.volume = 0f;
                else output.AudioSource.mute = true;
                elena = 0f;
                Advance(1f);
                ConversationGroupSpeech speech = _director.SpeechOf(_elena.Gaze);
                Assert.That(speech.VoiceTracked, Is.False, "a silenced voice has no pauses to time her looks by");
                Assert.That(speech.Pausing, Is.False, "and its silence is not a pause");
                Assert.That(Participant(_elena).IsSpeaking, Is.True, "she is still talking in the scene");
            }
            finally
            {
                AudioListener.volume = listenerVolume;
            }
        }

        // ── Turns and addressees ─────────────────────────────────────────────

        [Test]
        public void AnsweringSpeaker_TakesTheFloorAsANewTurn_NotAnInterruption()
        {
            LineStarted("line-1", "m-elena");
            Addressee("line-1", "character", "m-ryan");
            Playback("elena");
            Advance(3f);
            Ended("line-1");
            Playback("elena", false);
            Advance(.8f);

            LineStarted("line-2", "m-ryan", inReplyToLineId: "line-1");
            Playback("ryan", true, "turn-2");
            float onset = _now;
            float floorAt = -1f;
            GazeLookNature firstNature = default;
            bool turned = false;
            for (int i = 0; i < 150; i++)
            {
                Advance(Tick);
                if (floorAt < 0f && _director.Room.Current.FloorKey == _ryan.Gaze.ConversationRoomKey) floorAt = _now;
                Look look = ActiveLook(_adrian);
                if (turned || look == null || look.Target != _ryan.Head) continue;
                turned = true;
                firstNature = look.Nature;
            }

            Assert.That(floorAt, Is.GreaterThan(0f), "Ryan took the floor");
            Assert.That(floorAt - onset, Is.LessThan(0.3f), "an empty floor is claimed, not a held one taken");
            Assert.That(turned, Is.True, "Adrian turned to Ryan");
            Assert.That(firstNature, Is.EqualTo(GazeLookNature.Attention), "an answer, not an interruption reflex");
        }

        [Test]
        public void LineAddressedToThePlayer_TurnsTheSpeakerToThePlayer_AndListenersAfterIt()
        {
            LineStarted("line-1", "m-elena");
            Addressee("line-1", "player");
            Advance(1f);
            AssertNobodyLooks("address metadata is not a heard question");

            Playback("elena");
            Advance(2f);
            AssertAttendsPlayer(_elena, "the speaker addresses the player while heard");
            AssertLooksAt(_adrian, _elena.Head, "listeners attend the speaker while she talks");

            Ended("line-1");
            Playback("elena", false);
            Advance(2.5f);
            AssertAttendsPlayer(_adrian, "the player is who the room waits on now");
        }

        [Test]
        public void LateAddressee_TurnsTheSpeakerToThem_BeforeTheLineEnds()
        {
            LineStarted("line-1", "m-elena");
            Playback("elena");
            Advance(2f);
            Addressee("line-1", "character", "m-adrian");
            Ended("line-1");
            Advance(.4f);
            AssertLooksAt(_elena, _adrian.Head, "a speaker finishes on whoever the line was for");
        }

        [Test]
        public void ExplicitCharacterAddressee_IsNotMistakenForPlayer()
        {
            LineStarted("line-1", "m-elena");
            Addressee("line-1", "character", "m-ryan");
            Playback("elena");
            Advance(2f);
            AssertLooksAt(_elena, _ryan.Head, "actual addressee");
        }

        [Test]
        public void AddressedLine_IsHeldOnTheAddressee_WithEyeLedSideGlancesThatComeBack()
        {
            LineStarted("line-1", "m-elena");
            Addressee("line-1", "character", "m-adrian");
            Playback("elena");
            Advance(1f);

            int ticks = 0, onAdrian = 0, glances = 0;
            Transform previous = null;
            float glanceStart = 0f;
            for (int i = 0; i < 3000; i++)
            {
                Advance(Tick);
                Look look = ActiveLook(_elena);
                Assert.That(look, Is.Not.Null, "the speaker always has somebody to talk to");
                ticks++;
                if (look.Target == _adrian.Head) onAdrian++;
                else
                {
                    Assert.That(look.Target, Is.SameAs(_ryan.Head), "a side glance goes to the rest of the group");
                    Assert.That(look.Nature, Is.EqualTo(GazeLookNature.Glance));
                    Assert.That(look.HeadContribution, Is.LessThan(0.3f), "a glance is led by the eyes");
                }

                if (look.Target == previous) continue;
                if (look.Target == _ryan.Head)
                {
                    glances++;
                    glanceStart = _now;
                }
                else if (previous == _ryan.Head)
                {
                    Assert.That(_now - glanceStart, Is.LessThan(3.5f), "a side glance comes back");
                }

                previous = look.Target;
            }

            Assert.That(ticks, Is.EqualTo(3000));
            Assert.That(glances, Is.InRange(2, 15), "the rest of the group gets a look now and then");
            Assert.That(onAdrian / (float)ticks, Is.GreaterThan(0.7f), "the line is held on its addressee");
        }

        [Test]
        public void PauseDuringASideGlance_ResumesOnTheAddressee()
        {
            LineStarted("line-1", "m-elena");
            Addressee("line-1", "character", "m-adrian");
            Playback("elena");
            Advance(Tick);
            AssertLooksAt(_elena, _adrian.Head, "the line starts on its addressee, from its first frame");
            for (int i = 0; i < 3000 && ActiveLook(_elena)?.Target != _ryan.Head; i++) Advance(Tick);
            Assert.That(ActiveLook(_elena)?.Target, Is.SameAs(_ryan.Head), "a side glance happened");

            Playback("elena", false);
            Advance(.6f);
            AssertLooksAt(_elena, _adrian.Head, "the pause settles on the addressee");
            Playback("elena");
            Advance(.3f);
            AssertLooksAt(_elena, _adrian.Head, "and the voice that comes back stays there");
        }

        [Test]
        public void DisabledAudienceChecks_HoldTheAddressee()
        {
            object settings = typeof(ConvaiGazeProfile)
                .GetField("speakerAttention", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_profile);
            SetField(settings, "enableAudienceChecks", false);
            LineStarted("line-1", "m-elena");
            Addressee("line-1", "character", "m-adrian");
            Playback("elena");
            for (int i = 0; i < 750; i++)
            {
                Advance(Tick);
                if (_now > 1f) AssertLooksAt(_elena, _adrian.Head, "audience checks are off in the profile");
            }
        }

        [Test]
        public void UnaddressedLine_IsSharedWithVariedLooks_AndNeverGoesToThePlayer()
        {
            LineStarted("line-1", "m-elena");
            Playback("elena");
            var seen = new HashSet<Transform>();
            var dwells = new List<float>();
            Transform previous = null;
            float changedAt = 0f;
            for (int i = 0; i < 3000; i++)
            {
                Advance(Tick);
                Look look = ActiveLook(_elena);
                Assert.That(look, Is.Not.Null, "the audible speaker always has an audience");
                Assert.That(look.Target, Is.Not.SameAs(_elena.Head), "never herself");
                AssertNotAttendingPlayer(_elena, "a line for nobody in particular is not for the player");
                seen.Add(look.Target);
                if (look.Target == previous) continue;
                if (previous != null) dwells.Add(_now - changedAt);
                changedAt = _now;
                previous = look.Target;
            }

            Assert.That(seen, Is.EquivalentTo(new[] { _adrian.Head, _ryan.Head }));
            Assert.That(dwells.Count, Is.GreaterThanOrEqualTo(8), "the line is shared");
            float mean = 0f;
            foreach (float d in dwells) mean += d;
            mean /= dwells.Count;
            float variance = 0f;
            foreach (float d in dwells) variance += (d - mean) * (d - mean);
            float spread = Mathf.Sqrt(variance / dwells.Count) / mean;
            Assert.That(dwells, Has.All.GreaterThanOrEqualTo(0.75f), "looks long enough to be talking to somebody");
            Assert.That(spread, Is.GreaterThan(0.25f), "look lengths vary instead of keeping time");
        }

        [Test]
        public void LineAddressedToEveryone_IncludesThePlayer()
        {
            LineStarted("line-1", "m-elena");
            Addressee("line-1", "everyone");
            Playback("elena");
            bool player = false;
            for (int i = 0; i < 3000 && !player; i++)
            {
                Advance(Tick);
                player = AttendsPlayer(_elena);
            }

            Assert.That(player, Is.True, "everyone includes the player");
        }

        [Test]
        public void ShortAudioGaps_DoNotRestartTheLineOrSnapToAnotherListener()
        {
            LineStarted("line-1", "m-elena");
            var seen = new HashSet<Transform>();
            for (int phrase = 0; phrase < 12; phrase++)
            {
                Playback("elena");
                for (int tick = 0; tick < 60; tick++)
                {
                    Advance(Tick);
                    seen.Add(ActiveLook(_elena).Target);
                }

                Transform last = ActiveLook(_elena).Target;
                Playback("elena", false);
                Advance(.12f);
                Assert.That(ActiveLook(_elena).Target, Is.SameAs(last), "a breath keeps the current listener");
            }

            Assert.That(seen, Is.EquivalentTo(new[] { _adrian.Head, _ryan.Head }), "short phrases still share the line");
        }

        [Test]
        public void FourCharacterGroup_SharesTheLineWithoutASeatingOrderRound()
        {
            Cast extra = NewCast("Mira", 3, 4);
            foreach (Cast cast in new[] { _elena, _adrian, _ryan }) Place(cast, _cast.IndexOf(cast), 4);
            Attach(NewSession(_elena, _adrian, _ryan, extra));
            LineStarted("line-1", "m-elena");
            Playback("elena");
            var sequence = new List<Transform>();
            var seen = new HashSet<Transform>();
            for (int i = 0; i < 6000; i++)
            {
                Advance(Tick);
                Transform target = ActiveLook(_elena).Target;
                seen.Add(target);
                if (sequence.Count == 0 || sequence[sequence.Count - 1] != target) sequence.Add(target);
            }

            Assert.That(seen, Is.EquivalentTo(new[] { _adrian.Head, _ryan.Head, extra.Head }));
            bool revisitedEarly = false;
            for (int i = 0; i + 3 <= sequence.Count; i++)
                if (new HashSet<Transform>(sequence.GetRange(i, 3)).Count < 3) revisitedEarly = true;
            Assert.That(sequence.Count, Is.GreaterThan(10));
            Assert.That(revisitedEarly, Is.True, "somebody can be looked at again before everybody has been");
        }

        [Test]
        public void ControllerWithItsOwnCharacterRoot_IsStillOneParticipant()
        {
            Cast nested = NewCast("Nora", 0, 3, contextOnChild: true);
            Assert.That(nested.Gaze.ConversationRoomKey,
                Is.Not.EqualTo(ConvaiObjectId.Of(nested.Character.transform).GetHashCode()),
                "the setup gives the controller a character root other than the character component's");
            Place(_adrian, 1, 3);
            Place(_ryan, 2, 3);
            Attach(NewSession(nested, _adrian, _ryan));
            LineStarted("line-1", "m-nora");
            Playback("nora");
            for (int i = 0; i < 1500; i++)
            {
                Advance(Tick);
                Look look = ActiveLook(nested);
                if (_now < 0.5f) continue;
                Assert.That(look, Is.Not.Null, "a speaker never stands down for want of somebody to look at");
                Assert.That(look.Target, Is.Not.SameAs(nested.Head), "a speaker never looks at itself");
            }

            Assert.That(Participant(nested).IsSpeaking, Is.True, "it is in the room under its controller's own key");
            Assert.That(_director.Room.Current.ParticipantCount, Is.EqualTo(4), "three characters and the player");
            AssertLooksAt(_adrian, nested.Head, "and the others look at it");
        }

        [Test]
        public void LookAtOthersOff_KeepsAListenerOffOtherCharacters()
        {
            CharacterGazeTargetProvider target = _adrian.Character.gameObject.AddComponent<CharacterGazeTargetProvider>();
            SetField(target, "lookAtOthers", false);
            _adrian.Gaze.RefreshProviders();
            LineStarted("line-1", "m-elena");
            Playback("elena");
            Advance(3f);
            AssertLooksAtNothing(_adrian, "its Character Target says not to look at other characters");
            AssertLooksAt(_ryan, _elena.Head, "the others still do");
        }

        // ── Player ───────────────────────────────────────────────────────────

        [Test]
        public void WaitingForPlayer_AloneDoesNotTurnEveryoneToPlayer()
        {
            State("waiting_for_player");
            Advance(3f);
            AssertNobodyLooks("a state name is not player activity or an audible address");
            AssertNotAttendingPlayer(_adrian, "a state name is not player activity");
        }

        [Test]
        public void LocalPlayerActivity_EarnsPlayerAttention()
        {
            State("running");
            Advance(2f, playerSpeaking: true);
            AssertAttendsPlayer(_adrian, "local player speech");
            AssertAttendsPlayer(_elena, "local player speech");
            AssertAttendsPlayer(_ryan, "local player speech");
        }

        [Test]
        public void Press_SilencesTheSpeaker_AndItsOldAudioCannotComeBack()
        {
            LineStarted("line-1", "m-elena");
            Playback("elena");
            Advance(2f);
            _session.BeginPress("m-adrian");
            Advance(.1f);
            Assert.That(Participant(_elena).IsSpeaking, Is.False, "a pressed-over member is not heard");
            Playback("elena");
            Advance(.5f);
            Assert.That(Participant(_elena).IsSpeaking, Is.False, "its muted audio stays fenced");
            Assert.That(_director.Room.Current.ParticipantCount, Is.EqualTo(4), "everybody is still in the room");
        }

        [Test]
        public void Press_SilencesAudioThatNoLineAccountsFor()
        {
            Playback("elena");
            Advance(1f);
            Assert.That(Participant(_elena).IsSpeaking, Is.True, "audio is speech even before its line arrives");
            _session.BeginPress("m-adrian");
            Advance(.1f);
            Assert.That(Participant(_elena).IsSpeaking, Is.False, "a press mutes the member, line or no line");
        }

        [Test]
        public void PlayerCanEarnAttentionWhilePressSuppressesNpcs()
        {
            LineStarted("line-1", "m-elena");
            Playback("elena");
            Advance(2f);
            _session.BeginPress("m-adrian");
            Advance(2f, playerSpeaking: true);
            AssertAttendsPlayer(_adrian, "the interrupting player is heard");
            AssertAttendsPlayer(_ryan, "and by everybody");
        }

        [Test]
        public void InterruptedLine_FreesTheFloorWhenItsVoiceStops()
        {
            LineStarted("line-1", "m-elena");
            Playback("elena");
            Advance(2f);
            Ingest("conversation-line-ended", new ConversationLineEndedPayload { LineId = "line-1", Status = "interrupted" });
            Playback("elena", false);
            Advance(Tick * 2);
            Assert.That(_director.Room.Current.FloorKey, Is.EqualTo(ConversationRoomModel.NobodyKey),
                "the line is over, so its silence is not a pause");
        }

        // ── Lifecycle and ownership ──────────────────────────────────────────

        [Test]
        public void PauseResume_RequiresFreshLocalPlayback()
        {
            LineStarted("line-1", "m-elena");
            Playback("elena");
            Advance(2f);
            State("paused");
            AssertNobodyLooks("pause clears owned targets");
            State("running");
            Advance(2f);
            AssertNobodyLooks("resume cannot replay a stale audio edge");

            LineStarted("line-resumed", "m-elena");
            Playback("elena", true, "turn-resumed");
            Advance(2f);
            AssertLooksAt(_adrian, _elena.Head, "new playback after resume");
        }

        [Test]
        public void DriveGazeOff_ReleasesOnlyGroupOwnership()
        {
            Action<ConvaiGroupConversation> installer = ConvaiGroupConversation.GazeDirectorInstaller;
            ConvaiGroupConversation.GazeDirectorInstaller = ConvaiGroupConversationGaze.EnsureOn;
            try
            {
                // What a game's output reports: her voice plays until its stop.
                bool elenaPlaying = true;
                CharacterSpeechReporter.PlaybackReader = id => id == "char-elena" && elenaPlaying;
                LineStarted("line-1", "m-elena");
                Playback("elena");
                Advance(2f);
                GazeHandle action = _adrian.Gaze.GazeAt(_player, new GazeOptions { Priority = 10 });
                _group.DriveGaze = false;
                Assert.That(_adrian.Gaze.ScriptedStack.ResolveActive(Time.time)?.Target, Is.SameAs(_player),
                    "the action's own look stays");
                Assert.That(_adrian.Gaze.GroupGaze, Is.Null, "the controller is handed back to the shared room");
                action.Release();
                AssertNobodyLooks("only group requests were removed");
                _group.DriveGaze = true;
                Advance(1.5f);
                AssertLooksAt(_adrian, _elena.Head, "a member still speaking when gaze is turned on is followed at once");

                // Her voice stops while gaze is off; turning it on again replays nothing from before.
                _group.DriveGaze = false;
                elenaPlaying = false;
                _group.DriveGaze = true;
                Advance(1f);
                AssertNobodyLooks("no stale replay on re-enable");
            }
            finally
            {
                ConvaiGroupConversation.GazeDirectorInstaller = installer;
            }
        }

        [Test]
        public void SessionDetach_ReleasesTargetsAndPlaybackState()
        {
            LineStarted("line-1", "m-elena");
            Playback("elena");
            Advance(2f);
            _group.AttachSession(null);
            AssertNobodyLooks("disconnect");
            Attach(NewSession(_elena, _adrian, _ryan));
            Advance(2f);
            AssertNobodyLooks("a new session does not inherit speech");
        }

        [Test]
        public void DestroyedManager_LetsItsHubGo()
        {
            // A destroyed manager injects an empty bundle, and Unity takes the destroyed one for null.
            ConvaiManager manager = Spawn("Manager").AddComponent<ConvaiManager>();
            SetField(_director, "_hubManager", manager);
            SetField(_director, "_hub", _hub);
            Object.DestroyImmediate(manager);

            Assert.DoesNotThrow(() => Invoke(_director, "Subscribe"));
            Assert.That(typeof(ConvaiGroupConversationGaze)
                .GetField("_hub", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(_director), Is.Null, "the destroyed manager's hub is let go");
        }

        [Test]
        public void LeavingRange_ReleasesListenerAndSpeakerTargetsWithoutRoomEvent()
        {
            LineStarted("line-1", "m-elena");
            Playback("elena");
            Advance(2f);
            SetSnapshot(("m-elena", 1f), ("m-adrian", 6f), ("m-ryan", 1f));
            Advance(.1f);
            AssertLooksAtNothing(_adrian, "listener left range");
            SetSnapshot(("m-elena", 6f), ("m-adrian", 1f), ("m-ryan", 1f));
            Advance(.1f);
            AssertLooksAtNothing(_elena, "speaker left range");
            AssertLooksAtNothing(_ryan, "nobody looks at a speaker who left");
        }

        [TestCase(GazeSpeakerAttention.Player)]
        [TestCase(GazeSpeakerAttention.Off)]
        public void ListenerSetting_DoesNotKeepASpeakerFromTheMemberItsLineAddresses(GazeSpeakerAttention mode)
        {
            // Attend To Speaker applies while a character is not in its own turn.
            _elena.Gaze.AttendToSpeaker = mode;
            LineStarted("line-1", "m-elena");
            Addressee("line-1", "character", "m-adrian");
            Playback("elena");
            Advance(1.5f);
            AssertLooksAt(_elena, _adrian.Head, "her own line names Adrian");
        }

        [Test]
        public void ListenerSetting_DoesNotKeepASpeakerFromThePlayerItsLineAddresses()
        {
            _elena.Gaze.AttendToSpeaker = GazeSpeakerAttention.Characters;
            LineStarted("line-1", "m-elena");
            Addressee("line-1", "player");
            Playback("elena");
            Advance(1.5f);
            Assert.That(AttendsPlayer(_elena), Is.True, "her own line is for the player");
        }

        [Test]
        public void CharacterTargetThatLooksAtNobody_StillKeepsASpeakerFromOtherMembers()
        {
            // Look At Others off is the wiring saying no, not a listener's preference.
            var provider = _elena.Character.gameObject.AddComponent<CharacterGazeTargetProvider>();
            SetField(provider, "lookAtOthers", false);
            _elena.Gaze.RefreshProviders();
            LineStarted("line-1", "m-elena");
            Addressee("line-1", "character", "m-adrian");
            Playback("elena");
            Advance(1.5f);
            Assert.That(ActiveLook(_elena)?.Target, Is.Not.SameAs(_adrian.Head));
        }

        [Test]
        public void ScriptedLooksOfAnyPriority_OutrankGroupLooks()
        {
            LineStarted("line-1", "m-elena");
            Playback("elena");
            Advance(2f);
            var arbiter = new GazeTargetArbiter();
            Assert.That(Arbitrate(arbiter, _adrian).Target, Is.SameAs(_elena.Gaze.transform),
                "the group look is a character candidate the arbiter takes");

            GazeHandle glance = _adrian.Gaze.GlanceAt(_ryan.Head);
            GazeTargetDecision decision = Arbitrate(arbiter, _adrian);
            Assert.That(decision.IsScripted, Is.True, "a glance (priority -5) outranks the group look");
            Assert.That(decision.Target, Is.SameAs(_ryan.Head));

            glance.Release();
            Assert.That(Arbitrate(arbiter, _adrian).Target, Is.SameAs(_elena.Gaze.transform),
                "the group look comes back");
        }

        [Test]
        public void ServerResponderQueue_NotTheInputTarget_IsExpectedToAnswerThePlayer()
        {
            // The player talks to the input target, Elena; the server's decision arrives after the player stops.
            int elena = _elena.Gaze.ConversationRoomKey;
            Advance(1f, playerSpeaking: true, playerAddressee: elena);
            Advance(.6f, playerAddressee: elena);
            Ingest("player-utterance", new PlayerUtterancePayload
            {
                Generation = 1, PressId = "press-1", Queue = new List<string> { "m-ryan" }
            });
            Advance(.2f, playerAddressee: elena);
            Assert.That(_director.Room.Current.ExpectedResponderKey, Is.EqualTo(_ryan.Gaze.ConversationRoomKey),
                "the server picked Ryan, whoever the input target was");

            Playback("ryan", true, "turn-2");
            GazeLookNature? firstLook = null;
            for (int i = 0; i < Mathf.RoundToInt(.3f / Tick); i++)
            {
                Advance(Tick, playerAddressee: elena);
                if (firstLook == null && ActiveLook(_adrian)?.Target == _ryan.Head)
                    firstLook = ActiveLook(_adrian).Nature;
            }

            Assert.That(_director.Room.Current.FloorKey, Is.EqualTo(_ryan.Gaze.ConversationRoomKey));
            Assert.That(firstLook.HasValue, Is.True, "Adrian turns to the expected responder");
            Assert.That(firstLook.Value, Is.EqualTo(GazeLookNature.Attention), "an expected answer is followed, not glanced at");
        }

        [Test]
        public void ServerResponderQueue_IsForgottenOnceANewerPressOpens()
        {
            int elena = _elena.Gaze.ConversationRoomKey;
            Advance(1f, playerSpeaking: true, playerAddressee: elena);
            Advance(.6f, playerAddressee: elena);
            Ingest("player-utterance", new PlayerUtterancePayload
            {
                Generation = 1, PressId = "press-1", Queue = new List<string> { "m-ryan" }
            });
            Advance(Tick, playerAddressee: elena);
            Assert.That(PlayerAddressee(), Is.EqualTo(_ryan.Gaze.ConversationRoomKey), "the decision stands");

            _session.BeginPress("m-elena");
            Advance(Tick, playerAddressee: elena);
            Assert.That(PlayerAddressee(), Is.EqualTo(elena), "a held newer press falls back to the input target");

            _session.EndPress();
            Advance(Tick, playerAddressee: elena);
            Assert.That(PlayerAddressee(), Is.EqualTo(elena), "and so does a released one the server has not decided yet");
        }

        // ── Spoken address ───────────────────────────────────────────────────

        [Test]
        public void NameCalledInTheLine_IsHeldByTheSpeaker_AndExpectedToAnswer()
        {
            // The service names no addressee while Elena speaks; her words do.
            LineStarted("line-1", "m-elena");
            Reply("elena", "The report is ready. Ryan, what do you think?");
            Playback("elena");
            Advance(1.5f);
            Assert.That(_director.SpeechOf(_elena.Gaze).AddresseeKey, Is.EqualTo(_ryan.Gaze.ConversationRoomKey));
            AssertLooksAt(_elena, _ryan.Head, "she holds the member she asked");

            Ended("line-1");
            Playback("elena", false);
            Advance(.2f);
            Assert.That(_director.Room.Current.ExpectedResponderKey, Is.EqualTo(_ryan.Gaze.ConversationRoomKey),
                "the member she asked is expected to answer");

            LineStarted("line-2", "m-ryan", inReplyToLineId: "line-1");
            Playback("ryan", true, "turn-2");
            GazeLookNature? firstLook = null;
            for (int i = 0; i < Mathf.RoundToInt(.5f / Tick); i++)
            {
                Advance(Tick);
                if (firstLook == null && ActiveLook(_adrian)?.Target == _ryan.Head)
                    firstLook = ActiveLook(_adrian).Nature;
            }

            Assert.That(firstLook.HasValue, Is.True, "Adrian turns to the answer");
            Assert.That(firstLook.Value, Is.EqualTo(GazeLookNature.Attention), "an expected answer is followed");
        }

        [Test]
        public void ServerAddressee_OutranksTheSpokenOne_EvenAtTheLineEnd()
        {
            LineStarted("line-1", "m-elena");
            Reply("elena", "Ryan, what do you think?");
            Playback("elena");
            Advance(1f);
            Assert.That(_director.SpeechOf(_elena.Gaze).AddresseeKey, Is.EqualTo(_ryan.Gaze.ConversationRoomKey));

            Addressee("line-1", "character", "m-adrian");
            Ended("line-1");
            Advance(Tick);
            Assert.That(_director.SpeechOf(_elena.Gaze).AddresseeKey, Is.EqualTo(_adrian.Gaze.ConversationRoomKey),
                "the service's addressee wins whenever it comes");
        }

        [Test]
        public void StreamingText_IsReadOnlyOnceItsSentenceHasEnded()
        {
            LineStarted("line-1", "m-elena");
            Playback("elena");
            Reply("elena", "Thanks, Ryan");
            Advance(.5f);
            Assert.That(_director.SpeechOf(_elena.Gaze).AddresseeKey, Is.Not.EqualTo(_ryan.Gaze.ConversationRoomKey),
                "an unfinished sentence can still turn into a mention");

            Reply("elena", "'s idea was the right one.");
            Advance(Tick);
            Assert.That(_director.SpeechOf(_elena.Gaze).AddresseeKey, Is.Not.EqualTo(_ryan.Gaze.ConversationRoomKey),
                "and here it did");
        }

        [Test]
        public void NamedMemberOutsideTheGroup_LeavesTheReplyContextStanding()
        {
            LineStarted("line-1", "m-adrian");
            Ended("line-1");
            LineStarted("line-2", "m-elena", inReplyToLineId: "line-1");
            Reply("elena", "Ryan, what do you think?");
            SetSnapshot(("m-elena", 1f), ("m-adrian", 1f), ("m-ryan", 9f));
            Playback("elena");
            Advance(1f);
            Assert.That(_director.SpeechOf(_elena.Gaze).AddresseeKey, Is.EqualTo(_adrian.Gaze.ConversationRoomKey),
                "Ryan has walked away; Elena is still answering Adrian");
        }

        [Test]
        public void PlayerNamedInTheLine_IsTheAddressee_OnlyWhenTheGameNamedThePlayer()
        {
            _group.AttachSession(null);
            _group.PlayerDisplayName = "Kaan";
            Attach(NewSession(_elena, _adrian, _ryan));
            LineStarted("line-1", "m-elena");
            Reply("elena", "Kaan, what do you think?");
            Playback("elena");
            Advance(1f);
            Assert.That(_director.SpeechOf(_elena.Gaze).AddresseeKey, Is.EqualTo(ConversationRoomModel.PlayerKey));

            _group.AttachSession(null);
            _group.PlayerDisplayName = string.Empty;
            Attach(NewSession(_elena, _adrian, _ryan));
            LineStarted("line-2", "m-elena");
            Reply("elena", "You, what do you think?", "reply-2");
            Playback("elena", true, "turn-2");
            Advance(1f);
            Assert.That(_director.SpeechOf(_elena.Gaze).AddresseeKey, Is.Not.EqualTo(ConversationRoomModel.PlayerKey),
                "the \"You\" placeholder is nobody's name");
        }

        [Test]
        public void EveryoneCalledInTheLine_IsSharedWithTheWholeGroup()
        {
            LineStarted("line-1", "m-elena");
            Reply("elena", "Listen to this, everyone.");
            Playback("elena");
            Advance(.5f);
            Assert.That(_director.SpeechOf(_elena.Gaze).AddressesEveryone, Is.False,
                "a name closing an open reply may not be its last word yet");

            // The reply's text closes when it completes, and its last sentence is read then.
            _hub.Publish(CharacterTurnCompleted.Create("char-elena", "agent-m-elena", false, turnId: "reply-1"));
            Advance(Tick);
            Assert.That(_director.SpeechOf(_elena.Gaze).AddressesEveryone, Is.True);
        }

        [Test]
        public void SpokenAddress_IsForgottenWithTheTranscriptsAndAfterDisable()
        {
            LineStarted("line-1", "m-elena");
            Reply("elena", "Ryan, what do you think?");
            _transcripts.ClearHistory();
            Playback("elena");
            Advance(1f);
            Assert.That(_director.SpeechOf(_elena.Gaze).AddresseeKey, Is.Not.EqualTo(_ryan.Gaze.ConversationRoomKey),
                "a cleared history takes its addresses with it");

            // Disable lets the transcript subscription go with the session's, as it does the playback one.
            Invoke(_director, "OnDisable");
            Assert.That(typeof(ConvaiGroupConversationGaze)
                .GetField("_transcriptSubscription", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(_director), Is.Null, "disable unsubscribes from the transcripts");
            Invoke(_director, "OnEnable");
        }

        [Test]
        public void SocialIdleGlance_InAQuietGroup_RunsItsWholeDuration()
        {
            foreach (Cast cast in _cast)
            {
                cast.Character.gameObject.AddComponent<CharacterGazeTargetProvider>();
                cast.Gaze.RefreshProviders();
            }

            LineStarted("line-1", "m-elena");
            Playback("elena");
            Advance(2f);
            Ended("line-1");
            Playback("elena", false);

            int glances = 0;
            float spanStart = -1f, shortest = float.MaxValue, longest = 0f;
            for (int i = 0; i < Mathf.RoundToInt(40f / Tick); i++)
            {
                Advance(Tick);
                bool social = Decision(_adrian).Look == ConversationGazeLook.SocialIdle;
                if (social && spanStart < 0f) spanStart = _now;
                if (!social && spanStart >= 0f)
                {
                    float span = _now - spanStart;
                    glances++;
                    shortest = Mathf.Min(shortest, span);
                    longest = Mathf.Max(longest, span);
                    spanStart = -1f;
                }
            }

            Assert.That(glances, Is.GreaterThan(0), "a quiet group glances between its members");
            Assert.That(shortest, Is.GreaterThanOrEqualTo(1f), "a glance is not cancelled by the look that carries it");
            Assert.That(longest, Is.LessThanOrEqualTo(1.8f), "a glance ends near its 1.4 s duration");
        }

        [Test]
        public void SteadyFrames_OfTheGroupsOwnWork_AllocateNothing()
        {
            // The addressee comes from the line's words, so the measured frames read the spoken address too.
            LineStarted("line-1", "m-elena");
            Reply("elena", "Adrian, what do you think?");
            Playback("elena");
            Advance(2f);
            Assert.That(ActiveLook(_adrian), Is.Not.Null, "the measured frames carry live looks");
            Assert.That(_director.SpeechOf(_elena.Gaze).AddresseeKey, Is.EqualTo(_adrian.Gaze.ConversationRoomKey),
                "and a spoken address");

            long allocations = Convai.Tests.Fixtures.AllocationCounter.Measure(() =>
            {
                for (int frame = 0; frame < 300; frame++)
                {
                    _now += Tick;
                    _director.PrepareFrame(++_frame, _now);
                    _director.Room.ReportPlayer(_player.position, Vector3.back, false, false, 0f, 0, false);
                    _director.Room.Refresh(_now, _frame, ConversationRoomTuning.Default);
                    for (int i = 0; i < _cast.Count; i++) _director.SpeechOf(_cast[i].Gaze);
                }
            });

            Assert.That(allocations, Is.EqualTo(0L), "member bookkeeping and room reports per frame");
        }

        // ── Faces ────────────────────────────────────────────────────────────

        [Test]
        public void CharacterTargetGazePoint_IsBetweenTheEyes_WhenTheRigHasThem()
        {
            Transform root = Spawn("FaceRoot").transform;
            var head = new GameObject("Head").transform;
            head.SetParent(root, false);
            head.localPosition = new Vector3(0f, 1.6f, 0f);
            var left = new GameObject("LeftEye").transform;
            left.SetParent(head, false);
            left.localPosition = new Vector3(-0.03f, 0.09f, 0.08f);
            var right = new GameObject("RightEye").transform;
            right.SetParent(head, false);
            right.localPosition = new Vector3(0.03f, 0.09f, 0.08f);

            var entry = new CharacterGazePresence { Root = root };
            entry.RefreshHeadAnchor(new Rig(head, left, right));
            Assert.That(entry.TryGetGazePoint(out Vector3 point), Is.True);
            Assert.That(Vector3.Distance(point, new Vector3(0f, 1.69f, 0.08f)), Is.LessThan(1e-4f), "between the eyes");

            entry.RefreshHeadAnchor(new Rig(head, null, null));
            Assert.That(entry.TryGetGazePoint(out point), Is.True);
            Assert.That(Vector3.Distance(point, head.position), Is.LessThan(1e-4f), "the head bone without eyes");
        }

        [Test]
        public void MemberFace_FollowsARigRebind()
        {
            // The member's face is its gaze presence's, and the old head stays alive across the rebind.
            _elena.Head.position = new Vector3(5f, 1.7f, 0f);
            Advance(Tick);
            Assert.That(Vector3.Distance(Participant(_elena).HeadPoint, _elena.Head.position), Is.LessThan(1e-3f));

            // The rebound rig has no head bone, so the face drops to the eye line above the root.
            Assert.That(EmbodimentContext.TryResolve(_elena.Gaze, out EmbodimentContext context), Is.True);
            context.NotifyRigBindingChanged();
            Advance(Tick);
            Vector3 eyeLine = _elena.Gaze.transform.position +
                              Vector3.up * CharacterGazePresence.DefaultEyeLineOffset;
            Assert.That(Vector3.Distance(Participant(_elena).HeadPoint, eyeLine), Is.LessThan(1e-3f),
                "the rebind drops the stale head");
        }

        // ── Harness ──────────────────────────────────────────────────────────

        private void Advance(float seconds, bool playerSpeaking = false, int playerAddressee = 0)
        {
            int count = Mathf.Max(1, Mathf.RoundToInt(seconds / Tick));
            for (int i = 0; i < count; i++)
            {
                _now += Tick;
                _director.PrepareFrame(++_frame, _now);
                _director.Room.ReportPlayer(_player.position, Vector3.back, false, playerSpeaking, 0f,
                    playerAddressee, false);
                _director.Room.Refresh(_now, _frame, ConversationRoomTuning.Default);
                foreach (Cast cast in _cast)
                {
                    if (cast.Gaze.GroupGaze == null) continue;
                    GazeStatePolicy policy = default;
                    cast.Gaze.ApplySpeakerAttention(_profile, DialogueState.Speaking, false, ref policy, Tick);
                }
            }
        }

        // What the character's speech reporter hears from the event hub.
        private void Playback(string character, bool playing = true, string turn = "turn-1")
        {
            Cast cast = _cast.Find(c => c.Name.ToLowerInvariant() == character);
            Assert.That(EmbodimentContext.TryResolve(cast.Gaze, out EmbodimentContext context), Is.True);
            CharacterSpeechReporter reporter = context.GetService<CharacterSpeechReporter>();
            Assert.That(reporter, Is.Not.Null, $"{cast.Name} has no speech reporter: the member is not bound");
            reporter.OnPlayback(CharacterAudioPlaybackStateChanged.Create("char-" + character, playing, turn));
        }

        private ConversationParticipant Participant(Cast cast)
        {
            Assert.That(_director.Room.Current.TryGetParticipant(cast.Gaze.ConversationRoomKey,
                out ConversationParticipant participant), Is.True, $"{cast.Name} is in the room");
            return participant;
        }

        private int PlayerAddressee()
        {
            Assert.That(_director.Room.Current.TryGetParticipant(ConversationRoomModel.PlayerKey,
                out ConversationParticipant player), Is.True, "the player is in the room");
            return player.AddresseeKey;
        }

        private GroupConversationSession NewSession(params Cast[] members)
        {
            var list = new GroupMember[members.Length];
            for (int i = 0; i < members.Length; i++)
            {
                string id = members[i].Name.ToLowerInvariant();
                list[i] = new GroupMember("m-" + id, "char-" + id, members[i].Character);
            }

            return new GroupConversationSession(RoomId, list, new RecordingGroupSender(), new RecordingGroupAudio(), _hub);
        }

        private void Attach(GroupConversationSession session)
        {
            _session = session;
            _group.AttachSession(session);
            // A game's director finds the manager's facade itself; Edit Mode has no manager.
            _director.BindTranscripts(_transcripts);
        }

        private void State(string state, int generation = 1) =>
            Ingest("conversation-state",
                new ConversationStatePayload { Generation = generation, State = state, ContractVersion = "0.1" });

        private void RunningState(string lineId, string speaker, int generation = 1) =>
            Ingest("conversation-state", new ConversationStatePayload
            {
                Generation = generation, State = "running", ContractVersion = "0.1",
                Floor = new ConversationFloorPayload { LineId = lineId, MembershipId = speaker }
            });

        private void LineStarted(string lineId, string speaker, int generation = 1, string inReplyToLineId = null) =>
            Ingest("conversation-line-started", new ConversationLineStartedPayload
            {
                Generation = generation, LineId = lineId, MembershipId = speaker, Reason = "volunteered",
                InReplyTo = inReplyToLineId != null
                    ? new ConversationReplyRefPayload { Kind = "line", LineId = inReplyToLineId }
                    : null
            });

        private void Ended(string lineId) =>
            Ingest("conversation-line-ended",
                new ConversationLineEndedPayload { LineId = lineId, Status = "completed" });

        private void Addressee(string lineId, string kind, string membershipId = null) =>
            Ingest("conversation-line-addressee", new ConversationLineAddresseePayload
            {
                LineId = lineId,
                Addressee = new ConversationAddresseePayload { Kind = kind, MembershipId = membershipId }
            });

        private void Ingest(string type, GroupConversationEventPayload payload)
        {
            payload.RoomSessionId = RoomId;
            payload.Seq = ++_seq;
            var received = GroupConversationEventReceived.Create(type, payload.Seq, RoomId, "participant-a", payload);
            _session.Ingest(received);
        }

        // A piece of a character's reply text (bot-llm-text) as the transcript engine receives it, on the
        // member's own participant.
        private void Reply(string member, string text, string turn = "reply-1") =>
            _hub.Publish(new CharacterTranscriptReceived(
                "char-" + member,
                member,
                text,
                TranscriptLifecycle.Streaming,
                participantId: "agent-m-" + member,
                turnId: turn,
                sourceKind: TranscriptSegmentSourceKind.BotLlmPreview,
                isSpoken: false));

        private void SetSnapshot(params (string MembershipId, float DistanceToGroupM)[] members)
        {
            var characters = new SpatialCharacter[members.Length];
            for (int i = 0; i < members.Length; i++)
                characters[i] = new SpatialCharacter(members[i].MembershipId, 3f, members[i].DistanceToGroupM, true);

            typeof(ConvaiGroupConversation).GetProperty(nameof(ConvaiGroupConversation.LastSnapshot))
                .SetValue(_group, new SpatialSnapshot(null, characters));
        }

        // The other characters the member's controller offers its arbiter this tick. In a group only a conversation
        // decision puts somebody there, so this is where a group look lands.
        private List<GazeTargetCandidate> CharacterCandidates(Cast cast)
        {
            GatherCandidatesMethod.Invoke(cast.Gaze, new object[] { _profile, Tick });
            var offered = new List<GazeTargetCandidate>();
            foreach (GazeTargetCandidate candidate in (List<GazeTargetCandidate>)CandidatesField.GetValue(cast.Gaze))
                if (candidate.Kind == GazeTargetKind.Character)
                    offered.Add(candidate);
            return offered;
        }

        private GazeTargetDecision Arbitrate(GazeTargetArbiter arbiter, Cast cast) =>
            arbiter.Tick(CharacterCandidates(cast), cast.Gaze.ScriptedStack.ResolveActive(Time.time), false, _profile,
                Tick);

        // The member the arbiter is offered, by its head, with how the conversation decided to look at them.
        private Look ActiveLook(Cast cast)
        {
            List<GazeTargetCandidate> offered = CharacterCandidates(cast);
            if (offered.Count == 0) return null;

            GazeTargetCandidate candidate = offered[0];
            Transform head = candidate.Target;
            foreach (Cast other in _cast)
                if (other.Gaze.transform == candidate.Target)
                    head = other.Head;

            ConversationGazeState decision = Decision(cast);
            return new Look(head, candidate.Priority, candidate.HasFace, decision.Nature, decision.HeadContribution,
                decision.AllowBodyTurn);
        }

        private static ConversationGazeState Decision(Cast cast) =>
            ((ConversationGazeDirector)typeof(ConvaiGazeController)
                .GetField("_conversation", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(cast.Gaze)).Current;

        private static bool AttendsPlayer(Cast cast) =>
            Decision(cast).Active && Decision(cast).Focus == ConversationGazeFocus.Player;

        private void AssertAttendsPlayer(Cast cast, string because)
        {
            Assert.That(AttendsPlayer(cast), Is.True, $"{cast.Name} attends the player ({because})");
            AssertLooksAtNothing(cast, $"the player is the policy row's own anchor, not a member ({because})");
        }

        private static void AssertNotAttendingPlayer(Cast cast, string because) =>
            Assert.That(AttendsPlayer(cast), Is.False, $"{cast.Name} does not attend the player ({because})");

        private void AssertLooksAt(Cast cast, Transform target, string because)
        {
            Assert.AreEqual(1, CharacterCandidates(cast).Count, $"{cast.Name} is offered one member ({because})");
            Transform looked = ActiveLook(cast).Target;
            Assert.AreSame(target, looked, $"{cast.Name} looks at {looked.name}, expected {target.name} ({because})");
        }

        private void AssertLooksAtNothing(Cast cast, string because) =>
            Assert.AreEqual(0, CharacterCandidates(cast).Count, $"{cast.Name} is offered no member ({because})");

        private void AssertNobodyLooks(string because)
        {
            foreach (Cast cast in _cast)
                if (cast.Gaze.GroupGaze != null)
                    AssertLooksAtNothing(cast, because);
        }

        private Cast NewCast(string name, int seat, int seats, bool contextOnChild = false)
        {
            GameObject go = Spawn(name);
            var head = new GameObject(name + " Head").transform;
            head.SetParent(go.transform, false);
            head.localPosition = Vector3.up * 1.7f;

            GameObject controllerHost = go;
            if (contextOnChild)
            {
                // A rig sub-object with an embodiment context of its own: the controller's character root is
                // that object, not the one the character component is on.
                controllerHost = new GameObject(name + " Rig");
                controllerHost.transform.SetParent(go.transform, false);
                controllerHost.AddComponent<EmbodimentContext>();
            }

            var cast = new Cast(name, go.AddComponent<ConvaiCharacter>(),
                controllerHost.AddComponent<ConvaiGazeController>(), head);
            SetField(cast.Character, "_characterName", name);
            SetField(cast.Character, "_characterId", "char-" + name.ToLowerInvariant());
            cast.Gaze.PlayerAnchorOverride = _player;
            cast.Gaze.AttendToSpeaker = GazeSpeakerAttention.Anyone;
            // The presence the controller takes in Play Mode, on its own character root, with the head a rig would
            // bind. Edit Mode runs no OnEnable, so the context joins the character registry by hand.
            Assert.That(EmbodimentContext.TryResolve(cast.Gaze, out EmbodimentContext context), Is.True);
            EmbodimentCharacterRegistry.Register(context);
            CharacterGazePresence.EnsureFor(context, cast.Character).HeadAnchor = head;
            _cast.Add(cast);
            Place(cast, seat, seats);
            return cast;
        }

        // Seats the cast round a circle of 1.3 m about (0, 0, 5), each facing the middle, seat 0 nearest the
        // origin; the player stands in the gap across from it, where everybody can see them.
        private static void Place(Cast cast, int seat, int seats)
        {
            float angle = Mathf.PI + seat * 2f * Mathf.PI / seats;
            var position = new Vector3(Mathf.Sin(angle) * 1.3f, 0f, 5f + Mathf.Cos(angle) * 1.3f);
            Transform root = cast.Head.parent;
            root.position = position;
            root.rotation = Quaternion.LookRotation(new Vector3(0f, 0f, 5f) - position, Vector3.up);
        }

        private GameObject Spawn(string name)
        {
            var go = new GameObject("GroupConversationGazeTests_" + name);
            _spawned.Add(go);
            return go;
        }

        private static void Invoke(object target, string method)
        {
            MethodInfo info = target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(info, $"expected {method} on {target.GetType().Name}");
            info.Invoke(target, null);
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"expected private field '{name}' on {target.GetType().Name}");
            field.SetValue(target, value);
        }

        private sealed class Cast
        {
            public Cast(string name, ConvaiCharacter character, ConvaiGazeController gaze, Transform head)
            {
                Name = name;
                Character = character;
                Gaze = gaze;
                Head = head;
            }

            public string Name { get; }
            public ConvaiCharacter Character { get; }
            public ConvaiGazeController Gaze { get; }
            public Transform Head { get; }
        }

        private static readonly MethodInfo GatherCandidatesMethod =
            typeof(ConvaiGazeController).GetMethod("GatherCandidates", BindingFlags.Instance | BindingFlags.NonPublic);

        private static readonly FieldInfo CandidatesField =
            typeof(ConvaiGazeController).GetField("_candidates", BindingFlags.Instance | BindingFlags.NonPublic);

        private sealed class Look
        {
            public Look(Transform target, int priority, bool hasFace, GazeLookNature nature, float headContribution,
                bool allowBodyTurn)
            {
                Target = target;
                Priority = priority;
                HasFace = hasFace;
                Nature = nature;
                HeadContribution = headContribution;
                AllowBodyTurn = allowBodyTurn;
            }

            public Transform Target { get; }
            public int Priority { get; }
            public bool HasFace { get; }
            public GazeLookNature Nature { get; }
            public float HeadContribution { get; }
            public bool AllowBodyTurn { get; }
        }

        private sealed class Rig : Convai.Domain.Embodiment.Interfaces.IStandardRigBinding
        {
            private readonly Transform _head, _left, _right;

            public Rig(Transform head, Transform left, Transform right)
            {
                _head = head;
                _left = left;
                _right = right;
            }

            public Transform Root => null;
            public IReadOnlyList<SkinnedMeshRenderer> FacialMeshes => Array.Empty<SkinnedMeshRenderer>();
            public RigConvention DetectedConvention => RigConvention.Unknown;

            public bool TryGetBone(StandardBone semantic, out Transform bone)
            {
                bone = semantic switch
                {
                    StandardBone.Head => _head,
                    StandardBone.LeftEye => _left,
                    StandardBone.RightEye => _right,
                    _ => null
                };
                return bone != null;
            }

            public bool TryGetBlendshape(StandardBlendshape semantic, out SkinnedMeshRenderer mesh, out int blendshapeIndex)
            {
                mesh = null;
                blendshapeIndex = -1;
                return false;
            }
        }
    }
}
