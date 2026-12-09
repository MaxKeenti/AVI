using System;
using System.Collections.Generic;
using Convai.Domain.Logging;
using Convai.Domain.Types;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Logging;
using Convai.Shared.Actions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Convai.Editor.Actions
{
    /// <summary>Edits authored Actions data with the existing operation-specific Undo and persistence rules.</summary>
    internal static partial class ConvaiActionsAuthoring
    {
        /// <summary>
        ///     One Known entry, whichever of the two kinds it is. A struct so that reading an entry's
        ///     link state through a shared code path costs no allocation per row per repaint.
        /// </summary>
        internal readonly struct KnownEntryHandle
        {
            private readonly ConvaiActionObjectDefinition _object;
            private readonly ConvaiActionCharacterDefinition _character;

            internal KnownEntryHandle(ConvaiActionObjectDefinition entry)
            {
                _object = entry;
                _character = null;
            }

            internal KnownEntryHandle(ConvaiActionCharacterDefinition entry)
            {
                _object = null;
                _character = entry;
            }

            internal ConvaiActionTargetKind Kind =>
                _object != null ? ConvaiActionTargetKind.Object : ConvaiActionTargetKind.Character;

            internal string UndoLabel => _object != null ? "Edit Known Object" : "Edit Known Character";

            internal string Name
            {
                get => _object != null ? _object.Name : _character?.Name;
                set
                {
                    if (_object != null) _object.Name = value;
                    else if (_character != null) _character.Name = value;
                }
            }

            internal string Description
            {
                get => _object != null ? _object.Description : _character?.Bio;
                set
                {
                    if (_object != null) _object.Description = value;
                    else if (_character != null) _character.Bio = value;
                }
            }

            internal ConvaiActionObjectDefinition Object => _object;
            internal ConvaiActionCharacterDefinition Character => _character;

            internal GameObject Reference
            {
                get => _object != null ? _object.GameObjectReference : _character?.GameObjectReference;
                set
                {
                    if (_object != null) _object.GameObjectReference = value;
                    else if (_character != null) _character.GameObjectReference = value;
                }
            }

            internal bool TextOnly
            {
                get => _object != null ? _object.TextOnly : _character?.TextOnly ?? false;
                set
                {
                    if (_object != null) _object.TextOnly = value;
                    else if (_character != null) _character.TextOnly = value;
                }
            }

            internal Transform InteractionPoint
            {
                get => _object != null ? _object.InteractionPoint : _character?.InteractionPoint;
                set
                {
                    if (_object != null) _object.InteractionPoint = value;
                    else if (_character != null) _character.InteractionPoint = value;
                }
            }

            internal List<string> Aliases
            {
                get
                {
                    if (_object != null)
                        return _object.Aliases ??= new List<string>();

                    if (_character != null)
                        return _character.Aliases ??= new List<string>();

                    return null;
                }
            }

            internal ConvaiKnownEntryLinkState Classify(IReadOnlyList<ConvaiActionTarget> sceneTargets) =>
                _object != null
                    ? ConvaiSceneKnowledgeLinkModel.ClassifyObject(_object, sceneTargets)
                    : ConvaiSceneKnowledgeLinkModel.ClassifyCharacter(_character, sceneTargets);
        }


        internal static void SetKnownEntryName(ConvaiActionConfigSource source, KnownEntryHandle entry, string value)
        {
            Undo.RecordObject(source, entry.UndoLabel);
            entry.Name = value;
            MarkDirty(source);
        }

        internal static void SetKnownEntryDescription(ConvaiActionConfigSource source, KnownEntryHandle entry, string value)
        {
            Undo.RecordObject(source, entry.UndoLabel);
            entry.Description = value;
            MarkDirty(source);
        }

        internal static void SetKnownEntryInteractionPoint(ConvaiActionConfigSource source, KnownEntryHandle entry, Transform value)
        {
            Undo.RecordObject(source, entry.UndoLabel);
            entry.InteractionPoint = value;
            MarkDirty(source);
        }

        internal static void SetKnownEntryAlias(ConvaiActionConfigSource source, KnownEntryHandle entry, List<string> aliases, int i, string alias)
        {
            Undo.RecordObject(source, entry.UndoLabel);
            aliases[i] = alias;
            MarkDirty(source);
        }

        internal static void RemoveKnownEntryAlias(ConvaiActionConfigSource source, KnownEntryHandle entry, List<string> aliases, int removeAt)
        {
            Undo.RecordObject(source, entry.UndoLabel);
            aliases.RemoveAt(removeAt);
            MarkDirty(source);
        }

        internal static void AddKnownEntryAlias(ConvaiActionConfigSource source, KnownEntryHandle entry, List<string> aliases)
        {
            Undo.RecordObject(source, entry.UndoLabel);
            aliases?.Add(string.Empty);
            MarkDirty(source);
        }

        internal static void AssignEntryReference(
            ConvaiActionConfigSource source, KnownEntryHandle entry, GameObject reference, Action beforeDirty = null)
        {
            Undo.RecordObject(source, entry.UndoLabel);
            entry.Reference = reference;

            if (reference != null)
            {
                entry.TextOnly = false;
                if (string.IsNullOrWhiteSpace(entry.Name))
                    entry.Name = reference.name;
            }

            beforeDirty?.Invoke();
            MarkDirty(source);
        }

        internal static void SetEntryTextOnly(ConvaiActionConfigSource source, KnownEntryHandle entry, bool textOnly, Action beforeDirty = null)
        {
            Undo.RecordObject(source, entry.UndoLabel);
            entry.TextOnly = textOnly;
            if (textOnly)
                entry.Reference = null;

            beforeDirty?.Invoke();
            MarkDirty(source);
        }

        internal static bool UseObjectNameForEntry(ConvaiActionConfigSource source, KnownEntryHandle entry)
        {
            GameObject reference = entry.Reference;
            if (reference == null)
                return false;

            Undo.RecordObject(source, entry.UndoLabel);
            entry.Name = reference.name;
            MarkDirty(source);
            return true;
        }

        internal static bool AddKnownObject(ConvaiActionConfigSource source)
        {
            Undo.RecordObject(source, "Add Known Object");
            var list = new List<ConvaiActionObjectDefinition>(source.Objects)
            {
                new() { Name = string.Empty, Description = string.Empty }
            };
            source.SetObjects(list);
            MarkDirty(source);
            return true;
        }

        internal static bool AddKnownCharacter(ConvaiActionConfigSource source)
        {
            Undo.RecordObject(source, "Add Known Character");
            var list = new List<ConvaiActionCharacterDefinition>(source.Characters)
            {
                new() { Name = string.Empty, Bio = string.Empty }
            };
            source.SetCharacters(list);
            MarkDirty(source);
            return true;
        }

        internal static bool RemoveKnownObject(ConvaiActionConfigSource source, int index)
        {
            var list = new List<ConvaiActionObjectDefinition>(source.Objects);
            if (index < 0 || index >= list.Count)
                return false;

            Undo.RecordObject(source, "Remove Known Object");
            list.RemoveAt(index);
            source.SetObjects(list);
            MarkDirty(source);
            return true;
        }

        internal static bool RemoveKnownCharacter(ConvaiActionConfigSource source, int index)
        {
            var list = new List<ConvaiActionCharacterDefinition>(source.Characters);
            if (index < 0 || index >= list.Count)
                return false;

            Undo.RecordObject(source, "Remove Known Character");
            list.RemoveAt(index);
            source.SetCharacters(list);
            MarkDirty(source);
            return true;
        }

        internal static bool MoveKnownObject(ConvaiActionConfigSource source, int index, int delta)
        {
            var list = new List<ConvaiActionObjectDefinition>(source.Objects);
            int other = index + delta;
            if (index < 0 || index >= list.Count || other < 0 || other >= list.Count)
                return false;

            Undo.RecordObject(source, "Reorder Known Objects");
            (list[index], list[other]) = (list[other], list[index]);
            source.SetObjects(list);
            MarkDirty(source);
            return true;
        }

        internal static bool MoveKnownCharacter(ConvaiActionConfigSource source, int index, int delta)
        {
            var list = new List<ConvaiActionCharacterDefinition>(source.Characters);
            int other = index + delta;
            if (index < 0 || index >= list.Count || other < 0 || other >= list.Count)
                return false;

            Undo.RecordObject(source, "Reorder Known Characters");
            (list[index], list[other]) = (list[other], list[index]);
            source.SetCharacters(list);
            MarkDirty(source);
            return true;
        }

        internal static bool WriteInitialAttention(ConvaiActionConfigSource source, string value)
        {
            if (source == null)
                return false;

            using (var serialized = new SerializedObject(source))
            {
                SerializedProperty property = serialized.FindProperty("_initialAttentionObject");
                if (property == null)
                    return false;

                property.stringValue = value ?? string.Empty;
                serialized.ApplyModifiedProperties();
            }

            return true;
        }

        internal enum KnownTargetOrigin { Window, SetupReport }

        private static KnownEntryHandle EntryFromTarget(ConvaiActionTarget target, KnownTargetOrigin origin)
        {
            if (target.Kind == ConvaiActionTargetKind.Character)
                return new KnownEntryHandle(new ConvaiActionCharacterDefinition
                {
                    Name = target.TargetName,
                    Bio = target.Bio,
                    GameObjectReference = target.gameObject,
                    InteractionPoint = origin == KnownTargetOrigin.Window ? target.InteractionPoint : null
                });

            return new KnownEntryHandle(new ConvaiActionObjectDefinition
            {
                Name = target.TargetName,
                Description = target.Description,
                GameObjectReference = target.gameObject,
                InteractionPoint = origin == KnownTargetOrigin.Window ? target.InteractionPoint : null
            });
        }

        internal static bool AddKnownEntryFromTarget(ConvaiActionConfigSource source, ConvaiActionTarget target,
            KnownTargetOrigin origin = KnownTargetOrigin.Window, Action beforeDirty = null)
        {
            if (target == null) return false;
            bool character = target.Kind == ConvaiActionTargetKind.Character;
            Undo.RecordObject(source, character ? "Add Known Character" : "Add Known Object");
            if (character)
            {
                var entries = new List<ConvaiActionCharacterDefinition>(source.Characters)
                {
                    EntryFromTarget(target, origin).Character
                };
                source.SetCharacters(entries);
            }
            else
            {
                var entries = new List<ConvaiActionObjectDefinition>(source.Objects)
                {
                    EntryFromTarget(target, origin).Object
                };
                source.SetObjects(entries);
            }

            beforeDirty?.Invoke();
            if (origin == KnownTargetOrigin.SetupReport) EditorUtility.SetDirty(source);
            else MarkDirty(source);
            return true;
        }

        internal static bool AddScannedTargets(ConvaiActionConfigSource source,
            IReadOnlyList<(ConvaiActionTarget Target, ConvaiSceneKnowledgeScanStatus Status)> rows,
            Action<ConvaiActionTargetKind> listChanged = null)
        {
            if (rows == null || rows.Count == 0)
                return false;

            var objects = new List<ConvaiActionObjectDefinition>(source.Objects);
            var characters = new List<ConvaiActionCharacterDefinition>(source.Characters);
            var takenObjectNames = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            var takenCharacterNames = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            int addedObjects = 0;
            int addedCharacters = 0;

            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.Status != ConvaiSceneKnowledgeScanStatus.NotKnown || row.Target == null)
                    continue;

                string name = row.Target.TargetName?.Trim();
                if (string.IsNullOrEmpty(name))
                    continue;

                if (row.Target.Kind == ConvaiActionTargetKind.Character)
                {
                    if (!takenCharacterNames.Add(name))
                        continue;

                    characters.Add(EntryFromTarget(row.Target, KnownTargetOrigin.Window).Character);
                    addedCharacters++;
                }
                else
                {
                    if (!takenObjectNames.Add(name))
                        continue;

                    objects.Add(EntryFromTarget(row.Target, KnownTargetOrigin.Window).Object);
                    addedObjects++;
                }
            }

            if (addedObjects == 0 && addedCharacters == 0)
                return false;

            Undo.RecordObject(source, "Add Scanned Targets");
            if (addedObjects > 0)
            {
                source.SetObjects(objects);
                listChanged?.Invoke(ConvaiActionTargetKind.Object);
            }

            if (addedCharacters > 0)
            {
                source.SetCharacters(characters);
                listChanged?.Invoke(ConvaiActionTargetKind.Character);
            }

            MarkDirty(source);
            return true;
        }

        internal static void AddDescribedEntryFromDrop(ConvaiActionConfigSource source, GameObject gameObject, Action beforeDirty = null)
        {
            bool isSceneObject = !EditorUtility.IsPersistent(gameObject);

            Undo.RecordObject(source, "Add Known Object");
            var objects = new List<ConvaiActionObjectDefinition>(source.Objects)
            {
                new()
                {
                    Name = gameObject.name,
                    Description = string.Empty,
                    GameObjectReference = isSceneObject ? gameObject : null,
                    TextOnly = !isSceneObject
                }
            };
            source.SetObjects(objects);
            beforeDirty?.Invoke();
            MarkDirty(source);
        }

        internal static void AddKnownCharacterFromDrop(ConvaiActionConfigSource source, GameObject gameObject, Action beforeDirty = null)
        {
            bool isSceneObject = !EditorUtility.IsPersistent(gameObject);

            Undo.RecordObject(source, "Add Known Character");
            var characters = new List<ConvaiActionCharacterDefinition>(source.Characters)
            {
                new()
                {
                    Name = gameObject.name,
                    Bio = string.Empty,
                    GameObjectReference = isSceneObject ? gameObject : null,
                    TextOnly = !isSceneObject
                }
            };
            source.SetCharacters(characters);
            beforeDirty?.Invoke();
            MarkDirty(source);
        }

        internal static void EnsureTargetComponent(GameObject gameObject)
        {
            if (!gameObject.TryGetComponent<ConvaiActionTarget>(out _))
                Undo.AddComponent<ConvaiActionTarget>(gameObject);
        }
    }
}
