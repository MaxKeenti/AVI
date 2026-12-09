using System.Threading;
using Convai.Domain.Logging;

namespace Convai.Runtime.Protocol
{
    /// <summary>
    ///     Counts player speech starts inferred from transcripts when the server omitted their lifecycle signal.
    /// </summary>
    /// <remarks>
    ///     One instance per connection, owned by <see cref="RTVIHandler" />, which shares it with
    ///     <see cref="PlayerConversationInput" />. Character reply repairs belong to <see cref="CharacterResponseState" />.
    /// </remarks>
    internal sealed class LifecycleRepairs
    {
        private readonly ILogger _logger;
        private int _playerSpeechStartsInferred;

        public LifecycleRepairs(ILogger logger) => _logger = logger;

        /// <summary>Player speech starts inferred from an interim transcript without a <c>user-started-speaking</c>.</summary>
        public int PlayerSpeechStartsInferred => Volatile.Read(ref _playerSpeechStartsInferred);

        /// <summary>
        ///     Server gap: some turn strategies send another interim transcript after a VAD pause without a
        ///     matching <c>user-started-speaking</c>. Called when <see cref="PlayerConversationInput" /> opens a
        ///     player speech from that interim.
        /// </summary>
        public void RecordPlayerSpeechStartInferred()
        {
            int count = Interlocked.Increment(ref _playerSpeechStartsInferred);
            if (_logger.IsEnabled(LogLevel.Debug, LogCategory.Player))
                _logger.Debug(
                    $"Lifecycle repair: server sent an interim transcript without user-started-speaking; player speech starts inferred on this connection={count}",
                    LogCategory.Player);
        }
    }
}
