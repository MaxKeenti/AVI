using System;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Facades;
using Convai.Runtime.Logging;
using UnityEngine;
using UnityEngine.Events;

namespace Convai.Runtime.Events
{
    /// <summary>
    ///     Inspector-friendly relay of transcript entry changes from ConvaiManager.Transcripts. Each event carries
    ///     the entry's complete current text; existing history is replayed through Entry Updated on subscribe.
    /// </summary>
    /// <remarks>
    ///     The relay is an event source: it forwards every change while the player has transcripts turned off and
    ///     while the app is paused. A UI built on it that should hide with the player's Transcript setting reads
    ///     <c>ConvaiManager.Transcripts.IsPresentationEnabled</c> and <c>PresentationEnabledChanged</c>.
    /// </remarks>
    [AddComponentMenu("Convai/Events/Transcript Events")]
    [DisallowMultipleComponent]
    public sealed class ConvaiTranscriptEventRelay : MonoBehaviour, IInjectable<IConvaiSceneServices>
    {
        private const string MissingActiveManager =
            "Transcript Events found no active Convai Manager to listen to. Add a Convai Manager to the scene, or assign one.";

        /// <summary>Which speakers' entries the relay forwards.</summary>
        public enum SpeakerFilter
        {
            Any = 0,
            Player = 1,
            Character = 2
        }

        [Tooltip("Optional explicit manager reference. If omitted, this component can use the active ConvaiManager.")]
        [SerializeField]
        private ConvaiManager _manager;

        [Tooltip("If enabled, this component uses the active ConvaiManager when no manager is assigned.")]
        [SerializeField]
        private bool _autoResolveManager = true;

        [Tooltip("Pass on only entries from this kind of speaker.")] [SerializeField]
        private SpeakerFilter _speakerFilter;

        [Tooltip("Optional: pass on only this character's entries (exact, case-sensitive ID). Ignored when Speaker Filter is Player.")]
        [SerializeField]
        private string _characterIdFilter;

        [Tooltip("An entry appeared or changed while still open, or replays existing history (Is Replay).")]
        [SerializeField]
        private UnityEvent<TranscriptEntryRelayData> _entryUpdated = new();

        [Tooltip("An entry became final. Fires once per entry; best for gameplay reactions.")] [SerializeField]
        private UnityEvent<TranscriptEntryRelayData> _entryFinalized = new();

        [Tooltip("A final entry's text changed.")] [SerializeField]
        private UnityEvent<TranscriptEntryRelayData> _entryCorrected = new();

        [Tooltip("An entry left the history; its Text is empty.")] [SerializeField]
        private UnityEvent<TranscriptEntryRelayData> _entryRemoved = new();

        [Tooltip("The whole history was cleared.")] [SerializeField]
        private UnityEvent _reset = new();

        private ConvaiTranscripts _boundTranscripts;
        private ConvaiManager _activeManager;
        private bool _loggedSubscribeRetry;
        private bool _hasStarted;
        private bool _loggedTargetWarning;
        private IDisposable _subscription;
        private ConvaiTranscripts _testTranscripts;

        public ConvaiManager Manager => _manager;
        public bool AutoResolveManager => _autoResolveManager;
        public SpeakerFilter SpeakerTypeFilter => _speakerFilter;
        public string CharacterIdFilter => _characterIdFilter;
        public UnityEvent<TranscriptEntryRelayData> OnEntryUpdated => _entryUpdated;
        public UnityEvent<TranscriptEntryRelayData> OnEntryFinalized => _entryFinalized;
        public UnityEvent<TranscriptEntryRelayData> OnEntryCorrected => _entryCorrected;
        public UnityEvent<TranscriptEntryRelayData> OnEntryRemoved => _entryRemoved;
        public UnityEvent OnReset => _reset;

        private void OnEnable()
        {
            _loggedTargetWarning = false;
            _loggedSubscribeRetry = false;
            ConvaiSceneComponents.Register(this);
            // Registration injects synchronously when a manager is already attached.
            if (ConvaiSceneComponents.Services == null) TrySubscribe(_hasStarted);
        }

        private void Start()
        {
            _hasStarted = true;
            TrySubscribe(true);
        }

        private void OnDisable()
        {
            ConvaiSceneComponents.Unregister(this);
            _activeManager = null;
            Unsubscribe();
        }

        void IInjectable<IConvaiSceneServices>.InjectDependencies(IConvaiSceneServices services)
        {
            _activeManager = services.Manager;
            TrySubscribe(_hasStarted && _activeManager != null);
        }

        internal void BindForTesting(ConvaiTranscripts transcripts)
        {
            Unsubscribe();
            _testTranscripts = transcripts;
            TrySubscribe(true);
        }

        internal void ConfigureForTesting(SpeakerFilter speakerFilter = SpeakerFilter.Any, string characterIdFilter = null)
        {
            _speakerFilter = speakerFilter;
            _characterIdFilter = characterIdFilter;
        }

        internal string GetConfigurationWarning()
        {
            if (_testTranscripts != null) return string.Empty;

            if (_manager == null && !_autoResolveManager)
                return "Assign a Convai Manager or enable Auto Resolve Manager.";

            return string.Empty;
        }

        private void TrySubscribe(bool logFailures)
        {
            if (!TryResolveTranscripts(logFailures, out ConvaiTranscripts transcripts))
            {
                Unsubscribe();
                return;
            }

            if (_subscription != null && ReferenceEquals(_boundTranscripts, transcripts)) return;

            Unsubscribe();

            _boundTranscripts = transcripts;
            _subscription = transcripts.Subscribe(HandleBatch, BuildSubscriptionOptions());
            _loggedSubscribeRetry = false;
        }

        // The character id filter does not apply when the relay forwards only the player's entries.
        private TranscriptSubscriptionOptions BuildSubscriptionOptions() => new()
        {
            SpeakerType = _speakerFilter switch
            {
                SpeakerFilter.Player => TranscriptSpeakerType.Player,
                SpeakerFilter.Character => TranscriptSpeakerType.Character,
                _ => (TranscriptSpeakerType?)null
            },
            SpeakerId = _speakerFilter == SpeakerFilter.Player ? null : _characterIdFilter
        };

        private bool TryResolveTranscripts(bool logFailures, out ConvaiTranscripts transcripts)
        {
            if (_testTranscripts != null)
            {
                transcripts = _testTranscripts;
                return true;
            }

            ConvaiManager manager =
                _manager != null ? _manager : _autoResolveManager ? _activeManager : null;
            if (manager == null)
            {
                if (logFailures) LogConfigurationWarning();
                transcripts = null;
                return false;
            }

            try
            {
                if (manager.TryGetTranscripts(out transcripts)) return true;
            }
            catch (InvalidOperationException) { }

            transcripts = null;
            if (logFailures && !_loggedSubscribeRetry)
            {
                ConvaiLogger.Warning(
                    "ConvaiManager is present but not initialized yet. The relay binds when the manager starts.",
                    LogCategory.Events, this);
                _loggedSubscribeRetry = true;
            }

            return false;
        }

        private void Unsubscribe()
        {
            _subscription?.Dispose();
            _subscription = null;
            _boundTranscripts = null;
        }

        private void HandleBatch(TranscriptChangeBatch batch)
        {
            if (_boundTranscripts == null) return;

            foreach (TranscriptChange change in batch.Changes)
            {
                if (change.Kind == TranscriptChangeKind.Reset)
                {
                    _reset?.Invoke();
                    continue;
                }

                TranscriptEntry entry = change.Entry ?? change.PreviousEntry;
                if (entry == null) continue;

                TranscriptEntryRelayData data = ToRelayData(
                    entry,
                    change.Kind == TranscriptChangeKind.Removed,
                    change.Origin == TranscriptChangeOrigin.Replay);
                switch (change.Kind)
                {
                    case TranscriptChangeKind.Added:
                    case TranscriptChangeKind.Updated:
                        _entryUpdated?.Invoke(data);
                        break;
                    case TranscriptChangeKind.Finalized:
                        _entryFinalized?.Invoke(data);
                        break;
                    case TranscriptChangeKind.Corrected:
                        _entryCorrected?.Invoke(data);
                        break;
                    case TranscriptChangeKind.Removed:
                        _entryRemoved?.Invoke(data);
                        break;
                }
            }
        }

        private static TranscriptEntryRelayData ToRelayData(TranscriptEntry entry, bool removed, bool isReplay)
        {
            TranscriptSpeaker speaker = entry.Speaker;
            string speakerId = speaker?.Type == TranscriptSpeakerType.Player && !string.IsNullOrEmpty(speaker.SpeakerId)
                ? speaker.SpeakerId
                : speaker?.Id;
            return new TranscriptEntryRelayData(
                entry.Id,
                removed ? string.Empty : entry.Text,
                speaker?.Type ?? TranscriptSpeakerType.System,
                speakerId,
                speaker?.DisplayName,
                speaker?.ParticipantId,
                entry.Outcome,
                entry.IsFinal,
                isReplay,
                entry.Correlation.ConversationLineId,
                entry.Order);
        }

        private void LogConfigurationWarning()
        {
            if (_loggedTargetWarning) return;

            string warning = GetConfigurationWarning();
            if (string.IsNullOrWhiteSpace(warning)) warning = MissingActiveManager;

            ConvaiLogger.Warning(warning, LogCategory.Events, this);
            _loggedTargetWarning = true;
        }
    }
}
