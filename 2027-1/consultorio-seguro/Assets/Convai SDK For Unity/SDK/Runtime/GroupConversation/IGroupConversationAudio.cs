namespace Convai.Runtime.GroupConversation
{
    /// <summary>Silences characters locally, so a press is quiet before the server hears of it (contract §2.3).</summary>
    internal interface IGroupConversationAudio
    {
        /// <summary>Fades the character's audio out within 100 ms, drops what is queued and stops its lip sync. Actions keep running.</summary>
        void Silence(string characterId);

        /// <summary>Lets the character's next audio play again.</summary>
        void Unsilence(string characterId);
    }
}
