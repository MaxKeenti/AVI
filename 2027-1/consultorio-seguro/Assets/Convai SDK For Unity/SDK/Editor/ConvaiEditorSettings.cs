using UnityEngine;

namespace Convai.Editor
{
    /// <summary>
    ///     Editor-only settings for Convai SDK UI assets.
    ///     Stored in the package Resources folder as ConvaiEditorSettings.asset
    ///     and accessed via ConvaiEditorSettings.Instance in the Editor.
    /// </summary>
    public class ConvaiEditorSettings : ScriptableObject
    {
        private const string ResourcePath = "ConvaiEditorSettings";

        private static ConvaiEditorSettings _instance;

        [Header("Resources Images")] [SerializeField]
        private Texture2D _convaiIconTexture;

        /// <summary>
        ///     Gets the singleton instance of ConvaiEditorSettings.
        ///     Creates a new instance if one doesn't exist (Editor only).
        /// </summary>
        public static ConvaiEditorSettings Instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = Resources.Load<ConvaiEditorSettings>(ResourcePath);
                    if (_instance == null) _instance = CreateInstance<ConvaiEditorSettings>();
                }

                return _instance;
            }
        }

        /// <summary>Convai icon texture.</summary>
        public Texture2D ConvaiIconTexture => _convaiIconTexture;
    }
}
