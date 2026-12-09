using System;
using System.Collections.Generic;
using Convai.Domain.Types;
using Convai.Runtime.Actions;
using Convai.Shared.Actions;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;

namespace Convai.Editor.Actions
{
    /// <summary>How an imported action whose name collides with an existing inline action is treated.</summary>
    internal enum ConvaiActionsImportCollisionMode
    {
        /// <summary>The colliding imported action is dropped; the existing one stays untouched.</summary>
        Skip = 0,

        /// <summary>The existing inline action is replaced in place by the imported one.</summary>
        Overwrite = 1,

        /// <summary>The imported action is added under a collision-safe " Copy"-suffixed name.</summary>
        Rename = 2
    }

    /// <summary>
    ///     The one editor schema for an action definition, shared by the Actions Editor's JSON
    ///     Export/Import and the MCP <c>ConfigureActions</c> tool. The two differ only in how the
    ///     behavior is bound: a file carries the behavior's type name
    ///     (<see cref="BehaviorTypeHint" />), MCP carries an editor-session component instance ID
    ///     (<see cref="ExecutorInstanceId" />), which is meaningless in a file and never exported.
    ///     The nullable settings mean "leave the authored value unchanged" to MCP; an import treats
    ///     them as the definition defaults.
    /// </summary>
    internal sealed class ConvaiActionDefinitionDto
    {
        [JsonProperty("name")]
        [ConvaiMcpParameter(Required = true)]
        public string Name { get; set; } = string.Empty;

        [JsonProperty("description")]
        public string Description { get; set; } = string.Empty;

        [JsonProperty("parameters", NullValueHandling = NullValueHandling.Ignore)]
        public List<ConvaiActionParameterDto> Parameters { get; set; }

        [JsonProperty("targetRequirement")]
        [JsonConverter(typeof(StringEnumConverter))]
        public ConvaiActionTargetRequirement TargetRequirement { get; set; }

        /// <summary>MCP only: the scene component that runs the action. Zero means none.</summary>
        [JsonProperty("executorInstanceId", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public long ExecutorInstanceId { get; set; }

        /// <summary>Transfer only: the full (or short) type name of the action's behavior.</summary>
        [JsonProperty("behaviorTypeHint", NullValueHandling = NullValueHandling.Ignore)]
        [ConvaiMcpParameter(Excluded = true)]
        public string BehaviorTypeHint { get; set; }

        [JsonProperty("timeoutSeconds")]
        [ConvaiMcpParameter(Minimum = 0)]
        public float TimeoutSeconds { get; set; }

        [JsonProperty("failurePolicy")]
        [JsonConverter(typeof(StringEnumConverter))]
        public ConvaiActionFailurePolicyOverride? FailurePolicy { get; set; }

        [JsonProperty("waitForBotSpeech")]
        public bool WaitForBotSpeech { get; set; }

        [JsonProperty("delayAfterBotSpeechSeconds")]
        [ConvaiMcpParameter(Minimum = 0)]
        public float DelayAfterBotSpeechSeconds { get; set; }

        [JsonProperty("enabled")]
        public bool? Enabled { get; set; }

        /// <summary>
        ///     Authoring category, omitted from an export when the action is uncategorized so a
        ///     project that never uses categories exports exactly the file it used to.
        /// </summary>
        [JsonProperty("category", NullValueHandling = NullValueHandling.Ignore)]
        public string Category { get; set; }

        /// <summary>Omitted from an export when the action uses the character setting.</summary>
        [JsonProperty("answerDelivery", NullValueHandling = NullValueHandling.Ignore)]
        [JsonConverter(typeof(StringEnumConverter))]
        public ConvaiActionAnswerDelivery? AnswerDelivery { get; set; }
    }

    /// <summary>One action parameter in <see cref="ConvaiActionDefinitionDto" />.</summary>
    internal sealed class ConvaiActionParameterDto
    {
        [JsonProperty("name")]
        [ConvaiMcpParameter(Required = true)]
        public string Name { get; set; } = string.Empty;

        [JsonProperty("description")]
        public string Description { get; set; } = string.Empty;

        [JsonProperty("type")]
        [JsonConverter(typeof(StringEnumConverter))]
        public ConvaiActionParameterType Type { get; set; } = ConvaiActionParameterType.Auto;

        [JsonProperty("connector", NullValueHandling = NullValueHandling.Ignore)]
        public string Connector { get; set; }

        [JsonProperty("choices", NullValueHandling = NullValueHandling.Ignore)]
        public List<string> Choices { get; set; }
    }

    /// <summary>
    ///     JSON transfer document and merge logic for the Actions Editor's Export/Import. Pure data
    ///     and list logic with no <c>UnityEditor</c> dependency, so round-trips are unit-testable.
    /// </summary>
    internal static class ConvaiActionsTransferModel
    {
        /// <summary>Current schema version written into every export.</summary>
        internal const int CurrentSchemaVersion = 1;

        #region DTOs

        /// <summary>Root of one exported file.</summary>
        internal sealed class ExportDocument
        {
            [JsonProperty("schemaVersion")]
            public int SchemaVersion { get; set; } = CurrentSchemaVersion;

            // No initializer on purpose: a missing "actions" key must deserialize as null so
            // TryParse can reject files that are not Actions exports.
            [JsonProperty("actions")]
            public List<ConvaiActionDefinitionDto> Actions { get; set; }

            [JsonProperty("objects", NullValueHandling = NullValueHandling.Ignore)]
            public List<KnownObjectDto> Objects { get; set; }

            [JsonProperty("characters", NullValueHandling = NullValueHandling.Ignore)]
            public List<KnownCharacterDto> Characters { get; set; }

            [JsonProperty("initialAttentionObject", NullValueHandling = NullValueHandling.Ignore)]
            public string InitialAttentionObject { get; set; }
        }

        /// <summary>One exported Known Object entry (name + description only — no scene references).</summary>
        internal sealed class KnownObjectDto
        {
            [JsonProperty("name")]
            public string Name { get; set; } = string.Empty;

            [JsonProperty("description")]
            public string Description { get; set; } = string.Empty;
        }

        /// <summary>One exported Known Character entry.</summary>
        internal sealed class KnownCharacterDto
        {
            [JsonProperty("name")]
            public string Name { get; set; } = string.Empty;

            [JsonProperty("bio")]
            public string Bio { get; set; } = string.Empty;
        }

        #endregion

        #region Export

        /// <summary>
        ///     Builds the export document from a character's inline definitions and (optionally) its
        ///     authored scene knowledge. Scene behaviors are carried as their type's full name, never
        ///     as scene references.
        /// </summary>
        internal static ExportDocument BuildDocument(
            IReadOnlyList<ConvaiActionDefinition> inlineDefinitions,
            bool includeSceneKnowledge,
            IReadOnlyList<ConvaiActionObjectDefinition> objects,
            IReadOnlyList<ConvaiActionCharacterDefinition> characters,
            string initialAttentionObject)
        {
            var document = new ExportDocument { Actions = new List<ConvaiActionDefinitionDto>() };
            if (inlineDefinitions != null)
            {
                for (int i = 0; i < inlineDefinitions.Count; i++)
                {
                    ConvaiActionDefinitionDto dto = ToDto(inlineDefinitions[i]);
                    if (dto != null)
                        document.Actions.Add(dto);
                }
            }

            if (!includeSceneKnowledge)
                return document;

            document.Objects = new List<KnownObjectDto>();
            if (objects != null)
            {
                for (int i = 0; i < objects.Count; i++)
                {
                    ConvaiActionObjectDefinition entry = objects[i];
                    if (entry == null || string.IsNullOrWhiteSpace(entry.Name))
                        continue;

                    document.Objects.Add(new KnownObjectDto
                    {
                        Name = entry.Name.Trim(),
                        Description = entry.Description ?? string.Empty
                    });
                }
            }

            document.Characters = new List<KnownCharacterDto>();
            if (characters != null)
            {
                for (int i = 0; i < characters.Count; i++)
                {
                    ConvaiActionCharacterDefinition entry = characters[i];
                    if (entry == null || string.IsNullOrWhiteSpace(entry.Name))
                        continue;

                    document.Characters.Add(new KnownCharacterDto
                    {
                        Name = entry.Name.Trim(),
                        Bio = entry.Bio ?? string.Empty
                    });
                }
            }

            if (!string.IsNullOrWhiteSpace(initialAttentionObject))
                document.InitialAttentionObject = initialAttentionObject.Trim();

            return document;
        }

        /// <summary>Maps one definition to its DTO (null definition → null).</summary>
        internal static ConvaiActionDefinitionDto ToDto(ConvaiActionDefinition definition)
        {
            if (definition == null)
                return null;

            var dto = new ConvaiActionDefinitionDto
            {
                Name = definition.ActionName ?? string.Empty,
                Description = definition.Description ?? string.Empty,
                TargetRequirement = definition.TargetRequirement,
                BehaviorTypeHint = definition.Executor != null ? definition.Executor.GetType().FullName : null,
                TimeoutSeconds = definition.TimeoutSeconds,
                FailurePolicy = definition.FailurePolicyOverride,
                WaitForBotSpeech = definition.WaitForBotSpeech,
                DelayAfterBotSpeechSeconds = definition.DelayAfterBotSpeechSeconds,
                Enabled = definition.Enabled,
                Category = string.IsNullOrEmpty(definition.Category) ? null : definition.Category,
                AnswerDelivery = definition.AnswerDelivery == ConvaiActionAnswerDelivery.UseCharacterSetting
                    ? null
                    : definition.AnswerDelivery
            };

            if (definition.Parameters != null && definition.Parameters.Count > 0)
            {
                dto.Parameters = new List<ConvaiActionParameterDto>(definition.Parameters.Count);
                for (int i = 0; i < definition.Parameters.Count; i++)
                {
                    ConvaiActionParameterDefinition parameter = definition.Parameters[i];
                    if (parameter == null)
                        continue;

                    dto.Parameters.Add(new ConvaiActionParameterDto
                    {
                        Name = parameter.Name ?? string.Empty,
                        Description = parameter.Description ?? string.Empty,
                        Type = parameter.Type,
                        Connector = string.IsNullOrWhiteSpace(parameter.Connector) ? null : parameter.Connector,
                        Choices = parameter.Choices != null && parameter.Choices.Count > 0
                            ? new List<string>(parameter.Choices)
                            : null
                    });
                }
            }

            return dto;
        }

        /// <summary>Serializes a document as indented JSON.</summary>
        internal static string ToJson(ExportDocument document) =>
            JsonConvert.SerializeObject(document, Formatting.Indented);

        #endregion

        #region Import

        /// <summary>
        ///     Parses exported JSON. Returns false with a beginner-readable error when the text is
        ///     not a valid export (bad JSON, no action list, or a newer schema version).
        /// </summary>
        internal static bool TryParse(string json, out ExportDocument document, out string error)
        {
            document = null;
            error = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "The file is empty.";
                return false;
            }

            try
            {
                document = JsonConvert.DeserializeObject<ExportDocument>(json);
            }
            catch (JsonException exception)
            {
                error = exception.Message;
                return false;
            }

            if (document?.Actions == null)
            {
                document = null;
                error = "The file carries no action list, so it is not an Actions export.";
                return false;
            }

            if (document.SchemaVersion > CurrentSchemaVersion)
            {
                document = null;
                error = "The file was exported by a newer SDK version. Update the Convai SDK to import it.";
                return false;
            }

            return true;
        }

        /// <summary>
        ///     Maps one DTO back to an unbound definition. The behavior type name stays on the DTO;
        ///     the caller binds it to the character's component.
        /// </summary>
        internal static ConvaiActionDefinition ToDefinition(ConvaiActionDefinitionDto dto)
        {
            if (dto == null)
                return null;

            return new ConvaiActionDefinition
            {
                ActionName = dto.Name ?? string.Empty,
                Description = dto.Description ?? string.Empty,
                TargetRequirement = dto.TargetRequirement,
                TimeoutSeconds = Math.Max(0f, dto.TimeoutSeconds),
                FailurePolicyOverride = dto.FailurePolicy ?? default,
                AnswerDelivery = dto.AnswerDelivery ?? ConvaiActionAnswerDelivery.UseCharacterSetting,
                WaitForBotSpeech = dto.WaitForBotSpeech,
                DelayAfterBotSpeechSeconds = Math.Max(0f, dto.DelayAfterBotSpeechSeconds),
                Enabled = dto.Enabled ?? true,
                Category = dto.Category ?? string.Empty,
                Parameters = ToParameters(dto.Parameters)
            };
        }

        /// <summary>Maps parameter DTOs to definitions, skipping null entries; null means none.</summary>
        internal static List<ConvaiActionParameterDefinition> ToParameters(IReadOnlyList<ConvaiActionParameterDto> parameters)
        {
            var result = new List<ConvaiActionParameterDefinition>();
            if (parameters == null)
                return result;

            for (int i = 0; i < parameters.Count; i++)
            {
                ConvaiActionParameterDto parameter = parameters[i];
                if (parameter == null)
                    continue;

                result.Add(new ConvaiActionParameterDefinition
                {
                    Name = parameter.Name?.Trim() ?? string.Empty,
                    Description = parameter.Description ?? string.Empty,
                    Type = parameter.Type,
                    Connector = parameter.Connector ?? string.Empty,
                    Choices = parameter.Choices != null ? new List<string>(parameter.Choices) : new List<string>()
                });
            }

            return result;
        }

        /// <summary>One imported definition and the behavior type name its file named, if any.</summary>
        internal readonly struct ImportedAction
        {
            internal ImportedAction(ConvaiActionDefinition definition, string behaviorTypeName)
            {
                Definition = definition;
                BehaviorTypeName = behaviorTypeName;
            }

            internal ConvaiActionDefinition Definition { get; }

            internal string BehaviorTypeName { get; }
        }

        /// <summary>Per-outcome counts of one import merge.</summary>
        internal sealed class ImportResult
        {
            /// <summary>The rebuilt inline definition list (existing instances preserved unless overwritten).</summary>
            internal List<ConvaiActionDefinition> Definitions = new();

            /// <summary>The imported definitions that ended up in <see cref="Definitions" />, with their behavior type names.</summary>
            internal List<ImportedAction> Imported = new();

            internal int AddedCount;
            internal int OverwrittenCount;
            internal int RenamedCount;
            internal int SkippedCount;
        }

        /// <summary>
        ///     Merges a parsed document's actions into an existing inline definition list under one
        ///     collision mode. Collisions are name matches (case-insensitive) against the existing
        ///     <em>inline</em> list; renaming additionally avoids every name in
        ///     <paramref name="reservedNames" /> (typically every name the character already uses).
        ///     Pure list-in/list-out — the
        ///     caller owns Undo, dirtying, and writing the result back.
        /// </summary>
        internal static ImportResult ApplyImport(
            IReadOnlyList<ConvaiActionDefinition> existingInline,
            IReadOnlyList<string> reservedNames,
            ExportDocument document,
            ConvaiActionsImportCollisionMode collisionMode)
        {
            var result = new ImportResult();
            if (existingInline != null)
                result.Definitions.AddRange(existingInline);

            if (document?.Actions == null)
                return result;

            var takenNames = new List<string>();
            if (reservedNames != null)
                takenNames.AddRange(reservedNames);
            for (int i = 0; i < result.Definitions.Count; i++)
            {
                string existingName = result.Definitions[i]?.ActionName;
                if (!string.IsNullOrWhiteSpace(existingName))
                    takenNames.Add(existingName.Trim());
            }

            for (int i = 0; i < document.Actions.Count; i++)
            {
                string behaviorTypeName = document.Actions[i]?.BehaviorTypeHint;
                ConvaiActionDefinition incoming = ToDefinition(document.Actions[i]);
                if (incoming == null || string.IsNullOrWhiteSpace(incoming.ActionName))
                    continue;

                int collisionIndex = FindByName(result.Definitions, incoming.ActionName);
                if (collisionIndex < 0)
                {
                    result.Definitions.Add(incoming);
                    result.Imported.Add(new ImportedAction(incoming, behaviorTypeName));
                    result.AddedCount++;
                    takenNames.Add(incoming.ActionName.Trim());
                    continue;
                }

                switch (collisionMode)
                {
                    case ConvaiActionsImportCollisionMode.Overwrite:
                        result.Definitions[collisionIndex] = incoming;
                        result.Imported.Add(new ImportedAction(incoming, behaviorTypeName));
                        result.OverwrittenCount++;
                        break;

                    case ConvaiActionsImportCollisionMode.Rename:
                        incoming.ActionName =
                            ConvaiActionsProductivityModel.MakeDuplicateActionName(incoming.ActionName, takenNames);
                        result.Definitions.Add(incoming);
                        result.Imported.Add(new ImportedAction(incoming, behaviorTypeName));
                        result.RenamedCount++;
                        takenNames.Add(incoming.ActionName);
                        break;

                    default:
                        result.SkippedCount++;
                        break;
                }
            }

            return result;
        }

        /// <summary>
        ///     Adds imported Known Object entries whose names are not already present
        ///     (case-insensitive; existing entries are never modified). Returns how many were added.
        /// </summary>
        internal static int MergeKnownObjects(
            List<ConvaiActionObjectDefinition> objects,
            IReadOnlyList<KnownObjectDto> incoming)
        {
            if (objects == null || incoming == null)
                return 0;

            int added = 0;
            for (int i = 0; i < incoming.Count; i++)
            {
                KnownObjectDto dto = incoming[i];
                if (dto == null || string.IsNullOrWhiteSpace(dto.Name) || ContainsObjectName(objects, dto.Name))
                    continue;

                objects.Add(new ConvaiActionObjectDefinition
                {
                    Name = dto.Name.Trim(),
                    Description = dto.Description ?? string.Empty
                });
                added++;
            }

            return added;
        }

        /// <summary>Character-list counterpart of <see cref="MergeKnownObjects" />.</summary>
        internal static int MergeKnownCharacters(
            List<ConvaiActionCharacterDefinition> characters,
            IReadOnlyList<KnownCharacterDto> incoming)
        {
            if (characters == null || incoming == null)
                return 0;

            int added = 0;
            for (int i = 0; i < incoming.Count; i++)
            {
                KnownCharacterDto dto = incoming[i];
                if (dto == null || string.IsNullOrWhiteSpace(dto.Name) || ContainsCharacterName(characters, dto.Name))
                    continue;

                characters.Add(new ConvaiActionCharacterDefinition
                {
                    Name = dto.Name.Trim(),
                    Bio = dto.Bio ?? string.Empty
                });
                added++;
            }

            return added;
        }

        private static int FindByName(List<ConvaiActionDefinition> definitions, string actionName)
        {
            string needle = actionName?.Trim();
            if (string.IsNullOrEmpty(needle))
                return -1;

            for (int i = 0; i < definitions.Count; i++)
            {
                string candidate = definitions[i]?.ActionName;
                if (!string.IsNullOrWhiteSpace(candidate) &&
                    string.Equals(candidate.Trim(), needle, StringComparison.OrdinalIgnoreCase))
                    return i;
            }

            return -1;
        }

        private static bool ContainsObjectName(List<ConvaiActionObjectDefinition> objects, string name)
        {
            string needle = name.Trim();
            for (int i = 0; i < objects.Count; i++)
            {
                string candidate = objects[i]?.Name;
                if (!string.IsNullOrWhiteSpace(candidate) &&
                    string.Equals(candidate.Trim(), needle, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static bool ContainsCharacterName(List<ConvaiActionCharacterDefinition> characters, string name)
        {
            string needle = name.Trim();
            for (int i = 0; i < characters.Count; i++)
            {
                string candidate = characters[i]?.Name;
                if (!string.IsNullOrWhiteSpace(candidate) &&
                    string.Equals(candidate.Trim(), needle, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        #endregion
    }
}
