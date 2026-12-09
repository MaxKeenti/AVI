using Convai.Domain.DomainEvents.Runtime;
using Convai.Domain.DomainEvents.Session;
using Convai.Runtime.Components;
using UnityEngine;

namespace Convai.Sample.Events
{
    /// <summary>
    ///     Engineer-facing sample that shows the canonical typed event path.
    /// </summary>
    public sealed class TypedEventLoggerSample : MonoBehaviour
    {
        [SerializeField] private ConvaiManager manager;

        private void OnEnable()
        {
            if (manager == null) manager = ConvaiManager.ActiveManager;
            if (manager == null) return;

            manager.Events.OnSessionStateChanged += HandleSessionStateChanged;
            manager.Events.OnSessionError += HandleSessionError;
            manager.Events.OnCharacterTurnCompleted += HandleCharacterTurnCompleted;
        }

        private void OnDisable()
        {
            if (manager == null) return;

            manager.Events.OnSessionStateChanged -= HandleSessionStateChanged;
            manager.Events.OnSessionError -= HandleSessionError;
            manager.Events.OnCharacterTurnCompleted -= HandleCharacterTurnCompleted;
        }

        private void HandleSessionStateChanged(SessionStateChanged e) =>
            Debug.Log($"[TypedEventLoggerSample] Session {e.OldState} -> {e.NewState}");

        private void HandleSessionError(SessionError e) =>
            Debug.LogError($"[TypedEventLoggerSample] Convai error ({e.ErrorCode}): {e.Message}");

        // What was said belongs in ConvaiManager.Transcripts, not in logs.
        private void HandleCharacterTurnCompleted(CharacterTurnCompleted e) =>
            Debug.Log($"[TypedEventLoggerSample] Character {e.CharacterId} finished its reply (cut short: {e.WasCutShort})");
    }
}
