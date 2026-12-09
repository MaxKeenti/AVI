using System.Collections.Generic;

namespace Convai.Domain.Identity
{
    /// <summary>
    ///     Resolves the effective end-user identity for runtime Convai requests.
    /// </summary>
    /// <remarks>
    ///     The identifier is sent on connect as <c>end_user_id</c> and should stay stable for the same
    ///     human user across sessions. When memory is enabled for a character, the backend resolves it to an
    ///     internal <c>speaker_id</c>. The default implementation, <c>DeviceEndUserIdProvider</c>, uses the
    ///     device's unique identifier with a persisted GUID fallback.
    /// </remarks>
    public interface IEndUserIdentityProvider
    {
        /// <summary>
        ///     Gets the effective end-user identifier for the current runtime session.
        /// </summary>
        public string GetEndUserId();
    }

    /// <summary>
    ///     Resolves optional metadata for the effective end user of the current runtime session.
    /// </summary>
    public interface IEndUserMetadataProvider
    {
        /// <summary>
        ///     Gets optional metadata to send as <c>end_user_metadata</c> on connect.
        ///     Return <c>null</c> or an empty dictionary to omit metadata from the request.
        /// </summary>
        public IReadOnlyDictionary<string, object> GetEndUserMetadata();
    }
}
