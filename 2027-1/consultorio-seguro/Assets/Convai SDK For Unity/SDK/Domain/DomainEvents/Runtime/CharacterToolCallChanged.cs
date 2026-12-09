using System;

namespace Convai.Domain.DomainEvents.Runtime
{
    /// <summary>What a <see cref="CharacterToolCallChanged" /> reports about a tool call.</summary>
    public enum CharacterToolCallStage
    {
        /// <summary>The model asked for the tool. The server sends no tool call id at this stage.</summary>
        Started,

        /// <summary>The tool is running.</summary>
        InProgress,

        /// <summary>The tool returned, or was cancelled because the player interrupted.</summary>
        Stopped,

        /// <summary>A tool on an MCP server is still running. Sent every few seconds while it runs.</summary>
        Heartbeat
    }

    /// <summary>
    ///     Domain event raised when a character's reply calls a tool.
    /// </summary>
    /// <remarks>
    ///     The server decides per tool how much it reports. Tools configured on the character (external functions
    ///     and MCP tools) report their name, arguments and result; the server's built-in tools report only
    ///     <see cref="ToolCallId" />. Anything the server did not send is empty.
    /// </remarks>
    public readonly struct CharacterToolCallChanged
    {
        /// <summary>The Convai character ID whose reply called the tool.</summary>
        public string CharacterId { get; }

        /// <summary>The transport-layer participant ID for the character.</summary>
        public string ParticipantId { get; }

        /// <summary>
        ///     The <c>TurnId</c> of the reply that called the tool, the same id as its speech and turn-completed
        ///     events; empty when the SDK saw no reply from the character.
        /// </summary>
        public string TurnId { get; }

        /// <summary>What happened to the call.</summary>
        public CharacterToolCallStage Stage { get; }

        /// <summary>The server's id for the call; empty at <see cref="CharacterToolCallStage.Started" />.</summary>
        public string ToolCallId { get; }

        /// <summary>The tool's name, when the server reports it.</summary>
        public string FunctionName { get; }

        /// <summary>The call's arguments as JSON, when the server reports them (at <see cref="CharacterToolCallStage.InProgress" />).</summary>
        public string ArgumentsJson { get; }

        /// <summary>The tool's result as JSON, when the server reports it (at <see cref="CharacterToolCallStage.Stopped" />).</summary>
        public string ResultJson { get; }

        /// <summary>Whether the call stopped because it was cancelled instead of returning.</summary>
        public bool Cancelled { get; }

        /// <summary>When the message was received (UTC).</summary>
        public DateTime Timestamp { get; }

        /// <summary>Creates a new <see cref="CharacterToolCallChanged" /> event.</summary>
        public CharacterToolCallChanged(string characterId, string participantId, string turnId,
            CharacterToolCallStage stage, string toolCallId, string functionName, string argumentsJson,
            string resultJson, bool cancelled, DateTime timestamp)
        {
            CharacterId = characterId ?? string.Empty;
            ParticipantId = participantId ?? string.Empty;
            TurnId = turnId ?? string.Empty;
            Stage = stage;
            ToolCallId = toolCallId ?? string.Empty;
            FunctionName = functionName ?? string.Empty;
            ArgumentsJson = argumentsJson ?? string.Empty;
            ResultJson = resultJson ?? string.Empty;
            Cancelled = cancelled;
            Timestamp = timestamp;
        }

        /// <summary>Creates a new event with the current UTC timestamp.</summary>
        public static CharacterToolCallChanged Create(string characterId, string participantId, string turnId,
            CharacterToolCallStage stage, string toolCallId, string functionName, string argumentsJson,
            string resultJson, bool cancelled) =>
            new(characterId, participantId, turnId, stage, toolCallId, functionName, argumentsJson, resultJson,
                cancelled, DateTime.UtcNow);
    }
}
