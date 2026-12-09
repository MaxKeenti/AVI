using Convai.Domain.Logging;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Logging;
using UnityEngine;

namespace Convai.Runtime.Components
{
    /// <summary>
    ///     Where the player is: the view they see the scene from, and the body their rig moves.
    ///     Conversation targeting, gaze, body animation and Action Behaviors all ask here.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The view resolves, in order: an explicit anchor, the active Convai Manager's
    ///         conversation view camera, <c>Camera.main</c>, the first enabled Game camera that
    ///         renders to the screen, then the <see cref="ConvaiPlayer" /> transform. The last two
    ///         are guesses and are reported once.
    ///     </para>
    ///     <para>
    ///         The body is the transform the player's controller moves. First-person controllers,
    ///         Unity's Starter Assets among them, put the <see cref="CharacterController" /> on a
    ///         capsule inside the rig and leave the prefab root at the spawn point, so measuring
    ///         the root reports where the player started.
    ///     </para>
    /// </remarks>
    public static class ConvaiPlayerView
    {
        private static Camera[] _cameraScratch = System.Array.Empty<Camera>();
        private static Camera _scannedCamera;
        private static ConvaiPlayer _scannedPlayer;
        private static int _playerScanFrame = -1;
        private static bool _reportedGuess;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _scannedCamera = null;
            _scannedPlayer = null;
            _playerScanFrame = -1;
            _reportedGuess = false;
        }

        /// <summary>
        ///     The transform standing in for the player's eyes, or <c>null</c> when the scene has no
        ///     camera and no <see cref="ConvaiPlayer" />.
        /// </summary>
        /// <param name="explicitAnchor">
        ///     A per-character override, such as an XR or split-screen rig. It wins whenever it is set.
        /// </param>
        public static Transform ResolveView(Transform explicitAnchor = null) =>
            ResolveView(explicitAnchor, ConvaiSceneComponents.Services?.Manager, Camera.main);

        internal static Transform ResolveView(Transform explicitAnchor, ConvaiManager manager, Camera mainCamera)
        {
            if (explicitAnchor != null) return explicitAnchor;

            Camera authored = manager != null ? manager.ConversationViewCamera : null;
            if (authored != null) return authored.transform;

            // Camera.main is followed on every call, never cached: a project may retag or replace its
            // main camera at runtime.
            if (mainCamera != null) return mainCamera.transform;

            Camera scanned = ResolveEligibleCamera();
            if (scanned != null)
            {
                ReportGuess("the first enabled Game camera", scanned);
                return scanned.transform;
            }

            ConvaiPlayer player = ResolvePlayer(manager);
            if (player == null) return null;

            ReportGuess("the Convai Player", player);
            return player.transform;
        }

        /// <summary>
        ///     The transform to measure the player's position by: the body their rig moves, or the
        ///     view when the scene has no <see cref="ConvaiPlayer" />.
        /// </summary>
        public static Transform ResolveBody()
        {
            ConvaiManager manager = ConvaiSceneComponents.Services?.Manager;
            ConvaiPlayer player = ResolvePlayer(manager);
            return player != null ? ResolveMovingBody(player) : ResolveView(null, manager, Camera.main);
        }

        /// <summary>
        ///     Where the player is standing, flattened onto a given height.
        /// </summary>
        /// <remarks>
        ///     Cameras sit at head height, and a character that measures distance to one stands
        ///     slightly too far away in every scene where the camera is the player.
        /// </remarks>
        /// <param name="floorHeight">The height to answer at, usually the character's own.</param>
        /// <param name="position">Where the player is, at that height.</param>
        /// <returns>False when there is nobody to measure to.</returns>
        public static bool TryResolveFloorPosition(float floorHeight, out Vector3 position)
        {
            Transform body = ResolveBody();
            if (body == null)
            {
                position = default;
                return false;
            }

            position = body.position;
            position.y = floorHeight;
            return true;
        }

        /// <summary>
        ///     Whether the automatic scan may pick a camera: active, enabled, a Game camera, and
        ///     rendering to the screen. Render-texture and utility cameras never stand in for the player.
        /// </summary>
        internal static bool IsEligibleViewCamera(Camera camera) =>
            camera != null &&
            camera.isActiveAndEnabled &&
            camera.cameraType == CameraType.Game &&
            camera.targetTexture == null;

        private static ConvaiPlayer ResolvePlayer(ConvaiManager manager)
        {
            ConvaiPlayer player = manager != null ? manager.Player : null;
            // Authoring tools resolve the assigned player before a runtime host exists.
            if (player == null && manager != null && !UnityEngine.Application.isPlaying) player = manager.ExplicitPlayer;
            return player != null ? player : FindScenePlayer();
        }

        /// <remarks>
        ///     The scene search allocates, and in Play Mode gaze, attention and body animation ask every
        ///     frame for every character. A found player is kept while it stays active, and a search that
        ///     finds none is not repeated until the next frame.
        /// </remarks>
        private static ConvaiPlayer FindScenePlayer()
        {
            if (_scannedPlayer != null && _scannedPlayer.gameObject.activeInHierarchy) return _scannedPlayer;
            _scannedPlayer = null;

            if (UnityEngine.Application.isPlaying)
            {
                if (_playerScanFrame == Time.frameCount) return null;
                _playerScanFrame = Time.frameCount;
            }

            _scannedPlayer = Object.FindAnyObjectByType<ConvaiPlayer>(FindObjectsInactive.Exclude);
            return _scannedPlayer;
        }

        /// <remarks>
        ///     <see cref="Component.GetComponentInChildren{T}(bool)" /> matches the object itself first,
        ///     so a <see cref="ConvaiPlayer" /> that already sits on the moving body resolves to itself.
        /// </remarks>
        private static Transform ResolveMovingBody(ConvaiPlayer player)
        {
            var controller = player.GetComponentInChildren<CharacterController>(true);
            if (controller != null) return controller.transform;

            var body = player.GetComponentInChildren<Rigidbody>(true);
            if (body != null) return body.transform;

            return player.transform;
        }

        private static Camera ResolveEligibleCamera()
        {
            // Rescan when the cached camera is destroyed or no longer eligible, not only when it is
            // destroyed: a disabled camera must not stay the player's view.
            if (IsEligibleViewCamera(_scannedCamera)) return _scannedCamera;
            _scannedCamera = null;

            int count = Camera.allCamerasCount;
            if (count <= 0) return null;

            if (_cameraScratch.Length < count)
                _cameraScratch = new Camera[Mathf.NextPowerOfTwo(count)];

            Camera.GetAllCameras(_cameraScratch);
            for (int i = 0; i < count; i++)
            {
                if (_scannedCamera == null && IsEligibleViewCamera(_cameraScratch[i]))
                    _scannedCamera = _cameraScratch[i];
            }

            System.Array.Clear(_cameraScratch, 0, count);
            return _scannedCamera;
        }

        // Takes the parts instead of a formatted string so the per-frame call allocates nothing once reported.
        private static void ReportGuess(string kind, Object source)
        {
            if (_reportedGuess) return;
            _reportedGuess = true;

            ConvaiLogger.Warning(
                $"[ConvaiPlayerView] No camera is tagged MainCamera, so the player's view is {kind} ('{source.name}'). " +
                "Tag the player's camera as MainCamera, or set Convai Manager > Who The Player Talks To > " +
                "Player Camera.",
                LogCategory.SDK);
        }
    }
}
