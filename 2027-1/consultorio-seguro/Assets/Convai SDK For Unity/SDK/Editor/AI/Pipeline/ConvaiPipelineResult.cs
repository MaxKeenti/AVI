using System;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace Convai.Editor.AI.Pipeline
{
    /// <summary>Runs a Convai tool for Unity Pipeline and reports its outcome the way Unity CLI clients read it.</summary>
    /// <remarks>
    ///     A failure must fault the returned task. Pipeline reports a returned failure object as a successful
    ///     MCP call, and it logs a synchronous throw to the Console as an error; a faulted task gives clients
    ///     an MCP error and a failing exit code without either problem. Every command also starts a new Undo
    ///     group: with no user input between commands, Unity would otherwise merge consecutive ones into a
    ///     single Undo step.
    /// </remarks>
    internal static class ConvaiPipelineResult
    {
        // The largest integer a JSON client built on 64-bit floats can hold exactly. The Unity CLI's MCP
        // server is one, and object IDs from Unity 6000.4 onward can exceed it.
        private const long MaxSafeInteger = 9007199254740991L;

        internal static Task<object> Run(Func<object> tool)
        {
            try
            {
                Undo.IncrementCurrentGroup();
                return Task.FromResult(Complete(tool()));
            }
            catch (Exception exception)
            {
                return Task.FromException<object>(exception);
            }
        }

        internal static async Task<object> RunAsync(Func<Task<object>> tool)
        {
            Undo.IncrementCurrentGroup();
            return Complete(await tool());
        }

        /// <summary>
        ///     Runs a tool whose job is to report on the project, where finding a problem is a completed
        ///     answer. Returning a failed response gives scripts a failing exit code, as Unity's own test
        ///     runs do, while clients still receive the findings as a normal structured result.
        /// </summary>
        internal static Task<object> RunReport(Func<object> tool)
        {
            try
            {
                JToken result = Normalize(tool());
                return Task.FromResult<object>(result is JObject json && json.Value<bool?>("success") == false
                    ? new ConvaiPipelineFindings(json)
                    : result);
            }
            catch (Exception exception)
            {
                return Task.FromException<object>(exception);
            }
        }

        private static object Complete(object envelope)
        {
            JToken result = Normalize(envelope);
            if (result is JObject json && json.Value<bool?>("success") == false)
                throw new InvalidOperationException(json.ToString(Formatting.None));

            return result;
        }

        private static JToken Normalize(object envelope)
        {
            SessionState.SetString(ConvaiUnityCliProbe.LastHandlerResultSessionKey, DateTime.UtcNow.ToString("o"));

            JToken result = JToken.FromObject(envelope);
            foreach (JValue value in result is JContainer container ? container.DescendantsAndSelf().OfType<JValue>() : new[] { (JValue)result })
            {
                if (IsUnsafeInteger(value))
                    value.Value = value.ToString();
            }

            return result;
        }

        private static bool IsUnsafeInteger(JValue value) =>
            value.Value is long number && (number > MaxSafeInteger || number < -MaxSafeInteger);
    }
}
