namespace Convai.Runtime.Protocol.Messages
{
    /// <summary>Outbound force-user-stopped-speaking message.</summary>
    internal sealed class RTVIForceUserStoppedSpeaking : RTVISendMessageBase
    {
        public RTVIForceUserStoppedSpeaking(string releaseId) : this()
        {
            if (string.IsNullOrWhiteSpace(releaseId)) throw new System.ArgumentException("Release ID is required.", nameof(releaseId));
            Id = releaseId;
        }

        public RTVIForceUserStoppedSpeaking()
        {
            Type = "force-user-stopped-speaking";
            Data = new EmptyData();
        }
    }
}
