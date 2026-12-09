using Convai.Domain.Embodiment.Semantics;
using Convai.Runtime.Behaviors;
using Convai.Runtime.DynamicContext;
using Convai.Runtime.NarrativeDesign;
using UnityEngine;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>
    ///     Configurable <see cref="IConvaiCharacterAgent" /> for tests that need a character without a scene.
    /// </summary>
    public class TestCharacterAgent : IConvaiCharacterAgent
    {
        public TestCharacterAgent(string characterId = "character-id", string characterName = "Test Character")
        {
            CharacterId = characterId;
            CharacterName = characterName;
        }

        public string CharacterId { get; set; }
        public string CharacterName { get; set; }
        public Color NameTagColor { get; set; } = Color.white;
        public bool EnableSessionResume { get; set; }
        public string InitialDynamicInfoText { get; set; } = string.Empty;
        public bool InitialDynamicInfoKeepInContext { get; set; }
        public IConvaiDynamicContext DynamicContext { get; set; } = new MockDynamicContext();
        public EmotionDetectionMode EmotionDetectionMode { get; set; } = EmotionDetectionMode.Off;
        public IConvaiNarrativeDesign NarrativeDesign { get; set; }

        public override string ToString() => CharacterName;
    }
}
