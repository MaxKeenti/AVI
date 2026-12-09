using System;
using System.Collections.Generic;
using Convai.Domain.Models.LipSync;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Modules.LipSync.Profiles;
using UnityEditor;
using UnityEngine;

namespace Convai.Modules.LipSync.Editor
{
    /// <summary>
    ///     The lip-sync setup checks. The component inspector, the setup health provider and the MCP
    ///     diagnosis all read these findings.
    /// </summary>
    internal static class LipSyncSetupTroubleshooter
    {
        internal const ConvaiSetupTone Tone = ConvaiSetupTone.Optional;
        internal const string ModuleId = "convai.lipsync";

        internal const string NotInstalledId = ModuleId + ".not-installed";
        internal const string MeshesMissingId = ModuleId + ".meshes.missing";
        internal const string BlendshapesMissingId = ModuleId + ".blendshapes.missing";
        internal const string ProfileUnknownId = ModuleId + ".profile.unknown";
        internal const string MappingProfileMismatchId = ModuleId + ".mapping.profile-mismatch";
        internal const string DefaultMappingMissingId = ModuleId + ".mapping.default-missing";
        internal const string MappingPoorFitId = ModuleId + ".mapping.poor-fit";

        private const string DefaultRegistryResourcePath = "LipSync/DefaultMaps/LipSyncDefaultMapRegistry";

        private static ConvaiLipSyncDefaultMapRegistry _defaultMapRegistry;

        private static ConvaiLipSyncDefaultMapRegistry DefaultMapRegistry
        {
            get
            {
                if (_defaultMapRegistry == null)
                    _defaultMapRegistry = Resources.Load<ConvaiLipSyncDefaultMapRegistry>(DefaultRegistryResourcePath);
                return _defaultMapRegistry;
            }
        }

        /// <summary>
        ///     Checks <paramref name="component" /> as configured by <paramref name="meshes" />,
        ///     <paramref name="profileId" /> and <paramref name="mapping" />. The inspector passes its
        ///     live, unsaved values; every other caller passes the component's own.
        /// </summary>
        internal static List<ConvaiSetupFinding> Evaluate(
            ConvaiLipSyncComponent component,
            IReadOnlyList<SkinnedMeshRenderer> meshes,
            LipSyncProfileId profileId,
            ConvaiLipSyncMapAsset mapping)
        {
            var findings = new List<ConvaiSetupFinding>(3);
            var blendshapes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int meshCount = CollectBlendshapes(meshes, blendshapes);

            if (meshCount == 0)
            {
                findings.Add(new ConvaiSetupFinding(
                    MeshesMissingId, ConvaiModuleFindingSeverity.Error, "Target Mesh Required",
                    "Assign at least one SkinnedMeshRenderer with Blendshapes to enable lip sync.",
                    fixLabel: "Auto-Find", fix: () => AutoFindMeshes(component),
                    locate: component, locateHint: "Core Setup → Target Meshes"));
            }
            else if (blendshapes.Count == 0)
            {
                findings.Add(new ConvaiSetupFinding(
                    BlendshapesMissingId, ConvaiModuleFindingSeverity.Error, "No Blendshapes Found",
                    "Assigned target meshes do not contain blendshapes. Lip sync requires at least one blendshape.",
                    locate: component, locateHint: "Core Setup → Target Meshes"));
            }

            if (!LipSyncProfileCatalog.TryGetProfile(profileId, out _))
            {
                findings.Add(new ConvaiSetupFinding(
                    ProfileUnknownId, ConvaiModuleFindingSeverity.Error, "Unknown Lip Sync Profile",
                    $"Profile '{profileId}' is not registered in the Lip Sync profile catalog. " +
                    "Pick a profile from the catalog.",
                    locate: component, locateHint: "Core Setup → Profile"));
            }
            else if (mapping == null || mapping.TargetProfileId != profileId)
            {
                ConvaiLipSyncMapAsset fallback = GetProfileDefaultMap(profileId);
                if (mapping != null)
                    findings.Add(new ConvaiSetupFinding(
                        MappingProfileMismatchId,
                        fallback != null ? ConvaiModuleFindingSeverity.Warning : ConvaiModuleFindingSeverity.Error,
                        "Profile / Mapping Mismatch",
                        $"Selected profile is '{ToDisplayProfileName(profileId)}' but mapping targets " +
                        $"'{ToDisplayProfileName(mapping.TargetProfileId)}'. " +
                        (fallback != null
                            ? "Runtime will ignore this mapping and use the selected profile default map."
                            : "Runtime will ignore this mapping and no default map is available. Assign a map for the selected profile so the mouth can move."),
                        locate: component, locateHint: "Core Setup → Lip Sync Map"));
                else if (fallback == null)
                    findings.Add(new ConvaiSetupFinding(
                        DefaultMappingMissingId, ConvaiModuleFindingSeverity.Error, "Default Mapping Missing",
                        $"No default mapping registered for profile '{ToDisplayProfileName(profileId)}'. " +
                        "Lip sync uses an empty map, so the mouth does not move until you assign one.",
                        locate: component, locateHint: "Core Setup → Lip Sync Map"));
            }

            AddMappingFitFinding(findings, component, profileId, mapping, blendshapes);
            return findings;
        }

        /// <summary>The checks run on the component's saved configuration.</summary>
        internal static List<ConvaiSetupFinding> Evaluate(ConvaiLipSyncComponent component) =>
            Evaluate(component, component.TargetMeshes, component.LockedProfile, component.Mapping);

        /// <summary>
        ///     Points out that the mapping in use targets blendshape names this character does not
        ///     have, when another map in the registry for the same profile, a default or one of its
        ///     <see cref="ConvaiLipSyncDefaultMapRegistry.AlternativeMaps" />, does fit it.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         The transport a character receives and the blendshape names on its mesh are
        ///         independent: a backend sending ARKit to a Character Creator 4 rig needs a
        ///         different mapping from one sending ARKit to an ARKit-named rig. Nothing in the
        ///         scene states which vocabulary a mesh uses, so this measures it instead — how many
        ///         of a mapping's channels resolve to a blendshape that actually exists here.
        ///     </para>
        ///     <para>
        ///         Advisory on purpose. It names the better mapping and offers to assign it rather
        ///         than swapping it silently, because a measurement is not a certainty and the
        ///         author's explicit choice has to keep winning. It stays quiet unless the
        ///         difference is decisive, so a rig that partially matches both never nags.
        ///     </para>
        /// </remarks>
        private static void AddMappingFitFinding(
            List<ConvaiSetupFinding> findings,
            ConvaiLipSyncComponent component,
            LipSyncProfileId profileId,
            ConvaiLipSyncMapAsset mapping,
            HashSet<string> blendshapes)
        {
            ConvaiLipSyncDefaultMapRegistry registry = DefaultMapRegistry;
            if (registry == null || blendshapes.Count == 0) return;

            ConvaiLipSyncMapAsset effective = mapping != null ? mapping : registry.GetForProfile(profileId);
            int effectiveHits = CountDrivableChannels(effective, blendshapes);

            ConvaiLipSyncMapAsset best = null;
            int bestHits = effectiveHits;

            IReadOnlyList<ConvaiLipSyncDefaultMapRegistry.ProfileDefaultMapEntry> entries = registry.Entries;
            for (int i = 0; i < entries.Count; i++)
                ConsiderCandidate(entries[i] != null ? entries[i].DefaultMap : null);

            IReadOnlyList<ConvaiLipSyncMapAsset> alternatives = registry.AlternativeMaps;
            for (int i = 0; i < alternatives.Count; i++)
                ConsiderCandidate(alternatives[i]);

            if (best == null) return;

            // Only speak up when the alternative is decisively better: twice the reach, or the
            // mapping in use reaching nothing at all.
            if (effectiveHits > 0 && bestHits < effectiveHits * 2) return;

            string current = effective != null ? effective.name : "An empty map (the mouth does not move)";
            ConvaiLipSyncMapAsset better = best;
            findings.Add(new ConvaiSetupFinding(
                MappingPoorFitId, ConvaiModuleFindingSeverity.Warning, "Mapping Does Not Fit This Character",
                $"{current} drives {effectiveHits} of this character's blendshapes; " +
                $"'{better.name}' drives {bestHits}. Convai ships that mapping for characters whose mesh " +
                "uses a different blendshape naming convention from the lip sync profile.",
                fixLabel: "Use It", fix: () => AssignMapping(component, better),
                locate: component, locateHint: "Core Setup → Lip Sync Map"));

            // Runtime only accepts a map whose target profile matches, so only those are offered.
            void ConsiderCandidate(ConvaiLipSyncMapAsset candidate)
            {
                if (candidate == null || candidate == effective) return;
                if (candidate.TargetProfileId != profileId) return;

                int hits = CountDrivableChannels(candidate, blendshapes);
                if (hits <= bestHits) return;

                bestHits = hits;
                best = candidate;
            }
        }

        /// <summary>
        ///     How many of a mapping's source channels resolve to at least one blendshape that
        ///     exists on the assigned meshes. Counts channels rather than target names so a mapping
        ///     with many aliases per channel is not flattered by them.
        /// </summary>
        private static int CountDrivableChannels(ConvaiLipSyncMapAsset map, HashSet<string> blendshapes)
        {
            if (map == null) return 0;

            int hits = 0;
            IReadOnlyList<ConvaiLipSyncMapAsset.BlendshapeMappingEntry> entries = map.Mappings;
            for (int i = 0; i < entries.Count; i++)
            {
                List<string> targets = entries[i] != null ? entries[i].targetNames : null;
                if (targets == null) continue;

                for (int j = 0; j < targets.Count; j++)
                {
                    if (!blendshapes.Contains(targets[j])) continue;
                    hits++;
                    break;
                }
            }

            return hits;
        }

        /// <summary>Adds every blendshape name on <paramref name="meshes" /> and returns how many meshes are assigned.</summary>
        private static int CollectBlendshapes(IReadOnlyList<SkinnedMeshRenderer> meshes, HashSet<string> blendshapes)
        {
            if (meshes == null) return 0;

            int count = 0;
            for (int i = 0; i < meshes.Count; i++)
            {
                SkinnedMeshRenderer mesh = meshes[i];
                if (mesh == null) continue;
                count++;

                Mesh sharedMesh = mesh.sharedMesh;
                if (sharedMesh == null) continue;
                for (int j = 0; j < sharedMesh.blendShapeCount; j++)
                    blendshapes.Add(sharedMesh.GetBlendShapeName(j));
            }

            return count;
        }

        private static ConvaiLipSyncMapAsset GetProfileDefaultMap(LipSyncProfileId profile) =>
            DefaultMapRegistry != null ? DefaultMapRegistry.GetForProfile(profile) : null;

        private static string ToDisplayProfileName(LipSyncProfileId profile)
        {
            if (LipSyncProfileCatalog.TryGetProfile(profile, out ConvaiLipSyncProfile asset))
                return asset.DisplayName;

            return profile.IsValid ? profile.Value : "(none)";
        }

        private static void AutoFindMeshes(ConvaiLipSyncComponent component)
        {
            List<SkinnedMeshRenderer> discovered = ConvaiLipSyncMeshDiscovery.FindMeshes(component.transform);
            var serialized = new SerializedObject(component);
            SerializedProperty targets = serialized.FindProperty("_targetMeshes");
            targets.arraySize = discovered.Count;
            for (int i = 0; i < discovered.Count; i++)
                targets.GetArrayElementAtIndex(i).objectReferenceValue = discovered[i];
            serialized.ApplyModifiedProperties();
        }

        private static void AssignMapping(ConvaiLipSyncComponent component, ConvaiLipSyncMapAsset map)
        {
            var serialized = new SerializedObject(component);
            serialized.FindProperty("_mapping").objectReferenceValue = map;
            serialized.ApplyModifiedProperties();
        }
    }
}
