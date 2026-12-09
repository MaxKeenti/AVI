using System.Collections;
using System.Reflection;
using System.Threading;
using Convai.Runtime;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using Convai.Runtime.Core;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Composition;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.Room;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Convai.Tests.PlayMode.Runtime
{
    public sealed class CharacterStartupPolicyTests
    {
        private GameObject _managerObject;
        private GameObject _playerObject;
        private GameObject _characterObject;
        private ConvaiManager _manager;
        private StartupPolicyTestRoom _room;
        private ConvaiCharacter _character;

        [TearDown]
        public void Cleanup()
        {
            if (_characterObject != null) Object.DestroyImmediate(_characterObject);
            if (_playerObject != null) Object.DestroyImmediate(_playerObject);
            if (_managerObject != null) Object.DestroyImmediate(_managerObject);
        }

        [UnityTest]
        public IEnumerator ConnectOnStartOff_ALateCharacterDoesNotConnect_ManualRequestsStillReachConnection()
        {
            yield return Setup(false);
            _characterObject.SetActive(true);
            yield return Settle();
            Assert.That(_room.Attempts, Is.Zero);

            var request = _character.StartConversationAsync().AsTask();
            for (int frame = 0; !request.IsCompleted && frame < 10; frame++) yield return null;
            Assert.That(request.IsCanceled, Is.True, "The controlled connection boundary cancels each accepted request.");
            Assert.That(_room.Attempts, Is.EqualTo(1));
            ((IConvaiRoomConnectionService)_room).ConnectAsync();
            Assert.That(_room.Attempts, Is.EqualTo(2), "Explicit room requests are independent of Connect On Start.");
        }

        [UnityTest]
        public IEnumerator ConnectOnStartOn_EmptyStartup_ConnectsOnceWhenTheFirstCharacterArrives()
        {
            yield return Setup(true);
            _characterObject.SetActive(true);
            yield return Settle();
            Assert.That(_room.Attempts, Is.EqualTo(1));
            Assert.That(_room.TargetAtAttempt, Is.SameAs(_character));
            Assert.That(_room.RefreshPendingAtAttempt, Is.False);

            // The connect was refused, so the room is still disconnected. Re-enabling the character
            // must not try again: only the app reconnects a room that is down.
            _characterObject.SetActive(false);
            yield return null;
            _characterObject.SetActive(true);
            yield return Settle();
            Assert.That(_room.Attempts, Is.EqualTo(1));
        }

        private IEnumerator Setup(bool connectOnStart)
        {
            _managerObject = new GameObject("startup-policy-manager");
            _managerObject.SetActive(false);
            _room = _managerObject.AddComponent<StartupPolicyTestRoom>();
            SetField(_room, "<ConnectOnStart>k__BackingField", connectOnStart);
            _manager = _managerObject.AddComponent<ConvaiManager>();
            _playerObject = new GameObject("startup-policy-player");
            var player = _playerObject.AddComponent<ConvaiPlayer>();
            // Inactive, so the room starts with no connectable character.
            _characterObject = new GameObject("startup-policy-character");
            _characterObject.SetActive(false);
            _character = _characterObject.AddComponent<ConvaiCharacter>();
            SetField(_character, "_characterId", "11111111-1111-4111-8111-111111111111");
            _manager.SetExplicitPlayer(player);
            _managerObject.SetActive(true);
            // Injected in Awake; replaced before the room's Start so it never reads local credentials.
            _room.UseOfflineCredentials();
            for (int frame = 0; frame < 120 &&
                 (_manager.ConvaiRuntime?.State != RuntimeState.Running || !_character.IsInjected); frame++)
                yield return null;
            Assert.That(_manager.ConvaiRuntime?.State, Is.EqualTo(RuntimeState.Running));
            Assert.That(_character.IsInjected, Is.True);
            Assert.That(_room.Attempts, Is.Zero);
        }

        private IEnumerator Settle()
        {
            for (int frame = 0; frame < 12; frame++) yield return null;
            Assert.That(ResolvedInitialCharacter(_manager), Is.SameAs(_character));
            Assert.That(_manager.HasPendingLateCharacterRefresh, Is.False);
        }

        // The character the room opens on, as ownership resolved it. Room composition reads it.
        internal static ConvaiCharacter ResolvedInitialCharacter(ConvaiManager manager) =>
            ((ConvaiRuntimeHost)typeof(ConvaiManager)
                .GetField("_host", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(manager))?.ResolvedInitialCharacter;

        private static void SetField(object target, string name, object value)
        {
            for (var type = target.GetType(); type != null; type = type.BaseType)
            {
                var field = type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
                if (field == null) continue;
                field.SetValue(target, value);
                return;
            }
            throw new System.MissingFieldException(target.GetType().Name, name);
        }

        internal sealed class OfflineCredentialProvider : ICredentialProvider
        {
            public bool HasValidCredentials => true;
            public string CurrentCredential => string.Empty;
            public bool SupportsExplicitAuthToken => false;
            public string ConfigurationErrorCode => string.Empty;
            public string ConfigurationErrorMessage => string.Empty;
            public string GetServerUrl() => string.Empty;
            public void SetAuthTokenForNextConnection(string authToken) => throw new System.NotSupportedException();
            public void ClearResolvedCredential() { }

            public System.Threading.Tasks.Task<CredentialResolution> EnsureCredentialsAsync(
                CancellationToken cancellationToken) =>
                throw new System.InvalidOperationException("The test room never opens a connection.");
        }
    }

    // Reuse the production room's startup, composition and injection. Only its connection
    // boundary is controlled: count requests and cancel without opening a network connection.
    public sealed class StartupPolicyTestRoom : ConvaiRoomManager, IConvaiRoomConnectionService
    {
        public int Attempts { get; private set; }
        public ConvaiCharacter TargetAtAttempt { get; private set; }
        public bool RefreshPendingAtAttempt { get; private set; }

        internal void UseOfflineCredentials() =>
            typeof(ConvaiRoomManager).GetField("_credentialProvider", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(this, new CharacterStartupPolicyTests.OfflineCredentialProvider());

        IConvaiOperation<RoomSession> IConvaiRoomConnectionService.ConnectAsync(CancellationToken cancellationToken)
        {
            Attempts++;
            TargetAtAttempt = CharacterStartupPolicyTests.ResolvedInitialCharacter(ConvaiManager.ActiveManager);
            RefreshPendingAtAttempt = ConvaiManager.ActiveManager.HasPendingLateCharacterRefresh;
            return ConvaiOperation<RoomSession>.Canceled();
        }

        IConvaiOperation<RoomSession> IConvaiRoomConnectionService.ConnectAsync(
            RoomSessionConnectOptions options, CancellationToken cancellationToken) =>
            ((IConvaiRoomConnectionService)this).ConnectAsync(cancellationToken);
    }
}
