using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Domain.Models;
using Convai.Runtime.Logging;
using Convai.Runtime.Transcripts;
using Newtonsoft.Json;

namespace Convai.Runtime.Facades
{
    /// <summary>
    ///     Unity-owned transcript history and caption facade exposed from <c>ConvaiManager.Transcripts</c>.
    /// </summary>
    /// <remarks>
    ///     A renderer subscribes with <see cref="Subscribe" />, clears everything on
    ///     <see cref="TranscriptChangeKind.Reset" />, upserts a row by <see cref="TranscriptEntry.Id" /> and assigns
    ///     <see cref="TranscriptEntry.Text" /> for every other change, and removes the row on
    ///     <see cref="TranscriptChangeKind.Removed" />.
    ///     <para>
    ///         Delivery: call the subscription methods, <see cref="ClearHistory" /> and a subscription's
    ///         <c>Dispose</c> on Unity's main thread; reads work from any thread. Each callback runs isolated: an
    ///         exception it throws is logged and every other subscriber still receives the change. A change caused
    ///         from inside a callback (a sent message, <see cref="ClearHistory" />) is delivered after the current
    ///         batch has reached every subscriber. A subscription disposed inside a callback receives nothing
    ///         further.
    ///     </para>
    /// </remarks>
    public sealed class ConvaiTranscripts : IDisposable
    {
        private const int MaxPageSize = 200;

        private readonly IRoomTranscriptEngine _engine;
        private readonly IUnityScheduler _scheduler;
        private readonly List<Subscription> _subscriptions = new();
        private readonly List<CaptionSubscription> _captionSubscriptions = new();
        private readonly Dictionary<string, TranscriptCaption> _lastCaptionsByActor = new();

        // Deliveries that arrive while another one runs (a callback sent text or cleared the history) wait here and
        // run in arrival order once it has reached every subscriber.
        private readonly Queue<PendingDelivery> _pending = new();
        private bool _delivering;
        private TranscriptChangeBatch _deliveringBatch;
        private long _captionCursor;

        // The last entry published per visible id, and the ids whose Finalized change was sent.
        private readonly Dictionary<string, TranscriptEntry> _published = new(StringComparer.Ordinal);
        private readonly HashSet<string> _finalized = new(StringComparer.Ordinal);
        private readonly object _timelineGate = new();
        private TranscriptTimelineMapper _timelineMapper = new();
        private bool _clearing;
        private bool _disposed;

        /// <param name="scheduler">
        ///     Tells which thread is Unity's main thread. Without one, as in plain Edit Mode tests, any thread is
        ///     accepted.
        /// </param>
        internal ConvaiTranscripts(IRoomTranscriptEngine engine, IUnityScheduler scheduler = null)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _scheduler = scheduler;
            foreach (TranscriptEntry entry in CurrentTimeline.Entries)
                MarkPublished(entry);
            _engine.Changed += HandleEngineChanged;
            _engine.CaptionsChanged += HandleCaptionsChanged;
            TranscriptCaptionSnapshot captions = _engine.CurrentCaptions;
            _captionCursor = captions.Cursor;
            foreach (TranscriptCaption caption in captions.Captions)
                _lastCaptionsByActor[CaptionKey(caption)] = caption;
        }

        /// <summary>
        ///     The current history. Reads are synchronized with change-batch mapping and disposal; after
        ///     disposal, reads remain available without retaining a mapper cache. Subscription and
        ///     presentation operations remain owned by the Unity thread.
        /// </summary>
        public TranscriptTimeline CurrentTimeline
        {
            get
            {
                TranscriptTimelineSnapshot snapshot = _engine.CurrentTimeline;
                lock (_timelineGate)
                    return (_timelineMapper ?? new TranscriptTimelineMapper()).Map(snapshot);
            }
        }

        /// <summary>
        ///     The latest captions, both open and final, at most one per speaker, for polling. Views choose how long
        ///     to display final captions. Reads work from any thread. To follow captions as they change, use
        ///     <see cref="SubscribeCaptions" />.
        /// </summary>
        public TranscriptCaptionSnapshot CurrentCaptions => _engine.CurrentCaptions;

        /// <summary>
        ///     Counts that describe the retained history: entries, their text length, open and truncated entries, and
        ///     entries evicted to stay within the retention limits. Computed on each read; works from any thread.
        /// </summary>
        public TranscriptHealth Health
        {
            get
            {
                IReadOnlyList<TranscriptEntry> entries = CurrentTimeline.Entries;
                int open = 0;
                int truncated = 0;
                long textLength = 0;
                for (int i = 0; i < entries.Count; i++)
                {
                    TranscriptEntry entry = entries[i];
                    if (!entry.IsFinal) open++;
                    if ((entry.Flags & TranscriptEntryFlags.Truncated) != 0) truncated++;
                    textLength += entry.Text.Length;
                }

                return new TranscriptHealth(entries.Count, textLength, open, truncated, _engine.EvictedEntryCount);
            }
        }

        /// <summary>
        ///     Whether shipped transcript presentation components should render transcript updates.
        ///     Canonical room history continues recording while presentation is disabled.
        /// </summary>
        public bool IsPresentationEnabled { get; private set; } = true;

        public event Action<bool> PresentationEnabledChanged;

        /// <summary>
        ///     Returns one page of matching entries: the newest ones, or the ones just before
        ///     <see cref="TranscriptQuery.BeforeOrder" />.
        /// </summary>
        public TranscriptPage GetEntries(TranscriptQuery query = null)
        {
            query ??= new TranscriptQuery();
            TranscriptTimeline timeline = CurrentTimeline;
            int limit = Math.Clamp(query.Limit, 1, MaxPageSize);
            IReadOnlyList<TranscriptEntry> entries = timeline.Entries;
            var page = new List<TranscriptEntry>(Math.Min(limit, entries.Count));
            bool hasMore = false;

            for (int i = entries.Count - 1; i >= 0; i--)
            {
                if (!query.Matches(entries[i])) continue;
                if (page.Count == limit)
                {
                    hasMore = true;
                    break;
                }

                page.Add(entries[i]);
            }

            page.Reverse();
            return new TranscriptPage(
                page,
                timeline.Version,
                hasMore,
                hasMore ? page[0].Order : (long?)null,
                !hasMore);
        }

        public bool TryGetEntry(string entryId, out TranscriptEntry entry) =>
            CurrentTimeline.TryGetEntry(entryId, out entry);

        /// <summary>
        ///     Delivers one batch per history change. By default the current history is replayed first as one
        ///     batch of <see cref="TranscriptChangeKind.Added" /> changes marked
        ///     <see cref="TranscriptChangeOrigin.Replay" />; live batches already covered by the replay are skipped.
        ///     <see cref="TranscriptChangeKind.Reset" /> reaches every subscriber regardless of filters. Called
        ///     inside a callback, the replay shows the history as of the batch being delivered, and the batches
        ///     queued behind it follow. The subscription is registered before its replay, so a callback that throws
        ///     during the replay is logged like any other and still receives every later batch.
        /// </summary>
        /// <exception cref="InvalidOperationException">Called off Unity's main thread.</exception>
        public IDisposable Subscribe(
            Action<TranscriptChangeBatch> callback,
            TranscriptSubscriptionOptions options = null)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            AssertMainThread("ConvaiTranscripts.Subscribe");
            if (_disposed) return InertSubscription.Instance;

            TranscriptSubscriptionOptions effectiveOptions = (options ?? new TranscriptSubscriptionOptions()).Copy();
            TranscriptTimeline timeline = ReplayTimeline();
            var subscription = new Subscription(this, effectiveOptions, timeline.Version, callback, null);
            _subscriptions.Add(subscription);
            if (!(effectiveOptions.Replay ?? true)) return subscription;

            List<TranscriptChange> replay = null;
            foreach (TranscriptEntry entry in timeline.Entries)
            {
                if (!effectiveOptions.Matches(entry)) continue;
                (replay ??= new List<TranscriptChange>()).Add(new TranscriptChange(
                    TranscriptChangeKind.Added,
                    entry,
                    entry.Id,
                    timeline.Version,
                    TranscriptChangeOrigin.Replay));
            }

            if (replay == null) return subscription;

            bool owner = BeginDelivery();
            try
            {
                subscription.Invoke(new TranscriptChangeBatch(timeline, replay, timeline.Version));
            }
            finally
            {
                EndDelivery(owner);
            }

            return subscription;
        }

        /// <summary>
        ///     Delivers each entry once, when it becomes final. Replay is off by default; with
        ///     <see cref="TranscriptSubscriptionOptions.Replay" /> set, entries that are already final arrive first,
        ///     marked <see cref="TranscriptChangeOrigin.Replay" />. Corrections and later outcome updates are not
        ///     delivered here; use <see cref="Subscribe" /> for those.
        /// </summary>
        /// <exception cref="InvalidOperationException">Called off Unity's main thread.</exception>
        public IDisposable SubscribeFinalized(
            Action<TranscriptChange> callback,
            TranscriptSubscriptionOptions options = null)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            AssertMainThread("ConvaiTranscripts.SubscribeFinalized");
            if (_disposed) return InertSubscription.Instance;

            TranscriptSubscriptionOptions effectiveOptions = (options ?? new TranscriptSubscriptionOptions()).Copy();
            TranscriptTimeline timeline = ReplayTimeline();
            var subscription = new Subscription(this, effectiveOptions, timeline.Version, null, callback);
            _subscriptions.Add(subscription);
            if (effectiveOptions.Replay != true) return subscription;

            bool owner = BeginDelivery();
            try
            {
                foreach (TranscriptEntry entry in timeline.Entries)
                {
                    if (subscription.IsDisposed) break;
                    if (!entry.IsFinal || !effectiveOptions.Matches(entry)) continue;
                    subscription.Invoke(new TranscriptChange(
                        TranscriptChangeKind.Finalized,
                        entry,
                        entry.Id,
                        timeline.Version,
                        TranscriptChangeOrigin.Replay));
                }
            }
            finally
            {
                EndDelivery(owner);
            }

            return subscription;
        }

        /// <summary>
        ///     Subscribes to live captions: the player's speech as it is recognised, and each character's reply one
        ///     sentence at a time as the character speaks it. Use <see cref="Subscribe" /> for chat history.
        /// </summary>
        /// <remarks>
        ///     A caption still being spoken that goes away, as when <see cref="ClearHistory" /> runs, arrives once
        ///     more as <see cref="TranscriptCaptionState.Cleared" /> so a view can take it down. Every subscription
        ///     that could have shown the open caption receives it, whatever its
        ///     <see cref="TranscriptCaptionSubscriptionOptions.IncludeFinal" />.
        /// </remarks>
        /// <exception cref="InvalidOperationException">Called off Unity's main thread.</exception>
        public IDisposable SubscribeCaptions(
            Action<TranscriptCaption> callback,
            TranscriptCaptionSubscriptionOptions options = null)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            AssertMainThread("ConvaiTranscripts.SubscribeCaptions");
            if (_disposed) return InertSubscription.Instance;

            TranscriptCaptionSubscriptionOptions effectiveOptions =
                (options ?? new TranscriptCaptionSubscriptionOptions()).Copy();
            // Inside a callback the replay is what this facade has delivered so far, and the captions queued behind
            // it follow, as for Subscribe.
            TranscriptCaptionSnapshot current = _delivering ? null : CurrentCaptions;
            IEnumerable<TranscriptCaption> replay = current?.Captions ?? _lastCaptionsByActor.Values.ToArray();
            var subscription = new CaptionSubscription(this, callback, effectiveOptions,
                current?.Cursor ?? _captionCursor);
            _captionSubscriptions.Add(subscription);
            if (!effectiveOptions.Replay) return subscription;

            bool owner = BeginDelivery();
            try
            {
                foreach (TranscriptCaption caption in replay.Where(effectiveOptions.Matches))
                    subscription.Invoke(caption);
            }
            finally
            {
                EndDelivery(owner);
            }

            return subscription;
        }

        /// <summary>
        ///     Removes every entry from the history and delivers one <see cref="TranscriptChangeKind.Reset" />
        ///     with <see cref="TranscriptResetReason.Cleared" />. Called inside a callback, the history clears at
        ///     once and the Reset follows the batch being delivered. Does nothing once this facade is disposed.
        /// </summary>
        /// <exception cref="InvalidOperationException">Called off Unity's main thread.</exception>
        public void ClearHistory()
        {
            AssertMainThread("ConvaiTranscripts.ClearHistory");
            if (_disposed) return;

            // Owning delivery queues what the engine's clear publishes (its captions), so a change a caption
            // callback causes is mapped after the clear instead of being dropped with the clear's own batch.
            bool owner = BeginDelivery();
            try
            {
                _clearing = true;
                try
                {
                    _engine.Clear();
                }
                finally
                {
                    _clearing = false;
                }

                TranscriptTimelineSnapshot snapshot = _engine.CurrentTimeline;
                TranscriptChangeBatch reset;
                lock (_timelineGate)
                {
                    if (_disposed) return;

                    TranscriptTimeline timeline = _timelineMapper.Map(snapshot);
                    _published.Clear();
                    _finalized.Clear();
                    var changes = new List<TranscriptChange>
                    {
                        new TranscriptChange(TranscriptChangeKind.Reset, null, null, timeline.Version,
                            TranscriptChangeOrigin.Live, TranscriptResetReason.Cleared)
                    };
                    foreach (TranscriptEntry entry in timeline.Entries)
                    {
                        MarkPublished(entry);
                        changes.Add(new TranscriptChange(
                            TranscriptChangeKind.Added, entry, entry.Id, timeline.Version, TranscriptChangeOrigin.Live));
                    }

                    reset = new TranscriptChangeBatch(timeline, changes, timeline.Version);
                }

                _pending.Enqueue(new PendingDelivery(reset, null));
            }
            finally
            {
                EndDelivery(owner);
            }
        }

        internal void SetPresentationEnabled(bool enabled)
        {
            if (_disposed || IsPresentationEnabled == enabled) return;

            IsPresentationEnabled = enabled;
            InvokeIsolated(PresentationEnabledChanged, enabled);
        }

        /// <summary>
        ///     Exports matching entries in order. By default only final entries are exported, as plain text.
        /// </summary>
        public string Export(TranscriptExportOptions options = null)
        {
            options ??= new TranscriptExportOptions();
            TranscriptEntry[] entries = CurrentTimeline.Entries.Where(options.Matches).ToArray();

            return options.Format switch
            {
                TranscriptExportFormat.Json => ExportJson(entries),
                TranscriptExportFormat.Markdown => ExportMarkdown(entries),
                _ => ExportPlainText(entries)
            };
        }

        public void Dispose()
        {
            lock (_timelineGate)
            {
                if (_disposed) return;
                _disposed = true;
                _timelineMapper = null;
                _published.Clear();
                _finalized.Clear();
            }

            _engine.Changed -= HandleEngineChanged;
            _engine.CaptionsChanged -= HandleCaptionsChanged;
            // A batch being delivered right now stops at the next subscriber.
            foreach (Subscription subscription in _subscriptions) subscription.IsDisposed = true;
            foreach (CaptionSubscription subscription in _captionSubscriptions) subscription.IsDisposed = true;
            _subscriptions.Clear();
            _captionSubscriptions.Clear();
            _lastCaptionsByActor.Clear();
            _pending.Clear();
        }

        private void HandleEngineChanged(TranscriptUpdateBatch batch)
        {
            // ClearHistory publishes its own Reset once the engine has cleared.
            if (_clearing) return;

            TranscriptChangeBatch changeBatch;
            lock (_timelineGate)
            {
                if (_disposed) return;
                changeBatch = ToChangeBatch(batch);
            }

            if (changeBatch != null) Enqueue(new PendingDelivery(changeBatch, null));
        }

        private TranscriptChangeBatch ToChangeBatch(TranscriptUpdateBatch batch)
        {
            TranscriptTimeline timeline = _timelineMapper.Map(batch.Timeline);
            long version = timeline.Version;
            List<TranscriptChange> changes = null;

            void Add(TranscriptChangeKind kind, TranscriptEntry entry, string id, TranscriptEntry previous = null) =>
                (changes ??= new List<TranscriptChange>()).Add(new TranscriptChange(
                    kind, entry, id, version, TranscriptChangeOrigin.Live, null, previous));

            for (int i = 0; i < batch.ChangedTurns.Count; i++)
            {
                TranscriptTurnSnapshot turn = batch.ChangedTurns[i];
                // Reuses the entry the timeline mapping already produced for this exact snapshot, so
                // change.Entry and the timeline entry are one object.
                TranscriptEntry entry = _timelineMapper.MapChangedEntry(batch.Timeline, turn);
                string id = turn.TurnId;

                if (entry == null)
                {
                    if (Unpublish(id, out TranscriptEntry removed)) Add(TranscriptChangeKind.Removed, null, id, removed);
                    continue;
                }

                if (!_published.TryGetValue(id, out TranscriptEntry previous))
                {
                    _published[id] = entry;
                    Add(TranscriptChangeKind.Added, entry, id);
                    if (entry.IsFinal && _finalized.Add(id)) Add(TranscriptChangeKind.Finalized, entry, id);
                    continue;
                }

                if (previous.Revision == entry.Revision) continue;

                _published[id] = entry;
                if (entry.IsFinal && _finalized.Add(id))
                    Add(TranscriptChangeKind.Finalized, entry, id);
                else if (_finalized.Contains(id) && !string.Equals(previous.Text, entry.Text, StringComparison.Ordinal))
                    Add(TranscriptChangeKind.Corrected, entry, id);
                else
                    Add(TranscriptChangeKind.Updated, entry, id);
            }

            for (int i = 0; i < batch.RemovedTurnIds.Count; i++)
            {
                string id = batch.RemovedTurnIds[i];
                if (Unpublish(id, out TranscriptEntry removed)) Add(TranscriptChangeKind.Removed, null, id, removed);
            }

            return changes == null ? null : new TranscriptChangeBatch(timeline, changes, version);
        }

        private void MarkPublished(TranscriptEntry entry)
        {
            _published[entry.Id] = entry;
            if (entry.IsFinal) _finalized.Add(entry.Id);
        }

        private bool Unpublish(string id, out TranscriptEntry removed)
        {
            if (!_published.Remove(id, out removed)) return false;
            _finalized.Remove(id);
            return true;
        }

        private void AssertMainThread(string operation)
        {
            if (_scheduler != null && !_scheduler.IsMainThread())
                throw new InvalidOperationException($"{operation} must be called on Unity's main thread.");
        }

        // A subscription made inside a callback replays the history as of the batch being delivered; the batches
        // queued behind it are newer than its watermark and reach it next.
        private TranscriptTimeline ReplayTimeline() => _deliveringBatch?.Timeline ?? CurrentTimeline;

        private void Enqueue(PendingDelivery delivery)
        {
            _pending.Enqueue(delivery);
            EndDelivery(BeginDelivery());
        }

        /// <summary>Returns whether this call owns delivery; only the owner drains the queue.</summary>
        private bool BeginDelivery()
        {
            if (_delivering) return false;
            _delivering = true;
            return true;
        }

        private void EndDelivery(bool owner)
        {
            if (!owner) return;

            try
            {
                while (_pending.Count > 0)
                {
                    PendingDelivery next = _pending.Dequeue();
                    if (next.Batch != null)
                    {
                        _deliveringBatch = next.Batch;
                        foreach (Subscription subscription in _subscriptions.ToArray())
                            subscription.Deliver(next.Batch);
                        _deliveringBatch = null;
                    }
                    else
                    {
                        DeliverCaptions(next.Captions);
                    }
                }
            }
            finally
            {
                _deliveringBatch = null;
                _delivering = false;
            }
        }

        // Names the subscriber by its declaring type and the exception by its type and stack trace: the message
        // could carry transcript text.
        private static void ReportSubscriberFailure(Delegate callback, Exception exception) =>
            ConvaiLogger.Error(
                $"[ConvaiTranscripts] A subscriber in {callback.Method.DeclaringType?.FullName ?? "<unknown>"} threw " +
                $"{exception.GetType().Name}; the other subscribers still received the change.\n" +
                exception.StackTrace,
                LogCategory.Events);

        private static void InvokeIsolated<T>(Action<T> handlers, T value)
        {
            if (handlers == null) return;

            foreach (Action<T> handler in handlers.GetInvocationList())
            {
                try
                {
                    handler(value);
                }
                catch (Exception exception)
                {
                    ReportSubscriberFailure(handler, exception);
                }
            }
        }

        private void RemoveSubscription(Subscription subscription) => _subscriptions.Remove(subscription);

        private void HandleCaptionsChanged(TranscriptCaptionSnapshot snapshot)
        {
            if (snapshot == null || _disposed) return;
            Enqueue(new PendingDelivery(null, snapshot));
        }

        private void DeliverCaptions(TranscriptCaptionSnapshot snapshot)
        {
            // A snapshot published after a newer one (its event's delivery caused the newer one) is stale.
            if (snapshot.Cursor <= _captionCursor) return;

            var currentKeys = new HashSet<string>(snapshot.Captions.Select(CaptionKey));
            foreach (string staleKey in _lastCaptionsByActor.Keys.Where(key => !currentKeys.Contains(key)).ToArray())
            {
                // Sent before the new captions, so a view keyed by speaker never takes down a caption that replaced
                // the stale one.
                if (_lastCaptionsByActor.Remove(staleKey, out TranscriptCaption stale) && !stale.IsFinal)
                    DeliverCleared(stale, snapshot.Cursor);
            }

            foreach (TranscriptCaption caption in snapshot.Captions)
            {
                string key = CaptionKey(caption);
                if (_lastCaptionsByActor.TryGetValue(key, out TranscriptCaption previous) &&
                    string.Equals(previous.TurnId, caption.TurnId, StringComparison.Ordinal) &&
                    string.Equals(previous.Text, caption.Text, StringComparison.Ordinal) &&
                    previous.State == caption.State)
                    continue;

                _lastCaptionsByActor[key] = caption;
                foreach (CaptionSubscription subscription in _captionSubscriptions.ToArray())
                {
                    // At or below the watermark, the caption was part of the subscriber's replay.
                    if (snapshot.Cursor <= subscription.Watermark || !subscription.Options.Matches(caption)) continue;
                    subscription.Invoke(caption);
                }
            }

            // Set last: a subscription made inside one of these callbacks replays the captions delivered so far and
            // receives the rest of this snapshot.
            _captionCursor = snapshot.Cursor;
        }

        // A caption that went away while still being spoken would otherwise stay on screen, since a view only takes
        // a caption down once it is final. Every subscription that could have shown the open caption receives this
        // removal, so the filter is matched against the open caption and IncludeFinal does not apply.
        private void DeliverCleared(TranscriptCaption stale, long cursor)
        {
            var cleared = new TranscriptCaption(stale.TurnId, stale.Speaker, stale.Text,
                TranscriptCaptionState.Cleared, stale.UpdatedAtUtc, stale.Timing);
            foreach (CaptionSubscription subscription in _captionSubscriptions.ToArray())
            {
                if (cursor <= subscription.Watermark || !subscription.Options.Matches(stale)) continue;
                subscription.Invoke(cleared);
            }
        }

        private void RemoveCaptionSubscription(CaptionSubscription subscription) =>
            _captionSubscriptions.Remove(subscription);

        // One caption per speaker: a view that keeps one cue per speaker keys its cues with this too.
        internal static string CaptionKey(TranscriptCaption caption) =>
            !string.IsNullOrWhiteSpace(caption.Speaker?.ParticipantId)
                ? $"{caption.Speaker?.Type}:participant:{caption.Speaker.ParticipantId}"
                : $"{caption.Speaker?.Type}:actor:{caption.Speaker?.Id}";

        private static string SpeakerLabel(TranscriptEntry entry) =>
            string.IsNullOrWhiteSpace(entry.Speaker?.DisplayName)
                ? entry.Speaker?.Type.ToString() ?? "Unknown"
                : entry.Speaker.DisplayName;

        private static string ExportPlainText(IEnumerable<TranscriptEntry> entries)
        {
            var builder = new StringBuilder();
            foreach (TranscriptEntry entry in entries)
                builder.AppendLine($"{SpeakerLabel(entry)}: {entry.Text}");

            return builder.ToString();
        }

        private static string ExportMarkdown(IEnumerable<TranscriptEntry> entries)
        {
            var builder = new StringBuilder();
            foreach (TranscriptEntry entry in entries)
            {
                builder.Append("**").Append(EscapeMarkdown(SpeakerLabel(entry))).Append(":** ");
                builder.AppendLine(EscapeMarkdown(entry.Text));
                builder.AppendLine();
            }

            return builder.ToString();
        }

        private static string EscapeMarkdown(string text)
        {
            // CommonMark accepts a backslash before any ASCII punctuation, so escaping all of it also stops
            // line-start lists, headings and setext underlines in multi-line text.
            var builder = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c < 128 && (char.IsPunctuation(c) || char.IsSymbol(c))) builder.Append('\\');
                builder.Append(c);
            }

            return builder.ToString();
        }

        private static string ExportJson(IEnumerable<TranscriptEntry> entries)
        {
            var text = new StringWriter(CultureInfo.InvariantCulture);
            using (var json = new JsonTextWriter(text) { Formatting = Formatting.Indented })
            {
                json.WriteStartObject();
                json.WritePropertyName("schemaVersion");
                json.WriteValue(1);
                json.WritePropertyName("entries");
                json.WriteStartArray();
                foreach (TranscriptEntry entry in entries)
                {
                    json.WriteStartObject();
                    WriteString(json, "id", entry.Id);
                    json.WritePropertyName("order");
                    json.WriteValue(entry.Order);
                    json.WritePropertyName("speaker");
                    json.WriteStartObject();
                    WriteString(json, "type", entry.Speaker?.Type.ToString());
                    WriteString(json, "id", entry.Speaker?.Id);
                    WriteString(json, "name", entry.Speaker?.DisplayName);
                    json.WriteEndObject();
                    WriteString(json, "source", entry.Source.ToString());
                    WriteString(json, "text", entry.Text);
                    json.WritePropertyName("isFinal");
                    json.WriteValue(entry.IsFinal);
                    WriteString(json, "outcome", entry.Outcome.ToString());
                    WriteString(json, "createdAtUtc", entry.CreatedAtUtc.ToString("o", CultureInfo.InvariantCulture));
                    WriteString(json, "updatedAtUtc", entry.UpdatedAtUtc.ToString("o", CultureInfo.InvariantCulture));
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                json.WriteEndObject();
            }

            return text.ToString();
        }

        private static void WriteString(JsonWriter json, string name, string value)
        {
            json.WritePropertyName(name);
            json.WriteValue(value ?? string.Empty);
        }

        private sealed class Subscription : IDisposable
        {
            private readonly Action<TranscriptChangeBatch> _onBatch;
            private readonly Action<TranscriptChange> _onFinalized;
            private readonly ConvaiTranscripts _owner;
            private readonly TranscriptSubscriptionOptions _options;
            private readonly long _watermark;

            public Subscription(
                ConvaiTranscripts owner,
                TranscriptSubscriptionOptions options,
                long watermark,
                Action<TranscriptChangeBatch> onBatch,
                Action<TranscriptChange> onFinalized)
            {
                _owner = owner;
                _options = options;
                _watermark = watermark;
                _onBatch = onBatch;
                _onFinalized = onFinalized;
            }

            public bool IsDisposed { get; set; }

            public void Deliver(TranscriptChangeBatch batch)
            {
                // Anything at or below the watermark was already part of this subscriber's replay.
                if (IsDisposed || batch.Version <= _watermark) return;

                if (_onFinalized != null)
                {
                    foreach (TranscriptChange change in batch.Changes)
                    {
                        if (change.Kind == TranscriptChangeKind.Finalized && _options.Matches(change.Entry))
                            Invoke(change);
                    }

                    return;
                }

                if (_options.MatchesEverything)
                {
                    Invoke(batch);
                    return;
                }

                List<TranscriptChange> filtered = null;
                foreach (TranscriptChange change in batch.Changes)
                {
                    bool accepted = change.Kind switch
                    {
                        TranscriptChangeKind.Reset => true,
                        TranscriptChangeKind.Removed => _options.Matches(change.PreviousEntry),
                        _ => _options.Matches(change.Entry)
                    };
                    if (accepted) (filtered ??= new List<TranscriptChange>()).Add(change);
                }

                if (filtered != null) Invoke(new TranscriptChangeBatch(batch.Timeline, filtered, batch.Version));
            }

            public void Invoke(TranscriptChangeBatch batch)
            {
                if (IsDisposed) return;
                try
                {
                    _onBatch(batch);
                }
                catch (Exception exception)
                {
                    ReportSubscriberFailure(_onBatch, exception);
                }
            }

            public void Invoke(TranscriptChange change)
            {
                if (IsDisposed) return;
                try
                {
                    _onFinalized(change);
                }
                catch (Exception exception)
                {
                    ReportSubscriberFailure(_onFinalized, exception);
                }
            }

            public void Dispose()
            {
                if (IsDisposed) return;
                _owner.AssertMainThread("Disposing a transcript subscription");
                IsDisposed = true;
                _owner.RemoveSubscription(this);
            }
        }

        private sealed class CaptionSubscription : IDisposable
        {
            private readonly Action<TranscriptCaption> _callback;
            private readonly ConvaiTranscripts _owner;

            public CaptionSubscription(
                ConvaiTranscripts owner,
                Action<TranscriptCaption> callback,
                TranscriptCaptionSubscriptionOptions options,
                long watermark)
            {
                _owner = owner;
                _callback = callback;
                Options = options;
                Watermark = watermark;
            }

            public TranscriptCaptionSubscriptionOptions Options { get; }
            public long Watermark { get; }
            public bool IsDisposed { get; set; }

            public void Invoke(TranscriptCaption caption)
            {
                if (IsDisposed) return;
                try
                {
                    _callback(caption);
                }
                catch (Exception exception)
                {
                    ReportSubscriberFailure(_callback, exception);
                }
            }

            public void Dispose()
            {
                if (IsDisposed) return;
                _owner.AssertMainThread("Disposing a caption subscription");
                IsDisposed = true;
                _owner.RemoveCaptionSubscription(this);
            }
        }

        private sealed class InertSubscription : IDisposable
        {
            public static readonly InertSubscription Instance = new();

            public void Dispose() { }
        }

        private readonly struct PendingDelivery
        {
            public PendingDelivery(TranscriptChangeBatch batch, TranscriptCaptionSnapshot captions)
            {
                Batch = batch;
                Captions = captions;
            }

            public TranscriptChangeBatch Batch { get; }
            public TranscriptCaptionSnapshot Captions { get; }
        }
    }
}
