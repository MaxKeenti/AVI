using System;
using System.Collections.Generic;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Facades;
using Convai.Runtime.Logging;
using TMPro;
using UnityEngine;

namespace Convai.Runtime.UI
{
    /// <summary>What <see cref="ConvaiTranscriptDisplay" /> shows.</summary>
    public enum ConvaiTranscriptDisplayMode
    {
        /// <summary>The character's latest history entry: its whole reply, final or still arriving.</summary>
        History = 0,

        /// <summary>The character's current caption: its reply as it is spoken.</summary>
        Captions = 1
    }

    /// <summary>
    ///     Optional companion component that shows what one character says in a TMP_Text label, as plain text.
    /// </summary>
    /// <remarks>
    ///     Must be attached to the same GameObject as ConvaiCharacter. It reads <c>ConvaiManager.Transcripts</c>,
    ///     filtered by the character's id: in <see cref="ConvaiTranscriptDisplayMode.History" /> mode the text of
    ///     the character's latest entry, in <see cref="ConvaiTranscriptDisplayMode.Captions" /> mode the
    ///     character's caption. The text stays until something replaces it or <see cref="Clear" /> is called; in
    ///     Captions mode a caption cleared from the history while it is being spoken also goes. It shows nothing
    ///     while transcript presentation is turned off. For a chat log use
    ///     <c>ConvaiManager.Transcripts.Subscribe</c>; for room-wide subtitles use
    ///     <c>ConvaiManager.Transcripts.SubscribeCaptions</c>.
    /// </remarks>
    [AddComponentMenu("Convai/Convai Transcript Display")]
    [RequireComponent(typeof(ConvaiCharacter))]
    public class ConvaiTranscriptDisplay : MonoBehaviour, IInjectable<IConvaiSceneServices>
    {
        #region Public Methods

        /// <summary>Clears the label. The transcript history is not changed.</summary>
        public void Clear()
        {
            _captionClearAt = 0f;
            if (_transcriptText != null) _transcriptText.text = string.Empty;
        }

        #endregion

        #region Serialized Fields

        [Tooltip("The text component that displays what the character says.")]
        [SerializeField]
        [ConvaiInspectorSection("UI Reference")]
        private TMP_Text _transcriptText;

        [Tooltip("History: the character's latest transcript entry. Captions: the character's current caption, " +
                 "as it is spoken.")]
        [SerializeField]
        [ConvaiInspectorSection("Display Settings")]
        private ConvaiTranscriptDisplayMode _mode = ConvaiTranscriptDisplayMode.Captions;

        [Tooltip("In Captions mode, clear the label this many seconds after its last update. Zero keeps it " +
                 "until the next caption or an explicit clear. History mode ignores this setting.")]
        [SerializeField, Min(0f)]
        [ConvaiInspectorSection("Display Settings")]
        private float _clearAfterSeconds;

        #endregion

        #region Private Fields

        private ConvaiCharacter _character;
        private ConvaiTranscripts _boundTranscripts;
        private IDisposable _subscription;
        private TranscriptSubscriptionOptions _historyOptions;

        // What the current subscription was built for, so a later change (a character id set after enable, a Mode
        // edited in the Inspector during Play Mode) rebuilds it.
        private string _subscribedCharacterId;
        private ConvaiTranscriptDisplayMode _subscribedMode;
        private long _shownOrder = long.MinValue;
        private float _captionClearAt;
        private Func<float> _unscaledTime = () => Time.unscaledTime;

        #endregion

        #region Public Properties

        /// <summary>The target TMP_Text for displaying what the character says.</summary>
        public TMP_Text TranscriptText
        {
            get => _transcriptText;
            set => _transcriptText = value;
        }

        /// <summary>What the label shows. Changing it re-reads the transcript.</summary>
        public ConvaiTranscriptDisplayMode Mode
        {
            get => _mode;
            set
            {
                if (_mode == value) return;
                _mode = value;
                Resubscribe();
            }
        }

        /// <summary>The current text content.</summary>
        public string CurrentText => _transcriptText != null ? _transcriptText.text : string.Empty;

        #endregion

        #region Unity Lifecycle

        private void Awake() => _character = GetComponent<ConvaiCharacter>();

        private void OnEnable()
        {
            if (_character == null)
            {
                ConvaiLogger.Error(
                    $"ConvaiCharacter component not found on {gameObject.name}",
                    LogCategory.UI);
                enabled = false;
                return;
            }

            if (_transcriptText == null)
            {
                ConvaiLogger.Warning($"No TMP_Text assigned on {gameObject.name}. " +
                                     "Assign a TextMeshPro component in the Inspector.", LogCategory.UI);
            }

            ConvaiSceneComponents.Register(this);
        }

        // The character's id and the mode can change after this component is enabled, and neither raises an event.
        private void LateUpdate()
        {
            if (_boundTranscripts != null) ResubscribeIfTargetChanged();
            ExpireCaption();
        }

        private void ExpireCaption()
        {
            if (_mode == ConvaiTranscriptDisplayMode.Captions && _captionClearAt > 0f &&
                _unscaledTime() >= _captionClearAt)
                Clear();
        }

        private void OnDisable()
        {
            ConvaiSceneComponents.Unregister(this);
            Unbind();
        }

        void IInjectable<IConvaiSceneServices>.InjectDependencies(IConvaiSceneServices services) =>
            TryBind(services.Manager);

        #endregion

        #region Private Helpers

        private void TryBind(ConvaiManager manager)
        {
            if (manager == null || !manager.TryGetTranscripts(out ConvaiTranscripts transcripts))
            {
                Unbind();
                return;
            }

            if (ReferenceEquals(_boundTranscripts, transcripts))
            {
                ResubscribeIfTargetChanged();
                return;
            }

            Unbind();
            _boundTranscripts = transcripts;
            _boundTranscripts.PresentationEnabledChanged += HandlePresentationEnabledChanged;
            Resubscribe();
        }

        private void ResubscribeIfTargetChanged()
        {
            if (_subscribedMode != _mode ||
                !string.Equals(_subscribedCharacterId, _character.CharacterId, StringComparison.Ordinal))
                Resubscribe();
        }

        private void Unbind()
        {
            DisposeSubscription();
            if (_boundTranscripts != null)
                _boundTranscripts.PresentationEnabledChanged -= HandlePresentationEnabledChanged;
            _boundTranscripts = null;
        }

        private void HandlePresentationEnabledChanged(bool enabled) => Resubscribe();

        private void Resubscribe()
        {
            DisposeSubscription();
            Clear();
            _shownOrder = long.MinValue;
            _subscribedMode = _mode;
            string characterId = _subscribedCharacterId = _character != null ? _character.CharacterId : null;
            if (_boundTranscripts == null || !_boundTranscripts.IsPresentationEnabled ||
                string.IsNullOrWhiteSpace(characterId))
                return;

            if (_mode == ConvaiTranscriptDisplayMode.History)
            {
                _historyOptions = new TranscriptSubscriptionOptions
                {
                    SpeakerType = TranscriptSpeakerType.Character,
                    SpeakerId = characterId
                };
                _subscription = _boundTranscripts.Subscribe(ShowLatestEntry, _historyOptions);
            }
            else
            {
                _subscription = _boundTranscripts.SubscribeCaptions(ShowCaption,
                    new TranscriptCaptionSubscriptionOptions
                    {
                        SpeakerType = TranscriptSpeakerType.Character,
                        SpeakerId = characterId
                    });
            }
        }

        private void DisposeSubscription()
        {
            _subscription?.Dispose();
            _subscription = null;
        }

        // The newest matching entry a batch touches wins. Only a removal or a reset reads the whole timeline.
        private void ShowLatestEntry(TranscriptChangeBatch batch)
        {
            foreach (TranscriptChange change in batch.Changes)
            {
                if (change.Kind == TranscriptChangeKind.Removed || change.Kind == TranscriptChangeKind.Reset)
                {
                    ShowLatestOf(batch.Timeline);
                    return;
                }

                TranscriptEntry entry = change.Entry;
                if (entry == null || entry.Order < _shownOrder || !_historyOptions.Matches(entry)) continue;
                _shownOrder = entry.Order;
                SetText(entry.Text);
            }
        }

        // Entries are in order, so the character's latest one is the last that matches.
        private void ShowLatestOf(TranscriptTimeline timeline)
        {
            IReadOnlyList<TranscriptEntry> entries = timeline.Entries;
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                if (!_historyOptions.Matches(entries[i])) continue;
                _shownOrder = entries[i].Order;
                SetText(entries[i].Text);
                return;
            }

            _shownOrder = long.MinValue;
            SetText(string.Empty);
        }

        private void ShowCaption(TranscriptCaption caption)
        {
            if (caption.State == TranscriptCaptionState.Cleared)
            {
                Clear();
                return;
            }
            SetText(caption.Text);
            _captionClearAt = _clearAfterSeconds > 0f ? _unscaledTime() + _clearAfterSeconds : 0f;
        }

        private void SetText(string text)
        {
            if (_transcriptText == null) return;
            _transcriptText.richText = false;
            _transcriptText.text = text;
        }

        #endregion
    }
}
