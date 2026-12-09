namespace Convai.Runtime.Configuration
{
    /// <summary>Selects the live character or an API-provided released character reference.</summary>
    public enum ConvaiCharacterVersionMode
    {
        /// <summary>Use the current/live reference; a bare character ID also works before discovery.</summary>
        Live = 0,

        /// <summary>Use the explicitly configured released version.</summary>
        Specific = 1
    }
}
