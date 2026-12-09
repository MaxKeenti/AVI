using System;
using System.Collections.Generic;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Core.Registry;
using Convai.Runtime.Facades;
using Convai.Runtime.Logging;
using Convai.Runtime.Room;
using Convai.Runtime.Utilities;
using TMPro;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.UI;

namespace Convai.Runtime.UI.Transcript
{
    /// <summary>
    ///     Reference chat transcript UI built on ConvaiManager.Transcripts.
    /// </summary>
    public class ChatTranscriptUI : MonoBehaviour, IInjectable<IConvaiSceneServices>
    {
        [Header("UI References")]
        [SerializeField]
        private ScrollRect scrollRect;

        [SerializeField] private RectTransform chatContainer;
        [SerializeField] private GameObject characterMessagePrefab;
        [SerializeField] private GameObject playerMessagePrefab;
        [SerializeField] private TMP_InputField chatInputField;

        [Header("Fade Settings")]
        [SerializeField]
        private CanvasFader canvasFader;

        [SerializeField] private CanvasGroup canvasGroup;
        [SerializeField] private float fadeDuration = 0.5f;

        [Header("Input Availability")]
        [SerializeField]
        [Tooltip(
            "Disables the chat field until the character being addressed can actually receive a " +
            "message. This is presentation only: ConvaiPlayer refuses an early message either way, " +
            "so turning it off means the player finds out by being refused rather than by the " +
            "field being closed. Turn it off if your own UI shows the state differently.")]
        private bool _gateInputOnAvailability = true;

        [SerializeField]
        [Tooltip(
            "Optional. Shows why a message was refused, then clears itself. Blank the rest of the " +
            "time — the prompt already says what is happening whenever it is visible. This is for " +
            "the one moment it is not: a refusal keeps the player's text, and their text hides the " +
            "prompt. Leave it empty and refusals stay in the Console.")]
        private TMP_Text _noticeText;

        [SerializeField]
        [Min(0f)]
        [Tooltip(
            "How long a refused message's reason stays on the status label. A refusal is the one " +
            "moment the player is definitely looking, and the Console is not where they are " +
            "looking. Set to 0 to leave refusals to the Console alone.")]
        private float _refusalNoticeSeconds = 4f;

        [SerializeField]
        [Tooltip("Shown when there is no character to talk to.")]
        private string _noCharacterPrompt = "No character to talk to";

        [SerializeField]
        [Tooltip("Shown when no conversation is connected.")]
        private string _offlinePrompt = "Not connected";

        [SerializeField]
        [Tooltip(
            "Shown while connecting when nobody in particular is being addressed — the player is " +
            "looking at no character, and none is set to speak first.")]
        private string _connectingPrompt = "Connecting…";

        [SerializeField]
        [Tooltip(
            "Shown while connecting to a known character. {0} is the character's name. Before the " +
            "room exists this is whoever the player is looking at, which is who targeting commits " +
            "to the moment it comes up.")]
        private string _connectingToCharacterPrompt = "Connecting to {0}…";

        [SerializeField]
        [Tooltip(
            "Seconds of waiting after which the prompt admits the wait is unusual. Set to 0 to " +
            "never say it. Multi-character connects were measured at 26-34 seconds, so this sits " +
            "above them on purpose: a message that fires during a normal wait teaches the player " +
            "to distrust it, and one that fires seconds before success is pure noise.")]
        private float _slowConnectHintSeconds = 35f;

        [SerializeField]
        [Tooltip(
            "Replaces the connecting prompt once the wait passes Slow Connect Hint Seconds. {0} is " +
            "the character's name.")]
        private string _slowConnectingPrompt = "Still connecting to {0}…";

        [SerializeField]
        [Tooltip("Shown while the addressed character is still joining. {0} is the character's name.")]
        private string _preparingPrompt = "{0} is getting ready…";

        [SerializeField]
        [Tooltip("Shown when the character can hear the player. {0} is the character's name.")]
        private string _readyPrompt = "Message {0}";

        [SerializeField]
        [Tooltip("Shown while the character is answering; typing still interrupts. {0} is the name.")]
        private string _answeringPrompt = "{0} is speaking…";

        [SerializeField]
        [Tooltip("Shown when the character cannot take part. {0} is the character's name.")]
        private string _unavailablePrompt = "{0} is unavailable";

        [SerializeField]
        [Tooltip(
            "Shown in a group conversation, where the characters hear only the player's voice and the " +
            "field stays closed.")]
        private string _groupConversationPrompt = "Use push-to-talk to speak";

        [Header("Fonts")]
        [SerializeField]
        [Tooltip(
            "Adds fonts installed on the device as fallbacks to this chat's fonts, so replies in scripts the " +
            "bundled Inter font lacks (Chinese and others) render instead of showing boxes. TextMesh Pro does no " +
            "complex-script shaping or right-to-left layout, so Arabic and Indic scripts such as Hindi and " +
            "Bengali still show glyphs unjoined or unshaped rather than properly formed text. Works on Android, " +
            "iOS, Windows, macOS and Linux. WebGL has no system fonts: create a TextMesh Pro font asset from a " +
            "font that covers your languages (for example Noto Sans Bengali) and add it to Fallback Font Assets " +
            "in Project Settings > TextMesh Pro > Settings.")]
        private bool _useSystemFontFallback = true;

        private static readonly ProfilerMarker DisplayEntryMarker = new("Convai.Transcript.DisplayEntry");
        private static readonly ProfilerMarker ScrollMarker = new("Convai.Transcript.Scroll");
        private Func<float> _unscaledTime = () => Time.unscaledTime;

        // Test seam; null asks the manager's room.
        private Func<bool> _isGroupConversation;

        // Rows leave the chat into a small pool, inactive in the container, and the next entry reuses one instead of
        // instantiating its own.
        private const int MaxPooledRows = 32;

        private readonly Dictionary<string, GameObject> _messageRowsByEntryId = new();
        // Each shown row's Entry.Order, so a row that becomes visible late still sits where its entry belongs.
        private readonly Dictionary<GameObject, long> _orderByRow = new();
        private readonly HashSet<GameObject> _characterRows = new();
        private readonly Stack<GameObject> _characterRowPool = new();
        private readonly Stack<GameObject> _playerRowPool = new();
        private readonly HashSet<string> _locallyHiddenEntryIds = new();
        private ConvaiTranscripts _boundTranscripts;
        private IDisposable _transcriptSubscription;
        private bool _scrollToBottomPending;
        private ConvaiManager _manager;
        private IAgentRegistry _agentRegistry;
        private bool _isActive = true;

        // Last written prompt state, so the field is only touched when something actually moved.
        private ConvaiConversationAvailability _lastAvailability = (ConvaiConversationAvailability)(-1);
        private ConvaiCharacter _lastAddressed;
        private bool _lastGroupConversation;
        private float _availabilityEnteredAt;
        private bool _slowConnectHintShown;
        private float _refusalNoticeUntil;

        private void Awake()
        {
            if (canvasFader == null)
                canvasFader = GetComponentInChildren<CanvasFader>();
            if (canvasGroup == null)
                canvasGroup = GetComponentInChildren<CanvasGroup>();

            if (chatContainer == null)
                ConvaiLogger.Warning("chatContainer is not assigned - messages will not display",
                    LogCategory.UI);

            if (scrollRect == null)
                ConvaiLogger.Warning("scrollRect is not assigned - auto-scroll will not work",
                    LogCategory.UI);

            if (_useSystemFontFallback)
            {
                AddSystemFontFallbacks(gameObject);
                AddSystemFontFallbacks(characterMessagePrefab);
                AddSystemFontFallbacks(playerMessagePrefab);
            }
        }

        // The message templates can be prefab assets outside this hierarchy.
        private static void AddSystemFontFallbacks(GameObject root)
        {
            if (root == null) return;

            foreach (TMP_Text text in root.GetComponentsInChildren<TMP_Text>(true))
                SystemFontFallback.Ensure(text.font);
        }

        private void Start()
        {
            StartFadeIn();
        }

        private void OnEnable()
        {
            ConvaiSceneComponents.Register(this);
            if (chatInputField != null) chatInputField.onSubmit.AddListener(OnChatInputSubmit);
        }

        private void OnDisable()
        {
            ConvaiSceneComponents.Unregister(this);
            if (chatInputField != null) chatInputField.onSubmit.RemoveListener(OnChatInputSubmit);
            UnsubscribeTranscripts();
        }

        private void OnDestroy()
        {
            UnsubscribeTranscripts();
        }

        void IInjectable<IConvaiSceneServices>.InjectDependencies(IConvaiSceneServices services)
        {
            _manager = services.Manager;
            _agentRegistry = services.AgentRegistry;

            if (_manager != null && _manager.TryGetTranscripts(out ConvaiTranscripts transcripts))
                Bind(transcripts);
            else
                UnsubscribeTranscripts();
        }

        private void Update()
        {
            RefreshInputAvailability();

            if (!IsActive || chatInputField == null) return;

            // Enter must not open a field that cannot send anything; the player would be typing
            // into a message that gets refused.
            if (!chatInputField.isFocused && chatInputField.interactable && IsEnterKeyPressed())
                chatInputField.ActivateInputField();
        }

        // DisplayEntry can run several times in one frame (bot-llm-text arrives at token rate). Scrolling is
        // coalesced to once per frame here instead of once per entry change.
        private void LateUpdate()
        {
            if (!_scrollToBottomPending) return;
            _scrollToBottomPending = false;
            ScrollToBottom();
        }

        /// <summary>
        ///     Keeps the field and its prompt honest about whether the addressed character can hear
        ///     the player.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         The field used to be permanently usable and permanently labelled "Click here to
        ///         type", so a player typed a greeting the moment a character appeared and it went
        ///         nowhere — the room was connected, which looks like everything is fine, but the
        ///         character had not been announced by the service yet.
        ///     </para>
        ///     <para>
        ///         Recomputed each frame but written only when something changed, so the common case
        ///         is an enum comparison and a reference comparison. The prompt is only rebuilt when
        ///         the state or the character changes, which keeps this off the allocation path.
        ///     </para>
        /// </remarks>
        private void RefreshInputAvailability()
        {
            if (!_gateInputOnAvailability || chatInputField == null) return;

            ConvaiConversationAvailability availability = _manager != null
                ? _manager.ConversationAvailability
                : ConvaiConversationAvailability.NoCharacter;
            RefreshInputState(availability, _manager != null ? _manager.AddressedCharacter : null);
        }

        private void RefreshInputState(ConvaiConversationAvailability availability, ConvaiCharacter addressed)
        {
            if (chatInputField == null) return;
            bool groupConversation = IsGroupConversation();

            bool canSend = !groupConversation && availability.CanAcceptPlayerInput();
            if (chatInputField.interactable != canSend)
            {
                chatInputField.interactable = canSend;

                // A field that just closed must not keep the caret, or the player goes on typing
                // into something that will refuse them.
                if (!canSend && chatInputField.isFocused)
                    chatInputField.DeactivateInputField();
            }

            bool stateChanged = availability != _lastAvailability ||
                                !ReferenceEquals(addressed, _lastAddressed) ||
                                groupConversation != _lastGroupConversation;

            // A wait that has gone on too long changes the prompt without anything else changing,
            // so the elapsed time is a second reason to rewrite it — once, not every frame.
            bool hintDue = !_slowConnectHintShown &&
                           availability == ConvaiConversationAvailability.Connecting &&
                           _slowConnectHintSeconds > 0f &&
                           _unscaledTime() - _availabilityEnteredAt >= _slowConnectHintSeconds;

            // The notice is on a clock of its own: it appears without the verdict moving and has to
            // be taken down the same way.
            if (_refusalNoticeUntil > 0f && _unscaledTime() >= _refusalNoticeUntil)
            {
                _refusalNoticeUntil = 0f;
                if (_noticeText != null) _noticeText.text = string.Empty;
            }

            if (!stateChanged && !hintDue) return;

            if (stateChanged)
            {
                _availabilityEnteredAt = _unscaledTime();
                _slowConnectHintShown = false;
            }

            if (hintDue) _slowConnectHintShown = true;

            _lastAvailability = availability;
            _lastAddressed = addressed;
            _lastGroupConversation = groupConversation;

            if (chatInputField.placeholder is TMP_Text placeholderText)
                placeholderText.text = groupConversation
                    ? _groupConversationPrompt
                    : BuildPrompt(availability, addressed);
        }

        // A group conversation hears only the player's voice, so the room's policy refuses typed text.
        private bool IsGroupConversation()
        {
            if (_isGroupConversation != null) return _isGroupConversation();

            ConvaiRoomManager room = _manager != null ? _manager.RoomManager : null;
            return room != null &&
                   room.GroupConversationModeFor(GroupConversationCommand.TypedText) == GroupConversationCommandMode.Refuse;
        }

        /// <summary>Puts a refusal where the player is already looking, and clears it on a timer.</summary>
        private void ShowRefusal(string reason)
        {
            if (_noticeText == null || _refusalNoticeSeconds <= 0f ||
                string.IsNullOrWhiteSpace(reason))
                return;

            _refusalNoticeUntil = _unscaledTime() + _refusalNoticeSeconds;
            _noticeText.text = reason;
        }

        private string BuildPrompt(
            ConvaiConversationAvailability availability,
            ConvaiCharacter addressed)
        {
            string who = addressed != null && !string.IsNullOrWhiteSpace(addressed.CharacterName)
                ? addressed.CharacterName
                : "the character";

            return availability switch
            {
                ConvaiConversationAvailability.NoCharacter => _noCharacterPrompt,
                ConvaiConversationAvailability.Offline => _offlinePrompt,
                ConvaiConversationAvailability.Connecting => BuildConnectingPrompt(addressed, who),
                ConvaiConversationAvailability.Preparing => Format(_preparingPrompt, who),
                ConvaiConversationAvailability.Ready => Format(_readyPrompt, who),
                ConvaiConversationAvailability.Answering => Format(_answeringPrompt, who),
                ConvaiConversationAvailability.Unavailable => Format(_unavailablePrompt, who),
                _ => _offlinePrompt
            };
        }

        /// <summary>
        ///     The connecting prompt, naming the character when there is one to name and admitting
        ///     the wait once it stops looking normal.
        /// </summary>
        /// <remarks>
        ///     A room with several characters can take tens of seconds to start, and a prompt that
        ///     says only "Connecting…" for that long reads as a hang. Saying that the wait is
        ///     expected is the difference between a player waiting and a player quitting.
        /// </remarks>
        private string BuildConnectingPrompt(ConvaiCharacter addressed, string who)
        {
            if (_slowConnectHintSeconds > 0f &&
                !string.IsNullOrEmpty(_slowConnectingPrompt) &&
                _unscaledTime() - _availabilityEnteredAt >= _slowConnectHintSeconds)
                return Format(_slowConnectingPrompt, who);

            return addressed != null
                ? Format(_connectingToCharacterPrompt, who)
                : _connectingPrompt;
        }

        /// <summary>
        ///     Fills in the character's name, tolerating a project that removed the placeholder.
        /// </summary>
        private static string Format(string template, string characterName) =>
            string.IsNullOrEmpty(template)
                ? string.Empty
                : template.Contains("{0}")
                    ? string.Format(template, characterName)
                    : template;

        public bool IsActive => _isActive && gameObject.activeInHierarchy;

        public void SetActive(bool active)
        {
            _isActive = active;
            gameObject.SetActive(active);

            if (active) StartFadeIn();
        }

        private void StartFadeIn()
        {
            if (canvasFader != null && canvasGroup != null)
                canvasFader.StartFadeIn(canvasGroup, fadeDuration);
        }

        public void ClearAll()
        {
            ClearRenderedRows(true);
        }

        private void ClearRenderedRows(bool rememberAsLocallyHidden)
        {
            if (rememberAsLocallyHidden)
            {
                foreach (string entryId in _messageRowsByEntryId.Keys)
                    _locallyHiddenEntryIds.Add(entryId);
            }

            foreach (GameObject row in _messageRowsByEntryId.Values)
                ReleaseRow(row);
            _messageRowsByEntryId.Clear();
        }

        private GameObject AcquireRow(bool isCharacter, GameObject prefab)
        {
            Stack<GameObject> pool = isCharacter ? _characterRowPool : _playerRowPool;
            while (pool.Count > 0)
            {
                GameObject pooled = pool.Pop();
                if (pooled == null) continue;

                pooled.transform.SetAsLastSibling();
                pooled.SetActive(true);
                return pooled;
            }

            GameObject row = Instantiate(prefab, chatContainer);
            row.SetActive(true);
            if (isCharacter) _characterRows.Add(row);
            return row;
        }

        private void ReleaseRow(GameObject row)
        {
            if (row == null) return;

            _orderByRow.Remove(row);
            bool isCharacter = _characterRows.Contains(row);
            Stack<GameObject> pool = isCharacter ? _characterRowPool : _playerRowPool;
            if (pool.Count >= MaxPooledRows)
            {
                _characterRows.Remove(row);
                Destroy(row);
                return;
            }

            row.SetActive(false);
            pool.Push(row);
        }

        private void Bind(ConvaiTranscripts transcripts)
        {
            if (ReferenceEquals(_boundTranscripts, transcripts)) return;

            UnsubscribeTranscripts();
            _boundTranscripts = transcripts;
            _boundTranscripts.PresentationEnabledChanged += HandlePresentationEnabledChanged;
            ApplyPresentationEnabled(_boundTranscripts.IsPresentationEnabled);
        }

        private void UnsubscribeTranscripts()
        {
            DisposeTranscriptSubscription();
            if (_boundTranscripts != null)
                _boundTranscripts.PresentationEnabledChanged -= HandlePresentationEnabledChanged;
            _boundTranscripts = null;
        }

        private void HandlePresentationEnabledChanged(bool enabled) => ApplyPresentationEnabled(enabled);

        private void ApplyPresentationEnabled(bool enabled)
        {
            if (!enabled)
            {
                DisposeTranscriptSubscription();
                ClearRenderedRows(false);
                return;
            }

            if (_boundTranscripts == null || _transcriptSubscription != null) return;

            TranscriptTimeline timeline = _boundTranscripts.CurrentTimeline;
            _locallyHiddenEntryIds.RemoveWhere(id => !timeline.TryGetEntry(id, out _));
            ReleaseRowsMissingFrom(timeline);
            _transcriptSubscription = _boundTranscripts.Subscribe(DisplayBatch);
        }

        // Rows outlive a disable and a rebind to another manager, but the replay only re-adds entries the history
        // still has: a row for one cleared or evicted meanwhile would otherwise stay forever.
        private void ReleaseRowsMissingFrom(TranscriptTimeline timeline)
        {
            List<string> stale = null;
            foreach (string entryId in _messageRowsByEntryId.Keys)
                if (!timeline.TryGetEntry(entryId, out _))
                    (stale ??= new List<string>()).Add(entryId);
            if (stale == null) return;

            foreach (string entryId in stale)
                if (_messageRowsByEntryId.Remove(entryId, out GameObject row))
                    ReleaseRow(row);
        }

        private void DisposeTranscriptSubscription()
        {
            _transcriptSubscription?.Dispose();
            _transcriptSubscription = null;
        }

        private void DisplayBatch(TranscriptChangeBatch batch)
        {
            foreach (TranscriptChange change in batch.Changes)
            {
                switch (change.Kind)
                {
                    case TranscriptChangeKind.Reset:
                        ClearRenderedRows(false);
                        _locallyHiddenEntryIds.Clear();
                        break;

                    case TranscriptChangeKind.Removed:
                        _locallyHiddenEntryIds.Remove(change.EntryId);
                        if (_messageRowsByEntryId.Remove(change.EntryId, out GameObject row))
                            ReleaseRow(row);
                        break;

                    default:
                        DisplayEntry(change.Entry);
                        break;
                }
            }
        }

        private void DisplayEntry(TranscriptEntry entry)
        {
            using var scope = DisplayEntryMarker.Auto();
            if (entry == null || chatContainer == null || _locallyHiddenEntryIds.Contains(entry.Id))
                return;

            // Read before the row changes layout: follow new text only when the reader was already at the end.
            bool follow = _scrollToBottomPending || IsScrolledToEnd();
            bool isCharacter = entry.Speaker?.Type == TranscriptSpeakerType.Character;
            if (!_messageRowsByEntryId.TryGetValue(entry.Id, out GameObject messageObj))
            {
                GameObject prefab = isCharacter ? characterMessagePrefab : playerMessagePrefab;
                if (prefab == null) return;

                messageObj = AcquireRow(isCharacter, prefab);
                _messageRowsByEntryId.Add(entry.Id, messageObj);
                PlaceByOrder(messageObj, entry.Order);
            }

            UpdateMessageBubble(messageObj, entry);
            if (follow) _scrollToBottomPending = true;
        }

        /// <summary>Moves a new row up past the rows of later entries; usually it is already in place.</summary>
        /// <remarks>
        ///     A row appears once its entry has text. The player's voice entry takes its order when they start
        ///     speaking but gets text only when recognition returns, so a reply that started meanwhile can show
        ///     first. Placing by <see cref="TranscriptEntry.Order" /> keeps the live chat in the order a replay
        ///     of the history shows.
        /// </remarks>
        private void PlaceByOrder(GameObject row, long order)
        {
            _orderByRow[row] = order;
            Transform rowTransform = row.transform;
            Transform parent = rowTransform.parent;
            if (parent == null) return;

            int index = rowTransform.GetSiblingIndex();
            int target = index;
            for (int i = index - 1; i >= 0; i--)
            {
                // Pooled rows and anything else in the container have no order and are passed over.
                if (!_orderByRow.TryGetValue(parent.GetChild(i).gameObject, out long previousOrder)) continue;
                if (previousOrder <= order) break;
                target = i;
            }

            if (target != index) rowTransform.SetSiblingIndex(target);
        }

        private void UpdateMessageBubble(GameObject messageObj, TranscriptEntry entry)
        {
            if (messageObj.TryGetComponent(out ChatMessageBubble bubble))
            {
                bubble.SetSender(entry.Speaker?.DisplayName ?? string.Empty);
                bubble.SetMessage(entry.Text);
                bubble.IsCompleted = entry.IsFinal;

                // A pooled row may carry the colour of the character it showed before.
                if (entry.Speaker?.Type == TranscriptSpeakerType.Character &&
                    _agentRegistry != null &&
                    _agentRegistry.TryGetCharacter(entry.Speaker.Id, out IConvaiCharacterAgent character))
                    bubble.SetSenderColor(character.NameTagColor);
                else
                    bubble.ResetSenderColor();
                return;
            }

            TMP_Text textComponent = messageObj.GetComponentInChildren<TMP_Text>();
            if (textComponent == null) return;

            textComponent.richText = false;
            textComponent.text = $"{entry.Speaker?.DisplayName}: {entry.Text.Trim()}";
        }

        private bool IsScrolledToEnd()
        {
            if (scrollRect == null || scrollRect.content == null) return true;

            RectTransform viewport = scrollRect.viewport != null
                ? scrollRect.viewport
                : (RectTransform)scrollRect.transform;
            return scrollRect.content.rect.height <= viewport.rect.height ||
                   scrollRect.verticalNormalizedPosition <= 0.01f;
        }

        private void OnChatInputSubmit(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;

            if (_manager == null)
            {
                ConvaiLogger.Warning("Cannot send message - no ConvaiManager is available",
                    LogCategory.UI);
                return;
            }

            // Read at send time, so a player that spawns after this UI is still found.
            ConvaiPlayer player = _manager.Player;
            if (player == null)
            {
                ConvaiLogger.Info("No player found", LogCategory.UI);
                return;
            }

            // Asked rather than assumed: the field can be interactable and the answer still be no,
            // if the character stopped being available between the keystroke and the Return.
            // Keeping the text on refusal matters — retyping a sentence the game swallowed is the
            // part players actually resent.
            if (!player.TrySendTextMessage(text, out string reason))
            {
                ConvaiLogger.Warning($"Message not sent: {reason}", LogCategory.UI);
                ShowRefusal(reason);
                chatInputField.ActivateInputField();
                return;
            }

            chatInputField.SetTextWithoutNotify(string.Empty);
            chatInputField.ActivateInputField();
        }

        private void ScrollToBottom()
        {
            using var scope = ScrollMarker.Auto();
            if (scrollRect == null) return;

            Canvas.ForceUpdateCanvases();
            // Nested bubble fitters can change their height during the canvas pass. Propagate that
            // final height to the content before scrolling, or the next update mistakes it for scrollback.
            if (scrollRect.content != null) LayoutRebuilder.ForceRebuildLayoutImmediate(scrollRect.content);
            scrollRect.verticalNormalizedPosition = 0;
        }

        /// <summary>
        ///     Both Enter keys open the field. The shared helper answers for whichever input
        ///     backend the project is configured with and caches its Input System lookups, so this
        ///     per-frame poll allocates nothing.
        /// </summary>
        private static bool IsEnterKeyPressed() =>
            ConvaiInputSystem.WasKeyPressedThisFrame(KeyCode.Return) ||
            ConvaiInputSystem.WasKeyPressedThisFrame(KeyCode.KeypadEnter);
    }
}
