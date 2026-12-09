using System.Collections.Generic;
using Convai.Domain.Types;
using Convai.Runtime.Actions;
using Convai.Shared.Actions;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Actions
{
    /// <summary>
    ///     Command shapes a live Convai Character sent on 24 October 2026, read the way the game must
    ///     read them.
    /// </summary>
    /// <remarks>
    ///     Each wire string here is copied from a live session's record (name as sent, no target),
    ///     where the reader got it wrong.
    /// </remarks>
    [TestFixture]
    public sealed class ConvaiActionLiveShapeTests
    {
        private readonly List<GameObject> _spawned = new();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject spawned in _spawned)
            {
                if (spawned != null)
                    Object.DestroyImmediate(spawned);
            }

            _spawned.Clear();
        }

        private sealed class AcceptingExecutor : MonoBehaviour, IConvaiActionExecutor
        {
            public System.Threading.Tasks.Task<ConvaiActionExecutionResult> ExecuteAsync(
                ConvaiActionInvocation invocation, System.Threading.CancellationToken cancellationToken) =>
                System.Threading.Tasks.Task.FromResult(ConvaiActionExecutionResult.Succeeded("ok"));
        }

        private GameObject Spawn(string name)
        {
            var go = new GameObject(name);
            _spawned.Add(go);
            return go;
        }

        private ConvaiActionDefinition Action(
            string name,
            ConvaiActionTargetRequirement requirement,
            params ConvaiActionParameterDefinition[] parameters) =>
            new()
            {
                ActionName = name,
                TargetRequirement = requirement,
                Executor = Spawn(name).AddComponent<AcceptingExecutor>(),
                Parameters = new List<ConvaiActionParameterDefinition>(parameters)
            };

        private ConvaiActionConfig Objects(params string[] names)
        {
            var objects = new List<ConvaiActionObjectDefinition>();
            foreach (string name in names)
                objects.Add(new ConvaiActionObjectDefinition { Name = name, Available = true, GameObjectReference = Spawn(name) });
            return new ConvaiActionConfig { Objects = objects };
        }

        private static ConvaiActionCommand Read(
            string wireName, ConvaiActionConfig config, ConvaiActionDefinition definition, out int dropped)
        {
            var drops = new ConvaiActionDropCollector();
            IReadOnlyList<ConvaiActionCommand> accepted = ConvaiActionResponseParser.FilterExecutableBatch(
                new[] { new ConvaiActionCommand(wireName, null) }, config,
                new List<ConvaiActionDefinition> { definition }, drops);
            dropped = drops.DroppedCount;
            return accepted.Count == 1 ? accepted[0] : null;
        }

        /// <summary>
        ///     A filled slot followed by the target written plainly: the slot is the braced group, the
        ///     target is what follows it. It used to fall to the whitespace guess, which gave
        ///     <c>speed</c> the text <c>{speed:</c> and the target <c>run} Blue Sphere</c>.
        /// </summary>
        [Test]
        public void ABracedSlotFollowedByAPlainTargetReadsBoth()
        {
            ConvaiActionDefinition moveTo = Action("move_to", ConvaiActionTargetRequirement.Object,
                new ConvaiActionParameterDefinition
                {
                    Name = "speed",
                    Type = ConvaiActionParameterType.Choice,
                    Choices = new List<string> { "walk", "run" }
                });

            ConvaiActionCommand command = Read("move_to {speed: run} Blue Sphere",
                Objects("Red Cube", "Blue Sphere"), moveTo, out int dropped);

            Assert.That(command, Is.Not.Null);
            Assert.That(dropped, Is.Zero);
            Assert.That(command.Parameters["speed"].StringValue, Is.EqualTo("run"));
            Assert.That(command.Parameters["speed"].IsConstraintMatch, Is.True);
            Assert.That(command.Parameters["target"].ResolvedReference?.Name, Is.EqualTo("Blue Sphere"));
            Assert.That(command.Parameters["target"].StringValue, Is.EqualTo("Blue Sphere"));
        }

        /// <summary>
        ///     Text before the braced groups is not a trailing value: nothing is guessed from it.
        /// </summary>
        [Test]
        public void TextBeforeTheBracedGroupsIsNotTakenForTheLastSlot()
        {
            ConvaiActionDefinition moveTo = Action("move_to", ConvaiActionTargetRequirement.Object,
                new ConvaiActionParameterDefinition
                {
                    Name = "speed",
                    Type = ConvaiActionParameterType.Choice,
                    Choices = new List<string> { "walk", "run" }
                });

            ConvaiActionCommand command = Read("move_to Blue Sphere {speed: run}",
                Objects("Blue Sphere"), moveTo, out int _);

            Assert.That(command == null || command.Parameters["speed"].StringValue != "Blue Sphere", Is.True,
                "A value written before the groups belongs to no slot by position.");
        }

        /// <summary>
        ///     A one-slot action sent with nothing after its name was given nothing: the slot is
        ///     Missing, as it is for an action with two slots. It used to be Provided and empty, so an
        ///     Action Behavior could not tell "no value" from "a blank value".
        /// </summary>
        [Test]
        public void AOneSlotActionSentBareHasItsSlotMissing()
        {
            ConvaiActionDefinition sayName = Action("say_name", ConvaiActionTargetRequirement.None,
                new ConvaiActionParameterDefinition { Name = "name", Type = ConvaiActionParameterType.Auto });

            ConvaiActionCommand command = Read("say_name", new ConvaiActionConfig(), sayName, out int _);

            Assert.That(command.Parameters["name"].Presence, Is.EqualTo(ConvaiActionParameterPresence.Missing));
        }

        /// <summary>
        ///     The template's empty slot <c>{}</c> is a blank value, and stays Provided.
        /// </summary>
        [Test]
        public void AOneSlotActionSentAnEmptySlotHasItProvidedBlank()
        {
            ConvaiActionDefinition sayName = Action("say_name", ConvaiActionTargetRequirement.None,
                new ConvaiActionParameterDefinition { Name = "name", Type = ConvaiActionParameterType.String });

            ConvaiActionCommand command = Read("say_name {}", new ConvaiActionConfig(), sayName, out int _);

            Assert.That(command.Parameters["name"].Presence, Is.EqualTo(ConvaiActionParameterPresence.Provided));
            Assert.That(command.Parameters["name"].RawValue, Is.Empty);
        }

        /// <summary>
        ///     The plan as an entry of its own, labelled with its slot: the label says where it goes.
        ///     It was dropped as an unknown action named <c>steps: {...}</c>.
        /// </summary>
        [Test]
        public void ALabelledJsonEntryIsPutBackInTheSlotItNames()
        {
            const string plan = "{\"steps\": [{\"target\": \"Red Cube\", \"action\": \"wipe\"}]}";
            ConvaiActionDefinition draft = Action("draft_procedure", ConvaiActionTargetRequirement.None,
                new ConvaiActionParameterDefinition { Name = "steps", Type = ConvaiActionParameterType.String });

            var drops = new ConvaiActionDropCollector();
            IReadOnlyList<ConvaiActionCommand> accepted = ConvaiActionResponseParser.FilterExecutableBatch(
                new[] { new ConvaiActionCommand("draft_procedure", null), new ConvaiActionCommand("steps: " + plan, null) },
                new ConvaiActionConfig(), new List<ConvaiActionDefinition> { draft }, drops);

            Assert.That(accepted, Has.Count.EqualTo(1));
            Assert.That(drops.DroppedCount, Is.Zero);
            Assert.That(accepted[0].Parameters["steps"].RawValue, Is.EqualTo(plan));
        }

        /// <summary>
        ///     A labelled entry goes to the slot it names even when another text slot is open too.
        /// </summary>
        [Test]
        public void ALabelledJsonEntryChoosesItsSlotAmongSeveral()
        {
            const string steps = "[{\"target\": \"Red Cube\"}]";
            ConvaiActionDefinition tour = Action("guided_tour", ConvaiActionTargetRequirement.None,
                new ConvaiActionParameterDefinition { Name = "model", Type = ConvaiActionParameterType.String },
                new ConvaiActionParameterDefinition { Name = "steps", Type = ConvaiActionParameterType.String });

            IReadOnlyList<ConvaiActionCommand> accepted = ConvaiActionResponseParser.FilterExecutableBatch(
                new[] { new ConvaiActionCommand("guided_tour", null), new ConvaiActionCommand("steps: " + steps, null) },
                new ConvaiActionConfig(), new List<ConvaiActionDefinition> { tour }, new ConvaiActionDropCollector());

            Assert.That(accepted[0].Parameters["steps"].RawValue, Is.EqualTo(steps));
            Assert.That(accepted[0].Parameters["model"].Presence, Is.EqualTo(ConvaiActionParameterPresence.Missing));
        }

        /// <summary>
        ///     JavaScript object notation for a structured value — single quotes, unquoted keys — is
        ///     the JSON the author asked for, written loosely: it arrives as that JSON. The bracket
        ///     strip used to delete the whole items array.
        /// </summary>
        [TestCase("save_plan {plan: {title: 'Morning', items: ['stretch', 'coffee', 'email']}}",
            "{\"title\":\"Morning\",\"items\":[\"stretch\",\"coffee\",\"email\"]}")]
        [TestCase("save_plan {title: 'Morning', items: ['stretch', 'coffee']}",
            "{\"title\":\"Morning\",\"items\":[\"stretch\",\"coffee\"]}")]
        [TestCase("save_plan {plan: {title: 'It\\'s on', count: 2, done: false, note: null}}",
            "{\"title\":\"It's on\",\"count\":2,\"done\":false,\"note\":null}")]
        public void LooseObjectNotationWithStructureIsReadAsJson(string wire, string expected)
        {
            ConvaiActionDefinition savePlan = Action("save_plan", ConvaiActionTargetRequirement.None,
                new ConvaiActionParameterDefinition { Name = "plan", Type = ConvaiActionParameterType.Auto });

            ConvaiActionCommand command = Read(wire, new ConvaiActionConfig(), savePlan, out int _);

            Assert.That(command.Parameters["plan"].RawValue, Is.EqualTo(expected));
            Assert.That(command.Parameters["plan"].Type, Is.EqualTo(ConvaiActionParameterType.String));
        }

        /// <summary>
        ///     Loose notation that is the template's slot filled in place, or one value, still reads as
        ///     the value.
        /// </summary>
        [TestCase("note_it {note: 'check the lid'}", "check the lid")]
        [TestCase("note_it {note: check the lid}", "check the lid")]
        [TestCase("note_it {note: \"The Rooms\"}", "The Rooms")]
        public void LooseNotationForOneValueReadsAsTheValue(string wire, string expected)
        {
            ConvaiActionDefinition noteIt = Action("note_it", ConvaiActionTargetRequirement.None,
                new ConvaiActionParameterDefinition { Name = "note", Type = ConvaiActionParameterType.String });

            ConvaiActionCommand command = Read(wire, new ConvaiActionConfig(), noteIt, out int _);

            Assert.That(command.Parameters["note"].RawValue, Is.EqualTo(expected));
        }

        private ConvaiActionDefinition CompareReading() =>
            Action("compare_reading", ConvaiActionTargetRequirement.None,
                new ConvaiActionParameterDefinition { Name = "low", Type = ConvaiActionParameterType.Number },
                new ConvaiActionParameterDefinition { Name = "high", Type = ConvaiActionParameterType.Number });

        /// <summary>
        ///     Labelled groups go to the slots their labels name, in any order. Read by position,
        ///     <c>{high: 80} {low: 20}</c> gave low the text <c>high: 80</c>.
        /// </summary>
        [Test]
        public void LabelledGroupsOutOfOrderGoToTheirSlots()
        {
            ConvaiActionCommand command = Read("compare_reading {high: 80} {low: 20}",
                new ConvaiActionConfig(), CompareReading(), out int _);

            Assert.That(command.Parameters["low"].NumberValue, Is.EqualTo(20f));
            Assert.That(command.Parameters["high"].NumberValue, Is.EqualTo(80f));
        }

        /// <summary>
        ///     One labelled group fills the slot it names; the other slot is Missing, not guessed.
        /// </summary>
        [Test]
        public void OneLabelledGroupFillsOnlyItsSlot()
        {
            ConvaiActionCommand command = Read("compare_reading {high: 80}",
                new ConvaiActionConfig(), CompareReading(), out int _);

            Assert.That(command.Parameters["high"].NumberValue, Is.EqualTo(80f));
            Assert.That(command.Parameters["low"].Presence, Is.EqualTo(ConvaiActionParameterPresence.Missing));
        }

        /// <summary>
        ///     Unlabelled groups still read by position.
        /// </summary>
        [Test]
        public void UnlabelledGroupsStillReadByPosition()
        {
            ConvaiActionCommand command = Read("compare_reading {20} {80}",
                new ConvaiActionConfig(), CompareReading(), out int _);

            Assert.That(command.Parameters["low"].NumberValue, Is.EqualTo(20f));
            Assert.That(command.Parameters["high"].NumberValue, Is.EqualTo(80f));
        }

        private ConvaiActionDefinition MoveTo() =>
            Action("move_to", ConvaiActionTargetRequirement.Object,
                new ConvaiActionParameterDefinition
                {
                    Name = "speed",
                    Type = ConvaiActionParameterType.Choice,
                    Choices = new List<string> { "walk", "run" }
                });

        /// <summary>
        ///     A labelled group followed by the remaining value: the group goes where its label says,
        ///     the trailing text to the one slot left.
        /// </summary>
        [Test]
        public void ALabelledGroupAndATrailingValueFillTheirOwnSlots()
        {
            ConvaiActionCommand command = Read("move_to {target: Blue Sphere} run",
                Objects("Blue Sphere"), MoveTo(), out int dropped);

            Assert.That(command, Is.Not.Null);
            Assert.That(dropped, Is.Zero);
            Assert.That(command.Parameters["speed"].StringValue, Is.EqualTo("run"));
            Assert.That(command.Parameters["target"].ResolvedReference?.Name, Is.EqualTo("Blue Sphere"));
        }

        /// <summary>
        ///     A group holding two slots' labels is not one labelled value; the labels inside it are
        ///     read as before rather than the whole group given to its first label.
        /// </summary>
        [Test]
        public void AGroupHoldingTwoLabelsIsNotPlacedByItsFirst()
        {
            ConvaiActionDefinition step = Action("set_step", ConvaiActionTargetRequirement.None,
                new ConvaiActionParameterDefinition { Name = "step", Type = ConvaiActionParameterType.Number },
                new ConvaiActionParameterDefinition { Name = "label", Type = ConvaiActionParameterType.String },
                new ConvaiActionParameterDefinition
                {
                    Name = "mode",
                    Type = ConvaiActionParameterType.Choice,
                    Choices = new List<string> { "slow", "fast" }
                });

            ConvaiActionCommand command = Read("set_step {step: 4, label: Bench} {mode: fast}",
                new ConvaiActionConfig(), step, out int _);

            Assert.That(command.Parameters["step"].NumberValue, Is.EqualTo(4f),
                "The step was read as '4, label: Bench', which is no number.");
        }

        /// <summary>
        ///     In an Auto slot a labelled wrapper round one value is that value, as an unlabelled one
        ///     is: a reference still resolves and a number stays a number.
        /// </summary>
        [TestCase("pick_up {object: [\"Lid\"]}", "Lid")]
        [TestCase("pick_up {object: ['Lid']}", "Lid")]
        public void ALabelledOneValueWrapperInAnAutoSlotIsTheValue(string wire, string expected)
        {
            ConvaiActionDefinition pickUp = Action("pick_up", ConvaiActionTargetRequirement.Object,
                new ConvaiActionParameterDefinition { Name = "object", Type = ConvaiActionParameterType.Auto });

            ConvaiActionCommand command = Read(wire, Objects("Lid"), pickUp, out int dropped);

            Assert.That(command, Is.Not.Null);
            Assert.That(dropped, Is.Zero);
            Assert.That(command.Parameters["object"].StringValue, Is.EqualTo(expected));
            Assert.That(command.Parameters["object"].ResolvedReference?.Name, Is.EqualTo("Lid"));
        }

        [Test]
        public void ALabelledOneNumberWrapperInAnAutoSlotIsANumber()
        {
            ConvaiActionDefinition setLevel = Action("set_level", ConvaiActionTargetRequirement.None,
                new ConvaiActionParameterDefinition { Name = "level", Type = ConvaiActionParameterType.Auto });

            ConvaiActionCommand command = Read("set_level {level: [5]}", new ConvaiActionConfig(), setLevel, out int _);

            Assert.That(command.Parameters["level"].Type, Is.EqualTo(ConvaiActionParameterType.Number));
            Assert.That(command.Parameters["level"].NumberValue, Is.EqualTo(5f));
        }

        /// <summary>
        ///     Structured JSON in an Auto slot is text even when a name this character has appears
        ///     inside it: fuzzy resolution found "Lid" in the payload and typed the plan a Reference.
        /// </summary>
        [TestCase("save_plan", "{\"target\":\"Lid\",\"action\":\"remove\"}")]
        [TestCase("save_plan {plan: {\"target\": \"Lid\", \"action\": \"remove\"}}", null)]
        public void StructuredJsonInAnAutoSlotIsNeverAReference(string wireName, string wireTarget)
        {
            ConvaiActionDefinition savePlan = Action("save_plan", ConvaiActionTargetRequirement.None,
                new ConvaiActionParameterDefinition { Name = "plan", Type = ConvaiActionParameterType.Auto });

            var drops = new ConvaiActionDropCollector();
            IReadOnlyList<ConvaiActionCommand> accepted = ConvaiActionResponseParser.FilterExecutableBatch(
                new[] { new ConvaiActionCommand(wireName, wireTarget) }, Objects("Lid"),
                new List<ConvaiActionDefinition> { savePlan }, drops);

            ConvaiActionParameterValue plan = accepted[0].Parameters["plan"];
            Assert.That(plan.Type, Is.EqualTo(ConvaiActionParameterType.String));
            Assert.That(plan.ResolvedReference, Is.Null);
            Assert.That(ConvaiActionJsonValue.IsContainer(plan.RawValue), Is.True);
        }

        /// <summary>
        ///     A labelled stray entry whose plain text holds braces cannot be written back into the
        ///     slot grammar and read out whole, so it is left to be dropped and explained rather than
        ///     placed as text the reader would mangle.
        /// </summary>
        [TestCase("note: use {x}")]
        [TestCase("note: open { only")]
        [TestCase("note: close } only")]
        public void ALabelledStrayEntryWithBracesInItsTextIsNotPlaced(string entry)
        {
            ConvaiActionDefinition noteIt = Action("note_it", ConvaiActionTargetRequirement.None,
                new ConvaiActionParameterDefinition { Name = "note", Type = ConvaiActionParameterType.String });

            var drops = new ConvaiActionDropCollector();
            IReadOnlyList<ConvaiActionCommand> accepted = ConvaiActionResponseParser.FilterExecutableBatch(
                new[] { new ConvaiActionCommand("note_it", null), new ConvaiActionCommand(entry, null) },
                new ConvaiActionConfig(), new List<ConvaiActionDefinition> { noteIt }, drops);

            Assert.That(accepted, Has.Count.EqualTo(1));
            Assert.That(accepted[0].Parameters["note"].RawValue, Is.Not.EqualTo("{note:use {x}}").And.Not.Contains("note:"));
            Assert.That(drops.DroppedCount, Is.EqualTo(1));
        }

        /// <summary>
        ///     A loosely written object keyed by every slot fills them by key.
        /// </summary>
        [Test]
        public void ALooseKeyedObjectFillsTheSlotsByKey()
        {
            ConvaiActionCommand command = Read("compare_reading {high: 80.5, low: 20}",
                new ConvaiActionConfig(), CompareReading(), out int _);

            Assert.That(command.Parameters["low"].NumberValue, Is.EqualTo(20f));
            Assert.That(command.Parameters["high"].NumberValue, Is.EqualTo(80.5f));
        }

        /// <summary>
        ///     The loose reader refuses what is not JSON in any spelling, and never throws.
        /// </summary>
        [TestCase("{name: Ada}")]
        [TestCase("{model: m-7}")]
        [TestCase("{a: 'x', b: nullable}")]
        [TestCase("{a: 'unterminated}")]
        [TestCase("{1a: 'x'}")]
        [TestCase("{a: 'x'} trailing")]
        [TestCase("{a: 'x\\q'}")]
        public void TheLooseReaderRefusesWhatIsNotJson(string text)
        {
            Assert.That(ConvaiActionJsonValue.TryReadLoose(text, out _), Is.False);
        }

        /// <summary>
        ///     Loosely written, only a structure is data: one plain value in loose notation is how
        ///     the template's slots look, and is left to the ordinary reading.
        /// </summary>
        [TestCase("{\"color\":\"red\"}", false)]
        [TestCase("[\"red\"]", false)]
        [TestCase("{\"color\":\"red\",\"size\":\"large\"}", true)]
        [TestCase("{\"colors\":[\"red\"]}", true)]
        [TestCase("[\"red\",\"blue\"]", true)]
        public void OnlyALooseStructureIsAValue(string strictOfLoose, bool expected)
        {
            var note = new ConvaiActionParameterDefinition { Name = "note", Type = ConvaiActionParameterType.String };

            Assert.That(
                ConvaiActionJsonValue.IsStructuredValueFor(strictOfLoose, note, new List<ConvaiActionParameterDefinition> { note }),
                Is.EqualTo(expected));
        }

        [TestCase("{a: 'x', 'b': \"y\", c: [1, -2.5e3, true, null]}", "{\"a\":\"x\",\"b\":\"y\",\"c\":[1,-2.5e3,true,null]}")]
        [TestCase("{say: 'he said \"hi\"'}", "{\"say\":\"he said \\\"hi\\\"\"}")]
        [TestCase("[ 'a' , { $b_c-d: 'e' } ]", "[\"a\",{\"$b_c-d\":\"e\"}]")]
        public void TheLooseReaderWritesStrictJson(string text, string expected)
        {
            Assert.That(ConvaiActionJsonValue.TryReadLoose(text, out string json), Is.True);
            Assert.That(json, Is.EqualTo(expected));
            Assert.That(ConvaiActionJsonValue.IsContainer(json), Is.True);
        }

        /// <summary>
        ///     JSON a model quoted inside the slot: the quotes are the model's wrapping, the JSON is
        ///     the value.
        /// </summary>
        [TestCase("annotate {note: '{\"color\": \"red\", \"size\": \"large\"}'}")]
        [TestCase("annotate {note: \"{\"color\": \"red\", \"size\": \"large\"}\"}")]
        [TestCase("annotate '{\"color\": \"red\", \"size\": \"large\"}'")]
        public void JsonQuotedInsideTheSlotIsTheValue(string wire)
        {
            ConvaiActionDefinition annotate = Action("annotate", ConvaiActionTargetRequirement.None,
                new ConvaiActionParameterDefinition { Name = "note", Type = ConvaiActionParameterType.String });

            ConvaiActionCommand command = Read(wire, new ConvaiActionConfig(), annotate, out int _);

            Assert.That(command.Parameters["note"].RawValue, Is.EqualTo("{\"color\": \"red\", \"size\": \"large\"}"));
        }
    }
}
