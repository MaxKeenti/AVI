using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Domain.Types;
using Convai.Editor.Actions;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Shared.Actions;
using Convai.Shared.Compatibility;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;
using Authoring = Convai.Editor.Actions.ConvaiActionsAuthoring;

namespace Convai.Tests.EditMode.Editor
{
    internal class ConvaiActionsAuthoringTests
    {
        private readonly List<GameObject> _objects = new();
        private ConvaiActionConfigSource _source;

        [SetUp]
        public void SetUp()
        {
            _source = Create("Actions authoring").AddComponent<ConvaiActionConfigSource>();
            Undo.ClearAll();
        }

        [TearDown]
        public void TearDown()
        {
            Undo.ClearAll();
            for (int i = _objects.Count - 1; i >= 0; i--)
                if (_objects[i] != null) Object.DestroyImmediate(_objects[i]);
            _objects.Clear();
        }

        [TestCase("name", "Rename Action")]
        [TestCase("description", "Edit Action Description")]
        [TestCase("enabled", "Disable Action")]
        [TestCase("target", "Change Action Target")]
        [TestCase("answer", "Change Action Answer Delivery")]
        [TestCase("executor", "Assign Action Behavior")]
        [TestCase("timeout", "Edit Action Timeout")]
        [TestCase("failure", "Edit Failure Policy")]
        [TestCase("speech", "Edit Speech Gate")]
        [TestCase("delay", "Edit Speech Gate Delay")]
        [TestCase("parameter name", "Edit Parameter Name")]
        [TestCase("parameter description", "Edit Parameter Description")]
        [TestCase("parameter type", "Edit Parameter Type")]
        [TestCase("parameter connector", "Edit Parameter Connector")]
        [TestCase("choice", "Edit Choice")]
        public void FieldEdits_KeepTheirUndoNameAndRestoreTheWholeDefinition(string edit, string undoName)
        {
            var parameter = new ConvaiActionParameterDefinition
            {
                Name = "item", Description = "old parameter", Type = ConvaiActionParameterType.Auto,
                Connector = "with", Choices = new List<string> { "old choice" }
            };
            var definition = new ConvaiActionDefinition
            {
                ActionName = "Keep", Description = "old action", TimeoutSeconds = 5f,
                DelayAfterBotSpeechSeconds = 2f, Parameters = new List<ConvaiActionParameterDefinition> { parameter }
            };
            _source.SetDefinitions(new[] { definition });
            var executor = _source.gameObject.AddComponent<ConvaiUnityEventActionExecutor>();
            string before = Snapshot();
            EditorUtility.ClearDirty(_source);
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            switch (edit)
            {
                case "name": Authoring.RenameAction(_source, definition, "  Renamed  "); Assert.That(definition.ActionName, Is.EqualTo("  Renamed  ")); break;
                case "description": Authoring.SetActionDescription(_source, definition, "new action"); Assert.That(definition.Description, Is.EqualTo("new action")); break;
                case "enabled": Authoring.SetActionEnabled(_source, definition, false); Assert.That(definition.Enabled, Is.False); break;
                case "target": Authoring.SetActionTargetRequirement(_source, definition, ConvaiActionTargetRequirement.Character); Assert.That(definition.TargetRequirement, Is.EqualTo(ConvaiActionTargetRequirement.Character)); break;
                case "answer": Authoring.SetActionAnswerDelivery(_source, definition, ConvaiActionAnswerDelivery.TellThePlayer); Assert.That(definition.AnswerDelivery, Is.EqualTo(ConvaiActionAnswerDelivery.TellThePlayer)); break;
                case "executor": Authoring.AssignActionBehavior(_source, definition, executor); Assert.That(definition.Executor, Is.SameAs(executor)); break;
                case "timeout": Authoring.SetActionTimeout(_source, definition, -3f); Assert.That(definition.TimeoutSeconds, Is.Zero); break;
                case "failure": Authoring.SetActionFailurePolicy(_source, definition, ConvaiActionFailurePolicyOverride.ContinueBatch); Assert.That(definition.FailurePolicyOverride, Is.EqualTo(ConvaiActionFailurePolicyOverride.ContinueBatch)); break;
                case "speech": Authoring.SetActionSpeechGate(_source, definition, true); Assert.That(definition.WaitForBotSpeech, Is.True); break;
                case "delay": Authoring.SetActionSpeechDelay(_source, definition, -1f); Assert.That(definition.DelayAfterBotSpeechSeconds, Is.Zero); break;
                case "parameter name": Authoring.SetParameterName(_source, parameter, "what"); Assert.That(parameter.Name, Is.EqualTo("what")); break;
                case "parameter description": Authoring.SetParameterDescription(_source, parameter, "new parameter"); Assert.That(parameter.Description, Is.EqualTo("new parameter")); break;
                case "parameter type": Authoring.SetParameterType(_source, parameter, ConvaiActionParameterType.Choice); Assert.That(parameter.Type, Is.EqualTo(ConvaiActionParameterType.Choice)); break;
                case "parameter connector": Authoring.SetParameterConnector(_source, parameter, "toward"); Assert.That(parameter.Connector, Is.EqualTo("toward")); break;
                case "choice": Authoring.SetChoice(_source, parameter.Choices, 0, "new choice"); Assert.That(parameter.Choices, Is.EqualTo(new[] { "new choice" })); break;
                default: Assert.Fail(edit); break;
            }
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(group));
            Undo.FlushUndoRecordObjects();
            Assert.That(Undo.GetCurrentGroupName(), Is.EqualTo(undoName));
            Assert.That(EditorUtility.IsDirty(_source), Is.True);
            Assert.That(_source.gameObject.scene.isDirty, Is.True);
            AssertUndoRedo(before);
        }

        [Test]
        public void ParameterAndChoiceLists_KeepDefaultsOrderAndUndo()
        {
            var definition = new ConvaiActionDefinition { ActionName = "Choose", Parameters = null };
            _source.SetDefinitions(new[] { definition });
            Authoring.AddParameter(_source, definition);
            var first = definition.Parameters.Single();
            Assert.That(first.Name, Is.Empty);
            Assert.That(first.Description, Is.Empty);
            Assert.That(first.Type, Is.EqualTo(ConvaiActionParameterType.Auto));
            Assert.That(first.Connector, Is.Empty);
            Assert.That(first.Choices, Is.Empty);
            first.Name = "first";
            Authoring.AddParameter(_source, definition);
            var second = definition.Parameters[1];
            second.Name = "second";
            Undo.ClearAll();
            string before = Snapshot();
            Authoring.MoveParameter(_source, definition.Parameters, 1, -1);
            Assert.That(definition.Parameters.Select(p => p.Name), Is.EqualTo(new[] { "second", "first" }));
            Authoring.RemoveParameter(_source, definition.Parameters, 1);
            Assert.That(definition.Parameters, Is.EqualTo(new[] { second }));
            Authoring.AddChoice(_source, second.Choices);
            Authoring.AddChoice(_source, second.Choices);
            Authoring.SetChoice(_source, second.Choices, 0, "discard");
            Authoring.SetChoice(_source, second.Choices, 1, "keep");
            Authoring.RemoveChoice(_source, second.Choices, 0);
            Assert.That(second.Choices, Is.EqualTo(new[] { "keep" }));
            AssertUndoRedo(before);
        }

        [Test]
        public void DrawingMissingLists_InitializesThemWithoutAnUndoOrDirtyOperation()
        {
            var parameter = new ConvaiActionParameterDefinition { Choices = null };
            var known = new ConvaiActionObjectDefinition { Aliases = null };
            _source.SetObjects(new[] { known });
            _source.SetDefinitions(new[] { new ConvaiActionDefinition { Parameters = new List<ConvaiActionParameterDefinition> { parameter } } });
            EditorUtility.ClearDirty(_source);
            int group = Undo.GetCurrentGroup();
            Assert.That(Authoring.EnsureChoices(parameter), Is.SameAs(parameter.Choices).And.Empty);
            Assert.That(new Authoring.KnownEntryHandle(known).Aliases, Is.SameAs(known.Aliases).And.Empty);
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(group));
            Assert.That(EditorUtility.IsDirty(_source), Is.False);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(_source.Objects.Single().Aliases, Is.Not.Null.And.Empty);
            Assert.That(_source.Definitions.Single().Parameters.Single().Choices, Is.Not.Null.And.Empty);
        }

        [Test]
        public void DuplicatingPastingAndDeleting_PreserveBindingsAndVisibleOrder()
        {
            var executor = _source.gameObject.AddComponent<ConvaiUnityEventActionExecutor>();
            var first = new ConvaiActionDefinition { ActionName = "Wave", Executor = executor, Category = "Social" };
            var last = new ConvaiActionDefinition { ActionName = "Nod" };
            _source.SetDefinitions(new[] { first, last });
            var copy = Authoring.DuplicateAction(_source, Row(first, 0));
            Assert.That(_source.Definitions.Select(d => d.ActionName), Is.EqualTo(new[] { "Wave", "Wave Copy", "Nod" }));
            Assert.That(copy.Executor, Is.SameAs(executor));
            Assert.That(copy.Category, Is.EqualTo("Social"));
            var lastCopy = Authoring.DuplicateActions(_source, new[] { Row(last, 2), Row(first, 0) });
            Assert.That(_source.Definitions.Select(d => d.ActionName), Is.EqualTo(new[] { "Wave", "Wave Copy", "Nod", "Nod Copy", "Wave Copy 2" }));
            Assert.That(lastCopy, Is.SameAs(_source.Definitions[4]));
            var pasted = first.Clone();
            Authoring.PasteAction(_source, pasted, typeof(ConvaiUnityEventActionExecutor));
            Assert.That(_source.Definitions.Last(), Is.SameAs(pasted));
            Assert.That(pasted.ActionName, Is.EqualTo("Wave Copy 3"));
            Assert.That(pasted.Executor, Is.SameAs(executor));
            Undo.ClearAll();
            string before = Snapshot();
            Authoring.DeleteActions(_source, new[] { Row(copy, 99), Row(lastCopy, -1) });
            Assert.That(_source.Definitions.Select(d => d.ActionName), Is.EqualTo(new[] { "Wave", "Nod", "Nod Copy", "Wave Copy 3" }));
            AssertUndoRedo(before);
        }

        [Test]
        public void AddingRemovingAndMovingActions_UsesAuthoredIndexesAndRejectsInvalidMoves()
        {
            var added = Authoring.AddCustomAction(_source);
            Assert.That(added.ActionName, Is.EqualTo("New Action"));
            Assert.That(added.Parameters, Is.Empty);
            var second = new ConvaiActionDefinition { ActionName = "Second" };
            _source.SetDefinitions(new[] { added, second });
            Authoring.MoveAction(_source, Row(second, 1), -1);
            Assert.That(_source.Definitions, Is.EqualTo(new[] { second, added }));
            string before = Snapshot();
            Authoring.MoveAction(_source, Row(added, -1), 1);
            Authoring.MoveAction(_source, Row(second, 0), -1);
            Assert.That(Authoring.RemoveAction(_source, Row(added, 99)), Is.Null);
            Assert.That(Snapshot(), Is.EqualTo(before));
            Assert.That(Authoring.RemoveAction(_source, Row(added, 1)), Is.SameAs(added));
            Assert.That(_source.Definitions, Is.EqualTo(new[] { second }));
        }

        [Test]
        public void CategoryAndOfferBatches_KeepGroupNamesNoOpPolicyAndOneUndo()
        {
            var first = new ConvaiActionDefinition { ActionName = "Wave" };
            var second = new ConvaiActionDefinition { ActionName = "Nod" };
            _source.SetDefinitions(new[] { first, second });
            var rows = new List<ConvaiActionRow> { Row(first, 0), Row(second, 1) };
            string before = Snapshot();
            Assert.That(Authoring.AssignCategory(_source, rows, " Social "), Is.True);
            Assert.That(first.Category, Is.EqualTo("Social"));
            Assert.That(second.Category, Is.EqualTo("Social"));
            Undo.FlushUndoRecordObjects();
            Assert.That(Undo.GetCurrentGroupName(), Is.EqualTo("File Actions Under 'Social'"));
            AssertUndoRedo(before);
            rows = _source.Definitions.Select((d, i) => Row(d, i)).ToList();
            EditorUtility.ClearDirty(_source);
            int group = Undo.GetCurrentGroup();
            Assert.That(Authoring.AssignCategory(_source, rows, "Social"), Is.False);
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(group + 1), "Category no-ops still open the original named group.");
            Assert.That(EditorUtility.IsDirty(_source), Is.False);
            Undo.ClearAll();
            before = Snapshot();
            Authoring.SetActionsOffered(_source, rows, false);
            Assert.That(_source.Definitions.All(d => !d.Enabled), Is.True);
            Undo.FlushUndoRecordObjects();
            Assert.That(Undo.GetCurrentGroupName(), Is.EqualTo("Stop Offering Actions"));
            AssertUndoRedo(before);
        }

        [Test]
        public void Dragging_ChangesCategoryAndOrderTogetherButAnIdenticalDropDoesNothing()
        {
            var a = new ConvaiActionDefinition { ActionName = "A" };
            var b = new ConvaiActionDefinition { ActionName = "B" };
            var c = new ConvaiActionDefinition { ActionName = "C" };
            _source.SetDefinitions(new[] { a, b, c });
            string before = Snapshot();
            Assert.That(Authoring.DropRows(_source, new[] { Row(a, 0) }, c, true, "Last"), Is.True);
            Assert.That(_source.Definitions, Is.EqualTo(new[] { b, c, a }));
            Assert.That(a.Category, Is.EqualTo("Last"));
            int group = Undo.GetCurrentGroup();
            EditorUtility.ClearDirty(_source);
            Assert.That(Authoring.DropRows(_source, new[] { Row(a, 2) }, c, true, "Last"), Is.False);
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(group));
            Assert.That(EditorUtility.IsDirty(_source), Is.False);
            AssertUndoRedo(before);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void KnownEntryEdits_KeepLinkTextOnlyNamingAndExtrasInOneUndo(bool character)
        {
            var objectEntry = new ConvaiActionObjectDefinition { Name = "", TextOnly = true, Aliases = new List<string> { "old" } };
            var characterEntry = new ConvaiActionCharacterDefinition { Name = "", TextOnly = true, Aliases = new List<string> { "old" } };
            _source.SetObjects(new[] { objectEntry });
            _source.SetCharacters(new[] { characterEntry });
            var entry = character ? new Authoring.KnownEntryHandle(characterEntry) : new Authoring.KnownEntryHandle(objectEntry);
            var reference = Create("Linked name");
            string before = Snapshot();
            bool beforeDirty = false;
            EditorUtility.ClearDirty(_source);
            Authoring.AssignEntryReference(_source, entry, reference, () =>
            {
                Assert.That(entry.Reference, Is.SameAs(reference));
                Assert.That(entry.TextOnly, Is.False);
                Assert.That(entry.Name, Is.EqualTo("Linked name"));
                Assert.That(EditorUtility.IsDirty(_source), Is.False);
                beforeDirty = true;
            });
            Assert.That(beforeDirty, Is.True);
            Authoring.SetKnownEntryDescription(_source, entry, "description");
            Authoring.SetKnownEntryName(_source, entry, "Authored name");
            Authoring.AssignEntryReference(_source, entry, reference);
            Assert.That(entry.Name, Is.EqualTo("Authored name"));
            Assert.That(Authoring.UseObjectNameForEntry(_source, entry), Is.True);
            Assert.That(entry.Name, Is.EqualTo(reference.name));
            Authoring.SetKnownEntryInteractionPoint(_source, entry, reference.transform);
            Authoring.AddKnownEntryAlias(_source, entry, entry.Aliases);
            Authoring.SetKnownEntryAlias(_source, entry, entry.Aliases, 1, "new");
            Authoring.RemoveKnownEntryAlias(_source, entry, entry.Aliases, 0);
            Assert.That(entry.Aliases, Is.EqualTo(new[] { "new" }));
            Assert.That(entry.Description, Is.EqualTo("description"));
            Assert.That(entry.InteractionPoint, Is.SameAs(reference.transform));
            Authoring.SetEntryTextOnly(_source, entry, true);
            Assert.That(entry.Reference, Is.Null);
            Assert.That(entry.TextOnly, Is.True);
            Assert.That(Authoring.UseObjectNameForEntry(_source, entry), Is.False);
            Undo.FlushUndoRecordObjects();
            Assert.That(Undo.GetCurrentGroupName(), Is.EqualTo(character ? "Edit Known Character" : "Edit Known Object"));
            AssertUndoRedo(before);
        }

        [TestCase(ConvaiActionTargetKind.Object, Authoring.KnownTargetOrigin.Window)]
        [TestCase(ConvaiActionTargetKind.Character, Authoring.KnownTargetOrigin.Window)]
        [TestCase(ConvaiActionTargetKind.Object, Authoring.KnownTargetOrigin.SetupReport)]
        [TestCase(ConvaiActionTargetKind.Character, Authoring.KnownTargetOrigin.SetupReport)]
        public void TargetEntries_KeepEachSurfacesMetadataPolicy(ConvaiActionTargetKind kind, Authoring.KnownTargetOrigin origin)
        {
            var target = Target("Source target", kind);
            target.Aliases = new List<string> { "not copied" };
            target.Description = "Object description";
            target.Bio = "Character bio";
            target.InteractionPoint = Create("Approach").transform;
            string before = Snapshot();
            Assert.That(Authoring.AddKnownEntryFromTarget(_source, target, origin), Is.True);
            var entry = kind == ConvaiActionTargetKind.Character
                ? new Authoring.KnownEntryHandle(_source.Characters.Single())
                : new Authoring.KnownEntryHandle(_source.Objects.Single());
            Assert.That(entry.Name, Is.EqualTo(target.TargetName));
            Assert.That(entry.Description, Is.EqualTo(kind == ConvaiActionTargetKind.Character ? "Character bio" : "Object description"));
            Assert.That(entry.Reference, Is.SameAs(target.gameObject));
            Assert.That(entry.InteractionPoint, Is.EqualTo(origin == Authoring.KnownTargetOrigin.Window ? target.InteractionPoint : null));
            Assert.That(entry.Aliases, Is.Empty);
            AssertUndoRedo(before);
        }

        [Test]
        public void ScannedTargets_FilterStatusAndDeduplicateNamesSeparatelyForEachKind()
        {
            var first = Target("  Lamp  ", ConvaiActionTargetKind.Object);
            var duplicate = Target("lamp", ConvaiActionTargetKind.Object);
            var person = Target("lamp", ConvaiActionTargetKind.Character);
            var known = Target("Known", ConvaiActionTargetKind.Object);
            var blank = Target(" ", ConvaiActionTargetKind.Object);
            _source.SetObjects(new[] { new ConvaiActionObjectDefinition { Name = "lamp" } });
            string before = Snapshot();
            var notifications = new List<ConvaiActionTargetKind>();
            Assert.That(Authoring.AddScannedTargets(_source, new[]
            {
                (first, ConvaiSceneKnowledgeScanStatus.NotKnown),
                (duplicate, ConvaiSceneKnowledgeScanStatus.NotKnown),
                (person, ConvaiSceneKnowledgeScanStatus.NotKnown),
                (known, ConvaiSceneKnowledgeScanStatus.RegistersAutomatically),
                (blank, ConvaiSceneKnowledgeScanStatus.NotKnown)
            }, notifications.Add), Is.True);
            Assert.That(_source.Objects.Count, Is.EqualTo(2), "Only the provided scan status decides eligibility; existing-list deduplication is not added.");
            Assert.That(_source.Objects[1].Name, Is.EqualTo(first.TargetName));
            Assert.That(_source.Objects[1].GameObjectReference, Is.SameAs(first.gameObject));
            Assert.That(_source.Characters.Single().GameObjectReference, Is.SameAs(person.gameObject));
            Assert.That(notifications, Is.EqualTo(new[] { ConvaiActionTargetKind.Object, ConvaiActionTargetKind.Character }));
            Undo.FlushUndoRecordObjects();
            Assert.That(Undo.GetCurrentGroupName(), Is.EqualTo("Add Scanned Targets"));
            AssertUndoRedo(before);
        }

        [Test]
        public void KnownListsAndDrops_KeepDestinationKindDefaultsAndInvalidIndexNoOps()
        {
            var target = Target("Target metadata name", ConvaiActionTargetKind.Character);
            target.gameObject.name = "Dropped object name";
            target.Description = "Not copied from a drop";
            Authoring.AddKnownObject(_source);
            Authoring.AddKnownCharacter(_source);
            Assert.That(_source.Objects.Single().Name, Is.Empty);
            Assert.That(_source.Characters.Single().Bio, Is.Empty);
            Authoring.AddDescribedEntryFromDrop(_source, target.gameObject);
            Authoring.AddKnownCharacterFromDrop(_source, target.gameObject);
            Assert.That(_source.Objects[1].Name, Is.EqualTo(target.gameObject.name));
            Assert.That(_source.Objects[1].Description, Is.Empty);
            Assert.That(_source.Objects[1].GameObjectReference, Is.SameAs(target.gameObject));
            Assert.That(_source.Characters[1].Bio, Is.Empty);
            Authoring.MoveKnownObject(_source, 1, -1);
            Authoring.MoveKnownCharacter(_source, 1, -1);
            Assert.That(_source.Objects[0].Name, Is.EqualTo(target.gameObject.name));
            Assert.That(_source.Characters[0].Name, Is.EqualTo(target.gameObject.name));
            Authoring.RemoveKnownObject(_source, 1);
            Authoring.RemoveKnownCharacter(_source, 1);
            Assert.That(_source.Objects.Count, Is.EqualTo(1));
            Assert.That(_source.Characters.Count, Is.EqualTo(1));
            string before = Snapshot();
            Assert.That(Authoring.MoveKnownObject(_source, 0, -1), Is.False);
            Assert.That(Authoring.MoveKnownCharacter(_source, 99, -1), Is.False);
            Assert.That(Authoring.RemoveKnownObject(_source, 99), Is.False);
            Assert.That(Authoring.RemoveKnownCharacter(_source, -1), Is.False);
            Assert.That(Snapshot(), Is.EqualTo(before));
            Authoring.EnsureTargetComponent(target.gameObject);
            Assert.That(target.gameObject.GetComponents<ConvaiActionTarget>(), Has.Length.EqualTo(1));
        }

        [TestCase(ConvaiActionsImportCollisionMode.Skip, "Original", 1)]
        [TestCase(ConvaiActionsImportCollisionMode.Overwrite, "Imported", 1)]
        [TestCase(ConvaiActionsImportCollisionMode.Rename, "Original", 2)]
        public void Import_KeepsCollisionPolicyAndMergesKnowledgeAsOneUndo(ConvaiActionsImportCollisionMode collision, string description, int count)
        {
            _source.SetDefinitions(new[] { new ConvaiActionDefinition { ActionName = "Wave", Description = "Original" } });
            var document = new ConvaiActionsTransferModel.ExportDocument
            {
                Actions = new List<ConvaiActionDefinitionDto> { new() { Name = "Wave", Description = "Imported" } },
                Objects = new List<ConvaiActionsTransferModel.KnownObjectDto> { new() { Name = "Lamp", Description = "A light" } },
                Characters = new List<ConvaiActionsTransferModel.KnownCharacterDto> { new() { Name = "Guide", Bio = "A guide" } },
                InitialAttentionObject = "Lamp"
            };
            string before = Snapshot();
            int attentionChanges = 0;
            var result = Authoring.ImportActions(_source, document, collision, () => attentionChanges++);
            Assert.That(_source.Definitions.Count, Is.EqualTo(count));
            Assert.That(_source.Definitions[0].Description, Is.EqualTo(description));
            Assert.That(result.ObjectsAdded, Is.EqualTo(1));
            Assert.That(result.CharactersAdded, Is.EqualTo(1));
            Assert.That(_source.InitialAttentionObject, Is.EqualTo("Lamp"));
            Assert.That(attentionChanges, Is.EqualTo(1));
            Undo.FlushUndoRecordObjects();
            Assert.That(Undo.GetCurrentGroupName(), Is.EqualTo("Import Actions"));
            AssertUndoRedo(before);
            Authoring.WriteInitialAttention(_source, "Guide");
            Authoring.ImportActions(_source, document, collision, () => attentionChanges++);
            Assert.That(_source.InitialAttentionObject, Is.EqualTo("Guide"));
            Assert.That(attentionChanges, Is.EqualTo(1));
        }

        [Test]
        public void TemplateReapplication_PreservesWiringTuningAndUnknownDefinitions()
        {
            var executor = _source.gameObject.AddComponent<ConvaiUnityEventActionExecutor>();
            var existing = new ConvaiActionDefinition
            {
                ActionName = "Wave", Description = "Old", Executor = executor, TimeoutSeconds = 8,
                FailurePolicyOverride = ConvaiActionFailurePolicyOverride.ContinueBatch,
                WaitForBotSpeech = true, DelayAfterBotSpeechSeconds = 3
            };
            var unknown = new ConvaiActionDefinition { ActionName = "Custom", Description = "Keep" };
            _source.SetDefinitions(new[] { existing, unknown });
            string before = Snapshot();
            var provider = new Presets(new ConvaiActionDefinition { ActionName = "wave", Description = "Updated", TimeoutSeconds = 2 });
            Assert.That(Authoring.ApplyLivePresetTemplates(_source, provider), Is.True);
            Assert.That(_source.Definitions.Select(d => d.ActionName), Is.EqualTo(new[] { "wave", "Custom" }));
            var changed = _source.Definitions[0];
            Assert.That(changed.Description, Is.EqualTo("Updated"));
            Assert.That(changed.Executor, Is.SameAs(executor));
            Assert.That(changed.TimeoutSeconds, Is.EqualTo(8));
            Assert.That(changed.FailurePolicyOverride, Is.EqualTo(ConvaiActionFailurePolicyOverride.ContinueBatch));
            Assert.That(changed.WaitForBotSpeech, Is.True);
            Assert.That(changed.DelayAfterBotSpeechSeconds, Is.EqualTo(3));
            Assert.That(_source.Definitions[1], Is.Not.SameAs(unknown));
            Assert.That(_source.Definitions[1].Description, Is.EqualTo("Keep"));
            Undo.FlushUndoRecordObjects();
            Assert.That(Undo.GetCurrentGroupName(), Is.EqualTo("Apply Test Action Templates"));
            AssertUndoRedo(before);
        }

        [Test]
        public void ArchetypeFailure_RollsBackAndKeepsTheExistingDefinition()
        {
            var existing = new ConvaiActionDefinition { ActionName = "Keep" };
            _source.SetDefinitions(new[] { existing });
            string before = Snapshot();
            // Light is a valid component but not a MonoBehaviour executor. Creation succeeds,
            // then the authoring operation must undo that real addition when binding fails.
            var entry = new ConvaiActionArchetypeCatalogEntry(typeof(Light), new ConvaiActionArchetypeAttribute("Invalid executor"));
            LogAssert.Expect(LogType.Error, "[Convai Actions] The action was not added: Could not add Light.");
            Assert.That(Authoring.AddArchetypeAction(_source, entry), Is.Null);
            Assert.That(_source.GetComponent<Light>(), Is.Null, "Rollback must remove the component already created.");
            Assert.That(Snapshot(), Is.EqualTo(before));
        }

        [Test]
        public void ToolConfiguration_UpsertsInOrderAndPreservesUnspecifiedFields()
        {
            var executor = _source.gameObject.AddComponent<ConvaiUnityEventActionExecutor>();
            var definition = new ConvaiActionDefinition
            {
                ActionName = "Wave", Enabled = false, Category = "Authored",
                Executor = executor, FailurePolicyOverride = ConvaiActionFailurePolicyOverride.ContinueBatch,
                AnswerDelivery = ConvaiActionAnswerDelivery.TellThePlayer
            };
            var known = new ConvaiActionObjectDefinition { Name = "Lamp", Aliases = new List<string> { "light" }, TextOnly = true };
            _source.SetDefinitions(new[] { definition });
            _source.SetObjects(new[] { known });
            var target = Create("New target");
            var observed = new List<string>();
            var configured = Authoring.ConfigureActions(_source.gameObject, _source, null,
                new[] { new ConvaiActionDefinitionDto { Name = " wave ", Description = "Updated", TimeoutSeconds = -5, DelayAfterBotSpeechSeconds = -2 } },
                () =>
                {
                    Assert.That(definition.Description, Is.EqualTo("Updated"));
                    observed.Add("objects");
                    return new[] { (" lamp ", "new description", 1L) };
                },
                () => { Assert.That(known.GameObjectReference, Is.SameAs(target)); observed.Add("characters"); return new[] { ("Guide", "bio", 2L) }; },
                () => { Assert.That(_source.Characters.Count, Is.EqualTo(1)); observed.Add("attention"); return " Lamp "; },
                id => { observed.Add("resolve " + id); return target; });
            Assert.That(configured, Is.SameAs(_source));
            Assert.That(_source.GetComponent<ConvaiActionDispatcher>(), Is.Not.Null);
            Assert.That(_source.Definitions.Single(), Is.SameAs(definition));
            Assert.That(definition.ActionName, Is.EqualTo("wave"));
            Assert.That(definition.Enabled, Is.False);
            Assert.That(definition.Category, Is.EqualTo("Authored"));
            Assert.That(definition.Executor, Is.SameAs(executor));
            Assert.That(definition.FailurePolicyOverride, Is.EqualTo(ConvaiActionFailurePolicyOverride.ContinueBatch));
            Assert.That(definition.AnswerDelivery, Is.EqualTo(ConvaiActionAnswerDelivery.TellThePlayer));
            Assert.That(definition.TimeoutSeconds, Is.Zero);
            Assert.That(definition.DelayAfterBotSpeechSeconds, Is.Zero);
            Assert.That(_source.Objects.Single(), Is.SameAs(known));
            Assert.That(known.Aliases, Is.EqualTo(new[] { "light" }));
            Assert.That(known.TextOnly, Is.True);
            Assert.That(known.Name, Is.EqualTo("lamp"));
            Assert.That(_source.InitialAttentionObject, Is.EqualTo("Lamp"));
            Assert.That(observed, Is.EqualTo(new[] { "objects", "resolve 1", "characters", "resolve 2", "attention" }));
        }

        [Test]
        public void AcceptedCategories_SkipBlankSuggestionsAndKeepOneUndoGroup()
        {
            var first = new ConvaiActionDefinition { ActionName = "Wave", Category = "Old" };
            var second = new ConvaiActionDefinition { ActionName = "Nod", Category = "Keep" };
            _source.SetDefinitions(new[] { first, second });
            var accepted = new ConvaiActionsGrouping.CategorySuggestion(" New ");
            accepted.Rows.Add(Row(first, 0));
            var blank = new ConvaiActionsGrouping.CategorySuggestion(" ");
            blank.Rows.Add(Row(second, 1));
            string before = Snapshot();
            Authoring.ApplyCategorySuggestions(_source, new List<ConvaiActionsGrouping.CategorySuggestion> { accepted, blank });
            Assert.That(first.Category, Is.EqualTo("New"));
            Assert.That(second.Category, Is.EqualTo("Keep"));
            Assert.That(Undo.GetCurrentGroupName(), Is.EqualTo("File Actions Under Categories"));
            AssertUndoRedo(before);
        }

        [Test]
        public void SettingsWrites_KeepSerializedCommitClampingAndUndo()
        {
            var host = Create("Settings host");
            var character = host.AddComponent<ConvaiCharacter>();
            Authoring.EnableActions(character);
            Assert.That(host.GetComponent<ConvaiActionConfigSource>(), Is.Not.Null);
            Authoring.AddDispatcherComponent(character);
            var dispatcher = host.GetComponent<ConvaiActionDispatcher>();
            Assert.That(dispatcher, Is.Not.Null);
            Undo.ClearAll();
            string before = EditorJsonUtility.ToJson(dispatcher);
            using (var serialized = new SerializedObject(dispatcher))
            {
                var property = serialized.FindProperty("_defaultStepTimeoutSeconds");
                property.floatValue = -2;
                Authoring.ClampNonnegativeSetting(property);
                Assert.That(property.floatValue, Is.Zero);
                Assert.That(EditorJsonUtility.ToJson(dispatcher), Is.EqualTo(before), "Drawing edits the serialized buffer before committing.");
                Authoring.CommitSettings(serialized);
            }
            using (var serialized = new SerializedObject(dispatcher))
                Assert.That(serialized.FindProperty("_defaultStepTimeoutSeconds").floatValue, Is.Zero);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(EditorJsonUtility.ToJson(dispatcher), Is.EqualTo(before));
            var targetHost = Create("Target host");
            Authoring.EnsureTargetComponent(targetHost);
            Authoring.EnsureTargetComponent(targetHost);
            Assert.That(targetHost.GetComponents<ConvaiActionTarget>(), Has.Length.EqualTo(1));
        }

        [Test]
        public void DroppingAnExistingAsset_CreatesTextOnlyEntriesWithoutChangingTheAsset()
        {
            string path = Convai.Editor.ConvaiSdkLocation.AssetRoot + "Prefabs/TranscriptUI/TranscriptUI_Chat.prefab";
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.That(asset, Is.Not.Null);
            string before = EditorJsonUtility.ToJson(asset);
            bool wasDirty = EditorUtility.IsDirty(asset);
            Authoring.AddDescribedEntryFromDrop(_source, asset);
            Authoring.AddKnownCharacterFromDrop(_source, asset);
            Assert.That(_source.Objects.Single().TextOnly, Is.True);
            Assert.That(_source.Objects.Single().GameObjectReference, Is.Null);
            Assert.That(_source.Objects.Single().Name, Is.EqualTo(asset.name));
            Assert.That(_source.Characters.Single().TextOnly, Is.True);
            Assert.That(_source.Characters.Single().GameObjectReference, Is.Null);
            Assert.That(EditorJsonUtility.ToJson(asset), Is.EqualTo(before));
            Assert.That(EditorUtility.IsDirty(asset), Is.EqualTo(wasDirty));
        }

        [Test]
        public void InitialAttention_KeepsWhitespaceInTheSerializedWriteAndCanBeUndone()
        {
            string before = Snapshot();
            Assert.That(Authoring.WriteInitialAttention(_source, "  Lamp  "), Is.True);
            Assert.That(_source.InitialAttentionObject, Is.EqualTo("  Lamp  "));
            AssertUndoRedo(before);
        }

        [Test]
        public void ArchetypeAddition_ReusesAChildBehaviorAndUndoKeepsThatBehavior()
        {
            var child = Create("Existing behavior");
            child.transform.SetParent(_source.transform);
            var executor = child.AddComponent<ConvaiUnityEventActionExecutor>();
            var entry = ConvaiActionArchetypeCatalog.FindByExecutorType(typeof(ConvaiUnityEventActionExecutor));
            Assert.That(entry, Is.Not.Null);
            string before = Snapshot();
            var definition = Authoring.AddArchetypeAction(_source, entry);
            Assert.That(definition.Executor, Is.SameAs(executor));
            Assert.That(_source.GetComponentsInChildren<ConvaiUnityEventActionExecutor>(true), Has.Length.EqualTo(1));
            AssertUndoRedo(before);
            Assert.That(child.GetComponent<ConvaiUnityEventActionExecutor>(), Is.SameAs(executor));
        }

        [Test]
        public void ToolConfiguration_CreatesMissingComponentsAndAPlaceholderInsideTheCallersUndoGroup()
        {
            var host = Create("Unconfigured host");
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Configure Convai Actions");
            var source = Authoring.ConfigureActions(host, null, null,
                new[] { new ConvaiActionDefinitionDto { Name = "New action", Enabled = false, Category = " Group " } },
                () => null, () => null, () => null, _ => throw new AssertionException("No ID was supplied."));
            Assert.That(source, Is.SameAs(host.GetComponent<ConvaiActionConfigSource>()));
            Assert.That(host.GetComponent<ConvaiActionDispatcher>(), Is.Not.Null);
            Assert.That(source.Definitions.Single().Executor, Is.TypeOf<ConvaiUnityEventActionExecutor>());
            Assert.That(source.Definitions.Single().Enabled, Is.False);
            Assert.That(source.Definitions.Single().Category, Is.EqualTo("Group"));
            Assert.That(source.InitialAttentionObject, Is.Empty);
            Assert.That(Undo.GetCurrentGroup(), Is.EqualTo(group));
            Undo.FlushUndoRecordObjects();
            Undo.CollapseUndoOperations(group);
            Undo.PerformUndo();
            Assert.That(host.GetComponent<ConvaiActionConfigSource>(), Is.Null);
            Assert.That(host.GetComponent<ConvaiActionDispatcher>(), Is.Null);
            Assert.That(host.GetComponent<ConvaiUnityEventActionExecutor>(), Is.Null);
        }

        private GameObject Create(string name)
        {
            var result = new GameObject(name);
            _objects.Add(result);
            return result;
        }

        private ConvaiActionTarget Target(string name, ConvaiActionTargetKind kind)
        {
            var target = Create(name).AddComponent<ConvaiActionTarget>();
            target.TargetName = name;
            target.Kind = kind;
            return target;
        }

        private static ConvaiActionRow Row(ConvaiActionDefinition definition, int index) =>
            new(definition, ConvaiActionRowStatus.Ready, index, definition.ActionName);

        // This Editor writes instanceID:0 in EditorJsonUtility for live references. Include the
        // SDK's version-compatible IDs so a lost executor/target link cannot pass the snapshot check.
        private string Snapshot() => EditorJsonUtility.ToJson(_source) +
            "|executors:" + string.Join(",", _source.Definitions.Select(d => ConvaiObjectId.Of(d?.Executor))) +
            "|objects:" + string.Join(",", _source.Objects.Select(e => $"{ConvaiObjectId.Of(e?.GameObjectReference)}/{ConvaiObjectId.Of(e?.InteractionPoint)}")) +
            "|characters:" + string.Join(",", _source.Characters.Select(e => $"{ConvaiObjectId.Of(e?.GameObjectReference)}/{ConvaiObjectId.Of(e?.InteractionPoint)}"));

        private void AssertUndoRedo(string before)
        {
            string after = Snapshot();
            Assert.That(after, Is.Not.EqualTo(before), "The scenario must actually change authored data.");
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(Snapshot(), Is.EqualTo(before), "One Undo restores every serialized field.");
            Undo.PerformRedo();
            Assert.That(Snapshot(), Is.EqualTo(after), "One Redo restores the complete authored result.");
        }

        private sealed class Presets : IConvaiActionDebugPresetProvider
        {
            private readonly ConvaiActionDefinition[] _templates;
            internal Presets(params ConvaiActionDefinition[] templates) => _templates = templates;
            public string DisplayName => "Test";
            public IReadOnlyList<ConvaiActionDefinition> BuildTemplates() => _templates;
        }
    }
}
