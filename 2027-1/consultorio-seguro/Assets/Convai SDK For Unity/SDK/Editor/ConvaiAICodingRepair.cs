using System;
using UnityEditor;
using UnityEditor.PackageManager.Requests;
using UnityEngine;

namespace Convai.Editor
{
    // Unity serializes the native AddRequest handle and its deadline together across assembly reloads.
    // No FilePath: an Editor restart starts a fresh session.
    internal sealed class ConvaiAICodingRepair : ScriptableSingleton<ConvaiAICodingRepair>
    {
        [SerializeReference] internal AddRequest Install;
        [SerializeField] internal ConvaiRepairProgress Progress = new();
    }

    internal enum ConvaiRepairPhase
    {
        Idle, Installing, InstallOverdue, WaitingToCompile, CheckingPipeline, CheckingSkill
    }

    [Serializable]
    internal sealed class ConvaiRepairProgress
    {
        [SerializeField] private ConvaiRepairPhase _phase;
        [SerializeField] private long _deadline;

        internal ConvaiRepairPhase Phase => _phase;
        internal bool Running => _phase != ConvaiRepairPhase.Idle && _phase != ConvaiRepairPhase.InstallOverdue;

        internal void Enter(ConvaiRepairPhase phase, long now)
        {
            _phase = phase;
            _deadline = now + TimeSpan.TicksPerMinute;
        }

        internal bool Expired(long now) => now >= _deadline;

        // An overdue Add still belongs to Unity. Fix can renew observation of that same operation.
        internal bool BeginPipeline(bool supported, long now)
        {
            if (Running) return false;
            bool add = _phase == ConvaiRepairPhase.Idle && !supported;
            Enter(add || _phase == ConvaiRepairPhase.InstallOverdue
                ? ConvaiRepairPhase.Installing : ConvaiRepairPhase.WaitingToCompile, now);
            return add;
        }

        internal void ObserveInstall(bool? succeeded, long now)
        {
            if (succeeded.HasValue)
                Enter(succeeded.Value ? ConvaiRepairPhase.WaitingToCompile : ConvaiRepairPhase.Idle, now);
            else if (Expired(now))
                _phase = ConvaiRepairPhase.InstallOverdue;
        }

        internal static bool PipelineReady(string version, int expected, int missing) =>
            ConvaiPipelineSupport.IsSupported(version) && expected > 0 && missing == 0;

        internal bool FinishCheck(bool ready, long now)
        {
            if (!ready && !Expired(now)) return false;
            Enter(ConvaiRepairPhase.Idle, now);
            return true;
        }
    }
}
