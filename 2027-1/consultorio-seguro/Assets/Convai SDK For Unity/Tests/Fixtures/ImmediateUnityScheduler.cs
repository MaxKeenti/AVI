using System;
using Convai.Domain.EventSystem;

namespace Convai.Tests.Fixtures
{
    /// <summary>Runs hub deliveries inline, so events arrive before the publishing call returns.</summary>
    public sealed class ImmediateUnityScheduler : IUnityScheduler
    {
        public void ScheduleOnMainThread(Action action) => action?.Invoke();
        public bool IsMainThread() => true;
    }
}
