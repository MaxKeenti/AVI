using System;
using System.Collections.Generic;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor.UI
{
    /// <summary>Where feedback goes. Unity's dialogs in the Editor; a recording stand-in in tests.</summary>
    internal interface IConvaiEditorFeedbackSink
    {
        bool Confirm(string title, string message, string confirmLabel, string cancelLabel);
        /// <summary>0 for the first choice, 1 for the second, -1 for cancel.</summary>
        int Choose(string title, string message, string firstLabel, string secondLabel, string cancelLabel);
        void Report(string title, string message);
        void Toast(EditorWindow window, string message, double seconds);
        void Defer(Action action);
    }

    /// <summary>
    ///     The one way the editor UI answers a click: ask before doing something, report an outcome,
    ///     or show a short note. Every dialog and notification in the SDK goes through here, so they
    ///     are worded alike and none is opened from inside a layout group by accident.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Which call.</b> A dialog opened while IMGUI has a layout group open corrupts the
    ///         group stack, so from a button inside an inspector or a window body use
    ///         <see cref="ConfirmThen" />, <see cref="ChooseThen" /> or <see cref="ReportLater" />,
    ///         which wait for the pass to end. The synchronous forms are for menu items, context
    ///         menus and callbacks that are already deferred.
    ///     </para>
    ///     <para>
    ///         <b>Wording.</b> A confirmation's title names the action as a question in Title Case
    ///         ("Delete Selected Actions?"). Its confirm button is the verb ("Delete", "Reset",
    ///         "Replace", "Apply"), never "Yes" or "OK". Its cancel button is "Cancel"; another
    ///         label is for consent and first-run prompts only ("Not Now"). A report's title names
    ///         the outcome in Title Case ("Import Failed"). No glyphs in titles, and no "Convai"
    ///         prefix unless the subject is the SDK itself.
    ///     </para>
    ///     <para>
    ///         <b>Dialog or toast.</b> "Copied" and other harmless successes are toasts. A dialog is
    ///         for an outcome the user must act on or must not miss.
    ///     </para>
    /// </remarks>
    internal static class ConvaiEditorFeedback
    {
        internal const string Cancel = "Cancel";
        internal const string Ok = "OK";
        internal const double ToastSeconds = 1.5d;

        private static IConvaiEditorFeedbackSink _sink = new UnitySink();

        /// <summary>Ask from a menu or deferred callback, outside any layout group.</summary>
        internal static bool Confirm(string title, string message, string confirmLabel, string cancelLabel = Cancel) =>
            _sink.Confirm(title, message, confirmLabel, cancelLabel);

        /// <summary>Ask after the current GUI pass and run the action on confirmation.</summary>
        internal static void ConfirmThen(string title, string message, string confirmLabel, Action onConfirmed,
            string cancelLabel = Cancel)
        {
            IConvaiEditorFeedbackSink sink = _sink;
            sink.Defer(() =>
            {
                if (sink.Confirm(title, message, confirmLabel, cancelLabel))
                    onConfirmed();
            });
        }

        /// <summary>Synchronously returns 0 for the first choice, 1 for the second, or -1 for cancel.</summary>
        internal static int Choose(string title, string message, string firstLabel, string secondLabel,
            string cancelLabel = Cancel) => _sink.Choose(title, message, firstLabel, secondLabel, cancelLabel);

        /// <summary>
        ///     Asks after the current GUI pass and hands the answer to <paramref name="onChosen" />:
        ///     0 for the first choice, 1 for the second, -1 for cancel.
        /// </summary>
        internal static void ChooseThen(string title, string message, string firstLabel, string secondLabel,
            Action<int> onChosen, string cancelLabel = Cancel)
        {
            IConvaiEditorFeedbackSink sink = _sink;
            sink.Defer(() => onChosen(sink.Choose(title, message, firstLabel, secondLabel, cancelLabel)));
        }

        /// <summary>Show an outcome synchronously with one OK button.</summary>
        internal static void Report(string title, string message) => _sink.Report(title, message);

        /// <summary>Report after the current GUI pass.</summary>
        internal static void ReportLater(string title, string message)
        {
            IConvaiEditorFeedbackSink sink = _sink;
            sink.Defer(() => sink.Report(title, message));
        }

        /// <summary>A short, self-dismissing note on <paramref name="window" />.</summary>
        internal static void Toast(EditorWindow window, string message) => _sink.Toast(window, message, ToastSeconds);

        /// <summary>
        ///     <see cref="Toast(EditorWindow, string)" /> shown for <paramref name="seconds" />, for a
        ///     message too long to read in the default time.
        /// </summary>
        internal static void Toast(EditorWindow window, string message, double seconds) =>
            _sink.Toast(window, message, seconds);

        /// <summary>
        ///     A toast for a caller that has no window, such as an inspector: the window under the
        ///     mouse, else the focused one, else the Console, so the outcome is never lost.
        /// </summary>
        internal static void Toast(string message) =>
            Toast(ResolveToastWindow(EditorWindow.mouseOverWindow, EditorWindow.focusedWindow), message);

        internal static T ResolveToastWindow<T>(T mouseOverWindow, T focusedWindow) where T : class =>
            mouseOverWindow ?? focusedWindow;

        /// <summary>Replace the sink until the returned handle is disposed.</summary>
        internal static IDisposable Use(IConvaiEditorFeedbackSink sink)
        {
            var scope = new SinkScope(_sink);
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            return scope;
        }

        private sealed class SinkScope : IDisposable
        {
            private IConvaiEditorFeedbackSink _previous;

            internal SinkScope(IConvaiEditorFeedbackSink previous) => _previous = previous;

            public void Dispose()
            {
                if (_previous == null) return;
                _sink = _previous;
                _previous = null;
            }
        }

        private sealed class UnitySink : IConvaiEditorFeedbackSink
        {
            private readonly HashSet<string> _warnedLabels = new();

            public bool Confirm(string title, string message, string confirmLabel, string cancelLabel)
            {
                if ((confirmLabel == "Yes" || confirmLabel == Ok) && _warnedLabels.Add(confirmLabel))
                    ConvaiLogger.Warning($"Use an action verb for the confirm button in '{title}' instead of '{confirmLabel}'.",
                        LogCategory.Editor);

                return EditorUtility.DisplayDialog(title, message, confirmLabel, cancelLabel);
            }

            public int Choose(string title, string message, string firstLabel, string secondLabel, string cancelLabel)
            {
                int answer = EditorUtility.DisplayDialogComplex(title, message, firstLabel, cancelLabel, secondLabel);
                return answer switch { 0 => 0, 2 => 1, _ => -1 };
            }

            public void Report(string title, string message) => EditorUtility.DisplayDialog(title, message, Ok);

            public void Toast(EditorWindow window, string message, double seconds)
            {
                if (window != null)
                    window.ShowNotification(new GUIContent(message), seconds);
                else
                    ConvaiLogger.Info(message, LogCategory.Editor);
            }

            public void Defer(Action action) => EditorApplication.delayCall += () => action();
        }
    }
}
