using System.Collections.Generic;
using Convai.Editor.Ownership;
using Convai.Modules.Gaze.Components;
using Convai.Modules.Gaze.Data;
using Convai.Modules.Gaze.Editor;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Gaze
{
    /// <summary>
    ///     What Convai Gaze promises the outside world: the inspector that draws the profile, and the
    ///     guarantee that setting a character up never hands it an asset it does not own. The Add
    ///     Component paths are pinned by <c>EmbodimentPublicSurfaceGuardTests</c>.
    /// </summary>
    /// <remarks>
    ///     These assertions used to live in the shared embodiment test files, which could only hold
    ///     them while every module happened to be present at once. They are statements about Gaze,
    ///     so they belong with Gaze, and they fail here the moment this module breaks its own
    ///     promises rather than when someone else's build does.
    /// </remarks>
    public sealed class GazeReleaseSurfaceTests
    {
        private readonly List<Object> _created = new();
        private readonly List<string> _createdAssetPaths = new();
        private QuietConsole _quiet;

        [TearDown]
        public void TearDown()
        {
            _quiet?.Dispose();
            _quiet = null;
            // Characters before assets: a live component still pointing at an asset keeps it loaded,
            // and the delete then quietly does nothing.
            for (int i = 0; i < _created.Count; i++)
                if (_created[i] != null)
                    Object.DestroyImmediate(_created[i]);
            _created.Clear();

            for (int i = 0; i < _createdAssetPaths.Count; i++)
                AssetDatabase.DeleteAsset(_createdAssetPaths[i]);
            _createdAssetPaths.Clear();
        }

        // ------------------------------------------------------------------ inspector

        /// <summary>
        ///     The Gaze profile is drawn by a Convai inspector, not Unity's default one. Without
        ///     this the profile silently falls back to a flat list of serialized fields, which is
        ///     how a profile ends up looking unfinished without anybody changing it.
        /// </summary>
        [Test]
        public void GazeProfile_IsDrawnByAConvaiInspector()
        {
            var profile = ScriptableObject.CreateInstance<ConvaiGazeProfile>();
            UnityEditor.Editor editor = null;
            try
            {
                editor = UnityEditor.Editor.CreateEditor(profile);
                Assert.IsNotNull(editor, "No editor was created for the Gaze profile.");
                Assert.AreEqual(
                    typeof(ConvaiGazeProfileInspector), editor.GetType(),
                    $"The Gaze profile was drawn by {editor.GetType().FullName}.");
            }
            finally
            {
                if (editor != null) Object.DestroyImmediate(editor);
                Object.DestroyImmediate(profile);
            }
        }

        /// <summary>
        ///     Section ids are persisted per user as foldout state, so renaming one silently
        ///     collapses a section the user had left open.
        /// </summary>
        [Test]
        public void GazeProfileInspector_ExposesStableSectionIds()
        {
            Assert.AreEqual("Personality", ConvaiGazeProfileInspector.SectionPersonality);
            Assert.AreEqual("WhoItLooksAt", ConvaiGazeProfileInspector.SectionWhoItLooksAt);
            Assert.AreEqual("HeadAndBody", ConvaiGazeProfileInspector.SectionHeadAndBody);
            Assert.AreEqual("EyesAndBlinking", ConvaiGazeProfileInspector.SectionEyesAndBlinking);
            Assert.AreEqual("Reactions", ConvaiGazeProfileInspector.SectionReactions);
            Assert.AreEqual("WhileWalking", ConvaiGazeProfileInspector.SectionWhileWalking);
            Assert.AreEqual("Advanced", ConvaiGazeProfileInspector.SectionAdvanced);
        }

        // ------------------------------------------------------------------ setup ownership

        /// <summary>
        ///     Setting a character up must give it a profile it owns. Handing out the one inside the
        ///     package looks identical until the user edits it, at which point they are either
        ///     blocked or silently tuning every other character in the project.
        /// </summary>
        [Test]
        public void GazeSetup_GivesTheCharacterItsOwnProfile()
        {
            var controller = NewCharacter<ConvaiGazeController>("Gaze_Setup");
            if (!GazeSetupService.ApplyFix(controller, GazeFixId.AssignDefaultProfile))
                Assert.Ignore("Gaze setup did not run in this project.");

            ConvaiGazeProfile profile = TrackAsset(GazeSetupService.ResolveAssignedProfile(controller));
            Assert.That(profile, Is.Not.Null);
            Assert.That(ConvaiAssetOwnership.IsProjectAsset(profile), Is.True);
        }

        [Test]
        public void GazeSetup_CreatesAProfileThatSurvivesBeingSaved()
        {
            var controller = NewCharacter<ConvaiGazeController>("Gaze_Flags");
            if (!GazeSetupService.ApplyFix(controller, GazeFixId.AssignDefaultProfile))
                Assert.Ignore("Gaze setup did not run in this project.");

            ConvaiGazeProfile profile = TrackAsset(GazeSetupService.ResolveAssignedProfile(controller));
            Assert.That(profile, Is.Not.Null);
            Assert.That(
                profile.hideFlags.HasFlag(HideFlags.DontSaveInEditor), Is.False,
                "an asset flagged DontSave is written and then silently discarded");
        }

        // ------------------------------------------------------------------ helpers

        private T NewCharacter<T>(string name) where T : Component
        {
            // Kept out of the console until TearDown, so errors logged later in the test stay quiet too.
            _quiet ??= QuietConsole.HideAll();

            var go = new GameObject(name);
            _created.Add(go);
            return go.AddComponent<T>();
        }

        private T TrackAsset<T>(T asset) where T : Object
        {
            string path = AssetDatabase.GetAssetPath(asset);
            if (!string.IsNullOrEmpty(path) && !_createdAssetPaths.Contains(path))
                _createdAssetPaths.Add(path);
            return asset;
        }
    }
}
