using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Convai.Domain.Models;
using Convai.Runtime.UI.Transcript;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Convai.Tests.PlayMode.Presentation
{
    /// <summary>
    ///     Chat row lifecycle and following streamed messages through the shipped layout.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <see cref="ChatTranscriptUI" /> takes rows off screen into a small pool and destroys those
    ///         beyond it with <see cref="Object.Destroy" />, which defers destruction to the end of the frame
    ///         instead of tearing objects out from under a layout pass that is still running. Unity refuses
    ///         that call outside Play mode, so Play mode is where the clear path can be proven in full.
    ///     </para>
    ///     <para>
    ///         The view is driven through its private display seam rather than through a live
    ///         <c>ConvaiManager</c> subscription: this suite checks rendered rows and scrolling,
    ///         and a real transport would add a second failure source to every assertion here.
    ///         The host stays inactive for the same reason — its <c>Update</c> loop and manager lookup
    ///         have nothing to do with the claim under test.
    ///     </para>
    /// </remarks>
    public sealed class ChatTranscriptUIPlayModeTests
    {
        private readonly List<GameObject> _createdObjects = new();
        private RectTransform _container;
        private ChatTranscriptUI _ui;

        [SetUp]
        public void SetUp()
        {
            _container = Track(new GameObject("ChatContainer", typeof(RectTransform)))
                .GetComponent<RectTransform>();

            GameObject prefab = Track(new GameObject("PlayerMessagePrefab"));
            prefab.SetActive(false);

            GameObject host = Track(new GameObject(nameof(ChatTranscriptUIPlayModeTests)));
            host.SetActive(false);
            _ui = host.AddComponent<ChatTranscriptUI>();

            SetField(_ui, "chatContainer", _container);
            SetField(_ui, "playerMessagePrefab", prefab);
            SetField(_ui, "characterMessagePrefab", prefab);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in _createdObjects)
                if (go != null)
                    Object.DestroyImmediate(go);
            _createdObjects.Clear();
        }

        [UnityTest]
        public IEnumerator ClearAll_RemovesTheRenderedRowsFromTheContainer()
        {
            DisplayEntry(CreateEntry("turn-1", "hello", 1));
            Assert.That(RenderedRowCount(), Is.EqualTo(1), "A final entry must render a row to begin with.");

            _ui.ClearAll();
            yield return null;

            Assert.That(
                RenderedRowCount(),
                Is.Zero,
                "Clearing the transcript must take the rows it rendered off screen, not just forget them.");
        }

        [UnityTest]
        public IEnumerator ClearAll_KeepsTheClearedEntryFromReappearingWhenItIsCorrected()
        {
            DisplayEntry(CreateEntry("turn-1", "helo", 1));
            _ui.ClearAll();
            yield return null;

            DisplayEntry(CreateEntry("turn-1", "hello", 2));

            Assert.That(
                RenderedRowCount(),
                Is.Zero,
                "A revision of a locally cleared entry must not bring that entry back on screen.");
            Assert.That(
                (Dictionary<string, GameObject>)GetField(_ui, "_messageRowsByEntryId"),
                Is.Empty,
                "A cleared entry must not be tracked as rendered.");
            CollectionAssert.Contains(
                (HashSet<string>)GetField(_ui, "_locallyHiddenEntryIds"),
                "turn-1",
                "Clearing is a local hide, so the cleared entry must stay on the hidden list.");
        }

        [UnityTest]
        public IEnumerator RemovedAndReset_TakeTheRowsTheyNameOffScreen()
        {
            DisplayEntry(CreateEntry("turn-1", "hello", 1));
            DisplayEntry(CreateEntry("turn-2", "there", 1));

            DisplayBatch(new TranscriptChange(
                TranscriptChangeKind.Removed, null, "turn-1", 2, TranscriptChangeOrigin.Live));
            yield return null;
            Assert.That(RenderedRowCount(), Is.EqualTo(1), "Removed must take only that entry's row off screen.");

            DisplayBatch(new TranscriptChange(
                TranscriptChangeKind.Reset, null, null, 3, TranscriptChangeOrigin.Live, TranscriptResetReason.Cleared));
            yield return null;
            Assert.That(RenderedRowCount(), Is.Zero, "Reset must clear every rendered row.");
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator ShippedChat_FollowsGrowingCharacterRows_AndPreservesScrollback()
        {
            ScrollRect scroll = CreateShippedChatLayout();
            yield return null;

            for (int turn = 0; turn < 6; turn++)
            {
                string text = string.Empty;
                for (int revision = 1; revision <= 4; revision++)
                {
                    text += "A synthetic character line that wraps as the reply grows. ";
                    DisplayEntry(CreateEntry("character-" + turn, text, revision,
                        TranscriptSpeakerType.Character, turn));
                    yield return null;
                    yield return null;

                    if (_container.rect.height > scroll.viewport.rect.height)
                        Assert.That(scroll.verticalNormalizedPosition, Is.EqualTo(0f).Within(0.001f),
                            $"The latest text must stay visible after turn {turn}, revision {revision} settles.");
                }
            }

            Assert.That(_container.rect.height, Is.GreaterThan(scroll.viewport.rect.height),
                "The test must overflow the viewport before checking deliberate scrollback.");
            DisplayEntry(CreateEntry("character-0", new string('x', 500), 5,
                TranscriptSpeakerType.Character, 0));
            DisplayEntry(CreateEntry("character-5", new string('y', 500), 5,
                TranscriptSpeakerType.Character, 5));
            yield return null;
            yield return null;
            Assert.That(scroll.verticalNormalizedPosition, Is.EqualTo(0f).Within(0.001f),
                "Interleaved revisions of earlier and latest replies must share the final layout before scrolling.");

            scroll.verticalNormalizedPosition = 0.75f;
            scroll.StopMovement();
            float readingPosition = _container.anchoredPosition.y;
            DisplayEntry(CreateEntry("while-reading", "A new reply while reading earlier messages.", 1,
                TranscriptSpeakerType.Character, 7));
            yield return null;
            yield return null;

            Assert.That(_container.anchoredPosition.y, Is.EqualTo(readingPosition).Within(1f),
                "New replies must not pull the reader away from earlier messages.");
            Assert.That(scroll.verticalNormalizedPosition, Is.GreaterThan(0.01f));

            scroll.verticalNormalizedPosition = 0f;
            scroll.StopMovement();
            DisplayEntry(CreateEntry("following-again", "Another reply after returning to the latest message.", 1,
                TranscriptSpeakerType.Character, 8));
            yield return null;
            yield return null;

            Assert.That(scroll.verticalNormalizedPosition, Is.EqualTo(0f).Within(0.001f),
                "Returning to the bottom must resume following new replies.");
        }

        private ScrollRect CreateShippedChatLayout()
        {
            GameObject prefab = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(
                SdkTestPaths.AssetRoot + "Prefabs/TranscriptUI/TranscriptUI_Chat.prefab");
            Assert.That(prefab, Is.Not.Null);
            ChatTranscriptUI template = prefab.GetComponent<ChatTranscriptUI>();
            var templateScroll = (ScrollRect)GetField(template, "scrollRect");
            GameObject canvas = Track(new GameObject("Chat layout canvas", typeof(RectTransform), typeof(Canvas)));
            canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            ScrollRect scroll = Object.Instantiate(templateScroll.gameObject, canvas.transform)
                .GetComponent<ScrollRect>();
            var rect = (RectTransform)scroll.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(620f, 260f);
            _container = scroll.content;
            SetField(_ui, "chatContainer", _container);
            SetField(_ui, "scrollRect", scroll);
            SetField(_ui, "playerMessagePrefab", GetField(template, "playerMessagePrefab"));
            SetField(_ui, "characterMessagePrefab", GetField(template, "characterMessagePrefab"));
            canvas.AddComponent<TranscriptReplayDriver>().Present = (Action)typeof(ChatTranscriptUI)
                .GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic)
                .CreateDelegate(typeof(Action), _ui);
            return scroll;
        }
#endif

        /// <summary>Rows shown in the container: not pooled, and not pending destruction.</summary>
        private int RenderedRowCount()
        {
            int count = 0;
            foreach (Transform child in _container)
                if (child != null && child.gameObject.activeSelf)
                    count++;
            return count;
        }

        private static TranscriptEntry CreateEntry(string id, string text, int revision,
            TranscriptSpeakerType speakerType = TranscriptSpeakerType.Player, long order = 1)
        {
            DateTime now = DateTime.UtcNow;
            return new TranscriptEntry(
                id,
                revision,
                order,
                new TranscriptSpeaker(speakerType, "speaker-1", "Speaker"),
                TranscriptEntrySource.ProcessedVoice,
                text,
                true,
                TranscriptOutcome.Completed,
                null,
                TranscriptCompletion.SourceFinal,
                null,
                TranscriptSpokenExtent.Unknown,
                null,
                null,
                TranscriptEntryFlags.None,
                now,
                now);
        }

        private GameObject Track(GameObject gameObject)
        {
            _createdObjects.Add(gameObject);
            return gameObject;
        }

        private void DisplayEntry(TranscriptEntry entry)
        {
            MethodInfo method = typeof(ChatTranscriptUI).GetMethod(
                "DisplayEntry",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, "ChatTranscriptUI must keep a single seam that renders one entry.");
            method.Invoke(_ui, new object[] { entry });
        }

        private void DisplayBatch(TranscriptChange change)
        {
            MethodInfo method = typeof(ChatTranscriptUI).GetMethod(
                "DisplayBatch",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, "ChatTranscriptUI must render change batches through one seam.");
            method.Invoke(_ui, new object[]
            {
                new TranscriptChangeBatch(TranscriptTimeline.Empty, new[] { change }, change.Version)
            });
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"Expected a serialized field named '{name}'.");
            field.SetValue(target, value);
        }

        private static object GetField(object target, string name)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"Expected a field named '{name}'.");
            return field.GetValue(target);
        }
    }
}
