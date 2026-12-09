using System;
using Convai.Runtime.Components;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     EditMode coverage for <see cref="ConvaiPlayerView" />, which answers "where is the player"
    ///     for every movement and attention behavior — and, since it became public, for Action
    ///     Behaviors written outside the package too.
    /// </summary>
    [TestFixture]
    public sealed class ConvaiPlayerViewTests
    {
        [OneTimeTearDown]
        public void OneTimeTearDown() => Convai.Runtime.Logging.ConvaiLogger.ClearSinks();

        [TearDown]
        public void TearDown()
        {
            foreach (GameObject gameObject in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (gameObject != null &&
                    gameObject.name.StartsWith("ConvaiPlayerViewTests_", StringComparison.Ordinal))
                    UnityEngine.Object.DestroyImmediate(gameObject);
            }

            if (_renderTexture != null)
            {
                _renderTexture.Release();
                UnityEngine.Object.DestroyImmediate(_renderTexture);
                _renderTexture = null;
            }

            foreach (Camera camera in _suppressedCameras)
                if (camera != null) camera.enabled = true;
            _suppressedCameras.Clear();
        }

        private readonly System.Collections.Generic.List<Camera> _suppressedCameras = new();
        private RenderTexture _renderTexture;

        /// <summary>Disables every enabled camera so the view ladder has nothing it did not create.</summary>
        private void SuppressAllCameras()
        {
            foreach (Camera camera in Camera.allCameras)
            {
                if (camera == null || !camera.enabled) continue;
                camera.enabled = false;
                _suppressedCameras.Add(camera);
            }
        }

        private static Camera NewCamera(string suffix) => NewGameObject(suffix).AddComponent<Camera>();

        [Test]
        public void ResolveView_ExplicitAnchor_WinsOverTheMainCamera()
        {
            Camera main = NewCamera("Main");
            Transform anchor = NewGameObject("XrAnchor").transform;

            Assert.That(ConvaiPlayerView.ResolveView(anchor, null, main), Is.SameAs(anchor));
        }

        [Test]
        public void ResolveView_MainCamera_IsFollowedEachCall()
        {
            Camera first = NewCamera("FirstMain");
            Camera replacement = NewCamera("ReplacementMain");

            Assert.That(ConvaiPlayerView.ResolveView(null, null, first), Is.SameAs(first.transform));
            Assert.That(ConvaiPlayerView.ResolveView(null, null, replacement), Is.SameAs(replacement.transform));
        }

        [Test]
        public void ResolveView_NoMainCamera_ScansForAnEligibleCameraAndRescansWhenItIsDisabled()
        {
            SuppressAllCameras();
            Camera offscreen = NewCamera("Offscreen");
            _renderTexture = new RenderTexture(16, 16, 0);
            offscreen.targetTexture = _renderTexture;
            Camera first = NewCamera("FirstScreen");
            Camera second = NewCamera("SecondScreen");
            second.enabled = false;

            Assert.That(ConvaiPlayerView.ResolveView(null, null, null), Is.SameAs(first.transform),
                "A camera rendering to a texture must never stand in for the player.");

            first.enabled = false;
            second.enabled = true;

            Assert.That(ConvaiPlayerView.ResolveView(null, null, null), Is.SameAs(second.transform),
                "A cached camera that is no longer eligible must be replaced, not kept.");
        }

        [Test]
        public void ResolveView_NoCamera_FallsBackToTheConvaiPlayer()
        {
            SuppressAllCameras();
            ConvaiPlayer player = NewGameObject("ViewPlayer").AddComponent<ConvaiPlayer>();

            Assert.That(ConvaiPlayerView.ResolveView(null, null, null), Is.SameAs(player.transform));
        }

        [Test]
        public void ResolveBody_NoConvaiPlayer_FallsBackToTheView()
        {
            SuppressAllCameras();
            GameObject cameraObject = NewGameObject("BodyMain");
            cameraObject.tag = "MainCamera";
            Camera main = cameraObject.AddComponent<Camera>();

            Assert.That(ConvaiPlayerView.ResolveBody(), Is.SameAs(main.transform));
        }

        [Test]
        public void EnabledGameCamera_IsEligible()
        {
            Assert.IsTrue(ConvaiPlayerView.IsEligibleViewCamera(NewCamera("Eligible")));
        }

        [Test]
        public void RenderTextureCamera_IsNotEligible()
        {
            Camera camera = NewCamera("RenderTexture");
            _renderTexture = new RenderTexture(16, 16, 0);
            camera.targetTexture = _renderTexture;

            Assert.IsFalse(ConvaiPlayerView.IsEligibleViewCamera(camera));
        }

        [Test]
        public void DisabledCamera_IsNotEligible()
        {
            Camera camera = NewCamera("Disabled");
            camera.enabled = false;

            Assert.IsFalse(ConvaiPlayerView.IsEligibleViewCamera(camera));
        }

        [Test]
        public void ReflectionCamera_IsNotEligible()
        {
            Camera camera = NewCamera("Reflection");
            camera.cameraType = CameraType.Reflection;

            Assert.IsFalse(ConvaiPlayerView.IsEligibleViewCamera(camera));
        }

        [Test]
        public void NullCamera_IsNotEligible()
        {
            Assert.IsFalse(ConvaiPlayerView.IsEligibleViewCamera(null));
        }

        [Test]
        public void ResolveBody_ConvaiPlayerPresent_ResolvesToPlayerTransform()
        {
            GameObject playerGo = NewGameObject("Player_Present");
            ConvaiPlayer player =
                playerGo.AddComponent<ConvaiPlayer>();

            Assert.That(ConvaiPlayerView.ResolveBody(), Is.EqualTo(player.transform));
        }

        /// <summary>
        ///     A first-person rig moves a capsule inside itself and leaves the prefab root at the
        ///     spawn point. Resolving to the root reports where the player <i>started</i>.
        /// </summary>
        /// <remarks>
        ///     Measured twice now. The SDK's own behaviors have always had this right; a hand-written
        ///     copy of the rule in this repository's demo left the step out, and the character who
        ///     led the visitor to the gallery then stood waiting for somebody who was already beside
        ///     her — for twelve seconds, and then went on ahead. Nothing failed, so nothing said so.
        /// </remarks>
        [Test]
        public void ResolveBody_ControllerOnAChildCapsule_ResolvesToTheBodyThatMoves()
        {
            GameObject root = NewGameObject("Rig_Root");
            root.AddComponent<ConvaiPlayer>();

            GameObject capsule = NewGameObject("Rig_Capsule");
            capsule.transform.SetParent(root.transform);
            CharacterController controller = capsule.AddComponent<CharacterController>();

            Transform resolved = ConvaiPlayerView.ResolveBody();

            Assert.That(resolved, Is.EqualTo(controller.transform),
                "The capsule is what the controller displaces; the root never leaves the spawn point.");
            Assert.That(resolved, Is.Not.EqualTo(root.transform));
        }

        /// <summary>
        ///     The common wiring must not change: a player whose own object carries the controller
        ///     resolves to itself, because the search matches the object it starts from first.
        /// </summary>
        [Test]
        public void ResolveBody_ControllerOnThePlayerItself_StillResolvesToThePlayer()
        {
            GameObject playerGo = NewGameObject("Player_WithController");
            ConvaiPlayer player =
                playerGo.AddComponent<ConvaiPlayer>();
            playerGo.AddComponent<CharacterController>();

            Assert.That(ConvaiPlayerView.ResolveBody(), Is.EqualTo(player.transform));
        }

        /// <summary>
        ///     A rig moved by physics rather than a controller is still the body that moves.
        /// </summary>
        [Test]
        public void ResolveBody_RigidbodyOnAChild_ResolvesToTheBodyThatMoves()
        {
            GameObject root = NewGameObject("Physics_Root");
            root.AddComponent<ConvaiPlayer>();

            GameObject body = NewGameObject("Physics_Body");
            body.transform.SetParent(root.transform);
            Rigidbody rigidbody = body.AddComponent<Rigidbody>();

            Assert.That(ConvaiPlayerView.ResolveBody(), Is.EqualTo(rigidbody.transform));
        }

        /// <summary>
        ///     The floor-height form exists because cameras sit at head height, and a character that
        ///     measures to one stands slightly too far away in every first-person scene.
        /// </summary>
        [Test]
        public void TryResolveFloorPosition_AnswersAtTheHeightAsked()
        {
            GameObject playerGo = NewGameObject("Player_Floor");
            playerGo.AddComponent<ConvaiPlayer>();
            playerGo.transform.position = new Vector3(3f, 1.7f, -4f);

            Assert.That(ConvaiPlayerView.TryResolveFloorPosition(0.25f, out Vector3 position), Is.True);
            Assert.That(position, Is.EqualTo(new Vector3(3f, 0.25f, -4f)));
        }

        private static GameObject NewGameObject(string suffix) => new($"ConvaiPlayerViewTests_{suffix}");
    }
}
