using Convai.Editor.Diagnostics;
using Convai.Editor.Inspectors.Framework;
using Convai.Runtime.Components;
using UnityEditor;
using UnityEngine;
using Convai.Runtime.Room;
using Theme = Convai.Editor.UI.ConvaiEditorTheme;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     Convai editor for <see cref="ConvaiPushToTalkController" /> — drives push-to-talk pressing
    ///     and releasing for the addressed character, resolving the active manager when no explicit
    ///     reference is assigned.
    /// </summary>
    [CustomEditor(typeof(ConvaiPushToTalkController))]
    internal sealed class ConvaiPushToTalkControllerEditor : ConvaiInspectorEditor
    {
        private static readonly GUIContent StateLabel = new("Push To Talk State", "The Push To Talk state right now.");

        protected override string Title => "Push To Talk";
        protected override string Subtitle => "Hold a key to talk";

        protected override string Purpose =>
            "Opens the microphone while the player holds the push-to-talk key, and closes it when " +
            "they let go. It always speaks to the character the player is talking to; use " +
            "ConvaiManager.TalkTo to choose that character.";

        private SerializedProperty _managerProp;
        private bool _foundAutomatically;
        private bool _noManagerToFind;

        protected override double RefreshIntervalSeconds => 0.5d;

        protected override void OnEnable()
        {
            base.OnEnable();
            _managerProp = serializedObject.FindProperty("_manager");
        }

        protected override void DrawGeneratedSectionEnd(string sectionId)
        {
            if (sectionId != ConvaiInspectorSectionLayout.DefaultSectionName) return;
            if (_noManagerToFind)
                Theme.WarningBox("No Active Manager", "There is no active, enabled Convai Manager in the loaded scenes. " +
                    "Enable one, add one with GameObject > Convai > Add Required Components, or assign one above.");
            else if (_foundAutomatically)
                ConvaiSetupStatus.FoundAutomatically(
                    "No Convai Manager is assigned, so Push To Talk uses the scene's active Convai Manager.");
        }

        protected override void OnRefresh()
        {
            _foundAutomatically = _managerProp.objectReferenceValue == null;
            _noManagerToFind = _foundAutomatically && !ConvaiSceneReadiness.HasActiveManager();
        }

        protected override bool HasLiveRows => true;

        protected override void DrawLiveRows()
        {
            var controller = (ConvaiPushToTalkController)target;
            Theme.KeyValueRow(StateLabel, controller.State.ToString());
            if (controller.State != PttState.Error) return;

            if (controller.ErrorRequiresReconnect)
                Theme.WarningBox("Push To Talk Blocked", controller.BlockedReason, "Reconnect",
                    () => _ = controller.RetryAsync());
            else
                Theme.WarningBox("Push To Talk Press Cancelled", controller.BlockedReason);
        }

        protected override string EditorStateHostId => "ConvaiPushToTalkControllerEditor";
    }
}
