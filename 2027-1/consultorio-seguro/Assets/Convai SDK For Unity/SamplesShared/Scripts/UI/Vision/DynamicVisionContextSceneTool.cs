using Convai.Domain.DomainEvents.Vision;
using Convai.Domain.Logging;
using Convai.Runtime;
using Convai.Runtime.Components;
using Convai.Runtime.Logging;
using Convai.Runtime.Room;
using Convai.Runtime.Vision.Context;
using UnityEngine;

namespace Convai.Sample.UI.Vision
{
    /// <summary>
    ///     Sample scene driver for exercising dynamic vision context: send a text message, query the
    ///     backend vision buffer, and fire an explicit vision trigger from a small IMGUI overlay or
    ///     the component context menu. Prefer the uGUI <see cref="VisionContextDebugPanel" /> for the
    ///     Sample Debug Hub; this overlay exists for quick scene-only checks.
    /// </summary>
    [AddComponentMenu("Convai/Samples/Dynamic Vision Context Scene Tool")]
    public sealed class DynamicVisionContextSceneTool : MonoBehaviour
    {
        [SerializeField] private ConvaiPlayer _player;
        [SerializeField] private string _textMessage = "Describe the objects in front of you.";
        [SerializeField] private string _visionPrompt = "What objects can you see in the scene?";
        [SerializeField] private ConvaiRespondMode _visionRespondMode = ConvaiRespondMode.MustRespond;
        [SerializeField] private bool _showOverlay = true;

        private string _lastAction = "Idle";

        private void Awake()
        {
            ResolveReferences();
        }

        private void OnGUI()
        {
            if (!_showOverlay)
                return;

            GUILayout.BeginArea(new Rect(16f, 16f, 420f, 210f), GUI.skin.box);
            GUILayout.Label("Dynamic Vision Context");

            GUILayout.Label("Text message");
            _textMessage = GUILayout.TextField(_textMessage);
            if (GUILayout.Button("Send Text"))
                SendTextMessage();

            GUILayout.Label("Vision prompt");
            _visionPrompt = GUILayout.TextField(_visionPrompt);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Vision Status"))
                RequestVisionStatus();
            if (GUILayout.Button($"Vision Trigger ({_visionRespondMode})"))
                TriggerVision();
            GUILayout.EndHorizontal();

            GUILayout.Label($"Last: {_lastAction}");
            GUILayout.EndArea();
        }

        [ContextMenu("Send Text Message")]
        public void SendTextMessage()
        {
            ResolveReferences();
            if (_player == null)
            {
                _lastAction = "No ConvaiPlayer found";
                return;
            }

            _player.SendTextMessage(_textMessage);
            _lastAction = "Sent text";
        }

        [ContextMenu("Request Vision Status")]
        public async void RequestVisionStatus()
        {
            if (!TryResolveManager(out ConvaiManager manager))
                return;

            _lastAction = "Requested vision status";
            ServerCommandResult result = await manager.RequestVisionStatusAsync().AsTask();
            if (!result.WasSent)
            {
                _lastAction = $"Vision status not sent: {result.Status} {result.Reason}";
                return;
            }

            VisionContextStatusReceived status = VisionContextStatusReceived.Create(null, null, result.Extras);
            _lastAction =
                $"Vision status: status={result.Status}, outcome={status.Outcome}, source={status.ActiveSourceLabel}, ageMs={status.LastFrameAgeMs}";
            ConvaiLogger.Info($"[DynamicVisionContextSceneTool] {_lastAction}", LogCategory.Vision);
        }

        [ContextMenu("Trigger Vision")]
        public async void TriggerVision()
        {
            if (!TryResolveManager(out ConvaiManager manager))
                return;

            _lastAction = "Triggered vision";
            ServerCommandResult result = await manager.TriggerVisionAsync(new ConvaiVisionTriggerRequest
            {
                Text = _visionPrompt,
                RespondMode = _visionRespondMode
            }).AsTask();
            if (!result.WasSent)
            {
                _lastAction = $"Vision trigger not sent: {result.Status} {result.Reason}";
                return;
            }

            VisionContextTriggerReceived trigger = VisionContextTriggerReceived.Create(null, null, result.Extras);
            _lastAction =
                $"Vision trigger: status={result.Status}, outcome={trigger.Outcome}, attach={trigger.AttachOutcome}, frames={trigger.FramesAttached}, downgraded={trigger.Downgraded}";
            ConvaiLogger.Info($"[DynamicVisionContextSceneTool] {_lastAction}", LogCategory.Vision);
        }

        private bool TryResolveManager(out ConvaiManager manager)
        {
            manager = ConvaiManager.ActiveManager;
            if (manager != null)
                return true;

            _lastAction = "No ConvaiManager found";
            return false;
        }

        private void ResolveReferences()
        {
            ConvaiManager manager = ConvaiManager.ActiveManager;
            if (manager == null)
                return;

            if (_player == null)
                _player = manager.Player;
        }
    }
}
