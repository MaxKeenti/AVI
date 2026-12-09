using System.Collections.Generic;
using System.Text;
using Convai.Runtime.Actions;
using Convai.Runtime.Components;
using Convai.Runtime.Protocol.Messages;
using UnityEngine;

namespace Convai.Runtime.GroupConversation.Diagnostics
{
    /// <summary>
    ///     An on-screen readout of the scene's group conversation for rehearsals: the server's state, generation,
    ///     topic, floor and busy list, handoff latency, who a press muted, each member's spatial facts, the last
    ///     press's gaze dwell, and how the last thing the player said was resolved. The toggle key (F9 by default)
    ///     shows or hides it; player builds start with it hidden.
    /// </summary>
    /// <remarks>What the player said appears only when Show Transcript is on.</remarks>
    [DisallowMultipleComponent]
    [AddComponentMenu("Convai/Group Conversation Debug Overlay")]
    public sealed class ConvaiGroupConversationDebugOverlay : MonoBehaviour
    {
        [SerializeField, Tooltip("Key that shows or hides the overlay.")]
        private KeyCode _toggleKey = KeyCode.F9;
        [SerializeField, Tooltip("Allow the diagnostic overlay in non-development player builds.")]
        private bool _allowInReleaseBuilds;
        private const float Margin = 10f;
        private const float Width = 460f;

        [SerializeField]
        [ConvaiInspectorSection("Display")]
        [Tooltip("Show the overlay when Play Mode starts. Player builds start with it hidden. " +
                 "The toggle key (F9 by default) shows or hides it.")]
        private bool _visible = UnityEngine.Application.isEditor;

        [SerializeField]
        [ConvaiInspectorSection("Display")]
        [Tooltip("Also show what the player said. Off by default, so screenshots and recordings don't capture it.")]
        private bool _showTranscript;

        private readonly StringBuilder _text = new();
        private readonly GUIContent _content = new();
        private GUIStyle _style;
        private float _height;
        private double _nextRefreshAt;
        private bool _textChanged;

        private void Awake()
        {
            // The Editor saves this field as true when the component is added, so a build would open with it showing.
            if (!UnityEngine.Application.isEditor) _visible = false;
        }

        private void OnEnable()
        {
            useGUILayout = false;
            if (!UnityEngine.Debug.isDebugBuild && !_allowInReleaseBuilds) enabled = false;
            _nextRefreshAt = 0;
        }

        private void Update()
        {
            if (ConvaiInputSystem.WasKeyPressedThisFrame(_toggleKey))
            {
                _visible = !_visible;
                _nextRefreshAt = 0;
            }
            if (!_visible || Time.unscaledTimeAsDouble < _nextRefreshAt) return;
            _nextRefreshAt = Time.unscaledTimeAsDouble + 0.25d;
            _content.text = Describe(ConvaiCharacter.ActiveGroupConversation, ConvaiGroupConversation.Active);
            _textChanged = true;
        }

        private void OnGUI()
        {
            if (!_visible || Event.current.type != EventType.Repaint) return;

            _style ??= new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.UpperLeft,
                fontSize = 12,
                wordWrap = true,
                padding = new RectOffset(8, 8, 8, 8),
                normal = { textColor = Color.white }
            };
            if (_textChanged)
            {
                _height = _style.CalcHeight(_content, Width);
                _textChanged = false;
            }
            GUI.Box(new Rect(Margin, Margin, Width, _height), _content, _style);
        }

        private string Describe(GroupConversationSession session, ConvaiGroupConversation conversation)
        {
            _text.Clear();
            _text.Append("Group conversation (").Append(_toggleKey).Append(" hides)\n");
            if (session == null)
            {
                _text.Append(conversation == null
                    ? "No enabled Convai Group Conversation in the scene."
                    : "No session. Connect a multi-character room, or add the Group Conversation Simulator.");
                return _text.ToString();
            }

            ConversationStatePayload state = session.LastState;
            _text.Append("State: ").Append(state?.State ?? "none yet")
                .Append("    generation: ").Append(session.Generation);
            if (!session.IsStarted) _text.Append("    (client-ready not sent)");
            _text.Append("\nTopic: ")
                .Append(state?.Topic != null ? $"{state.Topic.Id}: {state.Topic.Text}" : "-")
                .Append("\nFloor: ").Append(state?.Floor != null ? NameOf(session, state.Floor.MembershipId) : "nobody");

            _text.Append("\nMissing events: ").Append(session.MissedEventCount)
                .Append("    late events: ").Append(session.LateEventCount);
            AppendHandoffs(session.Handoffs);
            _text.Append("\nBusy: ");
            if (state?.Busy == null || state.Busy.Count == 0) _text.Append('-');
            else
                for (int i = 0; i < state.Busy.Count; i++)
                    _text.Append(i > 0 ? ", " : "").Append(NameOf(session, state.Busy[i].MembershipId))
                        .Append(" (").Append(state.Busy[i].Description).Append(')');

            _text.Append("\nMuted: ");
            AppendNames(session, session.MutedMembershipIds);

            SpatialSnapshot snapshot = conversation != null ? conversation.LastSnapshot : null;
            _text.Append("\nLooking at: ")
                .Append(snapshot?.GazeMembershipId != null ? NameOf(session, snapshot.GazeMembershipId) : "nobody");
            if (snapshot != null)
                foreach (SpatialCharacter character in snapshot.Characters)
                    _text.Append("\n    ").Append(NameOf(session, character.MembershipId))
                        .Append($": player {character.DistanceToPlayerM:F1} m, group {character.DistanceToGroupM:F1} m, ")
                        .Append(character.InView ? "in view" : "out of view");

            _text.Append(session.ActivePressId != null ? "\nPress held. Last press dwell: " : "\nLast press dwell: ");
            if (session.LastPressDwell.Count == 0) _text.Append('-');
            for (int i = 0; i < session.LastPressDwell.Count; i++)
                _text.Append(i > 0 ? ", " : "").Append(NameOf(session, session.LastPressDwell[i].MembershipId))
                    .Append($" {session.LastPressDwell[i].Ratio:F2}");

            PlayerUtterancePayload utterance = session.LastPlayerUtterance;
            _text.Append("\nLast player utterance: ");
            if (utterance == null) return _text.Append('-').ToString();

            _text.Append(utterance.Mode).Append(" (").Append(utterance.Reason).Append("), queue: ");
            AppendNames(session, utterance.Queue);
            if (_showTranscript) _text.Append("\n    \"").Append(utterance.Transcript).Append('"');
            return _text.ToString();
        }

        private void AppendHandoffs(GroupConversationHandoffLog handoffs)
        {
            if (handoffs == null) return;

            GroupConversationHandoffLog.LatencyStats silence = handoffs.Silence;
            _text.Append("\nHandoffs: ").Append(silence.Count);
            if (silence.Count > 0)
                _text.Append($", silence median {silence.Median / 1000d:F2} s (p10 {silence.Percentile10 / 1000d:F2}, " +
                             $"p90 {silence.Percentile90 / 1000d:F2}), wait {handoffs.Wait.Median / 1000d:F2} s, " +
                             $"start {handoffs.Start.Median / 1000d:F2} s, " +
                             $"client {handoffs.Client.Median / 1000d:F2} s");
            if (handoffs.ExcludedCount > 0) _text.Append(", excluded ").Append(handoffs.ExcludedCount);
        }

        private void AppendNames(GroupConversationSession session, IEnumerable<string> membershipIds)
        {
            bool any = false;
            if (membershipIds != null)
                foreach (string membershipId in membershipIds)
                {
                    _text.Append(any ? ", " : "").Append(NameOf(session, membershipId));
                    any = true;
                }

            if (!any) _text.Append('-');
        }

        private static string NameOf(GroupConversationSession session, string membershipId)
        {
            if (!session.TryGetMember(membershipId, out GroupMember member) || member.Character == null)
                return membershipId;

            ConvaiCharacter character = member.Character;
            return string.IsNullOrWhiteSpace(character.CharacterName) ? character.name : character.CharacterName;
        }
    }
}
