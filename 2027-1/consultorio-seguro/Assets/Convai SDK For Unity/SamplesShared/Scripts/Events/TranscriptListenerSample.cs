using System;
using Convai.Domain.Models;
using Convai.Runtime.Components;
using Convai.Runtime.Facades;
using TMPro;
using UnityEngine;

namespace Convai.Sample.Events
{
    /// <summary>
    ///     Newcomer-facing sample that shows the two transcript subscriptions: every change, or only finalized
    ///     entries. Either way the label is assigned the entry's complete text, as plain text.
    /// </summary>
    /// <remarks>
    ///     Like the shipped transcript views, it follows the player's Transcript setting: while transcript
    ///     presentation is off it unsubscribes and empties the label, and turning it back on replays the history.
    ///     It binds to whichever ConvaiManager is active, and rebinds when that changes.
    /// </remarks>
    public sealed class TranscriptListenerSample : MonoBehaviour
    {
        [SerializeField] private TMP_Text transcriptText;
        [SerializeField] private string filterCharacterId;

        [SerializeField] private bool finalizedOnly = true;

        private ConvaiTranscripts _boundTranscripts;
        private IDisposable _subscription;

        private void OnEnable()
        {
            // Transcript text is model and speech-to-text output; markup in it must not be interpreted.
            if (transcriptText != null) transcriptText.richText = false;
            Bind(ResolveTranscripts());
        }

        // The manager can come up, or be replaced, after this component is enabled.
        private void LateUpdate() => Bind(ResolveTranscripts());

        private void OnDisable() => Unbind();

        private static ConvaiTranscripts ResolveTranscripts()
        {
            ConvaiManager manager = ConvaiManager.ActiveManager;
            return manager != null && manager.TryGetTranscripts(out ConvaiTranscripts transcripts)
                ? transcripts
                : null;
        }

        internal void Bind(ConvaiTranscripts transcripts)
        {
            if (ReferenceEquals(transcripts, _boundTranscripts)) return;

            Unbind();
            if (transcripts == null) return;

            _boundTranscripts = transcripts;
            _boundTranscripts.PresentationEnabledChanged += ApplyPresentationEnabled;
            ApplyPresentationEnabled(_boundTranscripts.IsPresentationEnabled);
        }

        private void Unbind()
        {
            if (_boundTranscripts != null)
                _boundTranscripts.PresentationEnabledChanged -= ApplyPresentationEnabled;
            _boundTranscripts = null;
            ApplyPresentationEnabled(false);
        }

        private void ApplyPresentationEnabled(bool enabled)
        {
            _subscription?.Dispose();
            _subscription = null;
            if (transcriptText != null) transcriptText.text = string.Empty;
            if (!enabled || _boundTranscripts == null) return;

            var options = new TranscriptSubscriptionOptions
            {
                Replay = true,
                SpeakerType = TranscriptSpeakerType.Character,
                SpeakerId = string.IsNullOrWhiteSpace(filterCharacterId) ? null : filterCharacterId
            };

            _subscription = finalizedOnly
                ? _boundTranscripts.SubscribeFinalized(ShowEntry, options)
                : _boundTranscripts.Subscribe(OnTranscriptChanges, options);
        }

        private void OnTranscriptChanges(TranscriptChangeBatch batch)
        {
            foreach (TranscriptChange change in batch.Changes)
            {
                if (change.Kind == TranscriptChangeKind.Reset && transcriptText != null)
                    transcriptText.text = string.Empty;
                else
                    ShowEntry(change);
            }
        }

        private void ShowEntry(TranscriptChange change)
        {
            TranscriptEntry entry = change?.Entry;
            if (entry == null || transcriptText == null) return;

            string speaker = string.IsNullOrWhiteSpace(entry.Speaker?.DisplayName)
                ? entry.Speaker?.Type.ToString() ?? "Transcript"
                : entry.Speaker.DisplayName;
            transcriptText.text = $"{speaker}: {entry.Text}";
        }
    }
}
