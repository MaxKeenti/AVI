using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Convai.Editor.AI;
using Convai.Editor.AI.Pipeline;
using Convai.Modules.Gaze.Core;
using Convai.Modules.Gaze.Editor.AI;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Convai.Tests.EditMode.AI.Pipeline
{
    public sealed class ConvaiPipelineRequestTests
    {
        [Test]
        public void OmittedArgumentsArriveAsNullAndKeepTheRequestDefaults()
        {
            // A command passes every argument by name; an omitted one arrives as null. The defaults below are
            // not the types' zero values, so a binder that copied the nulls would change them.
            var request = ConvaiPipelineRequest.Create<ConvaiSetupConversationSceneRequest>(new
            {
                characterInstanceId = (string)null, characterName = (string)null, playerName = (string)null,
                connectOnStart = (bool?)null, createPlaceholders = (bool?)null, dryRun = (bool?)null
            });
            var defaults = new ConvaiSetupConversationSceneRequest();

            Assert.That(JToken.DeepEquals(JObject.FromObject(request), JObject.FromObject(defaults)), Is.True);
            Assert.That(request.CharacterName, Is.EqualTo("Convai Character"));
            Assert.That(request.PlayerName, Is.EqualTo("Player"));
            Assert.That(request.ConnectOnStart, Is.True);
            Assert.That(request.CreatePlaceholders, Is.True);
            Assert.That(request.DryRun, Is.True);
        }

        [Test]
        public void SuppliedFalseZeroEmptyAndNullKeepTheirDistinctMeanings()
        {
            var request = ConvaiPipelineRequest.Create<ConvaiSetupConversationSceneRequest>(new
            {
                characterInstanceId = "0", connectOnStart = false, characterName = "", playerName = (string)null,
                createPlaceholders = false, dryRun = false
            });
            Assert.That(request.CharacterInstanceId, Is.Zero);
            Assert.That(request.ConnectOnStart, Is.False);
            Assert.That(request.CharacterName, Is.Empty);
            Assert.That(request.PlayerName, Is.EqualTo("Player"));
            Assert.That(request.CreatePlaceholders, Is.False);
            Assert.That(request.DryRun, Is.False);

            var gaze = ConvaiPipelineRequest.Create<ConfigureGazeRequest>(new
            {
                characterInstanceId = "9007199254740993", playerAnchorInstanceId = "0",
                capabilities = Array.Empty<GazeCapabilityId>(),
                playerAnchorAimOffset = new AimOffsetInput { X = 1.123456789, Z = -2 }
            });
            Assert.That(gaze.CharacterInstanceId, Is.EqualTo(9007199254740993L));
            Assert.That(gaze.PlayerAnchorInstanceId, Is.EqualTo(0));
            Assert.That(gaze.Capabilities, Is.Empty);
            Assert.That(gaze.PlayerAnchorAimOffset.X, Is.EqualTo((float)1.123456789));
            Assert.That(gaze.PlayerAnchorAimOffset.Y, Is.Zero);
            Assert.That(gaze.PlayerAnchorAimOffset.Z, Is.EqualTo(-2));
        }

        [Test]
        public void NestedCollectionsPreserveOrderNullEntriesDefaultsAndExplicitValues()
        {
            var request = ConvaiPipelineRequest.Create<ConvaiConfigureActionsRequest>(new
            {
                definitions = new[]
                {
                    new ConfigureActionsDefinitionInput
                    {
                        Name = "point", ExecutorInstanceId = "-9007199254740993", Enabled = false,
                        TimeoutSeconds = 0.125, Parameters = new[]
                        {
                            new ConfigureActionsDefinitionParameterInput { Name = "where", Choices = new[] { "left", "right" } },
                            null
                        }
                    },
                    null,
                    new ConfigureActionsDefinitionInput { Name = "wait" }
                },
                objects = new[] { new ConfigureActionsObjectInput { Name = "target", GameObjectInstanceId = "42" }, null }
            });
            Assert.That(request.Definitions.Select(item => item?.Name), Is.EqualTo(new[] { "point", null, "wait" }));
            Assert.That(request.Definitions[0].ExecutorInstanceId, Is.EqualTo(-9007199254740993L));
            Assert.That(request.Definitions[0].Enabled, Is.False);
            Assert.That(request.Definitions[0].TimeoutSeconds, Is.EqualTo(0.125f));
            Assert.That(request.Definitions[0].Parameters[0].Choices, Is.EqualTo(new[] { "left", "right" }));
            Assert.That(request.Definitions[0].Parameters[1], Is.Null);
            Assert.That(request.Definitions[2].Enabled, Is.Null);
            Assert.That(request.Definitions[2].Parameters, Is.Null);
            Assert.That(request.Objects[0].GameObjectInstanceId, Is.EqualTo(42));
            Assert.That(request.Objects[1], Is.Null);
            Assert.That(request.Characters, Is.Empty);
        }

        [Test]
        public void WireEnumsIdsAndOpenParameterObjectsKeepTheirExistingConversions()
        {
            var memory = ConvaiPipelineRequest.Create<ConvaiSetCharacterMemorySettingsRequest>(new
                { endUserIdRequirement = EndUserIdRequirement.required });
            Assert.That(memory.EndUserIdRequirement, Is.EqualTo("required"));
            GazeCapabilityId[] capabilities = Enum.GetValues(typeof(GazeCapabilityId)).Cast<GazeCapabilityId>().ToArray();
            Assert.That(ConvaiPipelineRequest.Create<ConfigureGazeRequest>(new { capabilities }).Capabilities,
                Is.EqualTo(capabilities.Select(value => value.ToString())));
            var group = ConvaiPipelineRequest.Create<ConvaiConfigureGroupConversationRequest>(new
            {
                overrides = new[] { new ConfigureGroupConversationOverrideInput { Key = OverrideKey.lull_seconds, Value = 0.25 } }
            });
            Assert.That(group.Overrides[0].Key, Is.EqualTo("lull_seconds"));
            Assert.That(group.Overrides[0].Value, Is.EqualTo(0.25f));
            Assert.That(group.Overrides[0].UseServerDefault, Is.False);
            var targets = ConvaiPipelineRequest.Create<MarkGazeTargetRequest>(new
                { gameObjectInstanceIds = new[] { "-1", "9007199254740993" }, priority = 7L });
            Assert.That(targets.GameObjectInstanceIds, Is.EqualTo(new[] { -1L, 9007199254740993L }));
            Assert.That(targets.Priority, Is.EqualTo(7));
            var action = ConvaiPipelineRequest.Create<ConvaiSimulateActionRequest>(new
                { parameters = new JObject { ["quantity"] = 3, ["side"] = "left" } });
            Assert.That(action.Parameters, Is.EqualTo(new Dictionary<string, string> { ["quantity"] = "3", ["side"] = "left" }));
        }

        [Test]
        public void ConversionFailuresRetainTheirTypesAndArgumentNames()
        {
            var id = Assert.Throws<ArgumentException>(() => ConvaiPipelineRequest.Create<MarkGazeTargetRequest>(new
                { gameObjectInstanceIds = new[] { "1", "invalid" } }));
            Assert.That(id.ParamName, Is.EqualTo("gameObjectInstanceIds"));
            var nested = Assert.Throws<ArgumentException>(() => ConvaiPipelineRequest.Create<ConvaiTagSceneObjectsRequest>(new
                { targets = new[] { new TagSceneObjectsTargetInput { InstanceId = "invalid" } } }));
            Assert.That(nested.ParamName, Is.EqualTo("instanceId"));
            Assert.Throws<OverflowException>(() => ConvaiPipelineRequest.Create<MarkGazeTargetRequest>(new
                { priority = (long)int.MaxValue + 1 }));
            Assert.Throws<InvalidOperationException>(() => ConvaiPipelineRequest.Create<ConvaiSceneInspectionRequest>(new
                { misspelled = (string)null }));
        }
    }
}
