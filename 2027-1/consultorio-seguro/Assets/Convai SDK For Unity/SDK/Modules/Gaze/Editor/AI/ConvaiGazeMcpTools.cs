using Convai.Editor;
using System;
using System.Collections.Generic;
using System.Text;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Core;
using Convai.Modules.Gaze.Core.Diagnostics;
using Convai.Modules.Gaze.Data;
using Convai.Modules.Gaze.Providers;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment;
using Convai.Runtime.Diagnostics;
using Convai.Runtime.SceneMetadata;
using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using static Convai.Editor.AI.ConvaiMcpResponses;
using static Convai.Editor.AI.ConvaiMcpAuthoringRun;
using AuthoringFailure = Convai.Editor.AI.ConvaiMcpAuthoringRun.Failure;

namespace Convai.Modules.Gaze.Editor.AI
{
    /// <summary>A point in space, as an assistant most naturally writes one.</summary>
    public sealed class GazePoint
    {
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }

        internal Vector3 ToVector3() => new(X, Y, Z);
    }

    /// <summary>
    ///     Input for <c>Convai.ConfigureGaze</c>. Every tuning field is optional, and omitting one
    ///     leaves that setting exactly as the project authored it.
    /// </summary>
    [ConvaiMcpTool("Convai.ConfigureGaze")]
    public sealed class ConfigureGazeRequest
    {
        [ConvaiMcpParameter(Required = true)]
        public long CharacterInstanceId { get; set; }
        public GazeEyeContactMode? EyeContactMode { get; set; }
        public GazeFocusFidelity? FocusFidelity { get; set; }
        public long? PlayerAnchorInstanceId { get; set; }
        public bool? ClearPlayerAnchorOverride { get; set; }
        public GazeAnchorAimMode? PlayerAnchorAimMode { get; set; }
        public GazePoint PlayerAnchorAimOffset { get; set; }
        public GazeBodyTurnStyle? BodyTurnStyle { get; set; }
        public bool? AllowScriptedOverrides { get; set; }
        public bool? LockBlocksGlances { get; set; }
        public bool? AutoCreatePlayerAnchor { get; set; }
        public string ProfileAssetPath { get; set; }
        [ConvaiMcpParameter(ChoiceType = typeof(Convai.Modules.Gaze.Core.GazeCapabilityId))]
        public string[] Capabilities { get; set; }
        public bool DryRun { get; set; } = true;
    }

    /// <summary>Input for <c>Convai.DiagnoseGaze</c>.</summary>
    [ConvaiMcpTool("Convai.DiagnoseGaze")]
    public sealed class DiagnoseGazeRequest
    {
        public long CharacterInstanceId { get; set; }
        public bool IncludeRuntimeState { get; set; } = true;
    }

    /// <summary>Input for <c>Convai.MarkGazeTarget</c>.</summary>
    [ConvaiMcpTool("Convai.MarkGazeTarget")]
    public sealed class MarkGazeTargetRequest
    {
        [ConvaiMcpParameter(Required = true)]
        public long[] GameObjectInstanceIds { get; set; } = Array.Empty<long>();
        public int? Priority { get; set; }
        public float? BaseRelevance { get; set; }
        public float? MaxDistance { get; set; }
        public float? FullRelevanceDistance { get; set; }
        public GazePoint AimOffset { get; set; }
        public bool Remove { get; set; }
        public bool DryRun { get; set; } = true;
    }

    /// <summary>
    ///     Convai Gaze tools: put gaze on a character, tune
    ///     how it makes eye contact, mark what is worth looking at, and answer "why isn't this
    ///     character looking at me?".
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Every verdict in every response comes from <see cref="GazeSetupService" /> and
    ///         <see cref="GazeSetupTroubleshooter" /> — the same code the component inspector and the
    ///         Gaze editor window draw. This class contains no check of its own, so an assistant and
    ///         the editor cannot describe the same character differently.
    ///     </para>
    ///     <para>
    ///         Adding the component is the one step performed here rather than in the service. The
    ///         service deliberately starts from a controller that already exists, because Add
    ///         Component is the gesture every Unity user knows — but an assistant has no Add
    ///         Component button, so this layer performs that single step and then hands off.
    ///     </para>
    ///     <para>
    ///         Nothing here creates or edits an asset. When a character would benefit from a Gaze
    ///         Profile and the project has none, the response says so and names the menu path that
    ///         creates one.
    ///     </para>
    /// </remarks>
    internal static class ConvaiGazeMcpTools
    {
        private const string ConfigureTool = Convai.Editor.ConvaiMcpToolCatalog.ConfigureGaze;

        private const string AddGazeMenuPath = "Add Component → Convai → Embodiment → Gaze";
        private const string CreateProfileMenuPath = "Assets → Create → Convai → Embodiment → Gaze Profile";
        private const string MarkTargetMenuPath = "Convai → Gaze → Target";

        /// <summary>Priority the player anchor publishes at; a target above it outranks the player.</summary>
        private const int PlayerAnchorPriority = 10;

        // ------------------------------------------------------------------ configure

        public static object Configure(ConfigureGazeRequest request) =>
            Run(EditorApplication.isPlayingOrWillChangePlaymode, () => PlanConfigure(request));

        private static Plan PlanConfigure(ConfigureGazeRequest request)
        {
            request ??= new ConfigureGazeRequest();
            if (!ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, true,
                    out ConvaiCharacter character, out string error))
                return Stop(AuthoringFailure.Create(ConvaiMcpResolvers.CharacterErrorCode, error));

            if (!TryResolveProfile(request.ProfileAssetPath, out ConvaiGazeProfile profile, out error))
                return Stop(AuthoringFailure.Create("INVALID_PROFILE", error, new { createProfileMenuPath = CreateProfileMenuPath }));

            if (!TryResolveCapabilities(request.Capabilities, out List<GazeCapabilityId> requested, out error))
                return Stop(AuthoringFailure.Create("INVALID_CAPABILITY", error, new { validCapabilities = Enum.GetNames(typeof(GazeCapabilityId)) }));

            if (!TryResolveAnchor(request, out Transform anchor, out error))
                return Stop(AuthoringFailure.Create("INVALID_ANCHOR", error));

            ConvaiGazeController controller = character.GetComponentInChildren<ConvaiGazeController>(true);
            bool hadController = controller != null;
            Transform root = hadController
                ? GazeSetupService.ResolveRoot(controller)
                : character.transform;

            // Omitted means "leave capabilities alone" on a character that already has gaze, and
            // "give a first-time user the recommended pair" on one that does not. Passing the
            // current set is how "leave alone" is expressed to a service whose contract is a set.
            IReadOnlyList<GazeCapabilityId> wanted = requested ??
                (hadController
                    ? CurrentCapabilities(root)
                    : GazeSetupOptions.RecommendedCapabilities);

            List<FieldWrite> fields = BuildFieldWrites(request, anchor, profile);
            var changes = new List<string>(8);
            var notes = new List<string>(4);
            bool fieldsWritten = true;

            if (!hadController) changes.Add("Add the Gaze component to this character");
            PlanSetupChanges(controller, changes);
            PlanCapabilityChanges(root, wanted, changes);
            PlanFieldChanges(controller, fields, changes);

            return Prepare(request.DryRun, "Configure Convai Gaze", () => character.gameObject.scene,
                Apply, dryRun => ConfigureResponse(dryRun, character, controller, changes, notes, root, wanted, fieldsWritten));

            void Apply()
            {
                if (controller == null)
                {
                    controller = Undo.AddComponent<ConvaiGazeController>(character.gameObject);
                    root = GazeSetupService.ResolveRoot(controller);
                }

                GazeSetupResult result = GazeSetupService.Apply(
                    controller, new GazeSetupOptions { Capabilities = wanted, AssignProfile = false });
                notes.AddRange(result.Notes);

                if (fields.Count > 0)
                {
                    Undo.RecordObject(controller, "Configure Convai Gaze");
                    var serialized = new SerializedObject(controller);
                    SerializedObject anchorSerialized = null;
                    for (int i = 0; i < fields.Count; i++)
                    {
                        SerializedObject target = serialized;
                        if (fields[i].OnPlayerAnchor)
                        {
                            if (anchorSerialized == null)
                            {
                                // Settings the anchor's defaults already hold need no anchor added.
                                PlayerAnchorTargetProvider provider = GazeSetupService.FindPlayerAnchor(controller);
                                if (provider == null && fields[i].HoldsWithoutAnchor) continue;
                                if (provider == null) provider = GazeSetupService.EnsurePlayerAnchor(controller);
                                if (provider != null) anchorSerialized = new SerializedObject(provider);
                            }

                            target = anchorSerialized;
                        }

                        SerializedProperty property = target?.FindProperty(fields[i].Property);
                        if (property == null)
                        {
                            fieldsWritten = false;
                            notes.Add($"This character's Gaze component has no {fields[i].Label} setting to write.");
                            continue;
                        }

                        fields[i].Write(property);
                    }

                    serialized.ApplyModifiedProperties();
                    anchorSerialized?.ApplyModifiedProperties();
                }
            }
        }

        // ------------------------------------------------------------------ diagnose

        public static object Diagnose(DiagnoseGazeRequest request)
        {
            request ??= new DiagnoseGazeRequest();
            if (!ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, true,
                    out ConvaiCharacter character, out string error))
                return Envelope(false, error, new { code = ConvaiMcpResolvers.CharacterErrorCode });

            long characterId = ConvaiMcpEntityRef.ToToolId(character.gameObject);
            ConvaiGazeController controller = character.GetComponentInChildren<ConvaiGazeController>(true);
            if (controller == null)
            {
                return Envelope(true, $"'{character.gameObject.name}' has no Gaze component yet.", new
                {
                    present = false,
                    ready = false,
                    isWorking = false,
                    characterInstanceId = characterId,
                    issues = new[]
                    {
                        CharacterIssue("GAZE_COMPONENT_MISSING", "Error",
                            "This character has no Gaze component, so it will never look at the " +
                            $"player. Add it with {AddGazeMenuPath} — that is the only required step.",
                            character.gameObject.name, characterId, characterId, true, ConfigureTool)
                    },
                    nextSteps = new[]
                    {
                        $"Add Gaze to '{character.gameObject.name}' — {AddGazeMenuPath}, or call Convai.ConfigureGaze.",
                        "Then run Convai.DiagnoseGaze again to confirm the rig can drive it."
                    }
                });
            }

            ConvaiGazeReport report = ConvaiGazeReport.For(controller);
            GazePreflight preflight = report.Preflight;
            GazeSetupInput input = report.Input;
            IReadOnlyList<ConvaiSetupFinding> findings = report.Findings;
            bool autoCreateAnchor = input.AutoCreatePlayerAnchor;

            GazeAnchorReport anchor = GazeSetupService.InspectAnchor(controller);
            GazeFacingReport facing = GazeSetupService.InspectFacing(controller);
            Transform root = GazeSetupService.ResolveRoot(controller);
            ConvaiGazeProfile profile = GazeSetupService.ResolveAssignedProfile(controller);
            long controllerId = ConvaiMcpEntityRef.ToToolId(controller);

            var issues = new List<object>(findings.Count);
            for (int i = 0; i < findings.Count; i++)
            {
                ConvaiSetupFinding finding = findings[i];
                if (finding.Severity == ConvaiModuleFindingSeverity.Ok) continue;
                issues.Add(CharacterIssue(
                    IssueCode(finding.Title),
                    finding.Severity.ToString(),
                    finding.Message,
                    finding.Title,
                    controllerId,
                    characterId,
                    finding.IsFixable || finding.CanOpen,
                    ConfigureTool));
            }

            return Envelope(
                true,
                preflight.IsFunctional
                    ? $"Convai Gaze is working on '{character.gameObject.name}'."
                    : $"Convai Gaze cannot run on '{character.gameObject.name}' yet.",
                new
                {
                    present = true,
                    ready = preflight.IsReady,
                    isWorking = preflight.IsFunctional,
                    characterInstanceId = characterId,
                    componentInstanceId = controllerId,
                    checks = DescribeChecks(preflight),
                    issues,
                    rig = DescribeRig(in input),
                    facing = new
                    {
                        state = facing.State.ToString(),
                        angleDegrees = facing.Measured ? (float?)facing.AngleDegrees : null,
                        message = facing.Detail
                    },
                    watches = DescribeAnchor(anchor, autoCreateAnchor),
                    personality = new
                    {
                        profileName = profile != null ? profile.name : string.Empty,
                        profileAssetPath = profile != null ? AssetDatabase.GetAssetPath(profile) : string.Empty,
                        usingSdkDefaults = profile == null,
                        createProfileMenuPath = profile == null ? CreateProfileMenuPath : string.Empty,
                        message = profile != null
                            ? $"Tuned by the '{profile.name}' Gaze Profile."
                            : "No Gaze Profile is assigned, so the character runs on the SDK defaults — " +
                              "which work. Assign one to give it a personality of its own."
                    },
                    eyeContact = DescribeEyeContact(controller),
                    conversationAttention = DescribeConversationAttention(controller),
                    capabilities = DescribeCapabilities(root),
                    sceneTargets = DescribeSceneTargets(),
                    runtime = DescribeRuntime(controller, request.IncludeRuntimeState),
                    nextSteps = BuildNextSteps(preflight, findings, anchor, profile)
                });
        }

        // ------------------------------------------------------------------ mark target

        public static object MarkTarget(MarkGazeTargetRequest request) =>
            Run(EditorApplication.isPlayingOrWillChangePlaymode, () => PlanMarkTarget(request));

        private static Plan PlanMarkTarget(MarkGazeTargetRequest request)
        {
            request ??= new MarkGazeTargetRequest();
            long[] ids = request.GameObjectInstanceIds ?? Array.Empty<long>();
            if (ids.Length == 0)
                return Stop(AuthoringFailure.Create("NO_TARGETS", "Name at least one GameObject to mark as a gaze target.", new { requiredInputs = new[] { "gameObjectInstanceIds" } }));

            var targets = new List<GameObject>(ids.Length);
            foreach (long id in ids)
            {
                if (!ConvaiMcpResolvers.TryHost(id, null, true, out GameObject host, out string hostError))
                    return Stop(AuthoringFailure.Create("INVALID_TARGET", hostError));
                if (!targets.Contains(host)) targets.Add(host);
            }

            var warnings = new List<string>(2);
            if (!request.Remove && request.Priority is > PlayerAnchorPriority)
            {
                warnings.Add(
                    $"Priority {request.Priority} is above the player's {PlayerAnchorPriority}, so " +
                    "characters will look at this object instead of the player during a conversation.");
            }

            var results = new List<object>(targets.Count);
            return Prepare(request.DryRun,
                request.Remove ? "Unmark Convai Gaze Targets" : "Mark Convai Gaze Targets",
                SceneManager.GetActiveScene, Apply, dryRun =>
                {
                    if (dryRun)
                        foreach (GameObject target in targets)
                            results.Add(PreviewTarget(target, request));
                    return MarkResponse(dryRun, results, warnings, request.Remove, targets);
                });

            void Apply()
            {
                foreach (GameObject target in targets)
                    results.Add(ApplyTarget(target, request));
            }
        }

        // ------------------------------------------------------------------ configure helpers

        /// <summary>One optional setting: how to tell whether it already holds, and how to write it.</summary>
        /// <remarks>
        ///     Preview and apply walk this same list, so a previewed change and an applied one cannot
        ///     drift apart — the failure mode where "previews by default" quietly stops meaning
        ///     anything.
        /// </remarks>
        private readonly struct FieldWrite
        {
            internal FieldWrite(
                string property, string label, Predicate<SerializedProperty> holds, Action<SerializedProperty> write,
                bool onPlayerAnchor = false, bool holdsWithoutAnchor = false)
            {
                Property = property;
                Label = label;
                Holds = holds;
                Write = write;
                OnPlayerAnchor = onPlayerAnchor;
                HoldsWithoutAnchor = holdsWithoutAnchor;
            }

            internal string Property { get; }
            internal string Label { get; }
            internal Predicate<SerializedProperty> Holds { get; }
            internal Action<SerializedProperty> Write { get; }

            /// <summary>Whether the setting lives on the character's Gaze Player Anchor, not the Gaze component.</summary>
            internal bool OnPlayerAnchor { get; }

            /// <summary>Whether a character with no Gaze Player Anchor already holds it, as the anchor's default.</summary>
            internal bool HoldsWithoutAnchor { get; }
        }

        private static List<FieldWrite> BuildFieldWrites(
            ConfigureGazeRequest request, Transform anchor, ConvaiGazeProfile profile)
        {
            var fields = new List<FieldWrite>(10);

            if (request.EyeContactMode.HasValue)
            {
                int value = (int)request.EyeContactMode.Value;
                fields.Add(new FieldWrite("eyeContactMode",
                    $"{GazeEditorStrings.EyeContactStyle.text}: {Humanize(request.EyeContactMode.Value.ToString())}",
                    property => property.enumValueIndex == value,
                    property => property.enumValueIndex = value));
            }

            if (request.FocusFidelity.HasValue)
            {
                int value = (int)request.FocusFidelity.Value;
                fields.Add(new FieldWrite("focusFidelity",
                    $"{GazeEditorStrings.FocusStyle.text}: {request.FocusFidelity.Value}",
                    property => property.enumValueIndex == value,
                    property => property.enumValueIndex = value));
            }

            if (request.PlayerAnchorInstanceId.HasValue || request.ClearPlayerAnchorOverride == true)
            {
                fields.Add(new FieldWrite("explicitAnchor",
                    anchor != null
                        ? $"Player Anchor Override: '{anchor.name}'"
                        : "Player Anchor Override: cleared, back to the main camera",
                    property => (Transform)property.objectReferenceValue == anchor,
                    property => property.objectReferenceValue = anchor,
                    onPlayerAnchor: true, holdsWithoutAnchor: anchor == null));
            }

            if (request.PlayerAnchorAimMode.HasValue)
            {
                int value = (int)request.PlayerAnchorAimMode.Value;
                fields.Add(new FieldWrite("aimMode",
                    $"{GazeEditorStrings.AimPoint.text}: {Humanize(request.PlayerAnchorAimMode.Value.ToString())}",
                    property => property.enumValueIndex == value,
                    property => property.enumValueIndex = value,
                    onPlayerAnchor: true, holdsWithoutAnchor: value == (int)GazeAnchorAimMode.Auto));
            }

            if (request.PlayerAnchorAimOffset != null)
            {
                Vector3 value = request.PlayerAnchorAimOffset.ToVector3();
                fields.Add(new FieldWrite("localAimOffset",
                    $"{GazeEditorStrings.AimOffset.text}: {value}",
                    property => property.vector3Value == value,
                    property => property.vector3Value = value,
                    onPlayerAnchor: true, holdsWithoutAnchor: value == Vector3.zero));
            }

            if (request.BodyTurnStyle.HasValue)
            {
                int value = (int)request.BodyTurnStyle.Value;
                fields.Add(new FieldWrite("bodyTurnStyle",
                    $"{ObjectNames.NicifyVariableName("bodyTurnStyle")}: {Humanize(request.BodyTurnStyle.Value.ToString())}",
                    property => property.enumValueIndex == value,
                    property => property.enumValueIndex = value));
            }

            if (request.AllowScriptedOverrides.HasValue)
            {
                bool value = request.AllowScriptedOverrides.Value;
                fields.Add(new FieldWrite("allowScriptedOverridesDuringExactFocus",
                    $"{GazeEditorStrings.LetScriptsOverrideLockedFocus.text}: {OnOff(value)}",
                    property => property.boolValue == value,
                    property => property.boolValue = value));
            }

            if (request.LockBlocksGlances.HasValue)
            {
                bool value = request.LockBlocksGlances.Value;
                fields.Add(new FieldWrite("lockBlocksGlances",
                    $"{GazeEditorStrings.IgnoreGlancesWhileFocused.text}: {OnOff(value)}",
                    property => property.boolValue == value,
                    property => property.boolValue = value));
            }

            if (request.AutoCreatePlayerAnchor.HasValue)
            {
                bool value = request.AutoCreatePlayerAnchor.Value;
                fields.Add(new FieldWrite("autoCreatePlayerAnchor",
                    $"{GazeEditorStrings.CreatePlayerAnchorAutomatically.text}: {OnOff(value)}",
                    property => property.boolValue == value,
                    property => property.boolValue = value));
            }

            if (profile != null)
            {
                fields.Add(new FieldWrite("profile",
                    $"{GazeEditorStrings.GazeProfileField.text}: '{profile.name}'",
                    property => (ConvaiGazeProfile)property.objectReferenceValue == profile,
                    property => property.objectReferenceValue = profile));
            }

            return fields;
        }

        /// <summary>
        ///     What the setup service will repair, taken from its own preflight rather than
        ///     re-derived — a preview that predicts the service by copying its rules is the second
        ///     source of truth this whole design exists to avoid.
        /// </summary>
        private static void PlanSetupChanges(ConvaiGazeController controller, List<string> changes)
        {
            if (controller == null)
            {
                changes.Add("Set the character up: pick who it looks at");
                return;
            }

            GazePreflight preflight = GazeSetupService.Inspect(controller);
            if (preflight.Checks == null) return;

            for (int i = 0; i < preflight.Checks.Count; i++)
            {
                ConvaiSetupFinding check = preflight.Checks[i];
                if (check.Severity != ConvaiModuleFindingSeverity.Warning || !check.IsFixable) continue;

                changes.Add($"{check.FixLabel} ({check.Title.ToLowerInvariant()})");
            }
        }

        private static void PlanCapabilityChanges(
            Transform root, IReadOnlyList<GazeCapabilityId> wanted, List<string> changes)
        {
            foreach (GazeCapabilityId id in (GazeCapabilityId[])Enum.GetValues(typeof(GazeCapabilityId)))
            {
                bool want = Contains(wanted, id);
                bool have = GazeCapabilities.IsPresentUnder(root, GazeCapabilities.ProviderTypeOf(id));
                if (want == have) continue;
                changes.Add(want
                    ? $"Turn on \"{GazeCapabilities.DisplayNameOf(id)}\""
                    : $"Turn off \"{GazeCapabilities.DisplayNameOf(id)}\"");
            }
        }

        private static void PlanFieldChanges(
            ConvaiGazeController controller, List<FieldWrite> fields, List<string> changes)
        {
            SerializedObject serialized = controller != null ? new SerializedObject(controller) : null;
            PlayerAnchorTargetProvider anchor = controller != null ? GazeSetupService.FindPlayerAnchor(controller) : null;
            SerializedObject anchorSerialized = anchor != null ? new SerializedObject(anchor) : null;
            for (int i = 0; i < fields.Count; i++)
            {
                if (fields[i].OnPlayerAnchor && anchorSerialized == null && fields[i].HoldsWithoutAnchor) continue;

                SerializedProperty property = (fields[i].OnPlayerAnchor ? anchorSerialized : serialized)
                    ?.FindProperty(fields[i].Property);
                if (property != null && fields[i].Holds(property)) continue;
                changes.Add($"Set {fields[i].Label}");
            }
        }

        private static Result ConfigureResponse(
            bool dryRun,
            ConvaiCharacter character,
            ConvaiGazeController controller,
            List<string> changes,
            List<string> notes,
            Transform root,
            IReadOnlyList<GazeCapabilityId> wanted, bool fieldsWritten)
        {
            GazePreflight preflight = GazeSetupService.Inspect(controller);
            bool blocked = preflight.TryGetBlocker(out ConvaiSetupFinding blocker);

            // A character with no controller has no preflight rows, and an empty preflight reads as
            // "nothing is blocked". Saying a bare character is ready would be the exact failure this
            // module's setup card exists to avoid, in the other direction.
            bool isWorking = controller != null && preflight.IsFunctional;
            bool isReady = controller != null && preflight.IsReady;
            var blockers = new List<object>();
            if (blocked) blockers.Add(new { code = IssueCode(blocker.Title), message = blocker.Message });
            if (controller == null)
            {
                var context = character.GetComponentInParent<EmbodimentContext>(true);
                ConvaiRigBones bones = ConvaiRigBoneResolver.Resolve(context != null ? context.transform : character.transform,
                    reportMissingBones: false);
                if (bones.RigBindingCount > 1 || bones.Head == null)
                    blockers.Add(new
                    {
                        code = "GAZE_RIG",
                        message = bones.RigBindingCount > 1
                            ? "more than one Character Rig under this character — keep exactly one"
                            : "no head bone found — gaze rotates the head and eye bones, so it cannot run yet"
                    });
            }

            // Said on the preview as well as the apply. These tools never author an asset, so the
            // character will still have no profile afterwards either way, and a preview that omits
            // what the apply will tell you is a preview you cannot act on.
            if (GazeSetupService.ResolveAssignedProfile(controller) == null)
            {
                notes.Add(
                    "This character has no Gaze Profile, so it runs on the SDK defaults — which " +
                    $"work. Create one with {CreateProfileMenuPath} to tune its personality.");
            }

            var nextSteps = new List<string>(3);
            if (blocked)
            {
                // The blocker says what is wrong; the check also knows what fixes it. Reporting only
                // the first leaves a reader who cannot already diagnose it with nothing to do, which
                // Diagnose gets right and this did not.
                string fix = blocker.FixLabel ?? blocker.OpenLabel;
                nextSteps.Add(string.IsNullOrEmpty(fix)
                    ? blocker.Message
                    : $"{blocker.Message} — press {fix} on the Gaze component, or run Convai.DiagnoseGaze for the full rig report.");
            }
            if (dryRun && changes.Count > 0)
                nextSteps.Add("Call Convai.ConfigureGaze again with dryRun false to apply these changes.");
            if (!dryRun) nextSteps.Add("Run Convai.DiagnoseGaze to confirm the character is ready.");

            return Result.Success(dryRun ? "Previewed the Convai Gaze setup." : "Configured Convai Gaze.",
                dryRun, fieldsWritten, changes, notes: notes,
                blockers: blockers,
                readiness: new Readiness(isReady ? "Ready" : isWorking ? "Working" : controller == null ? "NotInstalled" : "Blocked",
                    isWorking, blocked ? blocker.Message : string.Empty),
                character: character.gameObject, component: controller,
                affectedInstanceIds: new[] { ConvaiMcpEntityRef.ToToolId(character.gameObject) },
                details: new
                {
                    capabilities = DescribeCapabilities(root),
                    requestedCapabilities = Names(wanted)
                }, nextSteps: nextSteps);
        }

        private static bool TryResolveProfile(string path, out ConvaiGazeProfile profile, out string error)
        {
            profile = null;
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(path)) return true;

            profile = AssetDatabase.LoadAssetAtPath<ConvaiGazeProfile>(path);
            if (profile != null) return true;

            error = $"No Gaze Profile exists at '{path}'. Create one with {CreateProfileMenuPath}, " +
                    "or leave profileAssetPath empty to use the SDK defaults.";
            return false;
        }

        private static bool TryResolveCapabilities(
            string[] requested, out List<GazeCapabilityId> capabilities, out string error)
        {
            capabilities = null;
            error = string.Empty;
            if (requested == null) return true;

            capabilities = new List<GazeCapabilityId>(requested.Length);
            foreach (string name in requested)
            {
                if (!Enum.TryParse(name, true, out GazeCapabilityId id))
                {
                    error = $"'{name}' is not a Convai Gaze capability.";
                    capabilities = null;
                    return false;
                }

                if (!capabilities.Contains(id)) capabilities.Add(id);
            }

            return true;
        }

        private static bool TryResolveAnchor(ConfigureGazeRequest request, out Transform anchor, out string error)
        {
            anchor = null;
            error = string.Empty;
            if (request.ClearPlayerAnchorOverride == true) return true;
            if (!request.PlayerAnchorInstanceId.HasValue) return true;

            long id = request.PlayerAnchorInstanceId.Value;
            if (id == 0) return true;

            if (!ConvaiMcpResolvers.TryHost(id, null, true, out GameObject host, out error)) return false;
            anchor = host.transform;
            return true;
        }

        private static IReadOnlyList<GazeCapabilityId> CurrentCapabilities(Transform root)
        {
            var present = new List<GazeCapabilityId>(GazeCapabilities.Count);
            foreach (GazeCapabilityId id in (GazeCapabilityId[])Enum.GetValues(typeof(GazeCapabilityId)))
                if (GazeCapabilities.IsPresentUnder(root, GazeCapabilities.ProviderTypeOf(id)))
                    present.Add(id);
            return present;
        }

        // ------------------------------------------------------------------ diagnose helpers

        private static object[] DescribeChecks(GazePreflight preflight) =>
            ConvaiMcpAuthoringRun.DescribeChecks(preflight.Checks);

        private static object DescribeRig(in GazeSetupInput input)
        {
            GazeEyeBackend backend = GazeSetupTroubleshooter.ResolveEyeBackend(in input);
            return new
            {
                isHumanoid = input.IsHumanoid,
                hasAnimator = input.HasAnimator,
                headBone = BoneName(input.Bones.Head),
                neckBone = BoneName(input.Bones.Neck),
                leftEyeBone = BoneName(input.Bones.LeftEye),
                rightEyeBone = BoneName(input.Bones.RightEye),
                bonesFoundByName = input.Bones.InferredFromNames,
                rigBindingCount = input.RigBindingCount,
                eyeLookShapeCount = input.EyeLookShapeCount,
                eyeBackend = backend switch
                {
                    GazeEyeBackend.EyeBones => "Eye bones",
                    GazeEyeBackend.EyeLookBlendshapes => "EyeLook blendshapes",
                    _ => "Head only"
                },
                eyeBackendMessage = backend switch
                {
                    GazeEyeBackend.EyeBones => "The eyes are driven by their own bones — full fidelity.",
                    GazeEyeBackend.EyeLookBlendshapes =>
                        "No eye bones resolved, so the EyeLook blendshapes drive the eyes.",
                    _ => "Neither eye bones nor a complete set of EyeLook blendshapes resolved, so " +
                         "the eyes follow the head. Map LeftEye and RightEye on the character's " +
                         "Character Rig for full eye motion."
                }
            };
        }

        private static object DescribeAnchor(GazeAnchorReport anchor, bool autoCreateAnchor) => new
        {
            resolvedBy = anchor.Source.ToString(),
            anchorName = anchor.Anchor != null ? anchor.Anchor.name : string.Empty,
            anchorInstanceId = ConvaiMcpEntityRef.ToToolId(anchor.Anchor != null ? anchor.Anchor.gameObject : null),
            mainCameraTagged = anchor.MainCameraTagged,
            playerAnchorPresent = anchor.ProviderPresent,
            playerAnchorExplicitTarget = anchor.ProviderExplicitAnchor != null
                ? anchor.ProviderExplicitAnchor.name
                : string.Empty,
            autoCreatePlayerAnchor = autoCreateAnchor,
            detail = anchor.Detail,
            message = anchor.Source switch
            {
                GazeAnchorSource.PlayerAnchorProvider =>
                    $"This character watches '{anchor.Anchor.name}' because the Player Anchor on it " +
                    "carries that Explicit Anchor. Clear the Explicit Anchor to go back to the main camera.",
                GazeAnchorSource.MainCamera =>
                    $"This character watches {anchor.Detail}. Set \"Who Is The Player?\" on the Gaze " +
                    "component to point it somewhere else.",
                GazeAnchorSource.GuessedCamera =>
                    "No camera is tagged MainCamera, so the character will guess one at runtime — " +
                    $"probably '{anchor.Anchor.name}', which may be the wrong one. Tag your view " +
                    "camera as MainCamera, or set \"Who Is The Player?\" on the Gaze component.",
                _ when anchor.Anchor != null =>
                    $"No camera resolves as the player yet, so the character watches the Convai Player " +
                    $"'{anchor.Anchor.name}'. Add a camera and tag it MainCamera, or set \"Who Is The " +
                    "Player?\" on the Gaze component.",
                _ => "Nothing in this scene resolves as the player yet. Add a camera and tag it " +
                     "MainCamera, or set \"Who Is The Player?\" on the Gaze component."
            }
        };

        /// <summary>
        ///     Whether this character follows other people's turns, and — in Play Mode — what it
        ///     is actually doing about it. The live line names the gate that turned a speaker
        ///     away, because "it isn't looking at whoever is talking" is never answered by the
        ///     setting alone.
        /// </summary>
        private static object DescribeConversationAttention(ConvaiGazeController controller) => new
        {
            mode = controller.AttendToSpeaker.ToString(),
            modeMessage = controller.AttendToSpeaker switch
            {
                GazeSpeakerAttention.Off =>
                    "Off — this character never turns to whoever else is speaking. Its gaze follows " +
                    "only its own conversation and its ambient life.",
                GazeSpeakerAttention.Player =>
                    "Player — it turns to the player on the player's turn, and ignores other " +
                    "characters' turns.",
                GazeSpeakerAttention.Characters =>
                    "Characters — it turns to another character that is speaking, and does not " +
                    "react to the player's own turn.",
                _ =>
                    "Anyone — it turns to whoever currently holds the floor, player or character. " +
                    "It stands down while it is in its own turn, so the character being spoken to " +
                    "keeps its own conversational gaze."
            },
            characterTarget =
                "Every character that runs gaze can be attended. A Looks At Other Characters component with " +
                "Publish Self off keeps a character from being looked at.",
            // Read through the snapshot rather than the controller's own describer: this tool
            // lives in the AI editor assembly, which deliberately sees only the module's public
            // surface. GazeSnapshot is that surface.
            live = UnityEngine.Application.isPlaying
                ? controller.CaptureSnapshot().SpeakerAttention
                : null
        };

        private static object DescribeEyeContact(ConvaiGazeController controller) => new
        {
            mode = controller.EyeContactMode.ToString(),
            modeMessage = controller.EyeContactMode switch
            {
                GazeEyeContactMode.Natural =>
                    "Natural — the Gaze Profile's per-state behavior decides how much eye contact " +
                    "the character makes, and it ignores the player while idle.",
                GazeEyeContactMode.SpeakingFocus =>
                    "Speaking Focus — the character locks onto the player only while it is talking.",
                GazeEyeContactMode.ConversationLock =>
                    "Conversation Lock — the character never looks away during a conversation, and " +
                    "keeps its ambient life while idle.",
                _ => "Always Lock — the character never looks away, idle included."
            },
            focusFidelity = controller.FocusFidelity.ToString(),
            aimPoint = controller.PlayerAnchorAimMode.ToString(),
            lockBlocksGlances = controller.LockBlocksGlances,
            allowScriptedOverrides = controller.AllowScriptedOverridesDuringExactFocus
        };

        private static object[] DescribeCapabilities(Transform root)
        {
            var infos = new List<GazeCapabilityInfo>(GazeCapabilities.Count);
            GazeCapabilities.Evaluate(root, infos);

            var described = new object[infos.Count];
            for (int i = 0; i < infos.Count; i++)
            {
                described[i] = new
                {
                    id = infos[i].Id.ToString(),
                    name = infos[i].DisplayName,
                    description = infos[i].Description,
                    present = infos[i].IsPresent
                };
            }

            return described;
        }

        private static object DescribeSceneTargets()
        {
            Scene scene = SceneManager.GetActiveScene();
            ConvaiGazeTarget[] all = ConvaiObjectFind.All<ConvaiGazeTarget>(FindObjectsInactive.Include);
            var names = new List<string>(all.Length);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].gameObject.scene != scene) continue;
                // A World Object counts only while its gaze is on, under the name the backend knows.
                if (!all[i].TryGetComponent(out ConvaiWorldObject metadata))
                    names.Add(all[i].gameObject.name);
                else if (metadata.IsValid && metadata.GazeEnabled)
                    names.Add(metadata.ObjectName);
            }

            return new
            {
                count = names.Count,
                names,
                message = names.Count > 0
                    ? "Characters glance at these while idle; the player still wins during a conversation."
                    : "Nothing in this scene is marked as worth looking at. Use Convai.MarkGazeTarget, " +
                      $"or add {MarkTargetMenuPath} to an object by hand.",
                markTargetMenuPath = MarkTargetMenuPath
            };
        }

        private static object DescribeRuntime(ConvaiGazeController controller, bool include)
        {
            if (!include || !EditorApplication.isPlaying || !controller.isActiveAndEnabled) return null;

            GazeSnapshot snapshot = controller.CaptureSnapshot();
            var trace = new List<object>(snapshot.RecentTrace.Count);
            for (int i = 0; i < snapshot.RecentTrace.Count; i++)
            {
                TraceEntry entry = snapshot.RecentTrace[i];
                trace.Add(new { time = entry.Time, level = entry.Level.ToString(), message = entry.Message });
            }

            return new
            {
                lookingAt = snapshot.TargetName,
                targetKind = snapshot.TargetKind.ToString(),
                dialogueState = snapshot.DialogueState.ToString(),
                engagement = snapshot.PolicyEngagement,
                contactErrorDegrees = float.IsNaN(snapshot.ContactErrorDegrees)
                    ? (float?)null
                    : snapshot.ContactErrorDegrees,
                lockedOn = snapshot.FocusActive,
                lostItsAnchor = snapshot.FocusDegraded,
                turningBody = snapshot.IsReorienting,
                nodding = snapshot.IsNodding,
                blinkWeight = snapshot.BlinkWeight,
                playerAttention = snapshot.PlayerAttention < 0f ? (float?)null : snapshot.PlayerAttention,
                followingTheConversation = snapshot.AttendingSpeaker,
                conversationAttention = snapshot.SpeakerAttention,
                recentTrace = trace
            };
        }

        private static string[] BuildNextSteps(
            GazePreflight preflight,
            IReadOnlyList<ConvaiSetupFinding> findings,
            GazeAnchorReport anchor,
            ConvaiGazeProfile profile)
        {
            var steps = new List<string>(4);
            if (preflight.TryGetBlocker(out ConvaiSetupFinding blocker)) steps.Add(blocker.Message);

            for (int i = 0; i < findings.Count; i++)
            {
                if (findings[i].Severity != ConvaiModuleFindingSeverity.Error) continue;
                if (!steps.Contains(findings[i].Message)) steps.Add(findings[i].Message);
            }

            if (anchor.Source == GazeAnchorSource.GuessedCamera)
                steps.Add("Tag your view camera as MainCamera so every character agrees on where the player is.");

            if (profile == null)
                steps.Add($"Create a Gaze Profile with {CreateProfileMenuPath} to tune this character's personality.");

            if (steps.Count == 0) steps.Add("Nothing needs doing — press Play and the character will look at you.");
            return steps.ToArray();
        }

        // ------------------------------------------------------------------ mark-target helpers

        private static object PreviewTarget(GameObject target, MarkGazeTargetRequest request)
        {
            var existing = target.GetComponent<ConvaiGazeTarget>();
            string action = request.Remove
                ? existing != null ? "Removed" : "NotMarked"
                : existing == null
                    ? "Added"
                    : WouldUpdate(existing, request) ? "Updated" : "AlreadyMarked";

            return new
            {
                instanceId = ConvaiMcpEntityRef.ToToolId(target),
                name = target.name,
                action
            };
        }

        private static object ApplyTarget(GameObject target, MarkGazeTargetRequest request)
        {
            var existing = target.GetComponent<ConvaiGazeTarget>();
            if (request.Remove)
            {
                if (existing == null)
                    return new { instanceId = ConvaiMcpEntityRef.ToToolId(target), name = target.name, action = "NotMarked" };

                Undo.DestroyObjectImmediate(existing);
                return new { instanceId = ConvaiMcpEntityRef.ToToolId(target), name = target.name, action = "Removed" };
            }

            bool added = existing == null;
            if (added) existing = Undo.AddComponent<ConvaiGazeTarget>(target);

            bool updated = WouldUpdate(existing, request);
            if (updated)
            {
                Undo.RecordObject(existing, "Mark Convai Gaze Target");
                // Through the public properties, so the component's own clamping — a full-relevance
                // distance can never exceed the max — applies exactly as it does in the inspector.
                if (request.MaxDistance.HasValue) existing.MaxDistance = request.MaxDistance.Value;
                if (request.Priority.HasValue) existing.Priority = request.Priority.Value;
                if (request.BaseRelevance.HasValue) existing.BaseRelevance = request.BaseRelevance.Value;
                if (request.FullRelevanceDistance.HasValue)
                    existing.FullRelevanceDistance = request.FullRelevanceDistance.Value;
                if (request.AimOffset != null) existing.AimOffset = request.AimOffset.ToVector3();
                EditorUtility.SetDirty(existing);
            }

            return new
            {
                instanceId = ConvaiMcpEntityRef.ToToolId(target),
                name = target.name,
                action = added ? "Added" : updated ? "Updated" : "AlreadyMarked"
            };
        }

        private static bool WouldUpdate(ConvaiGazeTarget target, MarkGazeTargetRequest request)
        {
            if (target == null) return true;
            if (request.Priority.HasValue && target.Priority != request.Priority.Value) return true;
            if (request.BaseRelevance.HasValue &&
                !Mathf.Approximately(target.BaseRelevance, Mathf.Clamp01(request.BaseRelevance.Value))) return true;
            if (request.MaxDistance.HasValue &&
                !Mathf.Approximately(target.MaxDistance, Mathf.Max(0f, request.MaxDistance.Value))) return true;
            if (request.FullRelevanceDistance.HasValue &&
                !Mathf.Approximately(target.FullRelevanceDistance, request.FullRelevanceDistance.Value)) return true;
            return request.AimOffset != null && target.AimOffset != request.AimOffset.ToVector3();
        }

        private static Result MarkResponse(bool dryRun, List<object> results, List<string> warnings, bool remove, List<GameObject> targets)
        {
            string verb = remove ? "unmark" : "mark";
            return Result.Success(
                dryRun ? $"Previewed the gaze targets to {verb}." : $"Finished — gaze targets {verb}ed.",
                dryRun, true, warnings: warnings,
                affectedInstanceIds: targets.ConvertAll(target => ConvaiMcpEntityRef.ToToolId(target)),
                details: new { results }, nextSteps: dryRun
                    ? new[] { $"Call Convai.MarkGazeTarget again with dryRun false to {verb} these objects." }
                    : new[] { "Run Convai.DiagnoseGaze on a character to see the targets it can now notice." });
        }

        // ------------------------------------------------------------------ shared

        /// <summary>
        ///     A stable issue code derived from the finding's own title, so the codes an assistant
        ///     sees stay a projection of the one finding engine rather than a second table that has
        ///     to be kept in step with it.
        /// </summary>
        private static string IssueCode(string title)
        {
            if (string.IsNullOrEmpty(title)) return "GAZE_ISSUE";

            var builder = new StringBuilder("GAZE_", title.Length + 6);
            for (int i = 0; i < title.Length; i++)
                builder.Append(char.IsLetterOrDigit(title[i]) ? char.ToUpperInvariant(title[i]) : '_');
            return builder.ToString();
        }

        private static string BoneName(Transform bone) => bone != null ? bone.name : string.Empty;

        private static string OnOff(bool value) => value ? "on" : "off";

        /// <summary>"ConversationLock" as the dropdown spells it: "Conversation Lock".</summary>
        private static string Humanize(string pascalCase)
        {
            var builder = new StringBuilder(pascalCase.Length + 4);
            for (int i = 0; i < pascalCase.Length; i++)
            {
                if (i > 0 && char.IsUpper(pascalCase[i])) builder.Append(' ');
                builder.Append(pascalCase[i]);
            }

            return builder.ToString();
        }

        private static string[] Names(IReadOnlyList<GazeCapabilityId> capabilities)
        {
            if (capabilities == null) return Array.Empty<string>();
            var names = new string[capabilities.Count];
            for (int i = 0; i < capabilities.Count; i++) names[i] = capabilities[i].ToString();
            return names;
        }

        private static bool Contains(IReadOnlyList<GazeCapabilityId> list, GazeCapabilityId id)
        {
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
                if (list[i] == id) return true;
            return false;
        }
    }
}
