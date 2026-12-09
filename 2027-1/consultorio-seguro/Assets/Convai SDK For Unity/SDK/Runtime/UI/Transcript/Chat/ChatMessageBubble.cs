using TMPro;
using UnityEngine;

namespace Convai.Runtime.UI.Transcript
{
    public class ChatMessageBubble : MonoBehaviour
    {
        [SerializeField] private TextMeshProUGUI senderUI;
        [SerializeField] private TextMeshProUGUI messageUI;
        private string _message;
        private Color? _defaultSenderColor;
        public bool IsCompleted { get; set; } = false;
        public void SetSender(string sender)
        {
            senderUI.richText = false;
            senderUI.text = sender;
        }
        public void SetSenderColor(Color nameTagColor)
        {
            _defaultSenderColor ??= senderUI.color;
            senderUI.color = nameTagColor;
        }

        /// <summary>Restores the sender colour the bubble had before <see cref="SetSenderColor" />.</summary>
        public void ResetSenderColor()
        {
            if (_defaultSenderColor.HasValue) senderUI.color = _defaultSenderColor.Value;
        }

        // Verbatim streamed deltas can end a bubble with trailing whitespace (a "\n" mid-reply). Trimmed only for
        // the label; _message keeps the untrimmed text so a later AppendMessage still joins on the original edge.
        // Transcript text is shown as plain text, so markup typed or generated in it is never interpreted.
        public void SetMessage(string message)
        {
            _message = message ?? string.Empty;
            messageUI.richText = false;
            messageUI.text = _message.Trim();
        }

        public void AppendMessage(string message) => SetMessage(_message + message);
        public void SetSenderUIActive(bool isActive) => senderUI.gameObject.SetActive(isActive);
        public void SetMessageUIActive(bool isActive) => messageUI.gameObject.SetActive(isActive);
    }
}
