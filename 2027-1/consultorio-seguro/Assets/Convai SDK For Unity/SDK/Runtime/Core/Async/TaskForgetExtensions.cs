using System;
using System.Threading.Tasks;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;

namespace Convai.Runtime.Core.Async
{
    /// <summary>
    ///     Starts work nobody awaits and observes its outcome, so a fault never reaches the unobserved-task handler.
    /// </summary>
    /// <remarks>
    ///     The task is awaited on the captured context, never through <c>ContinueWith</c> or the thread pool, which
    ///     do not run in a WebGL player. Cancellation is ignored. Only the exception type is logged: a message can
    ///     quote a payload or credential.
    /// </remarks>
    internal static class TaskForgetExtensions
    {
        /// <summary>Observes a fault without logging it. Use only where the failure is already reported.</summary>
        internal static void Forget(this Task task)
        {
            if (task == null || task.IsCompletedSuccessfully) return;
            _ = ObserveAsync(task, null);
        }

        /// <summary>Observes a fault and logs its type with <paramref name="operation" />.</summary>
        internal static void Forget(this Task task, string operation)
        {
            if (task == null || task.IsCompletedSuccessfully) return;
            _ = ObserveAsync(task, operation);
        }

        private static async Task ObserveAsync(Task task, string operation)
        {
            try
            {
                await task;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (operation != null)
                    ConvaiLogger.Error($"{operation} failed ({ex.GetType().Name}).", LogCategory.SDK);
            }
        }
    }
}
