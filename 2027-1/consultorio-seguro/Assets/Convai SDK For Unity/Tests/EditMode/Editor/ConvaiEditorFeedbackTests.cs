using System;
using Convai.Editor.UI;
using NUnit.Framework;
using UnityEditor;

namespace Convai.Tests.EditMode.Editor
{
    public class ConvaiEditorFeedbackTests
    {
        private sealed class RecordingSink : IConvaiEditorFeedbackSink
        {
            internal bool Answer;
            internal int Choice;
            internal string[] Dialog;
            internal Action Deferred;
            internal (EditorWindow Window, string Message, double Seconds) Notification;

            public bool Confirm(string title, string message, string confirmLabel, string cancelLabel)
            {
                Dialog = new[] { title, message, confirmLabel, cancelLabel };
                return Answer;
            }

            public int Choose(string title, string message, string firstLabel, string secondLabel, string cancelLabel)
            {
                Dialog = new[] { title, message, firstLabel, secondLabel, cancelLabel };
                return Choice;
            }

            public void Report(string title, string message) => Dialog = new[] { title, message };

            public void Toast(EditorWindow window, string message, double seconds) =>
                Notification = (window, message, seconds);

            public void Defer(Action action) => Deferred = action;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void Confirm_PassesLabelsAndReturnsAnswer(bool answer)
        {
            var sink = new RecordingSink { Answer = answer };
            using var scope = ConvaiEditorFeedback.Use(sink);
            Assert.That(ConvaiEditorFeedback.Confirm("Enable?", "Details", "Enable", "Not Now"), Is.EqualTo(answer));
            Assert.That(sink.Dialog, Is.EqualTo(new[] { "Enable?", "Details", "Enable", "Not Now" }));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ConfirmThen_AsksLaterAndRunsActionOnlyOnConfirmation(bool answer)
        {
            var sink = new RecordingSink { Answer = answer };
            using var scope = ConvaiEditorFeedback.Use(sink);
            int calls = 0;
            ConvaiEditorFeedback.ConfirmThen("Clear?", "Details", "Clear", () => calls++);

            Assert.That(sink.Dialog, Is.Null);
            Assert.That(calls, Is.Zero);
            Assert.That(sink.Deferred, Is.Not.Null);
            sink.Deferred();
            Assert.That(sink.Dialog, Is.EqualTo(new[] { "Clear?", "Details", "Clear", "Cancel" }));
            Assert.That(calls, Is.EqualTo(answer ? 1 : 0));
        }

        [TestCase(-1)]
        [TestCase(0)]
        [TestCase(1)]
        public void Choose_PreservesChoiceAndLabelOrder(int choice)
        {
            var sink = new RecordingSink { Choice = choice };
            using var scope = ConvaiEditorFeedback.Use(sink);
            Assert.That(ConvaiEditorFeedback.Choose("Import?", "Details", "Merge", "Replace"), Is.EqualTo(choice));
            Assert.That(sink.Dialog, Is.EqualTo(new[] { "Import?", "Details", "Merge", "Replace", "Cancel" }));
        }

        [TestCase(-1)]
        [TestCase(0)]
        [TestCase(1)]
        public void ChooseThen_AsksLaterAndHandsBackTheAnswer(int choice)
        {
            var sink = new RecordingSink { Choice = choice };
            using var scope = ConvaiEditorFeedback.Use(sink);
            int? answered = null;

            ConvaiEditorFeedback.ChooseThen("Change?", "Details", "Rebuild", "Keep", answer => answered = answer);

            Assert.That(sink.Dialog, Is.Null);
            Assert.That(answered, Is.Null);
            sink.Deferred();
            Assert.That(sink.Dialog, Is.EqualTo(new[] { "Change?", "Details", "Rebuild", "Keep", "Cancel" }));
            Assert.That(answered, Is.EqualTo(choice));
        }

        [Test]
        public void Toast_PrefersHoveredWindowThenFocusThenConsoleFallback()
        {
            var hovered = new object();
            var focused = new object();
            Assert.That(ConvaiEditorFeedback.ResolveToastWindow(hovered, focused), Is.SameAs(hovered));
            Assert.That(ConvaiEditorFeedback.ResolveToastWindow(null, focused), Is.SameAs(focused));
            Assert.That(ConvaiEditorFeedback.ResolveToastWindow<object>(null, null), Is.Null);
        }

        [Test]
        public void Toast_WithSeconds_ShowsForThatLong_AndForTheDefaultOtherwise()
        {
            var sink = new RecordingSink();
            using var scope = ConvaiEditorFeedback.Use(sink);

            ConvaiEditorFeedback.Toast(null, "Long", 3d);
            Assert.That(sink.Notification.Seconds, Is.EqualTo(3d));

            ConvaiEditorFeedback.Toast(null, "Short");
            Assert.That(sink.Notification.Seconds, Is.EqualTo(ConvaiEditorFeedback.ToastSeconds));
        }

        [Test]
        public void DisposingOverride_RoutesSubsequentFeedbackToPreviousSink()
        {
            var outer = new RecordingSink();
            var inner = new RecordingSink();
            using var scope = ConvaiEditorFeedback.Use(outer);
            using (ConvaiEditorFeedback.Use(inner))
            {
                ConvaiEditorFeedback.ReportLater("Import Failed", "Details");
                Assert.That(inner.Dialog, Is.Null);
                inner.Deferred();
                Assert.That(inner.Dialog, Is.EqualTo(new[] { "Import Failed", "Details" }));
            }

            ConvaiEditorFeedback.Toast(null, "Copied");
            Assert.That(outer.Notification.Message, Is.EqualTo("Copied"));
            Assert.That(outer.Notification.Seconds, Is.EqualTo(1.5d));
            Assert.That(inner.Notification.Message, Is.Null);
        }
    }
}
