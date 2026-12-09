#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Convai.Runtime.Transcripts;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Runtime.Facades;
using Convai.Runtime.UI.Transcript;
using Convai.Tests.Fixtures;
using Convai.Tests.Fixtures.Profiling;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Convai.Tests.PlayMode.Presentation
{
    public sealed class TranscriptPresentationReplayTests
    {
        private const int ReplayFrames = 32;

        // The engine retains every turn, so the 1,000-turn case needs no raised limit. Its setup can outlast the
        // default UnityTest timeout, so each case gets ten minutes.
        [UnityTest]
        [Timeout(600000)]
        public IEnumerator PairedVisibleAndHiddenReplayPresentsTheSameDeterministicConversation(
            [Values(20, 1000)] int retained) => ReplayVisibleAndHidden(retained, measure: false);

        [UnityTest]
        [Explicit("Run by hand to measure transcript presentation CPU and GC cost across history sizes.")]
        [Category("DeveloperMeasurement")]
        [Timeout(600000)]
        public IEnumerator PairedVisibleAndHiddenReplayMeasuresTheSameDeterministicConversation(
            [Values(20, 100, 300, 1000)] int retained) => ReplayVisibleAndHidden(retained, measure: true);

        private static IEnumerator ReplayVisibleAndHidden(int retained, bool measure)
        {
            string expected = null;
            foreach (bool visible in new[] { false, true })
            {
                using var capture = measure ? new AllocationByteMeasurement() : null;
                using var replay = new Replay(retained, visible);
                replay.Warm();
                for (int i = 0; i < 3; i++) yield return null;
                replay.Driver.Step = replay.Step;
                replay.Driver.Present = replay.Present;
                if (measure)
                    yield return capture.MeasureFrames(ReplayFrames, TranscriptReplayDriver.UpdateScope, TranscriptReplayDriver.LateScope);
                else
                    for (int i = 0; i < ReplayFrames; i++) yield return null;
                replay.Driver.Step = null;
                replay.Driver.Present = null;
                if (measure)
                {
                    Assert.That(capture.FrameBytes.Count, Is.EqualTo(ReplayFrames));
                    Assert.That(capture.FrameMilliseconds.Count, Is.EqualTo(ReplayFrames));
                    Assert.That(capture.FrameMilliseconds.Sum(), Is.GreaterThan(0), "CPU evidence must be present.");
                }
                Assert.That(replay.Timeline.Entries.Count(entry => entry.IsFinal), Is.EqualTo(retained));
                Assert.That(replay.Rows, Is.EqualTo(visible ? retained + 1 : 0));
                if (visible)
                {
                    Assert.That(replay.Scroll.content.rect.height, Is.GreaterThanOrEqualTo((retained + 1) * 50 - 1));
                    Assert.That(replay.Scroll.verticalNormalizedPosition, Is.EqualTo(0).Within(0.001));
                }
                string signature = replay.Signature();
                if (expected == null) expected = signature;
                else Assert.That(signature, Is.EqualTo(expected), "Visibility must preserve canonical text, order and timestamps.");
                if (measure)
                    TestContext.WriteLine($"transcript-replay retained={retained} visible={visible} frames={ReplayFrames} cpu-p50-ms={Percentile(capture.FrameMilliseconds, .5):F4} cpu-p95-ms={Percentile(capture.FrameMilliseconds, .95):F4} cpu-max-ms={capture.FrameMilliseconds.Max():F4} gc-total-bytes={capture.Bytes} gc-p95-bytes={Percentile(capture.FrameBytes.Select(x => (double)x).ToArray(), .95):F0} gc-max-bytes={capture.FrameBytes.Max()}");
            }
        }

        private static double Percentile(IEnumerable<double> values, double percentile)
        {
            double[] sorted = values.OrderBy(x => x).ToArray();
            return sorted[Math.Max(0, (int)Math.Ceiling(sorted.Length * percentile) - 1)];
        }

        private sealed class Replay : IDisposable
        {
            private readonly GameObject _root, _host, _prefab;
            private readonly EventHub _hub;
            private readonly RoomTranscriptEngine _engine;
            private readonly ConvaiTranscripts _transcripts;
            private readonly Action _lateUpdate;
            private readonly CharacterTranscriptReceived[] _events = new CharacterTranscriptReceived[160];
            private int _next;
            private float _seconds;
            private readonly int _retained;
            private static readonly DateTime Epoch = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            internal TranscriptReplayDriver Driver { get; }
            internal ScrollRect Scroll { get; }
            internal TranscriptTimeline Timeline => _transcripts.CurrentTimeline;
            internal int Rows => Scroll.content.childCount;

            internal Replay(int retained, bool visible)
            {
                _retained = retained;
                _hub = new EventHub(new ImmediateUnityScheduler());
                // The largest configuration retains more than the default history cap, so it raises the cap.
                _engine = new RoomTranscriptEngine(_hub, null, () => Epoch.AddSeconds(_seconds),
                    Math.Max(RoomTranscriptEngine.DefaultMaxClosedTurns, retained));
                _transcripts = new ConvaiTranscripts(_engine);
                _root = new GameObject("Transcript replay canvas", typeof(RectTransform), typeof(Canvas));
                _root.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
                GameObject viewport = Child(_root, "Viewport", typeof(Image), typeof(ScrollRect));
                viewport.GetComponent<RectTransform>().sizeDelta = new Vector2(500, 250);
                Scroll = viewport.GetComponent<ScrollRect>();
                Scroll.viewport = viewport.GetComponent<RectTransform>();
                Scroll.content = Child(viewport, "Content", typeof(VerticalLayoutGroup), typeof(ContentSizeFitter)).GetComponent<RectTransform>();
                Scroll.content.anchorMin = new Vector2(0, 1);
                Scroll.content.anchorMax = new Vector2(1, 1);
                Scroll.content.pivot = new Vector2(.5f, 1);
                Scroll.content.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
                VerticalLayoutGroup layout = Scroll.content.GetComponent<VerticalLayoutGroup>();
                layout.childControlHeight = false;
                layout.childForceExpandHeight = false;
                _prefab = new GameObject("Synthetic bubble", typeof(RectTransform), typeof(LayoutElement), typeof(ChatMessageBubble));
                _prefab.SetActive(false);
                _prefab.GetComponent<RectTransform>().sizeDelta = new Vector2(500, 50);
                TMP_FontAsset font = UnityEditor.AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(
                    SdkTestPaths.AssetRoot + "Art/UI/Fonts/Inter/Inter_18pt-Medium SDF.asset");
                Assert.That(font, Is.Not.Null, "Use the shipped font for actual TMP presentation.");
                var sender = Child(_prefab, "Sender", typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
                var message = Child(_prefab, "Message", typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
                sender.font = message.font = font;
                sender.fontSize = message.fontSize = 12;
                Set(_prefab.GetComponent<ChatMessageBubble>(), "senderUI", sender);
                Set(_prefab.GetComponent<ChatMessageBubble>(), "messageUI", message);
                _host = new GameObject("Injected transcript view");
                _host.SetActive(false); // Drive presentation without a manager or transport lookup.
                var ui = _host.AddComponent<ChatTranscriptUI>();
                Set(ui, "chatContainer", Scroll.content);
                Set(ui, "scrollRect", Scroll);
                Set(ui, "characterMessagePrefab", _prefab);
                Set(ui, "playerMessagePrefab", _prefab);
                Set(ui, "_unscaledTime", (Func<float>)(() => _seconds));
                Set(ui, "_boundTranscripts", _transcripts);
                var apply = (Action<bool>)typeof(ChatTranscriptUI).GetMethod("ApplyPresentationEnabled", BindingFlags.Instance | BindingFlags.NonPublic).CreateDelegate(typeof(Action<bool>), ui);
                _transcripts.PresentationEnabledChanged += apply;
                _transcripts.SetPresentationEnabled(visible);
                apply(visible);
                _lateUpdate = (Action)typeof(ChatTranscriptUI).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic).CreateDelegate(typeof(Action), ui);
                Driver = _root.AddComponent<TranscriptReplayDriver>();
                for (int i = 0; i < retained; i++)
                {
                    _hub.Publish(PlayerTranscriptReceived.Create("player", "Player", "Synthetic retained turn " + i, TranscriptionPhase.Completed, turnId: "typed-" + i, messageId: "typed-" + i, sourceKind: TranscriptSegmentSourceKind.PlayerTypedText, timestamp: Epoch.AddSeconds(i)));
                }
                for (int i = 0; i < _events.Length; i++)
                {
                    string delta = i == 0 ? "Synthetic reply " + new string('x', 16) : "x";
                    _events[i] = new CharacterTranscriptReceived(
                        "character",
                        "Character",
                        delta,
                        TranscriptLifecycle.Streaming,
                        turnId: "reply",
                        messageId: "reply",
                        responseId: "reply",
                        sourceKind: TranscriptSegmentSourceKind.BotLlmPreview,
                        isSpoken: false,
                        timestamp: Epoch.AddSeconds(retained + i / 240.0));
                }
            }

            internal void Warm()
            {
                for (int i = 0; i < 8; i++) { Step(); Present(); }
            }
            internal void Step()
            {
                if (_next >= _events.Length) return;
                for (int i = 0; i < 4; i++)
                {
                    _seconds = _retained + _next / 240f;
                    _hub.Publish(_events[_next++]);
                }
            }
            internal void Present() => _lateUpdate();
            internal string Signature() => string.Join("|", Timeline.Entries
                .Select(entry => entry.Id + ":" + entry.Text + ":" + entry.CreatedAtUtc.Ticks + ":" + entry.UpdatedAtUtc.Ticks));
            public void Dispose()
            {
                Object.DestroyImmediate(_host);
                Object.DestroyImmediate(_root);
                Object.DestroyImmediate(_prefab);
                _transcripts.Dispose();
                _engine.Dispose();
            }
            private static GameObject Child(GameObject parent, string name, params Type[] types)
            {
                var all = new[] { typeof(RectTransform) }.Concat(types).ToArray();
                var child = new GameObject(name, all);
                child.transform.SetParent(parent.transform, false);
                return child;
            }
            private static void Set(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
        }
    }
}
#endif
