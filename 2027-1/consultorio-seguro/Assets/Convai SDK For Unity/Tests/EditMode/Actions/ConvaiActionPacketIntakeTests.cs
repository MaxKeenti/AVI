using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.Logging;
using Convai.Domain.Types;
using Convai.Runtime.Actions;
using Convai.Runtime;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Facades;
using Convai.Runtime.Logging;
using Convai.Runtime.Protocol;
using Convai.Shared.Actions;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.EditMode.Infrastructure;
using Convai.Tests.Fixtures;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Actions
{
    /// <summary>Real packets, public events and a real dispatcher share the admission contract.</summary>
    public sealed class ConvaiActionPacketIntakeTests
    {
        private static readonly FieldInfo LoggingSnapshot = typeof(LoggingConfig).GetField(
            "_current", BindingFlags.Static | BindingFlags.NonPublic);

        private readonly List<string> _order = new();
        private readonly JArray _trace = new();
        private readonly List<ConvaiActionInvocation> _executed = new();
        private readonly List<ConvaiActionResponseFilterDiagnostic> _diagnostics = new();
        private readonly List<IReadOnlyList<ConvaiActionCommand>> _characterBatches = new();
        private readonly List<CharacterActionReceived> _roomBatches = new();
        private RTVIHandlerTests.RtviTestContext _context;
        private ConvaiEvents _events;
        private ConvaiCharacter _character;
        private ConvaiActionDispatcher _dispatcher;
        private RecordingExecutor _executor;
        private Action<IReadOnlyList<ConvaiActionCommand>> _beforeDispatch;
        private UnityScheduler _ownedScheduler;
        private GameObject _host;
        private QuietConsole _quiet;
        private TestLogSink _sink;
        private object _loggingSnapshot;
        private int _thread;
        private int _frame;

        private sealed class RecordingExecutor : MonoBehaviour, IConvaiActionExecutor
        {
            internal Action<ConvaiActionInvocation> Execute;
            internal Task<ConvaiActionExecutionResult> Completion;

            public Task<ConvaiActionExecutionResult> ExecuteAsync(
                ConvaiActionInvocation invocation, CancellationToken cancellationToken)
            {
                Execute(invocation);
                return Completion ?? Task.FromResult(ConvaiActionExecutionResult.Succeeded("packet accepted"));
            }
        }

        [SetUp]
        public void SetUp()
        {
            _quiet = QuietConsole.HideWarnings();
            _loggingSnapshot = LoggingSnapshot.GetValue(null);
            _sink = new TestLogSink();
            ConvaiLogger.RegisterSink(_sink);
            _order.Clear();
            _trace.Clear();
            _executed.Clear();
            _diagnostics.Clear();
            _characterBatches.Clear();
            _roomBatches.Clear();
            _beforeDispatch = null;
            _ownedScheduler = null;
        }

        [TearDown]
        public void TearDown()
        {
            _events?.Dispose();
            if (_host != null) Object.DestroyImmediate(_host);
            _context?.Handler.DetachFromTransport();
            if (_ownedScheduler != null) Object.DestroyImmediate(_ownedScheduler.gameObject);
            ConvaiLogger.UnregisterSink(_sink);
            LoggingSnapshot.SetValue(null, _loggingSnapshot);
            _quiet.Dispose();
        }

        private void CreateCharacter(bool roomFirst, bool detail)
        {
            LoggingSnapshot.SetValue(null, new LoggingConfig.Snapshot(
                detail ? LogLevel.Trace : LogLevel.Off, null, false, LogStackTraceLevels.None));
            _context = RTVIHandlerTests.CreateContext();
            if (roomFirst) SubscribeRoom();
            _host = new GameObject("action-packet-character");
            _character = _host.AddComponent<ConvaiCharacter>();
            _character.Configure("packet-character", "Packet Character");
            _character.InjectDependencies(new ConvaiCharacterDependencies(
                _context.EventHub, null, null, _context.Registry, _context.Logger));
            _context.Registry.RegisterCharacter(_character);
            _context.Registry.SetParticipantId(_character.CharacterId, "packet-participant");
            RecordingExecutor executor = _executor = _host.AddComponent<RecordingExecutor>();
            executor.Execute = invocation =>
            {
                _executed.Add(invocation);
                Record("execute", Invocation(invocation));
            };
            ConvaiActionDefinition Definition(string name, ConvaiActionTargetRequirement target =
                ConvaiActionTargetRequirement.None, params ConvaiActionParameterDefinition[] parameters) => new()
            {
                ActionName = name, Description = "Packet test action.", Executor = executor,
                TargetRequirement = target, Parameters = parameters.ToList()
            };
            _character.BeginActionSession(new ConvaiActionSession(new ConvaiActionConfig
            {
                Objects = new List<ConvaiActionObjectDefinition>
                {
                    new() { Name = "Cube", GameObjectReference = _host }
                }
            }, null, new[]
            {
                Definition("Wave"),
                Definition("Move To", ConvaiActionTargetRequirement.Object),
                Definition("Count", ConvaiActionTargetRequirement.None,
                    new ConvaiActionParameterDefinition { Name = "amount", Type = ConvaiActionParameterType.Number }),
                Definition("Inspect", ConvaiActionTargetRequirement.None,
                    new ConvaiActionParameterDefinition { Name = "item", Type = ConvaiActionParameterType.Reference }),
                new ConvaiActionDefinition { ActionName = "Unbound" }
            }));
            _character.OnActionsReceived += actions =>
            {
                _characterBatches.Add(actions);
                Record("character-before", Commands(actions));
                _beforeDispatch?.Invoke(actions);
            };
            _dispatcher = _host.AddComponent<ConvaiActionDispatcher>();
            _dispatcher.OnBatchStarted.AddListener(() => Record("batch-start"));
            _dispatcher.OnStepStarted.AddListener(i => Record("step-start", Invocation(i)));
            _dispatcher.OnStepSucceeded.AddListener(i => Record("step-success", Invocation(i)));
            _dispatcher.OnStepCompleted.AddListener(r => Record("step-complete", new JObject
            {
                ["invocation"] = Invocation(r.Invocation), ["status"] = r.Result.Status.ToString(),
                ["message"] = r.Result.Message, ["aborts"] = r.BatchAborted
            }));
            _dispatcher.OnBatchCompleted.AddListener(() => Record("batch-complete"));
            _dispatcher.BatchEnded += reason => Record("batch-end", new JValue(reason.ToString()));
            _character.OnActionsReceived += actions => Record("character-after", Commands(actions));
            if (!roomFirst) SubscribeRoom();
            _context.EventHub.Subscribe<CharacterActionReceived>(e => Record("domain", new JObject
            {
                ["character"] = e.CharacterId, ["turn"] = e.TurnId, ["actions"] = Commands(e.Actions)
            }));
            _context.EventHub.Subscribe<ConvaiActionResponseFilterDiagnostic>(d =>
            {
                _diagnostics.Add(d);
                Record("diagnostic", new JObject
                {
                    ["character"] = d.CharacterId, ["participant"] = d.ParticipantId,
                    ["received"] = d.ReceivedCount, ["accepted"] = d.AcceptedCount,
                    ["rejected"] = d.RejectedCount, ["reasons"] = JObject.FromObject(d.RejectedByReason),
                    ["drops"] = JArray.FromObject(d.Drops)
                });
            });
            _sink.Clear();
            _context.Logger.Entries.Clear();
            _thread = Thread.CurrentThread.ManagedThreadId;
            _frame = Time.frameCount;
        }

        private void SubscribeRoom()
        {
            _events = new ConvaiEvents(_context.EventHub);
            _events.OnCharacterActionReceived += e =>
            {
                _roomBatches.Add(e);
                Record("room", new JObject
                {
                    ["character"] = e.CharacterId, ["turn"] = e.TurnId, ["actions"] = Commands(e.Actions)
                });
            };
        }

        private void Record(string name, JToken data = null)
        {
            _order.Add(name);
            _trace.Add(new JObject
            {
                ["event"] = name, ["data"] = data,
                ["sameThread"] = Thread.CurrentThread.ManagedThreadId == _thread,
                ["frameDelta"] = Time.frameCount - _frame
            });
        }

        private static JArray Commands(IReadOnlyList<ConvaiActionCommand> commands) => JArray.FromObject(commands);

        private static JObject Invocation(ConvaiActionInvocation i) => new()
        {
            ["command"] = JObject.FromObject(i.Command), ["definition"] = i.Definition.ActionName,
            ["target"] = i.ResolvedTarget?.Name, ["targetKind"] = i.ResolvedTarget?.Kind.ToString(),
            ["batch"] = i.BatchIndex, ["step"] = i.StepIndex
        };

        private void Send(JObject payload, bool nested)
        {
            JObject body = (JObject)payload.DeepClone();
            body["type"] = "action-response";
            JObject packet = nested ? new JObject { ["type"] = "server-message", ["data"] = body } : body;
            _context.Gateway.ProcessIncoming(new ProtocolPacket(
                Encoding.UTF8.GetBytes(packet.ToString(Formatting.None)), "packet-participant", true));
        }

        private static JObject Command(string name, string target = "") => new() { ["name"] = name, ["target"] = target };

        private static JObject Payload(string outcome) => new()
        {
            ["actions"] = outcome switch
            {
                "accepted" => new JArray(Command("Move To", "Cube")),
                "repaired" => new JArray(Command("Move To - 'Cube'")),
                "coerced" => new JArray(Command("Count", "12.5")),
                "unknown" => new JArray(Command("Vanish")),
                "unexecutable" => new JArray(Command("Unbound")),
                "target" => new JArray(Command("Move To", "Missing")),
                "reference" => new JArray(Command("Inspect", "Missing")),
                "malformed" => new JArray(7, null, new JObject(), Command(""),
                    new JObject { ["name"] = new JArray("bad") }, Command("Wave")),
                "invalid-batch" => new JValue("not an array"),
                "empty" => new JArray(),
                "mixed" => new JArray(Command("Wave"), Command("Vanish"), Command("Move To", "Missing"),
                    Command("Inspect", "Missing"), 7, Command("Count", "12.5")),
                _ => throw new ArgumentOutOfRangeException(nameof(outcome))
            }
        };

        [Test]
        public void Packets_PreserveAdmissionAndPublicDelivery(
            [Values("accepted", "repaired", "coerced", "unknown", "unexecutable", "target", "reference",
                "malformed", "invalid-batch", "empty", "mixed")] string outcome,
            [Values(false, true)] bool nested,
            [Values(false, true)] bool roomFirst,
            [Values(false, true)] bool detail)
        {
            CreateCharacter(roomFirst, detail);
            Send(Payload(outcome), nested);

            int accepted = outcome is "accepted" or "repaired" or "coerced" or "malformed" ? 1 :
                outcome == "mixed" ? 2 : 0;
            int rejected = outcome == "malformed" ? 5 : outcome == "mixed" ? 4 :
                outcome is "accepted" or "repaired" or "coerced" or "empty" ? 0 : 1;
            Assert.That(_executed, Has.Count.EqualTo(accepted));
            Assert.That(_characterBatches, Has.Count.EqualTo(1));
            Assert.That(_roomBatches, Has.Count.EqualTo(1));
            Assert.That(_characterBatches[0].Count, Is.EqualTo(accepted));
            Assert.That(JToken.DeepEquals(Commands(_characterBatches[0]), Commands(_roomBatches[0].Actions)), Is.True);
            Assert.That(_roomBatches[0].CharacterId, Is.EqualTo("packet-character"));
            Assert.That(_diagnostics, Has.Count.EqualTo(1));
            ConvaiActionResponseFilterDiagnostic diagnostic = _diagnostics[0];
            Assert.That(diagnostic.AcceptedCount, Is.EqualTo(accepted));
            Assert.That(diagnostic.RejectedCount, Is.EqualTo(rejected));
            Assert.That(diagnostic.ReceivedCount, Is.EqualTo(accepted + rejected));
            var reasons = new Dictionary<string, int>();
            if (outcome is "unknown" or "unexecutable" or "mixed") reasons["unknown_or_unexecutable_action"] = 1;
            if (outcome is "target" or "mixed") reasons["required_target_unresolved"] = 1;
            if (outcome is "reference" or "mixed") reasons["reference_parameter_unresolved"] = 1;
            if (outcome is "malformed" or "invalid-batch" or "mixed") reasons["malformed_entry"] = outcome == "malformed" ? 5 : 1;
            Assert.That(diagnostic.RejectedByReason, Is.EquivalentTo(reasons));
            Assert.That(diagnostic.Drops.Count, Is.EqualTo(detail ? reasons.Values.Count() : 0));
            if (outcome is "accepted" or "repaired")
            {
                Assert.That(_executed[0].Command.Name, Is.EqualTo("Move To"));
                Assert.That(_executed[0].ResolvedTarget.GameObjectReference, Is.SameAs(_host));
            }
            if (outcome == "coerced")
                Assert.That(_executed[0].GetNumber("amount"), Is.EqualTo(12.5f));

            var expected = new List<string> { "diagnostic" };
            if (roomFirst) expected.Add("room");
            expected.Add("character-before");
            if (accepted > 0)
            {
                expected.Add("batch-start");
                for (int i = 0; i < accepted; i++)
                    expected.AddRange(new[] { "step-start", "execute", "step-success", "step-complete" });
                expected.AddRange(new[] { "batch-complete", "batch-end" });
            }
            expected.Add("character-after");
            if (!roomFirst) expected.Add("room");
            expected.Add("domain");
            Assert.That(_order, Is.EqualTo(expected));
            Assert.That(_trace.All(e => e.Value<bool>("sameThread") && e.Value<int>("frameDelta") == 0), Is.True);
            Assert.That(_dispatcher.IsBusy, Is.False);
            Assert.That(_context.Logger.InfoMessages.Single(m => m.StartsWith("Action response filtered.")),
                Does.Contain($"accepted={accepted}, rejected={rejected}, reasons="));

            // Synthetic actions only. The XML output is also usable for before/after trace comparison.
            TestContext.Out.WriteLine("ACTION_TRACE " + new JObject
            {
                ["events"] = _trace,
                ["logs"] = new JArray(_sink.Entries.Select(Log)),
                ["injectedLogs"] = new JArray(_context.Logger.Entries.Select(Log))
            }.ToString(Formatting.None));
        }

        [Test]
        public void RepeatedPackets_KeepAllDropCountsWhileWarningsAndNoActionNotesAreThrottled()
        {
            CreateCharacter(roomFirst: false, detail: true);
            Send(Payload("unknown"), nested: false);
            Send(Payload("unknown"), nested: true);
            Send(Payload("empty"), nested: false);
            Send(Payload("empty"), nested: true);

            Assert.That(_diagnostics.Select(d => d.RejectedCount), Is.EqualTo(new[] { 1, 1, 0, 0 }));
            Assert.That(_diagnostics.Take(2).Select(d => d.Drops.Count), Is.EqualTo(new[] { 1, 1 }));
            Assert.That(_context.Logger.WarningMessages.Count(m => m.StartsWith("[Actions]")), Is.EqualTo(1));
            Assert.That(_context.Logger.InfoMessages.Count(m => m.Contains("without choosing an action")), Is.EqualTo(1));
            Assert.That(_context.Logger.InfoMessages.Count(m => m.StartsWith("Action response filtered.")), Is.EqualTo(4));
            Assert.That(_roomBatches, Has.Count.EqualTo(4));
            Assert.That(_executed, Is.Empty);
        }

        [Test]
        public void EarlierCharacterSubscriber_CanChangeTheCommandBeforeDispatch()
        {
            CreateCharacter(roomFirst: false, detail: true);
            _beforeDispatch = actions => actions[0].Parameters["amount"].NumberValue = 99f;
            Send(Payload("coerced"), nested: false);

            Assert.That(_executed, Has.Count.EqualTo(1));
            Assert.That(_executed[0].GetNumber("amount"), Is.EqualTo(99f));
            Assert.That(_roomBatches[0].Actions[0].Parameters["amount"].NumberValue, Is.EqualTo(99f));
        }

        [Test]
        public void DispatcherDisabledByEarlierSubscriber_ReportsTheAcceptedBatchAsUnavailable()
        {
            CreateCharacter(roomFirst: false, detail: true);
            _beforeDispatch = _ => _dispatcher.enabled = false;
            Send(Payload("accepted"), nested: false);

            Assert.That(_diagnostics.Single().AcceptedCount, Is.EqualTo(1));
            Assert.That(_roomBatches.Single().Actions.Count, Is.EqualTo(1));
            Assert.That(_executed, Is.Empty);
            Assert.That(_sink.Entries.Count(e => e.Message.Contains("this Convai Action Runner is disabled")), Is.EqualTo(1));
        }

        [Test]
        public async Task BusyDispatcher_DropsIncomingPacketsWithoutChangingAdmissionCounts()
        {
            CreateCharacter(roomFirst: false, detail: true);
            typeof(ConvaiActionDispatcher).GetField("_batchPolicy", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(_dispatcher, ConvaiActionBatchPolicy.DropIncoming);
            var completion = new TaskCompletionSource<ConvaiActionExecutionResult>();
            _executor.Completion = completion.Task;
            try
            {
                Send(Payload("accepted"), nested: false);
                Send(Payload("coerced"), nested: true);
                Send(Payload("coerced"), nested: false);

                Assert.That(_dispatcher.IsBusy, Is.True);
                Assert.That(_executed, Has.Count.EqualTo(1));
                Assert.That(_diagnostics.Select(d => d.AcceptedCount), Is.EqualTo(new[] { 1, 1, 1 }));
                Assert.That(_diagnostics.Select(d => d.RejectedCount), Is.EqualTo(new[] { 0, 0, 0 }));
                Assert.That(_roomBatches, Has.Count.EqualTo(3));
                string explanation = ConvaiActionDropReportFactory.QueueBusy("DropIncoming", "Move To").Explanation;
                Assert.That(_sink.Entries.Count(e => e.Message == "[ConvaiActionDispatcher] " + explanation), Is.EqualTo(1));
            }
            finally
            {
                completion.TrySetResult(ConvaiActionExecutionResult.Succeeded());
                await AsyncTestDeadline.WaitUntilAsync(() => !_dispatcher.IsBusy);
            }
        }

        [Test]
        public async Task LocalInjection_SnapshotsBeforePostingAndReadsTheCatalogAfterPosting()
        {
            CreateCharacter(roomFirst: false, detail: true);
            UnityScheduler scheduler = Scheduler();
            var command = new ConvaiActionCommand("Count", "12.5");
            await AsyncTestDeadline.WithinAsync(
                Task.Run(() => _dispatcher.EnqueueActions(new[] { command })), "local input posts without touching Unity");
            Assert.That(_executed, Is.Empty);
            command.Name = "Changed after posting";
            command.Target = "99";
            _character.BeginActionSession(new ConvaiActionSession(new ConvaiActionConfig(), null, new[]
            {
                new ConvaiActionDefinition
                {
                    ActionName = "Count", Executor = _executor,
                    Parameters = new List<ConvaiActionParameterDefinition>
                    {
                        new() { Name = "amount", Type = ConvaiActionParameterType.String }
                    }
                }
            }));
            Pump(scheduler);

            Assert.That(_executed, Has.Count.EqualTo(1));
            Assert.That(_executed[0].Command.Name, Is.EqualTo("Count"));
            Assert.That(_executed[0].Command.Parameters["amount"].Type, Is.EqualTo(ConvaiActionParameterType.String));
            Assert.That(_executed[0].GetString("amount"), Is.EqualTo("12.5"));
            Assert.That(_diagnostics, Is.Empty);
            Assert.That(_characterBatches, Is.Empty);
            Assert.That(_roomBatches, Is.Empty);
            Assert.That(_trace.All(e => e.Value<bool>("sameThread")), Is.True);
        }

        [Test]
        public async Task DeferredLocalBatch_RechecksDispatcherLifetimeAndKeepsLaterScheduledWork(
            [Values(false, true)] bool destroyed)
        {
            CreateCharacter(roomFirst: false, detail: true);
            UnityScheduler scheduler = Scheduler();
            await AsyncTestDeadline.WithinAsync(Task.Run(() => _dispatcher.EnqueueActions(
                new[] { new ConvaiActionCommand("Count", "12.5") })), "local input is queued");
            if (destroyed) Object.DestroyImmediate(_dispatcher);
            else _dispatcher.enabled = false;
            bool laterWork = false;
            await AsyncTestDeadline.WithinAsync(Task.Run(() => UnityScheduler.Post(() => laterWork = true)),
                "later work is queued behind the batch");
            Pump(scheduler);

            Assert.That(laterWork, Is.True);
            Assert.That(_executed, Is.Empty);
            Assert.That(_diagnostics, Is.Empty);
            Assert.That(_sink.Entries.Count(e => e.Message.Contains("this Convai Action Runner is disabled")),
                Is.EqualTo(destroyed ? 0 : 1));
        }

        [Test]
        public void LocalEmptyAndNullBatches_AreNoOpsEvenWhenDisabled()
        {
            CreateCharacter(roomFirst: false, detail: true);
            _dispatcher.enabled = false;
            _sink.Clear();
            _dispatcher.EnqueueActions(null);
            _dispatcher.EnqueueActions(Array.Empty<ConvaiActionCommand>());
            Assert.That(_executed, Is.Empty);
            Assert.That(_diagnostics, Is.Empty);
            Assert.That(_sink.Entries, Is.Empty);
        }

        private UnityScheduler Scheduler()
        {
            var existing = (UnityScheduler)typeof(UnityScheduler).GetField("_instance",
                BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            UnityScheduler scheduler = UnityScheduler.Instance;
            if (existing == null) _ownedScheduler = scheduler;
            return scheduler;
        }

        private static void Pump(UnityScheduler scheduler) => typeof(UnityScheduler)
            .GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(scheduler, null);

        private static JObject Log(LogEntry entry) => new()
        {
            ["level"] = entry.Level.ToString(), ["category"] = entry.Category.ToString(),
            ["source"] = entry.Source, ["message"] = entry.Message
        };
    }
}
