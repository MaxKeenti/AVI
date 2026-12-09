using System;
using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Logging;
using Convai.Runtime.Components;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Facades;
using Convai.Runtime.Logging;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Convai.Runtime.UI.Transcript
{
    /// <summary>
    ///     Displays whether the player can talk to a character right now: the active manager's
    ///     <see cref="ConvaiManager.ConversationAvailability" /> when it binds, then
    ///     <see cref="ConvaiEvents.OnConversationAvailabilityChanged" />. Shows Offline when there is no manager.
    /// </summary>
    /// <remarks>
    ///     Assign the statusIndicator (Image) and statusText (TMP_Text) references, then optionally
    ///     customize the color and message for each availability.
    /// </remarks>
    public class ConnectionStatusIndicator : MonoBehaviour, IInjectable<IConvaiSceneServices>
    {
        [Header("UI References")]
        [SerializeField]
        [Tooltip("The circular indicator image that shows connection status color")]
        private Image statusIndicator;

        [SerializeField] [Tooltip("The text component that displays the connection status message")]
        private TMP_Text statusText;

        [Header("Status Colors")] [SerializeField] [Tooltip("Color when disconnected from the server")]
        private Color disconnectedColor = new(0.5f, 0.5f, 0.5f, 1f);

        [SerializeField] [Tooltip("Color when attempting to connect")]
        private Color connectingColor = new(1f, 0.6f, 0f, 1f);

        [SerializeField] [Tooltip("Color when successfully connected")]
        private Color connectedColor = new(0.2f, 0.8f, 0.2f, 1f);

        [SerializeField] [Tooltip("Color while the room is connected but the character cannot hear the player yet")]
        private Color reconnectingColor = new(1f, 0.8f, 0f, 1f);

        [SerializeField] [Tooltip("Color when an error occurred")]
        private Color errorColor = new(0.9f, 0.2f, 0.2f, 1f);

        [Header("Status Messages")] [SerializeField]
        private string disconnectedMessage = "Disconnected";

        [SerializeField] private string connectingMessage = "Connecting";
        [SerializeField] private string connectedMessage = "Connected";
        [SerializeField] private string errorMessage = "Connection Error";

        [Header("Character Availability")]
        [SerializeField]
        [Tooltip("Shown while the room is connected but the character has not joined yet.")]
        private string _preparingMessage = "Getting ready";

        [SerializeField]
        [Tooltip("Shown when there is no character to talk to.")]
        private string _noCharacterMessage = "No character";

        [Header("Animation")]
        [SerializeField]
        [Tooltip("Enable pulsing animation for transitional states (Connecting, Preparing)")]
        private bool enablePulseAnimation = true;

        [SerializeField] [Tooltip("Speed of the pulse animation")]
        private float pulseSpeed = 2f;

        [SerializeField] [Tooltip("Minimum alpha value during pulse")]
        private float pulseMinAlpha = 0.4f;

        private ConvaiConversationAvailability _lastAvailability = (ConvaiConversationAvailability)(-1);
        private bool _isPulsing;
        private ConvaiEvents _boundEvents;

        private void OnEnable()
        {
            Bind(null);
            ConvaiSceneComponents.Register(this);
        }

        private void OnDisable()
        {
            ConvaiSceneComponents.Unregister(this);
            Unbind();
        }

        void IInjectable<IConvaiSceneServices>.InjectDependencies(IConvaiSceneServices services) =>
            Bind(services.Manager);

        private void Update()
        {
            if (!_isPulsing || statusIndicator == null) return;

            float alpha = Mathf.Lerp(pulseMinAlpha, 1f, (Mathf.Sin(Time.time * pulseSpeed) + 1f) * 0.5f);
            Color currentColor = statusIndicator.color;
            statusIndicator.color = new Color(currentColor.r, currentColor.g, currentColor.b, alpha);
        }

        private void Bind(ConvaiManager manager)
        {
            Unbind();
            if (manager != null)
            {
                try
                {
                    _boundEvents = manager.Events;
                    _boundEvents.OnConversationAvailabilityChanged += HandleConversationAvailabilityChanged;
                }
                catch (InvalidOperationException) { }
            }

            ShowAvailability(manager != null
                ? manager.ConversationAvailability
                : ConvaiConversationAvailability.Offline);
        }

        private void Unbind()
        {
            if (_boundEvents != null)
                _boundEvents.OnConversationAvailabilityChanged -= HandleConversationAvailabilityChanged;
            _boundEvents = null;
        }

        private void HandleConversationAvailabilityChanged(ConversationAvailabilityChanged e) =>
            ShowAvailability(e.Availability);

        /// <summary>
        ///     Reports whether the player can actually be heard, rather than whether a socket is open.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         Room state alone turns this green the instant the transport connects, while the
        ///         character being addressed may not have joined the conversation yet. A green light
        ///         over a character that cannot answer is worse than no light: it tells the player
        ///         the silence is their fault.
        ///     </para>
        ///     <para>
        ///         It also has to agree with the chat field beside it, which gates on the same
        ///         answer. Two widgets reading two different truths is how "connected" became a word
        ///         nobody could rely on.
        ///     </para>
        /// </remarks>
        private void ShowAvailability(ConvaiConversationAvailability availability)
        {
            if (availability == _lastAvailability) return;

            _lastAvailability = availability;
            UpdateUI(
                GetColorForAvailability(availability),
                GetMessageForAvailability(availability),
                availability.IsSettling() && enablePulseAnimation);
        }

        private Color GetColorForAvailability(ConvaiConversationAvailability availability) =>
            availability switch
            {
                ConvaiConversationAvailability.NoCharacter => disconnectedColor,
                ConvaiConversationAvailability.Offline => disconnectedColor,
                ConvaiConversationAvailability.Connecting => connectingColor,

                // Amber, deliberately: the room is up but the player still cannot be heard, and
                // that is the whole distinction this indicator exists to draw.
                ConvaiConversationAvailability.Preparing => reconnectingColor,

                ConvaiConversationAvailability.Ready => connectedColor,
                ConvaiConversationAvailability.Answering => connectedColor,
                ConvaiConversationAvailability.Unavailable => errorColor,
                _ => disconnectedColor
            };

        private string GetMessageForAvailability(ConvaiConversationAvailability availability) =>
            availability switch
            {
                ConvaiConversationAvailability.NoCharacter => _noCharacterMessage,
                ConvaiConversationAvailability.Offline => disconnectedMessage,
                ConvaiConversationAvailability.Connecting => connectingMessage,
                ConvaiConversationAvailability.Preparing => _preparingMessage,
                ConvaiConversationAvailability.Ready => connectedMessage,
                ConvaiConversationAvailability.Answering => connectedMessage,
                ConvaiConversationAvailability.Unavailable => errorMessage,
                _ => disconnectedMessage
            };

        private void UpdateUI(Color targetColor, string message, bool shouldPulse)
        {
            if (statusIndicator != null)
                statusIndicator.color = targetColor;
            else
                ConvaiLogger.Warning("statusIndicator is not assigned!", LogCategory.UI);

            if (statusText != null)
                statusText.text = message;
            else
                ConvaiLogger.Warning("statusText is not assigned!", LogCategory.UI);

            _isPulsing = shouldPulse;

            if (!_isPulsing && statusIndicator != null)
            {
                Color color = statusIndicator.color;
                statusIndicator.color = new Color(color.r, color.g, color.b, 1f);
            }
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (statusIndicator == null || UnityEngine.Application.isPlaying) return;

            UpdateUI(
                GetColorForAvailability(ConvaiConversationAvailability.Offline),
                GetMessageForAvailability(ConvaiConversationAvailability.Offline),
                false);
        }
#endif
    }
}
