using System.Collections;
using System.Linq;
using System.Reflection;
using Convai.Domain.DomainEvents.Session;
using Convai.Runtime.Components;
using Convai.Runtime.Core;
using Convai.Runtime.Core.Registry;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Convai.Tests.PlayMode.Runtime
{
    /// <summary>
    ///     A ConvaiCharacter that appears in the scene during play must be noticed, injected and
    ///     owned without anybody calling anything.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This is the promise the Multi-Character sample README makes — "enable a character
    ///         GameObject during play and it is in the conversation" — and the part of it that can
    ///         be proven without a backend: discovery, injection and ownership. Seating the
    ///         character in a live room builds on exactly this state, so a character that never
    ///         reaches <c>IsInjected</c> can never join anything.
    ///     </para>
    ///     <para>
    ///         These run in Play Mode because the whole defect lives in Unity lifecycle order:
    ///         <c>OnEnable</c> firing after the manager's startup composition already ran. Edit Mode
    ///         never runs <c>OnEnable</c>, so an Edit Mode test here would pass with or without the
    ///         fix.
    ///     </para>
    /// </remarks>
    public sealed class RuntimeSpawnedCharacterTests
    {
        /// <summary>A real character id, copied from the Actions PlayMode fixture's reasoning.</summary>
        private const string CharacterId = "51a5cb20-01e7-11f1-a307-42010a7be027";

        private const int RuntimeStartupTimeoutFrames = 120;
        private const int LateRegistrationTimeoutFrames = 10;

        private GameObject _managerObject;
        private GameObject _playerObject;
        private GameObject _characterObject;
        private GameObject _listenerObject;

        [SetUp]
        public void SetUp()
        {
            // The characters carry AudioSources; without a listener Unity warns about the scene.
            if (Object.FindAnyObjectByType<AudioListener>() == null)
                _listenerObject = new GameObject("[Audio Listener]", typeof(AudioListener));
        }

        [TearDown]
        public void TearDown()
        {
            // The manager marks itself DontDestroyOnLoad; leaving one behind makes the next test's
            // manager the duplicate the SDK correctly complains about.
            if (_characterObject != null) Object.DestroyImmediate(_characterObject);
            if (_playerObject != null) Object.DestroyImmediate(_playerObject);
            if (_managerObject != null) Object.DestroyImmediate(_managerObject);
            if (_listenerObject != null) Object.DestroyImmediate(_listenerObject);
            _characterObject = null;
            _playerObject = null;
            _managerObject = null;
            _listenerObject = null;
        }

        [UnityTest]
        public IEnumerator ACharacterSpawnedDuringPlayIsInjectedAndOwned()
        {
            ConvaiManager manager = null;
            yield return StartManagerScene(created => manager = created);

            ConvaiCharacter character = SpawnCharacter();

            int frame = 0;
            while (!character.IsInjected && frame++ < LateRegistrationTimeoutFrames)
                yield return null;

            Assert.That(
                character.IsInjected,
                Is.True,
                "A character spawned while the runtime is live must be injected without anybody "
                + "calling RefreshReferences.");
            Assert.That(
                manager.Characters,
                Does.Contain(character),
                "The spawned character must be owned, or room composition can never seat it.");
        }

        [UnityTest]
        public IEnumerator ADisabledSpawnedCharacterStaysOwnedSoItCanRejoinLater()
        {
            ConvaiManager manager = null;
            yield return StartManagerScene(created => manager = created);

            ConvaiCharacter character = SpawnCharacter();
            int frame = 0;
            while (!character.IsInjected && frame++ < LateRegistrationTimeoutFrames)
                yield return null;
            Assert.That(character.IsInjected, Is.True, "Spawn must register before disable can be tested.");

            character.gameObject.SetActive(false);
            yield return null;
            yield return null;

            // Disabling gives up the character's seat in a live room, not its ownership — the
            // sample promises that enabling it again puts it back in the conversation.
            Assert.That(manager.Characters, Does.Contain(character));
        }

        /// <summary>
        ///     A character that starts the scene disabled and is enabled during play becomes the
        ///     resolved conversation target once the late-character refresh settles.
        /// </summary>
        /// <remarks>
        ///     Ownership injects inactive characters at startup, but the connectable roster is decided
        ///     by activity. Until enabling re-reads it, composing a room finds no conversation target
        ///     and refuses the connection.
        /// </remarks>
        [UnityTest]
        public IEnumerator EnablingADisabledCharacterResolvesItAsTheTarget()
        {
            ConvaiManager manager = null;
            yield return StartManagerScene(created => manager = created);

            _characterObject = new GameObject("disabled-character");
            _characterObject.SetActive(false);
            ConvaiCharacter character = _characterObject.AddComponent<ConvaiCharacter>();
            SetSerializedField(character, "_characterId", CharacterId);

            // Owned while disabled — ownership includes inactive characters — but not connectable,
            // so nothing resolves as the conversation target yet.
            yield return null;
            Assert.That(
                CharacterStartupPolicyTests.ResolvedInitialCharacter(manager),
                Is.Null,
                "A disabled character must not be the conversation target; if it already is, this "
                + "test cannot show that enabling it is what resolves it.");

            _characterObject.SetActive(true);

            int frame = 0;
            while (CharacterStartupPolicyTests.ResolvedInitialCharacter(manager) != character &&
                   frame++ < LateRegistrationTimeoutFrames)
                yield return null;

            Assert.That(
                CharacterStartupPolicyTests.ResolvedInitialCharacter(manager),
                Is.EqualTo(character),
                "Enabling a character must make it the resolved conversation target. Until it is, "
                + "composing a room finds no target and refuses the connection.");
            Assert.That(
                manager.HasPendingLateCharacterRefresh,
                Is.False,
                "The late-character refresh must have settled.");
        }

        /// <summary>
        ///     A message the character cannot receive is refused with a reason, not swallowed.
        /// </summary>
        /// <remarks>
        ///     Text used to die in four separate places, each logging and returning nothing, so a
        ///     caller could not tell a sent message from a lost one — and the shipped chat field
        ///     stayed usable throughout, which is what made a player believe they were connected.
        /// </remarks>
        [UnityTest]
        public IEnumerator AMessageThatCannotBeDeliveredIsRefusedWithAReason()
        {
            ConvaiManager manager = null;
            yield return StartManagerScene(created => manager = created);

            ConvaiCharacter character = SpawnCharacter();
            int frame = 0;
            while (!character.IsInjected && frame++ < LateRegistrationTimeoutFrames)
                yield return null;

            // The room manager is disabled in this fixture, so nothing is connected — the state a
            // player is in before they press anything, and the one the old field lied about.
            Assert.That(
                manager.ConversationAvailability.CanAcceptPlayerInput(),
                Is.False,
                "Without a connected room nothing can receive a message; if this says otherwise "
                + "the gate is measuring the wrong thing.");

            ConvaiPlayer player = _playerObject.GetComponent<ConvaiPlayer>();
            bool sent = player.TrySendTextMessage("hey", out string reason);

            Assert.That(sent, Is.False, "The message must be refused rather than accepted and lost.");
            Assert.That(
                reason,
                Is.Not.Null.And.Not.Empty,
                "A refusal without a reason is the silent drop this replaced.");
        }

        private IEnumerator StartManagerScene(System.Action<ConvaiManager> managerReady)
        {
            _managerObject = new GameObject("[Convai Manager]");
            ConvaiManager manager = _managerObject.AddComponent<ConvaiManager>();

            // ConvaiManager.Awake added the room manager; disabling it before its Start keeps this
            // scene from validating a session no test here wants to have — the same trick, for the
            // same reasons, as the Actions PlayMode fixture.
            var room = _managerObject.GetComponent<Convai.Runtime.Room.ConvaiRoomManager>();
            Assert.That(room, Is.Not.Null, "ConvaiManager no longer adds a ConvaiRoomManager during Awake.");
            room.enabled = false;

            _playerObject = new GameObject("[Convai Player]");
            _playerObject.AddComponent<ConvaiPlayer>();

            int frame = 0;
            while (manager.ConvaiRuntime?.State != RuntimeState.Running &&
                   frame++ < RuntimeStartupTimeoutFrames)
                yield return null;

            Assert.That(
                manager.ConvaiRuntime?.State,
                Is.EqualTo(RuntimeState.Running),
                "The runtime never reached Running; the late-registration path under test only "
                + "exists on a live runtime.");
            managerReady(manager);
        }

        /// <summary>
        ///     A character that was in the scene before the manager must still find the room that will
        ///     play its voice.
        /// </summary>
        /// <remarks>
        ///     <c>ConvaiAudioOutput</c> registers for the manager's services in <c>OnEnable</c>. A character
        ///     enabled before any manager exists gets them when the manager comes up; without that its voice
        ///     level would read "unavailable" for the rest of the session although the voice plays. Play Mode
        ///     because Edit Mode never runs <c>OnEnable</c> or the manager's <c>Awake</c>.
        /// </remarks>
        [UnityTest]
        public IEnumerator TheRoomReachesAnAudioOutput_WhenTheCharacterWasEnabledBeforeAnyManager()
        {
            _characterObject = new GameObject("early-character");
            _characterObject.SetActive(false);
            ConvaiCharacter character = _characterObject.AddComponent<ConvaiCharacter>();
            SetSerializedField(character, "_characterId", CharacterId);
            _characterObject.AddComponent<AudioSource>();
            ConvaiAudioOutput output = _characterObject.AddComponent<ConvaiAudioOutput>();
            // A character with no manager says so, as an error; that is this test's starting point.
            using (QuietConsole quiet = QuietConsole.HideAll())
            {
                _characterObject.SetActive(true);
                Assert.That(quiet.Contains(LogType.Error, "ConvaiManager not found in scene"), Is.True,
                    "expected the missing-manager setup error");
                Assert.That(quiet.Entries.Count(e => e.Type != LogType.Log && e.Type != LogType.Warning), Is.EqualTo(1),
                    "unexpected error while the character woke: " + string.Join("\n", quiet.Entries.Select(e => e.Message)));
            }
            yield return null;
            Assert.That(output.IsVoiceLevelAvailable, Is.False, "No manager, so no room to ask.");
            Assert.That(RoomOf(output), Is.Null, "Nothing to find yet.");

            ConvaiManager manager = null;
            yield return StartManagerScene(created => manager = created);
            Assert.That(
                manager.TryGetRoomAudioService(out Convai.Runtime.Room.IConvaiRoomAudioService room),
                Is.True,
                "Without the room there is nothing to assert against.");
            Assert.That(RoomOf(output), Is.SameAs(room), "The manager hands its room to the output enabled early.");
            Assert.That(output.IsVoiceLevelAvailable, Is.False, "No voice track yet, so nothing to measure.");
        }

        private static object RoomOf(ConvaiAudioOutput output) =>
            typeof(ConvaiAudioOutput)
                .GetField("_roomAudioService", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(output);

        /// <summary>
        ///     A character that is disabled and enabled again must still have its voice.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         The registration that tells the audio track manager which AudioSource belongs to
        ///         a character is torn down in <c>OnDisable</c>. Restoring it used to happen only as
        ///         a side effect of resolving dependencies for the first time, and that resolution
        ///         returns early once they are cached — so a second enable never put it back. The
        ///         character then rejoined its room, answered in text, and stayed silent, with lip
        ///         sync waiting for audio that was never going to play.
        ///     </para>
        ///     <para>
        ///         Play Mode because the whole defect is the <c>OnEnable</c>/<c>OnDisable</c> pair.
        ///         Edit Mode runs neither, so an Edit Mode test here would pass either way.
        ///     </para>
        /// </remarks>
        [UnityTest]
        public IEnumerator ACharacterKeepsItsAudioSourceRegistrationAcrossADisable()
        {
            ConvaiManager manager = null;
            yield return StartManagerScene(created => manager = created);

            _characterObject = new GameObject("voiced-character");
            _characterObject.SetActive(false);
            ConvaiCharacter character = _characterObject.AddComponent<ConvaiCharacter>();
            SetSerializedField(character, "_characterId", CharacterId);
            _characterObject.AddComponent<AudioSource>();
            _characterObject.AddComponent<ConvaiAudioOutput>();
            _characterObject.SetActive(true);

            int frame = 0;
            while (!character.IsInjected && frame++ < LateRegistrationTimeoutFrames)
                yield return null;
            Assert.That(character.IsInjected, Is.True, "Injection must happen before this can mean anything.");

            Assert.That(
                manager.TryGetAgentRegistry(out IAgentRegistry registry),
                Is.True,
                "Without the registry there is nothing to assert against.");
            Assert.That(
                registry.TryGetAudioSource(character, out AudioSource _),
                Is.True,
                "The first enable must register the AudioSource, or the rest of this proves nothing.");

            _characterObject.SetActive(false);
            yield return null;
            Assert.That(
                registry.TryGetAudioSource(character, out AudioSource _),
                Is.False,
                "Disabling deliberately gives the registration up; if it did not, re-enabling could "
                + "not regress and this test would be vacuous.");

            _characterObject.SetActive(true);
            yield return null;

            Assert.That(
                registry.TryGetAudioSource(character, out AudioSource restored),
                Is.True,
                "Enabling a character again must put its AudioSource back, or the audio track "
                + "manager has nowhere to play its voice and the character is silent.");
            Assert.That(restored, Is.Not.Null);
        }

        private ConvaiCharacter SpawnCharacter()
        {
            // Created inactive and activated last, the order Instantiate gives a prefab: Awake and
            // OnEnable run only once the character id is in place.
            _characterObject = new GameObject("spawned-character");
            _characterObject.SetActive(false);
            ConvaiCharacter character = _characterObject.AddComponent<ConvaiCharacter>();
            SetSerializedField(character, "_characterId", CharacterId);
            _characterObject.SetActive(true);
            return character;
        }

        /// <summary>
        ///     Writes a serialized field the way a scene would; reflection rather than a test-only
        ///     setter on the shipped component (see the Actions PlayMode fixture for the full case).
        /// </summary>
        private static void SetSerializedField(Component component, string fieldName, object value)
        {
            FieldInfo field = component.GetType().GetField(
                fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null)
                throw new System.MissingFieldException(
                    $"{component.GetType().Name}.{fieldName} is gone or renamed; update this fixture.");
            field.SetValue(component, value);
        }
    }
}
