using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace Convai.Runtime.Core.Async
{
    /// <summary>
    ///     Awaitable one-shot asynchronous SDK operation with status, error, and cancellation.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Awaiting</b>: Use <c>await operation</c> or <c>await operation.AsTask()</c>. Awaiting throws what
    ///         the underlying task throws.
    ///     </para>
    ///     <para>
    ///         <b>Inspecting</b>: Read <see cref="Status" /> and <see cref="Error" /> without awaiting.
    ///     </para>
    ///     <para>
    ///         <b>Cancellation</b>: Call <see cref="Cancel" /> to request cooperative cancellation.
    ///         Not all operations support cancellation; check <see cref="IsCanceled" /> after requesting.
    ///     </para>
    /// </remarks>
    public interface IConvaiOperation<T>
    {
        #region Cancellation

        /// <summary>
        ///     Requests cooperative cancellation of the operation.
        ///     No-op if the operation does not support cancellation or has already completed.
        /// </summary>
        public void Cancel();

        #endregion

        #region Status

        /// <summary>Current execution status of the operation.</summary>
        public OperationStatus Status { get; }

        /// <summary>Whether the operation has completed (successfully, faulted, or canceled).</summary>
        public bool IsCompleted { get; }

        /// <summary>Whether the operation completed successfully.</summary>
        public bool IsSuccessful { get; }

        /// <summary>Whether the operation was canceled.</summary>
        public bool IsCanceled { get; }

        /// <summary>Whether the operation faulted with an error.</summary>
        public bool HasError { get; }

        /// <summary>Error details if the operation faulted; default if no error.</summary>
        public ConvaiError Error { get; }

        #endregion

        #region Awaiting

        /// <summary>Returns the underlying Task for async/await consumption.</summary>
        public Task<T> AsTask();

        /// <summary>Gets an awaiter for direct <c>await</c> usage.</summary>
        public TaskAwaiter<T> GetAwaiter();

        #endregion
    }
}
