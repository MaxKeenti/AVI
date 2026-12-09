using System.Collections.Generic;
using Convai.Runtime.Actions;
using Convai.Shared.Actions;
using Convai.Domain.Types;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Actions
{
    /// <summary>
    ///     A String parameter whose value is JSON arrives with that JSON, whole.
    /// </summary>
    /// <remarks>
    ///     Every wire shape here was measured on 24 October 2026 against the live service, where a
    ///     drafting action with one String parameter <c>steps</c> was always sent a JSON plan and
    ///     always delivered an empty <c>steps</c>: the plan was left in the command's action text, or
    ///     arrived as an entry of its own that was dropped for naming no action.
    /// </remarks>
    [TestFixture]
    public sealed class ConvaiActionJsonParameterTests
    {
        // As the Convai Character wrote it when the backend split the name off (spaced).
        private const string SpacedPlan =
            @"{ ""steps"": [ { ""target"": ""Terminal Box Lid"", ""action"": ""remove"", ""explanation"": ""Unscrew the bolts and remove the lid to access the terminal block."" }, { ""target"": ""Copper Busbar"", ""action"": ""remove"", ""explanation"": ""Lift the star link busbar away from the terminals."" } ] }";

        // As it arrived when the plan was an entry of its own (compact).
        private const string CompactPlan =
            @"{""steps"":[{""target"":""Terminal Box Lid"",""action"":""remove"",""explanation"":""Unscrew and remove the lid to access the terminal block.""},{""target"":""Copper Busbar"",""action"":""remove"",""explanation"":""Remove the busbar links used to configure the star connection.""}]}";

        private readonly List<GameObject> _spawned = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < _spawned.Count; i++)
            {
                if (_spawned[i] != null)
                    Object.DestroyImmediate(_spawned[i]);
            }

            _spawned.Clear();
        }

        private sealed class AcceptingExecutor : MonoBehaviour, IConvaiActionExecutor
        {
            public System.Threading.Tasks.Task<ConvaiActionExecutionResult> ExecuteAsync(
                ConvaiActionInvocation invocation, System.Threading.CancellationToken cancellationToken) =>
                System.Threading.Tasks.Task.FromResult(ConvaiActionExecutionResult.Succeeded("ok"));
        }

        private ConvaiActionDefinition Action(string name, params string[] stringParameters) =>
            Action(name, ConvaiActionParameterType.String, stringParameters);

        private ConvaiActionDefinition Action(
            string name, ConvaiActionParameterType type, params string[] parameterNames)
        {
            var host = new GameObject(name);
            _spawned.Add(host);
            var parameters = new List<ConvaiActionParameterDefinition>();
            foreach (string parameter in parameterNames)
                parameters.Add(new ConvaiActionParameterDefinition
                {
                    Name = parameter,
                    Type = type
                });

            return new ConvaiActionDefinition
            {
                ActionName = name,
                Executor = host.AddComponent<AcceptingExecutor>(),
                Parameters = parameters
            };
        }

        // A drafting action with one String slot and a guided tour with two, as Assembly Studio declares them.
        private ConvaiActionDefinition DraftProcedure() => Action("draft_procedure", "steps");
        private ConvaiActionDefinition GuidedTour() => Action("guided_tour", "model", "steps");

        private static IReadOnlyList<ConvaiActionCommand> FromWire(params JObject[] entries)
        {
            var payload = new JObject { ["actions"] = new JArray(entries) };
            Assert.That(ConvaiActionResponseParser.TryParseBatch(payload, out IReadOnlyList<ConvaiActionCommand> commands, out int skipped),
                Is.True);
            Assert.That(skipped, Is.Zero);
            return commands;
        }

        private static JObject Entry(string name, string target = null)
        {
            var entry = new JObject { ["name"] = name };
            if (target != null)
                entry["target"] = target;
            return entry;
        }

        private static IReadOnlyList<ConvaiActionCommand> Admit(
            IReadOnlyList<ConvaiActionCommand> commands,
            ConvaiActionDropCollector drops,
            params ConvaiActionDefinition[] definitions) =>
            ConvaiActionResponseParser.FilterExecutableBatch(
                commands, new ConvaiActionConfig(), new List<ConvaiActionDefinition>(definitions), drops);

        private static void AssertDelivered(ConvaiActionCommand command, string parameter, string expected)
        {
            Assert.That(command.Parameters.TryGetValue(parameter, out ConvaiActionParameterValue value), Is.True,
                $"'{parameter}' was not delivered at all.");
            Assert.That(value.Presence, Is.EqualTo(ConvaiActionParameterPresence.Provided));
            Assert.That(value.Type, Is.EqualTo(ConvaiActionParameterType.String));
            Assert.That(value.RawValue, Is.EqualTo(expected),
                "The Convai Character's JSON must reach the Action Behavior exactly as it was sent.");
            Assert.That(value.StringValue, Is.EqualTo(expected));
        }

        // ── The three measured shapes ────────────────────────────────────────────────────

        /// <summary>
        ///     The backend split the action's name off and sent the plan as its target.
        /// </summary>
        [Test]
        public void APlanSentAsTheTargetReachesTheStringSlotWhole()
        {
            var drops = new ConvaiActionDropCollector();
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("draft_procedure", SpacedPlan)), drops, DraftProcedure());

            Assert.That(accepted, Has.Count.EqualTo(1));
            AssertDelivered(accepted[0], "steps", SpacedPlan);
            Assert.That(drops.DroppedCount, Is.Zero);
        }

        /// <summary>
        ///     The plan arrived inside the name, with no target: <c>Name</c> held all of it and
        ///     <c>steps</c> held nothing (measured: <c>Provided String raw=0</c>).
        /// </summary>
        [Test]
        public void APlanLeftInTheNameReachesTheStringSlotWhole()
        {
            var drops = new ConvaiActionDropCollector();
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("draft_procedure " + SpacedPlan)), drops, DraftProcedure());

            Assert.That(accepted, Has.Count.EqualTo(1));
            AssertDelivered(accepted[0], "steps", SpacedPlan);
        }

        /// <summary>
        ///     The plan arrived as an entry of its own and was dropped with "this character has no
        ///     action by that name", while the action ran with nothing in it.
        /// </summary>
        [Test]
        public void APlanSentAsItsOwnEntryIsPutBackOnTheAction()
        {
            var drops = new ConvaiActionDropCollector();
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("draft_procedure"), Entry(CompactPlan)), drops, DraftProcedure());

            Assert.That(accepted, Has.Count.EqualTo(1));
            AssertDelivered(accepted[0], "steps", CompactPlan);
            Assert.That(drops.DroppedCount, Is.Zero, "The plan is the action's value, not an unknown action.");
        }

        /// <summary>
        ///     A flat object sent as its own entry is put back as sent: the cleaner would unwrap its
        ///     braces and take its first key for a slot label.
        /// </summary>
        [Test]
        public void AFlatJsonObjectSentAsItsOwnEntryKeepsItsBraces()
        {
            const string flat = @"{""target"":""Terminal Box Lid"",""action"":""remove""}";
            var drops = new ConvaiActionDropCollector();
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("draft_procedure"), Entry(flat)), drops, DraftProcedure());

            Assert.That(accepted, Has.Count.EqualTo(1));
            AssertDelivered(accepted[0], "steps", flat);
            Assert.That(drops.DroppedCount, Is.Zero);
        }

        // ── Auto, the type a parameter has unless its author chose another ───────────────

        /// <summary>
        ///     JSON in an Auto slot can only be text — it is no reference, number or bool — so it
        ///     arrives whole and typed String, in every shape a String slot takes it in.
        /// </summary>
        [Test]
        public void AnAutoSlotTakesJsonWholeAsText()
        {
            IReadOnlyList<ConvaiActionCommand> asTarget = Admit(
                FromWire(Entry("draft_procedure", SpacedPlan)),
                new ConvaiActionDropCollector(), Action("draft_procedure", ConvaiActionParameterType.Auto, "steps"));
            IReadOnlyList<ConvaiActionCommand> asEntry = Admit(
                FromWire(Entry("draft_procedure"), Entry(CompactPlan)),
                new ConvaiActionDropCollector(), Action("draft_procedure", ConvaiActionParameterType.Auto, "steps"));
            IReadOnlyList<ConvaiActionCommand> last = Admit(
                FromWire(Entry("guided_tour", "m-7 " + CompactPlan)),
                new ConvaiActionDropCollector(), Action("guided_tour", ConvaiActionParameterType.Auto, "model", "steps"));

            AssertDelivered(asTarget[0], "steps", SpacedPlan);
            AssertDelivered(asEntry[0], "steps", CompactPlan);
            AssertDelivered(last[0], "model", "m-7");
            AssertDelivered(last[0], "steps", CompactPlan);
        }

        /// <summary>
        ///     An Auto slot sent a plain word still reads it as before.
        /// </summary>
        [Test]
        public void AnAutoSlotSentPlainTextIsUnchanged()
        {
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("draft_procedure", "{steps: \"check the lid\"}")),
                new ConvaiActionDropCollector(), Action("draft_procedure", ConvaiActionParameterType.Auto, "steps"));

            AssertDelivered(accepted[0], "steps", "check the lid");
        }

        // ── Neighbouring shapes the same template invites ────────────────────────────────

        /// <summary>
        ///     A flat object has no nested braces to protect it from the brace unwrap in the target's
        ///     clean, which used to leave <c>"Lid","action":"remove"</c>.
        /// </summary>
        [Test]
        public void AFlatJsonObjectInTheTargetIsNotCleanedIntoFragments()
        {
            const string flat = @"{""target"":""Terminal Box Lid"",""action"":""remove""}";
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("draft_procedure", flat)), new ConvaiActionDropCollector(), DraftProcedure());

            AssertDelivered(accepted[0], "steps", flat);
        }

        /// <summary>
        ///     The slot filled in place: the label and braces are the template's, the JSON inside is
        ///     the value.
        /// </summary>
        [Test]
        public void ASlotFilledInPlaceGivesBackTheJsonInsideIt()
        {
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("draft_procedure {steps: " + CompactPlan + "}")),
                new ConvaiActionDropCollector(), DraftProcedure());

            AssertDelivered(accepted[0], "steps", CompactPlan);
        }

        /// <summary>
        ///     A JSON array is a value too, and its brackets are not <c>[reference]</c> noise.
        /// </summary>
        [Test]
        public void AJsonArrayIsNotTakenForBracketNoise()
        {
            const string array = @"[{""target"":""Terminal Box Lid""},{""target"":""Copper Busbar""}]";
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("draft_procedure", array)), new ConvaiActionDropCollector(), DraftProcedure());

            AssertDelivered(accepted[0], "steps", array);
        }

        // ── Two String slots: v1's guided tour ───────────────────────────────────────────

        /// <summary>
        ///     Each slot filled in place. The brace splitter used to end the plan at its first inner
        ///     <c>}</c>.
        /// </summary>
        [Test]
        public void AGuidedTourWithBothSlotsFilledInPlaceReadsEachSlot()
        {
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("guided_tour {model: m-7} {steps: " + CompactPlan + "}")),
                new ConvaiActionDropCollector(), GuidedTour());

            AssertDelivered(accepted[0], "model", "m-7");
            AssertDelivered(accepted[0], "steps", CompactPlan);
        }

        /// <summary>
        ///     Each slot replaced by its value — the shape the drafting action was answered in.
        /// </summary>
        [Test]
        public void AGuidedTourWithBothSlotsReplacedByValuesReadsEachSlot()
        {
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("guided_tour", "{m-7} " + SpacedPlan)),
                new ConvaiActionDropCollector(), GuidedTour());

            AssertDelivered(accepted[0], "model", "m-7");
            AssertDelivered(accepted[0], "steps", SpacedPlan);
        }

        /// <summary>
        ///     The plan last and unbraced values before it: the quoted-string splitter used to carve
        ///     the plan's own keys into the slots.
        /// </summary>
        [Test]
        public void AGuidedTourWithThePlanLastReadsEachSlot()
        {
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("guided_tour", "m-7 " + CompactPlan)),
                new ConvaiActionDropCollector(), GuidedTour());

            AssertDelivered(accepted[0], "model", "m-7");
            AssertDelivered(accepted[0], "steps", CompactPlan);
        }

        /// <summary>
        ///     A plan array of objects last: its element objects are not a run of slot groups.
        /// </summary>
        [Test]
        public void AGuidedTourWithAnArrayLastIsNotSplitIntoItsElements()
        {
            const string array = @"[{""target"":""Terminal Box Lid""},{""target"":""Copper Busbar""}]";
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("guided_tour", "m-7 " + array)), new ConvaiActionDropCollector(), GuidedTour());

            AssertDelivered(accepted[0], "model", "m-7");
            AssertDelivered(accepted[0], "steps", array);
        }

        /// <summary>
        ///     With nothing before it, the array is the last slot's and the others are Missing.
        /// </summary>
        [Test]
        public void AGuidedTourWithOnlyAnArrayLeavesTheOtherSlotMissing()
        {
            const string array = @"[{""target"":""Terminal Box Lid""},{""target"":""Copper Busbar""}]";
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("guided_tour", array)), new ConvaiActionDropCollector(), GuidedTour());

            Assert.That(accepted[0].Parameters["model"].Presence, Is.EqualTo(ConvaiActionParameterPresence.Missing));
            AssertDelivered(accepted[0], "steps", array);
        }

        /// <summary>
        ///     Labelled values with the plan last: the last slot's own label comes off the text before
        ///     the plan rather than ending up in the slot before it.
        /// </summary>
        [Test]
        public void AGuidedTourWithLabelledValuesAndThePlanLastReadsEachSlot()
        {
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("guided_tour", "model: m-7 steps: " + CompactPlan)),
                new ConvaiActionDropCollector(), GuidedTour());

            AssertDelivered(accepted[0], "model", "m-7");
            AssertDelivered(accepted[0], "steps", CompactPlan);
        }

        /// <summary>
        ///     A JSON null under a slot's key was written by the Convai Character: the slot is Provided
        ///     with the text <c>null</c>, as <c>model: null</c> would be, not Missing.
        /// </summary>
        [Test]
        public void AJsonNullInAKeyedObjectIsProvided()
        {
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("guided_tour", @"{""model"": ""m-7"", ""steps"": null}")),
                new ConvaiActionDropCollector(), GuidedTour());

            AssertDelivered(accepted[0], "model", "m-7");
            AssertDelivered(accepted[0], "steps", "null");
        }

        /// <summary>
        ///     A value that is already the name of something this character has keeps its label: the
        ///     label repair is bounded by the vocabulary like every other (R-3).
        /// </summary>
        [Test]
        public void AJsonSlotLabelIsKeptWhenTheWholeTextNamesSomethingKnown()
        {
            const string named = @"steps: {""bay"":2}";
            var vocabulary = new ConvaiActionConfig
            {
                Objects = new List<ConvaiActionObjectDefinition>
                {
                    new() { Name = named, Available = true }
                }
            };

            IReadOnlyList<ConvaiActionCommand> accepted = ConvaiActionResponseParser.FilterExecutableBatch(
                FromWire(Entry("draft_procedure", named)), vocabulary,
                new List<ConvaiActionDefinition> { DraftProcedure() }, new ConvaiActionDropCollector());

            AssertDelivered(accepted[0], "steps", named);
        }

        /// <summary>
        ///     One JSON object keyed by every slot fills them by key.
        /// </summary>
        [Test]
        public void AJsonObjectKeyedByEverySlotFillsThem()
        {
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("guided_tour", @"{""model"": ""m-7"", ""steps"": " + CompactPlan + "}")),
                new ConvaiActionDropCollector(), GuidedTour());

            AssertDelivered(accepted[0], "model", "m-7");
            AssertDelivered(accepted[0], "steps", CompactPlan);
        }

        /// <summary>
        ///     A flat keyed object for slots that are not text is read by key too; the cleaner used to
        ///     unwrap it and leave the slots holding fragments of each other.
        /// </summary>
        [Test]
        public void AFlatKeyedObjectFillsNumberSlotsByKey()
        {
            var host = new GameObject("Compare Reading");
            _spawned.Add(host);
            var compare = new ConvaiActionDefinition
            {
                ActionName = "Compare Reading",
                Executor = host.AddComponent<AcceptingExecutor>(),
                Parameters = new List<ConvaiActionParameterDefinition>
                {
                    new() { Name = "low", Type = ConvaiActionParameterType.Number },
                    new() { Name = "high", Type = ConvaiActionParameterType.Number }
                }
            };

            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("Compare Reading", @"{""low"": 20, ""high"": 80.5}")),
                new ConvaiActionDropCollector(), compare);

            Assert.That(accepted[0].Parameters["low"].NumberValue, Is.EqualTo(20f));
            Assert.That(accepted[0].Parameters["high"].NumberValue, Is.EqualTo(80.5f));
        }

        // ── What must not change ─────────────────────────────────────────────────────────

        /// <summary>
        ///     The slot echoed back as an object with a plain value still reads as the value, as
        ///     measured for <c>{"gesture": "wave"}</c>.
        /// </summary>
        [Test]
        public void ASlotEchoWithAPlainValueIsStillReducedToTheValue()
        {
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("draft_procedure", @"{""steps"": ""check the lid""}")),
                new ConvaiActionDropCollector(), DraftProcedure());

            AssertDelivered(accepted[0], "steps", "check the lid");
        }

        /// <summary>
        ///     <c>{}</c> is the template's empty slot, which the Action Test Run window writes for a
        ///     blank parameter: it stays empty rather than becoming the text <c>{}</c>.
        /// </summary>
        [Test]
        public void AnEmptySlotIsStillEmpty()
        {
            IReadOnlyList<ConvaiActionCommand> single = Admit(
                FromWire(Entry("draft_procedure", "{}")), new ConvaiActionDropCollector(), DraftProcedure());
            IReadOnlyList<ConvaiActionCommand> several = Admit(
                FromWire(Entry("guided_tour", "{m-7} {}")), new ConvaiActionDropCollector(), GuidedTour());

            AssertDelivered(single[0], "steps", string.Empty);
            AssertDelivered(several[0], "model", "m-7");
            AssertDelivered(several[0], "steps", string.Empty);
        }

        /// <summary>
        ///     An empty array is a value — a list with nothing in it — and is not bracket noise.
        /// </summary>
        [Test]
        public void AnEmptyArrayIsAValue()
        {
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("draft_procedure", "[]")), new ConvaiActionDropCollector(), DraftProcedure());

            AssertDelivered(accepted[0], "steps", "[]");
        }

        /// <summary>
        ///     Loose object notation is the template's own slot syntax, not JSON, and keeps its repair.
        /// </summary>
        [TestCase("{target: \"The Rooms\"}")]
        [TestCase("{step: 4, target: \"Bench\"}")]
        [TestCase("{'steps': [1]}")]
        [TestCase("{\"steps\": [1]} and then")]
        [TestCase("\"wave\"")]
        [TestCase("20")]
        [TestCase("{\"a\": 1 /* note */}")]
        public void LooseObjectNotationIsNotTakenForJson(string text)
        {
            Assert.That(ConvaiActionJsonValue.IsContainer(text), Is.False);
        }

        /// <summary>
        ///     A number past a decimal's range is valid JSON, and reading it must not throw out of the
        ///     reading of a live command.
        /// </summary>
        [TestCase(@"{""torque"": 1e30, ""unit"": ""Nm""}")]
        [TestCase(@"{""torque"": 1e400, ""unit"": ""Nm""}")]
        [TestCase(@"{""torque"": -0.000000000000000000000000000001, ""unit"": ""Nm""}")]
        public void ANumberPastADecimalsRangeIsStillDeliveredWhole(string huge)
        {
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("draft_procedure", huge)), new ConvaiActionDropCollector(), DraftProcedure());

            AssertDelivered(accepted[0], "steps", huge);
        }

        /// <summary>
        ///     What JSON libraries accept beyond RFC 8259 is not JSON here, and a value holding it is
        ///     read the ordinary way, without an exception.
        /// </summary>
        [TestCase(@"{""torque"": NaN, ""unit"": ""Nm""}")]
        [TestCase(@"{""torque"": Infinity, ""unit"": ""Nm""}")]
        [TestCase(@"{""torque"": -Infinity, ""unit"": ""Nm""}")]
        [TestCase(@"{""torque"": 0x10, ""unit"": ""Nm""}")]
        [TestCase(@"{""torque"": 012, ""unit"": ""Nm""}")]
        [TestCase(@"{""torque"": 1., ""unit"": ""Nm""}")]
        [TestCase(@"{""torque"": 1, ""unit"": ""Nm"",}")]
        [TestCase(@"[1, 2,]")]
        [TestCase(@"{""unit"": ""N\m""}")]
        [TestCase(@"{""unit"": ""N\u00""}")]
        [TestCase(@"{""unit"" ""Nm""}")]
        [TestCase(@"{""unit"": ""Nm""")]
        public void NonStandardJsonIsNotJsonAndNeverThrows(string text)
        {
            Assert.That(ConvaiActionJsonValue.IsContainer(text), Is.False);
            Assert.DoesNotThrow(() => Admit(
                FromWire(Entry("draft_procedure", text)), new ConvaiActionDropCollector(), DraftProcedure()));
        }

        [TestCase("{}")]
        [TestCase("[]")]
        [TestCase(" [1, 2] ")]
        [TestCase("{\"a\": {\"b\": [true, null, 1.50, \"2026-10-24\"]}}")]
        public void StrictJsonContainersAreRecognized(string text)
        {
            Assert.That(ConvaiActionJsonValue.IsContainer(text), Is.True);
        }

        /// <summary>
        ///     A keyed object is read without turning dates into dates or decimals into doubles, so
        ///     each value is the text the Convai Character wrote.
        /// </summary>
        [Test]
        public void AKeyedObjectKeepsEveryValueAsSent()
        {
            const string nested = @"{""at"":""2026-10-24T13:49:22Z"",""torque"":1.50}";
            List<string> values = ConvaiActionJsonValue.TryReadKeyedObject(
                @"{""model"": ""m-7"", ""steps"": " + nested + "}",
                GuidedTour().Parameters);

            Assert.That(values, Is.EqualTo(new[] { "m-7", nested }));
        }

        /// <summary>
        ///     Nesting past the scanner's depth is not taken for JSON, and costs no exception or stack.
        /// </summary>
        [Test]
        public void NestingPastTheDepthLimitIsNotJsonAndNeverThrows()
        {
            string deep = new string('[', 65) + new string(']', 65);
            string allowed = new string('[', 64) + new string(']', 64);

            Assert.That(ConvaiActionJsonValue.IsContainer(deep), Is.False);
            Assert.That(ConvaiActionJsonValue.IsContainer(allowed), Is.True);
            Assert.DoesNotThrow(() => Admit(
                FromWire(Entry("draft_procedure", deep)), new ConvaiActionDropCollector(), DraftProcedure()));
        }

        /// <summary>
        ///     A keyed object's strings are unescaped, and everything else is the text as written.
        /// </summary>
        [Test]
        public void AKeyedObjectUnescapesItsStrings()
        {
            List<string> values = ConvaiActionJsonValue.TryReadKeyedObject(
                @"{""model"": ""m\""7\u00e9\n"", ""steps"": [ 1 ,2 ]}", GuidedTour().Parameters);

            Assert.That(values, Is.EqualTo(new[] { "m\"7\u00e9\n", "[ 1 ,2 ]" }));
        }

        // ── An object that only labels slots is not any slot's value ─────────────────────

        private ConvaiActionDefinition Give()
        {
            ConvaiActionDefinition give = Action("give", "note");
            give.Parameters.Insert(0, new ConvaiActionParameterDefinition
            {
                Name = "item",
                Type = ConvaiActionParameterType.Reference
            });
            return give;
        }

        private ConvaiActionConfig VocabularyWith(string objectName) =>
            new()
            {
                Objects = new List<ConvaiActionObjectDefinition>
                {
                    new()
                    {
                        Name = objectName,
                        Available = true,
                        GameObjectReference = Spawn(objectName)
                    }
                }
            };

        private GameObject Spawn(string name)
        {
            var go = new GameObject(name);
            _spawned.Add(go);
            return go;
        }

        /// <summary>
        ///     <c>{"item": "Lid"}</c> named the item. It used to be read so, and it must not become the
        ///     note's value just because the note is a String slot last in the template.
        /// </summary>
        [Test]
        public void AnObjectLabellingAnotherSlotIsReadAsThatSlot()
        {
            ConvaiActionConfig vocabulary = VocabularyWith("Lid");
            IReadOnlyList<ConvaiActionCommand> accepted = ConvaiActionResponseParser.FilterExecutableBatch(
                FromWire(Entry("give", @"{""item"": ""Lid""}")), vocabulary,
                new List<ConvaiActionDefinition> { Give() }, new ConvaiActionDropCollector());

            Assert.That(accepted, Has.Count.EqualTo(1));
            Assert.That(accepted[0].Parameters["item"].ResolvedReference?.Name, Is.EqualTo("Lid"));
            Assert.That(accepted[0].Parameters["note"].Presence, Is.EqualTo(ConvaiActionParameterPresence.Missing));
        }

        /// <summary>
        ///     A stray entry that echoes the implicit target slot goes to that slot, not into the
        ///     action's String slot.
        /// </summary>
        [Test]
        public void ARejoinedTargetEchoGoesToTheTargetSlot()
        {
            ConvaiActionDefinition writeNote = Action("write_note", "text");
            writeNote.TargetRequirement = ConvaiActionTargetRequirement.Object;
            var drops = new ConvaiActionDropCollector();

            IReadOnlyList<ConvaiActionCommand> accepted = ConvaiActionResponseParser.FilterExecutableBatch(
                FromWire(Entry("write_note"), Entry(@"{""target"": ""Bench""}")), VocabularyWith("Bench"),
                new List<ConvaiActionDefinition> { writeNote }, drops);

            Assert.That(accepted, Has.Count.EqualTo(1), "The action named its target and must not be dropped.");
            Assert.That(accepted[0].AdmittedTargetName, Is.EqualTo("Bench"));
            Assert.That(accepted[0].Parameters["text"].Presence, Is.EqualTo(ConvaiActionParameterPresence.Missing));
            Assert.That(drops.DroppedCount, Is.Zero);
        }

        /// <summary>
        ///     A lone double quote in a value — an inch mark — does not merge two brace groups.
        /// </summary>
        [Test]
        public void AnInchMarkInABraceGroupDoesNotMergeTheGroups()
        {
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("guided_tour", "{model: 6\" pipe} {steps: 8\" pipe}")),
                new ConvaiActionDropCollector(), GuidedTour());

            AssertDelivered(accepted[0], "model", "6\" pipe");
            AssertDelivered(accepted[0], "steps", "8\" pipe");
        }

        /// <summary>
        ///     A brace inside a JSON string is the string's: the braces do not balance by themselves,
        ///     so the quotes are stepped over.
        /// </summary>
        [Test]
        public void ABraceInsideAJsonStringStaysInTheString()
        {
            const string note = @"{""note"":""press } to close""}";
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("guided_tour", note + " {m-7}")), new ConvaiActionDropCollector(), GuidedTour());

            AssertDelivered(accepted[0], "model", note);
            AssertDelivered(accepted[0], "steps", "m-7");
        }

        // ── An Auto slot is also where a target, a number or a bool goes ─────────────────

        private ConvaiActionDefinition PickUp()
        {
            ConvaiActionDefinition pickUp = Action("pick_up", ConvaiActionParameterType.Auto, "object");
            pickUp.TargetRequirement = ConvaiActionTargetRequirement.Object;
            return pickUp;
        }

        /// <summary>
        ///     One scalar wrapped in JSON is a target given in JSON's punctuation, and the cleaner
        ///     reads it as before; in an Auto slot that carries the target it must still resolve.
        /// </summary>
        [TestCase(@"{""target"": ""Lid""}")]
        [TestCase(@"{""name"": ""Lid""}")]
        [TestCase(@"[""Lid""]")]
        public void AJsonWrappedNameInAnAutoTargetSlotStillResolves(string target)
        {
            var drops = new ConvaiActionDropCollector();
            IReadOnlyList<ConvaiActionCommand> accepted = ConvaiActionResponseParser.FilterExecutableBatch(
                FromWire(Entry("pick_up", target)), VocabularyWith("Lid"),
                new List<ConvaiActionDefinition> { PickUp() }, drops);

            Assert.That(accepted, Has.Count.EqualTo(1), "The action named its target and must not be dropped.");
            Assert.That(accepted[0].AdmittedTargetName, Is.EqualTo("Lid"));
            Assert.That(accepted[0].Parameters["object"].ResolvedReference?.Name, Is.EqualTo("Lid"));
            // Fuzzy resolution can find the name inside the JSON text, so the reference alone does
            // not show the JSON was read as the name: the value an Action Behavior reads must be it.
            Assert.That(accepted[0].Parameters["object"].StringValue, Is.EqualTo("Lid"));
        }

        /// <summary>
        ///     The same echo as an entry of its own is put back as the target, not as text.
        /// </summary>
        [Test]
        public void ARejoinedJsonWrappedNameInAnAutoSlotStillResolves()
        {
            var drops = new ConvaiActionDropCollector();
            IReadOnlyList<ConvaiActionCommand> accepted = ConvaiActionResponseParser.FilterExecutableBatch(
                FromWire(Entry("pick_up"), Entry(@"{""target"": ""Lid""}")), VocabularyWith("Lid"),
                new List<ConvaiActionDefinition> { PickUp() }, drops);

            Assert.That(accepted, Has.Count.EqualTo(1));
            Assert.That(accepted[0].AdmittedTargetName, Is.EqualTo("Lid"));
            Assert.That(accepted[0].Parameters["object"].StringValue, Is.EqualTo("Lid"));
            Assert.That(drops.DroppedCount, Is.Zero);
        }

        /// <summary>
        ///     A number wrapped in JSON in an Auto slot is still a number.
        /// </summary>
        [Test]
        public void AJsonWrappedNumberInAnAutoSlotIsStillANumber()
        {
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("set_level", @"{""value"": 5}")), new ConvaiActionDropCollector(),
                Action("set_level", ConvaiActionParameterType.Auto, "level"));

            Assert.That(accepted[0].Parameters["level"].Type, Is.EqualTo(ConvaiActionParameterType.Number));
            Assert.That(accepted[0].Parameters["level"].NumberValue, Is.EqualTo(5f));
        }

        /// <summary>
        ///     Braces inside a JSON string that balance by themselves — <c>"a} {b"</c> — still belong
        ///     to the string.
        /// </summary>
        [Test]
        public void BalancedBracesInsideAJsonStringStayInTheString()
        {
            const string text = @"{""text"":""a} {b""}";
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("guided_tour", text + " {m-7}")), new ConvaiActionDropCollector(), GuidedTour());

            AssertDelivered(accepted[0], "model", text);
            AssertDelivered(accepted[0], "steps", "m-7");
        }

        // ── The rejoin stays narrow ──────────────────────────────────────────────────────

        /// <summary>
        ///     Plain text is still never placed in a String slot by position.
        /// </summary>
        [Test]
        public void APlainTextEntryIsStillNotPutIntoAStringSlot()
        {
            var drops = new ConvaiActionDropCollector();
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("draft_procedure"), Entry("remove the lid first")), drops, DraftProcedure());

            Assert.That(accepted, Has.Count.EqualTo(1));
            Assert.That(drops.DroppedCount, Is.EqualTo(1), "A sentence fragment is dropped and explained.");
        }

        /// <summary>
        ///     With two String slots open, nothing says which one the JSON was for.
        /// </summary>
        [Test]
        public void AJsonEntryIsNotPlacedWhenTwoStringSlotsAreOpen()
        {
            var drops = new ConvaiActionDropCollector();
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry("guided_tour"), Entry(CompactPlan)), drops, GuidedTour());

            Assert.That(accepted, Has.Count.EqualTo(1));
            Assert.That(drops.DroppedCount, Is.EqualTo(1));
        }

        /// <summary>
        ///     JSON with no empty action before it is not an action, even when one of its words is
        ///     an action's name.
        /// </summary>
        [Test]
        public void AJsonEntryNamesNoActionEvenWhenItsFirstWordDoes()
        {
            var drops = new ConvaiActionDropCollector();
            IReadOnlyList<ConvaiActionCommand> accepted = Admit(
                FromWire(Entry(@"[""remove"", ""Terminal Box Lid""]")), drops, Action("remove", "what"));

            Assert.That(accepted, Is.Empty);
            Assert.That(drops.DroppedCount, Is.EqualTo(1));
        }
    }
}
