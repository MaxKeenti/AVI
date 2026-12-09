using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Convai.Runtime.Core.Coordinators;

namespace Convai.Tests.EditMode.Fixtures
{
    internal sealed class RecordingAudioRuntimeAdapter : IRoomAudioRuntimeAdapter
    {
        public List<string> Calls { get; } = new();
        public int StartRequests { get; private set; }
        public int StopRequests { get; private set; }
        public Exception StartFault { get; set; }
        public bool IsMicMuted { get; private set; }
        public Action<bool> MuteApplied { get; set; }

        public void SetMicMuted(bool muted)
        {
            IsMicMuted = muted;
            Calls.Add($"mute:{muted}");
            MuteApplied?.Invoke(muted);
        }

        public Task StartListeningAsync(System.Threading.CancellationToken ct)
        {
            Calls.Add("start");
            StartRequests++;
            return StartFault == null ? Task.CompletedTask : Task.FromException(StartFault);
        }

        public Task StopListeningAsync(System.Threading.CancellationToken ct)
        {
            StopRequests++;
            return Task.CompletedTask;
        }

        public bool SetCharacterMuted(string characterId, bool muted) => false;

        public bool IsCharacterMuted(string characterId) => false;
    }
}
