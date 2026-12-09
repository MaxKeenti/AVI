using Newtonsoft.Json;

namespace Convai.Editor.AI
{
    /// <summary>One finding in a Convai tool's <c>issues</c> list.</summary>
    internal sealed class ConvaiMcpIssue
    {
        [JsonProperty("code")] public string Code { get; set; }
        [JsonProperty("severity")] public string Severity { get; set; }
        [JsonProperty("message")] public string Message { get; set; }
        [JsonProperty("evidence")] public string Evidence { get; set; }
        [JsonProperty("affectedInstanceId")] public long AffectedInstanceId { get; set; }
        [JsonProperty("autoFixable")] public bool AutoFixable { get; set; }
        [JsonProperty("suggestedTool")] public string SuggestedTool { get; set; }
        [JsonProperty("suggestedArguments")] public object SuggestedArguments { get; set; }
    }

    internal static class ConvaiMcpResponses
    {
        internal static object Success(string message, object data) => Envelope(true, message, data);

        internal static object Failure(string code, string message) =>
            Envelope(false, message, new { code });

        internal static object Failure(string code, string message, object details) =>
            Envelope(false, message, new { code, details });

        internal static object Envelope(bool success, string message, object data) => new
        {
            success,
            message,
            data
        };

        internal static ConvaiMcpIssue Issue(
            string code,
            string severity,
            string message,
            string evidence,
            long affectedInstanceId,
            bool autoFixable,
            string suggestedTool,
            object suggestedArguments) => new()
        {
            Code = code,
            Severity = severity,
            Message = message,
            Evidence = evidence,
            AffectedInstanceId = affectedInstanceId,
            AutoFixable = autoFixable,
            SuggestedTool = suggestedTool,
            SuggestedArguments = suggestedArguments
        };

        /// <summary>
        ///     A finding addressed two ways: <paramref name="affectedInstanceId" /> points at the thing
        ///     that is wrong, while the suggested arguments carry the character's id, because that is
        ///     what every feature's Configure tool takes. A suggestion built from a component id fails
        ///     with INVALID_CHARACTER.
        /// </summary>
        internal static ConvaiMcpIssue CharacterIssue(
            string code,
            string severity,
            string message,
            string evidence,
            long affectedInstanceId,
            long characterInstanceId,
            bool autoFixable,
            string configureTool) =>
            Issue(code, severity, message, evidence, affectedInstanceId, autoFixable, configureTool,
                new { characterInstanceId, dryRun = true });
    }
}
