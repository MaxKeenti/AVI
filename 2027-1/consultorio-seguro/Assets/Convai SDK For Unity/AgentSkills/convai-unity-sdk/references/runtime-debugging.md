# Runtime debugging

1. Read the current Editor state. If Play Mode is already active, inspect the running session before stopping or restarting it. In Edit Mode, complete configuration diagnosis first.
2. Enter Play Mode when runtime evidence is needed, and exit or restart it when a reproduction needs a fresh session. Honor explicit user restrictions on mode changes. Reproducing a problem in Play Mode counts as diagnosis and does not authorize repairs or gameplay actions.
3. In Play Mode, start `TraceRuntimeEvents` with narrow manager/character/event filters. Transcript capture stays off unless requested.
4. Observe a reproduction within the authorized scope. Read the trace and feature diagnosis; use Unity console tools for stack traces. Running a real action or changing a live conversation requires the corresponding action request.
5. Stop a trace you started when done. Trace storage is editor-only, bounded, and cleared on Play Mode exit/domain reload.

Rank evidence: session/pipeline errors, character readiness, turn/action lifecycle, speech/mic state, dynamic-context acknowledgements, then configuration warnings. Never infer success from absence of console errors.
