using System;
using System.Collections.Concurrent;
using LiveKit.Proto;
using UnityEngine;
using Google.Protobuf;
using System.Threading;
using LiveKit.Internal.FFI;
using LiveKit.Internal.FFI.Pools;
using LiveKit.Internal.FFI.Pools.Memory;
using UnityEngine.Pool;

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace LiveKit.Internal.FFI
{
#if UNITY_EDITOR
    [InitializeOnLoad]
#endif
    internal sealed class FfiClient : IFFIClient
    {
        private static volatile bool initialized = false;
        private static readonly Lazy<FfiClient> instance = new(() => new FfiClient());
        public static FfiClient Instance => instance.Value;

        internal const string FfiNotInitializedMessage = "The LiveKit native library is not initialized.";
        internal static bool IsOperational => initialized && !_isDisposed;

        internal SynchronizationContext? _context;

        private static volatile bool _isDisposed = false;

#if UNITY_EDITOR
        private const int EditorInitMaxRetries = 6000;
        private const string EditorMissingFfiWarning =
            "[LiveKit] Could not initialize the LiveKit native library (livekit_ffi) in the Editor. " +
            "Wait for the automatic download and import to finish, or use " +
            "Convai > Platform Support > Download Native Libraries (Current Platform).";

        internal enum EditorFfiRetryAction
        {
            None,
            ScheduleRetry,
            LogWarning
        }

        private static bool _editorInitRetryScheduled;
        private static bool _editorInitGaveUpLogged;
        private static int _editorInitRetryCount;
#endif

        private readonly IObjectPool<FfiResponse> ffiResponsePool;
        private readonly MessageParser<FfiResponse> responseParser;
        private readonly IMemoryPool memoryPool;
        // One-shot async request completions keyed by the client-generated request_async_id.
        //
        // Thread-safety / race model:
        // - registration happens before the request is sent to Rust
        // - completion removes the pending entry exactly once
        // - cancellation (send failure / dispose) also removes the same entry exactly once
        // - the side that wins TryRemove is the only side allowed to invoke user completion
        //
        // Wire contract:
        // - Unity writes the generated ID into request.RequestAsyncId
        // - Rust echoes that same numeric value back through callback.AsyncId
        // - the pending map stays keyed by the original request ID, and callback dispatch
        //   extracts AsyncId from the completion event for lookup
        //
        // ConcurrentDictionary is sufficient here because we only need atomic add/remove
        // semantics per request ID; there is no requirement for cross-entry transactions.
        private readonly ConcurrentDictionary<ulong, PendingCallbackBase> pendingCallbacks = new();

        public event DisconnectReceivedDelegate? DisconnectReceived;
        public event PanicReceivedDelegate? PanicReceived;
        public event RoomEventReceivedDelegate? RoomEventReceived;
        public event TrackEventReceivedDelegate? TrackEventReceived;
        public event RpcMethodInvocationReceivedDelegate? RpcMethodInvocationReceived;

        // participant events are not allowed in the fii protocol public event ParticipantEventReceivedDelegate ParticipantEventReceived;
        public event VideoStreamEventReceivedDelegate? VideoStreamEventReceived;

        // These three are raised on the FFI callback thread rather than posted to the main
        // thread, so a managed exception escaping a subscriber would unwind into native code and
        // abort the process without a managed crash dump. They are stored as copy-on-write
        // arrays so RouteFfiEvent can run each subscriber under its own try/catch without
        // allocating on the hot path.
        private readonly FfiThreadSubscribers<AudioStreamEventReceivedDelegate> _audioStreamEventSubscribers = new();
        private readonly FfiThreadSubscribers<ByteStreamReaderEventReceivedDelegate> _byteStreamReaderEventSubscribers = new();
        private readonly FfiThreadSubscribers<TextStreamReaderEventReceivedDelegate> _textStreamReaderEventSubscribers = new();

        public event AudioStreamEventReceivedDelegate? AudioStreamEventReceived
        {
            add => _audioStreamEventSubscribers.Add(value);
            remove => _audioStreamEventSubscribers.Remove(value);
        }

        public event ByteStreamReaderEventReceivedDelegate? ByteStreamReaderEventReceived
        {
            add => _byteStreamReaderEventSubscribers.Add(value);
            remove => _byteStreamReaderEventSubscribers.Remove(value);
        }

        public event TextStreamReaderEventReceivedDelegate? TextStreamReaderEventReceived
        {
            add => _textStreamReaderEventSubscribers.Add(value);
            remove => _textStreamReaderEventSubscribers.Remove(value);
        }

        /// <summary>
        /// Subscriber list for events raised on the FFI callback thread. Add and Remove copy the
        /// array, so the invoke path reads one immutable snapshot and neither locks nor
        /// allocates. Semantics match a multicast delegate for single-method handlers: a handler
        /// added twice runs twice, Remove drops the last entry equal to the handler, and a change
        /// made while an event is being delivered takes effect from the next event. A combined
        /// delegate is stored, isolated and removed as one entry.
        /// </summary>
        private sealed class FfiThreadSubscribers<TDelegate> where TDelegate : Delegate
        {
            private readonly object _gate = new();
            private TDelegate[] _handlers = Array.Empty<TDelegate>();

            public TDelegate[] Snapshot => Volatile.Read(ref _handlers);

            public void Add(TDelegate? handler)
            {
                if (handler == null) return;
                lock (_gate)
                {
                    var next = new TDelegate[_handlers.Length + 1];
                    Array.Copy(_handlers, next, _handlers.Length);
                    next[_handlers.Length] = handler;
                    Volatile.Write(ref _handlers, next);
                }
            }

            public void Remove(TDelegate? handler)
            {
                if (handler == null) return;
                lock (_gate)
                {
                    int index = Array.LastIndexOf(_handlers, handler);
                    if (index < 0) return;
                    var next = new TDelegate[_handlers.Length - 1];
                    Array.Copy(_handlers, 0, next, 0, index);
                    Array.Copy(_handlers, index + 1, next, index, _handlers.Length - index - 1);
                    Volatile.Write(ref _handlers, next);
                }
            }
        }

        // Data Track
        public event DataTrackStreamEventReceivedDelegate? DataTrackStreamEventReceived;

        public FfiClient() : this(PoolFactory.NewFfiResponsePool(), new ArrayMemoryPool())
        {
        }

        public FfiClient(
            IObjectPool<FfiResponse> ffiResponsePool,
            IMemoryPool memoryPool
        ) : this(
            ffiResponsePool,
            new MessageParser<FfiResponse>(ffiResponsePool.Get), memoryPool)
        {
        }

        public FfiClient(
            IObjectPool<FfiResponse> ffiResponsePool,
            MessageParser<FfiResponse> responseParser,
            IMemoryPool memoryPool
        )
        {
            this.responseParser = responseParser;
            this.memoryPool = memoryPool;
            this.ffiResponsePool = ffiResponsePool;
        }

#if UNITY_EDITOR
        static FfiClient()
        {
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
            AssemblyReloadEvents.afterAssemblyReload += OnAfterAssemblyReload;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            EditorApplication.quitting += Quit;
        }

        static void OnBeforeAssemblyReload()
        {
            Instance.Dispose();
        }

        static void OnAfterAssemblyReload()
        {
            InitializeSdk();
        }

        static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode)
                InitializeSdk();
            else if (state == PlayModeStateChange.ExitingPlayMode)
                Instance.Dispose();
        }
#else
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Init()
        {
            Application.quitting -= Quit;
            Application.quitting += Quit;
            InitializeSdk();
        }
#endif

        private static void Quit()
        {
#if UNITY_EDITOR
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
            AssemblyReloadEvents.afterAssemblyReload -= OnAfterAssemblyReload;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.quitting -= Quit;
#else
            Application.quitting -= Quit;
#endif
            Instance.Dispose();
        }

        [RuntimeInitializeOnLoadMethod]
        static void GetMainContext()
        {
            // https://github.com/Unity-Technologies/UnityCsReference/blob/master/Runtime/Export/Scripting/UnitySynchronizationContext.cs
            Instance._context = SynchronizationContext.Current;
            Utils.Debug("Main Context created");
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        /// <summary>
        /// Get the Android application context.
        /// Passed to the native library (as a raw jobject) for WebRTC audio initialization,
        /// and to the managed ContextUtils fallback in InitializeSdk.
        /// </summary>
        /// <returns>The application context, or null on failure. Caller owns disposal.</returns>
        private static AndroidJavaObject GetAndroidApplicationContext()
        {
            try
            {
                // Get the Unity activity
                using var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var currentActivity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");

                if (currentActivity == null)
                {
                    Utils.Error("FFIServer - Failed to get Unity currentActivity");
                    return null;
                }

                // Get the application context from the activity
                var applicationContext = currentActivity.Call<AndroidJavaObject>("getApplicationContext");

                if (applicationContext == null)
                {
                    Utils.Error("FFIServer - Failed to get Android applicationContext");
                    return null;
                }

                return applicationContext;
            }
            catch (System.Exception e)
            {
                Utils.Error($"FFIServer - Failed to get Android application context: {e.Message}");
                return null;
            }
        }
#endif

        private static void InitializeSdk()
        {
#if NO_LIVEKIT_MODE
            return;
#endif

            if (IsOperational)
                return;

            _isDisposed = false;

#if LK_VERBOSE
            const bool captureLogs = true;
#else
            const bool captureLogs = false;
#endif

#if UNITY_ANDROID && !UNITY_EDITOR
            // Initialize Android WebRTC before the main FFI initialization.
            // This initializes the JVM and ContextUtils (required for PlatformAudio).
            try
            {
                IntPtr javaVmPtr = AndroidJNI.GetJavaVM();
                using var applicationContext = GetAndroidApplicationContext();

                if (javaVmPtr != IntPtr.Zero && applicationContext != null)
                {
                    // Disposing applicationContext after these calls is safe: the native side only
                    // uses the jobject within the call, and Java's ContextUtils holds the Context
                    // in a static field of its own.
                    bool contextInitialized = NativeMethods.LiveKitInitializeAndroidContext(
                        javaVmPtr, applicationContext.GetRawObject());
                    if (!contextInitialized)
                    {
                        // The native init looks up ContextUtils with JNIEnv::FindClass, which fails
                        // on Unity's main thread: it is a native thread with no Java frames, so
                        // FindClass falls back to the system class loader, which cannot see APK
                        // classes. Initialize the shaded ContextUtils through Unity's interop
                        // instead — it resolves classes via the application class loader. Without
                        // this, the first audio device use NPEs and WebRTC aborts the process.
                        using var contextUtils = new AndroidJavaClass("livekit.org.webrtc.ContextUtils");
                        contextUtils.CallStatic("initialize", applicationContext);
                        Utils.Info("FFIServer - ContextUtils initialized via managed fallback");
                    }
                }
                else
                {
                    Utils.Error("FFIServer - Failed to get JavaVM or context for Android init");
                }
            }
            catch (System.Exception e)
            {
                Utils.Error($"FFIServer - Android initialization failed: {e.Message}");
            }
#endif

            var sdkVersion = PackageVersion.Get();
#if UNITY_EDITOR
            try
            {
                NativeMethods.LiveKitInitialize(FFICallback, captureLogs, "unity", sdkVersion);
            }
            catch (DllNotFoundException)
            {
                EditorFfiRetryAction action = GetEditorFfiRetryAction(
                    _editorInitRetryCount,
                    _editorInitRetryScheduled,
                    _editorInitGaveUpLogged);
                if (action == EditorFfiRetryAction.ScheduleRetry)
                {
                    _editorInitRetryScheduled = true;
                    EditorApplication.delayCall += RetryEditorInitializeSdk;
                }
                else if (action == EditorFfiRetryAction.LogWarning)
                {
                    _editorInitGaveUpLogged = true;
                    Debug.LogWarning(EditorMissingFfiWarning);
                }

                return;
            }
#else
            NativeMethods.LiveKitInitialize(FFICallback, captureLogs, "unity", sdkVersion);
#endif

            Utils.Debug("FFIServer - Initialized");
            initialized = true;
#if UNITY_EDITOR
            _editorInitRetryCount = 0;
            _editorInitRetryScheduled = false;
            _editorInitGaveUpLogged = false;
#endif
        }

        public void Initialize()
        {
            InitializeSdk();
        }

        public bool Initialized()
        {
            return IsOperational;
        }

        internal static bool ShouldIgnoreShutdownException(Exception exception)
        {
            if (!_isDisposed)
                return false;

            if (exception is InvalidOperationException invalidOperation &&
                string.Equals(invalidOperation.Message, FfiNotInitializedMessage, StringComparison.Ordinal))
                return true;

            if (exception.InnerException is InvalidOperationException innerInvalidOperation &&
                string.Equals(innerInvalidOperation.Message, FfiNotInitializedMessage, StringComparison.Ordinal))
                return true;

            return false;
        }

        public void Dispose()
        {
#if NO_LIVEKIT_MODE
            return;
#endif

            if (_isDisposed)
                return;

            bool wasInitialized = initialized;
            _isDisposed = true;
            initialized = false;

            // Stop all rooms synchronously. The rust implementation also disposes WebRTC.
            if (wasInitialized)
            {
                try
                {
                    SendRequest(
                        new FfiRequest
                        {
                            Dispose = new DisposeRequest()
                        }
                    );
                }
                catch (Exception ex)
                {
                    Utils.Warning($"FFIServer - Dispose request failed: {ex.Message}");
                }
                finally
                {
                    ClearPendingCallbacks();
                }
            }
            else
            {
                ClearPendingCallbacks();
            }
            Utils.Debug("FFIServer - Disposed");
        }

#if UNITY_EDITOR
        internal static EditorFfiRetryAction GetEditorFfiRetryAction(
            int retryCount,
            bool retryScheduled,
            bool gaveUpLogged)
        {
            if (retryCount < EditorInitMaxRetries)
                return retryScheduled ? EditorFfiRetryAction.None : EditorFfiRetryAction.ScheduleRetry;

            return gaveUpLogged ? EditorFfiRetryAction.None : EditorFfiRetryAction.LogWarning;
        }

        private static void RetryEditorInitializeSdk()
        {
            _editorInitRetryScheduled = false;
            if (IsOperational || _isDisposed || _editorInitRetryCount >= EditorInitMaxRetries)
                return;

            _editorInitRetryCount++;
            InitializeSdk();
        }
#endif

        internal void RegisterPendingCallback<TCallback>(
            ulong requestAsyncId,
            Func<FfiEvent, TCallback?> selector,
            Action<TCallback> onComplete,
            Action? onCancel = null,
            bool dispatchToMainThread = true
        ) where TCallback : class
        {
            // Request registration must happen before the request is sent. That ordering is what
            // removes the original race: Rust can no longer produce the callback before Unity has
            // somewhere to store it.
            //
            // The request is registered under request.RequestAsyncId. The eventual callback comes
            // back with callback.AsyncId carrying the same value.
            //
            // Duplicate IDs are treated as a hard error because they would allow two unrelated
            // requests to compete for the same completion slot.
            //
            // dispatchToMainThread defaults to true: completion runs on Unity's main thread via
            // SynchronizationContext.Post, which is safe for any onComplete that touches Unity
            // APIs or fires user events. Pass false when the onComplete only mutates volatile
            // YieldInstruction state — RouteFfiEvent will then run it inline on the FFI callback
            // thread instead of paying a frame of latency for the post.
            if (!IsOperational) throw new InvalidOperationException(FfiNotInitializedMessage);
            var pending = new PendingCallback<TCallback>(selector, onComplete, onCancel, dispatchToMainThread);
            if (!pendingCallbacks.TryAdd(requestAsyncId, pending))
            {
                throw new InvalidOperationException($"Duplicate pending callback for request_async_id={requestAsyncId}");
            }
            // Dispose may have cleared its snapshot while registration was in flight.
            // Remove-first cancellation still owns the callback exactly once.
            if (!IsOperational) CancelPendingCallback(requestAsyncId);
        }

        internal bool CancelPendingCallback(ulong requestAsyncId)
        {
            // Cancellation is intentionally symmetric with completion: both paths try to remove the
            // same entry. Only one side can win, which prevents double-complete / double-cancel.
            if (pendingCallbacks.TryRemove(requestAsyncId, out var pending))
            {
                pending.Cancel();
                return true;
            }

            return false;
        }

        private void ClearPendingCallbacks()
        {
            // Snapshot-style iteration over Keys is acceptable here. Dispose marks the client as
            // disposed first, so no new native callbacks will be enqueued, and each cancellation
            // still re-validates ownership with TryRemove before running OnCanceled.
            foreach (var requestAsyncId in pendingCallbacks.Keys)
            {
                CancelPendingCallback(requestAsyncId);
            }
        }

        public void Release(FfiResponse response)
        {
            ffiResponsePool.Release(response);
        }

        public FfiResponse SendRequest(FfiRequest request)
        {
            try
            {
                unsafe
                {
                    using var memory = memoryPool.Memory(request);
                    var data = memory.Span();
                    request.WriteTo(data);
                    fixed (byte* requestDataPtr = data)
                    {
                        var handle = NativeMethods.FfiNewRequest(
                            requestDataPtr,
                            data.Length,
                            out byte* dataPtr,
                            out UIntPtr dataLen
                        );
                        var dataSpan = new Span<byte>(dataPtr, (int)dataLen.ToUInt64());
                        var response = responseParser.ParseFrom(dataSpan)!;
                        NativeMethods.FfiDropHandle(handle);
                        return response;
                    }
                }
            }
            catch (Exception e)
            {
                // Since we are in a thread I want to make sure we catch and log
                Utils.Error(e);
                // But we aren't actually handling this exception so we should re-throw here
                throw new Exception("Cannot send request", e);
            }
        }

        [AOT.MonoPInvokeCallback(typeof(FFICallbackDelegate))]
        static unsafe void FFICallback(UIntPtr data, UIntPtr size)
        {
#if NO_LIVEKIT_MODE
            return;
#endif

            if (_isDisposed) return;

            // This is the native -> managed boundary: nothing above this frame is managed, so an
            // exception that escapes aborts the process without a managed crash dump.
            // Subscribers are isolated one by one in RouteFfiEvent; this catch is the net for
            // everything else on the path, a malformed event included.
            try
            {
                var respData = new Span<byte>(data.ToPointer()!, (int)size.ToUInt64());
                var response = FfiEvent.Parser!.ParseFrom(respData);
                RouteFfiEvent(response);
            }
            catch (Exception e)
            {
                if (!_faultReportThrottle.TryBeginReport(System.Diagnostics.Stopwatch.GetTimestamp(), out int suppressed))
                    return;

                // The report runs the application's log handler and threaded log listeners on
                // this thread. If one of them throws there is nowhere left to report it, and it
                // must not escape past the boundary this catch exists for.
                try
                {
                    Utils.Error(
                        $"Unhandled exception on the FFI callback thread; the event was dropped and the thread continues.{SuppressedFaultsNote(suppressed)}\n{e}");
                }
                catch
                {
                }
            }
        }

        // Audio frames arrive every 10 ms per stream, so a fault that repeats would otherwise
        // format and log a stack trace a hundred times a second from the delivery thread. One
        // throttle covers every report made on that thread.
        private static readonly FaultReportThrottle _faultReportThrottle = new(System.Diagnostics.Stopwatch.Frequency);

        private static string SuppressedFaultsNote(int suppressed)
        {
            return suppressed == 0
                ? string.Empty
                : $" ({suppressed} more FFI callback thread faults were not reported since the last report.)";
        }

        /// <summary>
        /// Lets one fault report through per interval and counts the ones it holds back, so the
        /// next report can say how many were dropped. Lock-free and allocation-free; safe to call
        /// from any number of threads.
        /// </summary>
        private sealed class FaultReportThrottle
        {
            private readonly long _interval;
            private long _nextReport;
            private int _suppressed;

            /// <param name="interval">Minimum distance between reports, in the units of the
            /// timestamps passed to <see cref="TryBeginReport"/>.</param>
            public FaultReportThrottle(long interval)
            {
                _interval = interval;
            }

            /// <summary>
            /// Returns true when the fault at <paramref name="now"/> should be reported, with
            /// <paramref name="suppressedSinceLastReport"/> set to the number of faults held back
            /// since the previous report. Returns false and counts the fault otherwise. The first
            /// fault is always reported (timestamps are positive).
            /// </summary>
            public bool TryBeginReport(long now, out int suppressedSinceLastReport)
            {
                long due = Volatile.Read(ref _nextReport);
                if (now - due < 0 ||
                    Interlocked.CompareExchange(ref _nextReport, now + _interval, due) != due)
                {
                    Interlocked.Increment(ref _suppressed);
                    suppressedSinceLastReport = 0;
                    return false;
                }

                suppressedSinceLastReport = Interlocked.Exchange(ref _suppressed, 0);
                return true;
            }
        }

        /// <summary>
        /// Runs every subscriber of an FFI-thread event under its own try/catch, so one that
        /// throws is logged and skipped while the rest still receive the event and the callback
        /// thread survives. The invoker is a static lambda at each call site, so this allocates
        /// nothing per event.
        /// </summary>
        private static void InvokeOnFfiThread<TDelegate, TEvent>(
            TDelegate[] handlers,
            TEvent payload,
            Action<TDelegate, TEvent> invoke,
            string eventName)
            where TDelegate : Delegate
        {
            for (int i = 0; i < handlers.Length; i++)
            {
                try
                {
                    invoke(handlers[i], payload);
                }
                catch (Exception e)
                {
                    ReportSubscriberFault(handlers[i], eventName, e);
                }
            }
        }

        // Off the main thread; unityLogger is documented thread-safe (see the Logs branch in
        // RouteFfiEvent). Like the report in FFICallback this runs application log handlers, so
        // a fault while reporting is dropped: it must not cost the remaining subscribers the
        // event.
        private static void ReportSubscriberFault(Delegate handler, string eventName, Exception e)
        {
            if (!_faultReportThrottle.TryBeginReport(System.Diagnostics.Stopwatch.GetTimestamp(), out int suppressed))
                return;

            try
            {
                var method = handler.Method;
                Utils.Error(
                    $"{eventName} subscriber {method.DeclaringType?.FullName}.{method.Name} threw on the FFI callback thread; the event was dropped for that subscriber and the thread continues.{SuppressedFaultsNote(suppressed)}\n{e}");
            }
            catch
            {
            }
        }

        // Routing logic split out from FFICallback so tests can drive it from a
        // chosen thread without going through the P/Invoke entry point. Running
        // production traffic still always lands here via FFICallback above.
        internal static void RouteFfiEvent(FfiEvent response)
        {
            if (_isDisposed) return;

            // Audio stream events are handled directly on the FFI callback thread
            // to bypass the main thread, since the audio thread consumes the data
            if (response.MessageCase == FfiEvent.MessageOneofCase.AudioStreamEvent)
            {
                InvokeOnFfiThread(
                    Instance._audioStreamEventSubscribers.Snapshot,
                    response.AudioStreamEvent!,
                    static (handler, e) => handler(e),
                    "AudioStreamEvent");
                return;
            }

            // Log batches are forwarded directly. UnityEngine.Debug.unityLogger is
            // documented thread-safe; Unity's logger queues to its console drain
            // internally. Skipping the main-thread post means logs reach the
            // console without a one-frame delay — useful during error storms,
            // panics, or LK_VERBOSE noise where the post queue could otherwise
            // back up.
            if (response.MessageCase == FfiEvent.MessageOneofCase.Logs)
            {
                Utils.HandleLogBatch(response.Logs);
                return;
            }

            // Byte stream reader events feed an internal incremental-read buffer that
            // already serializes mutations under its own lock. Skipping the main-thread
            // post lets chunks land in the buffer immediately rather than waiting for
            // the next frame drain.
            if (response.MessageCase == FfiEvent.MessageOneofCase.ByteStreamReaderEvent)
            {
                InvokeOnFfiThread(
                    Instance._byteStreamReaderEventSubscribers.Snapshot,
                    response.ByteStreamReaderEvent!,
                    static (handler, e) => handler(e),
                    "ByteStreamReaderEvent");
                return;
            }

            // Same treatment for text stream readers — they share
            // ReadIncrementalInstructionBase<TContent> with the byte path, so the
            // lock added there already protects all state mutations.
            if (response.MessageCase == FfiEvent.MessageOneofCase.TextStreamReaderEvent)
            {
                InvokeOnFfiThread(
                    Instance._textStreamReaderEventSubscribers.Snapshot,
                    response.TextStreamReaderEvent!,
                    static (handler, e) => handler(e),
                    "TextStreamReaderEvent");
                return;
            }

            // One-shot completions registered with dispatchToMainThread:false also bypass the
            // main thread. The pending callback's onComplete only mutates volatile
            // YieldInstruction fields, so resolving it here saves up to one frame of latency
            // on async ops like SetMetadata / UnpublishTrack / stream Read/Write/Close.
            var requestAsyncId = ExtractRequestAsyncId(response);
            if (requestAsyncId.HasValue && Instance.TrySkipDispatch(requestAsyncId.Value, response))
            {
                return;
            }

            // Run on the main thread, the order of execution is guaranteed by Unity
            // It uses a Queue internally
            Instance._context?.Post(static (resp) =>
            {
                var r = resp as FfiEvent;
                if (r == null)
                {
                    return;
                }
                DispatchEvent(r);
            }, response);
        }

        private static void DispatchEvent(FfiEvent ffiEvent)
        {
#if LK_VERBOSE
            if (ffiEvent.MessageCase != FfiEvent.MessageOneofCase.Logs)
                Utils.Debug("Callback: " + ffiEvent.MessageCase);
#endif
            var requestAsyncId = ExtractRequestAsyncId(ffiEvent);
            if (requestAsyncId.HasValue && Instance.TryDispatchPendingCallback(requestAsyncId.Value, ffiEvent))
            {
                // Async request/response callbacks are one-shot. Once matched, they should not
                // also flow through the general event switch below.
                return;
            }

            switch (ffiEvent.MessageCase)
            {
                case FfiEvent.MessageOneofCase.PublishData:
                    break;
                case FfiEvent.MessageOneofCase.RoomEvent:
                    Instance.RoomEventReceived?.Invoke(ffiEvent.RoomEvent);
                    break;
                case FfiEvent.MessageOneofCase.TrackEvent:
                    Instance.TrackEventReceived?.Invoke(ffiEvent.TrackEvent!);
                    break;
                case FfiEvent.MessageOneofCase.RpcMethodInvocation:
                    Instance.RpcMethodInvocationReceived?.Invoke(ffiEvent.RpcMethodInvocation);
                    break;
                case FfiEvent.MessageOneofCase.Disconnect:
                    Instance.DisconnectReceived?.Invoke(ffiEvent.Disconnect!);
                    break;
                case FfiEvent.MessageOneofCase.PublishTranscription:
                    break;
                case FfiEvent.MessageOneofCase.VideoStreamEvent:
                    Instance.VideoStreamEventReceived?.Invoke(ffiEvent.VideoStreamEvent!);
                    break;
                case FfiEvent.MessageOneofCase.DataTrackStreamEvent:
                    Instance.DataTrackStreamEventReceived?.Invoke(ffiEvent.DataTrackStreamEvent!);
                    break;
                case FfiEvent.MessageOneofCase.Panic:
                    // The FFI layer declares its state unrecoverable after a panic:
                    // background tasks may have died, so rooms can silently stop
                    // receiving events and in-flight requests may never complete.
                    // Pending callbacks are cancelled before PanicReceived so that
                    // requests issued by user handlers reacting to the panic (e.g. a
                    // reconnect attempt from a Disconnected handler) are not swept up.
                    Utils.Error($"FFI panic: {ffiEvent.Panic.Message} — native SDK state is unrecoverable; cancelling pending requests and disconnecting rooms");
                    Instance.ClearPendingCallbacks();
                    Instance.PanicReceived?.Invoke(ffiEvent.Panic);
                    break;
                default:
                    break;
            }
        }

        internal bool TryDispatchPendingCallback(ulong requestAsyncId, FfiEvent ffiEvent)
        {
            // Remove-first dispatch is the key race-proofing step.
            //
            // If cancellation wins first, TryRemove here fails and the callback is ignored.
            // If completion wins first, cancellation later sees no entry and becomes a no-op.
            // That guarantees at-most-once completion for each request_async_id.
            if (!pendingCallbacks.TryRemove(requestAsyncId, out var pending))
            {
                return false;
            }

            if (pending.TryComplete(ffiEvent))
            {
                return true;
            }

            // This branch is defensive. In normal operation ExtractRequestAsyncId and the caller's
            // selector should agree on the callback type, so TryComplete should succeed. If they do
            // not, we reinsert the entry rather than losing it.
            if (!pendingCallbacks.TryAdd(requestAsyncId, pending)) pending.Cancel();
            else if (!IsOperational) CancelPendingCallback(requestAsyncId);

            return false;
        }

        // Inline-completion fast path for one-shot callbacks whose onComplete only
        // mutates volatile YieldInstruction state (no Unity APIs, no user-event
        // invocations). Returning true means the caller has been fully handled here
        // — no further dispatch needed. Returning false means the caller should fall
        // through to its normal main-thread post path. Same race model as
        // TryDispatchPendingCallback: the side that wins TryRemove is the only side
        // that may invoke the completion.
        internal bool TrySkipDispatch(ulong requestAsyncId, FfiEvent ffiEvent)
        {
            if (!pendingCallbacks.TryGetValue(requestAsyncId, out var pending))
            {
                return false;
            }
            if (pending.DispatchToMainThread)
            {
                return false;
            }
            return TryDispatchPendingCallback(requestAsyncId, ffiEvent);
        }

        private static ulong? ExtractRequestAsyncId(FfiEvent ffiEvent)
        {
            // This switch is only concerned with one-shot async completion callbacks that echo
            // request.RequestAsyncId back through callback.AsyncId. Streaming/incremental events
            // such as RoomEvent or TextStreamReaderEvent are intentionally excluded because they
            // are not modeled as pending one-shot completions.
            return ffiEvent.MessageCase switch
            {
                FfiEvent.MessageOneofCase.Connect => ffiEvent.Connect?.AsyncId,
                FfiEvent.MessageOneofCase.PublishTrack => ffiEvent.PublishTrack?.AsyncId,
                FfiEvent.MessageOneofCase.PublishData => ffiEvent.PublishData?.AsyncId,
                FfiEvent.MessageOneofCase.UnpublishTrack => ffiEvent.UnpublishTrack?.AsyncId,
                FfiEvent.MessageOneofCase.SetLocalName => ffiEvent.SetLocalName?.AsyncId,
                FfiEvent.MessageOneofCase.SetLocalMetadata => ffiEvent.SetLocalMetadata?.AsyncId,
                FfiEvent.MessageOneofCase.SetLocalAttributes => ffiEvent.SetLocalAttributes?.AsyncId,
                FfiEvent.MessageOneofCase.GetStats => ffiEvent.GetStats?.AsyncId,
                FfiEvent.MessageOneofCase.CaptureAudioFrame => ffiEvent.CaptureAudioFrame?.AsyncId,
                FfiEvent.MessageOneofCase.PerformRpc => ffiEvent.PerformRpc?.AsyncId,
                FfiEvent.MessageOneofCase.ByteStreamReaderReadAll => ffiEvent.ByteStreamReaderReadAll?.AsyncId,
                FfiEvent.MessageOneofCase.ByteStreamReaderWriteToFile => ffiEvent.ByteStreamReaderWriteToFile?.AsyncId,
                FfiEvent.MessageOneofCase.ByteStreamOpen => ffiEvent.ByteStreamOpen?.AsyncId,
                FfiEvent.MessageOneofCase.ByteStreamWriterWrite => ffiEvent.ByteStreamWriterWrite?.AsyncId,
                FfiEvent.MessageOneofCase.ByteStreamWriterClose => ffiEvent.ByteStreamWriterClose?.AsyncId,
                FfiEvent.MessageOneofCase.SendFile => ffiEvent.SendFile?.AsyncId,
                FfiEvent.MessageOneofCase.TextStreamReaderReadAll => ffiEvent.TextStreamReaderReadAll?.AsyncId,
                FfiEvent.MessageOneofCase.TextStreamOpen => ffiEvent.TextStreamOpen?.AsyncId,
                FfiEvent.MessageOneofCase.TextStreamWriterWrite => ffiEvent.TextStreamWriterWrite?.AsyncId,
                FfiEvent.MessageOneofCase.TextStreamWriterClose => ffiEvent.TextStreamWriterClose?.AsyncId,
                FfiEvent.MessageOneofCase.SendText => ffiEvent.SendText?.AsyncId,
                FfiEvent.MessageOneofCase.PublishDataTrack => ffiEvent.PublishDataTrack?.AsyncId,
                _ => null,
            };
        }

        private abstract class PendingCallbackBase
        {
            public abstract bool DispatchToMainThread { get; }
            public abstract bool TryComplete(FfiEvent ffiEvent);
            public abstract void Cancel();
        }

        private sealed class PendingCallback<TCallback> : PendingCallbackBase where TCallback : class
        {
            private readonly Func<FfiEvent, TCallback?> selector;
            private readonly Action<TCallback> onComplete;
            private readonly Action? onCancel;
            private readonly bool dispatchToMainThread;

            public override bool DispatchToMainThread => dispatchToMainThread;

            public PendingCallback(
                Func<FfiEvent, TCallback?> selector,
                Action<TCallback> onComplete,
                Action? onCancel,
                bool dispatchToMainThread
            )
            {
                this.selector = selector;
                this.onComplete = onComplete;
                this.onCancel = onCancel;
                this.dispatchToMainThread = dispatchToMainThread;
            }

            public override bool TryComplete(FfiEvent ffiEvent)
            {
                var callback = selector(ffiEvent);
                if (callback == null)
                {
                    return false;
                }

                // onComplete executes on Unity's main-thread SynchronizationContext because
                // FFICallback posts the FfiEvent before dispatch. That keeps completion behavior
                // aligned with the pre-refactor implementation.
                onComplete(callback);
                return true;
            }

            public override void Cancel()
            {
                onCancel?.Invoke();
            }
        }
    }
}
