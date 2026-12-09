using Convai.Editor.Ownership;
using Convai.Editor;
using System;
using System.Collections.Generic;
using Convai.Domain.Embodiment.Modules;
using Convai.Domain.Embodiment.Semantics;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Data;
using Convai.Runtime.Components;
using Convai.Runtime.Diagnostics;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using static Convai.Editor.AI.ConvaiMcpResponses;
using static Convai.Editor.AI.ConvaiMcpAuthoringRun;
using AuthoringFailure = Convai.Editor.AI.ConvaiMcpAuthoringRun.Failure;

namespace Convai.Modules.BodyAnimation.Editor.AI
{
    /// <summary>
    ///     Input for <c>Convai.ConfigureBodyAnimation</c>. Every tuning field is optional, and
    ///     omitting one leaves that setting exactly as the project authored it.
    /// </summary>
    [ConvaiMcpTool("Convai.ConfigureBodyAnimation")]
    public sealed class ConfigureBodyAnimationRequest
    {
        [ConvaiMcpParameter(Required = true)]
        public long CharacterInstanceId { get; set; }
        public bool IncludeMovement { get; set; } = true;
        public string ProfileAssetPath { get; set; }
        public string AnimationSetAssetPath { get; set; }
        public string ConfigAssetPath { get; set; }
        public LocomotionSpeedProfile? SpeedProfile { get; set; }
        public float? AutoJogDistanceMeters { get; set; }
        public float? MinJogDistanceMeters { get; set; }
        public float? AccelerationMetersPerSecondSquared { get; set; }
        public float? RotationDegreesPerSecond { get; set; }
        public bool DryRun { get; set; } = true;
    }

    /// <summary>Input for <c>Convai.DiagnoseBodyAnimation</c>.</summary>
    [ConvaiMcpTool("Convai.DiagnoseBodyAnimation")]
    public sealed class DiagnoseBodyAnimationRequest
    {
        public long CharacterInstanceId { get; set; }
        public bool IncludeRuntimeState { get; set; } = true;
    }

    /// <summary>Input for <c>Convai.InspectBodyAnimationContent</c>.</summary>
    [ConvaiMcpTool("Convai.InspectBodyAnimationContent")]
    public sealed class InspectBodyAnimationContentRequest
    {
        public long CharacterInstanceId { get; set; }
        public string AnimationSetAssetPath { get; set; }
    }

    /// <summary>Input for <c>Convai.TuneBodyAnimationPersonality</c>.</summary>
    [ConvaiMcpTool("Convai.TuneBodyAnimationPersonality")]
    public sealed class TuneBodyAnimationPersonalityRequest
    {
        [ConvaiMcpParameter(Required = true)]
        public long CharacterInstanceId { get; set; }
        public CharacterDemeanor? Archetype { get; set; }
        public float? HowExpressive { get; set; }
        public float? HowCalm { get; set; }
        public bool? KeepsBusyWhenAlone { get; set; }
        public float? HowOftenSeconds { get; set; }
        public bool MakeConfigUnique { get; set; }
        public bool DryRun { get; set; } = true;
    }

    /// <summary>
    ///     Convai Body Animation tools: put body animation on
    ///     a character, see what its animation content can actually perform, tune how it moves and
    ///     how it comes across, and answer "why isn't this character doing anything?".
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Every verdict in every response comes from <see cref="BodyAnimationSetupService" />
    ///         and <see cref="BodyAnimationTroubleshooter" /> — the same code the component
    ///         inspector and the Body Animation Editor window draw. This class contains no check of
    ///         its own, so an assistant and the editor cannot describe the same character
    ///         differently.
    ///     </para>
    ///     <para>
    ///         Adding the component is the one step performed here rather than in the service. The
    ///         service deliberately starts from a controller that already exists, because Add
    ///         Component is the gesture every Unity user knows — but an assistant has no Add
    ///         Component button, so this layer performs that single step and then hands off.
    ///     </para>
    ///     <para>
    ///         Nothing here creates an animation set, tags a clip, bakes clip measurements,
    ///         generates a mask, or touches an Animator Controller. Where one of those is the
    ///         answer, the response names the window mode or menu path that performs it.
    ///         <c>Convai.TuneBodyAnimationPersonality</c> is the single exception to writing on
    ///         disk, and only ever <em>duplicates</em> a config that already exists — see its own
    ///         remarks.
    ///     </para>
    /// </remarks>
    internal static class ConvaiBodyAnimationMcpTools
    {
        private const string ConfigureTool = Convai.Editor.ConvaiMcpToolCatalog.ConfigureBodyAnimation;

        private const string AddComponentMenuPath = "Add Component → Convai → Embodiment → Body Animation";
        private const string EditorWindowMenuPath = Convai.Editor.UI.ConvaiEditorMenu.BodyAnimationEditor;
        private const string MeasureClipsLocation =
            "the Measure Clips button in " + EditorWindowMenuPath + "'s Content mode, or in the Content " +
            "Tools section of the Animation Set asset's inspector";

        // ------------------------------------------------------------------ configure

        public static object Configure(ConfigureBodyAnimationRequest request) =>
            Run(EditorApplication.isPlayingOrWillChangePlaymode, () => PlanConfigure(request));

        private static Plan PlanConfigure(ConfigureBodyAnimationRequest request)
        {
            request ??= new ConfigureBodyAnimationRequest();
            if (!ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, true,
                    out ConvaiCharacter character, out string error))
                return Stop(AuthoringFailure.Create(ConvaiMcpResolvers.CharacterErrorCode, error));

            if (!TryResolveAsset(request.ProfileAssetPath, "Body Animation Profile",
                    out ConvaiBodyAnimationProfile profile, out error) ||
                !TryResolveAsset(request.AnimationSetAssetPath, "Animation Set",
                    out ConvaiBodyAnimationSet set, out error) ||
                !TryResolveAsset(request.ConfigAssetPath, "Body Animation Config",
                    out ConvaiBodyAnimationConfig config, out error))
            {
                return Stop(AuthoringFailure.Create("INVALID_ASSET", error, new { createMenuPath = "Assets → Create → Convai → Embodiment",
                    editorWindowMenuPath = EditorWindowMenuPath }));
            }

            ConvaiBodyAnimationController controller =
                character.GetComponentInChildren<ConvaiBodyAnimationController>(true);

            // The rig verdict comes from the setup service either way — through the controller when
            // one exists, and through the same method on the bare Animator when one does not. A
            // character that cannot host the module is told so before anything is written to it,
            // including the component itself.
            ConvaiSetupFinding rig = controller != null
                ? FindCheck(BodyAnimationSetupService.Inspect(controller), BodyAnimationSetupService.CheckRig)
                : BodyAnimationSetupService.InspectRig(
                    character.GetComponentInChildren<Animator>(true));

            if (rig.Severity == ConvaiModuleFindingSeverity.Error)
            {
                return Stop(Result.Success($"Convai Body Animation cannot run on '{character.gameObject.name}' yet.",
                    request.DryRun, false,
                    blockers: new[] { new { code = rig.Id, message = $"{rig.Title}: {rig.Message}." } },
                    readiness: new Readiness(controller != null
                        ? nameof(ConvaiCapabilityReadiness.Blocked)
                        : nameof(ConvaiCapabilityReadiness.NotInstalled), false, $"{rig.Title}: {rig.Message}."),
                    character: character.gameObject, component: controller,
                    affectedInstanceIds: new[] { ConvaiMcpEntityRef.ToToolId(character.gameObject) },
                    details: new { checks = (object)null, movement = (object)null },
                    nextSteps: new[]
                    {
                        $"{rig.Title}: {rig.Message}.",
                        "Nothing was changed on this character. Fix the rig, then call " +
                        "Convai.ConfigureBodyAnimation again."
                    }));
            }

            List<FieldWrite> contentWrites = BuildContentWrites(profile);
            List<FieldWrite> movementWrites = BuildMovementWrites(request);

            var changes = new List<string>(8);
            var notes = new List<string>(4);
            bool fieldsWritten = true;
            bool ownProfile = NeedsOwnProfile(controller, profile, set, config);

            if (controller == null) changes.Add("Add the Body Animation component to this character");
            PlanSetupChanges(controller, request.IncludeMovement, changes);
            PlanFieldChanges(controller, contentWrites, changes);
            if (ownProfile)
                changes.Add("Save the requested Animation Set and Config in a profile of this character's own");
            PlanMovementChanges(controller, request, movementWrites, changes, notes);

            return Prepare(request.DryRun, "Configure Convai Body Animation", () => character.gameObject.scene,
                Apply, dryRun => ConfigureResponse(dryRun, character, controller, changes, notes,
                    fieldsWritten && RequestedContentMatches(dryRun), movementWrites.Count > 0 &&
                    (!dryRun || !request.IncludeMovement) &&
                    FindLocomotion(controller != null ? controller.transform : character.transform) == null));

            bool RequestedContentMatches(bool dryRun)
            {
                var serialized = controller != null ? new SerializedObject(controller) : null;
                var assignedProfile = serialized?.FindProperty("profile").objectReferenceValue as ConvaiBodyAnimationProfile;
                bool copied = false;
                bool replaced = false;
                ConvaiBodyAnimationSet effectiveSet;
                ConvaiBodyAnimationConfig effectiveConfig;
                if (dryRun)
                {
                    // Follow assignment, copy-on-write, then default-content precedence without
                    // writing an asset. Direct component fields remain the profile's fallback.
                    assignedProfile = profile != null ? profile : assignedProfile;
                    var directSet = serialized?.FindProperty("_animationSet").objectReferenceValue as ConvaiBodyAnimationSet;
                    var directConfig = serialized?.FindProperty("_config").objectReferenceValue as ConvaiBodyAnimationConfig;
                    effectiveSet = assignedProfile != null && assignedProfile.AnimationSet != null ? assignedProfile.AnimationSet : directSet;
                    effectiveConfig = assignedProfile != null && assignedProfile.Config != null ? assignedProfile.Config : directConfig;
                    copied = (set != null && set != effectiveSet) || (config != null && config != effectiveConfig);
                    if (copied)
                    {
                        effectiveSet = set != null ? set : effectiveSet;
                        if (effectiveSet == null) effectiveSet = BodyAnimationSetupService.TryLoadDefaultProfile()?.AnimationSet;
                        effectiveConfig = config != null ? config : effectiveConfig;
                    }
                    if (effectiveSet == null)
                    {
                        ConvaiBodyAnimationProfile shipped = BodyAnimationSetupService.TryLoadDefaultProfile();
                        if (shipped != null && shipped.AnimationSet != null)
                        {
                            replaced = true;
                            assignedProfile = shipped;
                            effectiveSet = shipped.AnimationSet;
                            effectiveConfig = directConfig;
                        }
                    }
                }
                else
                {
                    effectiveSet = BodyAnimationSetupService.ResolveAssignedSet(controller);
                    effectiveConfig = BodyAnimationSetupService.ResolveAssignedConfig(controller);
                    copied = set != null || config != null;
                }
                if (set != null && effectiveSet != set || config != null && effectiveConfig != config) return false;
                if (profile == null) return true;
                if (!copied && (replaced || assignedProfile != profile)) return false;
                return assignedProfile != null && assignedProfile.AutoCreateConversationFlow == profile.AutoCreateConversationFlow &&
                       (set != null || profile.AnimationSet == null || effectiveSet == profile.AnimationSet) &&
                       (config != null || profile.Config == null || effectiveConfig == profile.Config);
            }

            void Apply()
            {
                if (controller == null)
                    controller = Undo.AddComponent<ConvaiBodyAnimationController>(character.gameObject);

                // Content assignment first: the setup service only assigns the shipped default when
                // nothing is resolved, so an explicitly named asset must already be in place or the
                // service would add the default on top of it.
                fieldsWritten &= WriteFields(controller, contentWrites, "Configure Convai Body Animation", notes);
                WriteOwnProfile(controller, set, config, notes);

                BodyAnimationSetupResult result = BodyAnimationSetupService.Apply(
                    controller, new BodyAnimationSetupOptions { IncludeMovement = request.IncludeMovement });
                notes.AddRange(result.Notes);

                ConvaiNavMeshLocomotion locomotion = FindLocomotion(controller);
                if (movementWrites.Count > 0)
                {
                    if (locomotion != null)
                        fieldsWritten &= WriteFields(locomotion, movementWrites, "Configure Convai Body Animation", notes);
                    else
                        notes.Add(
                            "Movement settings were requested, but this character has no movement " +
                            "component, so they were not written. Call again with includeMovement true.");
                }
            }
        }

        // ------------------------------------------------------------------ diagnose

        public static object Diagnose(DiagnoseBodyAnimationRequest request)
        {
            request ??= new DiagnoseBodyAnimationRequest();
            if (!ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, true,
                    out ConvaiCharacter character, out string error))
                return Envelope(false, error, new { code = ConvaiMcpResolvers.CharacterErrorCode });

            long characterId = ConvaiMcpEntityRef.ToToolId(character.gameObject);
            ConvaiBodyAnimationReport report = ConvaiBodyAnimationReport.For(character.gameObject);

            if (!report.IsPresent)
            {
                return Envelope(true, $"'{character.gameObject.name}' has no Body Animation component yet.",
                    new
                    {
                        present = false,
                        readiness = new
                        {
                            state = nameof(ConvaiCapabilityReadiness.NotInstalled),
                            isWorking = false,
                            blocker = string.Empty
                        },
                        characterInstanceId = characterId,
                        issues = new[]
                        {
                            CharacterIssue("BODY_ANIMATION_COMPONENT_MISSING", "Error",
                                "This character has no Body Animation component, so it will stand " +
                                $"perfectly still — no idle, no talking gestures. Add it with " +
                                $"{AddComponentMenuPath}, which is the only required step.",
                                character.gameObject.name, characterId, characterId, true, ConfigureTool)
                        },
                        nextSteps = new[]
                        {
                            $"Add Body Animation to '{character.gameObject.name}' — {AddComponentMenuPath}, " +
                            "or call Convai.ConfigureBodyAnimation.",
                            "Then run Convai.DiagnoseBodyAnimation again to confirm the rig can drive it."
                        }
                    });
            }

            long componentId = ConvaiMcpEntityRef.ToToolId(report.Controller);
            ConvaiCapabilityReadiness state = report.State;

            return Envelope(
                true,
                state switch
                {
                    ConvaiCapabilityReadiness.Working =>
                        $"Convai Body Animation is working on '{character.gameObject.name}'.",
                    ConvaiCapabilityReadiness.Inert =>
                        $"Convai Body Animation is on '{character.gameObject.name}' but has no " +
                        "animation content, so the character stays still.",
                    _ => $"Convai Body Animation cannot run on '{character.gameObject.name}' yet."
                },
                new
                {
                    present = true,
                    readiness = new
                    {
                        state = state.ToString(),
                        isWorking = report.IsWorking,
                        blocker = report.Blocker,
                        message = ReadinessMessage(state, report.Preflight)
                    },
                    characterInstanceId = characterId,
                    componentInstanceId = componentId,
                    checks = DescribeChecks(report.Preflight),
                    issues = DescribeIssues(report, componentId, characterId),
                    rig = DescribeRig(report),
                    content = DescribeContentSummary(report),
                    personality = DescribePersonality(report),
                    movement = DescribeMovement(report),
                    features = DescribeFeatures(report),
                    runtime = DescribeRuntime(report, request.IncludeRuntimeState),
                    nextSteps = BuildNextSteps(report)
                });
        }

        // ------------------------------------------------------------------ inspect content

        public static object InspectContent(InspectBodyAnimationContentRequest request)
        {
            request ??= new InspectBodyAnimationContentRequest();

            ConvaiBodyAnimationSet set;
            string resolvedVia;
            int usedBy = 0;

            if (!string.IsNullOrWhiteSpace(request.AnimationSetAssetPath))
            {
                set = AssetDatabase.LoadAssetAtPath<ConvaiBodyAnimationSet>(request.AnimationSetAssetPath);
                if (set == null)
                    return Envelope(false,
                        $"No Animation Set exists at '{request.AnimationSetAssetPath}'. Create one with " +
                        $"the Create Animation Set wizard in {EditorWindowMenuPath}.",
                        new { code = "INVALID_ASSET" });

                resolvedVia = "Animation Set asset path";
            }
            else
            {
                if (!ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, true,
                        out ConvaiCharacter character, out string error))
                    return Envelope(false, error, new { code = ConvaiMcpResolvers.CharacterErrorCode });

                ConvaiBodyAnimationReport report = ConvaiBodyAnimationReport.For(character.gameObject);
                if (!report.IsPresent)
                    return Envelope(true, $"'{character.gameObject.name}' has no Body Animation component yet.",
                        new
                        {
                            hasContent = false,
                            nextSteps = new[]
                            {
                                $"Add Body Animation to '{character.gameObject.name}' — {AddComponentMenuPath}, " +
                                "or call Convai.ConfigureBodyAnimation."
                            }
                        });

                set = report.Set;
                resolvedVia = report.Input.HasProfileAsset ? "Profile" : "Animation Set field";
                if (set != null) usedBy = BodyAnimationUsage.CountUsing(set);

                if (set == null)
                    return Envelope(true,
                        $"'{character.gameObject.name}' has Body Animation but no animation content assigned.",
                        new
                        {
                            hasContent = false,
                            nextSteps = new[]
                            {
                                "Call Convai.ConfigureBodyAnimation to assign the animation content " +
                                "this project has, or — if it has none yet — import the Convai " +
                                "samples, or build your own with the Create Animation Set wizard in " +
                                $"{EditorWindowMenuPath}."
                            }
                        });
            }

            int filledSlots = ConvaiBodyAnimationReport.CountFilledLocomotionSlots(set);
            var setIssues = new List<BodyAnimationFinding>(8);
            set.CollectFindings(setIssues);

            return Envelope(
                true,
                $"'{set.DisplayName}' authors {set.Actions.Count} action(s) and fills " +
                $"{filledSlots} of {BodyAnimationContentCoverage.TotalSlots} locomotion slots.",
                new
                {
                    hasContent = true,
                    animationSetName = set.DisplayName,
                    animationSetAssetPath = AssetDatabase.GetAssetPath(set),
                    resolvedVia,
                    usedByCharacterCount = usedBy,
                    pools = DescribePools(set),
                    actions = DescribeActions(set),
                    locomotion = DescribeLocomotionCoverage(set, filledSlots),
                    pointing = DescribePointing(set),
                    upperBodyMask = DescribeMask(set),
                    issues = DescribeSetIssues(setIssues),
                    nextSteps = BuildContentNextSteps(set, setIssues)
                });
        }

        // ------------------------------------------------------------------ tune personality

        /// <summary>
        ///     Tunes the character's personality, making the config its own first.
        /// </summary>
        /// <remarks>
        ///     A Body Animation Config can be shared by many characters at once, so writing to the
        ///     one a character happens to resolve would silently retune every other character using
        ///     it. This tool therefore copies the shared config for the named character before
        ///     changing anything — the same <em>Make Unique For This Character</em> command the
        ///     inspector offers, through the same code. It duplicates an asset that already exists;
        ///     it never authors one from scratch, and it is the only tool in this module that
        ///     writes to disk at all.
        /// </remarks>
        public static object Tune(TuneBodyAnimationPersonalityRequest request)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                return AuthoringFailure.Create("PLAY_MODE_ACTIVE", PlayModeRefusal).ToResponse();

            request ??= new TuneBodyAnimationPersonalityRequest();
            if (!ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, true,
                    out ConvaiCharacter character, out string error))
                return AuthoringFailure.Create(ConvaiMcpResolvers.CharacterErrorCode, error).ToResponse();

            ConvaiBodyAnimationReport report = ConvaiBodyAnimationReport.For(character.gameObject);
            if (!report.IsPresent)
                return AuthoringFailure.Create("BODY_ANIMATION_COMPONENT_MISSING", $"'{character.gameObject.name}' has no Body Animation component, so there is no " +
                    "personality to tune.", new { addComponentMenuPath = AddComponentMenuPath }).ToResponse();

            ConvaiBodyAnimationConfig config = report.Config;
            if (config == null)
                return AuthoringFailure.Create("NO_CONFIG_ASSET", $"'{character.gameObject.name}' has no Body Animation Config, so it runs on the " +
                    "SDK's built-in defaults and there is no asset to tune. Setup does not create one " +
                    "on its own, so no character owns settings it never changed: press Give This " +
                    "Character Its Own Settings on the Body Animation component's Personality " +
                    "section, or assign a Config to the component yourself.", new { // Deliberately not the configure tool. It leaves the config empty by design,
                        // so naming it here sent the caller to something that could never help.
                        inspectorAction = "Body Animation → Personality → Give This Character Its Own Settings",
                    createAssetMenuPath = "Create → Convai → Embodiment → Body Animation Config" }).ToResponse();

            if (!TryResolveArchetype(request.Archetype, out BodyAnimationArchetype archetype, out bool hasArchetype))
                return AuthoringFailure.Create("INVALID_ARCHETYPE", $"'{request.Archetype}' is not a Convai body animation archetype.", new { validArchetypes = ArchetypeNames() }).ToResponse();

            // The same ownership rule the inspector's own notice reads, so the tool and the editor
            // cannot disagree about whether a config is safe to tune in place.
            BodyAnimationPersonality.DescribeOwnership(
                config, out bool shipsWithSdk, out int sharedBy, out bool willCopy);
            List<string> otherCharacters = sharedBy > 1
                ? BodyAnimationUsage.NamesOfOthersUsing(config, report.Controller)
                : new List<string>(0);

            List<string> changes = PlanPersonalityChanges(config, request, hasArchetype, archetype);
            var warnings = new List<string>(2);

            if (request.KeepsBusyWhenAlone == true &&
                !report.Input.FeatureAvailability.AmbientActivities.HasContent)
            {
                warnings.Add(
                    $"{BodyAnimationConfigLabels.ForField(BodyAnimationPersonality.AmbientEnabledField)} was turned on, but this character's animation set tags no " +
                    "action as Ambient, so it has nothing to perform yet. Tag an activity clip in " +
                    $"{EditorWindowMenuPath}'s Content mode.");
            }


            if (request.DryRun)
            {
                bool needsConsent = willCopy && !request.MakeConfigUnique;
                return Result.Success("Previewed the personality change.", true, !needsConsent,
                    changes: changes,
                    blockers: needsConsent
                        ? new object[] { "Copying the shared or SDK-shipped config requires makeConfigUnique." }
                        : Array.Empty<object>(),
                    requiredInputs: needsConsent ? new[] { "makeConfigUnique" } : Array.Empty<string>(),
                    warnings: warnings, character: character.gameObject, component: report.Controller,
                    affectedInstanceIds: new[] { ConvaiMcpEntityRef.ToToolId(config) },
                    details: new
                {
                    current = DescribePersonalityValues(config),
                    sharing = new
                    {
                        configName = config.name,
                        configAssetPath = AssetDatabase.GetAssetPath(config),
                        sharedByCharacterCount = sharedBy,
                        otherCharacters,
                        shipsWithSdk,
                        willCopyConfig = willCopy,
                        message = shipsWithSdk
                            ? "This is the animation config the SDK ships, so it is not tuned in " +
                              $"place — a copy will be made for '{character.gameObject.name}' under " +
                              "Assets. Editing the shipped one would change the default every future " +
                              "character inherits, and the next package update would overwrite it."
                            : willCopy
                                ? $"This config is shared by {sharedBy} characters in the open scenes. A " +
                                  $"private copy will be made for '{character.gameObject.name}' first, so " +
                                  "the others are left exactly as they are."
                                : "Only this character uses this config, so it is tuned in place and no " +
                                  "copy is needed."
                    }
                }, nextSteps: willCopy
                        ? new[]
                        {
                            "Call Convai.TuneBodyAnimationPersonality again with dryRun false and " +
                            "makeConfigUnique true to copy the config and apply these values."
                        }
                        : new[]
                        {
                            "Call Convai.TuneBodyAnimationPersonality again with dryRun false to apply " +
                            "these values."
                        }).ToResponse();
            }

            if (willCopy && !request.MakeConfigUnique)
            {
                return AuthoringFailure.Create("CONFIG_SHARED_CONSENT_REQUIRED", shipsWithSdk
                        ? $"'{config.name}' is the animation config the SDK ships, so it is not " +
                          "edited in place — every character that uses it would change, and the " +
                          "next package update would overwrite the change."
                        : $"'{config.name}' is shared by {sharedBy} characters in the open scenes, so " +
                          "changing it would retune all of them.", new { configName = config.name,
                    configAssetPath = AssetDatabase.GetAssetPath(config),
                    sharedByCharacterCount = sharedBy,
                    shipsWithSdk,
                    otherCharacters }, nextSteps: new[]
                        {
                            "Call again with makeConfigUnique true to give " +
                            $"'{character.gameObject.name}' its own copy of the config and tune only " +
                            "that character.",
                            "The other characters keep the shared config exactly as it is."
                        }).ToResponse();
            }

            var notes = new List<string>(3);
            string configAssetPath = AssetDatabase.GetAssetPath(config);
            string profileAssetPath = string.Empty;

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                if (willCopy)
                {
                    if (!BodyAnimationPersonality.TryMakeUnique(config, report.Controller,
                            out BodyAnimationMakeUniqueResult copy))
                    {
                        Undo.RevertAllDownToGroup(group);
                        return AuthoringFailure.Create("MAKE_UNIQUE_FAILED", copy.FailureReason).ToResponse();
                    }

                    config = copy.Config;
                    configAssetPath = copy.ConfigAssetPath;
                    profileAssetPath = copy.ProfileAssetPath;
                    notes.Add(shipsWithSdk
                        ? $"Copied the SDK's shipped config to '{configAssetPath}' for " +
                          $"'{character.gameObject.name}' alone, leaving the shipped one untouched."
                        : $"Copied the shared config to '{configAssetPath}' for " +
                          $"'{character.gameObject.name}' alone.");
                    if (!string.IsNullOrEmpty(profileAssetPath))
                        notes.Add(
                            $"Gave it a profile of its own at '{profileAssetPath}', so the character " +
                            "actually reads the new config.");
                }

                if (hasArchetype) BodyAnimationPersonality.Apply(config, archetype);
                BodyAnimationPersonality.Write(config, request.HowExpressive, request.HowCalm,
                    request.KeepsBusyWhenAlone, request.HowOftenSeconds);

                Undo.SetCurrentGroupName("Tune Convai Body Animation Personality");
                Undo.CollapseUndoOperations(group);
                AssetDatabase.SaveAssets();
            }
            catch (Exception exception)
            {
                Undo.RevertAllDownToGroup(group);
                return AuthoringFailure.Create("AUTHORING_FAILED", exception.Message).ToResponse();
            }

            var affectedInstanceIds = new List<long> { ConvaiMcpEntityRef.ToToolId(config) };
            if (!string.IsNullOrEmpty(profileAssetPath))
            {
                var profile = AssetDatabase.LoadAssetAtPath<ConvaiBodyAnimationProfile>(profileAssetPath);
                affectedInstanceIds.Add(ConvaiMcpEntityRef.ToToolId(profile));
            }

            return Result.Success("Tuned this character's personality.", false, true,
                changes: changes, notes: notes, warnings: warnings,
                character: character.gameObject, component: report.Controller,
                affectedInstanceIds: affectedInstanceIds,
                details: new
            {
                current = DescribePersonalityValues(config),
                sharing = new
                {
                    configName = config.name,
                    configAssetPath,
                    profileAssetPath,
                    sharedByCharacterCount = BodyAnimationPersonality.CountCharactersUsing(config),
                    copiedForThisCharacter = willCopy,
                    message = shipsWithSdk
                        ? "This character now has its own config under Assets; the SDK's shipped one " +
                          "is untouched, so other characters and the next package update are unaffected."
                        : willCopy
                            ? "This character now has its own config; the characters that shared the " +
                              "old one are untouched."
                            : "Only this character uses this config, so nothing else changed."
                }
            }, nextSteps: new[]
                {
                    "Enter Play Mode and talk to the character to feel the change.",
                    "Run Convai.DiagnoseBodyAnimation to confirm the values that landed."
                }).ToResponse();
        }

        // ------------------------------------------------------------------ configure helpers

        /// <summary>One optional setting: how to tell whether it already holds, and how to write it.</summary>
        /// <remarks>
        ///     Preview and apply walk this same list, so a previewed change and an applied one
        ///     cannot drift apart — the failure mode where "previews by default" quietly stops
        ///     meaning anything.
        /// </remarks>
        private readonly struct FieldWrite
        {
            internal FieldWrite(
                string property, string label, Predicate<SerializedProperty> holds, Action<SerializedProperty> write)
            {
                Property = property;
                Label = label;
                Holds = holds;
                Write = write;
            }

            internal string Property { get; }
            internal string Label { get; }
            internal Predicate<SerializedProperty> Holds { get; }
            internal Action<SerializedProperty> Write { get; }
        }

        private static List<FieldWrite> BuildContentWrites(ConvaiBodyAnimationProfile profile)
        {
            var fields = new List<FieldWrite>(1);

            if (profile != null)
            {
                fields.Add(new FieldWrite("profile",
                    $"{BodyAnimationEditorStrings.ProfileField.text}: '{profile.name}'",
                    property => (ConvaiBodyAnimationProfile)property.objectReferenceValue == profile,
                    property => property.objectReferenceValue = profile));
            }

            return fields;
        }

        /// <summary>
        ///     Whether a requested set or config differs from what the character reads once the
        ///     requested profile (if any) is in place. Such a request lands in a new profile of the
        ///     character's own: an existing profile asset may be shared or shipped, so it is never
        ///     written.
        /// </summary>
        private static bool NeedsOwnProfile(
            ConvaiBodyAnimationController controller,
            ConvaiBodyAnimationProfile profile,
            ConvaiBodyAnimationSet set,
            ConvaiBodyAnimationConfig config)
        {
            if (set == null && config == null) return false;

            ConvaiBodyAnimationSet currentSet = profile != null && profile.AnimationSet != null
                ? profile.AnimationSet
                : BodyAnimationSetupService.ResolveAssignedSet(controller);
            ConvaiBodyAnimationConfig currentConfig = profile != null && profile.Config != null
                ? profile.Config
                : BodyAnimationSetupService.ResolveAssignedConfig(controller);
            return (set != null && set != currentSet) || (config != null && config != currentConfig);
        }

        private static void WriteOwnProfile(
            ConvaiBodyAnimationController controller,
            ConvaiBodyAnimationSet set,
            ConvaiBodyAnimationConfig config,
            List<string> notes)
        {
            if (!NeedsOwnProfile(controller, null, set, config)) return;

            // A character with no set yet takes the shipped one here: setup only assigns default
            // content when no set resolves, and would otherwise replace this profile and drop the
            // requested config.
            ConvaiBodyAnimationSet profileSet = set != null
                ? set
                : BodyAnimationSetupService.ResolveAssignedSet(controller);
            if (profileSet == null)
            {
                ConvaiBodyAnimationProfile shipped = BodyAnimationSetupService.TryLoadDefaultProfile();
                if (shipped != null) profileSet = shipped.AnimationSet;
            }

            if (!BodyAnimationSetupService.TryAssignOwnProfile(
                    controller,
                    profileSet,
                    config != null ? config : BodyAnimationSetupService.ResolveAssignedConfig(controller),
                    out string assetPath, out string failureReason))
                throw new InvalidOperationException(failureReason);

            notes.Add($"Saved the requested Animation Set and Config in '{assetPath}', a profile for " +
                      $"'{controller.gameObject.name}' alone, so no shared profile was changed.");
        }

        private static List<FieldWrite> BuildMovementWrites(ConfigureBodyAnimationRequest request)
        {
            var fields = new List<FieldWrite>(5);

            if (request.SpeedProfile.HasValue)
            {
                int value = (int)request.SpeedProfile.Value;
                fields.Add(new FieldWrite("_speedProfile",
                    $"{BodyAnimationEditorStrings.SpeedModeLabel.text}: {request.SpeedProfile.Value}",
                    property => property.enumValueIndex == value,
                    property => property.enumValueIndex = value));
            }

            AddFloat(fields, request.AutoJogDistanceMeters, "_autoJogDistance", BodyAnimationEditorStrings.JogBeyondLabel.text, "");
            AddFloat(fields, request.MinJogDistanceMeters, "_minJogDistance", BodyAnimationEditorStrings.NeverJogUnderLabel.text, "");
            AddFloat(fields, request.AccelerationMetersPerSecondSquared, "_acceleration", BodyAnimationEditorStrings.AccelerationLabel.text, "m/s²");
            AddFloat(fields, request.RotationDegreesPerSecond, "_rotationDegreesPerSecond",
                BodyAnimationEditorStrings.RotationSpeedLabel.text, "°/s");

            return fields;
        }

        private static void AddFloat(
            List<FieldWrite> fields, float? requested, string property, string label, string unit)
        {
            if (!requested.HasValue) return;

            float value = requested.Value;
            fields.Add(new FieldWrite(property, $"{label}: {value}{unit}",
                candidate => Mathf.Approximately(candidate.floatValue, value),
                candidate => candidate.floatValue = value));
        }

        /// <summary>
        ///     What the setup service will repair, taken from its own preflight rather than
        ///     re-derived — a preview that predicts the service by copying its rules is the second
        ///     source of truth this whole design exists to avoid.
        /// </summary>
        private static void PlanSetupChanges(
            ConvaiBodyAnimationController controller, bool includeMovement, List<string> changes)
        {
            if (controller == null)
            {
                // There is no controller to run a preflight against yet, so this is the one branch
                // that has to answer for the service — and it must answer the same question, not
                // assume content exists. Promising to assign content that is not in the project is
                // exactly the second source of truth described above.
                changes.Add(BodyAnimationSetupService.TryLoadDefaultProfile() != null
                    ? "Assign the animation content in this project (idle, talk, gestures, pointing, walking)"
                    : "Add the component only — this project has no animation clips yet, so there is "
                      + "none to assign");
                if (includeMovement) changes.Add("Add movement so the character can walk, jog, turn and stop");
                return;
            }

            BodyAnimationPreflight preflight = BodyAnimationSetupService.Inspect(controller);
            IReadOnlyList<ConvaiSetupFinding> checks = preflight.Checks;
            if (checks == null) return;

            for (int i = 0; i < checks.Count; i++)
            {
                ConvaiSetupFinding check = checks[i];
                if (check.Severity != ConvaiModuleFindingSeverity.Warning) continue;
                changes.Add($"Set up {check.Title.ToLowerInvariant()} — {check.Message}");
            }

            if (includeMovement && FindLocomotion(controller) == null)
                changes.Add("Add movement so the character can walk, jog, turn and stop");
        }

        private static void PlanFieldChanges(
            ConvaiBodyAnimationController controller, List<FieldWrite> fields, List<string> changes)
        {
            SerializedObject serialized = controller != null ? new SerializedObject(controller) : null;
            for (int i = 0; i < fields.Count; i++)
            {
                SerializedProperty property = serialized?.FindProperty(fields[i].Property);
                if (property != null && fields[i].Holds(property)) continue;
                changes.Add($"Set {fields[i].Label}");
            }
        }

        private static void PlanMovementChanges(
            ConvaiBodyAnimationController controller,
            ConfigureBodyAnimationRequest request,
            List<FieldWrite> fields,
            List<string> changes,
            List<string> notes)
        {
            if (fields.Count == 0) return;

            ConvaiNavMeshLocomotion locomotion = controller != null ? FindLocomotion(controller) : null;
            if (locomotion == null && !request.IncludeMovement)
            {
                notes.Add(
                    "Movement settings were named, but this character has no movement component and " +
                    "includeMovement is off, so they cannot be written. Set includeMovement to true.");
                return;
            }

            SerializedObject serialized = locomotion != null ? new SerializedObject(locomotion) : null;
            for (int i = 0; i < fields.Count; i++)
            {
                SerializedProperty property = serialized?.FindProperty(fields[i].Property);
                if (property != null && fields[i].Holds(property)) continue;
                changes.Add($"Set {fields[i].Label}");
            }
        }

        private static bool WriteFields(
            UnityEngine.Object target, List<FieldWrite> fields, string undoName, List<string> notes)
        {
            if (fields.Count == 0) return true;

            Undo.RecordObject(target, undoName);
            var serialized = new SerializedObject(target);
            bool written = true;
            for (int i = 0; i < fields.Count; i++)
            {
                SerializedProperty property = serialized.FindProperty(fields[i].Property);
                if (property == null)
                {
                    written = false;
                    notes.Add($"This character has no {fields[i].Label} setting to write.");
                    continue;
                }

                fields[i].Write(property);
            }

            serialized.ApplyModifiedProperties();
            return written;
        }

        private static Result ConfigureResponse(
            bool dryRun,
            ConvaiCharacter character,
            ConvaiBodyAnimationController controller,
            List<string> changes,
            List<string> notes, bool fieldsWritten, bool movementUnavailable)
        {
            ConvaiBodyAnimationReport report = ConvaiBodyAnimationReport.For(controller);
            ConvaiCapabilityReadiness state = report.State;
            var blockers = new List<object>();
            if (!string.IsNullOrEmpty(report.Blocker))
                blockers.Add(new { code = "BODY_ANIMATION_BLOCKED", message = report.Blocker });
            if (movementUnavailable)
                blockers.Add(new { code = "MOVEMENT_COMPONENT_MISSING", message = "Movement settings require a movement component. Call again with includeMovement true." });

            var nextSteps = new List<string>(3);
            if (!string.IsNullOrEmpty(report.Blocker)) nextSteps.Add(report.Blocker);
            if (dryRun && changes.Count > 0)
                nextSteps.Add(
                    "Call Convai.ConfigureBodyAnimation again with dryRun false to apply these changes.");
            if (!dryRun && state == ConvaiCapabilityReadiness.Inert)
            {
                // The setup that just ran did everything it could. Sending the caller to the
                // diagnostic, or to a content listing with no content behind it, would confirm what
                // this response already said instead of moving anything forward.
                nextSteps.Add(
                    "Give this character animation clips: import the Convai samples, or build an "
                    + $"Animation Set from your own clip folder with Create Animation Set in {EditorWindowMenuPath}.");
                nextSteps.Add(
                    "Then call Convai.ConfigureBodyAnimation again to assign it, or drop the set on "
                    + "the component's Animation Set field.");
            }
            else if (!dryRun)
            {
                nextSteps.Add("Run Convai.DiagnoseBodyAnimation to confirm the character is ready.");
                nextSteps.Add(
                    "Run Convai.InspectBodyAnimationContent to see the gestures this character can play " +
                    "and the names PlayAction takes.");
            }

            return Result.Success(dryRun ? "Previewed the Convai Body Animation setup." : "Configured Convai Body Animation.",
                dryRun, fieldsWritten, changes, notes: notes,
                blockers: blockers, requiredInputs: movementUnavailable ? new[] { "includeMovement" } : Array.Empty<string>(),
                readiness: new Readiness(state.ToString(), report.IsWorking, report.Blocker, ReadinessMessage(state, report.Preflight)),
                character: character.gameObject, component: controller,
                affectedInstanceIds: new[] { ConvaiMcpEntityRef.ToToolId(character.gameObject) },
                details: new
                {
                    checks = DescribeChecks(report.Preflight),
                    movement = DescribeMovement(report)
                }, nextSteps: nextSteps);
        }

        private static bool TryResolveAsset<T>(string path, string label, out T asset, out string error)
            where T : UnityEngine.Object
        {
            asset = null;
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(path)) return true;

            asset = AssetDatabase.LoadAssetAtPath<T>(path);
            if (asset != null) return true;

            error = $"No {label} exists at '{path}'. This tool never creates one — create it yourself, " +
                    $"or leave the path empty to use the SDK's shipped content.";
            return false;
        }

        private static ConvaiSetupFinding FindCheck(BodyAnimationPreflight preflight, string id)
        {
            IReadOnlyList<ConvaiSetupFinding> checks = preflight.Checks;
            if (checks == null) return default;

            for (int i = 0; i < checks.Count; i++)
                if (string.Equals(checks[i].Id, id, StringComparison.Ordinal))
                    return checks[i];

            return default;
        }

        private static ConvaiNavMeshLocomotion FindLocomotion(ConvaiBodyAnimationController controller)
            => controller != null ? FindLocomotion(controller.transform) : null;

        private static ConvaiNavMeshLocomotion FindLocomotion(Transform controller)
        {
            if (controller == null) return null;

            ConvaiNavMeshLocomotion locomotion = controller.GetComponentInParent<ConvaiNavMeshLocomotion>(true);
            return locomotion != null
                ? locomotion
                : controller.GetComponentInChildren<ConvaiNavMeshLocomotion>(true);
        }

        // ------------------------------------------------------------------ diagnose helpers

        /// <summary>
        ///     Why the character is in this state, and the one thing to do about it.
        /// </summary>
        /// <remarks>
        ///     The needs-content answer depends on whether the project has content to assign, which
        ///     is why the preflight is passed in rather than the state alone. Telling a caller to
        ///     run the configure tool when there is nothing for it to assign sends it back to the
        ///     tool that just said so.
        /// </remarks>
        private static string ReadinessMessage(
            ConvaiCapabilityReadiness state, BodyAnimationPreflight preflight) => state switch
        {
            ConvaiCapabilityReadiness.NotInstalled =>
                "This character has no Body Animation component, so it stands perfectly still.",
            ConvaiCapabilityReadiness.Blocked =>
                "The component is here, but something about the rig or the project stops it running. " +
                "Fix the blocker below — no amount of content will help until it is resolved.",
            ConvaiCapabilityReadiness.Inert => preflight.NeedsContent
                ? "The component is here and the rig is fine, but this project has no animation clips "
                  + "yet, so there is nothing to play. Import the Convai samples, or build an "
                  + "Animation Set from your own clip folder with Create Animation Set in the Body "
                  + "Animation editor."
                : "The component is here and the rig is fine, but no animation content is assigned, "
                  + "so there is nothing to play. Call Convai.ConfigureBodyAnimation to assign the "
                  + "content this project has.",
            _ =>
                "Set up and running. Any behavior listed below as needing content is a missing clip " +
                "on this character's animation set, not a setup problem."
        };

        private static object[] DescribeChecks(BodyAnimationPreflight preflight) =>
            ConvaiMcpAuthoringRun.DescribeChecks(preflight.Checks);

        private static object[] DescribeIssues(
            in ConvaiBodyAnimationReport report, long componentId, long characterId)
        {
            List<ConvaiSetupFinding> findings = report.Findings;
            var issues = new List<object>(findings.Count);

            for (int i = 0; i < findings.Count; i++)
            {
                ConvaiSetupFinding finding = findings[i];
                if (finding.Severity == ConvaiModuleFindingSeverity.Ok) continue;

                issues.Add(CharacterIssue(
                    finding.Id,
                    finding.Severity.ToString(),
                    finding.Message,
                    finding.Title,
                    componentId,
                    characterId,
                    CanBeFixedNow(finding),
                    ConfigureTool));
            }

            return issues.ToArray();
        }

        /// <summary>
        ///     Whether a finding's repair can actually run right now, rather than merely existing.
        /// </summary>
        /// <remarks>
        ///     <c>autoFixable</c> is a promise to an unattended caller, so it has to answer for the
        ///     project as it stands. Assigning default content is the one repair whose success
        ///     depends on something outside this character: with no animation content anywhere, it
        ///     has nothing to assign and would report a note instead of a change.
        /// </remarks>
        private static bool CanBeFixedNow(in ConvaiSetupFinding finding) =>
            finding.IsFixable &&
            (finding.Id != BodyAnimationFindingIds.NoSet || BodyAnimationSetupService.TryLoadDefaultProfile() != null);

        private static object DescribeRig(in ConvaiBodyAnimationReport report)
        {
            BodyAnimationTroubleshooterInput input = report.Input;
            bool calibrated = !Mathf.Approximately(input.RigMotionScale, 1f);

            return new
            {
                hasAnimator = input.HasAnimator,
                isHumanoid = input.IsHumanoid,
                animatorName = report.Animator != null ? report.Animator.name : string.Empty,
                avatarName = report.Animator != null && report.Animator.avatar != null
                    ? report.Animator.avatar.name
                    : string.Empty,
                motionScale = input.RigMotionScale,
                calibrated,
                applyRootMotion = input.ApplyRootMotion,
                hasAnimatorController = input.HasAnimatorController,
                message = !input.HasAnimator
                    ? "No Animator was found on this character, so body animation cannot run at all. " +
                      "Add an Animator with a Humanoid avatar."
                    : !input.IsHumanoid
                        ? "This character's avatar is not Humanoid, so body animation cannot map its " +
                          "bones. Set the model's Rig → Animation Type to Humanoid in its import settings."
                        : calibrated
                            ? $"This rig measures {input.RigMotionScale:F2}x the animation content's " +
                              "reference scale, so walk and jog speeds and stop distances are " +
                              "calibrated automatically — nothing to do. If the feet still slide, " +
                              $"re-measure the clips with {MeasureClipsLocation}."
                            : "This rig matches the animation content's reference scale, so no speed " +
                              "correction is needed."
            };
        }

        private static object DescribeContentSummary(in ConvaiBodyAnimationReport report)
        {
            ConvaiBodyAnimationSet set = report.Set;
            if (set == null)
            {
                return new
                {
                    hasContent = false,
                    message = "No Animation Set is resolved, so this character has nothing to play. " +
                              "Call Convai.ConfigureBodyAnimation to assign the animation content " +
                              "this project has, or import the Convai samples if it has none yet."
                };
            }

            BodyAnimationFeatureAvailability availability = report.Input.FeatureAvailability;
            int filled = ConvaiBodyAnimationReport.CountFilledLocomotionSlots(set);

            return new
            {
                hasContent = true,
                animationSetName = set.DisplayName,
                animationSetAssetPath = AssetDatabase.GetAssetPath(set),
                resolvedVia = report.Input.HasProfileAsset ? "Profile" : "Animation Set field",
                summary =
                    $"Idle {availability.IdleVariantCount}, Talk {availability.TalkVariantCount}, " +
                    $"Listen {set.Listens.Count}, Think {set.Thinks.Count}, " +
                    $"Actions {set.Actions.Count}, Locomotion {filled}/{BodyAnimationContentCoverage.TotalSlots}",
                message = "Call Convai.InspectBodyAnimationContent for the full inventory, including " +
                          "the action names PlayAction takes."
            };
        }

        private static object DescribePersonality(in ConvaiBodyAnimationReport report)
        {
            ConvaiBodyAnimationConfig config = report.Config;
            if (config == null)
            {
                return new
                {
                    usingSdkDefaults = true,
                    message = "No Body Animation Config is assigned, so this character runs on the " +
                              "SDK's built-in defaults — which work. Assign one to give it a " +
                              "personality of its own."
                };
            }

            int sharedBy = BodyAnimationPersonality.CountCharactersUsing(config);
            return new
            {
                usingSdkDefaults = false,
                configName = config.name,
                configAssetPath = AssetDatabase.GetAssetPath(config),
                howExpressive = config.GestureLiveliness,
                howCalm = config.Calmness,
                keepsBusyWhenAlone = config.EnableAmbientActivities,
                howOftenSeconds = config.AmbientIntervalSeconds,
                archetype = MatchingArchetypeName(config),
                sharedByCharacterCount = sharedBy,
                message = sharedBy > 1
                    ? $"This config is shared by {sharedBy} characters in the open scenes, so changing " +
                      "it changes all of them. Convai.TuneBodyAnimationPersonality copies it for this " +
                      "character first."
                    : "Only this character uses this config, so it can be tuned freely."
            };
        }

        private static object DescribeMovement(in ConvaiBodyAnimationReport report)
        {
            ConvaiNavMeshLocomotion locomotion = FindLocomotion(report.Controller);
            if (locomotion == null)
            {
                return new
                {
                    present = false,
                    message = "This character has no movement component, so it idles, talks, gestures " +
                              "and points in place. That is a complete setup — plenty of characters " +
                              "should never move. Call Convai.ConfigureBodyAnimation with " +
                              "includeMovement true to let it walk."
                };
            }

            var serialized = new SerializedObject(locomotion);
            bool controllerPresent = report.IsPresent;

            return new
            {
                present = true,
                speedProfile = ((LocomotionSpeedProfile)serialized.FindProperty("_speedProfile").enumValueIndex)
                    .ToString(),
                autoJogDistanceMeters = serialized.FindProperty("_autoJogDistance").floatValue,
                minJogDistanceMeters = serialized.FindProperty("_minJogDistance").floatValue,
                accelerationMetersPerSecondSquared = serialized.FindProperty("_acceleration").floatValue,
                rotationDegreesPerSecond = serialized.FindProperty("_rotationDegreesPerSecond").floatValue,
                componentWalkSpeed = locomotion.WalkSpeed,
                componentJogSpeed = locomotion.JogSpeed,
                speedSource = controllerPresent
                    ? "The animation content's measured clip speeds, falling back to the Body Animation " +
                      "config's Walk Speed and Jog Speed for unanalyzed clips. The controller pushes " +
                      "them to the component when it builds, which is what keeps the feet from sliding."
                    : "The component's defaults (walk 1.2 m/s, jog 2.6 m/s), since no Body Animation " +
                      "controller is present to set them. Scripts can call ConfigureSpeeds.",
                message = "Walking, jogging, animated turns and stops are available. A scene with no " +
                          "baked NavMesh still idles, talks and gestures — only movement needs one."
            };
        }

        private static object[] DescribeFeatures(in ConvaiBodyAnimationReport report)
        {
            List<ConvaiBodyAnimationFeature> features = ConvaiBodyAnimationFeatures.Describe(report.Input);
            var described = new object[features.Count];

            for (int i = 0; i < features.Count; i++)
            {
                described[i] = new
                {
                    name = features[i].Name,
                    state = features[i].State.ToString(),
                    enabled = features[i].Enabled,
                    hasContent = features[i].HasContent,
                    settingLabel = features[i].SettingLabel,
                    message = features[i].Message
                };
            }

            return described;
        }

        private static object DescribeRuntime(in ConvaiBodyAnimationReport report, bool include)
        {
            ConvaiBodyAnimationController controller = report.Controller;
            if (!include || !EditorApplication.isPlaying || controller == null ||
                !controller.isActiveAndEnabled)
                return null;

            BodyAnimationSnapshot snapshot = controller.CaptureSnapshot();

            var layers = new List<object>(snapshot.Layers.Count);
            for (int i = 0; i < snapshot.Layers.Count; i++)
            {
                BodyAnimationLayerSnapshot layer = snapshot.Layers[i];
                layers.Add(new
                {
                    name = layer.Name,
                    state = layer.State,
                    clip = layer.Clip,
                    weight = layer.FinalWeight
                });
            }

            var trace = new List<object>(snapshot.RecentTrace.Count);
            for (int i = 0; i < snapshot.RecentTrace.Count; i++)
            {
                trace.Add(new
                {
                    time = snapshot.RecentTrace[i].Time,
                    level = snapshot.RecentTrace[i].Level.ToString(),
                    message = snapshot.RecentTrace[i].Message
                });
            }

            return new
            {
                isRuntimeBuilt = controller.IsRuntimeBuilt,
                animationSetName = snapshot.SetName,
                dialogueState = snapshot.DialogueState.ToString(),
                speechEnergy = snapshot.SpeechEnergy,
                movementState = snapshot.LocomotionState,
                agentSpeed = snapshot.AgentSpeed,
                animationSpeed = snapshot.AnimationSpeed,
                footSlide = Mathf.Abs(snapshot.AgentSpeed - snapshot.AnimationSpeed),
                currentAction = controller.CurrentActionName,
                animationSetSwapPending = controller.IsAnimationSetSwapPending,
                layers,
                recentTransitions = trace,
                transitionLogMessage = controller.Config == null || controller.Config.TraceVerbosity != TraceVerbosity.Off
                    ? string.Empty
                    : "Layer transitions are not recorded because Trace Verbosity is Off, which is how it " +
                      "ships — a character that walks and talks transitions constantly, and a console " +
                      "full of routine play-by-play is where a real warning goes unread. The log above " +
                      "still holds warnings and lifecycle lines. Raise it to State on the one character " +
                      "you are diagnosing, and put it back afterwards. Everything else above reports regardless."
            };
        }

        private static string[] BuildNextSteps(in ConvaiBodyAnimationReport report)
        {
            var steps = new List<string>(5);

            if (!string.IsNullOrEmpty(report.Blocker)) steps.Add(report.Blocker);

            List<ConvaiSetupFinding> findings = report.Findings;
            for (int i = 0; i < findings.Count; i++)
            {
                if (findings[i].Severity != ConvaiModuleFindingSeverity.Error) continue;
                if (!steps.Contains(findings[i].Message)) steps.Add(findings[i].Message);
            }

            for (int i = 0; i < findings.Count; i++)
            {
                if (findings[i].Severity != ConvaiModuleFindingSeverity.Warning) continue;
                if (!steps.Contains(findings[i].Message)) steps.Add(findings[i].Message);
            }

            if (steps.Count == 0)
            {
                steps.Add(
                    "Nothing needs doing — press Play and the character idles, and gestures while it talks.");
                steps.Add(
                    "Run Convai.InspectBodyAnimationContent to see the gestures it can play by name.");
            }

            return steps.ToArray();
        }

        // ------------------------------------------------------------------ content helpers

        private static object DescribePools(ConvaiBodyAnimationSet set)
        {
            int additiveTwins = ConvaiBodyAnimationReport.CountTalkEntriesWithAdditiveClip(set);

            return new
            {
                idle = new
                {
                    count = ConvaiBodyAnimationReport.VariantClipNames(set.Idles).Length,
                    clipNames = ConvaiBodyAnimationReport.VariantClipNames(set.Idles),
                    message = set.HasAnyIdle
                        ? "The character has something to stand and breathe in."
                        : "No valid idle clip, so the character will not animate at all. Every set " +
                          "needs at least one looping idle."
                },
                talk = new
                {
                    count = ConvaiBodyAnimationReport.VariantClipNames(set.Talks).Length,
                    clipNames = ConvaiBodyAnimationReport.VariantClipNames(set.Talks),
                    withAdditiveClip = additiveTwins,
                    message = !set.HasAnyTalk
                        ? "No valid talk clip, so the character stays in its idle pose while speaking."
                        : additiveTwins > 0
                            ? $"{additiveTwins} talk entries carry an Additive Clip, so Moving Talk " +
                              "Mode's Auto setting layers gestures over the walk cycle for those."
                            : "No talk entry carries an Additive Clip, so Moving Talk Mode's Auto " +
                              "setting uses the softened override while walking. A complete, intended " +
                              "behavior — bake additive twins if walk-and-talk matters to your scene."
                },
                listen = new
                {
                    count = ConvaiBodyAnimationReport.VariantClipNames(set.Listens).Length,
                    clipNames = ConvaiBodyAnimationReport.VariantClipNames(set.Listens),
                    message = set.HasAnyListen
                        ? "The character holds a listening pose while the player speaks."
                        : "No Listen entries, so listening acting is inactive and the layer releases " +
                          "to idle instead. The SDK's shipped set authors none."
                },
                think = new
                {
                    count = ConvaiBodyAnimationReport.VariantClipNames(set.Thinks).Length,
                    clipNames = ConvaiBodyAnimationReport.VariantClipNames(set.Thinks),
                    message = set.HasAnyThink
                        ? "The character holds a thinking pose while it works out a reply."
                        : "No Think entries, so thinking acting is inactive and the layer releases to " +
                          "idle instead. The SDK's shipped set authors none."
                }
            };
        }

        private static object[] DescribeActions(ConvaiBodyAnimationSet set)
        {
            IReadOnlyList<ActionEntry> actions = set.Actions;
            var described = new List<object>(actions.Count);

            for (int i = 0; i < actions.Count; i++)
            {
                ActionEntry action = actions[i];
                if (action == null) continue;

                described.Add(new
                {
                    name = action.ActionName,
                    aliases = action.Aliases,
                    isValid = action.IsValid,
                    clipName = action.Clip != null ? action.Clip.name : string.Empty,
                    cue = action.Cue.ToString(),
                    ambient = action.Ambient,
                    maskMode = action.MaskMode.ToString(),
                    loopMode = action.LoopMode.ToString(),
                    interruptible = action.Interruptible,
                    suspendsLocomotion = action.SuspendsLocomotion,
                    allowConversationOverlays = action.AllowConversationOverlays
                });
            }

            return described.ToArray();
        }

        private static object DescribeLocomotionCoverage(ConvaiBodyAnimationSet set, int filledSlots)
        {
            SerializedProperty locomotion = BodyAnimationContentCoverage.LocomotionPropertyOf(set);
            var cells = new List<object>(10);

            AppendCoverageRow(cells, locomotion,
                BodyAnimationEditorStrings.LocomotionRowWalk, BodyAnimationContentCoverage.WalkCells);
            AppendCoverageRow(cells, locomotion,
                BodyAnimationEditorStrings.LocomotionRowJog, BodyAnimationContentCoverage.JogCells);

            return new
            {
                filledSlots,
                totalSlots = BodyAnimationContentCoverage.TotalSlots,
                coverage = cells,
                clipsMissingMeasurement = CountClipsMissingMeasurement(set),
                message = BodyAnimationFixes.DescribeLocomotionCoverage(set),
                measureClipsMenuPath = MeasureClipsLocation
            };
        }

        private static void AppendCoverageRow(
            List<object> cells,
            SerializedProperty locomotion,
            string rowLabel,
            LocomotionCoverageCell[] row)
        {
            for (int i = 0; i < row.Length; i++)
            {
                LocomotionCoverageCell cell = row[i];
                int total = cell.Slots?.Length ?? 0;
                int filled = BodyAnimationContentCoverage.CountFilled(locomotion, cell);

                cells.Add(new
                {
                    row = rowLabel,
                    column = cell.ColumnLabel,
                    filled,
                    total,
                    message = total == 0
                        ? cell.DisabledFeatureText
                        : filled == 0
                            ? cell.DisabledFeatureText
                            : filled == total
                                ? "Fully covered."
                                : $"{filled} of {total} filled — the rest blend instead."
                });
            }
        }

        private static int CountClipsMissingMeasurement(ConvaiBodyAnimationSet set)
        {
            var assigned = new List<(string slot, LocomotionClip clip)>();
            set.Locomotion.CollectAssigned(assigned);

            int missing = 0;
            for (int i = 0; i < assigned.Count; i++)
            {
                LocomotionClip clip = assigned[i].clip;
                if (clip?.Metadata == null || !clip.Metadata.HasSpeed) missing++;
            }

            return missing;
        }

        private static object DescribePointing(ConvaiBodyAnimationSet set) => new
        {
            directionCount = set.Pointing.Entries.Count,
            message = set.Pointing.HasAny
                ? "PointAt picks the authored direction closest to the target."
                : "No pointing directions are authored, so PointAt has nothing to play. Add them in " +
                  $"{EditorWindowMenuPath}'s Content mode."
        };

        private static object DescribeMask(ConvaiBodyAnimationSet set) => new
        {
            assigned = set.UpperBodyMask != null,
            maskName = set.UpperBodyMask != null ? set.UpperBodyMask.name : string.Empty,
            message = set.UpperBodyMask != null
                ? "Talking, pointing and upper-body gestures blend over the legs instead of replacing " +
                  "the whole skeleton."
                : "No Upper Body Mask. If this set authors talk, pointing or upper-body " +
                  "gestures, those layers would drive the full skeleton and fight walking. The Body " +
                  "Animation Editor's setup checklist can generate a standard mask for you."
        };

        private static object[] DescribeSetIssues(List<BodyAnimationFinding> findings)
        {
            var described = new object[findings.Count];
            for (int i = 0; i < findings.Count; i++)
            {
                described[i] = new
                {
                    code = $"{ModuleIds.BodyAnimation}.{findings[i].Id}",
                    message = findings[i].Message
                };
            }

            return described;
        }

        private static string[] BuildContentNextSteps(
            ConvaiBodyAnimationSet set, List<BodyAnimationFinding> issues)
        {
            var steps = new List<string>(4);

            for (int i = 0; i < issues.Count; i++)
                if (!steps.Contains(issues[i].Message))
                    steps.Add(issues[i].Message);

            if (CountClipsMissingMeasurement(set) > 0)
                steps.Add(
                    "Some locomotion clips have not been measured, which is the usual cause of sliding " +
                    $"feet. Measure them with {MeasureClipsLocation}.");

            if (steps.Count == 0)
                steps.Add(
                    "This content is healthy. Play any action above by its name or an alias with " +
                    "PlayAction on the Body Animation component.");

            return steps.ToArray();
        }

        // ------------------------------------------------------------------ personality helpers

        private static string[] ArchetypeNames()
        {
            BodyAnimationArchetype[] archetypes = BodyAnimationPersonality.Archetypes;
            var names = new string[archetypes.Length];
            for (int i = 0; i < archetypes.Length; i++) names[i] = archetypes[i].Demeanor.ToString();
            return names;
        }

        private static bool TryResolveArchetype(
            CharacterDemeanor? requested, out BodyAnimationArchetype archetype, out bool hasArchetype)
        {
            archetype = default;
            hasArchetype = false;
            if (!requested.HasValue) return true;

            BodyAnimationArchetype[] archetypes = BodyAnimationPersonality.Archetypes;
            for (int i = 0; i < archetypes.Length; i++)
            {
                if (archetypes[i].Demeanor != requested.Value) continue;
                archetype = archetypes[i];
                hasArchetype = true;
                return true;
            }

            return false;
        }

        private static string MatchingArchetypeName(ConvaiBodyAnimationConfig config)
        {
            BodyAnimationArchetype[] archetypes = BodyAnimationPersonality.Archetypes;
            for (int i = 0; i < archetypes.Length; i++)
                if (BodyAnimationPersonality.Matches(config, archetypes[i]))
                    return archetypes[i].Name;

            return "Custom";
        }

        private static List<string> PlanPersonalityChanges(
            ConvaiBodyAnimationConfig config,
            TuneBodyAnimationPersonalityRequest request,
            bool hasArchetype,
            BodyAnimationArchetype archetype)
        {
            var changes = new List<string>(4);

            if (hasArchetype && !BodyAnimationPersonality.Matches(config, archetype))
                changes.Add($"Apply the {archetype.Name} {ConvaiPersonalityText.CharacterType.text} ({archetype.Description})");

            if (request.HowExpressive.HasValue &&
                !Mathf.Approximately(config.GestureLiveliness, request.HowExpressive.Value))
                changes.Add($"Set {BodyAnimationConfigLabels.ForField(BodyAnimationPersonality.LivelinessField)} to {request.HowExpressive.Value}");

            if (request.HowCalm.HasValue && !Mathf.Approximately(config.Calmness, request.HowCalm.Value))
                changes.Add($"Set {BodyAnimationConfigLabels.ForField(BodyAnimationPersonality.CalmnessField)} to {request.HowCalm.Value}");

            if (request.KeepsBusyWhenAlone.HasValue &&
                config.EnableAmbientActivities != request.KeepsBusyWhenAlone.Value)
                changes.Add(
                    $"Turn {BodyAnimationConfigLabels.ForField(BodyAnimationPersonality.AmbientEnabledField)} {(request.KeepsBusyWhenAlone.Value ? "on" : "off")}");

            if (request.HowOftenSeconds.HasValue &&
                !Mathf.Approximately(config.AmbientIntervalSeconds, request.HowOftenSeconds.Value))
                changes.Add($"Set {BodyAnimationConfigLabels.ForField(BodyAnimationPersonality.AmbientIntervalField)} to {request.HowOftenSeconds.Value}s");

            return changes;
        }

        private static object DescribePersonalityValues(ConvaiBodyAnimationConfig config) => new
        {
            howExpressive = config.GestureLiveliness,
            howCalm = config.Calmness,
            keepsBusyWhenAlone = config.EnableAmbientActivities,
            howOftenSeconds = config.AmbientIntervalSeconds,
            archetype = MatchingArchetypeName(config)
        };
    }
}
