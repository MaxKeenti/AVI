using Convai.Domain.Embodiment.Interfaces;
using Convai.Runtime.Embodiment;
using UnityEngine;

namespace Convai.Modules.Gaze.Components
{
    /// <summary>
    ///     Implements <see cref="IGazeCommandHandler" /> by delegating to
    ///     <see cref="ConvaiGazeController" /> on the same character. Gaze no longer adds it and
    ///     nothing reads the handler; it remains only because older scenes still serialize it.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("")]
    internal sealed class GazeAttentionRequests : MonoBehaviour, IGazeCommandHandler
    {
        private const float DefaultGlanceHoldSeconds = 1.2f;

        private EmbodimentContext _context;
        private CharacterServiceRegistry.ServiceToken _token;
        private ConvaiGazeController _gazeController;
        private GazeHandle _activeHandle;

        private ConvaiGazeController GazeController =>
            _gazeController != null ? _gazeController : _gazeController = GetComponent<ConvaiGazeController>();

        private void OnEnable()
        {
            if (!EmbodimentContext.TryResolveFor(this, out EmbodimentContext ctx))
            {
                enabled = false;
                return;
            }

            _context = ctx;
            _token = _context.Provide<IGazeCommandHandler>(this);
        }

        private void OnDisable()
        {
            _token.Release();
            _token = default;
            _context = null;
            _activeHandle = null;
        }

        bool IGazeCommandHandler.RequestSustainedGaze(Vector3 worldPosition, float durationSeconds, int priority)
        {
            if (GazeController == null) return false;
            _activeHandle = _gazeController.GazeAt(worldPosition, SustainedOptions(durationSeconds, priority));
            return _activeHandle != null;
        }

        bool IGazeCommandHandler.RequestGlance(Vector3 worldPosition, float durationSeconds, int priority)
        {
            if (GazeController == null) return false;
            _activeHandle = _gazeController.GazeAt(worldPosition, GlanceOptions(durationSeconds, priority));
            return _activeHandle != null;
        }

        void IGazeCommandHandler.ReleaseGaze()
        {
            _activeHandle?.Release();
            _activeHandle = null;
        }

        private static GazeOptions SustainedOptions(float durationSeconds, int priority) => new()
        {
            Priority = priority,
            HoldSeconds = durationSeconds,
            Engagement = 1f,
            AllowBodyTurn = false
        };

        private static GazeOptions GlanceOptions(float durationSeconds, int priority) => new()
        {
            Priority = priority,
            HoldSeconds = durationSeconds > 0f ? durationSeconds : DefaultGlanceHoldSeconds,
            Engagement = 1f,
            AllowBodyTurn = false
        };
    }
}
