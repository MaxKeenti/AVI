using System.Collections.Generic;
using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Runtime.Components;
using Convai.Runtime.Room;
using Convai.Shared.Compatibility;
using UnityEditor;
using UnityEngine;

namespace Convai.Editor
{
    /// <summary>
    ///     Structured scene setup and validation for editor automation (MCP, tests) without modal dialogs.
    /// </summary>
    public static class ConvaiSceneSetupApi
    {
        /// <summary>
        ///     The scene's setup findings. Welcome, the Room Manager, Character and Player inspectors, the
        ///     Validate Scene Setup dialog and <c>Convai.ValidateSetup</c> all read this one report.
        /// </summary>
        public sealed class ValidationReport
        {
            private readonly List<ConvaiSetupFinding> _findings = new();
            private readonly List<string> _errors = new();
            private readonly List<string> _warnings = new();
            private readonly List<string> _nextSteps = new();

            /// <summary>Every finding in the order it was checked, Info findings included.</summary>
            public IReadOnlyList<ConvaiSetupFinding> Findings => _findings;

            /// <summary>The messages of the Error findings.</summary>
            public IReadOnlyList<string> Errors => _errors;

            /// <summary>The messages of the Warning findings.</summary>
            public IReadOnlyList<string> Warnings => _warnings;

            /// <summary>What to do about the issues, each step listed once.</summary>
            public IReadOnlyList<string> NextSteps => _nextSteps;

            public bool IsSuccess => _errors.Count == 0;

            internal bool TryGetFinding(string id, out ConvaiSetupFinding finding)
            {
                foreach (ConvaiSetupFinding candidate in _findings)
                {
                    if (candidate.Id != id) continue;
                    finding = candidate;
                    return true;
                }

                finding = default;
                return false;
            }

            internal void Add(ConvaiSetupFinding finding, string nextStep = null)
            {
                _findings.Add(finding);
                if (finding.Severity == ConvaiModuleFindingSeverity.Error) _errors.Add(finding.Message);
                else if (finding.Severity == ConvaiModuleFindingSeverity.Warning) _warnings.Add(finding.Message);
                if (nextStep != null && !_nextSteps.Contains(nextStep)) _nextSteps.Add(nextStep);
            }
        }

        internal const string ManagerMissingFindingId = "scene.manager.missing";
        internal const string PlayerMultipleFindingId = "scene.player.multiple";

        public sealed class BootstrapResult
        {
            public bool AddedManager;
            public bool AddedRoomManager;
            public string ManagerObjectName;
            public List<string> ActionsTaken { get; } = new();
        }

        public static ValidationReport ValidateCurrentScene()
        {
            var report = new ValidationReport();
            foreach (ConvaiReadinessVerdict verdict in ConvaiSceneReadiness.Evaluate(ConvaiReadinessScope.Setup).Verdicts)
                report.Add(verdict.Finding, verdict.NextStep);
            return report;
        }

        public static BootstrapResult BootstrapScene()
        {
            var result = new BootstrapResult();
            Undo.SetCurrentGroupName("Add Required Convai Components");
            int undoGroup = Undo.GetCurrentGroup();

            ConvaiManager[] managers = ConvaiObjectFind.All<ConvaiManager>(FindObjectsInactive.Include);
            GameObject managerGo = managers.Length > 0
                ? managers[0].gameObject
                : CreateManagerObject(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            result.ManagerObjectName = managerGo.name;

            AddManagerComponents(managerGo, out result.AddedManager, out result.AddedRoomManager);
            if (result.AddedManager) result.ActionsTaken.Add("Created GameObject with ConvaiManager");
            if (result.AddedRoomManager) result.ActionsTaken.Add("Added ConvaiRoomManager to manager object");

            Undo.CollapseUndoOperations(undoGroup);
            return result;
        }

        internal const string ManagerObjectName = "[Convai Manager]";

        /// <summary>Creates an empty manager GameObject in <paramref name="scene" />, with Undo.</summary>
        internal static GameObject CreateManagerObject(UnityEngine.SceneManagement.Scene scene)
        {
            var managerGo = new GameObject(ManagerObjectName);
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(managerGo, scene);
            Undo.RegisterCreatedObjectUndo(managerGo, "Create Convai Manager");
            return managerGo;
        }

        /// <summary>Adds ConvaiManager and ConvaiRoomManager to <paramref name="target" /> where missing, with Undo.</summary>
        internal static ConvaiRoomManager AddManagerComponents(
            GameObject target, out bool addedManager, out bool addedRoom)
        {
            addedManager = target.GetComponent<ConvaiManager>() == null;
            if (addedManager) Undo.AddComponent<ConvaiManager>(target);
            ConvaiRoomManager room = target.GetComponent<ConvaiRoomManager>();
            addedRoom = room == null;
            return addedRoom ? Undo.AddComponent<ConvaiRoomManager>(target) : room;
        }
    }
}
