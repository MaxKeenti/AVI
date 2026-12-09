using UnityEngine;

namespace Convai.Editor.ConfigurationWindow.Content
{
    /// <summary>
    ///     Localizable/editor-managed copy for the configuration window dashboard.
    /// </summary>
    public sealed class ConvaiConfigurationContent : ScriptableObject
    {
        private const string ResourcePath = "ConvaiConfigurationContent";

        private static ConvaiConfigurationContent _instance;

        [Header("Welcome")] [SerializeField] private string _welcomeHeader = "Convai SDK for Unity";

        [SerializeField] private string _welcomeSubheader = "Setup health and quick start";

        [Header("Contact")] [SerializeField] private string _contactHeader = "Need Help?";

        [SerializeField] private string _contactSubheader = "Support and Community Resources";

        /// <summary>Gets the singleton content asset instance.</summary>
        public static ConvaiConfigurationContent Instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = Resources.Load<ConvaiConfigurationContent>(ResourcePath);
                    if (_instance == null) _instance = CreateInstance<ConvaiConfigurationContent>();
                }

                return _instance;
            }
        }

        /// <summary>Welcome card header text.</summary>
        public string WelcomeHeader => _welcomeHeader;

        /// <summary>Welcome card subheader text.</summary>
        public string WelcomeSubheader => _welcomeSubheader;

        /// <summary>Contact header text.</summary>
        public string ContactHeader => _contactHeader;

        /// <summary>Contact subheader text.</summary>
        public string ContactSubheader => _contactSubheader;
    }
}
