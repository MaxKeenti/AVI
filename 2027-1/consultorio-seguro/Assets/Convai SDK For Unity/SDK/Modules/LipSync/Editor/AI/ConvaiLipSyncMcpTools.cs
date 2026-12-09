using Convai.Editor;
using System;
using System.Collections.Generic;
using System.Linq;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Domain.Models.LipSync;
using Convai.Modules.LipSync.Profiles;
using Convai.Runtime.Components;
using UnityEditor;
using UnityEngine;
using static Convai.Editor.AI.ConvaiMcpResponses;
using static Convai.Editor.AI.ConvaiMcpAuthoringRun;
using AuthoringFailure = Convai.Editor.AI.ConvaiMcpAuthoringRun.Failure;

namespace Convai.Modules.LipSync.Editor.AI
{
    [ConvaiMcpTool("Convai.ConfigureLipSync")]
    public sealed class ConfigureLipSyncRequest
    {
        [ConvaiMcpParameter(Required = true)]
        public long CharacterInstanceId { get; set; }
        public long[] MeshInstanceIds { get; set; } = Array.Empty<long>();
        public string Profile { get; set; } = "Auto";
        public string MappingAssetPath { get; set; } = string.Empty;
        public LipSyncLatencyMode LatencyMode { get; set; } = LipSyncLatencyMode.Balanced;
        public bool DryRun { get; set; } = true;
    }
    [ConvaiMcpTool("Convai.DiagnoseLipSync")]
    public sealed class DiagnoseLipSyncRequest { public long CharacterInstanceId { get; set; } public bool IncludeRuntimeMetrics { get; set; } = true; }

    internal static class ConvaiLipSyncMcpTools
    {
        private const string ConfigureTool = Convai.Editor.ConvaiMcpToolCatalog.ConfigureLipSync;

        public static object Configure(ConfigureLipSyncRequest request) =>
            Run(EditorApplication.isPlayingOrWillChangePlaymode, () => PlanConfigure(request));

        private static Plan PlanConfigure(ConfigureLipSyncRequest request)
        {
            request ??= new ConfigureLipSyncRequest();
            if (!ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, true,
                    out ConvaiCharacter character, out string error))
                return Stop(AuthoringFailure.Create(ConvaiMcpResolvers.CharacterErrorCode, error));
            SkinnedMeshRenderer[] meshes = ResolveMeshes(character, request.MeshInstanceIds, out error);
            if (!string.IsNullOrEmpty(error)) return Stop(AuthoringFailure.Create("INVALID_MESH", error));
            string profile = ResolveProfile(request.Profile, meshes, out error);
            if (!string.IsNullOrEmpty(error)) return Stop(AuthoringFailure.Create("PROFILE_AMBIGUOUS", error, new { requiredInputs = new[] { "profile" } }));
            ConvaiLipSyncMapAsset map = string.IsNullOrWhiteSpace(request.MappingAssetPath) ? null : AssetDatabase.LoadAssetAtPath<ConvaiLipSyncMapAsset>(request.MappingAssetPath);
            if (!string.IsNullOrWhiteSpace(request.MappingAssetPath) && map == null) return Stop(AuthoringFailure.Create("INVALID_MAPPING", "mappingAssetPath must reference ConvaiLipSyncMapAsset."));
            ConvaiLipSyncComponent component = character.GetComponent<ConvaiLipSyncComponent>();
            var changes = new List<string>();
            if (component == null) changes.Add("Add ConvaiLipSyncComponent");
            if (component == null || !string.Equals(component.LockedProfile.Value, profile, StringComparison.Ordinal))
                changes.Add($"Set profile '{profile}'");
            if (component == null || component.Mapping != map)
                changes.Add("Assign lip-sync mapping");
            if (component == null || !MeshesMatch(component.TargetMeshes, meshes))
                changes.Add($"Assign {meshes.Length} target mesh(es)");
            if (component == null || ReadLatencyMode(component) != request.LatencyMode)
                changes.Add($"Set latency {request.LatencyMode}");
            return Prepare(request.DryRun, "Configure Convai Lip Sync", () => character.gameObject.scene,
                changes.Count == 0 ? null : Apply,
                dryRun => Authoring(dryRun, meshes.Length > 0, changes,
                    meshes.Length == 0 ? new[] { "meshInstanceIds" } : Array.Empty<string>(), character, component),
                UndoNameTiming.BeforeApply);

            void Apply()
            {
                component ??= Undo.AddComponent<ConvaiLipSyncComponent>(character.gameObject);
                Undo.RecordObject(component, "Configure Convai Lip Sync");
                var serialized = new SerializedObject(component);
                serialized.FindProperty("_lockedProfileId").stringValue = profile;
                serialized.FindProperty("_mapping").objectReferenceValue = map;
                serialized.FindProperty("_latencyMode").enumValueIndex = (int)request.LatencyMode;
                SerializedProperty targets = serialized.FindProperty("_targetMeshes"); targets.arraySize = meshes.Length;
                for (int i = 0; i < meshes.Length; i++) targets.GetArrayElementAtIndex(i).objectReferenceValue = meshes[i];
                serialized.ApplyModifiedProperties();
            }
        }
        public static object Diagnose(DiagnoseLipSyncRequest request)
        {
            request ??= new DiagnoseLipSyncRequest();
            if (!ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, true,
                    out ConvaiCharacter character, out string error))
                return Envelope(false, error, new { code = ConvaiMcpResolvers.CharacterErrorCode });
            ConvaiLipSyncComponent component = character.GetComponent<ConvaiLipSyncComponent>();
            ConvaiSetupHealthResult health = new ConvaiLipSyncSetupHealthProvider().Inspect(character.gameObject);
            long characterId = ConvaiMcpEntityRef.ToToolId(character);
            var issues = new List<object>(health.Findings.Count);
            foreach (ConvaiSetupFinding finding in health.Findings)
            {
                if (finding.Severity == ConvaiModuleFindingSeverity.Ok) continue;
                long affectedId = finding.Locate != null ? ConvaiMcpEntityRef.ToToolId(finding.Locate) : characterId;
                // The shared report calls a missing component Info, since most characters need no lip
                // sync. Asked about lip sync specifically, it is an Error that Convai.ConfigureLipSync fixes.
                bool notInstalled = finding.Id == LipSyncSetupTroubleshooter.NotInstalledId;
                ConvaiModuleFindingSeverity severity = notInstalled ? ConvaiModuleFindingSeverity.Error : finding.Severity;
                bool autoFixable = finding.Fix != null || notInstalled;
                issues.Add(CharacterIssue(finding.Id, severity.ToString(), finding.Message, finding.Title, affectedId, characterId, autoFixable, ConfigureTool));
            }
            // The tool's documented contract: ready only with no warning and no error. IsHealthy
            // follows the feature's tone, which lets an optional warning through as a suggestion;
            // a caller that reads this flag to decide it is done must still see those.
            bool ready = health.Readiness == ConvaiCapabilityReadiness.Working &&
                         health.ErrorCount == 0 && health.WarningCount == 0;
            return Envelope(true, ready ? "Convai lip sync is ready." : "Convai lip-sync diagnosis found issues.", new { ready, issues, configuration = component == null ? null : new { componentInstanceId = ConvaiMcpEntityRef.ToToolId(component), profile = component.LockedProfile.Value, mapping = component.Mapping != null ? AssetDatabase.GetAssetPath(component.Mapping) : string.Empty, meshCount = component.TargetMeshes.Count }, runtime = component == null || !request.IncludeRuntimeMetrics ? null : new { isPlaying = component.IsPlaying, isTalking = component.IsTalking, isFadingOut = component.IsFadingOut, engineState = component.EngineState.ToString(), bufferedSeconds = component.GetTotalBufferedDuration(), streamSeconds = component.GetTotalStreamDuration(), headroomSeconds = component.GetHeadroom() } });
        }
        private static SkinnedMeshRenderer[] ResolveMeshes(ConvaiCharacter character, long[] ids, out string error)
        {
            error = string.Empty;
            if (ids == null || ids.Length == 0) return ConvaiLipSyncMeshDiscovery.FindMeshes(character.transform).ToArray();
            var result = new List<SkinnedMeshRenderer>();
            foreach (long id in ids)
            {
                ConvaiMcpEntityRef.TryResolve(id, out SkinnedMeshRenderer mesh);
                if (mesh == null || mesh.gameObject.scene != character.gameObject.scene)
                {
                    error = $"Invalid mesh instance ID {id}.";
                    return Array.Empty<SkinnedMeshRenderer>();
                }

                result.Add(mesh);
            }

            return result.Distinct().ToArray();
        }

        private static bool MeshesMatch(IReadOnlyList<SkinnedMeshRenderer> configured, IReadOnlyList<SkinnedMeshRenderer> requested) { if (configured == null || configured.Count != requested.Count) return false; for (int i = 0; i < configured.Count; i++) if (configured[i] != requested[i]) return false; return true; }
        private static LipSyncLatencyMode ReadLatencyMode(ConvaiLipSyncComponent component) { var serialized = new SerializedObject(component); return (LipSyncLatencyMode)serialized.FindProperty("_latencyMode").enumValueIndex; }
        private static string ResolveProfile(string requested, SkinnedMeshRenderer[] meshes, out string error) { error = string.Empty; IReadOnlyList<ConvaiLipSyncProfile> profiles = LipSyncProfileCatalog.GetProfiles(); if (!string.IsNullOrWhiteSpace(requested) && !string.Equals(requested, "Auto", StringComparison.OrdinalIgnoreCase)) { if (LipSyncProfileCatalog.TryGetProfile(LipSyncProfileId.Normalize(requested), out ConvaiLipSyncProfile match)) return match.ProfileId.Value; error = $"Profile must be Auto or one of: {string.Join(", ", profiles.Select(p => p.ProfileId.Value))}."; return string.Empty; } int best = 0, second = 0; string winner = string.Empty; var available = new HashSet<string>(StringComparer.OrdinalIgnoreCase); foreach (SkinnedMeshRenderer renderer in meshes) if (renderer?.sharedMesh != null) for (int i = 0; i < renderer.sharedMesh.blendShapeCount; i++) available.Add(renderer.sharedMesh.GetBlendShapeName(i)); foreach (ConvaiLipSyncProfile profile in profiles) { int score = profile.SourceBlendshapeNames.Count(available.Contains); if (score > best) { second = best; best = score; winner = profile.ProfileId.Value; } else if (score > second) second = score; } if (best < 5 || best == second) { error = "Could not uniquely detect a lip-sync profile from target blendshapes."; return string.Empty; } return winner; }
        private static Result Authoring(bool dryRun, bool complete, IEnumerable<string> changes,
            string[] required, ConvaiCharacter target, ConvaiLipSyncComponent component) =>
            Result.Success(dryRun ? "Previewed Convai lip-sync configuration." : "Configured Convai lip sync.",
                dryRun, complete, changes, blockers: complete ? Array.Empty<string>() : required,
                requiredInputs: required, character: target, component: component,
                affectedInstanceIds: new[] { ConvaiMcpEntityRef.ToToolId(target) });
    }
}
