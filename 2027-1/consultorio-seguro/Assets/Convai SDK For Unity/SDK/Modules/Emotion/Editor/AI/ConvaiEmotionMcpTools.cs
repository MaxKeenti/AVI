using Convai.Editor.Ownership;
using Convai.Editor;
using System;
using System.Collections.Generic;
using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Semantics;
using Convai.Domain.Embodiment.Taxonomy;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Modules.Emotion.Components;
using Convai.Modules.Emotion.Profiles;
using Convai.Runtime.Components;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using static Convai.Editor.AI.ConvaiMcpResponses;
using static Convai.Editor.AI.ConvaiMcpAuthoringRun;
using AuthoringFailure = Convai.Editor.AI.ConvaiMcpAuthoringRun.Failure;

namespace Convai.Modules.Emotion.Editor.AI
{
    /// <summary>
    ///     Ownership of a personality, as this assembly is allowed to hold it.
    /// </summary>
    /// <remarks>
    ///     The Convai MCP assemblies reach only <c>Convai.Editor.AI</c> and their own module's editor
    ///     assembly, never the editor UI assembly the shared ownership vocabulary lives in. The
    ///     verdict still comes from that one shared scan — this only carries it, so a tool and the
    ///     inspector cannot describe the same character differently.
    /// </remarks>
    internal readonly struct EmotionOwnership
    {
        private EmotionOwnership(bool shipsWithSdk, int userCount, bool affectsOthers, string message)
        {
            RequiresProjectCopy = shipsWithSdk;
            UserCount = userCount;
            EditingAffectsOthers = affectsOthers;
            NoticeMessage = message;
        }

        internal bool RequiresProjectCopy { get; }
        internal int UserCount { get; }
        internal bool EditingAffectsOthers { get; }
        internal string NoticeMessage { get; }

        internal static EmotionOwnership Of(ConvaiEmotionProfile profile)
        {
            EmotionPersonality.DescribeOwnership(
                profile, out bool shipsWithSdk, out int users, out bool affectsOthers, out string message);
            return new EmotionOwnership(shipsWithSdk, users, affectsOthers, message);
        }
    }


    /// <summary>Input for <c>Convai.ConfigureEmotion</c>.</summary>
    [ConvaiMcpTool("Convai.ConfigureEmotion")]
    public sealed class ConfigureEmotionRequest
    {
        [ConvaiMcpParameter(Required = true)]
        public long CharacterInstanceId { get; set; }
        public string PersonalityAssetPath { get; set; } = string.Empty;
        public EmotionDetectionMode? EmotionDetection { get; set; }
        public string RestingMood { get; set; } = string.Empty;
        public float? RestingMoodStrength { get; set; }
        public bool DryRun { get; set; } = true;
    }

    /// <summary>Input for <c>Convai.DiagnoseEmotion</c>.</summary>
    [ConvaiMcpTool("Convai.DiagnoseEmotion")]
    public sealed class DiagnoseEmotionRequest
    {
        public long CharacterInstanceId { get; set; }
        public bool IncludeRuntimeState { get; set; } = true;
    }

    /// <summary>Input for <c>Convai.InspectEmotionPersonalities</c>.</summary>
    [ConvaiMcpTool("Convai.InspectEmotionPersonalities")]
    public sealed class InspectEmotionPersonalitiesRequest
    {
        public string[] FolderPaths { get; set; } = Array.Empty<string>();
    }

    /// <summary>Input for <c>Convai.TuneEmotionPersonality</c>.</summary>
    [ConvaiMcpTool("Convai.TuneEmotionPersonality")]
    public sealed class TuneEmotionPersonalityRequest
    {
        [ConvaiMcpParameter(Required = true)]
        public long CharacterInstanceId { get; set; }
        public CharacterDemeanor? CharacterType { get; set; }
        public string RestingMood { get; set; } = string.Empty;
        public float? RestingMoodStrength { get; set; }
        public float? HowStronglyItShows { get; set; }
        public float? HowQuicklyItReacts { get; set; }
        public bool? NeverSitsPerfectlyStill { get; set; }
        public bool? MoodFollowsConversation { get; set; }
        public bool? ShowsMoreThanOneEmotion { get; set; }
        public bool? PicksUpOtherCharactersMoods { get; set; }
        public bool MakePersonalityUnique { get; set; }
        public bool DryRun { get; set; } = true;
    }

    /// <summary>
    ///     Convai Emotions tools: give a character a face
    ///     that reacts to what is said, see what it will actually do, and tune its temperament
    ///     without quietly restyling every other character that shares its personality.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Every verdict comes from <see cref="EmotionSetupService" /> and
    ///         <see cref="EmotionTroubleshooter" /> — the same code the component inspector's
    ///         checklist and the Emotion editor window draw. This class contains no check of its
    ///         own, so an assistant and the editor cannot describe the same character differently.
    ///     </para>
    ///     <para>
    ///         Settings live in two places with very different blast radii. Emotion detection and
    ///         this character's own resting mood are fields on the component, so
    ///         <c>Convai.ConfigureEmotion</c> writes them freely. Everything else — character type,
    ///         the personality's resting mood, the feel switches — lives on a
    ///         <see cref="ConvaiEmotionProfile" /> that may be shared by every character in the
    ///         scene, so it is reached only through <c>Convai.TuneEmotionPersonality</c>, which
    ///         copies before it writes.
    ///     </para>
    ///     <para>
    ///         Nothing here reads a stored field to answer "is this on?" — see
    ///         <see cref="ConvaiEmotionBehaviours" /> for why that would be wrong.
    ///     </para>
    /// </remarks>
    internal static class ConvaiEmotionMcpTools
    {
        private const string ConfigureTool = Convai.Editor.ConvaiMcpToolCatalog.ConfigureEmotion;

        private const string AddComponentMenuPath = "Add Component → Convai → Embodiment → Emotion";
        private const string SetUpRoute =
            "select the character, open the Emotion component and press Set Up Emotions";
        private const string EditorWindowPath = "Convai → Emotion Editor";

        private const string FaceFixAdvice =
            "Emotions move a face by driving its blendshapes, so the character needs a skinned mesh " +
            "that has some. Import the model with blendshapes enabled, or use a character whose face " +
            "can deform.";

        private const string RestingMoodNeutralKeyword = "Neutral";
        private const string RestingMoodUseProfileKeyword = "UseProfile";

        // ------------------------------------------------------------------ configure

        public static object Configure(ConfigureEmotionRequest request) =>
            Run(EditorApplication.isPlayingOrWillChangePlaymode, () => PlanConfigure(request));

        private static Plan PlanConfigure(ConfigureEmotionRequest request)
        {
            request ??= new ConfigureEmotionRequest();
            if (!ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, true,
                    out ConvaiCharacter character, out string error))
                return Stop(AuthoringFailure.Create(ConvaiMcpResolvers.CharacterErrorCode, error));

            EmotionDetectionMode? detection = request.EmotionDetection;
            if (detection.HasValue && Array.IndexOf(EmotionDetectionModes.Order, detection.Value) < 0)
            {
                return Stop(AuthoringFailure.Create("INVALID_DETECTION", $"'{detection.Value}' is not an emotion detection setting. Use Responsive (updates " +
                    "while the reply is spoken), Accurate (one reading of the whole reply), or Off.", new { requiredInputs = new[] { "emotionDetection" } }));
            }

            if (!TryResolvePersonality(request.PersonalityAssetPath, out ConvaiEmotionProfile personality,
                    out error))
            {
                return Stop(AuthoringFailure.Create("PERSONALITY_NOT_FOUND", error, new { setUpRoute = SetUpRoute,
                    availablePersonalities = DescribeAvailablePersonalities() }));
            }

            var controller = character.GetComponentInChildren<ConvaiEmotionController>(true);
            bool hadController = controller != null;

            // Adding a component that can never move a face is not a favour. A character that
            // already has one is a choice the user made, so tuning it stays allowed and the blocker
            // is reported as a finding instead.
            if (!hadController)
            {
                if (EmotionSetupService.ResolveFaceMeshes(character).Count == 0)
                {
                    return Stop(AuthoringFailure.Create("EMOTION_FACE", $"'{character.gameObject.name}' cannot show emotions yet: no skinned mesh " +
                        "with blendshapes was found under it.", new { blocker = "No skinned mesh with blendshapes found. Emotions need a face " +
                                      "that can deform.",
                    advice = FaceFixAdvice,
                    characterInstanceId = ConvaiMcpEntityRef.ToToolId(character.gameObject) }, nextSteps: new[] { FaceFixAdvice, "Then call Convai.ConfigureEmotion again." }));
                }
            }

            var changes = new List<string>(4);
            var notes = new List<string>(3);
            if (!hadController)
            {
                changes.Add("Add the Emotion component to this character");
                changes.Add(
                    $"Set {EmotionEditorStrings.DetectionField.text} to {EmotionDetectionModes.Default} " +
                    "(what a new character starts on)");
            }

            ConvaiEmotionProfile assigned = EmotionSetupService.ResolveAssignedProfile(controller);
            if (personality != null && assigned != personality)
                changes.Add($"Set {EmotionEditorStrings.ProfileField.text}: '{personality.name}'");

            if (detection.HasValue && (!hadController || ReadDetection(controller) != detection.Value))
                changes.Add($"Set {EmotionEditorStrings.DetectionField.text} to {detection.Value}");

            bool wantsRestingMood = !string.IsNullOrWhiteSpace(request.RestingMood);
            string restingMoodLabel = string.Empty;
            if (wantsRestingMood)
            {
                if (!TryResolveRestingMood(request.RestingMood, personality ?? assigned,
                        out restingMoodLabel, out error))
                {
                    return Stop(AuthoringFailure.Create("UNKNOWN_EMOTION", error, new { requiredInputs = new[] { "restingMood" },
                    knownEmotions = ListEmotionLabels(personality ?? assigned) }));
                }

                changes.Add(string.IsNullOrEmpty(restingMoodLabel)
                    ? "Set this character to rest at the personality's mood"
                    : string.Equals(restingMoodLabel, RestingMoodNeutralKeyword, StringComparison.Ordinal)
                        ? "Set this character to rest neutral, overriding the personality"
                        : $"Set this character to rest at {restingMoodLabel}");
            }

            if (request.RestingMoodStrength.HasValue)
                changes.Add($"Set this character's resting strength to {request.RestingMoodStrength.Value:0.00}");

            return Prepare(request.DryRun, "Configure Convai Emotion", () => character.gameObject.scene,
                changes.Count == 0 ? null : Apply, dryRun => ConfigureResponse(dryRun, character, controller, changes, notes));

            void Apply()
            {
                if (controller == null)
                    controller = Undo.AddComponent<ConvaiEmotionController>(character.gameObject);

                Undo.RecordObject(controller, "Configure Convai Emotion");
                var serialized = new SerializedObject(controller);

                if (personality != null)
                    serialized.FindProperty("profile").objectReferenceValue = personality;

                // Written as a VALUE. enumValueIndex indexes the enum's declaration order
                // (Off, Llm, Nrclex), which is not the order these are presented in — using it here
                // is what shipped the two detection providers swapped.
                if (detection.HasValue)
                    serialized.FindProperty("detectionMode").intValue = (int)detection.Value;

                if (wantsRestingMood)
                {
                    serialized.FindProperty("initialMoodLabel").stringValue =
                        string.Equals(restingMoodLabel, RestingMoodNeutralKeyword, StringComparison.Ordinal)
                            ? "neutral"
                            : restingMoodLabel;

                    // Picking a mood while the strength sits at 0 is the control that looks set and
                    // does nothing, so a mood without a strength gets a usable one.
                    if (!string.IsNullOrEmpty(restingMoodLabel) &&
                        !string.Equals(restingMoodLabel, RestingMoodNeutralKeyword, StringComparison.Ordinal) &&
                        !request.RestingMoodStrength.HasValue &&
                        serialized.FindProperty("initialMoodIntensity").floatValue <= 0f)
                    {
                        serialized.FindProperty("initialMoodIntensity").floatValue =
                            EmotionPersonalityTable.DefaultRestingMoodIntensity;
                        notes.Add(
                            "Gave this character's resting mood a usable strength of " +
                            $"{EmotionPersonalityTable.DefaultRestingMoodIntensity}, since a mood at 0 " +
                            "strength shows nothing.");
                    }
                }

                if (request.RestingMoodStrength.HasValue)
                {
                    serialized.FindProperty("initialMoodIntensity").floatValue =
                        Mathf.Clamp01(request.RestingMoodStrength.Value);
                }

                serialized.ApplyModifiedProperties();
            }
        }

        // ------------------------------------------------------------------ diagnose

        public static object Diagnose(DiagnoseEmotionRequest request)
        {
            request ??= new DiagnoseEmotionRequest();
            if (!ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, true,
                    out ConvaiCharacter character, out string error))
                return Envelope(false, error, new { code = ConvaiMcpResolvers.CharacterErrorCode });

            long characterId = ConvaiMcpEntityRef.ToToolId(character.gameObject);
            ConvaiEmotionReport report = ConvaiEmotionReport.For(character.gameObject);

            if (!report.IsPresent)
            {
                bool canHost = EmotionSetupService.ResolveFaceMeshes(character).Count > 0;
                return Envelope(true, $"'{character.gameObject.name}' has no Emotion component yet.",
                    new
                    {
                        present = false,
                        readiness = Readiness(report),
                        isWorking = false,
                        characterInstanceId = characterId,
                        summary = report.Summary,
                        checks = Array.Empty<object>(),
                        issues = new[]
                        {
                            CharacterIssue("EMOTION_COMPONENT_MISSING", "Warning",
                                "This character has no Emotion component, so its face never reacts to " +
                                $"anything that is said. Add it with {AddComponentMenuPath} — then " +
                                $"{SetUpRoute} to give it a personality. Detection starts on " +
                                $"{EmotionDetectionModes.Default}, " +
                                "so it works as soon as it is added.",
                                character.gameObject.name, characterId, characterId, canHost, ConfigureTool)
                        },
                        nextSteps = canHost
                            ? new[]
                            {
                                $"Add Emotions to '{character.gameObject.name}' — {AddComponentMenuPath}, " +
                                "or call Convai.ConfigureEmotion.",
                                "Then run Convai.DiagnoseEmotion again to see what its face offers."
                            }
                            : new[]
                            {
                                "No skinned mesh with blendshapes was found under this character, so " +
                                "it has no face to move.",
                                FaceFixAdvice
                            }
                    });
            }

            long componentId = ConvaiMcpEntityRef.ToToolId(report.Controller);
            return Envelope(
                true,
                report.IsWorking
                    ? $"Convai Emotions are working on '{character.gameObject.name}'."
                    : $"Convai Emotions will not show on '{character.gameObject.name}' yet.",
                new
                {
                    present = true,
                    readiness = Readiness(report),
                    isWorking = report.IsWorking,
                    characterInstanceId = characterId,
                    componentInstanceId = componentId,
                    summary = report.Summary,
                    checks = DescribeChecks(report.Preflight),
                    issues = DescribeIssues(report, characterId, componentId),
                    detection = DescribeDetection(report),
                    restingMood = DescribeRestingMood(report),
                    personality = DescribePersonality(report),
                    behaviour = DescribeBehaviours(report),
                    whyTheFaceMightNotMove = BuildWhyTheFaceMightNotMove(report),
                    runtime = DescribeRuntime(report, request.IncludeRuntimeState),
                    nextSteps = BuildNextSteps(report)
                });
        }

        // ------------------------------------------------------------------ personalities

        public static object InspectPersonalities(InspectEmotionPersonalitiesRequest request)
        {
            request ??= new InspectEmotionPersonalitiesRequest();

            string[] folders = request.FolderPaths is { Length: > 0 } ? request.FolderPaths : null;
            string[] guids = folders == null
                ? AssetDatabase.FindAssets("t:ConvaiEmotionProfile")
                : AssetDatabase.FindAssets("t:ConvaiEmotionProfile", folders);

            Dictionary<ConvaiEmotionProfile, List<string>> usage = GatherPersonalityUsage();
            var personalities = new List<object>(guids.Length);

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var profile = AssetDatabase.LoadAssetAtPath<ConvaiEmotionProfile>(path);
                if (profile == null) continue;

                usage.TryGetValue(profile, out List<string> users);
                EmotionOwnership ownership = EmotionOwnership.Of(profile);

                personalities.Add(new
                {
                    name = profile.name,
                    assetPath = path,
                    characterType = DescribeCharacterType(profile),
                    readsAs = DescribeReadsAs(profile),
                    restingMood = DescribeProfileRestingMood(profile),
                    shipsWithSdk = ownership.RequiresProjectCopy,
                    isEditableInPlace = !ownership.EditingAffectsOthers,
                    usedByCharacterCount = users?.Count ?? 0,
                    usedByCharacters = users ?? (IReadOnlyList<string>)Array.Empty<string>()
                });
            }

            return Envelope(
                true,
                personalities.Count == 0
                    ? "This project has no Convai emotion personalities."
                    : $"Found {personalities.Count} Convai emotion personality asset(s).",
                new
                {
                    count = personalities.Count,
                    personalities,
                    setUpRoute = SetUpRoute,
                    message = personalities.Count == 0
                        ? "A character with no personality is not broken — it expresses what it feels " +
                          $"on the Convai defaults. To give one a temperament, {SetUpRoute}, which " +
                          "creates a personality asset for it."
                        : "Assign one with Convai.ConfigureEmotion. A personality used by several " +
                          "characters tunes all of them, so Convai.TuneEmotionPersonality gives a " +
                          "character its own copy before changing anything.",
                    nextSteps = personalities.Count == 0
                        ? new[] { $"To create a personality, {SetUpRoute}." }
                        : new[]
                        {
                            "Call Convai.ConfigureEmotion with personalityAssetPath to give a " +
                            "character one of these.",
                            "Call Convai.TuneEmotionPersonality to change how a character feels — it " +
                            "copies a shared or SDK personality first, so no other character moves."
                        }
                });
        }

        // ------------------------------------------------------------------ tune

        public static object Tune(TuneEmotionPersonalityRequest request)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                return AuthoringFailure.Create("PLAY_MODE_ACTIVE", PlayModeRefusal).ToResponse();

            request ??= new TuneEmotionPersonalityRequest();
            if (!ConvaiMcpResolvers.TryCharacter(request.CharacterInstanceId, true,
                    out ConvaiCharacter character, out string error))
                return AuthoringFailure.Create(ConvaiMcpResolvers.CharacterErrorCode, error).ToResponse();

            var controller = character.GetComponentInChildren<ConvaiEmotionController>(true);
            if (controller == null)
            {
                return AuthoringFailure.Create("EMOTION_COMPONENT_MISSING", $"'{character.gameObject.name}' has no Emotion component, so it has no personality " +
                    "to tune. Call Convai.ConfigureEmotion first.", nextSteps: new[] { "Call Convai.ConfigureEmotion to add Emotions to this character." }).ToResponse();
            }

            ConvaiEmotionProfile profile = EmotionSetupService.ResolveAssignedProfile(controller);
            if (profile == null)
            {
                return AuthoringFailure.Create("PERSONALITY_MISSING", $"'{character.gameObject.name}' has no personality assigned, so there is nothing " +
                    "to tune. These tools never create one from nothing — assign an existing " +
                    $"personality with Convai.ConfigureEmotion, or {SetUpRoute}.", new { setUpRoute = SetUpRoute,
                    availablePersonalities = DescribeAvailablePersonalities() }, nextSteps: new[]
                        {
                            "Run Convai.InspectEmotionPersonalities to see what this project has.",
                            $"Or {SetUpRoute} to create one for this character."
                        }).ToResponse();
            }

            CharacterDemeanor? characterType = request.CharacterType;
            if (characterType.HasValue && !IsCharacterType(characterType.Value))
            {
                return AuthoringFailure.Create("UNKNOWN_CHARACTER_TYPE", $"'{characterType.Value}' is not a Convai character type. Use Composed, Warm, Energetic or Reserved.", new { requiredInputs = new[] { "characterType" } }).ToResponse();
            }

            string restingMoodLabel = string.Empty;
            bool wantsRestingMood = !string.IsNullOrWhiteSpace(request.RestingMood);
            if (wantsRestingMood &&
                !TryResolveRestingMood(request.RestingMood, profile, out restingMoodLabel, out error))
            {
                return AuthoringFailure.Create("UNKNOWN_EMOTION", error, new { requiredInputs = new[] { "restingMood" },
                    knownEmotions = ListEmotionLabels(profile) }).ToResponse();
            }

            EmotionOwnership ownership = EmotionOwnership.Of(profile);
            List<object> changed = DescribeRequestedChanges(
                profile, characterType, wantsRestingMood, restingMoodLabel, request);

            if (changed.Count == 0)
            {
                return TuneResponse(request.DryRun, false, character, controller, profile, ownership,
                    changed, string.Empty,
                    new List<string> { "Nothing to change — this personality already reads that way." },
                    Array.Empty<string>());
            }

            bool needsConsent = ownership.EditingAffectsOthers && !request.MakePersonalityUnique;
            if (needsConsent)
            {
                return AuthoringFailure.Create("PERSONALITY_SHARED_CONSENT_REQUIRED", $"'{profile.name}' {(ownership.RequiresProjectCopy ? "ships with the Convai SDK" : $"is used by {ownership.UserCount} characters")}, " +
                    "so it was not changed. Call again with makePersonalityUnique true to give " +
                    $"'{character.gameObject.name}' its own copy and tune that instead.", new { requiredInputs = new[] { "makePersonalityUnique" },
                    ownership = DescribeOwnership(profile, ownership),
                    wouldCreateAssetNamed = EmotionPersonality.PredictedCopyPath(controller),
                    changedFields = changed }, nextSteps: new[]
                        {
                            "Call Convai.TuneEmotionPersonality again with makePersonalityUnique true " +
                            "to copy this personality for this character and apply the changes to the copy.",
                            $"Or tune '{profile.name}' by hand in the Inspector if every character " +
                            "using it should change."
                        }).ToResponse();
            }

            if (request.DryRun)
            {
                return TuneResponse(true, false, character, controller, profile, ownership, changed,
                    ownership.EditingAffectsOthers
                        ? EmotionPersonality.PredictedCopyPath(controller)
                        : string.Empty,
                    new List<string>(), Array.Empty<string>());
            }

            var notes = new List<string>(3);
            var warnings = new List<string>(2);
            string createdAssetPath = string.Empty;

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                if (ownership.EditingAffectsOthers)
                {
                    Undo.RecordObject(controller, "Tune Convai Emotion Profile");
                    if (!EmotionPersonality.TryMakeUnique(profile, controller,
                            out var copy))
                    {
                        Undo.RevertAllDownToGroup(group);
                        return AuthoringFailure.Create("COPY_FAILED", copy.FailureReason).ToResponse();
                    }

                    profile = (ConvaiEmotionProfile)copy.Target;
                    createdAssetPath = copy.AssetPath;
                    notes.Add(
                        $"Gave '{character.gameObject.name}' its own personality at '{createdAssetPath}' " +
                        "and changed only that. No other character was affected.");
                    warnings.Add(
                        "Creating an asset cannot be undone with Ctrl+Z. Delete " +
                        $"'{createdAssetPath}' to reverse this.");
                }

                ApplyTuning(profile, characterType, wantsRestingMood, restingMoodLabel, request);

                EditorSceneManager.MarkSceneDirty(character.gameObject.scene);
                Undo.SetCurrentGroupName("Tune Convai Emotion Profile");
                Undo.CollapseUndoOperations(group);
            }
            catch (Exception exception)
            {
                Undo.RevertAllDownToGroup(group);
                return AuthoringFailure.Create("AUTHORING_FAILED", exception.Message).ToResponse();
            }

            return TuneResponse(false, true, character, controller, profile,
                EmotionOwnership.Of(profile), changed, createdAssetPath, notes, warnings);
        }

        // ------------------------------------------------------------------ configure helpers

        private static Result ConfigureResponse(
            bool dryRun,
            ConvaiCharacter character,
            ConvaiEmotionController controller,
            List<string> changes,
            List<string> notes)
        {
            ConvaiEmotionReport report = ConvaiEmotionReport.For(controller);

            if (report.IsPresent && report.Profile == null)
            {
                notes.Add(
                    "This character has no personality assigned, so it expresses what it feels on " +
                    $"the Convai defaults. To give it a temperament, {SetUpRoute}, or assign an " +
                    "existing one — run Convai.InspectEmotionPersonalities to see them.");
            }

            var nextSteps = new List<string>(3);
            if (report.State == ConvaiCapabilityReadiness.Blocked) nextSteps.Add(report.Blocker);
            if (report.State == ConvaiCapabilityReadiness.Inert)
            {
                nextSteps.Add(
                    "Emotion detection is Off, so this character will never receive anything to " +
                    "feel. Call Convai.ConfigureEmotion with emotionDetection \"Responsive\".");
            }

            if (dryRun && changes.Count > 0)
                nextSteps.Add("Call Convai.ConfigureEmotion again with dryRun false to apply these changes.");
            if (!dryRun) nextSteps.Add("Run Convai.DiagnoseEmotion to confirm what this character will do.");

            return Result.Success(dryRun ? "Previewed the Convai Emotions setup." : "Configured Convai Emotions.",
                dryRun, true, changes, notes: notes,
                blockers: report.State == ConvaiCapabilityReadiness.Blocked
                    ? new[] { new { code = "EMOTION_FACE", message = report.Blocker } }
                    : Array.Empty<object>(),
                readiness: new ConvaiMcpAuthoringRun.Readiness(report.State.ToString(), report.IsWorking, report.Blocker, report.Summary),
                character: character.gameObject, component: controller,
                affectedInstanceIds: new[] { ConvaiMcpEntityRef.ToToolId(character.gameObject) },
                details: new
                {
                    detection = report.IsPresent ? DescribeDetection(report) : null,
                    restingMood = report.IsPresent ? DescribeRestingMood(report) : null,
                    personality = report.IsPresent
                    ? DescribePersonality(report)
                    : (object)new { assigned = false, message = "No Emotion component on this character yet." },
                    availablePersonalities = DescribeAvailablePersonalities()
                }, nextSteps: nextSteps);
        }

        /// <summary>Reads the stored mode by VALUE — never <c>enumValueIndex</c>. See the class remarks.</summary>
        private static EmotionDetectionMode ReadDetection(ConvaiEmotionController controller) =>
            (EmotionDetectionMode)new SerializedObject(controller).FindProperty("detectionMode").intValue;

        private static bool TryResolvePersonality(
            string path, out ConvaiEmotionProfile personality, out string error)
        {
            personality = null;
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(path)) return true;

            personality = AssetDatabase.LoadAssetAtPath<ConvaiEmotionProfile>(path);
            if (personality != null) return true;

            error = $"No Convai emotion personality exists at '{path}'. Run " +
                    "Convai.InspectEmotionPersonalities to see what this project has, or " +
                    $"{SetUpRoute} to create one. These tools never create a personality from nothing.";
            return false;
        }

        /// <summary>
        ///     Resolves a requested resting mood against the character's own vocabulary.
        /// </summary>
        /// <returns>
        ///     Empty for "defer to the personality", <see cref="RestingMoodNeutralKeyword" /> for
        ///     "force no resting mood", otherwise the canonical label.
        /// </returns>
        private static bool TryResolveRestingMood(
            string requested, ConvaiEmotionProfile profile, out string label, out string error)
        {
            label = string.Empty;
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(requested)) return true;

            string trimmed = requested.Trim();
            if (string.Equals(trimmed, RestingMoodUseProfileKeyword, StringComparison.OrdinalIgnoreCase))
                return true;

            if (string.Equals(trimmed, RestingMoodNeutralKeyword, StringComparison.OrdinalIgnoreCase))
            {
                label = RestingMoodNeutralKeyword;
                return true;
            }

            if (profile == null)
            {
                // With no personality there is no vocabulary to check against, and inventing one
                // would let a typo through. The built-in set is what the runtime would use.
                label = trimmed;
                return true;
            }

            bool synthesized = false;
            Taxonomy.EmotionTaxonomyAsset taxonomy = null;
            try
            {
                taxonomy = profile.ResolveTaxonomyOrDefault(out synthesized);
                if (taxonomy.TryResolve(trimmed, out EmotionDescriptor descriptor))
                {
                    label = descriptor.IsNeutral ? RestingMoodNeutralKeyword : descriptor.Label;
                    return true;
                }

                error = $"This character's vocabulary has no emotion called '{trimmed}'. " +
                        $"It knows: {string.Join(", ", ListEmotionLabels(profile))}.";
                return false;
            }
            finally
            {
                if (synthesized && taxonomy != null) UnityEngine.Object.DestroyImmediate(taxonomy);
            }
        }

        private static string[] ListEmotionLabels(ConvaiEmotionProfile profile)
        {
            if (profile == null) return Array.Empty<string>();

            bool synthesized = false;
            Taxonomy.EmotionTaxonomyAsset taxonomy = null;
            try
            {
                taxonomy = profile.ResolveTaxonomyOrDefault(out synthesized);
                IReadOnlyList<EmotionDescriptor> emotions = taxonomy.Emotions;
                var labels = new List<string>(emotions.Count);
                for (int i = 0; i < emotions.Count; i++)
                    if (!emotions[i].IsNeutral)
                        labels.Add(emotions[i].Label);
                return labels.ToArray();
            }
            finally
            {
                if (synthesized && taxonomy != null) UnityEngine.Object.DestroyImmediate(taxonomy);
            }
        }

        // ------------------------------------------------------------------ diagnose helpers

        private static object Readiness(in ConvaiEmotionReport report) => new
        {
            state = report.State.ToString(),
            isWorking = report.IsWorking,
            blocker = report.Blocker,
            message = report.Summary
        };

        private static object[] DescribeChecks(EmotionPreflight preflight) =>
            ConvaiMcpAuthoringRun.DescribeChecks(preflight.Checks);

        /// <summary>
        ///     The setup service's blockers and the troubleshooter's findings, serialised with their
        ///     own severities and wording. Never a second opinion about the same character.
        /// </summary>
        private static object[] DescribeIssues(
            in ConvaiEmotionReport report, long characterId, long componentId)
        {
            var issues = new List<object>(6);

            IReadOnlyList<ConvaiSetupFinding> checks = report.Preflight.Checks;
            if (checks != null)
            {
                for (int i = 0; i < checks.Count; i++)
                {
                    if (checks[i].Severity != ConvaiModuleFindingSeverity.Error) continue;
                    issues.Add(CharacterIssue(
                        checks[i].Id, nameof(ConvaiModuleFindingSeverity.Error),
                        $"{checks[i].Message} {FaceFixAdvice}", checks[i].Title,
                        componentId, characterId, false, ConfigureTool));
                }
            }

            IReadOnlyList<ConvaiSetupFinding> findings = report.Findings;
            for (int i = 0; i < findings.Count; i++)
            {
                ConvaiSetupFinding finding = findings[i];
                issues.Add(CharacterIssue(
                    finding.Id,
                    finding.Severity.ToString(),
                    finding.IsFixable
                        ? $"{finding.Message} In the Inspector this is the '{finding.FixLabel}' button."
                        : finding.Message,
                    finding.Title, componentId, characterId,
                    finding.Id == EmotionTroubleshooter.DetectionOffId, ConfigureTool));
            }

            return issues.ToArray();
        }

        private static object DescribeDetection(in ConvaiEmotionReport report) => new
        {
            mode = report.ModeName,
            description = EmotionDetectionModes.DescriptionFor(report.DetectionMode),
            isOff = report.DetectionMode == EmotionDetectionMode.Off,
            message = report.DetectionMode == EmotionDetectionMode.Off
                ? "Off, so no feelings ever arrive and nothing below can show. This setting is the " +
                  "source of truth — it is not read from any dashboard or backend configuration."
                : "This setting is the source of truth — it is not read from any dashboard or " +
                  "backend configuration."
        };

        /// <summary>
        ///     What the character rests at, and which link of the chain decided it.
        /// </summary>
        /// <remarks>
        ///     The authored chain is deterministic and reported as such. A live <c>SetMood()</c>
        ///     call and mood drift are indistinguishable from outside the runtime, so in Play Mode
        ///     the live value is reported beside the authored one with both candidate causes named,
        ///     rather than guessing at one and stating it as fact.
        /// </remarks>
        private static object DescribeRestingMood(in ConvaiEmotionReport report)
        {
            EmotionRestingMood resting = report.RestingMood;
            ConvaiEmotionController controller = report.Controller;

            bool playing = EditorApplication.isPlaying && controller != null && controller.isActiveAndEnabled;
            EmotionReading live = playing ? controller.Current : default;
            string liveLabel = playing ? live.MoodLabel : string.Empty;
            float liveScore = playing ? live.MoodScore : 0f;
            bool differs = playing &&
                           (!string.Equals(liveLabel, resting.Label, StringComparison.OrdinalIgnoreCase) ||
                            Mathf.Abs(liveScore - resting.Intensity) > 0.02f);

            return new
            {
                effectiveLabel = resting.Label,
                effectiveStrength = resting.Intensity,
                decidedBy = resting.Source.ToString(),
                decidedByMeaning = DescribeRestingMoodSource(resting.Source),
                explanation = resting.Explanation,
                suppressed = resting.Suppressed,
                labelResolves = resting.LabelResolves,
                live = !playing
                    ? null
                    : new
                    {
                        label = liveLabel,
                        strength = liveScore,
                        differsFromAuthored = differs,
                        message = differs
                            ? "The live resting mood differs from what is authored. Either gameplay " +
                              "code called SetMood on this character, or its mood is following the " +
                              "conversation — from outside the runtime these look the same, so both " +
                              "are named rather than one being guessed at. ClearMood returns it to " +
                              "the authored mood."
                            : "The live resting mood matches what is authored."
                    }
            };
        }

        private static string DescribeRestingMoodSource(EmotionRestingMoodSource source) => source switch
        {
            EmotionRestingMoodSource.ProfileBaseline =>
                "The personality's own resting mood, shared by every character using it.",
            EmotionRestingMoodSource.InitialMoodOverride =>
                "This character's own resting mood, set on its Emotion component and overriding " +
                "the personality.",
            EmotionRestingMoodSource.ForcedNeutralOverride =>
                "This character is deliberately set to rest neutral, which suppresses the " +
                "personality's resting mood rather than falling through to it.",
            _ => "Nothing sets a resting mood, so the face relaxes to plain neutral."
        };

        private static object DescribePersonality(in ConvaiEmotionReport report)
        {
            ConvaiEmotionProfile profile = report.Profile;
            if (profile == null)
            {
                return new
                {
                    assigned = false,
                    assetPath = string.Empty,
                    characterType = string.Empty,
                    setUpRoute = SetUpRoute,
                    message = "No personality is assigned, so this character expresses what it feels " +
                              "on the Convai defaults — which drive a face. Give it one to shape its " +
                              "temperament."
                };
            }

            EmotionOwnership ownership = EmotionOwnership.Of(profile);
            return new
            {
                assigned = true,
                name = profile.name,
                assetPath = AssetDatabase.GetAssetPath(profile),
                characterType = DescribeCharacterType(profile),
                readsAs = DescribeReadsAs(profile),
                restingMood = DescribeProfileRestingMood(profile),
                howStronglyItShows = profile.IntensityOffset,
                howQuicklyItReacts = profile.LerpSpeed,
                ownership = DescribeOwnership(profile, ownership),
                message = ownership.EditingAffectsOthers
                    ? $"{ownership.NoticeMessage} Convai.TuneEmotionPersonality does that copy for you."
                    : $"This personality belongs to this character alone, so " +
                      "Convai.TuneEmotionPersonality can change it directly."
            };
        }

        private static object DescribeOwnership(
            ConvaiEmotionProfile profile, EmotionOwnership ownership) => new
        {
            assetPath = AssetDatabase.GetAssetPath(profile),
            shipsWithSdk = ownership.RequiresProjectCopy,
            usedByCharacterCount = ownership.UserCount,
            mustCopyBeforeTuning = ownership.EditingAffectsOthers,
            message = ownership.NoticeMessage
        };

        private static object[] DescribeBehaviours(in ConvaiEmotionReport report)
        {
            IReadOnlyList<ConvaiEmotionBehaviour> behaviours = ConvaiEmotionBehaviours.Describe(in report);
            var described = new object[behaviours.Count];
            for (int i = 0; i < behaviours.Count; i++)
            {
                described[i] = new
                {
                    label = behaviours[i].Label,
                    effective = behaviours[i].Effective,
                    why = behaviours[i].Why
                };
            }

            return described;
        }

        /// <summary>
        ///     The direct answer to "why isn't this character's face doing anything?", cheapest
        ///     cause first. A projection — every entry restates something else in the same response.
        /// </summary>
        private static string[] BuildWhyTheFaceMightNotMove(in ConvaiEmotionReport report)
        {
            var reasons = new List<string>(8);

            if (report.HasBlocker) reasons.Add($"{report.Blocker} {FaceFixAdvice}");

            if (report.DetectionMode == EmotionDetectionMode.Off)
            {
                reasons.Add(
                    "Emotion detection is Off, so this character never receives anything to feel. " +
                    "Nothing else can make the face move until that changes.");
            }

            IReadOnlyList<ConvaiSetupFinding> findings = report.Findings;
            for (int i = 0; i < findings.Count; i++)
                if (findings[i].IsIssue)
                    reasons.Add($"{findings[i].Title}: {findings[i].Message}");

            IReadOnlyList<ConvaiEmotionBehaviour> behaviours = ConvaiEmotionBehaviours.Describe(in report);
            for (int i = 0; i < behaviours.Count; i++)
                if (!behaviours[i].Effective && !string.IsNullOrEmpty(behaviours[i].Why))
                    reasons.Add($"{behaviours[i].Label}: {behaviours[i].Why}");

            if (!EditorApplication.isPlaying)
            {
                reasons.Add(
                    "Nothing moves a face in Edit Mode — emotions arrive from a live conversation. " +
                    "Press Play and talk to the character, or hold an expression from the Emotion " +
                    "component's Live section to see it without a conversation.");
            }

            if (reasons.Count == 0)
                reasons.Add("Nothing is stopping this character's face reacting to what is said.");

            return reasons.ToArray();
        }

        private static object DescribeRuntime(in ConvaiEmotionReport report, bool include)
        {
            ConvaiEmotionController controller = report.Controller;
            if (!include || !EditorApplication.isPlaying || controller == null ||
                !controller.isActiveAndEnabled) return null;

            EmotionReading current = controller.Current;
            return new
            {
                currentEmotion = current.DominantLabel,
                strength = current.DominantScore,
                restingMood = current.MoodLabel,
                restingMoodStrength = current.MoodScore,
                faceShapeCount = report.Preflight.ResolvedShapeCount,
                message = "The current emotion is what the character is expressing right now; the " +
                          "resting mood is its temperament underneath, and never appears as the " +
                          "current emotion."
            };
        }

        private static string[] BuildNextSteps(in ConvaiEmotionReport report)
        {
            var steps = new List<string>(4);

            if (report.HasBlocker)
            {
                steps.Add($"{report.Blocker} {FaceFixAdvice}");
                return steps.ToArray();
            }

            if (report.DetectionMode == EmotionDetectionMode.Off)
            {
                steps.Add(
                    "Turn emotions on: call Convai.ConfigureEmotion with emotionDetection " +
                    "\"Responsive\" (updates while the reply is spoken) or \"Accurate\" (one reading " +
                    "of the whole reply, better in any language other than English).");
            }

            if (report.Profile == null)
            {
                steps.Add(
                    "This character works as it is. To shape its temperament, run " +
                    "Convai.InspectEmotionPersonalities and assign one with Convai.ConfigureEmotion, " +
                    $"or {SetUpRoute}.");
            }
            else
            {
                steps.Add(
                    "Change how this character feels with Convai.TuneEmotionPersonality — it copies " +
                    "a shared or SDK personality first, so no other character moves. Every setting " +
                    $"is also editable by hand at {EditorWindowPath}.");
            }

            if (!EditorApplication.isPlaying)
                steps.Add("Press Play and run this again to see what the character is actually feeling.");

            if (steps.Count == 0)
                steps.Add("Nothing needs doing — this character's face reacts to what is said.");

            return steps.ToArray();
        }

        // ------------------------------------------------------------------ personality helpers

        private static string DescribeCharacterType(ConvaiEmotionProfile profile)
        {
            CharacterDemeanor? type = EmotionDemeanorTooling.Identify(profile);
            return type.HasValue ? CharacterDemeanors.DisplayName(type.Value) : "Custom";
        }

        private static string DescribeReadsAs(ConvaiEmotionProfile profile)
        {
            CharacterDemeanor? type = EmotionDemeanorTooling.Identify(profile);
            if (!type.HasValue)
                return "Tuned away from all four character types, so it reads as its own thing.";

            for (int i = 0; i < EmotionPersonality.Archetypes.Length; i++)
                if (EmotionPersonality.Archetypes[i].Type == type.Value)
                    return EmotionPersonality.Archetypes[i].Description;

            return string.Empty;
        }

        private static string DescribeProfileRestingMood(ConvaiEmotionProfile profile)
        {
            if (profile == null) return "neutral";
            return !string.IsNullOrWhiteSpace(profile.BaselineEmotionLabel) && profile.BaselineIntensity > 0f
                ? $"{profile.BaselineEmotionLabel} at {profile.BaselineIntensity:0.00}"
                : "neutral";
        }

        private static object[] DescribeAvailablePersonalities()
        {
            string[] guids = AssetDatabase.FindAssets("t:ConvaiEmotionProfile");
            var described = new List<object>(guids.Length);
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                var profile = AssetDatabase.LoadAssetAtPath<ConvaiEmotionProfile>(path);
                if (profile == null) continue;

                described.Add(new
                {
                    name = profile.name,
                    assetPath = path,
                    characterType = DescribeCharacterType(profile),
                    readsAs = DescribeReadsAs(profile),
                    shipsWithSdk = EmotionPersonality.ShipsWithSdk(profile)
                });
            }

            return described.ToArray();
        }

        private static Dictionary<ConvaiEmotionProfile, List<string>> GatherPersonalityUsage()
        {
            var usage = new Dictionary<ConvaiEmotionProfile, List<string>>();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;

                GameObject[] roots = scene.GetRootGameObjects();
                for (int r = 0; r < roots.Length; r++)
                {
                    ConvaiEmotionController[] controllers =
                        roots[r].GetComponentsInChildren<ConvaiEmotionController>(true);
                    for (int c = 0; c < controllers.Length; c++)
                    {
                        ConvaiEmotionProfile profile =
                            EmotionSetupService.ResolveAssignedProfile(controllers[c]);
                        if (profile == null) continue;

                        if (!usage.TryGetValue(profile, out List<string> names))
                        {
                            names = new List<string>(2);
                            usage[profile] = names;
                        }

                        names.Add(controllers[c].gameObject.name);
                    }
                }
            }

            return usage;
        }

        // ------------------------------------------------------------------ tune helpers

        private static bool IsCharacterType(CharacterDemeanor type)
        {
            for (int i = 0; i < EmotionPersonality.Archetypes.Length; i++)
                if (EmotionPersonality.Archetypes[i].Type == type)
                    return true;
            return false;
        }

        /// <summary>
        ///     What this request would change, computed identically for a preview and for a real
        ///     run so the two can never disagree.
        /// </summary>
        private static List<object> DescribeRequestedChanges(
            ConvaiEmotionProfile profile,
            CharacterDemeanor? characterType,
            bool wantsRestingMood,
            string restingMoodLabel,
            TuneEmotionPersonalityRequest request)
        {
            var changed = new List<object>(9);

            if (characterType.HasValue && EmotionDemeanorTooling.Identify(profile) != characterType.Value)
            {
                changed.Add(Change(ConvaiPersonalityText.CharacterType.text, DescribeCharacterType(profile),
                    CharacterDemeanors.DisplayName(characterType.Value)));
            }

            if (wantsRestingMood)
            {
                string next = string.Equals(restingMoodLabel, RestingMoodNeutralKeyword, StringComparison.Ordinal)
                    ? "neutral"
                    : restingMoodLabel;
                if (!string.Equals(profile.BaselineEmotionLabel ?? string.Empty, next,
                        StringComparison.OrdinalIgnoreCase))
                    changed.Add(Change(EmotionConfigLabels.ForField("baselineEmotionLabel"), DescribeProfileRestingMood(profile), next));
            }

            AddFloatChange(changed, EmotionConfigLabels.ForField("baselineIntensity"), profile.BaselineIntensity,
                request.RestingMoodStrength);
            AddFloatChange(changed, EmotionConfigLabels.ForField("intensityOffset"), profile.IntensityOffset,
                request.HowStronglyItShows);
            AddFloatChange(changed, EmotionConfigLabels.ForField("lerpSpeed"), profile.LerpSpeed,
                request.HowQuicklyItReacts);

            AddBoolChange(changed, EmotionConfigLabels.ForField("microExpressionsEnabled"), profile.MicroExpressionsEnabled,
                request.NeverSitsPerfectlyStill);
            AddBoolChange(changed, EmotionConfigLabels.ForField("moodDriftEnabled"), profile.MoodDriftEnabled,
                request.MoodFollowsConversation);
            AddBoolChange(changed, EmotionConfigLabels.ShowsMoreThanOneEmotion.text, profile.MaxSimultaneousEmotions > 1,
                request.ShowsMoreThanOneEmotion);
            AddBoolChange(changed, EmotionConfigLabels.ForField("contagionEnabled"), profile.ContagionEnabled,
                request.PicksUpOtherCharactersMoods);

            return changed;
        }

        private static void ApplyTuning(
            ConvaiEmotionProfile profile,
            CharacterDemeanor? characterType,
            bool wantsRestingMood,
            string restingMoodLabel,
            TuneEmotionPersonalityRequest request)
        {
            // Character type first: it writes every field the individual knobs below also touch, so
            // an explicit knob in the same call must win over the preset it came with.
            if (characterType.HasValue) EmotionDemeanorTooling.Apply(profile, characterType.Value);

            var serialized = new SerializedObject(profile);
            serialized.Update();

            if (wantsRestingMood)
            {
                bool forcedNeutral = string.Equals(restingMoodLabel, RestingMoodNeutralKeyword,
                    StringComparison.Ordinal);
                serialized.FindProperty("baselineEmotionLabel").stringValue =
                    forcedNeutral ? string.Empty : restingMoodLabel;

                // A resting mood at 0 strength is a control that looks set and does nothing.
                if (!forcedNeutral && !request.RestingMoodStrength.HasValue &&
                    serialized.FindProperty("baselineIntensity").floatValue <= 0f)
                    serialized.FindProperty("baselineIntensity").floatValue =
                        EmotionPersonalityTable.DefaultRestingMoodIntensity;

                if (forcedNeutral) serialized.FindProperty("baselineIntensity").floatValue = 0f;
            }

            if (request.RestingMoodStrength.HasValue)
                serialized.FindProperty("baselineIntensity").floatValue =
                    Mathf.Clamp01(request.RestingMoodStrength.Value);
            if (request.HowStronglyItShows.HasValue)
                serialized.FindProperty("intensityOffset").floatValue =
                    Mathf.Clamp(request.HowStronglyItShows.Value, -1f, 1f);
            if (request.HowQuicklyItReacts.HasValue)
                serialized.FindProperty("lerpSpeed").floatValue =
                    Mathf.Clamp(request.HowQuicklyItReacts.Value, 0.1f, 20f);

            if (request.NeverSitsPerfectlyStill.HasValue)
                serialized.FindProperty("microExpressionsEnabled").boolValue =
                    request.NeverSitsPerfectlyStill.Value;
            if (request.MoodFollowsConversation.HasValue)
                serialized.FindProperty("moodDriftEnabled").boolValue =
                    request.MoodFollowsConversation.Value;
            if (request.ShowsMoreThanOneEmotion.HasValue)
            {
                SerializedProperty maxEmotions = serialized.FindProperty("maxSimultaneousEmotions");
                if (request.ShowsMoreThanOneEmotion.Value != maxEmotions.intValue > 1)
                    maxEmotions.intValue = request.ShowsMoreThanOneEmotion.Value ? 2 : 1;
            }
            if (request.PicksUpOtherCharactersMoods.HasValue)
                serialized.FindProperty("contagionEnabled").boolValue =
                    request.PicksUpOtherCharactersMoods.Value;

            serialized.ApplyModifiedProperties();
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
        }

        private static object TuneResponse(
            bool dryRun,
            bool applied,
            ConvaiCharacter character,
            ConvaiEmotionController controller,
            ConvaiEmotionProfile profile,
            EmotionOwnership ownership,
            List<object> changed,
            string createdAssetPath,
            List<string> notes,
            IReadOnlyList<string> warnings)
        {
            ConvaiEmotionReport report = ConvaiEmotionReport.For(controller);

            var nextSteps = new List<string>(3);
            if (dryRun && changed.Count > 0)
            {
                nextSteps.Add(ownership.EditingAffectsOthers
                    ? "Call Convai.TuneEmotionPersonality again with dryRun false and " +
                      "makePersonalityUnique true to apply these to a copy made for this character."
                    : "Call Convai.TuneEmotionPersonality again with dryRun false to apply these.");
            }

            if (applied)
                nextSteps.Add("Run Convai.DiagnoseEmotion to confirm what this character will now do.");

            return Result.Success(
                dryRun
                    ? "Previewed the Convai emotion personality changes."
                    : applied
                        ? "Tuned the Convai emotion personality."
                        : "Nothing needed changing.",
                dryRun, true, changes: changed, notes: notes, warnings: warnings,
                character: character.gameObject, component: controller,
                affectedInstanceIds: new[] { ConvaiMcpEntityRef.ToToolId(profile) },
                details: new
                {
                    applied,
                    ownership = DescribeOwnership(profile, ownership),
                    requiresConsent = ownership.EditingAffectsOthers,
                    createdAssetPath,
                    behaviour = DescribeBehaviours(report)
                }, nextSteps: nextSteps).ToResponse();
        }

        private static object Change(string label, object from, object to) => new { label, from, to };

        private static void AddFloatChange(
            List<object> changed, string label, float current, float? requested)
        {
            if (!requested.HasValue) return;
            if (Mathf.Abs(current - requested.Value) <= 1e-4f) return;
            changed.Add(Change(label, current, requested.Value));
        }

        private static void AddBoolChange(
            List<object> changed, string label, bool current, bool? requested)
        {
            if (!requested.HasValue || current == requested.Value) return;
            changed.Add(Change(label, current, requested.Value));
        }

        private static string SanitizeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "Character";
            var builder = new System.Text.StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
                builder.Append(char.IsLetterOrDigit(name[i]) ? name[i] : '_');
            return builder.ToString();
        }
    }
}
