using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SessionState = Convai.Domain.DomainEvents.Session.SessionState;
using Convai.Modules.Gaze.Components;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.GroupConversation.Diagnostics;
using Convai.Runtime.GroupConversation.Simulation;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.SceneManagement;
using Convai.Runtime.Room;
#if UNITY_EDITOR
using UnityEditor.SceneManagement;
#endif
using Object = UnityEngine.Object;

namespace Convai.Tests.PlayMode.GroupConversation
{
    /// <summary>
    ///     A scene rehearsed with the simulator runs a group conversation end to end with no backend: the player
    ///     walks up and the characters start talking, a push-to-talk press while looking at one of them is
    ///     addressed to that character by gaze, and walking away idles the conversation.
    /// </summary>
    /// <remarks>
    ///     Play Mode, because this is lifecycle wiring Edit Mode never runs: OnEnable installing the gaze director,
    ///     the simulator attaching its session in its first Update, the component sampling distances and the
    ///     centre-of-view ray every frame, and the overlay drawing alongside.
    /// </remarks>
    public sealed class GroupConversationSimulatorPlayModeTests
    {
        private const float StepTimeoutSeconds = 5f;
        private const float PressSeconds = 0.8f;

        // Past the hearing range plus hysteresis (12 m), then 3 m in front of Ben, looking straight at him.
        private static readonly Vector3 FarView = new(0f, 1.6f, -18f);
        private static readonly Vector3 NearView = new(0f, 1.6f, -4.5f);

        private readonly List<GameObject> _spawned = new();
        private ConvaiGroupConversation _group;
#if UNITY_EDITOR
        private Scene _sampleScene;

        [UnityTearDown]
        public IEnumerator UnloadSample()
        {
            if (_sampleScene.IsValid() && _sampleScene.isLoaded)
                yield return SceneManager.UnloadSceneAsync(_sampleScene);
        }
#endif
        [SetUp]
        public void SetUp() => ConvaiGroupConversation.ResetStatics();

        [TearDown]
        public void TearDown()
        {
            // Newest first: the simulator lets go of its session, then the component hands back Active, then the
            // characters and the camera go.
            for (int i = _spawned.Count - 1; i >= 0; i--)
                if (_spawned[i] != null)
                    Object.DestroyImmediate(_spawned[i]);
            _spawned.Clear();
            _group = null;
        }

        [UnityTest]
        public IEnumerator RehearsedScene_RunsFromWalkUpThroughAGazeAddressedReplyToIdle()
        {
            Assert.IsNull(ConvaiManager.ActiveManager, "The simulator runs only offline; this scene has no Convai Manager.");

            Camera camera = Spawn("Main Camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.transform.SetPositionAndRotation(FarView, Quaternion.identity);
            Assert.AreSame(camera, Camera.main, "Another MainCamera is in the scene; the sampler would measure from it.");

            ConvaiCharacter ann = NewCharacter("Ann", new Vector3(-1.3f, 0f, 0.75f));
            ConvaiCharacter ben = NewCharacter("Ben", new Vector3(0f, 0f, -1.5f));
            ConvaiCharacter cal = NewCharacter("Cal", new Vector3(1.3f, 0f, 0.75f));

            // Authored before it wakes, as a scene loads it.
            GameObject groupObject = Spawn("Group Conversation");
            groupObject.SetActive(false);
            _group = groupObject.AddComponent<ConvaiGroupConversation>();
            SetField(_group, "_sceneBrief", "Three coworkers on a break by the coffee machine.");
            SetField(_group, "_topics",
                new List<GroupConversationTopicSettings> { new() { Text = "lunch plans", Starter = ann } });
            SetField(_group, "_members", new List<ConvaiGroupConversation.MemberSettings>
            {
                new() { Character = ann }, new() { Character = ben }, new() { Character = cal }
            });
            SetField(_group, "_driveGaze", true);
            var events = new List<object>();
            _group.LineStarted += line => events.Add(line);
            _group.PlayerUtteranceResolved += utterance => events.Add(utterance);
            groupObject.SetActive(true);

            GameObject rehearsal = Spawn("Group Conversation Rehearsal");
            rehearsal.AddComponent<ConvaiGroupConversationSimulator>();
            rehearsal.AddComponent<ConvaiGroupConversationDebugOverlay>();

            // Out of earshot: the simulator seats the group and the server side reports Idle.
            yield return WaitUntil(() => _group.State == GroupConversationState.Idle,
                "the simulated conversation to report Idle with the player 18 m away");
            GroupConversationSession session = _group.Session;
            Assert.IsNotNull(session, "The simulator attaches its session to the component.");
            Assert.IsTrue(session.IsStarted, "client-ready went out, so spatial updates flow.");
            Assert.AreEqual(3, session.Members.Count);
            Assert.IsNotNull(groupObject.GetComponent<ConvaiGroupConversationGaze>(),
                "Drive Gaze installs the head-turn director on the group when it is enabled.");
            Assert.IsNotNull(_group.LastSnapshot, "The component samples the members every frame.");
            Assert.IsTrue(session.TryGetMembershipId(ben, out string benId), "Ben is seated.");
            Assert.IsEmpty(events, "Nobody speaks before the player is in range.");

            // Walk up to Ben.
            camera.transform.position = NearView;
            // Let the component sample from the new spot first; the last far-away snapshot must not count.
            yield return null;
            yield return null;
            yield return WaitUntil(() => _group.LastSnapshot?.GazeMembershipId == benId,
                "the centre-of-view ray to land on Ben's collider");
            yield return WaitUntil(
                () => _group.State == GroupConversationState.Running && events.OfType<GroupConversationLine>().Any(),
                "the conversation to run and a line to start");

            // Push-to-talk through the session, as the simulator's key does, while looking at Ben.
            double pressedAt = Time.unscaledTimeAsDouble;
            session.BeginPress(benId);
            yield return WaitUntil(() => _group.State == GroupConversationState.PlayerTurn,
                "the press to give the player the floor");
            yield return WaitUntil(() => Time.unscaledTimeAsDouble - pressedAt >= PressSeconds,
                "the press to be held");
            int released = events.Count;
            session.EndPress();

            Assert.That(session.LastPressDwell, Is.Not.Empty, "The release reports where the player looked.");
            Assert.AreEqual(benId, session.LastPressDwell[0].MembershipId, "Ben has the most dwell.");
            Assert.GreaterOrEqual(session.LastPressDwell[0].Ratio, 0.6f, "Ben was looked at for the whole press.");

            yield return WaitUntil(() => events.Count >= released + 2,
                "the release's player-utterance and the reply line");
            var utterance = events[released] as GroupConversationPlayerUtterance;
            Assert.IsNotNull(utterance, "The player-utterance arrives before the reply line.");
            Assert.AreEqual(PlayerUtteranceMode.Tagged, utterance.Mode);
            Assert.AreEqual(PlayerUtteranceReason.Gaze, utterance.Reason);
            CollectionAssert.AreEqual(new[] { benId }, utterance.AddressedMembershipIds);
            var reply = events[released + 1] as GroupConversationLine;
            Assert.IsNotNull(reply, "The reply line follows the player-utterance.");
            Assert.AreEqual(ConversationLineReason.Addressed, reply.Reason);
            Assert.AreEqual(benId, reply.SpeakerMembershipId, "Ben answers what was said to him.");

            // Walk away: Idle once Ben's line ends.
            camera.transform.position = FarView;
            yield return WaitUntil(() => _group.State == GroupConversationState.Idle,
                "the conversation to go Idle with the player past 12 m", 8f);
            // Any unexpected error or exception logged on the way fails the test through the test framework.
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator ShippedSample_StartsOffline_ResolvesCommandsAndAPlayerPress()
        {
            string path = SdkTestPaths.AssetRoot + "Samples/MultiCharacterSample/Scenes/GroupConversationSample.unity";
            ConvaiRoomManager room = null;
            Exception preflightFailure = null;
            bool loaded = false;
            var connectionStates = new List<SessionState>();

            // sceneLoaded runs after Awake/OnEnable, before Start. The load call itself does not initialize the
            // scene synchronously. Deactivate a failing scene here, before the room's Start runs.
            void OnSampleLoaded(Scene scene, LoadSceneMode mode)
            {
                if (scene.path != path) return;
                _sampleScene = scene;
                GameObject[] sampleRoots = scene.GetRootGameObjects();
                ConvaiManager manager = ConvaiManager.ActiveManager;
                GameObject managerRoot = manager != null ? manager.transform.root.gameObject : null;
                // Awake may already have moved the manager root to DontDestroyOnLoad.
                if (managerRoot != null && managerRoot.scene != scene) _spawned.Add(managerRoot);
                try
                {
                    Assert.IsNotNull(manager);
                    room = manager.RoomManager;
                    Assert.IsNotNull(room);
                    Assert.IsFalse(room.ConnectOnStart, "offline rehearsal must not auto-connect the room");
                    // Startup validates configuration even when auto-connect is off. Keep this offline
                    // lifecycle test independent of local credentials and reject any attempt to read them.
                    SetField(room, "_credentialProvider", new OfflineCredentialProvider());
                    ConvaiCharacter[] characters = sampleRoots.SelectMany(root => root.GetComponentsInChildren<ConvaiCharacter>(true)).ToArray();
                    Assert.That(characters, Has.Length.EqualTo(3));
                    // The shipped sample defaults to live use. Opt in to offline rehearsal for this run.
                    var simulator = sampleRoots.SelectMany(root =>
                        root.GetComponentsInChildren<ConvaiGroupConversationSimulator>(true)).Single();
                    simulator.enabled = true;
                    room.OnSessionStateChanged += changed => connectionStates.Add(changed.NewState);
                    foreach (GameObject root in sampleRoots)
                        foreach (Behaviour behaviour in root.GetComponentsInChildren<Behaviour>(true))
                            if (behaviour.GetType().Name == "MultiCharacterSampleFirstPersonPlayer") behaviour.enabled = false;
                }
                catch (Exception ex)
                {
                    preflightFailure = ex;
                    foreach (GameObject root in sampleRoots) root.SetActive(false);
                    if (managerRoot != null) managerRoot.SetActive(false);
                }
                finally { loaded = true; }
            }

            SceneManager.sceneLoaded += OnSampleLoaded;
            try
            {
                _sampleScene = EditorSceneManager.LoadSceneInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Additive));
                float deadline = Time.realtimeSinceStartup + StepTimeoutSeconds;
                while (!loaded && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.IsTrue(loaded, "the shipped sample must finish loading");
                if (preflightFailure != null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(preflightFailure).Throw();
            }
            finally { SceneManager.sceneLoaded -= OnSampleLoaded; }
            _group = ConvaiGroupConversation.Active;
            Assert.IsNotNull(_group);
            yield return WaitUntil(() => _group.IsStarted && _group.LastSnapshot != null, "the shipped sample to start offline");
            Assert.IsFalse(room.IsConnected);
            Assert.AreEqual(SessionState.Disconnected, room.CurrentState);
            Assert.AreSame(_group.Session, room.GroupConversationSession,
                "offline, the simulated conversation is the room's");
            Assert.AreEqual(3, _group.Session.Members.Count);
            CollectionAssert.AreEqual(new[] { "garden", "water" }, _group.Topics.Select(topic => topic.Id));
            foreach (GroupMember member in _group.Session.Members)
            {
                Assert.AreNotEqual(member.CharacterId, member.MembershipId);
                Assert.IsNotNull(member.Character.GetComponent<ConvaiActionConfigSource>());
                Assert.IsNotNull(member.Character.GetComponent<Collider>());
            }

            var pause = _group.PauseAsync();
            yield return WaitUntil(() => pause.IsCompleted, "pause acknowledgement");
            Assert.AreEqual(ServerCommandStatus.Succeeded, pause.AsTask().Result.Status);
            // Pause is accepted at once but takes effect after the current canned line, which exceeds five
            // seconds for this sample's authored topic.
            yield return WaitUntil(() => _group.State == GroupConversationState.Paused, "the current line to finish before pausing", 8f);
            var resume = _group.ResumeAsync();
            yield return WaitUntil(() => resume.IsCompleted, "resume acknowledgement");
            Assert.AreEqual(ServerCommandStatus.Succeeded, resume.AsTask().Result.Status);

            GroupMember target = _group.Session.Members[0];
            Camera camera = Camera.main;
            Assert.IsNotNull(camera);
            camera.transform.position = target.Character.transform.position + Vector3.up * 1.6f + Vector3.back * 2f;
            camera.transform.LookAt(target.Character.transform.position + Vector3.up * 1.6f);
            yield return WaitUntil(() => _group.LastSnapshot?.GazeMembershipId == target.MembershipId, "sample gaze to resolve the character collider");
            _group.Session.BeginPress(target.MembershipId);
            double pressedAt = Time.unscaledTimeAsDouble;
            yield return WaitUntil(() => Time.unscaledTimeAsDouble - pressedAt >= PressSeconds, "sample press dwell");
            _group.Session.EndPress();
            yield return WaitUntil(() => _group.LastPlayerUtterance != null, "sample player addressing decision");
            Assert.AreEqual(PlayerUtteranceReason.Gaze, _group.LastPlayerUtterance.Reason);
            CollectionAssert.Contains(_group.LastPlayerUtterance.AddressedMembershipIds, target.MembershipId);
            Assert.IsFalse(room.IsConnected);
            Assert.AreEqual(SessionState.Disconnected, room.CurrentState, "rehearsal must leave the room disconnected");
            CollectionAssert.DoesNotContain(connectionStates, SessionState.Connecting, "rehearsal must never attempt a room connection");
            CollectionAssert.DoesNotContain(connectionStates, SessionState.Connected);
        }
#endif

        private IEnumerator WaitUntil(Func<bool> condition, string what, float timeoutSeconds = StepTimeoutSeconds)
        {
            float deadline = Time.realtimeSinceStartup + timeoutSeconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline)
                    Assert.Fail($"Timed out after {timeoutSeconds:0.#} s waiting for {what} " +
                                $"(state {_group.State}, session {(_group.Session != null ? "attached" : "none")}).");
                yield return null;
            }
        }

        private ConvaiCharacter NewCharacter(string characterName, Vector3 position)
        {
            GameObject go = Spawn(characterName);
            go.transform.position = position;
            // The centre-of-view ray picks a character by its collider, so it must reach eye height: a bare
            // CapsuleCollider is only 1 m tall and the camera's ray at 1.6 m would pass over it.
            var body = go.AddComponent<CapsuleCollider>();
            body.height = 1.8f;
            body.radius = 0.3f;
            body.center = new Vector3(0f, 0.9f, 0f);
            // With no Convai Manager in the scene, a character says so as it wakes, and nothing else.
            ConvaiCharacter character;
            using (QuietConsole quiet = QuietConsole.HideAll())
            {
                character = go.AddComponent<ConvaiCharacter>();
                Assert.IsTrue(quiet.Contains(LogType.Error, "Convai SDK Setup Error"), "expected the missing-manager setup error");
                Assert.AreEqual(1, quiet.Entries.Count(e => e.Type != LogType.Log && e.Type != LogType.Warning),
                    "unexpected error while the character woke: " + string.Join("\n", quiet.Entries.Select(e => e.Message)));
            }
            character.Configure($"char-{characterName.ToLowerInvariant()}", characterName);
            return character;
        }

        private sealed class OfflineCredentialProvider : ICredentialProvider
        {
            public bool HasValidCredentials => true;
            public string CurrentCredential => throw new InvalidOperationException("Offline rehearsal must not request credentials.");
            public bool SupportsExplicitAuthToken => false;
            public string ConfigurationErrorCode => string.Empty;
            public string ConfigurationErrorMessage => string.Empty;
            public string GetServerUrl() => throw new InvalidOperationException("Offline rehearsal must not request a server URL.");
            public void SetAuthTokenForNextConnection(string authToken) => throw new NotSupportedException();
            public void ClearResolvedCredential() { }

            public System.Threading.Tasks.Task<CredentialResolution> EnsureCredentialsAsync(
                System.Threading.CancellationToken cancellationToken) =>
                throw new InvalidOperationException("Offline rehearsal must not request credentials.");
        }

        private GameObject Spawn(string name)
        {
            var go = new GameObject(name);
            _spawned.Add(go);
            return go;
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"expected private field '{name}' on {target.GetType().Name}");
            field.SetValue(target, value);
        }
    }
}
