using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Convai.Domain.Abstractions;
using Convai.Domain.DomainEvents.Narrative;
using Convai.Domain.Logging;
using Convai.Runtime.NarrativeDesign;
using Convai.Runtime.Room;
using Convai.Runtime.Utilities;

namespace Convai.Runtime.Components
{
    public partial class ConvaiCharacter
    {
        private sealed class CharacterNarrativeDesignFacade : IConvaiNarrativeDesign
        {
            /// <summary>How many triggers a character holds while it cannot send them; the oldest go first.</summary>
            internal const int MaxHeldTriggers = 16;

            private readonly ConvaiCharacter _owner;
            private readonly Dictionary<string, string> _templateKeys = new();
            private readonly Queue<ConvaiNarrativeTriggerInvocation> _pendingTriggers = new();
            private readonly object _lock = new();
            private bool _hasPendingTemplateKeySync;
            private bool _warnedHeldTriggersDropped;
            private NarrativeSectionData _currentSectionData;

            public CharacterNarrativeDesignFacade(ConvaiCharacter owner) =>
                _owner = owner ?? throw new ArgumentNullException(nameof(owner));

            public IReadOnlyDictionary<string, string> TemplateKeys => _templateKeys;

            public string CurrentSectionId => _currentSectionData?.SectionId ?? string.Empty;

            public NarrativeSectionData CurrentSectionData => _currentSectionData;

            public event Action<string, string> OnSectionChanged;

            public event Action<NarrativeSectionData> OnSectionDataReceived;

            public event Action<ConvaiNarrativeTriggerInvocation> OnTriggerInvoked;

            public bool SetTemplateKey(string key, string value)
            {
                if (!TryValidateTemplateKey(key)) return false;

                bool canSend = SendHeld();
                lock (_lock)
                {
                    _templateKeys[key] = value ?? string.Empty;
                }

                return SendOrHoldTemplateKeys(canSend);
            }

            public bool SetTemplateKeys(IReadOnlyDictionary<string, string> keys)
            {
                if (keys == null || keys.Count == 0)
                {
                    _owner.Logger?.Warning(
                        $"[{_owner._characterName}] Cannot update empty narrative template keys");
                    return false;
                }

                bool canSend = SendHeld();
                bool changed = false;
                lock (_lock)
                {
                    foreach (KeyValuePair<string, string> kvp in keys)
                    {
                        if (!TryValidateTemplateKey(kvp.Key)) continue;

                        _templateKeys[kvp.Key] = kvp.Value ?? string.Empty;
                        changed = true;
                    }
                }

                return changed && SendOrHoldTemplateKeys(canSend);
            }

            public bool InvokeTrigger(string triggerName)
            {
                if (!TryCreateRequest(
                        () => ConvaiNarrativeTriggerRequest.SavedTrigger(triggerName),
                        "Narrative trigger name cannot be empty",
                        out ConvaiNarrativeTriggerRequest request))
                    return false;

                return EnqueueOrSend(request);
            }

            public bool InvokeEvent(string eventMessage)
            {
                if (!TryCreateRequest(
                        () => ConvaiNarrativeTriggerRequest.InlineEvent(eventMessage),
                        "Narrative event message cannot be empty",
                        out ConvaiNarrativeTriggerRequest request))
                    return false;

                return EnqueueOrSend(request);
            }

            public bool InvokeSpeech(string speechText)
            {
                if (!TryCreateRequest(
                        () => ConvaiNarrativeTriggerRequest.ScriptedSpeech(speechText),
                        "Narrative speech text cannot be empty",
                        out ConvaiNarrativeTriggerRequest request))
                    return false;

                return EnqueueOrSend(request);
            }

            private bool TryCreateRequest(
                Func<ConvaiNarrativeTriggerRequest> create,
                string warning,
                out ConvaiNarrativeTriggerRequest request)
            {
                try
                {
                    request = create();
                    return true;
                }
                catch (ArgumentException)
                {
                    _owner.Logger?.Warning(
                        $"[{_owner._characterName}] {warning}");
                    request = default;
                    return false;
                }
            }

            // A trigger that cannot go out yet is held and counts as accepted, like one invoked before the character
            // is in conversation; only one the connected room refused is not.
            private bool EnqueueOrSend(ConvaiNarrativeTriggerRequest request)
            {
                if (SendHeld())
                {
                    var invocation = new ConvaiNarrativeTriggerInvocation(request, false);
                    ServerCommandStatus? unsent = SendTriggerInvocation(invocation);
                    if (unsent == null)
                    {
                        RaiseTriggerInvoked(invocation);
                        return true;
                    }

                    if (!IsHeld(unsent)) return false;
                }

                var held = new ConvaiNarrativeTriggerInvocation(request, true);
                Hold(held);
                RaiseTriggerInvoked(held);
                return true;
            }

            private void Hold(ConvaiNarrativeTriggerInvocation invocation)
            {
                lock (_lock)
                {
                    _pendingTriggers.Enqueue(invocation);
                    if (_pendingTriggers.Count <= MaxHeldTriggers) return;
                    _pendingTriggers.Dequeue();
                    if (_warnedHeldTriggersDropped) return;
                    _warnedHeldTriggersDropped = true;
                }

                _owner.Logger?.Warning(
                    $"[{_owner._characterName}] More than {MaxHeldTriggers} narrative triggers are waiting to be " +
                    "sent; the oldest are dropped.");
            }

            // Sends what this character holds, oldest first, so a command made just as the conversation moves to it
            // (before its own flush runs) cannot overtake them. True when it can send now and holds nothing.
            private bool SendHeld()
            {
                if (!_owner.IsInConversation) return false;

                FlushPending();
                lock (_lock) return !_hasPendingTemplateKeySync && _pendingTriggers.Count == 0;
            }

            private bool SendOrHoldTemplateKeys(bool canSend)
            {
                if (canSend)
                {
                    ServerCommandStatus? unsent = SendTemplateKeysSnapshot();
                    if (unsent == null) return true;
                    // The connected room refused them, and would refuse them again.
                    if (!IsHeld(unsent)) return false;
                }

                MarkPendingTemplateKeySync();
                return true;
            }

            public Task<NarrativeFetchResult<List<NarrativeSectionInfo>>> FetchSectionsAsync(string apiKey = null)
            {
                try
                {
                    string reference = _owner.CharacterReference;
                    INarrativeDesignDataService service = CreateDataService();
                    return service.FetchSectionsAsync(reference, apiKey);
                }
                catch (ArgumentException ex)
                {
                    return Task.FromResult(NarrativeFetchResult<List<NarrativeSectionInfo>>.Failed(ex.Message));
                }
            }

            public Task<NarrativeFetchResult<List<NarrativeTriggerInfo>>> FetchTriggersAsync(string apiKey = null)
            {
                try
                {
                    string reference = _owner.CharacterReference;
                    INarrativeDesignDataService service = CreateDataService();
                    return service.FetchTriggersAsync(reference, apiKey);
                }
                catch (ArgumentException ex)
                {
                    return Task.FromResult(NarrativeFetchResult<List<NarrativeTriggerInfo>>.Failed(ex.Message));
                }
            }

            internal void HandleNarrativeSectionChanged(NarrativeSectionChanged evt)
            {
                if (!_owner.MatchesCharacterIdentity(evt.CharacterId) && !_owner.MatchesCharacterIdentity(evt.ParticipantId))
                    return;

                var sectionData = new NarrativeSectionData(
                    evt.SectionId,
                    evt.BehaviorTreeCode,
                    evt.BehaviorTreeConstants);

                string previousSectionId = CurrentSectionId;
                _currentSectionData = sectionData;

                if (!string.Equals(previousSectionId, sectionData.SectionId, StringComparison.Ordinal))
                {
                    SafeEventInvoker.Invoke(
                        OnSectionChanged,
                        previousSectionId,
                        sectionData.SectionId,
                        _owner.Logger,
                        "ConvaiCharacter.NarrativeDesign.OnSectionChanged",
                        LogCategory.Character);
                }

                SafeEventInvoker.Invoke(
                    OnSectionDataReceived,
                    sectionData,
                    _owner.Logger,
                    "ConvaiCharacter.NarrativeDesign.OnSectionDataReceived",
                    LogCategory.Character);
            }

            internal void FlushPending()
            {
                if (!_owner.IsInConversation) return;

                if (_hasPendingTemplateKeySync && !IsHeld(SendTemplateKeysSnapshot()))
                    _hasPendingTemplateKeySync = false;

                while (true)
                {
                    ConvaiNarrativeTriggerInvocation invocation;
                    lock (_lock)
                    {
                        if (_pendingTriggers.Count == 0)
                        {
                            _warnedHeldTriggersDropped = false;
                            return;
                        }

                        invocation = _pendingTriggers.Peek();
                    }

                    // A trigger the connected room refused is dropped so the ones behind it still go out.
                    if (IsHeld(SendTriggerInvocation(invocation))) return;

                    lock (_lock) _pendingTriggers.Dequeue();
                }
            }

            internal void MarkPendingReplayAfterDisconnect()
            {
                lock (_lock)
                {
                    if (_templateKeys.Count > 0)
                        _hasPendingTemplateKeySync = true;
                }
            }

            private void MarkPendingTemplateKeySync() => _hasPendingTemplateKeySync = true;

            // Null when the keys went out, or there are none to send; otherwise why not.
            private ServerCommandStatus? SendTemplateKeysSnapshot()
            {
                Dictionary<string, string> snapshot;
                lock (_lock)
                {
                    if (_templateKeys.Count == 0) return null;
                    snapshot = new Dictionary<string, string>(_templateKeys);
                }

                if (_owner.ConnectionService == null)
                {
                    _owner.Logger?.Warning(
                        $"[{_owner._characterName}] Narrative template key transport unavailable");
                    return ServerCommandStatus.NotConnected;
                }

                ServerCommandStatus? unsent =
                    ServerCommandResult.UnsentStatus(_owner.ConnectionService.UpdateTemplateKeys(_owner, snapshot));
                if (unsent == ServerCommandStatus.NotConnected)
                    _owner.Logger?.Warning(
                        $"[{_owner._characterName}] Connection not ready for narrative template keys");
                return unsent;
            }

            // Null when the trigger went out, otherwise why not.
            private ServerCommandStatus? SendTriggerInvocation(ConvaiNarrativeTriggerInvocation invocation)
            {
                if (_owner.ConnectionService == null)
                {
                    _owner.Logger?.Warning(
                        $"[{_owner._characterName}] Narrative trigger transport unavailable");
                    return ServerCommandStatus.NotConnected;
                }

                ServerCommandStatus? unsent =
                    ServerCommandResult.UnsentStatus(_owner.ConnectionService.SendNarrativeTrigger(_owner, invocation.Request));
                // An inline event or scripted speech is free text: log its kind and length only.
                if (unsent == ServerCommandStatus.NotConnected)
                    _owner.Logger?.Warning(
                        $"[{_owner._characterName}] Connection not ready for narrative trigger " +
                        $"(mode={invocation.Request.Mode}, length={invocation.Request.WireFieldValue?.Length ?? 0})");
                return unsent;
            }

            private bool TryValidateTemplateKey(string key)
            {
                if (!string.IsNullOrWhiteSpace(key)) return true;

                _owner.Logger?.Warning(
                    $"[{_owner._characterName}] Narrative template key name cannot be empty");
                return false;
            }

            private void RaiseTriggerInvoked(ConvaiNarrativeTriggerInvocation invocation) =>
                SafeEventInvoker.Invoke(
                    OnTriggerInvoked,
                    invocation,
                    _owner.Logger,
                    "ConvaiCharacter.NarrativeDesign.OnTriggerInvoked",
                    LogCategory.Character);

            private static INarrativeDesignDataService CreateDataService() => NarrativeDesignDataService.ForRuntime();
        }

        private CharacterNarrativeDesignFacade _narrativeDesign;

        /// <summary>
        ///     Character-owned runtime surface for narrative design template keys, triggers, and section events.
        /// </summary>
        public IConvaiNarrativeDesign NarrativeDesign => _narrativeDesign ??= new CharacterNarrativeDesignFacade(this);

        private void HandleNarrativeSectionChanged(NarrativeSectionChanged evt) =>
            (_narrativeDesign ??= new CharacterNarrativeDesignFacade(this)).HandleNarrativeSectionChanged(evt);

        private void FlushPendingNarrativeDesign() => _narrativeDesign?.FlushPending();

        private void MarkPendingNarrativeReplayAfterDisconnect() => _narrativeDesign?.MarkPendingReplayAfterDisconnect();
    }
}
