using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Convai.Domain.Logging;
using Convai.Domain.Types;
using Convai.Runtime.Components;
using Convai.Runtime.Core;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Core.Modules;
using Convai.Runtime.Logging;
using Convai.Runtime.Networking.Tracks;
using Convai.Runtime.Networking.Transport;
using Convai.Runtime.Permissions;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Publishing;
using Convai.Runtime.Vision.Sources;
using UnityEngine;

namespace Convai.Modules.Vision
{
    /// <summary>
    ///     Publishes visual context to the LiveKit room.
    /// </summary>
    public class ConvaiVisionPublisher : MonoBehaviour, IVisionPublisher, IConvaiModule,
        IInjectable<IConvaiSceneServices>
    {
        [Tooltip(
            "Vision frame source to publish. A WebGL build publishes it as well, unless WebGL Publishes is set to Game View; with no frame source it publishes the game view, UI included.")]
        [SerializeField]
        private MonoBehaviour _frameSourceComponent;

        [Tooltip(
            "Only WebGL builds use this. Other platforms and Play Mode in the Editor always publish the frame source. Frame Source: the frame source's picture, or the game view when there is no frame source. Game View: the whole game view, UI included; the frame source is not started. A frame source that implements IVisionPageCanvasSource is always published from its page canvas.")]
        [SerializeField]
        private VisionWebGLPublishSource _webGLPublishSource = VisionWebGLPublishSource.FrameSource;

        [Tooltip("Controls client-side vision transport behavior without assuming backend model capabilities.")]
        [SerializeField]
        private VisionPublishPolicy _publishPolicy = VisionPublishPolicy.AutoCompatible;

        [Tooltip("Name of the published video track as it appears in the conversation room. " +
                 "Only needs to change if you publish multiple tracks simultaneously.")]
        public string videoTrackName = "unity-scene";

        [Tooltip("Optional publish FPS cap. 0 uses the selected publish policy default.")] [Range(0, 30)]
        public int publishFrameRateOverride;

        [Tooltip("Optional publish bitrate cap in bits per second. 0 uses the selected publish policy default.")]
        public int publishBitrateOverride;

        // Whether the publisher acts for a WebGL player; a test sets it before Awake.
        private bool _browserPlayer = ConvaiPlatform.IsBrowserPlayer;
        private VisionPublishCoordinator _publishController;
        private IConvaiRoomConnectionService _roomConnectionService;

        // The manager this publisher registered with and listens to; it leaves the same one when destroyed.
        private ConvaiManager _manager;

        // Vision pauses while either holds: a runtime pause other than focus loss, or the application in the background.
        private bool _runtimePaused;
        private bool _applicationPaused;

        public bool IsPublishing => _publishController?.IsPublishing ?? false;

        public IVisionFrameSource FrameSource { get; private set; }

        public VisionPublishPolicy PublishPolicy => _publishPolicy;

        /// <summary>
        ///     Gets what a WebGL player publishes: the frame source's picture, or the whole game view.
        /// </summary>
        public VisionWebGLPublishSource WebGLPublishSource => _webGLPublishSource;

        private void Awake()
        {
            _publishController = new VisionPublishCoordinator(_browserPlayer);
            ApplyPublishConfiguration();
            // Registered from Awake to OnDestroy, not OnEnable to OnDisable, so module registration keeps its lifetime.
            ConvaiSceneComponents.Register(this);
        }

        void IInjectable<IConvaiSceneServices>.InjectDependencies(IConvaiSceneServices services) =>
            BindManager(services.Manager);

        private void BindManager(ConvaiManager manager)
        {
            if (_manager == manager) return;

            if (_manager != null)
            {
                _manager.TimelinePauseReasonsChanged -= OnTimelinePauseReasonsChanged;
                _manager.UnregisterModule(this);
            }

            _manager = manager;
            if (_manager == null) return;

            _manager.RegisterModule(this);
            _manager.TimelinePauseReasonsChanged += OnTimelinePauseReasonsChanged;
        }

        private void Update() => _publishController?.Tick();

        // Focus loss alone does not pause Vision: a permission dialog takes the focus while the camera is wanted.
        private void OnApplicationPause(bool paused)
        {
            _applicationPaused = paused;
            if (_publishController != null)
                _ = _publishController.ObserveBackgroundOperationAsync(ApplyPauseAsync(), "application pause");
        }

        private void OnDisable()
        {
            if (_publishController != null)
                _ = _publishController.ObserveBackgroundOperationAsync(
                    _publishController.StopAsync().AsTask(),
                    "publisher stop");
        }

        private void OnDestroy()
        {
            ConvaiSceneComponents.Unregister(this);
            BindManager(null);
            _publishController?.Dispose();
            _publishController = null;
        }

        private void OnValidate()
        {
            publishFrameRateOverride = Mathf.Max(0, publishFrameRateOverride);
            publishBitrateOverride = Mathf.Max(0, publishBitrateOverride);

            if (_publishController != null)
                ApplyPublishConfiguration();
        }

        /// <summary>
        ///     Gets the configured video track name used for publishing.
        /// </summary>
        public string VideoTrackName => string.IsNullOrWhiteSpace(videoTrackName)
            ? VideoPublishOptions.Default.TrackName
            : videoTrackName.Trim();

        /// <summary>
        ///     Updates the client-side publish policy.
        /// </summary>
        public void SetPublishPolicy(VisionPublishPolicy policy)
        {
            _publishPolicy = policy;
            if (_publishController != null)
                _publishController.SetPublishPolicy(policy);
        }

        /// <summary>
        ///     Selects what a WebGL player publishes. A publication that is running is replaced by one of the
        ///     newly selected picture; other platforms always publish the frame source.
        /// </summary>
        public void SetWebGLPublishSource(VisionWebGLPublishSource source)
        {
            _webGLPublishSource = source;
            _publishController?.SetWebGLPublishSource(source);
        }

        /// <summary>
        ///     Enables or disables video publishing without changing the selected policy.
        /// </summary>
        public void EnablePublishing(bool enabled) => _publishController?.SetPublishingEnabled(enabled);

        private void ConfigureRuntimeDependencies(
            IVideoSourceFactory videoSourceFactory,
            IRoomSessionEvents connectionService)
        {
            _roomConnectionService = connectionService;
            _publishController?.ConfigureDependencies(videoSourceFactory, connectionService);

            if (FrameSource != null)
                _publishController?.SetFrameSource(FrameSource);

            ApplyPublishConfiguration();
        }

        private void ApplyPublishConfiguration()
        {
            _publishController?.SetWebGLPublishSource(_webGLPublishSource);
            _publishController?.ApplyConfiguration(
                _publishPolicy,
                Mathf.Max(0, publishFrameRateOverride),
                Mathf.Max(0, publishBitrateOverride),
                VideoTrackName);
        }

        private void ResolveFrameSource()
        {
            FrameSource = null;
            if (_frameSourceComponent != null)
            {
                FrameSource = _frameSourceComponent as IVisionFrameSource;
                if (FrameSource == null)
                {
                    ConvaiLogger.Warning(
                        $"Assigned component '{_frameSourceComponent.GetType().Name}' does not implement IVisionFrameSource",
                        LogCategory.Vision);
                }
            }

            // A browser's own picture (a page canvas source) comes first there when nothing is assigned.
            if (FrameSource == null && _browserPlayer)
                ResolveLocalPageCanvasFrameSource();

            if (FrameSource == null)
            {
                var cameraSource = GetComponent<CameraVisionFrameSource>();
                if (cameraSource != null)
                {
                    FrameSource = cameraSource;
                    _frameSourceComponent = cameraSource;
                }
            }

            if (FrameSource == null)
            {
                MonoBehaviour[] localBehaviours = GetComponentsInChildren<MonoBehaviour>(true);
                int localSourceCount = 0;
                foreach (MonoBehaviour behaviour in localBehaviours)
                {
                    if (behaviour is not IVisionFrameSource source)
                        continue;

                    localSourceCount++;
                    if (FrameSource == null)
                    {
                        FrameSource = source;
                        _frameSourceComponent = behaviour;
                    }
                }

                if (localSourceCount > 1)
                {
                    ConvaiLogger.Warning(
                        $"Found {localSourceCount} local frame sources under '{name}'. Auto-selected {DescribeFrameSource(FrameSource)}. Assign a frame source explicitly to avoid ambiguity.",
                        LogCategory.Vision);
                }
            }

            if (FrameSource != null && _frameSourceComponent != null)
            {
                ConvaiLogger.Info($"Using frame source: {DescribeFrameSource(FrameSource)}",
                    LogCategory.Vision);
            }
        }

        internal static string DescribeFrameSource(IVisionFrameSource frameSource)
        {
            if (frameSource is MonoBehaviour behaviour)
            {
                string sourceId = string.IsNullOrWhiteSpace(frameSource.SourceId) ? "unlabeled" : frameSource.SourceId;
                return $"{GetHierarchyPath(behaviour.transform)} [{sourceId}] ({behaviour.GetType().Name})";
            }

            return frameSource?.GetType().Name ?? "(none)";
        }

        internal static string GetHierarchyPath(Transform transform)
        {
            if (transform == null)
                return "(unknown)";

            string path = transform.name;
            Transform current = transform.parent;
            while (current != null)
            {
                path = $"{current.name}/{path}";
                current = current.parent;
            }

            return path;
        }

#if UNITY_INCLUDE_TESTS
        internal void SetBrowserPlayerForTests(bool browserPlayer) => _browserPlayer = browserPlayer;
#endif

        // Without an assignment, the first source on this object or its children that draws into a canvas
        // element of the page.
        private void ResolveLocalPageCanvasFrameSource()
        {
            int pageCanvasSourceCount = 0;
            foreach (MonoBehaviour behaviour in GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (behaviour is not IVisionPageCanvasSource source)
                    continue;

                pageCanvasSourceCount++;
                FrameSource ??= source;
            }

            if (pageCanvasSourceCount > 1)
            {
                ConvaiLogger.Warning(
                    $"Found {pageCanvasSourceCount} page canvas frame sources under '{name}'. Auto-selected {DescribeFrameSource(FrameSource)}. Assign a frame source explicitly to avoid ambiguity.",
                    LogCategory.Vision);
            }
        }

        #region IConvaiModule

        /// <inheritdoc />
        public string ModuleId => "convai.vision";

        /// <inheritdoc />
        public string DisplayName => "Vision";

        /// <inheritdoc />
        public IReadOnlyList<string> RequiredModules => Array.Empty<string>();

        /// <inheritdoc />
        public bool IsActive => enabled && isActiveAndEnabled;

        /// <inheritdoc />
        public ValueTask RegisterAsync(IModuleContext context, CancellationToken ct = default)
        {
            ResolveFrameSource();

            if (_browserPlayer)
            {
                // Handed over even when it is null: a source resolved earlier is no longer the publisher's.
                _publishController?.SetFrameSource(FrameSource);
                if (FrameSource == null)
                {
                    ConvaiLogger.Info(
                        $"No frame source on '{name}' or its children: the WebGL player publishes the game view, UI included. Add a CameraVisionFrameSource to publish a camera instead.",
                        LogCategory.Vision);
                }
                else if (FrameSource is IVisionPageCanvasSource)
                {
                    ConvaiLogger.Info(
                        $"The WebGL player publishes the page canvas named by the frame source: {DescribeFrameSource(FrameSource)}",
                        LogCategory.Vision);
                }
                else if (_webGLPublishSource == VisionWebGLPublishSource.GameView)
                {
                    ConvaiLogger.Info(
                        $"WebGL Publishes is set to Game View on '{name}': the WebGL player publishes the game view, UI included, and does not start the frame source {DescribeFrameSource(FrameSource)}. Set WebGL Publishes to Frame Source to publish it.",
                        LogCategory.Vision);
                }

                return default;
            }

            if (FrameSource == null)
            {
                ConvaiLogger.Error(
                    "No IVisionFrameSource found. Add CameraVisionFrameSource or assign a frame source.",
                    LogCategory.Vision);
            }
            else
                _publishController?.SetFrameSource(FrameSource);

            return default;
        }

        /// <inheritdoc />
        public ValueTask StartAsync(IModuleContext context, CancellationToken ct = default)
        {
            if (context == null)
                return default;

            ConfigureRuntimeDependencies(
                context.Transport?.CreateVideoSourceFactory(),
                context.RoomConnection as IRoomSessionEvents);

            if (_roomConnectionService == null)
            {
                ConvaiLogger.Error(
                    "Room connection service not available via module context.",
                    LogCategory.Vision);
                return default;
            }

            if (_roomConnectionService.ConnectionType != ConvaiConnectionType.Video)
            {
                ConvaiLogger.Info(
                    "Vision is off for this room — vision publishing is off. " +
                    "Set Vision to On on the Convai Room Manager to enable it.",
                    LogCategory.Vision);
                return default;
            }

            return _publishController != null ? _publishController.StartAsync(ct) : default;
        }

        /// <summary>
        ///     Unpublishes and stops a frame source the publisher started, for every pause reason except
        ///     <see cref="RuntimePauseReason.ApplicationFocusLost" />. A frame source the application started keeps
        ///     running, and one waiting for a camera permission answer keeps waiting. Pauses that start or end while
        ///     another holds come from the manager's pause reasons instead.
        /// </summary>
        public ValueTask PauseAsync(RuntimePauseReason reason, CancellationToken ct = default)
        {
            if (reason == RuntimePauseReason.ApplicationFocusLost)
                return default;

            _runtimePaused = true;
            return new ValueTask(ApplyPauseAsync());
        }

        /// <summary>Publishes again, unless the application is still in the background.</summary>
        public ValueTask ResumeAsync(CancellationToken ct = default)
        {
            _runtimePaused = false;
            return new ValueTask(ApplyPauseAsync());
        }

        // The runtime passes on only the first pause and the last resume, so a manager pause made while focus
        // loss holds, or one ending while it still holds, arrives here.
        private void OnTimelinePauseReasonsChanged(IReadOnlyCollection<RuntimePauseReason> reasons)
        {
            _runtimePaused = reasons.Any(reason => reason != RuntimePauseReason.ApplicationFocusLost);
            if (_publishController != null)
                _ = _publishController.ObserveBackgroundOperationAsync(ApplyPauseAsync(), "runtime pause");
        }

        private Task ApplyPauseAsync() =>
            _publishController?.SetPausedAsync(_runtimePaused || _applicationPaused) ?? Task.CompletedTask;

        /// <inheritdoc />
        public ValueTask StopAsync(CancellationToken ct = default) =>
            _publishController != null ? _publishController.StopAsync(ct) : default;

        #endregion
    }
}
