using System;
using Convai.Domain.Abstractions;
using Convai.Domain.DomainEvents.Session;
using Convai.Domain.Logging;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Logging;
using UnityEngine;
using ILogger = Convai.Domain.Logging.ILogger;

namespace Convai.Runtime.Components
{
    /// <summary>
    ///     Main player component that implements IConvaiPlayerAgent.
    ///     Provides player identity for the Convai conversation system.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This component is the player-side equivalent of <see cref="ConvaiCharacter" />.
    ///         It provides player identity (name, playerId, color) and text messaging capability.
    ///         Microphone input is managed separately by <see cref="Convai.Runtime.Room.ConvaiRoomManager" />.
    ///         To react to session and player speech state, subscribe to <see cref="Convai.Runtime.Facades.ConvaiEvents" />.
    ///     </para>
    ///     <para>
    ///         <b>Three identities, three owners:</b>
    ///     </para>
    ///     <list type="bullet">
    ///         <item>
    ///             <description>
    ///                 <see cref="PlayerId" /> is this scene's local identity for the player. Transcript entries
    ///                 are filed under it, so it stays the same when the display name changes. It is never
    ///                 sent to Convai.
    ///             </description>
    ///         </item>
    ///         <item>
    ///             <description>
    ///                 The end-user ID (<c>end_user_id</c>) is the identity Convai knows the human by, for
    ///                 end-user management and memory. It comes from the end-user identity provider or the
    ///                 connect options, not from this component.
    ///             </description>
    ///         </item>
    ///         <item>
    ///             <description>
    ///                 A transcript speaker ID (<c>speaker_id</c>) is the server's own name for a speaker, carried
    ///                 on transcript events as <c>SpeakerInfo</c>; see
    ///                 <see cref="Convai.Runtime.Networking.Connection.IConvaiRoomController.ResolvedSpeakerId" />.
    ///             </description>
    ///         </item>
    ///     </list>
    /// </remarks>
    [AddComponentMenu("Convai/Convai Player")]
    public class ConvaiPlayer : MonoBehaviour, IConvaiPlayerAgent,
        IInjectable<IConvaiPlayerDependencies>, ISerializationCallbackReceiver
    {
        private const string DefaultPlayerName = "Player";

        #region Events

        /// <summary>Raised after the room accepted a text message from <see cref="TrySendTextMessage" />.</summary>
        public event Action<string> OnTextMessageSent;

        /// <summary>Whether the runtime has given this player a room to send typed text through.</summary>
        internal bool CanSendText => _sendText != null;

        internal bool HasTextMessageSubscriber => CanSendText;

        #endregion

        #region Dependency Injection

        /// <inheritdoc cref="IInjectable{TDependencies}.InjectDependencies" />
        public void InjectDependencies(IConvaiPlayerDependencies dependencies)
        {
            _deps = dependencies ?? throw new ArgumentNullException(nameof(dependencies));
            _sendText = (dependencies as ConvaiPlayerDependencies)?.SendText;

            if (Logger?.IsEnabled(LogLevel.Debug) == true)
                Logger?.Debug($"[{_playerName}] Dependencies injected (typed bundle)");
        }

        #endregion

        #region Dependencies

        /// <summary>
        ///     Typed dependency bundle (new pattern). When set, provides all dependencies.
        /// </summary>
        private IConvaiPlayerDependencies _deps;

        private PlayerTextSender _sendText;

        // Accessor properties for dependencies
        private ILogger Logger => _deps?.Logger;

        #endregion

        #region Serialized Fields

        // No [Header]: Unity draws one wherever the field is drawn, and these three are drawn by
        // ConvaiPlayerEditor inside a section already called Identity. "Player Configuration" was a
        // second, bolder caption saying the same thing one line lower down.
        [SerializeField]
        [Tooltip("Display name for the player, used in transcripts and debug logs. Renaming does not change Player ID.")]
        private string _playerName = DefaultPlayerName;

        // Empty only until first use: it is then set once from the name and kept from then on. Scenes saved
        // when an empty ID followed the name keep the ID they had, and stop following renames.
        [SerializeField]
        [Tooltip("This player's local identity: transcripts use it, and renaming the player keeps it. Left " +
                 "empty, it is set once from Player Name. It is not the end-user ID sent to Convai and not the " +
                 "server's speaker ID.")]
        private string _playerId = "";

        [SerializeField] private Color _nameTagColor = Color.green;

        private string _runtimeDisplayName = string.Empty;
        private bool _hasRuntimeDisplayName;

        #endregion

        #region IConvaiPlayerAgent Implementation

        /// <summary>Display name for the player.</summary>
        public string PlayerName => _hasRuntimeDisplayName ? _runtimeDisplayName : _playerName;

        /// <summary>
        ///     The player's local identity: transcript attribution uses it.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         It does not follow the display name. An empty serialized ID is set once, from the serialized
        ///         <c>Player Name</c> (or <c>Player</c> when that is blank), the first time the component is
        ///         loaded or used; renames through the Inspector, <see cref="Configure" /> or
        ///         <see cref="SetRuntimeDisplayName" /> keep it. Set a different one with
        ///         <see cref="Configure" />.
        ///     </para>
        ///     <para>
        ///         It is local to the scene and never sent to Convai: it is neither the end-user ID nor the
        ///         server's transcript speaker ID.
        ///     </para>
        /// </remarks>
        public string PlayerId
        {
            get
            {
                EnsurePlayerId();
                return _playerId.Trim();
            }
        }

        /// <summary>Name tag color for transcript display.</summary>
        public Color NameTagColor => _nameTagColor;

        /// <summary>
        ///     Sends a text message to the character the player is addressing.
        /// </summary>
        /// <remarks>
        ///     Refused when the character cannot hear it yet — see
        ///     <see cref="ConvaiManager.ConversationAvailability" /> — and in a group conversation, which hears
        ///     the player only through push-to-talk. Use
        ///     <see cref="TrySendTextMessage" /> when the caller wants to know rather than read the
        ///     Console.
        /// </remarks>
        /// <param name="message">The text message to send.</param>
        public void SendTextMessage(string message)
        {
            if (!TrySendTextMessage(message, out string reason))
                ConvaiLogger.Warning($"Message not sent: {reason}", LogCategory.SDK);
        }

        /// <summary>
        ///     Sends a text message, and says why when it cannot.
        /// </summary>
        /// <remarks>
        ///     <para>
        ///         The room makes the final check and owns its refusals: a group conversation, a room
        ///         that is not connected, no conversation target, or a message over the data limit.
        ///     </para>
        ///     <para>
        ///         Gating here rather than only in the shipped chat UI is deliberate: most projects
        ///         build their own input, and a rule that lives in one prefab protects nobody else.
        ///     </para>
        /// </remarks>
        /// <param name="message">The text message to send.</param>
        /// <param name="reason">Why the message was refused, or <c>null</c> when it was sent.</param>
        /// <returns><c>true</c> when the message was handed to the room.</returns>
        public bool TrySendTextMessage(string message, out string reason)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                reason = "the message is empty.";
                return false;
            }

            if (_sendText == null)
            {
                reason = "the player has no Convai room to send through. Is ConvaiManager in the scene " +
                         "and active?";
                return false;
            }

            ConvaiManager manager = ConvaiSceneComponents.Services?.Manager;
            if (manager != null)
            {
                ConvaiConversationAvailability availability = manager.ConversationAvailability;
                if (!availability.CanAcceptPlayerInput())
                {
                    reason = DescribeUnavailability(availability, manager.AddressedCharacter);
                    return false;
                }
            }

            if (!_sendText(message, out reason)) return false;

            OnTextMessageSent?.Invoke(message);
            return true;
        }

        /// <summary>
        ///     Says why a message cannot be sent, in words a project can show a player.
        /// </summary>
        private static string DescribeUnavailability(
            ConvaiConversationAvailability availability,
            ConvaiCharacter addressed)
        {
            string who = addressed != null ? $"'{addressed.CharacterName}'" : "the character";
            return availability switch
            {
                ConvaiConversationAvailability.NoCharacter =>
                    "no character is being addressed. Add a Convai Character to the scene, or point " +
                    "the conversation at one with ConvaiManager.TalkTo.",
                ConvaiConversationAvailability.Offline =>
                    "the room is not connected. Start a conversation first.",
                ConvaiConversationAvailability.Connecting =>
                    "the room is still connecting.",
                ConvaiConversationAvailability.Preparing =>
                    $"{who} has not finished joining the conversation. It answers as soon as the " +
                    "service confirms it — a moment, usually.",
                ConvaiConversationAvailability.Unavailable =>
                    $"{who} is not available in this conversation.",
                _ => $"{who} cannot accept input right now ({availability})."
            };
        }

        #endregion

        #region Public Methods

        /// <summary>
        ///     Configures the player identity.
        /// </summary>
        /// <param name="playerName">Display name for the player.</param>
        /// <param name="playerId">
        ///     A new local player ID. Leave it empty to keep the current one; a player that has none yet takes
        ///     <paramref name="playerName" />.
        /// </param>
        public void Configure(string playerName, string playerId = null)
        {
            _playerName = string.IsNullOrWhiteSpace(playerName) ? DefaultPlayerName : playerName.Trim();
            if (!string.IsNullOrWhiteSpace(playerId))
                _playerId = playerId.Trim();
            EnsurePlayerId();
            _runtimeDisplayName = string.Empty;
            _hasRuntimeDisplayName = false;
        }

        /// <summary>
        ///     Updates the effective runtime display name used by transcripts and player identity.
        /// </summary>
        /// <param name="displayName">Display name override. Null/empty clears the runtime override.</param>
        public void SetRuntimeDisplayName(string displayName)
        {
            if (string.IsNullOrWhiteSpace(displayName))
            {
                _runtimeDisplayName = string.Empty;
                _hasRuntimeDisplayName = false;
                return;
            }

            _runtimeDisplayName = displayName.Trim();
            _hasRuntimeDisplayName = true;
        }

        #endregion

        #region Serialization

        void ISerializationCallbackReceiver.OnBeforeSerialize()
        {
        }

        /// <summary>Gives a player loaded with an empty ID the one it used to derive from its name.</summary>
        void ISerializationCallbackReceiver.OnAfterDeserialize() => EnsurePlayerId();

        /// <summary>
        ///     Sets an empty ID once, from the serialized name: the value an empty ID used to stand for, so
        ///     existing transcripts keep matching. Never from the runtime display name.
        /// </summary>
        private void EnsurePlayerId()
        {
            if (string.IsNullOrWhiteSpace(_playerId))
                _playerId = string.IsNullOrWhiteSpace(_playerName) ? DefaultPlayerName : _playerName.Trim();
        }

        #endregion
    }
}
