using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.EventSystem;
using Convai.Domain.Logging;
using Convai.Runtime.Core.Async;
using Convai.Runtime.Core.Coordinators;
using Convai.Runtime.GroupConversation;
using Convai.Runtime.Networking.Media;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Protocol;
using Convai.Runtime.Room;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>Uses the room's admission and lifecycle, with a controllable capture sender.</summary>
    internal sealed class RecordingRoomPttHost : RoomPttHost, IRoomPttCapture
    {
        private readonly ConvaiRoomManager.PttHost _room;
        private readonly IEventHub _events;
        private RecordingEvents _recordingEvents;
        internal int SubscriptionCount => _recordingEvents?.Count ?? 0;
        internal readonly List<string> HubCalls = new();
        internal readonly List<string> Calls = new();
        internal Func<CancellationToken, Task> Drain = _ => Task.CompletedTask;
        internal Exception StartFailure;
        internal CaptureDrainMode DrainMode = CaptureDrainMode.SenderDrain;
        internal ILogger Log;

        internal RecordingRoomPttHost(ConvaiRoomManager room, IEventHub events = null)
        {
            _room = new ConvaiRoomManager.PttHost(room);
            _events = events;
        }

        internal override IRoomPttCapture Audio => this;
        internal override BargeInCoordinator BargeIn => _room.BargeIn;
        internal override IEventHub Events
        {
            get
            {
                IEventHub source = _events ?? _room.Events;
                if (source == null) return null;
                if (_recordingEvents == null || !ReferenceEquals(_recordingEvents.Source, source))
                    _recordingEvents = new RecordingEvents(source, HubCalls);
                return _recordingEvents;
            }
        }
        internal override ILogger Logger => Log ?? _room.Logger;
        internal override GroupConversationSession Group => _room.Group;
        internal override ResolvedTurnTakingOptions Policy => _room.Policy;
        internal override ConversationInputMode InputMode => _room.InputMode;
        internal override bool TryAdmitCapture(out RTVIHandler handler, out string refusal) =>
            _room.TryAdmitCapture(out handler, out refusal);
        internal override bool TryAdmitGroupCapture(GroupConversationSession group, string characterId,
            out string membershipId, out string refusal) =>
            _room.TryAdmitGroupCapture(group, characterId, out membershipId, out refusal);
        internal override void SetMicMuted(bool muted) { Calls.Add("mute:" + muted); _room.SetMicMuted(muted); }
        internal override Task StartListeningAsync(CancellationToken ct)
        {
            Calls.Add("start");
            return StartFailure == null ? _room.StartListeningAsync(ct) : Task.FromException(StartFailure);
        }
        internal override Task StopListeningAsync(CancellationToken ct) { Calls.Add("stop"); return _room.StopListeningAsync(ct); }
        internal override void InterruptBot() { Calls.Add("interrupt"); _room.InterruptBot(); }
        public CaptureDrainMode CaptureDrain => DrainMode;
        public IMicrophoneAudioProcessing MicrophoneProcessing => null;
        public void RefreshMicrophoneEchoSuppression() => Calls.Add("refresh-protection");
        public Task StopAndDrainCaptureAsync(CancellationToken ct) { Calls.Add("drain"); return Drain(ct); }

        private sealed class RecordingEvents : IEventHub
        {
            internal readonly IEventHub Source;
            private readonly List<string> _calls;
            private readonly Dictionary<SubscriptionToken, string> _subscriptions = new();
            internal int Count => _subscriptions.Count;
            internal RecordingEvents(IEventHub source, List<string> calls) { Source = source; _calls = calls; }
            public SubscriptionToken Subscribe<T>(Action<T> handler,
                EventDeliveryPolicy policy = EventDeliveryPolicy.MainThread) where T : notnull
            {
                SubscriptionToken token = Source.Subscribe(handler, policy);
                _subscriptions.Add(token, typeof(T).Name);
                _calls.Add("subscribe:" + typeof(T).Name);
                return token;
            }
            public void Unsubscribe(SubscriptionToken token)
            {
                if (_subscriptions.TryGetValue(token, out string type))
                {
                    _calls.Add("unsubscribe:" + type);
                    _subscriptions.Remove(token);
                }
                Source.Unsubscribe(token);
            }
            public void Publish<T>(T value) where T : notnull => Source.Publish(value);
        }
    }
}
