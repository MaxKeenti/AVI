using Convai.Domain.DomainEvents.Runtime;

namespace Convai.Runtime.Protocol
{
    /// <summary>
    ///     A server readiness signal, bot-ready or a ready character-status, as the connection's
    ///     <see cref="RTVIHandler" /> resolved it. Rosterless rooms only ever send bot-ready; roster rooms send
    ///     both. The room's lifecycle coordinator decides whether it is a new ready transition and raises
    ///     <see cref="CharacterReady" /> once per transition.
    /// </summary>
    internal readonly struct CharacterReadySignalled
    {
        public CharacterReadySignalled(CharacterReady ready, string signalName, object connection)
        {
            Ready = ready;
            SignalName = signalName;
            Connection = connection;
        }

        public CharacterReady Ready { get; }

        /// <summary>The wire message that carried it: "bot-ready" or "character-status".</summary>
        public string SignalName { get; }

        /// <summary>
        ///     The <see cref="RTVIHandler" /> that received it, compared by reference. A room controller makes a
        ///     new handler for every connection attempt, so a new handler starts with nothing announced.
        /// </summary>
        public object Connection { get; }
    }

    /// <summary>
    ///     A membership the server reports as no longer ready (starting, failed, dispatch_failed or removed),
    ///     so its next ready signal is a new transition.
    /// </summary>
    internal readonly struct CharacterReadyWithdrawn
    {
        public CharacterReadyWithdrawn(string membershipId, object connection)
        {
            MembershipId = membershipId;
            Connection = connection;
        }

        public string MembershipId { get; }

        public object Connection { get; }
    }
}
