using System.Collections.Generic;
using Convai.Domain.Types;
using Convai.Editor.Actions;
using Convai.Runtime.Actions;
using Convai.Shared.Actions;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Editor
{
    /// <summary>
    ///     Covers <see cref="ConvaiActionTestRunModel" /> and <see cref="ConvaiActionTestRunService" />:
    ///     brace-blob rendering in slot order (blank optionals preserved), raw wire-shaped commands
    ///     that the ingress read coerces (number/bool/choice incl. constraint mismatch), the picked
    ///     target filling the target slot, the speech-gate bypass, and number-text validation.
    /// </summary>
    [TestFixture]
    public class ConvaiActionTestRunModelTests
    {
        private static ConvaiActionConfig ConfigWithObject(string name) =>
            new()
            {
                Objects = new List<ConvaiActionObjectDefinition> { new() { Name = name } }
            };

        private static ConvaiActionDefinition TypedDefinition() =>
            new()
            {
                ActionName = "Set Counter",
                TargetRequirement = ConvaiActionTargetRequirement.None,
                Parameters = new List<ConvaiActionParameterDefinition>
                {
                    new() { Name = "count", Type = ConvaiActionParameterType.Number },
                    new() { Name = "active", Type = ConvaiActionParameterType.Bool },
                    new()
                    {
                        Name = "color",
                        Type = ConvaiActionParameterType.Choice,
                        Choices = new List<string> { "red", "green" }
                    },
                    new() { Name = "note", Type = ConvaiActionParameterType.String }
                }
            };

        [Test]
        public void BuildParameterBlob_WrapsValuesInBraces_InParameterOrder()
        {
            ConvaiActionDefinition definition = TypedDefinition();
            string blob = ConvaiActionTestRunModel.BuildParameterBlob(
                definition.Parameters, new[] { "2.5", "true", "green", "hello there" });

            Assert.AreEqual("{2.5} {true} {green} {hello there}", blob);
        }

        [Test]
        public void BuildParameterBlob_BlankOptionals_RenderAsEmptyBraces()
        {
            ConvaiActionDefinition definition = TypedDefinition();
            string blob = ConvaiActionTestRunModel.BuildParameterBlob(
                definition.Parameters, new[] { "1", null, "  ", string.Empty });

            Assert.AreEqual("{1} {} {} {}", blob);
        }

        [Test]
        public void BuildParameterBlob_NoParameters_ReturnsEmpty()
        {
            Assert.AreEqual(string.Empty, ConvaiActionTestRunModel.BuildParameterBlob(null, null));
            Assert.AreEqual(string.Empty,
                ConvaiActionTestRunModel.BuildParameterBlob(new List<ConvaiActionParameterDefinition>(), null));
        }

        private static ConvaiActionCommand Read(
            ConvaiActionCommand raw, ConvaiActionConfig config, ConvaiActionDefinition definition) =>
            ConvaiActionResponseParser.ReadWithoutRefusing(
                new[] { raw }, config, new[] { definition }, new ConvaiActionDropCollector())[0];

        [Test]
        public void BuildCommand_NullOrUnnamedDefinition_ReturnsNull()
        {
            Assert.IsNull(ConvaiActionTestRunModel.BuildCommand(null, null, null));
            Assert.IsNull(ConvaiActionTestRunModel.BuildCommand(
                new ConvaiActionDefinition { ActionName = "   " }, null, null));
        }

        [Test]
        public void BuildCommand_ParameterlessAction_CarriesPickedTargetForTheIngressRead()
        {
            var definition = new ConvaiActionDefinition
            {
                ActionName = "Move To",
                TargetRequirement = ConvaiActionTargetRequirement.Object
            };
            ConvaiActionConfig config = ConfigWithObject("Red Cube");

            ConvaiActionCommand raw = ConvaiActionTestRunModel.BuildCommand(definition, "Red Cube", null);

            Assert.AreEqual("Move To", raw.Name);
            Assert.AreEqual("Red Cube", raw.Target);
            Assert.That(raw.Parameters, Is.Empty, "The raw command carries no parsed values; the read does.");

            ConvaiActionCommand read = Read(raw, config, definition);
            Assert.IsTrue(read.Parameters.ContainsKey("target"),
                "The read routes the target through the parser's implicit target parameter.");
            Assert.AreEqual("Red Cube", read.Parameters["target"].ResolvedReference?.Name);
        }

        [Test]
        public void BuildCommand_TypedParameters_CoerceThroughTheIngressRead()
        {
            ConvaiActionDefinition definition = TypedDefinition();

            ConvaiActionCommand raw = ConvaiActionTestRunModel.BuildCommand(
                definition, null, new[] { "2.5", "true", "green", string.Empty });
            Assert.AreEqual("Set Counter {2.5} {true} {green} {}", raw.Name,
                "Values travel glued to the action name, one brace group per slot, as the backend sends them.");

            ConvaiActionCommand command = Read(raw, null, definition);
            Assert.AreEqual("Set Counter", command.Name);

            Assert.AreEqual(ConvaiActionParameterType.Number, command.Parameters["count"].Type);
            Assert.AreEqual(2.5f, command.Parameters["count"].NumberValue, 0.0001f);

            Assert.AreEqual(ConvaiActionParameterType.Bool, command.Parameters["active"].Type);
            Assert.IsTrue(command.Parameters["active"].BoolValue);

            Assert.AreEqual(ConvaiActionParameterType.Choice, command.Parameters["color"].Type);
            Assert.IsTrue(command.Parameters["color"].IsConstraintMatch);
            Assert.AreEqual("green", command.Parameters["color"].StringValue);

            Assert.AreEqual(string.Empty, command.Parameters["note"].RawValue,
                "A blank optional parameter arrives as an empty value, not a missing key.");
        }

        [Test]
        public void BuildCommand_InvalidChoice_IsFlaggedNotDropped()
        {
            ConvaiActionDefinition definition = TypedDefinition();

            ConvaiActionCommand command = Read(
                ConvaiActionTestRunModel.BuildCommand(definition, null, new[] { "1", "no", "blue", "x" }),
                null, definition);

            Assert.IsFalse(command.Parameters["color"].IsConstraintMatch);
            Assert.AreEqual("blue", command.Parameters["color"].StringValue);
        }

        [Test]
        public void BuildCommand_ParametersPlusPickedTarget_FillsTheTargetSlot()
        {
            ConvaiActionDefinition definition = TypedDefinition();
            definition.TargetRequirement = ConvaiActionTargetRequirement.Object;
            ConvaiActionConfig config = ConfigWithObject("Red Cube");

            ConvaiActionCommand raw = ConvaiActionTestRunModel.BuildCommand(
                definition, "Red Cube", new[] { "3", "false", "red", string.Empty });
            Assert.AreEqual("Set Counter {3} {false} {red} {} {Red Cube}", raw.Name);
            Assert.AreEqual(string.Empty, raw.Target);

            ConvaiActionCommand command = Read(raw, config, definition);
            Assert.AreEqual("Set Counter", command.Name);
            Assert.AreEqual(3f, command.Parameters["count"].NumberValue, 0.0001f);
            Assert.IsTrue(ConvaiActionTargetResolution.TryResolve(
                command, definition, config, null, out ConvaiResolvedActionTarget target));
            Assert.AreEqual("Red Cube", target.Name);
        }

        [Test]
        public void BuildCommand_OneSlotAction_KeepsItsValueWhenATargetHasNowhereToGo()
        {
            var definition = new ConvaiActionDefinition
            {
                ActionName = "Wave",
                TargetRequirement = ConvaiActionTargetRequirement.None,
                Parameters = new List<ConvaiActionParameterDefinition>
                {
                    new()
                    {
                        Name = "style",
                        Type = ConvaiActionParameterType.Choice,
                        Choices = new List<string> { "friendly", "formal" }
                    }
                }
            };

            ConvaiActionCommand raw = ConvaiActionTestRunModel.BuildCommand(definition, "Red Cube", new[] { "friendly" });
            Assert.AreEqual("Wave {friendly}", raw.Name);
            Assert.AreEqual(string.Empty, raw.Target);

            ConvaiActionCommand command = Read(raw, ConfigWithObject("Red Cube"), definition);
            Assert.AreEqual("friendly", command.Parameters["style"].StringValue);
            Assert.IsTrue(command.Parameters["style"].IsConstraintMatch);
        }

        [Test]
        public void Run_SetsTheSpeechGateBypassOnlyWhenAsked()
        {
            var testRun = new ConvaiActionCommand("Move To");
            var liveRaw = new ConvaiActionCommand("Move To") { BypassSpeechGate = true };

            ConvaiActionTestRunService.Run(null, new[] { testRun }, bypassSpeechGate: true);
            ConvaiActionTestRunService.Run(null, new[] { liveRaw }, bypassSpeechGate: false);

            Assert.IsTrue(testRun.BypassSpeechGate,
                "Test runs happen without a conversation, so the dispatcher's speech gate must be skipped.");
            Assert.IsFalse(liveRaw.BypassSpeechGate, "The Live raw-command card and MCP keep the speech gate.");
            Assert.IsFalse(testRun.BypassAvailability,
                "Availability is only ever bypassed by the explicit Run Anyway affordance.");
        }

        [Test]
        public void IsNumberTextValid_AcceptsBlankAndInvariantFloats_RejectsEverythingElse()
        {
            Assert.IsTrue(ConvaiActionTestRunModel.IsNumberTextValid(null));
            Assert.IsTrue(ConvaiActionTestRunModel.IsNumberTextValid(string.Empty));
            Assert.IsTrue(ConvaiActionTestRunModel.IsNumberTextValid("  "));
            Assert.IsTrue(ConvaiActionTestRunModel.IsNumberTextValid("1.5"));
            Assert.IsTrue(ConvaiActionTestRunModel.IsNumberTextValid(" -3 "));
            Assert.IsFalse(ConvaiActionTestRunModel.IsNumberTextValid("abc"));
            Assert.IsFalse(ConvaiActionTestRunModel.IsNumberTextValid("1,5"));
        }
    }
}
