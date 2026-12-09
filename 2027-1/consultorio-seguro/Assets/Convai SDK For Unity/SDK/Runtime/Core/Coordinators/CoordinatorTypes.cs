using System;

namespace Convai.Runtime.Core.Coordinators
{
    /// <summary>
    ///     Immutable room session information.
    /// </summary>
    public readonly struct RoomSession
    {
        /// <summary>Creates a new room session.</summary>
        public RoomSession(string roomId, DateTime? createdAt = null)
        {
            RoomId = roomId ?? string.Empty;
            CreatedAt = createdAt ?? DateTime.UtcNow;
        }

        /// <summary>Internal room identifier.</summary>
        public string RoomId { get; }

        /// <summary>When the session was created.</summary>
        public DateTime CreatedAt { get; }

        /// <summary>Whether this is a valid session.</summary>
        public bool IsValid => !string.IsNullOrEmpty(RoomId);

        /// <summary>Creates an empty/invalid session.</summary>
        public static RoomSession Empty => new(string.Empty);
    }

    /// <summary>
    ///     Unit type for async operations that return no value.
    ///     Equivalent to void but usable as a generic type argument.
    /// </summary>
    public readonly struct Unit : IEquatable<Unit>
    {
        /// <summary>The singleton Unit value.</summary>
        public static readonly Unit Value = new();

        public bool Equals(Unit other) => true;
        public override bool Equals(object obj) => obj is Unit;
        public override int GetHashCode() => 0;
        public static bool operator ==(Unit left, Unit right) => true;
        public static bool operator !=(Unit left, Unit right) => false;
        public override string ToString() => "()";
    }
}
