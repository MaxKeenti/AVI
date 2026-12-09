using System;
using System.Collections.Generic;
using System.Reflection;
using Convai.Runtime.Components;
using Convai.Runtime.Room;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.XR;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     Who presses push-to-talk: the manager, from its key, or an owner that took the input with
    ///     <see cref="ConvaiManager.AcquirePushToTalkInput" />.
    /// </summary>
    public class ConvaiManagerPushToTalkInputTests
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        private readonly List<Object> _createdObjects = new();
        private ConvaiPushToTalkController _controller;
        private bool _keyHeld;
        private ConvaiManager _manager;
        private ConvaiRoomManager _room;

        [SetUp]
        public void SetUp()
        {
            _keyHeld = false;
            TurnTakingOptions options = TurnTakingOptions.CreatePushToTalkDefault();

            var managerObject = new GameObject("ConvaiManager");
            _createdObjects.Add(managerObject);
            _room = managerObject.AddComponent<ConvaiRoomManager>();
            SetField(_room, "_turnTakingOptions", options);
            _manager = managerObject.AddComponent<ConvaiManager>();
            SetField(_manager, "_roomManager", _room);
            SetField(_manager, "_pushToTalkInputReader",
                new ConvaiPushToTalkInputReader(new NoXrButtons(), _ => _keyHeld));

            // Presses go to the room's push-to-talk, so the room has to take them.
            PttTestRoom.Connect(_room, options);

            // On the manager's own object, so the manager adopts it as the controller it drives.
            _controller = managerObject.AddComponent<ConvaiPushToTalkController>();
            _controller.InjectForTests(
                _manager,
                new FakeEventHub(),
                () => TurnTakingOptionsResolver.ResolveFromSource(options));
            _controller.SetTargetCharacterIdForTests("character-1");

            Assert.That(_manager.ActiveConversationInputMode, Is.EqualTo(ConversationInputMode.PushToTalk),
                "The fixture's room is in push-to-talk mode; every test below depends on it.");
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _createdObjects.Count; i++)
                if (_createdObjects[i] != null)
                    Object.DestroyImmediate(_createdObjects[i]);
            _createdObjects.Clear();
        }

        [Test]
        public void WithoutALease_TheManagersKeyPressesAndReleases()
        {
            HoldKey(true);
            Assert.That(_controller.IsPressed, Is.True, "The key opens the turn.");

            HoldKey(false);
            Assert.That(_controller.IsPressed, Is.False, "Letting go of the key closes it.");
        }

        [Test]
        public void WhileALeaseIsHeld_TheKeyDoesNothing_AndTheOwnersPressStays()
        {
            using IDisposable lease = _manager.AcquirePushToTalkInput();

            HoldKey(true);
            Assert.That(_controller.IsPressed, Is.False, "The manager no longer reads its key.");

            Assert.That(_controller.Press(), Is.True, "The owner presses the controller itself.");
            HoldKey(false);
            Assert.That(_controller.IsPressed, Is.True, "A key release does not end the owner's press.");
        }

        [Test]
        public void Acquire_ReleasesAPressTheKeyWasHolding()
        {
            HoldKey(true);
            Assert.That(_controller.IsPressed, Is.True);

            using IDisposable lease = _manager.AcquirePushToTalkInput();

            Assert.That(_controller.IsPressed, Is.False, "The owner starts with no press it did not make.");
        }

        [Test]
        public void TheKeyReturns_OnlyWhenTheLastLeaseIsDisposed_AndFromItsNextKeyDown()
        {
            IDisposable first = _manager.AcquirePushToTalkInput();
            IDisposable second = _manager.AcquirePushToTalkInput();

            first.Dispose();
            first.Dispose();
            HoldKey(true);
            Assert.That(_controller.IsPressed, Is.False,
                "One owner is left; disposing the first lease twice did not count for the second.");

            second.Dispose();
            Poll();
            Assert.That(_controller.IsPressed, Is.False,
                "A key that was already down when input came back starts no turn the player did not ask for.");

            HoldKey(false);
            HoldKey(true);
            Assert.That(_controller.IsPressed, Is.True, "With no owner left the next key-down opens a turn.");
        }

        [Test]
        public void TheKeyComingBackHeld_DoesNotEndAPressTheOwnerLeftOpen()
        {
            IDisposable lease = _manager.AcquirePushToTalkInput();
            Assert.That(_controller.Press(), Is.True);
            _keyHeld = true;

            lease.Dispose();
            Poll();

            Assert.That(_controller.IsPressed, Is.True, "Giving input back presses and releases nothing by itself.");
        }

        [Test]
        public void WhileALeaseIsHeld_TheManagerStillManagesTheControllerForTheMode()
        {
            // The controller counts as one the manager created: those are the ones it turns off outside
            // push-to-talk.
            Poll();
            SetField(_manager, "_managedPushToTalkControllerAutoCreated", true);
            using IDisposable lease = _manager.AcquirePushToTalkInput();

            // A disabled controller ends its own press in OnDisable, which Edit Mode does not run: only the
            // manager's side, turning the controller off and on, is checked here.
            SetField(_room, "_turnTakingOptions", TurnTakingOptions.CreateHandsFreeDefault());
            Poll();
            Assert.That(_controller.enabled, Is.False, "Outside push-to-talk the manager turns its controller off.");

            SetField(_room, "_turnTakingOptions", TurnTakingOptions.CreatePushToTalkDefault());
            Poll();
            Assert.That(_controller.enabled, Is.True, "Back in push-to-talk the controller is ready for the owner.");
        }

        [Test]
        public void DisposingALease_AfterItsManagerWasDestroyed_DoesNothing()
        {
            IDisposable lease = _manager.AcquirePushToTalkInput();

            Object.DestroyImmediate(_manager.gameObject);

            Assert.DoesNotThrow(lease.Dispose);
        }

        private void HoldKey(bool held)
        {
            _keyHeld = held;
            Poll();
        }

        private void Poll() => _manager.HandleConversationModeInput();

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, PrivateInstance);
            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{name} was renamed; update this fixture.");
            field.SetValue(target, value);
        }

        private sealed class NoXrButtons : IConvaiXrButtonStateSource
        {
            public bool HasRunningInputSubsystem => false;
            public bool HasController(XRNode node) => false;

            public bool TryGetButton(XRNode node, InputFeatureUsage<bool> usage, out bool isPressed)
            {
                isPressed = false;
                return false;
            }
        }
    }
}
