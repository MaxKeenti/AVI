using System;

namespace Convai.Domain.EventSystem
{
    /// <summary>
    ///     Abstracts thread marshaling for scheduling work on Unity's main thread.
    ///     Interface for EventHub to route event delivery based on EventDeliveryPolicy.
    /// </summary>
    /// <remarks>
    ///     This interface enables EventHub to remain platform-agnostic and testable.
    ///     The Unity-specific implementation (UnityScheduler) lives in the Convai.Runtime assembly.
    ///     Thread Safety:
    ///     - All methods must be thread-safe and callable from any thread
    ///     - ScheduleOnMainThread must safely enqueue work from background threads
    ///     - Work scheduled from the main thread runs inline, before the call returns
    ///     Usage:
    ///     <code>
    /// 
    /// scheduler.ScheduleOnMainThread(() => Debug.Log("On main thread"));
    ///
    /// 
    /// if (scheduler.IsMainThread())
    /// {
    /// 
    /// }
    /// </code>
    /// </remarks>
    public interface IUnityScheduler
    {
        /// <summary>
        ///     Schedules an action to execute on Unity's main thread.
        /// </summary>
        /// <param name="action">Action to execute on the main thread</param>
        /// <exception cref="ArgumentNullException">Thrown if action is null</exception>
        /// <remarks>
        ///     This method is thread-safe and can be called from any thread.
        ///     The action will be queued and executed during the next Unity Update cycle.
        ///     Use this for:
        ///     - Calling Unity APIs (GameObject, Transform, etc.)
        ///     - Updating UI elements
        ///     - Any work that must run on the main thread
        ///     Performance:
        ///     - Actions are queued in a thread-safe queue
        ///     - Executed in FIFO order during Update()
        ///     - Minimal overhead (~microseconds to enqueue)
        /// </remarks>
        public void ScheduleOnMainThread(Action action);

        /// <summary>
        ///     Schedules an action on Unity's main thread and reports whether it was accepted.
        /// </summary>
        /// <param name="action">Action to execute on the main thread.</param>
        /// <returns>True if the action was queued or run; false if the scheduler could not take it.</returns>
        public bool TryScheduleOnMainThread(Action action)
        {
            ScheduleOnMainThread(action);
            return true;
        }

        /// <summary>
        ///     Checks if the current thread is Unity's main thread.
        /// </summary>
        /// <returns>True if on main thread, false otherwise</returns>
        /// <remarks>
        ///     Use this to conditionally execute code based on thread context.
        ///     Example:
        ///     <code>
        /// if (scheduler.IsMainThread())
        /// {
        /// 
        ///     UpdateUI();
        /// }
        /// else
        /// {
        /// 
        ///     scheduler.ScheduleOnMainThread(() => UpdateUI());
        /// }
        /// </code>
        ///     Performance:
        ///     - Very fast (simple thread ID comparison)
        ///     - No allocations
        /// </remarks>
        public bool IsMainThread();
    }
}
