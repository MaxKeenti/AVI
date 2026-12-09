using Convai.Domain.Abstractions;
using Convai.Runtime.Components;
using Convai.Runtime.UI.Settings;
using UnityEngine;

namespace Convai.Sample.UI.Settings
{
    /// <summary>
    ///     Sample settings handler that spawns the settings panel view and keeps the cursor usable while the
    ///     active <see cref="ConvaiManager" />'s settings panel is open. The panel takes its services from the
    ///     manager itself; it needs a ConvaiManager in the scene.
    /// </summary>
    public class SettingsHandler : MonoBehaviour
    {
        [SerializeField] private SettingsPanel settingsPanelPrefab;

        private IMicrophoneDeviceService _microphoneDeviceService;
        private bool _hostModeLogged;
        private bool _missingManagerLogged;
        private ConvaiManager _manager;

        private SettingsPanel _panel;

        private IConvaiSettingsPanelController _panelController;
        private bool _initialized;
        private IConvaiRuntimeSettingsService _runtimeSettingsService;
        private IConvaiSettingsPanelController _subscribedPanelController;
        private bool _cursorStateCaptured;
        private CursorLockMode _cursorLockModeBeforeSettings;
        private bool _cursorVisibleBeforeSettings;

        internal virtual CursorLockMode CursorLockState
        {
            get => Cursor.lockState;
            set => Cursor.lockState = value;
        }

        internal virtual bool CursorVisible
        {
            get => Cursor.visible;
            set => Cursor.visible = value;
        }

        private void Awake()
        {
            if (settingsPanelPrefab == null)
            {
                Debug.LogWarning("[SettingsHandler] Settings panel prefab is not assigned.");
                return;
            }

            _panel = Instantiate(settingsPanelPrefab, transform);
            TryResolveManagerServices();
            TryInitialize();
        }

        private void Start()
        {
            if (TryInitialize()) return;

            if (TryResolveManagerServices())
                TryInitialize();
            else if (_manager == null)
                LogMissingManager();
        }

        private void Update()
        {
            if (_initialized || TryInitialize()) return;
            if (TryResolveManagerServices()) TryInitialize();
        }

        private void LateUpdate()
        {
            // A gameplay controller can run after the panel opens and lock the cursor again.
            // Keep runtime settings interactive for as long as the shared controller is open.
            if (_panelController?.IsOpen != true) return;

            CursorLockState = CursorLockMode.None;
            CursorVisible = true;
        }

        private void OnEnable()
        {
            if (_initialized)
                SubscribeToPanelVisibility(_panelController);
        }

        private void OnDisable()
        {
            SubscribeToPanelVisibility(null);
        }

        private void OnDestroy()
        {
            SubscribeToPanelVisibility(null);
        }

        private bool TryResolveManagerServices()
        {
            _manager = ConvaiManager.ActiveManager;
            if (_manager == null) return false;

            _manager.TryGetSettingsPanelController(out IConvaiSettingsPanelController panelController);
            _manager.TryGetRuntimeSettingsService(out IConvaiRuntimeSettingsService runtimeSettingsService);
            _manager.TryGetMicrophoneDeviceService(out IMicrophoneDeviceService microphoneDeviceService);

            if (panelController == null ||
                runtimeSettingsService == null ||
                microphoneDeviceService == null)
                return false;

            if (!ReferenceEquals(_panelController, panelController) ||
                !ReferenceEquals(_runtimeSettingsService, runtimeSettingsService) ||
                !ReferenceEquals(_microphoneDeviceService, microphoneDeviceService))
                _initialized = false;

            _panelController = panelController;
            _runtimeSettingsService = runtimeSettingsService;
            _microphoneDeviceService = microphoneDeviceService;

            if (!_hostModeLogged)
            {
                Debug.Log("[SettingsHandler] Using ConvaiManager runtime services.");
                _hostModeLogged = true;
            }

            return true;
        }

        private bool TryInitialize()
        {
            if (_panel == null ||
                _panelController == null ||
                _runtimeSettingsService == null ||
                _microphoneDeviceService == null)
                return false;

            _initialized = true;

            if (isActiveAndEnabled)
                SubscribeToPanelVisibility(_panelController);

            return true;
        }

        private void SubscribeToPanelVisibility(IConvaiSettingsPanelController panelController)
        {
            if (ReferenceEquals(_subscribedPanelController, panelController)) return;

            if (_subscribedPanelController != null)
                _subscribedPanelController.VisibilityChanged -= HandlePanelVisibilityChanged;

            RestoreCursorState();
            _subscribedPanelController = panelController;

            if (_subscribedPanelController == null) return;

            _subscribedPanelController.VisibilityChanged += HandlePanelVisibilityChanged;
            HandlePanelVisibilityChanged(_subscribedPanelController.IsOpen);
        }

        private void HandlePanelVisibilityChanged(bool isOpen)
        {
            if (!isOpen)
            {
                RestoreCursorState();
                return;
            }

            if (!_cursorStateCaptured)
            {
                _cursorLockModeBeforeSettings = CursorLockState;
                _cursorVisibleBeforeSettings = CursorVisible;
                _cursorStateCaptured = true;
            }

            CursorLockState = CursorLockMode.None;
            CursorVisible = true;
        }

        private void RestoreCursorState()
        {
            if (!_cursorStateCaptured) return;

            CursorLockState = _cursorLockModeBeforeSettings;
            CursorVisible = _cursorVisibleBeforeSettings;
            _cursorStateCaptured = false;
        }

        private void LogMissingManager()
        {
            if (_missingManagerLogged) return;

            Debug.LogWarning("[SettingsHandler] The settings panel needs a ConvaiManager in the scene.", this);
            _missingManagerLogged = true;
        }

        public void TogglePanel()
        {
            TryResolveManagerServices();
            TryInitialize();

            if (_manager == null)
                LogMissingManager();

            _panelController?.Toggle();
        }
    }
}
