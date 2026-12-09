# Barge-in

Barge-in lets the player interrupt a character's reply by speaking. This page covers how the SDK fades the interrupted reply and how it detects that the player has started speaking.

Character interruption has two independent parts:

- **Presentation:** character playback fades out instead of cutting off on one audio frame.
- **Detection:** the SDK decides quickly and safely that the player has started speaking.

The smooth playback path works with manual interruption, voice activity events from the Convai service, and optional client voice activity detection. Service detection remains available as the fallback.

## Configuration

Configure barge-in through `TurnTakingOptions.BargeIn`:

```csharp
TurnTakingOptions options = TurnTakingOptions.CreateHandsFreeDefault();
options.BargeIn.SmoothInterruption = true;
options.BargeIn.FadeOutSeconds = 0.12f;
options.BargeIn.ClientDetection = ClientBargeInMode.Disabled;
```

`FadeOutSeconds` is clamped to 0.04 to 0.25 s. The default is 0.12 s.

Safe automatic interruption depends on echo cancellation, so the microphone does not hear the character's own voice. Turn on **Echo Cancellation** as described in [Microphone processing](microphone.md#microphone-processing). A microphone that cannot drain its sent audio uses the push-to-talk [Release tail](turn-taking.md#release-tail).

## Smooth interruption

When an interruption is requested or confirmed, the active character stream follows a short squared gain envelope to zero. Incoming audio from the interrupted reply is then suppressed until playback is restored.

A character counts as responding from its speech start until its reply ends (`CharacterTurnCompleted`). Native playback reports the character's audio as stopped whenever the reply is quiet: before its first audio arrives, about 0.5 s into a pause between sentences, and after its last sentence. Barge-in still treats a quiet reply as active while its speech has started and not stopped, and for up to 2 s after its latest speech stop, or until the reply ends if that comes first. Audio that is playing counts until the reply ends. While a quiet reply is active:

- On-device detection keeps listening, and interrupts the character when it confirms the player's speech only if echo cancellation is active (see [Echo-safety rule](#echo-safety-rule)).
- An interruption fades the quiet reply, so its audio stays suppressed when it resumes.
- An early on-device candidate ducks the quiet reply, and the duck is canceled if the candidate does not persist, including when the reply resumes before the candidate is confirmed.

Faded audio comes back once, when either of these happens:

- The character's next reply, with a new `TurnId`, starts.
- The same reply stops and starts again, which recovers the audio when the service did not act on the interrupt and went on with the reply.

Only a stop after the interruption counts. An interruption in the middle of a sentence suppresses the rest of that sentence, and if the service goes on, its next sentence is heard. An interruption during a pause has no stop after it until the next sentence ends, so if the service goes on, that sentence is suppressed too and the one after it is heard.

The same state transition is published to character audio playback observers, so lip sync and other presentation systems can settle with the audio instead of continuing after the interruption.

This path works for native LiveKit playback and WebGL browser playback.

## Optional client speech detection

Native clients can opt in to local Silero voice activity detection (VAD):

```csharp
options.BargeIn.ClientDetection = ClientBargeInMode.Silero;
```

The detector lives in the `Convai.Modules.ClientVoiceActivity.Silero` assembly, which ships with the package and uses Unity Inference Engine (`com.unity.ai.inference`, a package dependency). The assembly is excluded on WebGL and compiles only with Inference Engine 2.2.1 or a later 2.x version. If the module is unavailable, the SDK logs a warning and keeps using service interruption.

The detector reuses the existing microphone capture, after echo cancellation when that is on. It emits an early candidate after about 32 ms of speech, which ducks the character, and confirms speech after about 192 ms. It holds off for 0.4 s each time character audio becomes audible. No microphone samples or transcript content are written to telemetry.

### Echo-safety rule

Automatic client-triggered interruption requires `LocalAudioPolicy.EnableAcousticEchoCancellation` and an echo canceller that has warmed up on at least 1.5 s of audible character audio since capture last started. The warm-up restarts whenever capture restarts, including resume from background.

On a project with echo cancellation enabled, a local candidate does not duck playback until that warm-up has passed either. Without echo cancellation, a local speech candidate may still duck character playback, but the service remains authoritative for committing the interruption. This prevents character audio leaking into the microphone from repeatedly interrupting itself.

While client detection is running, every character reply's `[ClientLatency]` summary, written when the reply ends, ends with a `ClientBargeIn` part, even when the detector raised nothing:

```text
ClientBargeIn: candidates=N aecWarm=b aecAtTurnEnd=b [audioPlaying→firstCandidate=Xms] [audioPlaying→firstConfirmed=Yms]
```

`aecWarm` is the echo cancellation state at the last client marker, or at turn end when `candidates=0`; `aecAtTurnEnd` is the live state of the microphone's canceller when the reply ended. The two timings appear only when that event happened. With detection off, or on WebGL, the part is absent. On a speaker route with the player silent, expect `candidates=0` and no `InterruptSent trigger=ClientVoiceActivity` marker.

To see it, enable **Debug** in the **Diagnostics** section of the Convai Room Manager Inspector. The summaries go to the log only; register your own `ILogSink` if you want them in a file. The per-marker `[ClientBargeIn]` lines also need `LogCategory.Audio` logging at Debug.

## Platform limits

- Client Silero detection is native-only.
- WebGL receives smooth interruption but continues to use service detection.
- Each target device still needs microphone and speaker testing, because echo behavior depends on the physical route.

## See also

- [Turn-taking](turn-taking.md): hands-free and push-to-talk, including interrupt-on-press.
- [Microphone](microphone.md): echo cancellation, noise suppression and gain control.
- [Logging](logging.md): log categories and sinks.
