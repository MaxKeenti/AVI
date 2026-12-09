using System;
using Convai.Domain.EventSystem;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>
    ///     Runs scheduled actions inline and counts them. Set <see cref="AcceptsWork" /> to false to make every
    ///     <see cref="TryScheduleOnMainThread" /> call fail.
    /// </summary>
    public sealed class RecordingUnityScheduler : IUnityScheduler
    {
        public bool AcceptsWork { get; set; } = true;
        public int ScheduleAttempts { get; private set; }

        public void ScheduleOnMainThread(Action action) => TryScheduleOnMainThread(action);

        public bool TryScheduleOnMainThread(Action action)
        {
            ScheduleAttempts++;
            if (!AcceptsWork) return false;
            action?.Invoke();
            return true;
        }

        public bool IsMainThread() => true;
    }
}
