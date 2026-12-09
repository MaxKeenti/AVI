using System;
using Convai.Domain.DomainEvents.Transcript;
using Convai.Domain.EventSystem;
using Convai.Domain.Models;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Networking.Participants;

namespace Convai.Runtime.Room
{
    /// <summary>
    ///     Exposes the local <see cref="IConvaiPlayerAgent" /> as the transport's <see cref="IPlayerSession" />, and
    ///     publishes the player's typed lines to the transcript pipeline when an <see cref="IEventHub" /> is given.
    /// </summary>
    internal class PlayerSessionAdapter : IPlayerSession
    {
        private readonly IEventHub _eventHub;
        private readonly IConvaiPlayerAgent _player;

        /// <param name="player">The player agent. Required.</param>
        /// <param name="eventHub">Optional event hub the player's typed transcripts are published on.</param>
        public PlayerSessionAdapter(IConvaiPlayerAgent player, IEventHub eventHub)
        {
            _player = player ?? throw new ArgumentNullException(nameof(player));
            if (eventHub != null && string.IsNullOrWhiteSpace(player.PlayerId))
                throw new ArgumentException("Player ID cannot be null or empty.", nameof(player));

            _eventHub = eventHub;
        }

        /// <inheritdoc />
        public string PlayerId => _player.PlayerId;

        /// <inheritdoc />
        public string PlayerName => _player.PlayerName;

        /// <summary>Publishes a typed line's transcript entry when it is sent, under its submission id.</summary>
        public void PublishTypedText(string transcript, string messageId)
        {
            if (_eventHub == null) return;

            _eventHub.Publish(PlayerTranscriptReceived.CreateTypedText(
                PlayerId,
                PlayerDisplayName.Resolve(PlayerName, SpeakerInfo.Empty),
                transcript ?? string.Empty,
                messageId,
                SpeakerInfo.Empty));
        }
    }
}
