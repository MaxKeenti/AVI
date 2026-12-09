using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Convai.Editor.Diagnostics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Convai.Editor.AI
{
    /// <summary>
    ///     Runs one Editor authoring operation. Planning and describing are read-only and stay
    ///     outside the mutation catch; only applying, marking dirty and collapsing are rolled back.
    /// </summary>
    internal static class ConvaiMcpAuthoringRun
    {
        internal enum UndoNameTiming { BeforeApply, AfterDirty }

        /// <summary>The one refusal every authoring tool gives in Play Mode.</summary>
        internal const string PlayModeRefusal = "Scene authoring is not available in Play Mode. Exit Play Mode and try again.";

        internal sealed class Plan
        {
            internal bool DryRun;
            internal string UndoName;
            internal UndoNameTiming NameTiming;
            internal Action Apply;
            internal Func<Scene> DirtyScene;
            internal Func<bool, Result> Describe;
            internal Func<Exception, Failure> Failure;
            internal Result StoppedResult;
            internal Failure StoppedFailure;
        }

        internal sealed class Result
        {
            private readonly string _message;
            private readonly OrderedDictionary _fields;

            private Result(string message, OrderedDictionary fields)
            {
                _message = message;
                _fields = fields;
            }

            /// <summary>Feature content cannot add fields outside details. Readiness describes the current
            /// character; requestSatisfied describes the requested operation, including a preview.</summary>
            internal static Result Success(string message, bool dryRun, bool requestSatisfied,
                System.Collections.IEnumerable changes = null, IEnumerable<object> blockers = null,
                IEnumerable<string> requiredInputs = null, IEnumerable<string> warnings = null,
                IEnumerable<string> notes = null, Readiness? readiness = null,
                UnityEngine.Object character = null, Component component = null,
                IEnumerable<long> affectedInstanceIds = null, object details = null,
                IEnumerable<string> nextSteps = null)
            {
                object[] blocked = blockers?.ToArray() ?? Array.Empty<object>();
                // A tool may hold the character as its component; the selector always names the GameObject,
                // the same object Convai.InspectScene lists.
                GameObject characterObject = character is Component onCharacter ? onCharacter.gameObject : character as GameObject;
                return new Result(message, new OrderedDictionary
                {
                    { "dryRun", dryRun },
                    { "complete", requestSatisfied && blocked.Length == 0 },
                    { "changes", changes ?? Array.Empty<object>() },
                    { "blockers", blocked },
                    { "requiredInputs", requiredInputs?.ToArray() ?? Array.Empty<string>() },
                    { "warnings", warnings?.ToArray() ?? Array.Empty<string>() },
                    { "notes", notes?.ToArray() ?? Array.Empty<string>() },
                    { "readiness", readiness?.Describe() },
                    { "characterInstanceId", characterObject != null ? (long?)ConvaiMcpEntityRef.ToToolId(characterObject) : null },
                    { "componentInstanceId", component != null ? (long?)ConvaiMcpEntityRef.ToToolId(component) : null },
                    { "affectedInstanceIds", affectedInstanceIds?.Where(id => id != 0).Distinct().ToArray() ?? Array.Empty<long>() },
                    { "details", details ?? new { } },
                    { "sceneDirty", SceneManager.GetActiveScene().isDirty },
                    { "sceneSaved", false },
                    { "nextSteps", nextSteps?.ToArray() ?? Array.Empty<string>() }
                });
            }

            internal object ToResponse() => ConvaiMcpResponses.Success(_message, _fields);
        }

        internal readonly struct Readiness
        {
            private readonly string _state;
            private readonly bool _isWorking;
            private readonly string _blocker;
            private readonly string _message;

            internal Readiness(string state, bool isWorking, string blocker, string message = null)
            {
                _state = state;
                _isWorking = isWorking;
                _blocker = blocker;
                _message = message;
            }

            internal object Describe() => new
            {
                state = _state, isWorking = _isWorking, blocker = _blocker, message = _message
            };
        }

        internal sealed class Failure
        {
            private readonly string _message;
            private readonly object _data;

            private Failure(string code, string message, object details, IEnumerable<string> nextSteps)
            {
                _message = message;
                _data = new { code, details = details ?? new { }, nextSteps = nextSteps?.ToArray() ?? Array.Empty<string>() };
            }

            internal static Failure Create(string code, string message, object details = null,
                IEnumerable<string> nextSteps = null) => new(code, message, details, nextSteps);

            internal object ToResponse() => ConvaiMcpResponses.Envelope(false, _message, _data);
        }

        /// <summary>A refusal or other terminal planning result, returned without an undo entry.</summary>
        internal static Plan Stop(Result result) => new() { StoppedResult = result };
        internal static Plan Stop(Failure failure) => new() { StoppedFailure = failure };

        /// <summary>
        ///     A null apply means an already-satisfied request. Otherwise apply runs even when the
        ///     feature reports no changes. Scene selection is deferred until after apply, as in the tools.
        /// </summary>
        internal static Plan Prepare(bool dryRun, string undoName, Func<Scene> dirtyScene,
            Action apply, Func<bool, Result> describe,
            UndoNameTiming nameTiming = UndoNameTiming.AfterDirty,
            Func<Exception, Failure> failure = null) => new()
        {
            DryRun = dryRun, UndoName = undoName, DirtyScene = dirtyScene, Apply = apply,
            Describe = describe, NameTiming = nameTiming, Failure = failure
        };

        internal static object Run(bool playModeActive, Func<Plan> resolveAndPlan, IEnumerable<string> playModeNextSteps = null)
        {
            if (playModeActive)
                return Failure.Create("PLAY_MODE_ACTIVE", PlayModeRefusal, nextSteps: playModeNextSteps).ToResponse();

            Plan plan = resolveAndPlan();
            if (plan.StoppedResult != null) return plan.StoppedResult.ToResponse();
            if (plan.StoppedFailure != null) return plan.StoppedFailure.ToResponse();

            if (!plan.DryRun && plan.Apply != null)
            {
                Undo.IncrementCurrentGroup();
                int group = Undo.GetCurrentGroup();
                if (plan.NameTiming == UndoNameTiming.BeforeApply)
                    Undo.SetCurrentGroupName(plan.UndoName);
                try
                {
                    plan.Apply();
                    EditorSceneManager.MarkSceneDirty(plan.DirtyScene());
                    if (plan.NameTiming == UndoNameTiming.AfterDirty)
                        Undo.SetCurrentGroupName(plan.UndoName);
                    Undo.CollapseUndoOperations(group);
                }
                catch (Exception exception)
                {
                    Undo.RevertAllDownToGroup(group);
                    return (plan.Failure != null
                        ? plan.Failure(exception)
                        : Failure.Create("AUTHORING_FAILED", exception.Message)).ToResponse();
                }
            }

            return plan.Describe(plan.DryRun).ToResponse();
        }

        internal static object[] DescribeChecks(IReadOnlyList<ConvaiSetupFinding> checks)
        {
            if (checks == null) return Array.Empty<object>();
            var described = new object[checks.Count];
            for (int i = 0; i < checks.Count; i++)
            {
                ConvaiSetupFinding check = checks[i];
                described[i] = new
                {
                    label = check.Title, detail = check.Message, state = check.Severity.ToString(),
                    suggestedFix = check.FixLabel ?? check.OpenLabel ?? string.Empty
                };
            }
            return described;
        }
    }
}
