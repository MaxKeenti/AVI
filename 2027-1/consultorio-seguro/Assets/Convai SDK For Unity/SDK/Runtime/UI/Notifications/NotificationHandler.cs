using Convai.Domain.Logging;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Logging;
using Convai.Shared.Notifications;
using UnityEngine;

namespace Convai.Runtime.UI.Notifications
{
    /// <summary>
    ///     Handles the notification system's behavior and interactions.
    /// </summary>
    public class NotificationHandler : MonoBehaviour, IInjectable<IConvaiSceneServices>
    {
        [SerializeField] private UINotificationController notificationControllerPrefab;
        private bool _eventsSubscribed;
        private IConvaiNotificationService _notificationService;

        private UINotificationController _spawnedController;

        private void Awake()
        {
            // Try to find existing controller in children first
            _spawnedController = GetComponentInChildren<UINotificationController>(true);

            // Only instantiate if no existing controller and prefab is set
            if (_spawnedController == null && notificationControllerPrefab != null)
                _spawnedController = Instantiate(notificationControllerPrefab, transform);
            else if (_spawnedController == null)
            {
                ConvaiLogger.Warning("No UINotificationController found and no prefab set.",
                    LogCategory.UI);
            }
        }

        private void OnEnable() => ConvaiSceneComponents.Register(this);

        private void OnDisable()
        {
            ConvaiSceneComponents.Unregister(this);
            UnsubscribeFromNotificationService();
        }

        void IInjectable<IConvaiSceneServices>.InjectDependencies(IConvaiSceneServices services)
        {
            if (!ReferenceEquals(_notificationService, services.Notifications))
            {
                UnsubscribeFromNotificationService();
                _notificationService = services.Notifications;
            }

            if (isActiveAndEnabled)
                TryInitializeNotificationService();
        }

        private void UnsubscribeFromNotificationService()
        {
            if (_notificationService == null || !_eventsSubscribed) return;

            _notificationService.OnNotificationRequested -= NotificationRequest;
            _notificationService.OnNotificationDismissed -= OnNotificationDismissed;
            _eventsSubscribed = false;
        }

        private void NotificationRequest(SONotification notification)
        {
            if (notification == null) return;

            if (_spawnedController != null)
                _spawnedController.Notify(notification);
            else
            {
                ConvaiLogger.Error(
                    "UINotificationController is null, cannot display notification.",
                    LogCategory.UI);
            }
        }

        private void OnNotificationDismissed()
        {
            if (_spawnedController != null) _spawnedController.ClearAll();
        }

        private bool TryInitializeNotificationService()
        {
            if (_notificationService == null) return false;

            if (!_eventsSubscribed)
            {
                _notificationService.OnNotificationRequested += NotificationRequest;
                _notificationService.OnNotificationDismissed += OnNotificationDismissed;
                _eventsSubscribed = true;
            }

            return true;
        }
    }
}
