using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using ILogger = Convai.Domain.Logging.ILogger;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Tests for ConvaiCharacter lifecycle, initialization, and configuration.
    /// </summary>
    public class ConvaiCharacterLifecycleTests
    {
        private readonly List<GameObject> _createdObjects = new();
        private MockRoomAudioService _audioService;
        private MockRoomConnectionService _connectionService;
        private EventHub _eventHub;
        private MockAgentRegistry _agentRegistry;
        private TestLogger _logger;
        private QuietConsole _quiet;

        [SetUp]
        public void SetUp()
        {
            // Characters are created without a ConvaiManager, so ConvaiCharacter.OnValidate warns.
            _quiet = QuietConsole.HideWarnings();
            _eventHub = new EventHub(new ImmediateUnityScheduler());
            _connectionService = new MockRoomConnectionService();
            _audioService = new MockRoomAudioService();
            _agentRegistry = new MockAgentRegistry();
            _logger = new TestLogger();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in _createdObjects)
                if (go != null)
                    Object.DestroyImmediate(go);
            _createdObjects.Clear();
            _eventHub = null;
            _quiet.Dispose();
        }

        private ConvaiCharacter CreateCharacter(string characterId = "test-char-id",
            string characterName = "TestCharacter")
        {
            var go = new GameObject(characterName);
            _createdObjects.Add(go);

            var character = go.AddComponent<ConvaiCharacter>();
            character.Configure(characterId, characterName);

            return character;
        }

        private ConvaiCharacter CreateAndInjectCharacter(string characterId = "test-char-id",
            string characterName = "TestCharacter")
        {
            ConvaiCharacter character = CreateCharacter(characterId, characterName);
            character.InjectDependencies(CreateDependencies());

            return character;
        }

        private ConvaiCharacterDependencies CreateDependencies() =>
            new(_eventHub, _connectionService, _audioService, _agentRegistry, _logger);

        private void PublishCharacterReady(ConvaiCharacter character)
        {
            _eventHub.Publish(CharacterReady.Create(character.CharacterId, $"participant-{character.CharacterId}"));
        }

        private async Task StartConversationWithReadyAsync(ConvaiCharacter character)
        {
            var startTask = character.StartConversationAsync();
            PublishCharacterReady(character);
            await startTask;
        }

        #region Editor setup warning

        /// <summary>
        ///     Unity validates a prefab asset whenever it imports or indexes the file. A prefab is in no
        ///     scene, so the missing-manager warning there named characters the open scene does not contain.
        /// </summary>
        [Test]
        public void OnValidate_OnAPrefabAsset_DoesNotWarnAboutAMissingManager()
        {
            MethodInfo onValidate =
                typeof(ConvaiCharacter).GetMethod("OnValidate", BindingFlags.NonPublic | BindingFlags.Instance);
            ConvaiCharacter inScene = CreateCharacter();
            string path = TestAssetSandbox.Path(nameof(ConvaiCharacterLifecycleTests), "Character.prefab");
            try
            {
                ConvaiCharacter asset = UnityEditor.PrefabUtility.SaveAsPrefabAsset(inScene.gameObject, path)
                    .GetComponent<ConvaiCharacter>();

                int before = MissingManagerWarnings();
                onValidate.Invoke(inScene, null);
                Assert.That(MissingManagerWarnings(), Is.EqualTo(before + 1),
                    "A character in a scene with no manager still warns.");

                onValidate.Invoke(asset, null);
                Assert.That(MissingManagerWarnings(), Is.EqualTo(before + 1), "A prefab asset does not.");
            }
            finally
            {
                TestAssetSandbox.Clear(nameof(ConvaiCharacterLifecycleTests));
            }

            int MissingManagerWarnings() => _quiet.Entries.Count(entry =>
                entry.Type == LogType.Warning && entry.Message.Contains("ConvaiManager not found in scene"));
        }

        #endregion

        #region Cleanup Tests

        [Test]
        public void OnDisable_UnregistersFromRegistry()
        {
            var go = new GameObject("TestCharacter");
            _createdObjects.Add(go);

            var character = go.AddComponent<ConvaiCharacter>();
            character.Configure("test-char-id", "TestCharacter");
            character.InjectDependencies(CreateDependencies());

            Assert.IsTrue(_agentRegistry.HasCharacter("test-char-id"),
                "Character should be registered after injection");

            MethodInfo onDisableMethod =
                typeof(ConvaiCharacter).GetMethod("OnDisable", BindingFlags.NonPublic | BindingFlags.Instance);
            onDisableMethod.Invoke(character, null);

            Assert.IsFalse(_agentRegistry.HasCharacter("test-char-id"),
                "Character should be unregistered after OnDisable");
        }

        #endregion

        #region Default Configuration Tests

        [Test]
        public void DefaultConfiguration_CharacterReadyTimeoutIsSet()
        {
            ConvaiCharacter character = CreateCharacter();

            Assert.AreEqual(30f, character.CharacterReadyTimeoutSeconds,
                "CharacterReadyTimeoutSeconds should default to 30 seconds");
        }

        #endregion

        #region Initialization Tests

        [Test]
        public void Initialization_EnablesRemoteAudio()
        {
            ConvaiCharacter character = CreateCharacter();

            character.InjectDependencies(CreateDependencies());

            Assert.IsTrue(_audioService.IsRemoteAudioEnabled(character.CharacterId),
                "Remote audio should be enabled after initialization with default settings");
        }

        [Test]
        public void Initialization_RegistersWithRegistry()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();

            Assert.IsTrue(_agentRegistry.HasCharacter("test-char-id"),
                "Character should be registered with the agent registry after injection");
        }

        [Test]
        public void Initialization_SetsInjectedFlag()
        {
            ConvaiCharacter character = CreateCharacter();

            Assert.IsFalse(character.IsInjected, "IsInjected should be false before injection");

            character.InjectDependencies(CreateDependencies());

            Assert.IsTrue(character.IsInjected, "IsInjected should be true after injection");
        }

        #endregion

        #region Connection Lifecycle Tests

        [Test]
        public async Task StartConversation_ConnectsToService()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();

            Assert.AreNotEqual(SessionState.Connected, character.SessionState, "Should not be connected initially");

            await StartConversationWithReadyAsync(character);
            Assert.AreEqual(SessionState.Connected, character.SessionState,
                "Character should be connected after StartConversationAsync");
        }

        [Test]
        public async Task StartConversation_WhenAlreadyConnected_CompletesSuccessfully()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();

            await StartConversationWithReadyAsync(character);
            Assert.AreEqual(SessionState.Connected, character.SessionState);

            await character.StartConversationAsync();
        }

        [Test]
        public async Task WaitForCharacterReady_CancelledObserver_DoesNotCancelConversationStartup()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();
            Task startTask = character.StartConversationAsync().AsTask();
            using var observerCts = new CancellationTokenSource();
            Task observerTask = character.WaitForCharacterReadyAsync(0f, observerCts.Token).AsTask();

            observerCts.Cancel();

            await AsyncTestDeadline.ThrowsWithinAsync<OperationCanceledException>(observerTask,
                "A cancelled observer must end in cancellation.");
            Assert.IsFalse(startTask.IsCompleted,
                "Cancelling an observer must not cancel the conversation's readiness wait.");

            PublishCharacterReady(character);
            await AsyncTestDeadline.WithinAsync(startTask,
                "The conversation's readiness wait must still complete on the ready signal.");
        }

        [Test]
        public async Task WaitForCharacterReady_TimedOutObserver_DoesNotDetachOtherWaiters()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();
            Task startTask = character.StartConversationAsync().AsTask();
            Task longerObserverTask = character.WaitForCharacterReadyAsync(5f).AsTask();
            Task shortObserverTask = character.WaitForCharacterReadyAsync(0.01f).AsTask();

            await AsyncTestDeadline.ThrowsWithinAsync<ConvaiOperationException>(shortObserverTask,
                "An observer given a 0.01s timeout must time out.");
            Assert.IsFalse(startTask.IsCompleted,
                "A short observer timeout must not cancel the conversation's readiness wait.");
            Assert.IsFalse(longerObserverTask.IsCompleted,
                "A short observer timeout must not detach longer-lived observers.");

            PublishCharacterReady(character);
            await AsyncTestDeadline.WithinAsync(Task.WhenAll(startTask, longerObserverTask),
                "The ready signal must complete both the startup wait and the surviving observer.");
        }

        /// <summary>
        ///     The ready signal must not resume awaiting callers while the character holds the lock
        ///     that guards its readiness signal.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Completing a <see cref="TaskCompletionSource{TResult}" /> runs the continuations
        ///         waiting on it, and unless the source was created to schedule them, it runs them
        ///         right there on the completing thread. The signal is completed inside
        ///         <c>lock (_characterReadyTcsLock)</c>, so everything waiting on
        ///         <c>StartConversationAsync</c> — including whatever the game wrote after its
        ///         <c>await</c> — used to run inside that lock, on whichever thread delivered the
        ///         ready event.
        ///     </para>
        ///     <para>
        ///         Nothing is wrong with that code; the problem is where it runs. An SDK that holds a
        ///         private lock across a call into unknown code has published that lock: any thread
        ///         calling the character's own conversation API blocks behind game code the SDK cannot
        ///         see, and a game whose continuation waits on such a call deadlocks with no way to
        ///         diagnose it from the outside.
        ///     </para>
        ///     <para>
        ///         <see cref="Monitor.IsEntered" /> is the direct question — is this thread inside that
        ///         lock right now — asked from the resumed caller, which is precisely the code that
        ///         must be outside it.
        ///     </para>
        /// </remarks>
        [Test]
        public async Task CharacterReady_DoesNotResumeCallersInsideTheReadinessLock()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();
            object readinessLock = typeof(ConvaiCharacter)
                .GetField("_characterReadyTcsLock", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.GetValue(character);
            Assert.IsNotNull(readinessLock, "Expected the readiness signal to be guarded by a lock.");

            Task startTask = character.StartConversationAsync().AsTask();
            bool lockHeldWhenCallerResumed = false;
            int awaitingThread = Thread.CurrentThread.ManagedThreadId;
            int resumedThread = 0;

            async Task ResumeLikeACallerAsync()
            {
                await startTask;
                lockHeldWhenCallerResumed = Monitor.IsEntered(readinessLock);
                resumedThread = Thread.CurrentThread.ManagedThreadId;
            }

            Task caller = ResumeLikeACallerAsync();
            PublishCharacterReady(character);

            await AsyncTestDeadline.WithinAsync(caller,
                "A published ready signal must complete the conversation startup.");
            Assert.IsFalse(lockHeldWhenCallerResumed,
                "Code awaiting StartConversationAsync resumed while the character still held its " +
                "readiness lock, so the SDK is running caller code inside its own critical section.");
            Assert.AreEqual(awaitingThread, resumedThread,
                "Scheduling the resumption must not move the caller off the thread it awaited on — " +
                "game code resuming anywhere but the Unity main thread cannot touch the scene.");
        }

        #endregion

        #region Remote Audio Control Tests

        [Test]
        public void SetRemoteAudioEnabled_UpdatesAudioService()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();

            bool result = character.SetRemoteAudioEnabled(false);

            Assert.IsTrue(result, "SetRemoteAudioEnabled should return true on success");
            Assert.IsFalse(_audioService.IsRemoteAudioEnabled(character.CharacterId),
                "Audio service should reflect disabled state");

            result = character.SetRemoteAudioEnabled(true);

            Assert.IsTrue(result, "SetRemoteAudioEnabled should return true on success");
            Assert.IsTrue(_audioService.IsRemoteAudioEnabled(character.CharacterId),
                "Audio service should reflect enabled state");
        }

        [Test]
        public void IsRemoteAudioEnabled_ReflectsCurrentState()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();

            Assert.IsTrue(character.IsRemoteAudioEnabled,
                "IsRemoteAudioEnabled should be true by default after initialization");

            character.SetRemoteAudioEnabled(false);
            Assert.IsFalse(character.IsRemoteAudioEnabled,
                "IsRemoteAudioEnabled should be false after SetRemoteAudioEnabled(false)");

            character.SetRemoteAudioEnabled(true);
            Assert.IsTrue(character.IsRemoteAudioEnabled,
                "IsRemoteAudioEnabled should be true after SetRemoteAudioEnabled(true)");
        }

        [Test]
        public void OnRemoteAudioEnabledChanged_RaisedWhenStateChanges()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();
            bool eventRaised = false;
            bool? receivedValue = null;

            character.OnRemoteAudioEnabledChanged += enabled =>
            {
                eventRaised = true;
                receivedValue = enabled;
            };

            character.SetRemoteAudioEnabled(false);

            Assert.IsTrue(eventRaised, "OnRemoteAudioEnabledChanged should be raised");
            Assert.IsFalse(receivedValue, "Event should receive false when disabling");
        }

        [Test]
        public void OnRemoteAudioEnabledChanged_FollowsTheRoomForThisCharacterOnly()
        {
            ConvaiCharacter character = CreateAndInjectCharacter();
            var received = new List<bool>();
            character.OnRemoteAudioEnabledChanged += received.Add;

            _audioService.SetRemoteAudioEnabled(character.CharacterId, true);
            _audioService.RaiseRemoteAudioEnabledChanged("another-character", false);
            _audioService.SetRemoteAudioEnabled(character.CharacterId, false);

            CollectionAssert.AreEqual(new[] { false }, received,
                "Only a real change for this character's ID should reach the character event");
        }

        #endregion

        #region Configuration Tests

        [TestCase(SessionState.Connecting)]
        [TestCase(SessionState.Connected)]
        [TestCase(SessionState.Reconnecting)]
        [TestCase(SessionState.Disconnecting)]
        [TestCase(SessionState.Error)]
        public void Configure_WhileTheSessionIsNotDisconnected_IsRefusedAndKeepsTheCharacter(SessionState state)
        {
            // A room that can still deliver messages must not have them credited to another character.
            ConvaiCharacter character = CreateAndInjectCharacter("old-char-id", "Old");
            _connectionService.RaiseState(state);

            var error = Assert.Throws<InvalidOperationException>(() => character.Configure("new-char-id", "New"));

            Assert.That(error.Message, Does.Contain(state.ToString()));
            Assert.AreEqual("old-char-id", character.CharacterId);
            Assert.AreEqual("Old", character.CharacterName);
        }

        [Test]
        public void Configure_AfterTheSessionDisconnects_IsAllowed()
        {
            ConvaiCharacter character = CreateAndInjectCharacter("old-char-id", "Old");
            _connectionService.RaiseState(SessionState.Reconnecting);
            _connectionService.RaiseState(SessionState.Disconnected);

            character.Configure("new-char-id", "New");

            Assert.AreEqual("new-char-id", character.CharacterId);
        }

        [Test]
        public void Configure_UsesCharacterIdAsNameWhenNameNotProvided()
        {
            ConvaiCharacter character = CreateCharacter();

            character.Configure("my-character-id");

            Assert.AreEqual("my-character-id", character.CharacterId);
            Assert.AreEqual("my-character-id", character.CharacterName,
                "CharacterName should default to CharacterId when not specified");
        }

        [Test]
        public void CharacterReadyTimeoutSeconds_CanBeModified()
        {
            ConvaiCharacter character = CreateCharacter();

            character.CharacterReadyTimeoutSeconds = 60f;
            Assert.AreEqual(60f, character.CharacterReadyTimeoutSeconds);

            character.CharacterReadyTimeoutSeconds = 0f;
            Assert.AreEqual(0f, character.CharacterReadyTimeoutSeconds,
                "Setting to 0 should disable timeout");

            character.CharacterReadyTimeoutSeconds = -10f;
            Assert.AreEqual(0f, character.CharacterReadyTimeoutSeconds,
                "Negative values should be clamped to 0");
        }

        #endregion
    }
}
