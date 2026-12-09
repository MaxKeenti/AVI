using System;
using Convai.Domain.Abstractions;

namespace Convai.Tests.EditMode.Fixtures
{
    internal sealed class MockPermissionService : IConvaiPermissionService
    {
        public bool Granted { get; set; } = true;
        public int RequestCount { get; private set; }
        public Action<MicrophoneAccess> PendingResponse { get; private set; }

        public MicrophoneAccess GetMicrophoneAccess() =>
            Granted ? MicrophoneAccess.Granted : MicrophoneAccess.NotRequested;

        public void RequestMicrophoneAccess(Action<MicrophoneAccess> callback)
        {
            RequestCount++;
            PendingResponse = callback;
        }

        public void Respond(bool granted)
        {
            Granted = granted;
            Action<MicrophoneAccess> response = PendingResponse;
            PendingResponse = null;
            response?.Invoke(granted ? MicrophoneAccess.Granted : MicrophoneAccess.Denied);
        }
    }
}
