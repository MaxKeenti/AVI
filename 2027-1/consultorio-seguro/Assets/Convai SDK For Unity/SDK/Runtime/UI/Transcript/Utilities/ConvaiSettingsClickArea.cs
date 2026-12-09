using Convai.Domain.Abstractions;
using Convai.Runtime.Core.DependencyInjection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Convai.Runtime.UI
{
    /// <summary>
    ///     Clickable area that opens the Convai runtime settings panel.
    ///     Used by Basic Sample transcript UIs (Chat / QA / Subtitle).
    /// </summary>
    [RequireComponent(typeof(Graphic))]
    public class ConvaiSettingsClickArea : MonoBehaviour, IPointerClickHandler, IInjectable<IConvaiSceneServices>
    {
        private IConvaiSettingsPanelController _panelController;

        private void OnEnable() => ConvaiSceneComponents.Register(this);

        private void OnDisable() => ConvaiSceneComponents.Unregister(this);

        public void OnPointerClick(PointerEventData eventData) => _panelController?.Open();

        void IInjectable<IConvaiSceneServices>.InjectDependencies(IConvaiSceneServices services) =>
            _panelController = services.SettingsPanel;
    }
}
