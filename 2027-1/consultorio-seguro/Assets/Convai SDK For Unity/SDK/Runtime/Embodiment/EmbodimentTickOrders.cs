namespace Convai.Runtime.Embodiment
{
    /// <summary>
    ///     <see cref="Convai.Runtime.Embodiment.IEmbodimentTickable.TickOrder" /> of every built-in tickable,
    ///     in one place so the order within a phase can be read top to bottom.
    /// </summary>
    /// <remarks>
    ///     Producers sit before the modules that read them: locomotion feeds travel intent, which
    ///     Gaze reads; the gaze sensors and referential glances feed Gaze; speech energy feeds the
    ///     speech pulses and every module from Conversation Flow on. The gaze context bridge publishes what Gaze decided, so
    ///     it runs last. embodiment.md lists these values for customer tickables.
    /// </remarks>
    internal static class EmbodimentTickOrders
    {
        // Cognition --------------------------------------------------------
        public const int Locomotion = 10;
        public const int TravelIntent = 20;
        public const int PlayerAttention = 30;
        public const int JointAttention = 40;
        public const int ReferentialGlances = 50;
        public const int SpeechEnergy = 60;
        public const int SpeechPulses = 70;
        public const int ConversationFlow = 100;
        public const int Emotion = 300;
        public const int BodyLanguage = 400;
        public const int Gaze = 500;
        public const int GazeDynamicContext = 600;

        // Expression -------------------------------------------------------
        public const int BodyAnimation = 400;
    }
}
