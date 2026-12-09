using System.Collections.Generic;
using System.Linq;
using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Modules;
using Convai.Domain.Types;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Data;
using Convai.Modules.BodyAnimation.Editor;
using Convai.Modules.BodyAnimation.Executors;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment;
using Convai.Tests.EditMode.Fixtures;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.BodyAnimation
{
    /// <summary>
    ///     Coverage for <see cref="BodyAnimationTroubleshooter" />: the pure <c>Evaluate</c> findings
    ///     logic (constructed inputs, mirroring <c>GazeSetupTroubleshooterTests</c>) and the
    ///     scene-dependent <c>GatherFrom</c> resolution through the profile.
    /// </summary>
    public sealed class BodyAnimationTroubleshooterTests
    {
        private readonly List<ConvaiSetupFinding> _results = new();
        private readonly List<Object> _cleanup = new();

        [TearDown]
        public void TearDown()
        {
            foreach (Object obj in _cleanup)
            {
                if (obj != null) Object.DestroyImmediate(obj);
            }
            _cleanup.Clear();
        }

        private static BodyAnimationTroubleshooterInput AllGoodInput() => new()
        {
            HasAnimator = true,
            IsHumanoid = true,
            HasAnimatorController = false,
            ApplyRootMotion = false,
            HasProfileAsset = true,
            HasSetAssigned = true,
            HasConfigAssigned = true,
            HasAnyIdle = true,
            HasAnyTalk = true,
            HasAnyListen = true,
            HasAnyThink = true,
            HasBeatGesture = true,
            RigMotionScale = 1f
        };

        [Test]
        public void NoAnimator_YieldsErrorTitledAnimator()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.HasAnimator = false;

            BodyAnimationTroubleshooter.Evaluate(null, null, null, in input, _results);

            ConvaiSetupFinding finding = _results.Single(f => f.Title == "Animator");
            Assert.AreEqual(ConvaiModuleFindingSeverity.Error, finding.Severity);
        }

        [Test]
        public void NotHumanoid_YieldsErrorTitledHumanoidAvatar()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.IsHumanoid = false;

            BodyAnimationTroubleshooter.Evaluate(null, null, null, in input, _results);

            ConvaiSetupFinding finding = _results.Single(f => f.Title == "Humanoid Avatar");
            Assert.AreEqual(ConvaiModuleFindingSeverity.Error, finding.Severity);
        }

        [Test]
        public void NoSetAssigned_YieldsErrorTitledAnimationSet()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.HasSetAssigned = false;

            BodyAnimationTroubleshooter.Evaluate(null, null, null, in input, _results);

            ConvaiSetupFinding finding = _results.Single(f => f.Title == "Animation Set");
            Assert.AreEqual(ConvaiModuleFindingSeverity.Error, finding.Severity);
        }

        [Test]
        public void NoConfigAssigned_YieldsInfoTitledConfig()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.HasConfigAssigned = false;

            BodyAnimationTroubleshooter.Evaluate(null, null, null, in input, _results);

            Assert.IsTrue(_results.Any(f =>
                f.Title == "Config" && f.Severity == ConvaiModuleFindingSeverity.Info));
        }

        [Test]
        public void SetFindings_SurfacedAtTheirOwnSeverityWithTheirIds()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.SetFindings = new List<BodyAnimationFinding>
            {
                new("set.idle.clipMissing", BodyAnimationValidationSeverity.Warning, "Idle[0] has no clip."),
                new("set.idle.notLooping", BodyAnimationValidationSeverity.ReleaseBlocker, "Idle[0] does not loop."),
                new("set.action.nameMissing", BodyAnimationValidationSeverity.Error, "Action[1] has no name.")
            };

            BodyAnimationTroubleshooter.Evaluate(null, null, null, in input, _results);

            Dictionary<string, ConvaiModuleFindingSeverity> issues = _results
                .Where(f => f.Title == "Set Issue")
                .ToDictionary(f => f.Id, f => f.Severity);
            Assert.AreEqual(3, issues.Count);
            Assert.AreEqual(ConvaiModuleFindingSeverity.Warning, issues[$"{ModuleIds.BodyAnimation}.set.idle.clipMissing"]);
            Assert.AreEqual(ConvaiModuleFindingSeverity.Error, issues[$"{ModuleIds.BodyAnimation}.set.idle.notLooping"],
                "A release blocker stops the set shipping, so it reads as an Error.");
            Assert.AreEqual(ConvaiModuleFindingSeverity.Error, issues[$"{ModuleIds.BodyAnimation}.set.action.nameMissing"]);
        }

        [Test]
        public void EmptyTalks_YieldsWarningTitledTalk()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.HasAnyTalk = false;

            BodyAnimationTroubleshooter.Evaluate(null, null, null, in input, _results);

            ConvaiSetupFinding finding = _results.Single(f => f.Title == "Talk");
            Assert.AreEqual(ConvaiModuleFindingSeverity.Warning, finding.Severity);
        }

        [Test]
        public void EmptyListenAndThink_YieldInfoHints()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.HasAnyListen = false;
            input.HasAnyThink = false;

            BodyAnimationTroubleshooter.Evaluate(null, null, null, in input, _results);

            Assert.IsTrue(_results.Any(f => f.Title == "Listen" && f.Severity == ConvaiModuleFindingSeverity.Info));
            Assert.IsTrue(_results.Any(f => f.Title == "Think" && f.Severity == ConvaiModuleFindingSeverity.Info));
        }

        [Test]
        public void NoBeatGesture_YieldsInfoHint()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.HasBeatGesture = false;

            BodyAnimationTroubleshooter.Evaluate(null, null, null, in input, _results);

            Assert.IsTrue(_results.Any(f =>
                f.Title == "Beat Gestures" && f.Severity == ConvaiModuleFindingSeverity.Info));
        }

        [Test]
        public void BeatTaggedActionWithoutAClip_DoesNotCountAsABeatGesture()
        {
            var set = ScriptableObject.CreateInstance<ConvaiBodyAnimationSet>();
            _cleanup.Add(set);
            var beat = new ActionEntry();
            beat.Initialize("nod", null, ActionMaskMode.UpperBody);
            beat.SetCue(GestureCueKind.Beat);
            set.InitializeContent("Test", null, null, new List<ActionEntry> { beat }, null);

            BodyAnimationTroubleshooter.EvaluateSetAsset(set, _results);

            Assert.IsTrue(_results.Any(f => f.Id == BodyAnimationFindingIds.NoBeatGesture));
        }

        [Test]
        public void GatherFrom_ResolvesSetAndConfigFromProfile()
        {
            var root = new GameObject("BodyAnimationTroubleshooterTestCharacter");
            var set = ScriptableObject.CreateInstance<ConvaiBodyAnimationSet>();
            ConvaiBodyAnimationConfig config = ConvaiBodyAnimationConfig.CreateDefault();
            var profile = ScriptableObject.CreateInstance<ConvaiBodyAnimationProfile>();
            _cleanup.Add(root);
            _cleanup.Add(set);
            _cleanup.Add(config);
            _cleanup.Add(profile);

            profile.Initialize(set, config);

            // EmbodimentContext first: without one OnEnable logs a setup error the framework counts as a failure.
            root.AddComponent<EmbodimentContext>();
            ConvaiBodyAnimationController controller = root.AddComponent<ConvaiBodyAnimationController>();

            var serializedController = new SerializedObject(controller);
            SerializedProperty profileProp = serializedController.FindProperty("profile");
            SerializedProperty animatorOverrideProp = serializedController.FindProperty("_animatorOverride");

            Assert.NotNull(profileProp, "ConvaiBodyAnimationController must have a serialized profile field.");
            Assert.NotNull(animatorOverrideProp, "ConvaiBodyAnimationController must have a private _animatorOverride field.");

            profileProp.objectReferenceValue = profile;
            serializedController.ApplyModifiedPropertiesWithoutUndo();

            BodyAnimationTroubleshooterInput input = BodyAnimationTroubleshooter.GatherFrom(
                controller, profileProp, animatorOverrideProp,
                out ConvaiBodyAnimationSet resolvedSet, out _);

            Assert.IsTrue(input.HasProfileAsset);
            Assert.IsTrue(input.HasSetAssigned, "GatherFrom must read the profile's set.");
            Assert.IsTrue(input.HasConfigAssigned, "GatherFrom must read the profile's config.");
            Assert.AreSame(set, resolvedSet);
        }

        // ------------------------------------------------------------------ unified finding model

        /// <summary>
        ///     Every finding must carry a stable id. Surfaces attach behaviour (Fix buttons, deep
        ///     links) to ids, and tests assert on ids rather than display text — an untagged finding
        ///     silently opts out of both.
        /// </summary>
        [Test]
        public void EveryFinding_CarriesAStableId()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.HasAnimatorController = true;
            input.ApplyRootMotion = true;
            input.HasAnyTalk = false;
            input.HasAnyListen = false;
            input.HasAnyThink = false;
            input.HasBeatGesture = false;
            input.SetFindings = new List<BodyAnimationFinding>
            {
                new("set.idle.clipMissing", BodyAnimationValidationSeverity.Warning, "Idle[0] has no clip.")
            };

            BodyAnimationTroubleshooter.Evaluate(null, null, null, in input, _results);

            Assert.IsNotEmpty(_results);
            foreach (ConvaiSetupFinding finding in _results)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(finding.Id),
                    $"Finding '{finding.Title}' has no stable id.");
            }
        }

        /// <summary>A missing set is mechanically fixable — the SDK ships default content.</summary>
        [Test]
        public void NoSetAssigned_OffersTheAssignDefaultContentFix()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.HasSetAssigned = false;

            BodyAnimationTroubleshooter.Evaluate(null, null, null, in input, _results);

            ConvaiSetupFinding finding =
                _results.Single(f => f.Id == BodyAnimationFindingIds.NoSet);
            Assert.IsTrue(finding.IsFixable);
            Assert.AreEqual(BodyAnimationSetupService.DescribeFix(BodyAnimationFixId.AssignDefaultContent),
                finding.FixLabel);
        }

        /// <summary>
        ///     A set that authors overlay content but no mask would drive the full skeleton. This is
        ///     the finding that used to hide inside the generic issue-string list, unfixable without
        ///     parsing its text.
        /// </summary>
        [Test]
        public void MissingUpperBodyMask_WhenNeeded_OffersTheGenerateMaskFix()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.NeedsUpperBodyMask = true;
            input.HasUpperBodyMask = false;

            BodyAnimationTroubleshooter.Evaluate(null, NewSet(), null, in input, _results);

            ConvaiSetupFinding finding =
                _results.Single(f => f.Id == BodyAnimationFindingIds.NoUpperBodyMask);
            Assert.AreEqual(ConvaiModuleFindingSeverity.Error, finding.Severity);
            Assert.IsTrue(finding.IsFixable);
            Assert.AreEqual(BodyAnimationFixes.DescribeSetFix(BodyAnimationFixId.GenerateUpperBodyMask),
                finding.FixLabel);
        }

        /// <summary>A locomotion-only set needs no overlay mask, so its absence is not a fault.</summary>
        [Test]
        public void MissingUpperBodyMask_WhenNotNeeded_IsNotReported()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.NeedsUpperBodyMask = false;
            input.HasUpperBodyMask = false;

            BodyAnimationTroubleshooter.Evaluate(null, null, null, in input, _results);

            Assert.IsFalse(_results.Any(f => f.Id == BodyAnimationFindingIds.NoUpperBodyMask));
        }

        /// <summary>Unmeasured locomotion clips are the usual cause of sliding feet, and fixable.</summary>
        [Test]
        public void UnmeasuredLocomotionClips_OfferTheAnalyzeFix()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.LocomotionClipsMissingMetadata = 4;

            BodyAnimationTroubleshooter.Evaluate(null, NewSet(), null, in input, _results);

            ConvaiSetupFinding finding =
                _results.Single(f => f.Id == BodyAnimationFindingIds.MissingClipMetadata);
            Assert.AreEqual(BodyAnimationFixes.DescribeSetFix(BodyAnimationFixId.AnalyzeClipMetadata),
                finding.FixLabel);
            Assert.IsTrue(finding.Message.Contains("4"),
                "The finding should state how many clips are unmeasured.");
        }

        [Test]
        public void MeasuredLocomotionClips_ReportNothing()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.LocomotionClipsMissingMetadata = 0;

            BodyAnimationTroubleshooter.Evaluate(null, null, null, in input, _results);

            Assert.IsFalse(_results.Any(f => f.Id == BodyAnimationFindingIds.MissingClipMetadata));
        }

        /// <summary>The badge every surface shows must reflect the most serious finding.</summary>
        [Test]
        public void WorstSeverity_ReportsTheMostSeriousFinding()
        {
            _results.Clear();
            Assert.AreEqual(ConvaiModuleFindingSeverity.Ok,
                ConvaiSetupStatus.Worst(_results));

            _results.Add(new ConvaiSetupFinding("info", ConvaiModuleFindingSeverity.Info, "Info", "Info."));
            _results.Add(new ConvaiSetupFinding("error", ConvaiModuleFindingSeverity.Error, "Error", "Error."));
            _results.Add(new ConvaiSetupFinding("warning", ConvaiModuleFindingSeverity.Warning, "Warning", "Warning."));

            Assert.AreEqual(ConvaiModuleFindingSeverity.Error,
                ConvaiSetupStatus.Worst(_results));
        }

        /// <summary>
        ///     Only fixes this class can actually perform may advertise a button — otherwise a
        ///     surface would render a button that does nothing.
        /// </summary>
        [Test]
        public void SetScopedFixes_AreTheOnlyOnesThatDescribeAButton()
        {
            Assert.IsNotNull(BodyAnimationFixes.DescribeSetFix(BodyAnimationFixId.GenerateUpperBodyMask));
            Assert.IsNotNull(BodyAnimationFixes.DescribeSetFix(BodyAnimationFixId.AnalyzeClipMetadata));

            Assert.IsNull(BodyAnimationFixes.DescribeSetFix(BodyAnimationFixId.None));
            Assert.IsNull(BodyAnimationFixes.DescribeSetFix(BodyAnimationFixId.AssignDefaultContent),
                "Character-scoped fixes belong to the setup service, not the set-asset fixer.");
            Assert.IsNull(BodyAnimationFixes.DescribeSetFix(BodyAnimationFixId.AddMovement));
        }

        /// <summary>
        ///     The set inspector's evaluation must produce the same findings as the character path,
        ///     so an authoring problem reads identically from the asset and from the character.
        /// </summary>
        [Test]
        public void EvaluateSetAsset_ProducesTheSameContentFindings()
        {
            var set = ScriptableObject.CreateInstance<ConvaiBodyAnimationSet>();
            _cleanup.Add(set);

            BodyAnimationTroubleshooter.EvaluateSetAsset(set, _results);

            // An empty set has no talk/listen/think content, so those findings must be present —
            // exactly what the character-scoped path reports for the same set.
            Assert.IsTrue(_results.Any(f => f.Id == BodyAnimationFindingIds.NoTalk));
            Assert.IsTrue(_results.Any(f => f.Id == BodyAnimationFindingIds.NoListen));
            Assert.IsTrue(_results.Any(f => f.Id == BodyAnimationFindingIds.NoThink));
        }

        /// <summary>
        ///     Dormant-content findings come from the feature rows: a switch-backed behaviour whose
        ///     content sits behind a setting that is off is reported with its Turn On fix, while
        ///     walk-and-talk clips behind a non-Auto Moving Talk Mode read as idle in the rows only.
        /// </summary>
        [Test]
        public void DormantContent_ComesFromTheFeatureRows()
        {
            var availability = new BodyAnimationFeatureAvailability(
                beatGestures: new BodyAnimationFeatureState(false, true),
                referentialGestures: new BodyAnimationFeatureState(true, false),
                ambientActivities: new BodyAnimationFeatureState(false, true),
                gestureBrackets: default,
                movingTalkAdditive: new BodyAnimationFeatureState(false, true),
                cueTaggedActions: default);
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.FeatureAvailability = availability;

            BodyAnimationTroubleshooter.Evaluate(null, null, NewConfig(), in input, _results);

            Assert.AreEqual(BodyAnimationFixes.DescribeConfigFix(BodyAnimationFixId.EnableBeatGestures),
                _results.Single(f => f.Id == BodyAnimationFindingIds.DormantBeatContent).FixLabel);
            Assert.AreEqual(BodyAnimationFixes.DescribeConfigFix(BodyAnimationFixId.EnableAmbientActivities),
                _results.Single(f => f.Id == BodyAnimationFindingIds.DormantAmbientContent).FixLabel);
            Assert.IsFalse(_results.Any(f => f.Id == BodyAnimationFindingIds.DormantReferentialContent));
            Assert.IsFalse(_results.Any(f => f.Title == "Walking while talking"));

            var rows = new List<ConvaiBodyAnimationFeature>();
            ConvaiBodyAnimationFeatures.DescribeSettings(in availability, rows);
            Assert.AreEqual(BodyAnimationFeatureStateKind.ContentIdle,
                rows.Single(r => r.SettingField == "_movingTalkMode").State);
        }

        // ------------------------------------------------------------------ invisible actions

        [Test]
        public void ActionStrengthZero_YieldsAWarning_WithTheRestoreFix()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.ActionStrengthIsZero = true;

            BodyAnimationTroubleshooter.Evaluate(null, null, NewConfig(), in input, _results);

            ConvaiSetupFinding finding =
                _results.Single(f => f.Id == BodyAnimationFindingIds.ActionStrengthZero);
            Assert.AreEqual(ConvaiModuleFindingSeverity.Warning, finding.Severity);
            Assert.IsTrue(finding.IsFixable, "A fix the finding offers must be one a surface can render as a button.");
            Assert.AreEqual(BodyAnimationFixes.DescribeConfigFix(BodyAnimationFixId.RestoreActionStrength),
                finding.FixLabel);
        }

        [Test]
        public void ActionStrengthAtDefault_YieldsNoActionStrengthFinding()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();

            BodyAnimationTroubleshooter.Evaluate(null, null, null, in input, _results);

            Assert.IsFalse(_results.Any(f => f.Id == BodyAnimationFindingIds.ActionStrengthZero));
        }

        [Test]
        public void RestoreActionStrength_SetsTheConfigBackToFullStrength()
        {
            // A project asset, because a fix refuses to write to an object it cannot persist.
            const string fixture = nameof(BodyAnimationTroubleshooterTests);
            ConvaiBodyAnimationConfig config = ScriptableObject.CreateInstance<ConvaiBodyAnimationConfig>();
            AssetDatabase.CreateAsset(config, TestAssetSandbox.Path(fixture, "ZeroStrength.asset"));
            try
            {
                var serialized = new SerializedObject(config);
                serialized.FindProperty("_actionLayerWeight").floatValue = 0f;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                Assert.AreEqual(0f, config.ActionLayerWeight, "Sanity: the config starts at zero strength.");

                BodyAnimationFixes.ApplyToConfig(config, BodyAnimationFixId.RestoreActionStrength);

                Assert.AreEqual(1f, config.ActionLayerWeight);
            }
            finally
            {
                TestAssetSandbox.Clear(fixture);
            }
        }

        [Test]
        public void UnplayableGestureActions_YieldOneWarningEach_WordedForWhereTheNameCameFrom()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.AvailableGestureNames = "Wave, Bow";
            input.UnplayableGestureActions = new List<BodyAnimationGestureActionIssue>
            {
                new("Gesture", "Gesture", GestureNameSource.ActionName),
                new("Greet", "Salute", GestureNameSource.DefaultGesture)
            };

            BodyAnimationTroubleshooter.Evaluate(null, null, null, in input, _results);

            List<ConvaiSetupFinding> findings =
                _results.Where(f => f.Id == BodyAnimationFindingIds.GestureNotInSet).ToList();
            Assert.AreEqual(2, findings.Count);
            Assert.IsTrue(findings.All(f => f.Severity == ConvaiModuleFindingSeverity.Warning));
            StringAssert.Contains("no 'gesture' parameter", findings[0].Message,
                "An action that falls back to its own name must say so; that fallback is the easy one to miss.");
            StringAssert.Contains("Default Gesture", findings[1].Message);
            Assert.IsTrue(findings.All(f => f.Message.Contains("Wave, Bow")),
                "Every finding must list the gestures the set does have.");
        }

        [Test]
        public void GatherFrom_FindsAPlayGestureActionWhoseGestureIsNotInTheSet()
        {
            ConvaiBodyAnimationController controller = CreateCharacterWithGestureAction(
                actionName: "Gesture", defaultGesture: string.Empty, setActionName: "Wave", out _);

            BodyAnimationTroubleshooterInput input = Gather(controller);

            Assert.IsNotNull(input.UnplayableGestureActions);
            BodyAnimationGestureActionIssue issue = input.UnplayableGestureActions.Single();
            Assert.AreEqual("Gesture", issue.ActionName);
            Assert.AreEqual("Gesture", issue.Gesture);
            Assert.AreEqual(GestureNameSource.ActionName, issue.Source);
            StringAssert.Contains("Wave", input.AvailableGestureNames);
        }

        [Test]
        public void GatherFrom_ReportsNothingWhenThePlayGestureActionMatchesTheSet()
        {
            ConvaiBodyAnimationController controller = CreateCharacterWithGestureAction(
                actionName: "Wave", defaultGesture: string.Empty, setActionName: "Wave", out _);

            BodyAnimationTroubleshooterInput input = Gather(controller);

            Assert.IsTrue(input.UnplayableGestureActions == null || input.UnplayableGestureActions.Count == 0);
        }

        [Test]
        public void GatherFrom_IgnoresDisabledActions()
        {
            ConvaiBodyAnimationController controller = CreateCharacterWithGestureAction(
                actionName: "Gesture", defaultGesture: string.Empty, setActionName: "Wave",
                out ConvaiActionDefinition definition);
            definition.Enabled = false;

            BodyAnimationTroubleshooterInput input = Gather(controller);

            Assert.IsTrue(input.UnplayableGestureActions == null || input.UnplayableGestureActions.Count == 0,
                "A disabled action is never sent to the character, so it cannot fail to play.");
        }

        [Test]
        public void GatherFrom_FlagsZeroActionStrengthOnTheAssignedConfig()
        {
            ConvaiBodyAnimationController controller = CreateCharacterWithGestureAction(
                actionName: "Wave", defaultGesture: string.Empty, setActionName: "Wave", out _);
            ConvaiBodyAnimationConfig config = ScriptableObject.CreateInstance<ConvaiBodyAnimationConfig>();
            _cleanup.Add(config);
            var serializedConfig = new SerializedObject(config);
            serializedConfig.FindProperty("_actionLayerWeight").floatValue = 0f;
            serializedConfig.ApplyModifiedPropertiesWithoutUndo();

            AssignProfile(controller, controller.AssignedAnimationSet, config);

            Assert.IsTrue(Gather(controller).ActionStrengthIsZero);
        }

        [Test]
        public void UnplayableChoiceGestures_OfOneAction_AreReportedInOneFindingNamingEach()
        {
            BodyAnimationTroubleshooterInput input = AllGoodInput();
            input.AvailableGestureNames = "Wave";
            input.UnplayableGestureActions = new List<BodyAnimationGestureActionIssue>
            {
                new("Play Gesture", "Salute", GestureNameSource.Parameter),
                new("Play Gesture", "Bow", GestureNameSource.Parameter),
                new("Play Gesture", "Shrug", GestureNameSource.Parameter)
            };

            BodyAnimationTroubleshooter.Evaluate(null, null, null, in input, _results);

            ConvaiSetupFinding finding =
                _results.Single(f => f.Id == BodyAnimationFindingIds.GestureNotInSet);
            StringAssert.Contains("'Salute', 'Bow' and 'Shrug'", finding.Message,
                "One action with several missing choices is one problem to fix, not one per choice.");
        }

        [Test]
        public void GatherFrom_ReportsEveryChoiceValueTheSetLacks()
        {
            ConvaiBodyAnimationController controller = CreateCharacterWithGestureAction(
                actionName: "Play Gesture", defaultGesture: string.Empty, setActionName: "Wave",
                out ConvaiActionDefinition definition);
            definition.Parameters.Add(new ConvaiActionParameterDefinition
            {
                Name = "gesture",
                Type = ConvaiActionParameterType.Choice,
                Choices = new List<string> { "wave", "Salute", "Bow" }
            });

            BodyAnimationTroubleshooterInput input = Gather(controller);

            CollectionAssert.AreEqual(new[] { "Salute", "Bow" },
                input.UnplayableGestureActions.Select(issue => issue.Gesture).ToArray(),
                "Choice values are matched the way the set resolves names, so 'wave' finds 'Wave'.");
            Assert.IsTrue(input.UnplayableGestureActions.All(issue => issue.Source == GestureNameSource.Parameter));
        }

        [Test]
        public void GatherFrom_ADefinitionThatCannotRun_DoesNotHideALaterDefinitionThatDoes()
        {
            ConvaiBodyAnimationController controller = CreateCharacterWithGestureAction(
                actionName: "Unused", defaultGesture: string.Empty, setActionName: "Wave",
                out ConvaiActionDefinition bound);
            ConvaiActionConfigSource actions = controller.GetComponent<ConvaiActionConfigSource>();
            actions.SetDefinitions(new List<ConvaiActionDefinition>
            {
                new() { ActionName = "Greet" },
                new() { ActionName = "Greet", Executor = bound.Executor }
            });

            BodyAnimationTroubleshooterInput input = Gather(controller);

            Assert.IsNotNull(input.UnplayableGestureActions,
                "The runtime drops the first 'Greet' (no behavior, no executor type) before de-duplicating, " +
                "so the second 'Greet' is the one that runs and must be audited.");
            Assert.AreEqual("Greet", input.UnplayableGestureActions.Single().ActionName);
        }

        [Test]
        public void GatherFrom_IgnoresActionsBoundToAnotherBehavior()
        {
            ConvaiBodyAnimationController controller = CreateCharacterWithGestureAction(
                actionName: "Gesture", defaultGesture: string.Empty, setActionName: "Wave",
                out ConvaiActionDefinition definition);
            definition.Executor = controller.gameObject.AddComponent<ConvaiUnityEventActionExecutor>();

            BodyAnimationTroubleshooterInput input = Gather(controller);

            Assert.IsTrue(input.UnplayableGestureActions == null || input.UnplayableGestureActions.Count == 0,
                "Only Play Gesture actions ask the Animation Set for a gesture.");
        }

        [Test]
        public void GatherFrom_IgnoresConvaiActionsComponentsOfOtherCharacters()
        {
            ConvaiBodyAnimationController controller = CreateCharacterWithGestureAction(
                actionName: "Gesture", defaultGesture: string.Empty, setActionName: "Wave",
                out ConvaiActionDefinition definition);
            Object.DestroyImmediate(controller.GetComponent<ConvaiActionConfigSource>());
            var definitions = new List<ConvaiActionDefinition> { definition };

            var outerCharacter = new GameObject("OuterCharacter");
            _cleanup.Add(outerCharacter);
            outerCharacter.AddComponent<ConvaiActionConfigSource>().SetDefinitions(definitions);
            controller.transform.SetParent(outerCharacter.transform, false);

            var innerCharacter = new GameObject("InnerCharacter");
            innerCharacter.transform.SetParent(controller.transform, false);
            innerCharacter.AddComponent<ConvaiActionConfigSource>().SetDefinitions(definitions);

            BodyAnimationTroubleshooterInput input = Gather(controller);

            Assert.IsTrue(input.UnplayableGestureActions == null || input.UnplayableGestureActions.Count == 0,
                "The character reads only the Convai Actions component on its own object, not one that " +
                "belongs to an enclosing or a nested character.");
        }

        private ConvaiBodyAnimationSet NewSet()
        {
            var set = ScriptableObject.CreateInstance<ConvaiBodyAnimationSet>();
            _cleanup.Add(set);
            return set;
        }

        private ConvaiBodyAnimationConfig NewConfig()
        {
            ConvaiBodyAnimationConfig config = ConvaiBodyAnimationConfig.CreateDefault();
            _cleanup.Add(config);
            return config;
        }

        /// <summary>
        ///     A character as the forum report had it: a Convai Actions component with one Play
        ///     Gesture action, and an Animation Set whose only gesture is <paramref name="setActionName" />.
        /// </summary>
        private ConvaiBodyAnimationController CreateCharacterWithGestureAction(
            string actionName,
            string defaultGesture,
            string setActionName,
            out ConvaiActionDefinition definition)
        {
            var root = new GameObject("BodyAnimationGestureAuditTestCharacter");
            _cleanup.Add(root);
            root.AddComponent<ConvaiCharacter>();
            var actions = root.AddComponent<ConvaiActionConfigSource>();
            var executor = root.AddComponent<ConvaiPlayGestureActionExecutor>();
            var serializedExecutor = new SerializedObject(executor);
            serializedExecutor.FindProperty("_defaultGesture").stringValue = defaultGesture;
            serializedExecutor.ApplyModifiedPropertiesWithoutUndo();

            definition = new ConvaiActionDefinition { ActionName = actionName, Executor = executor };
            actions.SetDefinitions(new List<ConvaiActionDefinition> { definition });

            var clip = new AnimationClip { name = setActionName };
            _cleanup.Add(clip);
            var entry = new ActionEntry();
            entry.Initialize(setActionName, clip, ActionMaskMode.UpperBody);
            var set = ScriptableObject.CreateInstance<ConvaiBodyAnimationSet>();
            _cleanup.Add(set);
            set.InitializeContent("Starter", null, null, new List<ActionEntry> { entry }, null);

            ConvaiBodyAnimationController controller = root.AddComponent<ConvaiBodyAnimationController>();
            AssignProfile(controller, set, null);
            return controller;
        }

        private void AssignProfile(
            ConvaiBodyAnimationController controller, ConvaiBodyAnimationSet set, ConvaiBodyAnimationConfig config)
        {
            var profile = ScriptableObject.CreateInstance<ConvaiBodyAnimationProfile>();
            _cleanup.Add(profile);
            profile.Initialize(set, config);
            var serializedController = new SerializedObject(controller);
            serializedController.FindProperty("profile").objectReferenceValue = profile;
            serializedController.ApplyModifiedPropertiesWithoutUndo();
        }

        private static BodyAnimationTroubleshooterInput Gather(ConvaiBodyAnimationController controller)
        {
            var serializedController = new SerializedObject(controller);
            return BodyAnimationTroubleshooter.GatherFrom(
                controller,
                serializedController.FindProperty("profile"),
                serializedController.FindProperty("_animatorOverride"),
                out _,
                out _);
        }
    }
}
