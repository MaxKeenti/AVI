using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using Convai.CoreApi;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Runtime.Components;
using Convai.Runtime.Core.Composition;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Facades;
using Convai.Runtime.Room;
using Convai.Runtime.Transcripts;
using Convai.Runtime.UI.Transcript;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Presentation
{
    public class ChatTranscriptUITests
    {
        private readonly List<GameObject> _createdObjects = new();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject go in _createdObjects)
                if (go != null)
                    Object.DestroyImmediate(go);
        }

        [Test]
        public void EntryCorrectionReusesExistingBubble()
        {
            ChatTranscriptUI ui = Track(new GameObject("ChatTranscriptUI")).AddComponent<ChatTranscriptUI>();
            RectTransform container = Track(new GameObject("ChatContainer", typeof(RectTransform)))
                .GetComponent<RectTransform>();
            GameObject prefab = Track(new GameObject("PlayerMessagePrefab"));
            prefab.SetActive(false);
            SetField(ui, "chatContainer", container);
            SetField(ui, "playerMessagePrefab", prefab);
            SetField(ui, "characterMessagePrefab", prefab);

            InvokeDisplayEntry(ui, CreateEntry("turn-1", "helo", 1));
            InvokeDisplayEntry(ui, CreateEntry("turn-1", "hello", 2));

            Assert.AreEqual(1, container.childCount);
        }

        [Test]
        public void DisplayEntry_MarksScrollPending_LateUpdateRunsItOncePerFrame()
        {
            ChatTranscriptUI ui = Track(new GameObject("ChatTranscriptUI")).AddComponent<ChatTranscriptUI>();
            RectTransform container = Track(new GameObject("ChatContainer", typeof(RectTransform)))
                .GetComponent<RectTransform>();
            GameObject prefab = Track(new GameObject("PlayerMessagePrefab"));
            prefab.SetActive(false);
            SetField(ui, "chatContainer", container);
            SetField(ui, "playerMessagePrefab", prefab);
            SetField(ui, "characterMessagePrefab", prefab);

            InvokeDisplayEntry(ui, CreateEntry("turn-1", "hello", 1));
            InvokeDisplayEntry(ui, CreateEntry("turn-2", "there", 1));
            InvokeDisplayEntry(ui, CreateEntry("turn-3", "friend", 1));

            Assert.IsTrue(
                GetField<bool>(ui, "_scrollToBottomPending"),
                "Several entry changes in the same frame must leave a single pending scroll, not run one rebuild " +
                "per change.");

            InvokeLateUpdate(ui);

            Assert.IsFalse(
                GetField<bool>(ui, "_scrollToBottomPending"),
                "LateUpdate must consume the pending scroll exactly once per frame.");
        }

        [Test]
        public void MessageBubble_TrimsWhitespaceAndShowsPlainText_ButTheEntryKeepsItVerbatim()
        {
            ChatTranscriptUI ui = Track(new GameObject("ChatTranscriptUI")).AddComponent<ChatTranscriptUI>();
            RectTransform container = Track(new GameObject("ChatContainer", typeof(RectTransform)))
                .GetComponent<RectTransform>();
            GameObject prefab = Track(new GameObject("MessagePrefab", typeof(RectTransform)));
            prefab.SetActive(false);
            ChatMessageBubble bubble = prefab.AddComponent<ChatMessageBubble>();
            GameObject messageGo = Track(new GameObject("Message", typeof(RectTransform)));
            messageGo.transform.SetParent(prefab.transform);
            TextMeshProUGUI messageUI = messageGo.AddComponent<TextMeshProUGUI>();
            GameObject senderGo = Track(new GameObject("Sender", typeof(RectTransform)));
            senderGo.transform.SetParent(prefab.transform);
            TextMeshProUGUI senderUI = senderGo.AddComponent<TextMeshProUGUI>();
            SetField(bubble, "messageUI", messageUI);
            SetField(bubble, "senderUI", senderUI);
            SetField(ui, "chatContainer", container);
            SetField(ui, "playerMessagePrefab", prefab);
            SetField(ui, "characterMessagePrefab", prefab);

            TranscriptEntry entry = CreateEntry("turn-1", "Hello there.\n", 1);
            InvokeDisplayEntry(ui, entry);

            ChatMessageBubble renderedBubble = container.GetComponentInChildren<ChatMessageBubble>();
            Assert.IsNotNull(renderedBubble);
            Assert.AreEqual(
                "Hello there.",
                GetField<TextMeshProUGUI>(renderedBubble, "messageUI").text,
                "The TMP label must trim a trailing delta newline.");
            Assert.IsFalse(
                GetField<TextMeshProUGUI>(renderedBubble, "messageUI").richText,
                "Transcript text is plain text; markup in it must not be interpreted.");
            Assert.AreEqual(
                "Hello there.\n",
                entry.Text,
                "Trimming happens only where the UI assigns the label; the entry stays verbatim.");
        }

        [Test]
        public void ChatMessageBubble_AppendMessage_AppendsToUntrimmedStoredText()
        {
            GameObject bubbleGo = Track(new GameObject("MessageBubble", typeof(RectTransform)));
            ChatMessageBubble bubble = bubbleGo.AddComponent<ChatMessageBubble>();
            GameObject messageGo = Track(new GameObject("Message", typeof(RectTransform)));
            messageGo.transform.SetParent(bubbleGo.transform);
            TextMeshProUGUI messageUI = messageGo.AddComponent<TextMeshProUGUI>();
            GameObject senderGo = Track(new GameObject("Sender", typeof(RectTransform)));
            senderGo.transform.SetParent(bubbleGo.transform);
            TextMeshProUGUI senderUI = senderGo.AddComponent<TextMeshProUGUI>();
            SetField(bubble, "messageUI", messageUI);
            SetField(bubble, "senderUI", senderUI);

            bubble.SetMessage("Hello ");
            bubble.AppendMessage("world");

            Assert.AreEqual(
                "Hello world",
                messageUI.text,
                "AppendMessage must append to the untrimmed stored text, not the already-trimmed label.");
        }

        [Test]
        public void RemovedEntryRow_IsPooledAndReusedForTheNextEntry()
        {
            ChatTranscriptUI ui = Track(new GameObject("ChatTranscriptUI")).AddComponent<ChatTranscriptUI>();
            RectTransform container = Track(new GameObject("ChatContainer", typeof(RectTransform)))
                .GetComponent<RectTransform>();
            GameObject prefab = Track(new GameObject("PlayerMessagePrefab"));
            prefab.SetActive(false);
            SetField(ui, "chatContainer", container);
            SetField(ui, "playerMessagePrefab", prefab);
            SetField(ui, "characterMessagePrefab", prefab);

            InvokeDisplayEntry(ui, CreateEntry("turn-1", "hello", 1));
            GameObject row = container.GetChild(0).gameObject;
            InvokeDisplayBatch(ui, new TranscriptChange(
                TranscriptChangeKind.Removed, null, "turn-1", 2, TranscriptChangeOrigin.Live));
            Assert.IsFalse(row.activeSelf, "A removed entry's row leaves the chat into the pool.");

            InvokeDisplayEntry(ui, CreateEntry("turn-2", "there", 1));

            Assert.AreEqual(1, container.childCount, "The next entry reuses the pooled row instead of a new one.");
            Assert.IsTrue(row.activeSelf);
        }

        // Removal and clearing are proven in Convai.Tests.PlayMode.Presentation.ChatTranscriptUIPlayModeTests,
        // where rows beyond the pool are destroyed with Object.Destroy, which Unity refuses outside Play mode.

        [Test]
        public void Reenabled_ReleasesTheRowsOfEntriesClearedWhileDisabled()
        {
            var hub = new EventHub(new ImmediateUnityScheduler());
            using var engine = new RoomTranscriptEngine(hub);
            using var transcripts = new ConvaiTranscripts(engine);
            ChatTranscriptUI ui = CreateTextRowUI(out RectTransform container);
            InvokeBind(ui, transcripts);
            hub.Publish(Typed("before the clear", "typed-1"));
            Assert.That(ShownRowTexts(container), Is.EqualTo(new[] { "before the clear" }));

            Invoke(ui, "OnDisable");
            transcripts.ClearHistory();
            hub.Publish(Typed("after the clear", "typed-2"));
            InvokeBind(ui, transcripts);

            Assert.That(ShownRowTexts(container), Is.EqualTo(new[] { "after the clear" }),
                "A row for an entry the history no longer has must not come back with the chat.");
        }

        [Test]
        public void BoundToAnotherManagersHistory_ShowsOnlyThatHistory()
        {
            var firstHub = new EventHub(new ImmediateUnityScheduler());
            var secondHub = new EventHub(new ImmediateUnityScheduler());
            using var firstEngine = new RoomTranscriptEngine(firstHub);
            using var secondEngine = new RoomTranscriptEngine(secondHub);
            using var first = new ConvaiTranscripts(firstEngine);
            using var second = new ConvaiTranscripts(secondEngine);
            firstHub.Publish(Typed("old room", "typed-old"));
            secondHub.Publish(Typed("new room", "typed-new"));
            ChatTranscriptUI ui = CreateTextRowUI(out RectTransform container);

            InvokeBind(ui, first);
            InvokeBind(ui, second);

            Assert.That(ShownRowTexts(container), Is.EqualTo(new[] { "new room" }));
        }

        // The player's voice entry takes its place when they start speaking but has text only once recognition
        // returns; a reply that started meanwhile shows first and must not stay above it.
        [Test]
        public void ARowThatGetsTextLate_IsPlacedByEntryOrder()
        {
            ChatTranscriptUI ui = CreateTextRowUI(out RectTransform container);

            InvokeDisplayEntry(ui, CreateEntry("reply-1", "the reply", 1, 2));
            InvokeDisplayEntry(ui, CreateEntry("voice-1", "the question", 1, 1));
            InvokeDisplayEntry(ui, CreateEntry("reply-2", "the next reply", 1, 3));

            Assert.That(ShownRowTexts(container),
                Is.EqualTo(new[] { "the question", "the reply", "the next reply" }));
        }

        [Test]
        public void InAGroupConversation_TheFieldClosesAndPromptsForPushToTalk()
        {
            ChatTranscriptUI ui = Track(new GameObject("ChatTranscriptUI")).AddComponent<ChatTranscriptUI>();
            TMP_InputField field = CreateInputField(out TextMeshProUGUI placeholder);
            SetField(ui, "chatInputField", field);
            bool groupConversation = true;
            SetField(ui, "_isGroupConversation", (Func<bool>)(() => groupConversation));

            Invoke(ui, "RefreshInputState", ConvaiConversationAvailability.Ready, null);

            Assert.IsFalse(field.interactable, "Typed text goes nowhere in a group conversation.");
            Assert.AreEqual("Use push-to-talk to speak", placeholder.text);

            groupConversation = false;
            Invoke(ui, "RefreshInputState", ConvaiConversationAvailability.Ready, null);

            Assert.IsTrue(field.interactable, "A ready classic conversation accepts typed text again.");
            Assert.AreNotEqual("Use push-to-talk to speak", placeholder.text,
                "Once the group conversation ends the prompt describes the classic conversation again.");
        }

        [Test]
        public void InAGroupConversation_SubmittedTextIsRefusedWithAReason()
        {
            ChatTranscriptUI ui = Track(new GameObject("ChatTranscriptUI")).AddComponent<ChatTranscriptUI>();
            TMP_InputField field = CreateInputField(out _);
            TextMeshProUGUI notice = Track(new GameObject("Notice", typeof(RectTransform)))
                .AddComponent<TextMeshProUGUI>();
            ConvaiPlayer player = Track(new GameObject("Player")).AddComponent<ConvaiPlayer>();
            ConvaiRoomManager room = Track(new GameObject("Room")).AddComponent<ConvaiRoomManager>();
            player.InjectDependencies(new ConvaiPlayerDependencies(sendText: room.TrySendText));
            var sent = new List<string>();
            player.OnTextMessageSent += sent.Add;
            SetField(ui, "chatInputField", field);
            SetField(ui, "_noticeText", notice);
            ConvaiManager manager = ManagerWithPlayer(player);
            SetField(manager, "_roomManager", room);
            SetField(ui, "_manager", manager);
            room.ConnectionRuntime.ActiveGroupConversationRequest = new GroupConversationConnectRequest();

            Invoke(ui, "OnChatInputSubmit", "where is valve 2?");

            Assert.That(sent, Is.Empty);
            StringAssert.Contains("use push-to-talk", notice.text);
        }

        [Test]
        public void OutsideAGroupConversation_SubmittedTextReachesAPlayerThatArrivedAfterTheUI()
        {
            ChatTranscriptUI ui = Track(new GameObject("ChatTranscriptUI")).AddComponent<ChatTranscriptUI>();
            TMP_InputField field = CreateInputField(out _);
            ConvaiManager manager = ManagerWithPlayer(null);
            SetField(ui, "chatInputField", field);
            SetField(ui, "_manager", manager);

            ConvaiPlayer player = Track(new GameObject("Player")).AddComponent<ConvaiPlayer>();
            var sent = new List<string>();
            player.InjectDependencies(new ConvaiPlayerDependencies(sendText: (string text, out string refusal) =>
            {
                sent.Add(text);
                refusal = null;
                return true;
            }));
            SetHostPlayer(manager, player);

            Invoke(ui, "OnChatInputSubmit", "where is valve 2?");

            Assert.That(sent, Is.EqualTo(new[] { "where is valve 2?" }));
        }

        // A chat whose rows are plain labels, so a test can read what each row shows.
        private ChatTranscriptUI CreateTextRowUI(out RectTransform container)
        {
            ChatTranscriptUI ui = Track(new GameObject("ChatTranscriptUI")).AddComponent<ChatTranscriptUI>();
            container = Track(new GameObject("ChatContainer", typeof(RectTransform))).GetComponent<RectTransform>();
            GameObject prefab = Track(new GameObject("MessagePrefab", typeof(RectTransform)));
            prefab.SetActive(false);
            GameObject label = Track(new GameObject("Label", typeof(RectTransform)));
            label.transform.SetParent(prefab.transform);
            label.AddComponent<TextMeshProUGUI>();
            SetField(ui, "chatContainer", container);
            SetField(ui, "playerMessagePrefab", prefab);
            SetField(ui, "characterMessagePrefab", prefab);
            return ui;
        }

        private TMP_InputField CreateInputField(out TextMeshProUGUI placeholder)
        {
            TMP_InputField field = Track(new GameObject("ChatInput", typeof(RectTransform)))
                .AddComponent<TMP_InputField>();
            placeholder = Track(new GameObject("Placeholder", typeof(RectTransform))).AddComponent<TextMeshProUGUI>();
            field.placeholder = placeholder;
            return field;
        }

        // The message each shown row carries, in on-screen order; a plain row reads "Speaker: message".
        private static string[] ShownRowTexts(Transform container) =>
            container.Cast<Transform>()
                .Where(row => row.gameObject.activeSelf)
                .Select(row => row.GetComponentInChildren<TMP_Text>().text)
                .Select(text => text.Substring(text.IndexOf(": ", StringComparison.Ordinal) + 2))
                .ToArray();

        // A manager whose Player is the given one, without building the rest of its runtime.
        private ConvaiManager ManagerWithPlayer(ConvaiPlayer player)
        {
            ConvaiManager manager = Track(new GameObject("Manager")).AddComponent<ConvaiManager>();
            SetField(manager, "_host", FormatterServices.GetUninitializedObject(typeof(ConvaiRuntimeHost)));
            SetHostPlayer(manager, player);
            return manager;
        }

        private static void SetHostPlayer(ConvaiManager manager, ConvaiPlayer player) =>
            typeof(ConvaiRuntimeHost).GetProperty(nameof(ConvaiRuntimeHost.Player))!
                .SetValue(GetField<ConvaiRuntimeHost>(manager, "_host"), player);

        // What the chat does once it is injected with the active manager's transcripts.
        private static void InvokeBind(ChatTranscriptUI ui, ConvaiTranscripts transcripts) =>
            Invoke(ui, "Bind", transcripts);

        private static void Invoke(ChatTranscriptUI ui, string name, params object[] arguments)
        {
            MethodInfo method = typeof(ChatTranscriptUI).GetMethod(
                name,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method, name);
            method.Invoke(ui, arguments.Length == 0 ? null : arguments);
        }

        private static PlayerTranscriptReceived Typed(string text, string id) =>
            PlayerTranscriptReceived.CreateTypedText("player-1", "You", text, id);

        private static TranscriptEntry CreateEntry(string id, string text, int revision, long order = 1)
        {
            DateTime now = DateTime.UtcNow;
            return new TranscriptEntry(
                id,
                revision,
                order,
                new TranscriptSpeaker(TranscriptSpeakerType.Player, "player-1", "You"),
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

        private static void InvokeDisplayEntry(ChatTranscriptUI ui, TranscriptEntry entry)
        {
            MethodInfo method = typeof(ChatTranscriptUI).GetMethod(
                "DisplayEntry",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method);
            method.Invoke(ui, new object[] { entry });
        }

        private static void InvokeDisplayBatch(ChatTranscriptUI ui, TranscriptChange change)
        {
            MethodInfo method = typeof(ChatTranscriptUI).GetMethod(
                "DisplayBatch",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method);
            method.Invoke(ui, new object[]
            {
                new TranscriptChangeBatch(TranscriptTimeline.Empty, new[] { change }, change.Version)
            });
        }

        private static void InvokeLateUpdate(ChatTranscriptUI ui)
        {
            MethodInfo method = typeof(ChatTranscriptUI).GetMethod(
                "LateUpdate",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(method);
            method.Invoke(ui, null);
        }

        private static void SetField(object target, string name, object value)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field);
            field.SetValue(target, value);
        }

        private static T GetField<T>(object target, string name)
        {
            FieldInfo field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field);
            return (T)field.GetValue(target);
        }
    }
}
