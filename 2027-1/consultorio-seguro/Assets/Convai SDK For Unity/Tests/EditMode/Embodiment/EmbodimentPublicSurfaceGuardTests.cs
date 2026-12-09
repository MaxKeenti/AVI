using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Convai.Modules.Embodiment.Components;
using Convai.Modules.Embodiment.Presets;
using Convai.Modules.ConversationFlow.Components;
using Convai.Modules.ConversationFlow.Profiles;
using Convai.Modules.BodyAnimation.Components;
using Convai.Modules.BodyAnimation.Data;
using Convai.Modules.BodyLanguage.Components;
using Convai.Modules.BodyLanguage.Data;
using Convai.Modules.Emotion.Components;
using Convai.Modules.Emotion.Profiles;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Data;
using Convai.Modules.Gaze.Providers;
using Convai.Runtime.Embodiment.Face;
using Convai.Runtime.Embodiment.Rig;
using Convai.Runtime.Embodiment;
using Convai.Runtime.Components;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Serialization;

namespace Convai.Tests.EditMode.Embodiment
{
    public sealed class EmbodimentPublicSurfaceGuardTests
    {
        private static string PackageRoot => Convai.Editor.ConvaiSdkLocation.SdkRoot;

        [Test]
        public void GazeFocusContract_PublicSurface_IsDeliberateAndStable()
        {
            Assert.AreEqual(0, (int)GazeEyeContactMode.Natural);
            Assert.AreEqual(1, (int)GazeEyeContactMode.ConversationLock);
            Assert.AreEqual(2, (int)GazeEyeContactMode.AlwaysLock);
            Assert.AreEqual(3, (int)GazeEyeContactMode.SpeakingFocus);
            Assert.AreEqual(0, (int)GazeFocusFidelity.Social);
            Assert.AreEqual(1, (int)GazeFocusFidelity.Exact);
            // Ordinals are pinned because they are what a scene file stores. Note that Off being 0
            // does NOT make it the upgrade default: the field is on a MonoBehaviour, whose C#
            // initializer runs before serialized values are applied, so a scene authored before
            // conversation attention existed comes up on the shipped default (Anyone) — which is
            // the ratified decision, not an accident of ordering.
            Assert.AreEqual(0, (int)GazeSpeakerAttention.Off);
            Assert.AreEqual(1, (int)GazeSpeakerAttention.Player);
            Assert.AreEqual(2, (int)GazeSpeakerAttention.Characters);
            Assert.AreEqual(3, (int)GazeSpeakerAttention.Anyone);

            Assert.AreEqual(0, (int)GazeAnchorAimMode.Auto);
            Assert.AreEqual(1, (int)GazeAnchorAimMode.ExactTransform);
            Assert.AreEqual(2, (int)GazeAnchorAimMode.LocalOffset);

            // Stepping Turn is 0 so a scene authored before this option existed keeps the animated
            // turn it already had, rather than silently switching to direct rotation on upgrade.
            Assert.AreEqual(0, (int)GazeBodyTurnStyle.SteppingTurn);
            Assert.AreEqual(1, (int)GazeBodyTurnStyle.SmoothRotation);

            Assert.NotNull(typeof(ConvaiGazeController).GetProperty(nameof(ConvaiGazeController.FocusFidelity)));
            Assert.NotNull(typeof(ConvaiGazeController).GetProperty(nameof(ConvaiGazeController.PlayerAnchorAimMode)));
            Assert.NotNull(typeof(ConvaiGazeController).GetProperty(nameof(ConvaiGazeController.PlayerAnchorAimOffset)));
            Assert.NotNull(typeof(ConvaiGazeController).GetProperty(
                nameof(ConvaiGazeController.AllowScriptedOverridesDuringExactFocus)));

            // How a scene decides where "the player" is, and where they are looking, is a rule game
            // code has to be able to share. Every one of these was internal once, and every caller
            // outside the package had to guess at the rule and then quietly disagree with the eyes.
            Assert.NotNull(typeof(ConvaiGazeController).GetMethod(
                nameof(ConvaiGazeController.TryGetPlayerAnchor)));
            Assert.NotNull(typeof(PlayerAttentionSensor).GetMethod(
                nameof(PlayerAttentionSensor.TryGetPlayerGazeRay)));
            Assert.NotNull(typeof(PlayerAttentionSensor).GetMethod(
                nameof(PlayerAttentionSensor.IsPlayerLookingAt), new[] { typeof(Transform) }));
            Assert.NotNull(typeof(PlayerAttentionSensor).GetMethod(
                nameof(PlayerAttentionSensor.IsPlayerLookingAt), new[] { typeof(Vector3), typeof(float) }));
        }

        [Test]
        public void EmbodimentDataTypes_CarryNoCompatibilityLayer()
        {
            Assembly[] modules =
            {
                typeof(ConvaiEmbodimentPreset).Assembly,
                typeof(ConvaiGazeProfile).Assembly,
                typeof(ConvaiBodyAnimationSet).Assembly,
                typeof(ConvaiBodyLanguageProfile).Assembly,
                typeof(ConvaiEmotionProfile).Assembly,
                typeof(ConvaiConversationFlowProfile).Assembly
            };
            const BindingFlags fieldFlags =
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly;
            var found = new List<string>();
            int checkedTypes = 0;

            foreach (Assembly module in modules)
            foreach (Type type in module.GetTypes())
            {
                bool isAsset = typeof(ScriptableObject).IsAssignableFrom(type);
                bool isData = type.IsDefined(typeof(SerializableAttribute), false) && !type.IsEnum;
                if ((!isAsset && !isData) || type.IsDefined(typeof(CompilerGeneratedAttribute), false)) continue;

                checkedTypes++;
                if (typeof(ISerializationCallbackReceiver).IsAssignableFrom(type))
                    found.Add($"{type.Name} implements ISerializationCallbackReceiver, the hook a field-migration shim needs");
                if (type.IsDefined(typeof(ObsoleteAttribute), false))
                    found.Add($"{type.Name} is [Obsolete]");

                foreach (FieldInfo field in type.GetFields(fieldFlags))
                {
                    if (field.IsNotSerialized || (!field.IsPublic && !field.IsDefined(typeof(SerializeField), false)))
                        continue;

                    string name = $"{type.Name}.{field.Name}";
                    if (field.IsDefined(typeof(HideInInspector), false))
                        found.Add($"{name} is a hidden serialized field, which is how a legacy layout stays alive");
                    if (field.IsDefined(typeof(FormerlySerializedAsAttribute), false))
                        found.Add($"{name} carries [FormerlySerializedAs]");
                    if (field.IsDefined(typeof(ObsoleteAttribute), false))
                        found.Add($"{name} is [Obsolete]");
                    if (Regex.IsMatch(field.Name, "legacy|deprecated|obsolete|schemaVersion", RegexOptions.IgnoreCase))
                        found.Add($"{name} is named as a compatibility field");
                }
            }

            Assert.Greater(checkedTypes, 20, "The scan found too few embodiment data types; check the module list.");

            // Embodiment profiles, sets and configs carry the settings they have today and nothing
            // else. An asset authored against an older layout is handled by the release's migration
            // notes, not by a second copy of its fields that ships forever.
            Assert.IsEmpty(found,
                "An embodiment data type has grown a backward-compatibility layer:\n  " + string.Join("\n  ", found));
        }

        [Test]
        public void EmotionController_RequiresCharacterScopedEvents()
        {
            GameObject root = new("EmotionFilterTestCharacter");
            ConvaiCharacter character = root.AddComponent<ConvaiCharacter>();
            ConvaiEmotionController controller = root.AddComponent<ConvaiEmotionController>();

            try
            {
                SetPrivateField(character, "_characterId", "char-a");
                SetPrivateField(controller, "_character", character);

                Assert.IsTrue((bool)InvokePrivateWithResult(controller, "MatchesCharacter", "char-a"));
                Assert.IsFalse((bool)InvokePrivateWithResult(controller, "MatchesCharacter", "char-b"));
                Assert.IsFalse((bool)InvokePrivateWithResult(controller, "MatchesCharacter", ""));
                Assert.IsFalse((bool)InvokePrivateWithResult(controller, "MatchesCharacter", (object)null));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void AddComponentMenus_ExposeOnlyPublicEmbodimentModules()
        {
            AssertAddComponentMenu<ConvaiEmotionController>("Convai/Embodiment/Emotion");
            // The gaze components were re-pathed 2026-07-28: ten flat, undifferentiated siblings
            // under Convai/Embodiment/ meant a user browsing Add Component could not tell which of
            // the ten they needed. The controller stays alongside the other module entry points;
            // everything optional moved under Convai/Gaze/, with the rarely-added ones one level
            // deeper. No type or namespace changed, so nothing in code or an existing scene broke.
            AssertAddComponentMenu<ConvaiGazeController>("Convai/Embodiment/Gaze");
            AssertAddComponentMenu<ConvaiGazeTarget>("Convai/Gaze/Target");
            AssertAddComponentMenu<PlayerAnchorTargetProvider>("Convai/Gaze/Optional/Player Anchor");
            AssertAddComponentMenu<CharacterGazeTargetProvider>("Convai/Gaze/Optional/Looks At Other Characters");
            AssertAddComponentMenu<PlayerAttentionSensor>("Convai/Gaze/Optional/Notices When You Look");
            AssertAddComponentMenu<GazeReferentialGlances>("Convai/Gaze/Optional/Looks At What It Mentions");
            AssertAddComponentMenu<GazeDynamicContextBridge>("Convai/Gaze/Optional/Talks About What It Sees");
            AssertAddComponentMenu<GazeJointAttention>("Convai/Gaze/Optional/Notices What You Look At");
            AssertAddComponentMenu<ConvaiEyePupilDriver>("Convai/Gaze/Optional/Pupil Response");
            AssertAddComponentMenu<ConvaiBodyAnimationController>("Convai/Embodiment/Body Animation");
            AssertAddComponentMenu<ConvaiBodyLanguageController>("Convai/Embodiment/Body Language");
            AssertAddComponentMenu<ConvaiNavMeshLocomotion>("Convai/Embodiment/NavMesh Locomotion");
            AssertAddComponentMenu<ConvaiEmbodimentPresetBinding>("Convai/Embodiment/Preset");
            AssertAddComponentMenu<ConvaiConversationFlowController>("Convai/Embodiment/Conversation Flow");
            AssertAddComponentMenu<StandardRigBinding>("Convai/Embodiment/Character Rig");

            AssertAddComponentMenu<EmbodimentContext>(string.Empty);
        }

        [Test]
        public void CoreAndLipSync_DoNotReferenceEmbodimentCompositionRoot()
        {
            AssertFileDoesNotContain(
                "SDK/Runtime/Components/ConvaiCharacter.cs",
                "EmbodimentContext",
                "ConvaiCharacter must not know the optional embodiment composition root.");
            AssertFileDoesNotContain(
                "SDK/Modules/LipSync/Components/ConvaiLipSyncComponent.cs",
                "EmbodimentContext",
                "ConvaiLipSyncComponent must not register embodiment providers directly.");
            // The speech contracts (Convai.Runtime.Embodiment.Speech) are the one seam lip sync may name.
            AssertFileDoesNotMatch(
                "SDK/Modules/LipSync/Components/ConvaiLipSyncComponent.cs",
                @"Convai\.Runtime\.Embodiment(?!\.Speech\b)",
                "ConvaiLipSyncComponent must stay embodiment-assembly agnostic.");
            AssertFileDoesNotContain(
                "SDK/Modules/LipSync/Components/LipSyncRuntimeController.cs",
                "EmbodimentContext",
                "LipSync runtime playback must not resolve embodiment context.");
        }

        [Test]
        public void FacialCompositor_IsTheOnlyLipSyncMeshWriter()
        {
            Type[] runtimeTypes = typeof(FacialBlendshapeCompositorHost).Assembly.GetTypes();
            Assert.IsFalse(Array.Exists(runtimeTypes, t => t.Name == "DirectLipSyncBlendshapeOutputSink"),
                "Lip sync must write through FacialBlendshapeCompositorHost, not straight to the mesh.");
            Assert.IsFalse(Array.Exists(runtimeTypes, t => t.Name == "LipSyncBlendshapeOutputSinkFactory"),
                "SkinnedMeshBlendshapeSink creates its compositor output itself.");
        }

        [Test]
        public void ConversationOnlyContext_DoesNotEagerCreateRigOrCompositor()
        {
            GameObject root = new("ConversationOnlyLazyContextTest");

            try
            {
                root.AddComponent<ConvaiCharacter>();
                ConvaiConversationFlowController flow = root.AddComponent<ConvaiConversationFlowController>();
                Assert.IsTrue(EmbodimentContext.TryResolve(flow, out EmbodimentContext context));
                Assert.NotNull(context);

                Assert.IsNull(root.GetComponentInChildren<StandardRigBinding>(true));
                Assert.IsNull(root.GetComponentInChildren<FacialBlendshapeCompositorHost>(true));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        private static object InvokePrivateWithResult(object target, string methodName, params object[] args)
        {
            MethodInfo method = target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(method, $"Missing method {methodName}.");
            return method.Invoke(target, args);
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            FieldInfo field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field, $"Missing field {fieldName}.");
            field.SetValue(target, value);
        }

        private static void AssertAddComponentMenu<T>(string expected)
        {
            AddComponentMenu attribute = typeof(T).GetCustomAttribute<AddComponentMenu>();
            Assert.NotNull(attribute, $"{typeof(T).Name} must declare AddComponentMenu.");
            Assert.AreEqual(expected, attribute.componentMenu);
        }

        private static void AssertFileDoesNotContain(string packageRelativePath, string token, string message)
        {
            string path = Path.Combine(PackageRoot, packageRelativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.IsTrue(File.Exists(path), $"Expected source file to exist: {packageRelativePath}");
            string source = File.ReadAllText(path);
            StringAssert.DoesNotContain(token, source, message);
        }

        private static void AssertFileDoesNotMatch(string packageRelativePath, string pattern, string message)
        {
            string path = Path.Combine(PackageRoot, packageRelativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.IsTrue(File.Exists(path), $"Expected source file to exist: {packageRelativePath}");
            Match match = Regex.Match(File.ReadAllText(path), pattern);
            Assert.IsFalse(match.Success, $"{message} Found: {match.Value}");
        }
    }
}
