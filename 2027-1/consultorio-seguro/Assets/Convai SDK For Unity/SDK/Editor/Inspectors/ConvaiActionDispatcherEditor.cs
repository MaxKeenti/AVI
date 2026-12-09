using Convai.Editor.AI;
using Convai.Editor.Diagnostics;
using Convai.Editor.Actions;
using Convai.Editor.Inspectors.Framework;
using Convai.Editor.UI;
using Convai.Runtime.Actions;
using UnityEditor;
using UnityEngine;
using Glyphs = Convai.Editor.UI.ConvaiEditorGlyphs;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Convai, beginner-first inspector for <see cref="ConvaiActionDispatcher" />: a header
    ///     with a status chip, a one-line explainer, friendly policy fields with a plain-language
    ///     explanation under each selected value, a collapsed Events card, and Live rows that show
    ///     the current action and queue depth in Play Mode. All fields go through the
    ///     <see cref="SerializedObject" /> pipeline, so Undo, prefab overrides, and revert behave
    ///     exactly like the default inspector.
    /// </summary>
    /// <remarks>
    ///     Built on <see cref="ConvaiInspectorEditor" /> (Convai header/status-chip/purpose via its
    ///     declared hooks) and overrides <see cref="DrawBody" /> so every policy field can carry a
    ///     bespoke explanation instead of the framework's generic per-field auto layout — every
    ///     serialized field of the component is drawn exactly once, by this editor.
    /// </remarks>
    [CustomEditor(typeof(ConvaiActionDispatcher))]
    internal sealed class ConvaiActionDispatcherEditor : ConvaiInspectorEditor
    {
        private const string RunSectionId = "Run";
        private const string BehaviorSectionId = "Behavior";
        private const string EventsSectionId = "Events";

        private const string RunSectionGlyph = Glyphs.Run;
        private const string BehaviorSectionGlyph = Glyphs.Profile;
        private const string EventsSectionGlyph = Glyphs.Events;

        private const string DisabledTitle = "Component Disabled";

        private static readonly string DisabledMessage =
            ConvaiActionsEditorStrings.DispatcherDisabledBody.text + " " +
            ConvaiActionsEditorStrings.DispatcherDisabledBody.tooltip;

        private static readonly GUIContent CurrentActionLabel = new(
            "Current Action", "What this Convai Character is performing right now.");

        private static readonly GUIContent[] BatchPolicyOptions =
        {
            new("Queue"),
            new("Replace Current"),
            new("Drop Incoming")
        };

        private static readonly GUIContent[] FailurePolicyOptions =
        {
            new("Stop Batch"),
            new("Continue Batch")
        };

        private static readonly string[] EventPropertyNames =
        {
            "_onBatchStarted",
            "_onStepStarted",
            "_onStepSucceeded",
            "_onStepFailed",
            "_onStepUnhandled",
            "_onStepCompleted",
            "_onBatchCompleted",
            "_onBatchAborted"
        };

        private SerializedProperty _batchPolicy;
        private SerializedProperty _failurePolicy;
        private SerializedProperty _speechGateTimeout;
        private SerializedProperty _stepTimeout;
        private SerializedProperty _cancelOnUserSpeech;
        private SerializedProperty _enablePerformanceReactions;
        private SerializedProperty[] _eventProperties;

        protected override string Title => ConvaiActionsEditorStrings.DispatcherTitle.text;

        protected override string Purpose => ConvaiActionsEditorStrings.DispatcherIntro.text;

        protected override string Subtitle => "Runs actions in order";

        protected override ConvaiChipFacts? ChipFacts => SetupFacts(true,
            ConvaiModuleFindingSeverity.Ok, busy: ((ConvaiActionDispatcher)target).IsBusy);

        protected override void OnEnable()
        {
            base.OnEnable();

            _batchPolicy = serializedObject.FindProperty("_batchPolicy");
            _failurePolicy = serializedObject.FindProperty("_failurePolicy");
            _speechGateTimeout = serializedObject.FindProperty("_speechGateTimeoutSeconds");
            _stepTimeout = serializedObject.FindProperty("_defaultStepTimeoutSeconds");
            _cancelOnUserSpeech = serializedObject.FindProperty("_cancelOnUserSpeech");
            _enablePerformanceReactions = serializedObject.FindProperty("_enablePerformanceReactions");

            _eventProperties = new SerializedProperty[EventPropertyNames.Length];
            for (int i = 0; i < EventPropertyNames.Length; i++)
                _eventProperties[i] = serializedObject.FindProperty(EventPropertyNames[i]);
        }

        /// <summary>
        ///     Every serialized field of the dispatcher is drawn here with its own plain-language
        ///     explanation, so the base's generic per-field section renderer is intentionally not used.
        /// </summary>
        protected override void DrawBody()
        {
            var dispatcher = (ConvaiActionDispatcher)target;
            if (!dispatcher.enabled)
                Theme.WarningBox(DisabledTitle, DisabledMessage);

            DrawRunCard();
            DrawBehaviorCard();
            DrawEventsCard();
        }

        private void DrawRunCard()
        {
            DrawSection(RunSectionId, ConvaiActionsEditorStrings.DispatcherRunSectionTitle, RunSectionGlyph, () =>
            {
                Theme.EnumSegments(ConvaiActionsEditorStrings.DispatcherWhileBusyField, BatchPolicyOptions, _batchPolicy);
                DrawFieldHint(ConvaiActionDispatcherPolicyExplanations.ExplainBatchPolicy(
                    (ConvaiActionBatchPolicy)_batchPolicy.intValue));

                Theme.EnumSegments(ConvaiActionsEditorStrings.DispatcherFailureField, FailurePolicyOptions, _failurePolicy);
                DrawFieldHint(ConvaiActionDispatcherPolicyExplanations.ExplainFailurePolicy(
                    (ConvaiActionBatchFailurePolicy)_failurePolicy.intValue));

                EditorGUILayout.PropertyField(_speechGateTimeout, ConvaiActionsEditorStrings.DispatcherSpeechGateField);
                if (_speechGateTimeout.floatValue < 0f)
                    _speechGateTimeout.floatValue = 0f;

                EditorGUILayout.PropertyField(_stepTimeout, ConvaiActionsEditorStrings.DispatcherStepTimeoutField);
                if (_stepTimeout.floatValue < 0f)
                    _stepTimeout.floatValue = 0f;
                DrawFieldHint(ConvaiActionsEditorStrings.ExplainStepTimeout(_stepTimeout.floatValue));
            });
        }

        /// <summary>Plain-language hint under a policy choice, in the field column.</summary>
        private static void DrawFieldHint(string hint)
        {
            Theme.FieldCaption(hint);
            EditorGUILayout.Space(Theme.SpaceS);
        }

        private void DrawBehaviorCard()
        {
            DrawSection(BehaviorSectionId, ConvaiActionsEditorStrings.DispatcherBehaviorSectionTitle,
                BehaviorSectionGlyph, () =>
                {
                    EditorGUILayout.PropertyField(_cancelOnUserSpeech, ConvaiActionsEditorStrings.DispatcherCancelOnSpeechField);
                    EditorGUILayout.Space(Theme.SpaceXXS);
                    EditorGUILayout.PropertyField(_enablePerformanceReactions, ConvaiActionsEditorStrings.DispatcherReactionsField);
                });
        }

        private void DrawEventsCard()
        {
            DrawSection(EventsSectionId, ConvaiActionsEditorStrings.DispatcherEventsSectionTitle, EventsSectionGlyph,
                () =>
                {
                    for (int i = 0; i < _eventProperties.Length; i++)
                    {
                        if (_eventProperties[i] != null)
                            EditorGUILayout.PropertyField(_eventProperties[i], true);
                    }
                },
                defaultExpanded: false);
        }

        protected override bool HasLiveRows => true;

        protected override void DrawLiveRows()
        {
            var dispatcher = (ConvaiActionDispatcher)target;

            bool performing = dispatcher.IsBusy;
            Theme.KeyValueRow(
                CurrentActionLabel,
                performing ? "Performing" : "None, waiting for actions",
                performing ? Theme.StatusReady : Theme.TextMuted);

            if (performing)
            {
                // An authored name can be any length, so it wraps under the row, as the Feedback
                // Relay's fact does, instead of being cut off in the one-line value column.
                string currentAction = dispatcher.CurrentActionName;
                using (Theme.PanelScope(Theme.StatusReady, bottomSpace: Theme.SpaceXS))
                {
                    Theme.WrappedLabel(string.IsNullOrEmpty(currentAction) ? "Unnamed action" : currentAction, Theme.BodyWrapped);
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                Theme.LiveCell("Queued", dispatcher.PendingBatchCount.ToString(), Theme.StatusInfo);
                Theme.LiveCell("Started", dispatcher.StartedBatchCountLive.ToString(), Theme.StatusInfo);
            }
        }
    }
}
