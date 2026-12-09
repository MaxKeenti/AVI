## Summary

FFI events whose handlers don't touch Unity APIs run directly on the FFI callback thread instead of being marshaled to Unity's main thread via `SynchronizationContext.Post`. 

`FFICallback` previously usually routes Rust events (except `AudioStreamEvent`) through `_context.Post` to Unity's main thread. That's the safe default for handlers that touch Unity APIs (`Texture2D`, `GameObject`, `Transform`, …) but it costs one frame of latency for handlers that don't. Four categories of events can skip that:

1. **Audio stream events** that are written to the audio stream ring buffer and consumed on audio thread.
2. **One-shot async completions** that only flip `IsDone` on a `YieldInstruction` — `SetMetadata`, `UnpublishTrack`, all stream `Read/Write/Close` ops.
3. **Stream reader chunk events** that just append bytes/strings to an internal buffer.
4. **Log batches** — `UnityEngine.Debug.unityLogger` is documented thread-safe; the post hop adds latency without benefit, especially during error storms or `LK_VERBOSE` noise.

## Logic in code:

```csharp
internal static void RouteFfiEvent(FfiEvent response)
{
    if (_isDisposed) return;

    // 1. Per-event-type fast paths — invoke handler directly on FFI thread.
    //    The three stream events run each subscriber under its own try/catch (InvokeOnFfiThread).
    if (response.MessageCase == FfiEvent.MessageOneofCase.AudioStreamEvent)      { ...; return; }
    if (response.MessageCase == FfiEvent.MessageOneofCase.Logs)                  { ...; return; }
    if (response.MessageCase == FfiEvent.MessageOneofCase.ByteStreamReaderEvent) { ...; return; }
    if (response.MessageCase == FfiEvent.MessageOneofCase.TextStreamReaderEvent) { ...; return; }

    // 2. One-shot completion fast path — opted-in pending callbacks complete inline.
    var requestAsyncId = ExtractRequestAsyncId(response);
    if (requestAsyncId.HasValue && Instance.TrySkipDispatch(requestAsyncId.Value, response))
        return;

    // 3. Fallback — post to Unity's main-thread sync context.
    Instance._context?.Post(static (resp) =>
    {
        var r = resp as FfiEvent;
        if (r == null) return;
        DispatchEvent(r);
    }, response);
}
```

## Exceptions on the FFI thread

`FFICallback` is the native-to-managed boundary. No managed frame sits above it, so a managed exception that leaves it aborts the process without a managed crash dump. Two layers keep that from happening:

1. **Per-subscriber isolation.** `AudioStreamEventReceived`, `ByteStreamReaderEventReceived` and `TextStreamReaderEventReceived` are backed by copy-on-write subscriber arrays (`FfiThreadSubscribers<T>`). `RouteFfiEvent` reads one snapshot and runs each subscriber under its own try/catch. A subscriber that throws is logged through `Utils.Error` as `<Event> subscriber <Type>.<Method> threw on the FFI callback thread`, loses that one event, and stays subscribed; the remaining subscribers still receive the event. Delivery does not lock or allocate.
2. **Boundary catch.** `FFICallback` wraps parsing and routing in a catch that logs `Unhandled exception on the FFI callback thread` and drops the event. This is the only place a fault that is not a subscriber fault is swallowed: a malformed payload, a one-shot completion that throws inline, or a failure in routing itself. `RouteFfiEvent` called directly (tests) still throws for those.

Both reports are themselves guarded: `Utils.Error` runs the application's log handler on the FFI thread, and a handler that throws there is ignored rather than allowed past the boundary.

Limits to know about:

- Reports are rate limited: at most one per second for the whole FFI thread, because a subscriber that throws on every audio frame would otherwise log a stack trace a hundred times a second per stream. The next report says how many faults were held back. Within that second a different subscriber's fault is counted but not named.
- The boundary catch drops the event, it does not repair it. A one-shot completion that throws inline has already been removed from the pending map, so the operation waiting on it neither completes nor is cancelled. Before this guard the same fault aborted the process.

The events keep multicast-delegate semantics for single-method handlers: a handler added twice runs twice, `-=` removes the last entry equal to the handler, and a subscription change made while an event is being delivered takes effect from the next event. A combined delegate is stored, isolated and removed as one entry. Subscribers must still treat a late event after their own unsubscribe as possible, as `AudioStream` does by re-checking `_disposed` under its lock.

Events posted to the main thread are unchanged: their handlers run under the posting `SynchronizationContext`, with a managed frame above them, and never on the FFI thread.

## Event Table

| Event | Where it runs | Why |
| --- | --- | --- |
| `AudioStreamEvent` | **FFI thread** (unchanged) | Audio thread consumes the data; main-thread latency would hurt timing |
| `Logs` | **FFI thread** (new) | `Debug.unityLogger` is thread-safe; logs reach console immediately during panics / errors |
| `ByteStreamReaderEvent` | **FFI thread** (new) | Internal buffer is now lock-protected; chunks land without frame delay |
| `TextStreamReaderEvent` | **FFI thread** (new) | Same lock as byte path (shared `ReadIncrementalInstructionBase`) |
| One-shot completions via `FfiInstruction<T>` | **FFI thread** (new) | `SetLocalMetadata`, `SetLocalName`, `SetLocalAttributes`, `UnpublishTrack` — only flip `IsDone`/`IsError` |
| One-shot completions via `FfiStreamInstruction<T>` | **FFI thread** (new) | `ByteStreamWriter.Write/Close`, `TextStreamWriter.Write/Close` |
| One-shot completions via `FfiStreamResultInstruction<T,U>` | **FFI thread** (new) | `ByteStreamReader.ReadAll/WriteToFile`, `TextStreamReader.ReadAll` |
| `RoomEvent` | Main thread | Fires user-facing `ParticipantConnected`, `TrackPublished`, etc. |
| `TrackEvent` | Main thread | (No subscribers today; main-thread default for safety) |
| `RpcMethodInvocation` | Main thread | User RPC handlers commonly touch game state |
| `Disconnect` | Main thread | UI updates typical |
| `VideoStreamEvent` | Main thread | Internal buffering is fast; user-facing raw delivery deferred (see follow-ups) |
| `DataTrackStreamEvent` | Main thread | Deferred until a concrete consumer asks |
| `Connect` (one-shot) | Main thread | Bespoke handler fires participant-connected events |
| `PublishTrack` (one-shot) | Main thread | Bespoke handler |
| `GetStats` (one-shot) | Main thread | Bespoke handler |
| `CaptureAudioFrame` (one-shot) | **FFI thread** | `RtcAudioSource` registers it with `dispatchToMainThread: false`; the handler only records the outcome |
| `PublishData` (one-shot) | **FFI thread** | `Participant.PublishData` registers it with `dispatchToMainThread: false` |
| `PerformRpc` (one-shot) | Main thread | Bespoke handler surfaces response |
| `SendText` / `SendFile` (one-shot) | Main thread | Bespoke handlers |
| `TextStreamOpen` / `ByteStreamOpen` (one-shot) | Main thread | Bespoke handlers return writer objects |
| `PublishDataTrack` (one-shot) | Main thread | Bespoke handler |
