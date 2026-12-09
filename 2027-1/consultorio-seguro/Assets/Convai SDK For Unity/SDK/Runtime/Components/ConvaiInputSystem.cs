using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.Utilities;

namespace Convai.Runtime.Components
{
    /// <summary>
    ///     The SDK's single answer to "was this pressed?", read from the Input System.
    /// </summary>
    /// <remarks>
    ///     Devices are read directly through <see cref="Keyboard.current" />,
    ///     <see cref="Mouse.current" />, <see cref="Gamepad.current" /> and
    ///     <see cref="Touchscreen.current" />. A missing device reports nothing rather than
    ///     throw. Key translation is cached, so idle polling allocates nothing.
    /// </remarks>
    internal static class ConvaiInputSystem
    {
        private static Key[] s_keyTable;

        /// <summary>Was <paramref name="keyCode" /> pressed down during this frame?</summary>
        internal static bool WasKeyPressedThisFrame(KeyCode keyCode)
        {
            ButtonControl button = GetButtonControl(keyCode);
            return button != null && button.wasPressedThisFrame;
        }

        /// <summary>Is <paramref name="keyCode" /> held down right now?</summary>
        internal static bool IsKeyHeld(KeyCode keyCode)
        {
            ButtonControl button = GetButtonControl(keyCode);
            return button != null && button.isPressed;
        }

        /// <summary>Was any key pressed down during this frame?</summary>
        internal static bool WasAnyKeyPressedThisFrame()
        {
            Keyboard keyboard = Keyboard.current;
            return keyboard != null && keyboard.anyKey.wasPressedThisFrame;
        }

        /// <summary>Was mouse button <paramref name="button" /> (0 left, 1 right, 2 middle) pressed this frame?</summary>
        internal static bool WasMouseButtonPressedThisFrame(int button)
        {
            if (button < 0 || button > 2) return false;

            Mouse mouse = Mouse.current;
            if (mouse == null) return false;

            ButtonControl control = button switch
            {
                0 => mouse.leftButton,
                1 => mouse.rightButton,
                _ => mouse.middleButton
            };
            return control.wasPressedThisFrame;
        }

        /// <summary>Did a touch, by any finger, begin during this frame?</summary>
        internal static bool WasTouchStartedThisFrame()
        {
            Touchscreen touchscreen = Touchscreen.current;
            if (touchscreen == null) return false;

            ReadOnlyArray<TouchControl> touches = touchscreen.touches;
            for (int i = 0; i < touches.Count; i++)
            {
                if (touches[i].press.wasPressedThisFrame) return true;
            }

            return false;
        }

        /// <summary>
        ///     Translates a <see cref="KeyCode" /> to the Input System <see cref="Key" /> for the
        ///     same physical key, or <see cref="Key.None" /> when the Input System has no such key.
        /// </summary>
        internal static Key ToInputSystemKey(KeyCode keyCode)
        {
            Key[] table = s_keyTable ??= BuildKeyTable();
            int index = (int)keyCode;
            return index >= 0 && index < table.Length ? table[index] : Key.None;
        }

        /// <remarks>
        ///     Mouse0-4 and JoystickButton0-3 name mouse and gamepad buttons rather than keys.
        ///     The joystick buttons follow the legacy Input Manager's Xbox-style order: A, B, X, Y.
        /// </remarks>
        private static ButtonControl GetButtonControl(KeyCode keyCode)
        {
            switch (keyCode)
            {
                case KeyCode.Mouse0: return Mouse.current?.leftButton;
                case KeyCode.Mouse1: return Mouse.current?.rightButton;
                case KeyCode.Mouse2: return Mouse.current?.middleButton;
                case KeyCode.Mouse3: return Mouse.current?.backButton;
                case KeyCode.Mouse4: return Mouse.current?.forwardButton;
                case KeyCode.JoystickButton0: return Gamepad.current?.buttonSouth;
                case KeyCode.JoystickButton1: return Gamepad.current?.buttonEast;
                case KeyCode.JoystickButton2: return Gamepad.current?.buttonWest;
                case KeyCode.JoystickButton3: return Gamepad.current?.buttonNorth;
            }

            Keyboard keyboard = Keyboard.current;
            if (keyboard == null) return null;

            // The Keyboard indexer throws for Key.None, which is what unmapped codes and the
            // KeyCode.None of a missing push-to-talk binding translate to.
            Key key = ToInputSystemKey(keyCode);
            return key == Key.None ? null : keyboard[key];
        }

        private static Key[] BuildKeyTable()
        {
            var keyCodes = (KeyCode[])Enum.GetValues(typeof(KeyCode));
            int max = 0;
            foreach (KeyCode keyCode in keyCodes) max = Math.Max(max, (int)keyCode);

            // Indexer assignment, because KeyCode has aliases (LeftApple and LeftCommand) that
            // share one value.
            var table = new Key[max + 1];
            foreach (KeyCode keyCode in keyCodes) table[(int)keyCode] = TranslateKey(keyCode);

            return table;
        }

        /// <remarks>
        ///     The two enumerations disagree on more than the digits: keypad keys are "Numpad", the
        ///     modifiers are abbreviated, and the platform command keys collapse onto one "Meta"
        ///     key. Every other key shares its name.
        /// </remarks>
        private static Key TranslateKey(KeyCode keyCode)
        {
            switch (keyCode)
            {
                case KeyCode.Alpha0: return Key.Digit0;
                case KeyCode.Alpha1: return Key.Digit1;
                case KeyCode.Alpha2: return Key.Digit2;
                case KeyCode.Alpha3: return Key.Digit3;
                case KeyCode.Alpha4: return Key.Digit4;
                case KeyCode.Alpha5: return Key.Digit5;
                case KeyCode.Alpha6: return Key.Digit6;
                case KeyCode.Alpha7: return Key.Digit7;
                case KeyCode.Alpha8: return Key.Digit8;
                case KeyCode.Alpha9: return Key.Digit9;
                case KeyCode.Keypad0: return Key.Numpad0;
                case KeyCode.Keypad1: return Key.Numpad1;
                case KeyCode.Keypad2: return Key.Numpad2;
                case KeyCode.Keypad3: return Key.Numpad3;
                case KeyCode.Keypad4: return Key.Numpad4;
                case KeyCode.Keypad5: return Key.Numpad5;
                case KeyCode.Keypad6: return Key.Numpad6;
                case KeyCode.Keypad7: return Key.Numpad7;
                case KeyCode.Keypad8: return Key.Numpad8;
                case KeyCode.Keypad9: return Key.Numpad9;
                case KeyCode.KeypadDivide: return Key.NumpadDivide;
                case KeyCode.KeypadMultiply: return Key.NumpadMultiply;
                case KeyCode.KeypadMinus: return Key.NumpadMinus;
                case KeyCode.KeypadPlus: return Key.NumpadPlus;
                case KeyCode.KeypadPeriod: return Key.NumpadPeriod;
                case KeyCode.KeypadEquals: return Key.NumpadEquals;
                case KeyCode.KeypadEnter: return Key.NumpadEnter;
                case KeyCode.LeftControl: return Key.LeftCtrl;
                case KeyCode.RightControl: return Key.RightCtrl;
                case KeyCode.LeftCommand: return Key.LeftMeta;
                case KeyCode.RightCommand: return Key.RightMeta;
                case KeyCode.LeftWindows: return Key.LeftMeta;
                case KeyCode.RightWindows: return Key.RightMeta;
                case KeyCode.Return: return Key.Enter;
                case KeyCode.BackQuote: return Key.Backquote;
                case KeyCode.Numlock: return Key.NumLock;
                case KeyCode.Print: return Key.PrintScreen;
                case KeyCode.Menu: return Key.ContextMenu;
                default:
                    return Enum.TryParse(keyCode.ToString(), out Key key) ? key : Key.None;
            }
        }
    }
}
