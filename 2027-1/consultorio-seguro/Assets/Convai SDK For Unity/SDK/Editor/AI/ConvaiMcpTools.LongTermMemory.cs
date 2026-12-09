using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Convai.Editor.ConfigurationWindow.Components.Sections.LongTermMemory;
using Convai.Runtime;
using Convai.Runtime.Components;
using Convai.Runtime.Configuration;
using static Convai.Editor.AI.ConvaiMcpResponses;

namespace Convai.Editor.AI
{
    /// <summary>
    ///     A character's long-term memory settings. Both tools contact the Convai service with the project's API
    ///     key, because the settings belong to the character, not the scene. They never read memories or end-user IDs.
    /// </summary>
    internal static partial class ConvaiMcpTools
    {
        private const string RequiredRequirement = "required";
        private const string OptionalRequirement = "optional";

        private const string EveryAppNote =
            "Memory settings belong to the Convai character, so a change applies to every app that uses it, " +
            "from the next connect.";

        private const string PinnedVersionNote =
            "This character connects to a pinned version: its memory on/off comes from that version's saved " +
            "settings, so changing it here won't affect it. The end-user ID requirement applies right away.";

        public static async Task<object> GetCharacterMemorySettings(ConvaiGetCharacterMemorySettingsRequest request)
        {
            request ??= new ConvaiGetCharacterMemorySettingsRequest();
            if (!TryResolveMemoryCharacter(request.CharacterInstanceId, request.CharacterId,
                    out MemoryCharacter target, out object failure))
                return failure;

            ConvaiMemorySettingsSnapshot settings =
                await ConvaiMemorySettingsAuthoring.GetAsync(target.CharacterId, CancellationToken.None);
            if (!settings.Succeeded)
                return FeatureFailure("MEMORY_SETTINGS_UNAVAILABLE", settings.Error);

            return Success(
                "Read the character's long-term memory settings.",
                new
                {
                    characterId = target.CharacterId,
                    characterInstanceId = target.InstanceId,
                    memoryEnabled = settings.Enabled,
                    endUserIdRequirement = Requirement(settings.EndUserIdRequired),
                    pinnedVersion = target.IsPinned,
                    notes = target.IsPinned ? new[] { PinnedVersionNote } : Array.Empty<string>()
                });
        }

        public static async Task<object> SetCharacterMemorySettings(ConvaiSetCharacterMemorySettingsRequest request)
        {
            request ??= new ConvaiSetCharacterMemorySettingsRequest();
            if (!TryParseRequirement(request.EndUserIdRequirement, out bool? endUserIdRequired))
                return FeatureFailure(
                    "INVALID_END_USER_ID_REQUIREMENT",
                    "endUserIdRequirement takes required or optional, or omit it to keep the current value.");
            if (request.Enabled == null && endUserIdRequired == null)
                return FeatureFailure("NO_MEMORY_CHANGE", "Pass enabled, endUserIdRequirement, or both.");
            if (!TryResolveMemoryCharacter(request.CharacterInstanceId, request.CharacterId,
                    out MemoryCharacter target, out object failure))
                return failure;

            ConvaiMemorySettingsSnapshot current =
                await ConvaiMemorySettingsAuthoring.GetAsync(target.CharacterId, CancellationToken.None);
            if (!current.Succeeded)
                return FeatureFailure("MEMORY_SETTINGS_UNAVAILABLE", current.Error);

            var changes = new List<string>();
            if (request.Enabled.HasValue && request.Enabled.Value != current.Enabled)
                changes.Add($"memoryEnabled: {(current.Enabled ? "true" : "false")} -> {(request.Enabled.Value ? "true" : "false")}");
            if (endUserIdRequired.HasValue && endUserIdRequired.Value != current.EndUserIdRequired)
                changes.Add(
                    $"endUserIdRequirement: {Requirement(current.EndUserIdRequired)} -> {Requirement(endUserIdRequired.Value)}");

            var warnings = new List<string> { EveryAppNote };
            if (target.IsPinned) warnings.Add(PinnedVersionNote);

            if (request.DryRun || changes.Count == 0)
                return Success(
                    changes.Count == 0
                        ? "The character already has these memory settings; nothing to change."
                        : "Previewed the character's long-term memory change.",
                    MemoryChangeData(request.DryRun, target, current, changes, warnings));

            ConvaiMemorySettingsSnapshot updated = await ConvaiMemorySettingsAuthoring.UpdateAsync(
                target.CharacterId,
                request.Enabled,
                endUserIdRequired,
                CancellationToken.None);
            if (!updated.Succeeded)
                return FeatureFailure("MEMORY_SETTINGS_UPDATE_FAILED", updated.Error);

            return Success(
                "Changed the character's long-term memory settings.",
                MemoryChangeData(false, target, updated, changes, warnings));
        }

        private static object MemoryChangeData(
            bool dryRun,
            MemoryCharacter target,
            ConvaiMemorySettingsSnapshot settings,
            List<string> changes,
            List<string> warnings) => new
        {
            dryRun,
            characterId = target.CharacterId,
            characterInstanceId = target.InstanceId,
            memoryEnabled = settings.Enabled,
            endUserIdRequirement = Requirement(settings.EndUserIdRequired),
            changes,
            warnings
        };

        private static string Requirement(bool endUserIdRequired) =>
            endUserIdRequired ? RequiredRequirement : OptionalRequirement;

        private static bool TryParseRequirement(string value, out bool? endUserIdRequired)
        {
            endUserIdRequired = null;
            if (string.IsNullOrWhiteSpace(value)) return true;
            string normalized = value.Trim();
            if (string.Equals(normalized, RequiredRequirement, StringComparison.OrdinalIgnoreCase))
                endUserIdRequired = true;
            else if (string.Equals(normalized, OptionalRequirement, StringComparison.OrdinalIgnoreCase))
                endUserIdRequired = false;
            else
                return false;
            return true;
        }

        private static bool TryResolveMemoryCharacter(
            long characterInstanceId,
            string characterId,
            out MemoryCharacter target,
            out object failure)
        {
            target = default;
            failure = null;
            if (!string.IsNullOrWhiteSpace(characterId))
            {
                target = new MemoryCharacter(characterId.Trim(), 0, false);
                return true;
            }

            if (!ConvaiMcpResolvers.TryCharacter(characterInstanceId, true, out ConvaiCharacter character,
                    out string error))
            {
                failure = FeatureFailure(ConvaiMcpResolvers.CharacterErrorCode, error);
                return false;
            }

            if (string.IsNullOrWhiteSpace(character.CharacterId))
            {
                failure = FeatureFailure(
                    "CHARACTER_ID_MISSING",
                    "The character has no Convai character ID. Set one with Convai.ConfigureCharacter first.");
                return false;
            }

            target = new MemoryCharacter(
                character.CharacterId.Trim(),
                ConvaiMcpEntityRef.ToToolId(character.gameObject),
                character.CharacterVersionMode == ConvaiCharacterVersionMode.Specific);
            return true;
        }

        private readonly struct MemoryCharacter
        {
            internal MemoryCharacter(string characterId, long instanceId, bool isPinned)
            {
                CharacterId = characterId;
                InstanceId = instanceId;
                IsPinned = isPinned;
            }

            internal string CharacterId { get; }
            internal long InstanceId { get; }
            internal bool IsPinned { get; }
        }
    }
}
