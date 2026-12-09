using System;
using System.Threading.Tasks;
using Convai.Editor.AI;
using Convai.Editor.AI.Pipeline;
using Convai.Modules.Narrative.Editor.AI;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

namespace Convai.Tests.EditMode.AI.Pipeline
{
    public sealed class ConvaiPipelineResultTests
    {
        private const long BeyondSafe = 9007199254740993L;

        private string _savedStamp;

        [SetUp]
        public void SaveHandlerResultStamp()
        {
            _savedStamp = SessionState.GetString(Convai.Editor.ConvaiUnityCliProbe.LastHandlerResultSessionKey, string.Empty);
            SessionState.EraseString(Convai.Editor.ConvaiUnityCliProbe.LastHandlerResultSessionKey);
        }

        private static string HandlerResultStamp =>
            SessionState.GetString(Convai.Editor.ConvaiUnityCliProbe.LastHandlerResultSessionKey, string.Empty);

        [TearDown]
        public void RestoreHandlerResultStamp()
        {
            if (string.IsNullOrEmpty(_savedStamp))
                SessionState.EraseString(Convai.Editor.ConvaiUnityCliProbe.LastHandlerResultSessionKey);
            else
                SessionState.SetString(Convai.Editor.ConvaiUnityCliProbe.LastHandlerResultSessionKey, _savedStamp);
        }

        [Test]
        public void SuccessfulEnvelopePassesThrough()
        {
            Task<object> task = ConvaiPipelineResult.Run(() => new { success = true, message = "ok", data = new { count = 3 } });

            Assert.That(task.Status, Is.EqualTo(TaskStatus.RanToCompletion));
            var result = (JObject)task.Result;
            Assert.That(result.Value<bool>("success"), Is.True);
            Assert.That(result["data"]?.Value<int>("count"), Is.EqualTo(3));
            Assert.That(HandlerResultStamp, Is.Not.Empty);
        }

        [Test]
        public void DomainFailureFaultsTheTaskWithTheWholeEnvelope()
        {
            Task<object> task = ConvaiPipelineResult.Run(
                () => new { success = false, message = "No such character.", data = new { code = "character_not_found", details = new { id = 42 } } });

            Assert.That(task.IsFaulted, Is.True);
            JObject failure = JObject.Parse(task.Exception!.InnerException!.Message);
            Assert.That(failure.Value<bool>("success"), Is.False);
            Assert.That(failure.Value<string>("message"), Is.EqualTo("No such character."));
            Assert.That(failure["data"]?.Value<string>("code"), Is.EqualTo("character_not_found"));
            Assert.That(failure["data"]?["details"]?.Value<int>("id"), Is.EqualTo(42));
            Assert.That(HandlerResultStamp, Is.Not.Empty);
        }

        [Test]
        public void ToolThatThrowsFaultsTheTaskInsteadOfThrowing()
        {
            Task<object> task = null;

            Assert.DoesNotThrow(() => task = ConvaiPipelineResult.Run(() => throw new FormatException("bad")));
            Assert.That(task.IsFaulted, Is.True);
            Assert.That(task.Exception!.InnerException, Is.TypeOf<FormatException>());
            Assert.That(HandlerResultStamp, Is.Empty);
        }

        [Test]
        public void AwaitedFailureFaultsTheTask()
        {
            Task<object> task = ConvaiPipelineResult.RunAsync(
                () => Task.FromResult<object>(new { success = false, message = "Timed out.", data = new { code = "timeout" } }));

            Assert.That(task.IsFaulted, Is.True);
            Assert.That(JObject.Parse(task.Exception!.InnerException!.Message)["data"]?.Value<string>("code"), Is.EqualTo("timeout"));
            Assert.That(HandlerResultStamp, Is.Not.Empty);
        }

        [Test]
        public void IntegersAMcpClientWouldCorruptBecomeStrings()
        {
            Task<object> task = ConvaiPipelineResult.Run(
                () => new { success = true, data = new { big = BeyondSafe, negative = -BeyondSafe, small = 12345L, nested = new[] { new { instanceId = BeyondSafe } } } });

            JToken data = ((JObject)task.Result)["data"];
            Assert.That(data?["big"]?.Type, Is.EqualTo(JTokenType.String));
            Assert.That(data?.Value<string>("big"), Is.EqualTo("9007199254740993"));
            Assert.That(data?.Value<string>("negative"), Is.EqualTo("-9007199254740993"));
            Assert.That(data?["small"]?.Type, Is.EqualTo(JTokenType.Integer));
            Assert.That(data?["nested"]?[0]?.Value<string>("instanceId"), Is.EqualTo("9007199254740993"));
        }

        [Test]
        public void AReturnedResultIsRecordedEvenIfSerializationFails()
        {
            var cycle = new object[1];
            cycle[0] = cycle;
            Task<object> task = ConvaiPipelineResult.Run(() => cycle);

            Assert.That(task.Exception?.InnerException, Is.TypeOf<Newtonsoft.Json.JsonSerializationException>());
            Assert.That(HandlerResultStamp, Is.Not.Empty);
        }

        [Test]
        public void FindingsAreAFailedResultRatherThanAnError()
        {
            Task<object> task = ConvaiPipelineResult.RunReport(
                () => new { success = false, message = "Blocking issues.", data = new { errors = new[] { "No Convai Manager in the scene" } } });

            Assert.That(task.Status, Is.EqualTo(TaskStatus.RanToCompletion));
            var findings = (ConvaiPipelineFindings)task.Result;
            Assert.That(findings.Success, Is.False);
            Assert.That(findings.Message, Is.EqualTo("Blocking issues."));
            Assert.That(findings.Data?["errors"]?[0]?.Value<string>(), Is.EqualTo("No Convai Manager in the scene"));
        }

        [Test]
        public void AReportWithNoFindingsPassesThrough()
        {
            Task<object> task = ConvaiPipelineResult.RunReport(() => new { success = true, message = "ok", data = new { errors = new string[0] } });

            Assert.That(task.Result, Is.TypeOf<JObject>());
            Assert.That(((JObject)task.Result).Value<bool>("success"), Is.True);
        }

        [Test]
        public void AReportThatThrowsFaultsTheTask()
        {
            Task<object> task = null;

            Assert.DoesNotThrow(() => task = ConvaiPipelineResult.RunReport(() => throw new FormatException("bad")));
            Assert.That(task.IsFaulted, Is.True);
        }

        [Test]
        public void EveryCallStartsANewUndoGroup()
        {
            int before = Undo.GetCurrentGroup();

            ConvaiPipelineResult.Run(() => new { success = true });
            int afterSync = Undo.GetCurrentGroup();
            ConvaiPipelineResult.RunAsync(() => Task.FromResult<object>(new { success = true }));

            Assert.That(afterSync, Is.GreaterThan(before));
            Assert.That(Undo.GetCurrentGroup(), Is.GreaterThan(afterSync));
        }

        [Test]
        public void StringObjectIdsReachRequestsAsNumbers()
        {
            Assert.That(ConvaiMcpEntityRef.ParseId("9007199254740993", "id"), Is.EqualTo(BeyondSafe));
            Assert.That(ConvaiMcpEntityRef.ParseIds(new[] { "1", "9007199254740993" }, "ids"), Is.EqualTo(new[] { 1L, BeyondSafe }));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("  ")]
        [TestCase("abc")]
        [TestCase("1.5")]
        public void UnreadableObjectIdsNameTheArgument(string value)
        {
            var exception = Assert.Throws<ArgumentException>(() => ConvaiMcpEntityRef.ParseId(value, "characterInstanceId"));
            Assert.That(exception.ParamName, Is.EqualTo("characterInstanceId"));

            Assert.Throws<ArgumentException>(() => ConvaiMcpEntityRef.ParseIds(new[] { "1", value }, "gameObjectInstanceIds"));
        }

        [Test]
        public void NestedInputsParseIdsAndKeepUnsetFieldsAtTheirDefaults()
        {
            var target = ConvaiPipelineRequest.Create<ConvaiSceneTagTargetInput>(
                new TagSceneObjectsTargetInput { InstanceId = "9007199254740993" });
            Assert.That(target.InstanceId, Is.EqualTo(BeyondSafe));
            Assert.That(target.Note, Is.Null);

            var trigger = ConvaiPipelineRequest.Create<NarrativeTriggerInput>(
                new ConfigureNarrativeTriggerInput { TriggerName = "Door" });
            var defaults = new NarrativeTriggerInput();
            Assert.That(trigger.TriggerName, Is.EqualTo("Door"));
            Assert.That(trigger.ProximityRadius, Is.EqualTo(defaults.ProximityRadius));
            Assert.That(trigger.TriggerOnce, Is.EqualTo(defaults.TriggerOnce));
            Assert.That(trigger.PlayerLayerMask, Is.EqualTo(defaults.PlayerLayerMask));
            Assert.That(trigger.PlayerTag, Is.EqualTo(defaults.PlayerTag));
        }

    }
}
