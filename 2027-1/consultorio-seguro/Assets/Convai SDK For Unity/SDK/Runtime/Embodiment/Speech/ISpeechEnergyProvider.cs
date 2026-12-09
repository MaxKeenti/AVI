namespace Convai.Runtime.Embodiment.Speech
{
    /// <summary>
    ///     Source of normalized speech energy for embodiment modules.
    /// </summary>
    internal interface ISpeechEnergyProvider
    {
        float Current { get; }

        /// <summary>
        ///     False while the energy says nothing about the voice, for example while the voice is muted.
        ///     Consumers then treat the provider as missing rather than reading silence.
        /// </summary>
        bool IsAvailable { get; }

        void Sample(float deltaTime);
    }
}
