using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Convai.Runtime.Core.Async
{
    /// <summary>
    ///     Default awaitable implementation of <see cref="IConvaiOperation{T}" />: a thin wrapper whose awaiter is the
    ///     wrapped task's awaiter, with cooperative cancellation when created with a
    ///     <see cref="CancellationTokenSource" />.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Creating operations</b>: Use the static factory methods (<see cref="FromTask(Task{T})" />,
    ///         <see cref="Succeeded" />, <see cref="Failed" />, <see cref="Canceled()" />).
    ///     </para>
    ///     <para>
    ///         <see cref="Cancel" /> is a no-op for operations created without a <see cref="CancellationTokenSource" />.
    ///     </para>
    /// </remarks>
    public sealed class ConvaiOperation<T> : IConvaiOperation<T>
    {
        private readonly CancellationTokenSource _cts;
        private readonly Task<T> _task;

        private ConvaiOperation(Task<T> task, CancellationTokenSource cts = null)
        {
            _task = task ?? throw new ArgumentNullException(nameof(task));
            _cts = cts;
        }

        #region Cancellation

        /// <inheritdoc />
        public void Cancel()
        {
            if (_cts != null && !_cts.IsCancellationRequested)
            {
                try
                {
                    _cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // CTS already disposed — operation completed before cancel was called.
                }
            }
        }

        #endregion

        #region Status

        /// <inheritdoc />
        public OperationStatus Status => _task.Status switch
        {
            TaskStatus.Created => OperationStatus.Created,
            TaskStatus.WaitingForActivation => OperationStatus.Running,
            TaskStatus.WaitingToRun => OperationStatus.Running,
            TaskStatus.Running => OperationStatus.Running,
            TaskStatus.WaitingForChildrenToComplete => OperationStatus.Running,
            TaskStatus.RanToCompletion => OperationStatus.Succeeded,
            TaskStatus.Faulted => OperationStatus.Faulted,
            TaskStatus.Canceled => OperationStatus.Canceled,
            _ => OperationStatus.Running
        };

        /// <inheritdoc />
        public bool IsCompleted => _task.IsCompleted;

        /// <inheritdoc />
        public bool IsSuccessful => _task.IsCompletedSuccessfully;

        /// <inheritdoc />
        public bool IsCanceled => _task.IsCanceled;

        /// <inheritdoc />
        public bool HasError => _task.IsFaulted;

        /// <inheritdoc />
        public ConvaiError Error => _task.IsFaulted
            ? ConvaiError.FromException(_task.Exception?.GetBaseException())
            : default;

        #endregion

        #region Awaiting

        /// <inheritdoc />
        public Task<T> AsTask() => _task;

        /// <inheritdoc />
        public TaskAwaiter<T> GetAwaiter() => _task.GetAwaiter();

        #endregion

        #region Static Factories

        /// <summary>
        ///     Creates an operation that wraps an existing task.
        /// </summary>
        /// <param name="task">The task to wrap.</param>
        /// <returns>A new operation tracking the task.</returns>
        public static ConvaiOperation<T> FromTask(Task<T> task) => new(task);

        /// <summary>
        ///     Creates an operation that wraps a task with cancellation support.
        /// </summary>
        /// <param name="task">The task to wrap.</param>
        /// <param name="cts">The cancellation token source for cooperative cancellation.</param>
        /// <returns>A new operation with cancellation support.</returns>
        public static ConvaiOperation<T> FromTask(Task<T> task, CancellationTokenSource cts) => new(task, cts);

        /// <summary>
        ///     Creates an already-succeeded operation with the given result.
        /// </summary>
        /// <param name="result">The result value.</param>
        /// <returns>A completed operation in Succeeded state.</returns>
        public static ConvaiOperation<T> Succeeded(T result) => new(Task.FromResult(result));

        /// <summary>
        ///     Creates an already-failed operation with the given exception.
        /// </summary>
        /// <param name="exception">The exception that caused the failure.</param>
        /// <returns>A completed operation in Faulted state.</returns>
        public static ConvaiOperation<T> Failed(Exception exception) => new(Task.FromException<T>(
            exception ?? throw new ArgumentNullException(nameof(exception))));

        /// <summary>
        ///     Creates an already-canceled operation.
        /// </summary>
        /// <returns>A completed operation in Canceled state.</returns>
        public static ConvaiOperation<T> Canceled() =>
            new(Task.FromCanceled<T>(new CancellationToken(true)));

        #endregion
    }
}
