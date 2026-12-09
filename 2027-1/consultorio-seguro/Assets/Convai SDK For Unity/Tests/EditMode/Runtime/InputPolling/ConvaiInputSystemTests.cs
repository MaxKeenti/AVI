using System;
using Convai.Runtime.Components;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Convai.Tests.EditMode.Runtime.InputPolling
{
    /// <summary>
    ///     Gate for the shared entry point every Convai component now polls through.
    /// </summary>
    /// <remarks>
    ///     Runs against the virtual devices of <see cref="InputTestFixture" />, so it is exercised
    ///     whatever devices the machine running the tests has.
    /// </remarks>
    [TestFixture]
    public sealed class ConvaiInputSystemTests : InputTestFixture
    {
        [Test]
        public void PollingWithNothingPressed_ReportsNothingAndDoesNotThrow()
        {
            AssertNothingReported();

            AddDevices();
            AssertNothingReported();
        }

        [Test]
        public void PressingAKey_IsReportedAsPressedHeldAndAnyKey()
        {
            Keyboard keyboard = InputSystem.AddDevice<Keyboard>();

            Press(keyboard.enterKey);

            Assert.That(ConvaiInputSystem.WasKeyPressedThisFrame(KeyCode.Return), Is.True);
            Assert.That(ConvaiInputSystem.IsKeyHeld(KeyCode.Return), Is.True);
            Assert.That(ConvaiInputSystem.WasAnyKeyPressedThisFrame(), Is.True);
            Assert.That(ConvaiInputSystem.WasKeyPressedThisFrame(KeyCode.KeypadEnter), Is.False);

            InputSystem.Update();

            Assert.That(ConvaiInputSystem.WasKeyPressedThisFrame(KeyCode.Return), Is.False);
            Assert.That(ConvaiInputSystem.IsKeyHeld(KeyCode.Return), Is.True);
        }

        [Test]
        public void PressingAMouseButton_IsReportedForThatButtonOnly()
        {
            Mouse mouse = InputSystem.AddDevice<Mouse>();

            Press(mouse.rightButton);

            Assert.That(ConvaiInputSystem.WasMouseButtonPressedThisFrame(1), Is.True);
            Assert.That(ConvaiInputSystem.WasMouseButtonPressedThisFrame(0), Is.False);
            Assert.That(ConvaiInputSystem.WasMouseButtonPressedThisFrame(2), Is.False);
        }

        [Test]
        public void MouseKeyCodes_ReadTheMatchingMouseButton()
        {
            Mouse mouse = InputSystem.AddDevice<Mouse>();

            Press(mouse.leftButton);
            Assert.That(ConvaiInputSystem.WasKeyPressedThisFrame(KeyCode.Mouse0), Is.True);
            Assert.That(ConvaiInputSystem.IsKeyHeld(KeyCode.Mouse0), Is.True);
            Assert.That(ConvaiInputSystem.IsKeyHeld(KeyCode.Mouse1), Is.False);

            Press(mouse.backButton);
            Assert.That(ConvaiInputSystem.IsKeyHeld(KeyCode.Mouse3), Is.True);
            Assert.That(ConvaiInputSystem.IsKeyHeld(KeyCode.Mouse4), Is.False);
        }

        [Test]
        public void JoystickButton0_ReadsTheGamepadSouthButton()
        {
            Gamepad gamepad = InputSystem.AddDevice<Gamepad>();

            Press(gamepad.buttonSouth);

            Assert.That(ConvaiInputSystem.WasKeyPressedThisFrame(KeyCode.JoystickButton0), Is.True);
            Assert.That(ConvaiInputSystem.IsKeyHeld(KeyCode.JoystickButton0), Is.True);
            Assert.That(ConvaiInputSystem.IsKeyHeld(KeyCode.JoystickButton1), Is.False);
        }

        [Test]
        public void ButtonKeyCodes_WithNoDevice_ReportNothing()
        {
            Assert.That(ConvaiInputSystem.IsKeyHeld(KeyCode.Mouse0), Is.False);
            Assert.That(ConvaiInputSystem.IsKeyHeld(KeyCode.JoystickButton0), Is.False);
        }

        [Test]
        public void SecondFingerTouch_IsReportedAsATouchStart()
        {
            Touchscreen touchscreen = InputSystem.AddDevice<Touchscreen>();

            BeginTouch(1, new Vector2(10, 10));
            BeginTouch(2, new Vector2(50, 50));

            Assert.That(touchscreen.primaryTouch.press.wasPressedThisFrame, Is.False,
                "The primary touch began in an earlier update, so only the second finger is new.");
            Assert.That(ConvaiInputSystem.WasTouchStartedThisFrame(), Is.True);
        }

        [Test]
        public void EveryKeyCode_PollsWithoutThrowing()
        {
            // The Keyboard indexer throws for Key.None, which unmapped codes and the KeyCode.None
            // of a missing push-to-talk binding translate to.
            InputSystem.AddDevice<Keyboard>();

            Assert.DoesNotThrow(() =>
            {
                foreach (KeyCode keyCode in Enum.GetValues(typeof(KeyCode)))
                {
                    ConvaiInputSystem.WasKeyPressedThisFrame(keyCode);
                    ConvaiInputSystem.IsKeyHeld(keyCode);
                }
            });
            Assert.That(ConvaiInputSystem.IsKeyHeld(KeyCode.None), Is.False);
        }

        [Test]
        public void MouseButtonOutsideTheKnownRange_ReportsNoPress()
        {
            Assert.That(ConvaiInputSystem.WasMouseButtonPressedThisFrame(-1), Is.False);
            Assert.That(ConvaiInputSystem.WasMouseButtonPressedThisFrame(3), Is.False);
        }

        [TestCase(KeyCode.Return, Key.Enter)]
        [TestCase(KeyCode.KeypadEnter, Key.NumpadEnter)]
        [TestCase(KeyCode.Alpha1, Key.Digit1)]
        [TestCase(KeyCode.Keypad3, Key.Numpad3)]
        [TestCase(KeyCode.KeypadPlus, Key.NumpadPlus)]
        [TestCase(KeyCode.KeypadPeriod, Key.NumpadPeriod)]
        [TestCase(KeyCode.LeftControl, Key.LeftCtrl)]
        [TestCase(KeyCode.RightControl, Key.RightCtrl)]
        [TestCase(KeyCode.LeftCommand, Key.LeftMeta)]
        [TestCase(KeyCode.RightWindows, Key.RightMeta)]
        [TestCase(KeyCode.BackQuote, Key.Backquote)]
        [TestCase(KeyCode.Numlock, Key.NumLock)]
        [TestCase(KeyCode.Print, Key.PrintScreen)]
        [TestCase(KeyCode.Menu, Key.ContextMenu)]
        [TestCase(KeyCode.F10, Key.F10)]
        [TestCase(KeyCode.Space, Key.Space)]
        [TestCase(KeyCode.A, Key.A)]
        [TestCase(KeyCode.None, Key.None)]
        [TestCase(KeyCode.Mouse0, Key.None)]
        public void KeyCodes_AreTranslatedToTheSamePhysicalKey(KeyCode keyCode, Key expected)
        {
            Assert.That(ConvaiInputSystem.ToInputSystemKey(keyCode), Is.EqualTo(expected));
        }

        [Test]
        public void EveryKeyCode_MapsToNoneOrADefinedKey()
        {
            foreach (KeyCode keyCode in Enum.GetValues(typeof(KeyCode)))
            {
                Key key = ConvaiInputSystem.ToInputSystemKey(keyCode);
                Assert.That(Enum.IsDefined(typeof(Key), key), Is.True,
                    $"{keyCode} maps to {(int)key}, which the Input System Key enum does not define.");
            }
        }

        [Test]
        public void WarmedPollingOfTheConfiguredBackend_AllocatesNothing()
        {
            AddDevices();
            long allocations = MeasureWarmPolling(() => ConvaiInputSystem.WasKeyPressedThisFrame(KeyCode.F15));
            Assert.That(allocations, Is.Zero,
                "Two shipped components poll a key every frame while the player is idle.");
        }

        [Test]
        public void WarmedIdleActivityPolling_AllocatesNothing()
        {
            AddDevices();

            // The same five queries the idle reset driver runs on every frame it is enabled.
            long allocations = MeasureWarmPolling(
                () =>
                {
                    ConvaiInputSystem.WasMouseButtonPressedThisFrame(0);
                    ConvaiInputSystem.WasMouseButtonPressedThisFrame(1);
                    ConvaiInputSystem.WasMouseButtonPressedThisFrame(2);
                    ConvaiInputSystem.WasTouchStartedThisFrame();
                    ConvaiInputSystem.WasAnyKeyPressedThisFrame();
                });

            Assert.That(allocations, Is.Zero);
        }

        private static void AddDevices()
        {
            InputSystem.AddDevice<Keyboard>();
            InputSystem.AddDevice<Mouse>();
            InputSystem.AddDevice<Touchscreen>();
        }

        private static void AssertNothingReported()
        {
            Assert.DoesNotThrow(() =>
            {
                Assert.That(ConvaiInputSystem.WasKeyPressedThisFrame(KeyCode.F15), Is.False);
                Assert.That(ConvaiInputSystem.IsKeyHeld(KeyCode.F15), Is.False);
                Assert.That(ConvaiInputSystem.WasAnyKeyPressedThisFrame(), Is.False);
                Assert.That(ConvaiInputSystem.WasMouseButtonPressedThisFrame(0), Is.False);
                Assert.That(ConvaiInputSystem.WasMouseButtonPressedThisFrame(1), Is.False);
                Assert.That(ConvaiInputSystem.WasMouseButtonPressedThisFrame(2), Is.False);
                Assert.That(ConvaiInputSystem.WasTouchStartedThisFrame(), Is.False);
            });
        }

        private static long MeasureWarmPolling(Action poll)
        {
            for (int i = 0; i < 1000; i++) poll();
            return AllocationCounter.Measure(() =>
            {
                for (int i = 0; i < 100; i++) poll();
            });
        }
    }
}
