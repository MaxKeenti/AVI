var NativeLib = {
    $LKBridge: {
        Data: null, // Map<number, object>
        Pointers: null, // Map<object, number>
        RefCount: null, // Map<number, number>
        Debug: false,
        RefIndex: 1,
        Stack: [],
        StackCSharp: [],
        FunctionInstance: null, // Current instance in a callback ( = this )
        NullPtr: 0,
        AudioTiming: null,
        MicrophonePermission: null,

        // What the browser last said about the page's microphone, in the values of the MicrophoneAccess
        // enum (C#). `state` is the permission: 0 not known, 1 the player has not decided, 2 granted,
        // 3 denied. `device` is what the last request found wrong with the microphone itself: 0 nothing,
        // 4 none connected, 5 could not be opened. The first call asks the browser for the permission,
        // whose answer and later changes arrive on their own; nothing here captures audio.
        EnsureMicrophonePermission: function () {
            var permission = LKBridge.MicrophonePermission;
            if (permission) return permission;

            permission = LKBridge.MicrophonePermission =
                { state: 0, device: 0, request: null, status: null, refused: false };
            if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
                // A page that may not capture at all (not a secure context) is denied whatever the
                // browser says of its permission, so the permission is not asked for and cannot
                // overwrite this.
                permission.state = 3;
                return permission;
            }

            try {
                if (navigator.permissions && navigator.permissions.query) {
                    navigator.permissions.query({ name: 'microphone' }).then(function (status) {
                        permission.status = status;
                        // A request that was refused before this answer came keeps its refusal on a page
                        // the browser calls granted, as one refused after it does.
                        if (!(permission.refused && status.state === 'granted')) {
                            LKBridge.ReadMicrophonePermission(permission);
                        }
                        status.onchange = function () {
                            // The player changed the page's setting: what an earlier request found is stale.
                            permission.device = 0;
                            LKBridge.ReadMicrophonePermission(permission);
                        };
                    }).catch(function () { });
                }
            } catch (error) {
                // A browser that cannot be asked about the microphone leaves the state not known.
            }
            return permission;
        },

        ReadMicrophonePermission: function (permission) {
            var state = permission.status.state;
            permission.state = state === 'prompt' ? 1 : state === 'granted' ? 2 : state === 'denied' ? 3 : 0;
        },

        // One answer for a microphone button: what the last request found wrong with the microphone itself,
        // otherwise the permission. A refusal and a change of the permission clear the former.
        MicrophoneAccess: function (permission) {
            return permission.device || permission.state;
        },

        EnsureAudioTimingContext: function () {
            var timing = LKBridge.AudioTiming;
            if (!timing) {
                timing = LKBridge.AudioTiming = {
                    context: null,
                    probes: new Map(),
                    nextId: 1
                };
            }

            try {
                if (!timing.context) {
                    var AudioContextClass = window.AudioContext || window.webkitAudioContext;
                    if (AudioContextClass) timing.context = new AudioContextClass();
                }
                if (timing.context && timing.context.state === 'suspended') timing.context.resume();
            } catch (error) {
                // Media-time clocking remains available when Web Audio is unavailable.
            }

            return timing;
        },

        EnsureAudioTimingAnalyser: function (probe) {
            var timing = LKBridge.AudioTiming;
            var context = timing && timing.context;
            if (!probe || !probe.element) return;

            var stream = probe.element.srcObject;
            var audioTracks = stream && typeof stream.getAudioTracks === 'function'
                ? stream.getAudioTracks()
                : [];
            var audioTrack = audioTracks.length > 0 ? audioTracks[0] : null;
            var sourceChanged = probe.analyser &&
                (probe.analyserStream !== stream ||
                 probe.analyserTrack !== audioTrack ||
                 !audioTrack ||
                 audioTrack.readyState === 'ended');
            if (sourceChanged) {
                try { probe.source.disconnect(); } catch (error) { }
                probe.source = null;
                probe.analyser = null;
                probe.analyserBuffer = null;
                probe.analyserStream = null;
                probe.analyserTrack = null;
                probe.analyserAvailable = false;
                probe.signalActive = false;
                probe.belowStopSinceMs = -1;
                probe.signalStart = -1;
                probe.discontinuityGeneration++;
            }
            if (probe.analyser ||
                !context ||
                !stream ||
                !audioTrack ||
                audioTrack.readyState === 'ended')
                return;

            try {
                probe.source = context.createMediaStreamSource(stream);
                probe.analyser = context.createAnalyser();
                // Keep enough waveform history to recover onset across a normal WebGL frame hitch.
                // Continuous monitoring below handles inter-response gaps; this larger window
                // protects the first monitor tick after a temporarily blocked browser main thread.
                probe.analyser.fftSize = 8192;
                probe.analyser.smoothingTimeConstant = 0;
                probe.analyserBuffer = new Float32Array(probe.analyser.fftSize);
                probe.source.connect(probe.analyser);
                probe.analyserStream = stream;
                probe.analyserTrack = audioTrack;
            } catch (error) {
                if (probe.source) {
                    try { probe.source.disconnect(); } catch (disconnectError) { }
                }
                probe.source = null;
                probe.analyser = null;
                probe.analyserBuffer = null;
                probe.analyserStream = null;
                probe.analyserTrack = null;
            }
        },

        UpdateAudioTimingProbe: function (probe) {
            var timing = LKBridge.AudioTiming;
            if (!timing || !probe || !probe.element) return;

            var now = performance.now();
            var raw = Number(probe.element.currentTime);
            if (!isFinite(raw) || raw < 0) raw = probe.lastRaw;
            var delta = raw - probe.lastRaw;
            var elapsed = Math.max(0, (now - probe.lastReadMs) / 1000);
            if (delta < -0.001) {
                probe.discontinuityGeneration++;
            } else if (delta > 0 && !probe.blocked) {
                if (delta > elapsed + 0.250) probe.discontinuityGeneration++;
                probe.logical += delta;
            } else if (delta > 0.001 && probe.blocked) {
                probe.discontinuityGeneration++;
            }
            probe.lastRaw = raw;
            probe.lastReadMs = now;

            if (probe.element.paused || probe.element.ended) {
                probe.blocked = true;
                probe.state = 0;
            } else if (probe.state !== 2) {
                probe.blocked = false;
                probe.state = 1;
            }

            var context = timing.context;
            LKBridge.EnsureAudioTimingAnalyser(probe);

            probe.analyserAvailable = !!(context && context.state === 'running' && probe.analyser);
            if (!probe.analyserAvailable) return;

            probe.analyser.getFloatTimeDomainData(probe.analyserBuffer);
            var firstStartFrame = -1;
            var aboveStop = false;
            for (var i = 0; i < probe.analyserBuffer.length; i++) {
                var magnitude = Math.abs(probe.analyserBuffer[i]);
                if (firstStartFrame < 0 && magnitude >= (500 / 32768)) firstStartFrame = i;
                if (magnitude >= (250 / 32768)) aboveStop = true;
            }

            if (!probe.signalActive && firstStartFrame >= 0) {
                var sampleRate = context.sampleRate > 0 ? context.sampleRate : 48000;
                var framesBehind = probe.analyserBuffer.length - 1 - firstStartFrame;
                probe.signalStart = Math.max(0, probe.logical - (framesBehind / sampleRate));
                probe.signalGeneration++;
                probe.signalActive = true;
                probe.belowStopSinceMs = -1;
            } else if (probe.signalActive) {
                if (aboveStop) {
                    probe.belowStopSinceMs = -1;
                } else if (probe.belowStopSinceMs < 0) {
                    probe.belowStopSinceMs = now;
                } else if (now - probe.belowStopSinceMs >= 500) {
                    probe.signalActive = false;
                    probe.belowStopSinceMs = -1;
                }
            }
        },

        StartAudioTimingMonitor: function (probe) {
            if (!probe || probe.monitoring) return;

            probe.monitoring = true;
            var monitor = function () {
                var timing = LKBridge.AudioTiming;
                if (!probe.monitoring || !timing || !timing.probes.has(probe.id)) return;

                LKBridge.UpdateAudioTimingProbe(probe);
                probe.monitorFrame = requestAnimationFrame(monitor);
            };
            probe.monitorFrame = requestAnimationFrame(monitor);
        },

        DynCall: function (sig, fnc, args) {
            if (typeof Runtime !== 'undefined' && typeof Runtime.dynCall === 'function') {
                return Runtime.dynCall(sig, fnc, args);
            }

            if (sig === 'vi') {
                return ({{{ makeDynCall('vi', 'fnc') }}}).apply(null, args);
            }

            var legacy = (typeof Module !== 'undefined') ? Module['dynCall_' + sig] : undefined;
            if (typeof legacy === 'function') {
                return legacy.apply(null, [fnc].concat(args));
            }

            var table = (typeof Module !== 'undefined' && Module['wasmTable']) ? Module['wasmTable'] : (typeof wasmTable !== 'undefined' ? wasmTable : undefined);
            if (table && typeof table.get === 'function') {
                return table.get(fnc).apply(null, args);
            }
        },

        NewRef: function () {
            var nPtr = LKBridge.RefIndex++;
            LKBridge.RefCount.set(nPtr, 0);
            LKBridge.SetRef(nPtr, null); // Set to null by default
            return nPtr;
        },

        FreeRef: function (ptr) {
            var obj = LKBridge.Data.get(ptr);
            LKBridge.Data.delete(ptr);
            LKBridge.RefCount.delete(ptr);
            LKBridge.Pointers.delete(obj);
        },

        SetRef: function (ptr, obj) {
            LKBridge.Data.set(ptr, obj);

            if (typeof obj === 'object' && obj !== null) {
                LKBridge.Pointers.set(obj, ptr);
            }
        },

        GetOrNewRef: function (obj) {
            var ptr = LKBridge.Pointers.get(obj);
            if (ptr === undefined || typeof obj !== 'object' || obj === null) {
                ptr = LKBridge.NewRef();
                LKBridge.SetRef(ptr, obj);
            }

            return ptr;
        },

        AddRef: function (ptr) {
            LKBridge.RefCount.set(ptr, LKBridge.RefCount.get(ptr) + 1);
            return ptr;
        },

        RemRef: function (ptr) {
            var count = LKBridge.RefCount.get(ptr) - 1;
            LKBridge.RefCount.set(ptr, count);

            if (count < 0) {
                console.error('LKBridge: The ref count of ' + ptr +  '(obj: ' + LKBridge.Data.get(ptr) + ') is negative ( Ptr management is wrong ! )');
            }
            
            if (count <= 0) {
                LKBridge.FreeRef(ptr);
            }

            return ptr;
        }
    },

    NewRef: function () {
        return LKBridge.AddRef(LKBridge.NewRef());
    },
    
    AddRef: function (ptr) {
        LKBridge.AddRef(ptr);
    },

    RemRef: function (ptr) {
        LKBridge.RemRef(ptr);
        return true;
    },
    
    SetRef: function(ptr){
        var value = LKBridge.Stack[0];
        LKBridge.Stack = [];
        LKBridge.SetRef(ptr, value);
    },

    InitLiveKit: function (debug) {
        // When initializing these variables directly, emscripten replace the type by {} (not sure why)
        LKBridge.Debug = debug === 1;
        LKBridge.Data = new Map();
        LKBridge.Pointers = new Map();
        LKBridge.RefCount = new Map();

        window.lkinternal = LKBridge;
    },

    GetProperty: function (ptr) {
        var key = LKBridge.Stack[0];
        LKBridge.Stack = [];

        var p = LKBridge.Data.get(ptr);
        var obj = p[key];
        
        return LKBridge.AddRef(LKBridge.GetOrNewRef(obj));
    },

    SetProperty: function (ptr) {
        var key = LKBridge.Stack[0];
        var value = LKBridge.Stack[1];
        LKBridge.Stack = [];

        var obj = LKBridge.Data.get(ptr);
        obj[key] = value;
    },

    IsNull: function (ptr) {
        return LKBridge.Data.get(ptr) === null;
    },

    IsUndefined: function (ptr) {
        return LKBridge.Data.get(ptr) === undefined;
    },

    IsString: function (ptr) {
        var obj = LKBridge.Data.get(ptr);
        return typeof obj === 'string' || obj instanceof String;
    },

    IsNumber: function (ptr) {
        var obj = LKBridge.Data.get(ptr);
        return typeof obj === 'number' && !isNaN(obj);
    },

    IsBoolean: function (ptr) {
        var obj = LKBridge.Data.get(ptr);
        return typeof obj === 'boolean';
    },

    IsObject: function (ptr) {
        var obj = LKBridge.Data.get(ptr);
        return typeof obj === 'object' && obj !== null;
    },

    PushNull: function () {
        LKBridge.Stack.push(null);
    },

    PushUndefined: function () {
        LKBridge.Stack.push(undefined);
    },

    PushNumber: function (nb) {
        LKBridge.Stack.push(nb);
    },

    PushBoolean: function (bool) {
        LKBridge.Stack.push(bool === 1);
    },

    PushString: function (str) {
        LKBridge.Stack.push(UTF8ToString(str));
    },

    PushStruct: function (json) {
        LKBridge.Stack.push(JSON.parse(UTF8ToString(json)));
    },

    PushData: function (data, offset, size) {
        var of = data + offset;
        LKBridge.Stack.push(HEAPU8.subarray(of, of + size));
    },

    PushFunction: function (ptr, fnc, labelPtr) {
        var label = UTF8ToString(labelPtr);
        LKBridge.Stack.push(function () {
            if (!LKBridge.Data.has(ptr)) {
                console.warn("Trying to fire an event on a freed object", ptr, fnc, label);
                return;
            } 
            
            try{
                LKBridge.StackCSharp = Array.from(arguments);
                LKBridge.FunctionInstance = this;

                LKBridge.DynCall('vi', fnc, [LKBridge.AddRef(ptr)]);

                LKBridge.FunctionInstance = null;
                LKBridge.StackCSharp = [];
            } catch (e) {
                // Only the argument count: the arguments carry participants, metadata and data payloads.
                console.error("An error occured when calling C# callback", fnc, e, label,
                    "with " + LKBridge.StackCSharp.length + " argument(s)");
            }
        });
    },

    PushObject: function (ptr) {
        LKBridge.Stack.push(LKBridge.Data.get(ptr));
    },

    CallMethod: function (ptr, str) {
        var stack = LKBridge.Stack;
        LKBridge.Stack = [];
        
        var obj = LKBridge.Data.get(ptr);
        var mName = UTF8ToString(str);
        var fnc = obj[mName];
        var result = undefined;
        
        try{
            result = fnc.apply(obj, stack);
        }catch (e) {
            // Only the argument count: connect's arguments are the room URL and its access token.
            console.error("Internal issue when calling " + mName + " with " + stack.length + " argument(s)\n", e)
        }
        
        return LKBridge.AddRef(LKBridge.GetOrNewRef(result));
    },

    NewInstance: function (ptr, toPtr, clazz) {
        var stack = LKBridge.Stack;
        LKBridge.Stack = [];

        var obj;
        if (ptr === 0) {
            obj = window;
        } else {
            obj = LKBridge.Data.get(ptr);
        }

        var clazz = UTF8ToString(clazz);
        
        var inst = undefined;
        try{
            inst = new (Function.prototype.bind.apply(obj[clazz], stack));
        }catch (e) {
            console.error("Internal issue when trying to instantiate " + clazz + " with " + stack.length +
                " argument(s)\n", e)
        }
        LKBridge.SetRef(toPtr, inst);
    },

    ShiftStack: function () {
        var v = LKBridge.StackCSharp.shift();
        return LKBridge.AddRef(LKBridge.GetOrNewRef(v));
    },

    GetFunctionInstance: function () {
        var v = LKBridge.FunctionInstance;
        return LKBridge.AddRef(LKBridge.GetOrNewRef(v));
    },

    GetString: function (ptr) {
        var value = LKBridge.Data.get(ptr);
        if (value === undefined || value === null)
            return null;

        var bufferSize = lengthBytesUTF8(value) + 1;
        var buffer = _malloc(bufferSize);
        stringToUTF8(value, buffer, bufferSize);
        return buffer;
    },

    GetNumber: function (ptr) {
        return LKBridge.Data.get(ptr);
    },

    GetBoolean: function (ptr) {
        return LKBridge.Data.get(ptr);
    },
    
    CopyData: function(ptr, buff, offset, count) {
        var value = LKBridge.Data.get(ptr);
        var arr = new Uint8Array(value, offset, count);
        HEAPU8.set(arr, buff);
    },

    RetrieveBridgeObject: function(){
        return LKBridge.AddRef(LKBridge.GetOrNewRef(LKBridge));
    },
    
    RetrieveWindowObject: function(){
        return LKBridge.AddRef(LKBridge.GetOrNewRef(window));
    },

    // Read-only WebGL remote-audio timing. The HTML audio element remains the only audible
    // output; the analyser branch is intentionally left unconnected to AudioContext.destination.
    ConvaiWebGLAudioTiming_ResumeContext: function () {
        LKBridge.EnsureAudioTimingContext();
    },

    ConvaiWebGLAudioTiming_Create: function (elementPtr) {
        var timing = LKBridge.EnsureAudioTimingContext();
        if (!timing) return 0;

        var element = LKBridge.Data.get(elementPtr);
        if (!element) return 0;

        var id = timing.nextId++;
        var now = performance.now();
        var raw = Number(element.currentTime);
        if (!isFinite(raw) || raw < 0) raw = 0;
        var probe = {
            id: id,
            element: null,
            logical: raw,
            lastRaw: raw,
            lastReadMs: now,
            state: 0,
            blocked: true,
            source: null,
            analyser: null,
            analyserBuffer: null,
            analyserStream: null,
            analyserTrack: null,
            analyserAvailable: false,
            signalActive: false,
            belowStopSinceMs: -1,
            signalStart: -1,
            signalGeneration: 0,
            discontinuityGeneration: 0,
            stallCount: 0,
            elementReplacementCount: 0,
            baseVolume: 1,
            playbackGain: 1,
            gainAnimationGeneration: 0,
            monitoring: false,
            monitorFrame: 0,
            listeners: null
        };

        timing.probes.set(id, probe);
        // NativeLib only exists while Emscripten merges this library. Call the emitted
        // runtime function instead so the generated framework does not retain a dangling
        // reference to the build-time library object.
        _ConvaiWebGLAudioTiming_SetElement(id, elementPtr);
        // Initial attachment is not a replacement/discontinuity.
        probe.discontinuityGeneration = 0;
        probe.elementReplacementCount = 0;
        // Signal state must keep advancing while no lip-sync response is active. Unity only polls
        // during an indexed response; without this monitor, the previous response can remain marked
        // active across the inter-response silence and the next response never gets a fresh onset.
        LKBridge.StartAudioTimingMonitor(probe);
        return id;
    },

    ConvaiWebGLAudioTiming_SetElement: function (probeId, elementPtr) {
        var timing = LKBridge.AudioTiming;
        var probe = timing && timing.probes.get(probeId);
        var element = LKBridge.Data.get(elementPtr);
        if (!probe || !element || probe.element === element) return;

        if (probe.element && probe.listeners) {
            probe.gainAnimationGeneration++;
            try { probe.element.volume = probe.baseVolume; } catch (error) { }
            Object.keys(probe.listeners).forEach(function (eventName) {
                probe.element.removeEventListener(eventName, probe.listeners[eventName]);
            });
            probe.elementReplacementCount++;
            probe.discontinuityGeneration++;
        }

        if (probe.source) {
            try { probe.source.disconnect(); } catch (error) { }
        }
        probe.source = null;
        probe.analyser = null;
        probe.analyserBuffer = null;
        probe.analyserStream = null;
        probe.analyserTrack = null;
        probe.analyserAvailable = false;
        probe.signalActive = false;
        probe.belowStopSinceMs = -1;
        probe.signalStart = -1;

        probe.element = element;
        var elementVolume = Number(element.volume);
        probe.baseVolume = isFinite(elementVolume) ? Math.max(0, Math.min(1, elementVolume)) : 1;
        try { element.volume = probe.baseVolume * probe.playbackGain; } catch (error) { }
        var raw = Number(element.currentTime);
        probe.lastRaw = isFinite(raw) && raw >= 0 ? raw : 0;
        probe.lastReadMs = performance.now();
        probe.blocked = !!element.paused || !!element.ended;
        probe.state = probe.blocked ? 0 : 1;

        var captureBeforeFreeze = function () {
            var eventRaw = Number(probe.element.currentTime);
            if (!isFinite(eventRaw) || eventRaw < 0) return;
            var eventDelta = eventRaw - probe.lastRaw;
            if (eventDelta < -0.001) probe.discontinuityGeneration++;
            else if (eventDelta > 0) probe.logical += eventDelta;
            probe.lastRaw = eventRaw;
            probe.lastReadMs = performance.now();
        };
        var playing = function () {
            var resumeRaw = Number(probe.element.currentTime);
            if (isFinite(resumeRaw) && resumeRaw >= 0) {
                if (resumeRaw < probe.lastRaw - 0.001 || resumeRaw > probe.lastRaw + 0.250)
                    probe.discontinuityGeneration++;
                probe.lastRaw = resumeRaw;
            }
            probe.lastReadMs = performance.now();
            probe.blocked = false;
            probe.state = 1;
        };
        var pause = function () { captureBeforeFreeze(); probe.blocked = true; probe.state = 0; };
        var ended = function () { captureBeforeFreeze(); probe.blocked = true; probe.state = 0; };
        var waiting = function () {
            captureBeforeFreeze();
            if (probe.state !== 2) probe.stallCount++;
            probe.blocked = true;
            probe.state = 2;
        };
        var stalled = function () {
            captureBeforeFreeze();
            if (probe.state !== 2) probe.stallCount++;
            probe.blocked = true;
            probe.state = 2;
        };
        probe.listeners = { playing: playing, pause: pause, ended: ended, waiting: waiting, stalled: stalled };
        Object.keys(probe.listeners).forEach(function (eventName) {
            element.addEventListener(eventName, probe.listeners[eventName]);
        });
        // Warm the analyser at attachment time. Waiting for the first lip-sync timing read can
        // miss a short first response that begins before its data-channel animation packet.
        LKBridge.EnsureAudioTimingAnalyser(probe);
    },

    ConvaiWebGLAudioTiming_Read: function (
        probeId,
        positionPtr,
        signalStartPtr,
        signalGenerationPtr,
        discontinuityGenerationPtr,
        playbackStatePtr,
        analyserAvailablePtr,
        stallCountPtr,
        elementReplacementCountPtr,
        signalActivePtr) {
        var timing = LKBridge.AudioTiming;
        var probe = timing && timing.probes.get(probeId);
        if (!probe || !probe.element) return 0;

        LKBridge.UpdateAudioTimingProbe(probe);

        HEAPF64[positionPtr >> 3] = probe.logical;
        HEAPF64[signalStartPtr >> 3] = probe.signalStart;
        HEAP32[signalGenerationPtr >> 2] = probe.signalGeneration;
        HEAP32[discontinuityGenerationPtr >> 2] = probe.discontinuityGeneration;
        HEAP32[playbackStatePtr >> 2] = probe.state;
        HEAP32[analyserAvailablePtr >> 2] = probe.analyserAvailable ? 1 : 0;
        HEAP32[stallCountPtr >> 2] = probe.stallCount;
        HEAP32[elementReplacementCountPtr >> 2] = probe.elementReplacementCount;
        HEAP32[signalActivePtr >> 2] = probe.signalActive ? 1 : 0;
        return 1;
    },

    // Voice level: the newest 20 ms of the timing probe's analyser, read on demand. The analyser
    // taps the stream ahead of the element, so the reading is scaled by what the element plays it
    // at: a muted, paused or ducked voice reads as quiet as it sounds.
    ConvaiWebGLAudioTiming_ReadLevel: function (probeId, levelPtr) {
        HEAPF32[levelPtr >> 2] = 0;
        var timing = LKBridge.AudioTiming;
        var probe = timing && timing.probes.get(probeId);
        if (!probe || !probe.element) return 0;

        var context = timing.context;
        if (!context) return 0;
        if (context.state === 'suspended') {
            // Asked on every read until a user gesture lets it run, so a refusal must stay quiet.
            try {
                var resumed = context.resume();
                if (resumed && typeof resumed.catch === 'function') resumed.catch(function () { });
            } catch (error) { }
        }
        if (context.state !== 'running' || !probe.analyser) return 0;

        var element = probe.element;
        if (element.muted || element.paused || element.ended) return 1;

        var volume = Number(element.volume);
        if (!isFinite(volume)) volume = 1;

        probe.analyser.getFloatTimeDomainData(probe.analyserBuffer);
        var sampleRate = context.sampleRate > 0 ? context.sampleRate : 48000;
        var count = Math.min(probe.analyserBuffer.length, Math.max(1, Math.round(sampleRate * 0.02)));
        var sum = 0;
        for (var i = probe.analyserBuffer.length - count; i < probe.analyserBuffer.length; i++) {
            var sample = probe.analyserBuffer[i];
            sum += sample * sample;
        }
        var level = Math.sqrt(sum / count) * volume;
        HEAPF32[levelPtr >> 2] = level > 1 ? 1 : (level > 0 ? level : 0);
        return 1;
    },

    ConvaiWebGLAudioTiming_SetGain: function (probeId, targetGain, durationMilliseconds) {
        var timing = LKBridge.AudioTiming;
        var probe = timing && timing.probes.get(probeId);
        if (!probe || !probe.element) return;

        targetGain = Number(targetGain);
        if (!isFinite(targetGain)) targetGain = 1;
        targetGain = Math.max(0, Math.min(1, targetGain));

        durationMilliseconds = Number(durationMilliseconds);
        if (!isFinite(durationMilliseconds)) durationMilliseconds = 0;
        durationMilliseconds = Math.max(0, durationMilliseconds);

        if (probe.playbackGain >= 0.999) {
            var currentVolume = Number(probe.element.volume);
            if (isFinite(currentVolume))
                probe.baseVolume = Math.max(0, Math.min(1, currentVolume));
        }

        var generation = ++probe.gainAnimationGeneration;
        var startGain = probe.playbackGain;
        var startTime = performance.now();
        var update = function (now) {
            if (generation !== probe.gainAnimationGeneration || !probe.element) return;

            var progress = durationMilliseconds <= 0
                ? 1
                : Math.max(0, Math.min(1, (now - startTime) / durationMilliseconds));
            var remainder = 1 - progress;
            remainder *= remainder;
            probe.playbackGain = targetGain + (startGain - targetGain) * remainder;

            try {
                probe.element.volume = Math.max(
                    0,
                    Math.min(1, probe.baseVolume * probe.playbackGain));
            } catch (error) { }

            if (progress < 1)
                requestAnimationFrame(update);
        };

        if (durationMilliseconds <= 0)
            update(startTime);
        else
            requestAnimationFrame(update);
    },

    // Base volume: what the element plays at while the barge-in envelope is fully open. The
    // envelope multiplies it, so a volume set during a duck is heard at once and is what the
    // restore returns to.
    ConvaiWebGLAudioTiming_SetBaseVolume: function (probeId, volume) {
        var timing = LKBridge.AudioTiming;
        var probe = timing && timing.probes.get(probeId);
        if (!probe || !probe.element) return;

        volume = Number(volume);
        if (!isFinite(volume)) return;

        probe.baseVolume = Math.max(0, Math.min(1, volume));
        try {
            probe.element.volume = Math.max(
                0,
                Math.min(1, probe.baseVolume * probe.playbackGain));
        } catch (error) { }
    },

    ConvaiWebGLAudioTiming_Dispose: function (probeId) {
        var timing = LKBridge.AudioTiming;
        var probe = timing && timing.probes.get(probeId);
        if (!probe) return;

        probe.monitoring = false;
        if (probe.monitorFrame) cancelAnimationFrame(probe.monitorFrame);
        probe.gainAnimationGeneration++;
        if (probe.element) {
            try { probe.element.volume = probe.baseVolume; } catch (error) { }
        }
        if (probe.element && probe.listeners) {
            Object.keys(probe.listeners).forEach(function (eventName) {
                probe.element.removeEventListener(eventName, probe.listeners[eventName]);
            });
        }
        if (probe.source) {
            try { probe.source.disconnect(); } catch (error) { }
        }
        timing.probes.delete(probeId);
    },

    // Microphone level: an analyser on the local participant's published microphone track, read on
    // demand. It follows the participant's current track, so a replaced track keeps being measured.
    ConvaiWebGLMicrophoneLevel_Create: function (participantPtr) {
        var timing = LKBridge.EnsureAudioTimingContext();
        var participant = LKBridge.Data.get(participantPtr);
        if (!timing || !participant) return 0;

        if (!timing.microphoneProbes) timing.microphoneProbes = new Map();
        var id = timing.nextId++;
        timing.microphoneProbes.set(id, {
            participant: participant,
            track: null,
            source: null,
            analyser: null,
            buffer: null
        });
        return id;
    },

    ConvaiWebGLMicrophoneLevel_Read: function (probeId, levelPtr) {
        HEAPF32[levelPtr >> 2] = 0;
        var timing = LKBridge.AudioTiming;
        var probe = timing && timing.microphoneProbes && timing.microphoneProbes.get(probeId);
        if (!probe) return 0;

        var track = null;
        try {
            var publication = probe.participant.getTrackPublication
                ? probe.participant.getTrackPublication('microphone')
                : null;
            track = publication && publication.track ? publication.track.mediaStreamTrack : null;
        } catch (error) {
            track = null;
        }
        if (track && track.readyState === 'ended') track = null;

        if (probe.track !== track) {
            if (probe.source) {
                try { probe.source.disconnect(); } catch (error) { }
            }
            probe.track = track;
            probe.source = null;
            probe.analyser = null;
            probe.buffer = null;
        }

        var context = timing.context;
        if (!track || !context) return 0;
        if (context.state === 'suspended') {
            try { context.resume(); } catch (error) { }
        }
        if (context.state !== 'running') return 0;

        if (!probe.analyser) {
            try {
                probe.source = context.createMediaStreamSource(new MediaStream([track]));
                probe.analyser = context.createAnalyser();
                probe.analyser.fftSize = 2048;
                probe.analyser.smoothingTimeConstant = 0;
                probe.buffer = new Float32Array(probe.analyser.fftSize);
                probe.source.connect(probe.analyser);
            } catch (error) {
                probe.source = null;
                probe.analyser = null;
                probe.buffer = null;
                return 0;
            }
        }

        probe.analyser.getFloatTimeDomainData(probe.buffer);
        var sampleRate = context.sampleRate > 0 ? context.sampleRate : 48000;
        var count = Math.min(probe.buffer.length, Math.max(1, Math.round(sampleRate * 0.02)));
        var sum = 0;
        for (var i = probe.buffer.length - count; i < probe.buffer.length; i++) {
            var sample = probe.buffer[i];
            sum += sample * sample;
        }
        var level = Math.sqrt(sum / count);
        HEAPF32[levelPtr >> 2] = level > 1 ? 1 : (level > 0 ? level : 0);
        return 1;
    },

    ConvaiWebGLMicrophoneLevel_Dispose: function (probeId) {
        var timing = LKBridge.AudioTiming;
        var probe = timing && timing.microphoneProbes && timing.microphoneProbes.get(probeId);
        if (!probe) return;

        if (probe.source) {
            try { probe.source.disconnect(); } catch (error) { }
        }
        timing.microphoneProbes.delete(probeId);
    },

    // The page's microphone permission, read without capturing: 0 not known, 1 the player has not
    // decided, 2 granted, 3 denied. What a request found wrong with the microphone is not part of it.
    ConvaiWebGLMicrophonePermission_State: function () {
        return LKBridge.EnsureMicrophonePermission().state;
    },

    // The microphone's access as one answer, read without capturing: what the last request found wrong
    // with the microphone (4 none connected, 5 could not be opened), otherwise the permission.
    ConvaiWebGLMicrophonePermission_Access: function () {
        return LKBridge.MicrophoneAccess(LKBridge.EnsureMicrophonePermission());
    },

    // Asks the browser for the microphone, which prompts the player unless the page already has an
    // answer, and calls back with the access that resulted. The stream it gets is closed at once.
    // Requests made while one is waiting share its answer and are called back in the order they were
    // made.
    ConvaiWebGLMicrophonePermission_Request: function (callback) {
        var permission = LKBridge.EnsureMicrophonePermission();
        var answer = function (access) {
            LKBridge.DynCall('vi', callback, [access]);
        };

        if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) {
            // Nothing to prompt for: the page may not capture, which the state already says.
            answer(LKBridge.MicrophoneAccess(permission));
            return;
        }

        if (!permission.request) {
            var asked;
            try {
                // Whatever a browser returns is awaited as a promise, so nothing below can throw into the
                // player.
                asked = Promise.resolve(navigator.mediaDevices.getUserMedia({ audio: true }));
            } catch (error) {
                // A browser that throws instead of rejecting: the same failure, by the same route.
                asked = Promise.reject(error);
            }

            permission.request = asked.then(function (stream) {
                stream.getTracks().forEach(function (track) {
                    try { track.stop(); } catch (error) { }
                });
                permission.state = 2;
                permission.device = 0;
            }, function (error) {
                // A failed capture is never a grant. The names are sorted as WebGLMicrophoneFailure (C#)
                // sorts them for a failed publish, so the two cannot tell the player different things.
                var name = error && error.name;
                if (name === 'NotAllowedError' || name === 'SecurityError' || name === 'PermissionDeniedError') {
                    // Where the browser itself says the player has not decided, the prompt was closed and
                    // can be shown again. Anything else is a refusal, also on a page the browser calls
                    // granted: there the system keeps the microphone from the browser.
                    permission.device = 0;
                    if (permission.status) LKBridge.ReadMicrophonePermission(permission);
                    if (!permission.status || permission.state !== 1) permission.state = 3;
                    permission.refused = !permission.status;
                } else if (name === 'NotFoundError' || name === 'OverconstrainedError' || name === 'DevicesNotFoundError') {
                    permission.device = 4;
                } else {
                    // NotReadableError, AbortError and any name this bridge does not know: nobody refused,
                    // and the microphone could not be opened.
                    permission.device = 5;
                }
            }).then(function () {
                permission.request = null;
                return LKBridge.MicrophoneAccess(permission);
            }, function () {
                // What a browser handed back was no stream, or something above threw: the request still
                // ends and is answered, and not as a grant.
                permission.request = null;
                permission.device = 5;
                return LKBridge.MicrophoneAccess(permission);
            });
        }

        permission.request.then(answer);
    },

    // Video Receive
    NewTexture: function () {
        var tex = GLctx.createTexture();
        if (!tex){
            console.error("Failed to create a new texture for VideoReceiving")
            return LKBridge.NullPtr;
        }

        var id = GL.getNewId(GL.textures);
        tex.name = id;
        GL.textures[id] = tex;
        return id;
    },

    DestroyTexture: function (id) {
        GLctx.deleteTexture(GL.textures[id]);
    },

    AttachVideo: function (videoPtr, texId) {
        var tex = GL.textures[texId];
        var lastTime = -1;

        var initialVideo = LKBridge.Data.get(videoPtr);
        initialVideo.style.opacity = 0;
        initialVideo.style.width = 0;
        initialVideo.style.height = 0;
        setTimeout(function() {
            initialVideo.play();
        }, 0)
        initialVideo.addEventListener("canplay", (event) => {
            initialVideo.play();
        });
 
        document.body.appendChild(initialVideo);
        var updateVideo = function () {
            var video = LKBridge.Data.get(videoPtr);
            if (video === undefined) {
		        initialVideo.remove();
                return;
	        }
            
            var time = video.currentTime;
            if (!video.paused && video.srcObject !== null && time !== lastTime) {
                lastTime = time;
                GLctx.bindTexture(GLctx.TEXTURE_2D, tex);
                
                // Flip Y
                GLctx.pixelStorei(GLctx.UNPACK_FLIP_Y_WEBGL, true);
                GLctx.texImage2D(GLctx.TEXTURE_2D, 0, GLctx.RGBA, GLctx.RGBA, GLctx.UNSIGNED_BYTE, video);
                GLctx.pixelStorei(GLctx.UNPACK_FLIP_Y_WEBGL, false);

                GLctx.texParameteri(GLctx.TEXTURE_2D, GLctx.TEXTURE_MAG_FILTER, GLctx.LINEAR);
                GLctx.texParameteri(GLctx.TEXTURE_2D, GLctx.TEXTURE_MIN_FILTER, GLctx.LINEAR);
                GLctx.texParameteri(GLctx.TEXTURE_2D, GLctx.TEXTURE_WRAP_S, GLctx.CLAMP_TO_EDGE);
                GLctx.texParameteri(GLctx.TEXTURE_2D, GLctx.TEXTURE_WRAP_T, GLctx.CLAMP_TO_EDGE);
            }
            
            requestAnimationFrame(updateVideo);
        };
        
        requestAnimationFrame(updateVideo);
    },
};

autoAddDeps(NativeLib, '$LKBridge');
mergeInto(LibraryManager.library, NativeLib);
