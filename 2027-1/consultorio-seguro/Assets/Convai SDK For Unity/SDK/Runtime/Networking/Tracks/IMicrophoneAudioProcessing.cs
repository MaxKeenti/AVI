namespace Convai.Runtime.Networking.Tracks
{
    /// <summary>
    /// Optional native microphone controls and live capabilities. Configure before source creation.
    /// Existing implementations of IMicrophoneSource need not implement this interface.
    /// </summary>
    public interface IMicrophoneAudioProcessing
    {
        bool EnableNoiseSuppression { get; set; }
        bool EnableAutomaticGainControl { get; set; }
        /// <summary>Whether any processing stage was configured.</summary>
        bool AudioProcessingEnabled { get; }
        /// <summary>Whether processing succeeded for the current capture format.</summary>
        bool IsAudioProcessingAvailable { get; }
        /// <summary>Whether a fresh speaker reference and AEC warm-up are ready.</summary>
        bool IsAcousticEchoCancellationActive { get; }
        /// <summary>Whether the actual native capture format supports direct sender completion.</summary>
        bool SupportsCaptureDrain { get; }
        /// <summary>Cached main-thread playback state used when the speaker reference is unavailable.</summary>
        void SetSpeakerPlaybackActive(bool active);
    }
}
