using System.Collections.Generic;
using Convai.Domain.Embodiment.Semantics;
using Convai.Modules.Emotion.Profiles;
using UnityEditor;

namespace Convai.Modules.Emotion.Editor
{
    /// <summary>
    ///     Applies one of the four character types onto an existing
    ///     <see cref="ConvaiEmotionProfile" /> asset, and answers whether an asset already matches
    ///     one.
    /// </summary>
    /// <remarks>
    ///     Both operations go through <see cref="ConvaiEmotionProfile.ApplyPersonality" /> and
    ///     <see cref="ConvaiEmotionProfile.MatchesPersonality" />, which sit beside the fields and
    ///     read <see cref="EmotionPersonalityTable" />, the same table the public preset factory
    ///     builds from.
    /// </remarks>
    internal static class EmotionDemeanorTooling
    {
        /// <summary>
        ///     Writes <paramref name="characterType" />'s personality onto <paramref name="profile" />
        ///     as one undoable step, resolving per-emotion entries against the profile's own
        ///     vocabulary.
        /// </summary>
        internal static void Apply(ConvaiEmotionProfile profile, CharacterDemeanor characterType)
        {
            if (profile == null) return;

            Undo.RecordObject(profile, $"Apply {CharacterDemeanors.DisplayName(characterType)} Character Type");
            profile.ApplyPersonality(EmotionPersonalityTable.For(characterType), profile.Taxonomy);
            EditorUtility.SetDirty(profile);
            PrefabUtility.RecordPrefabInstancePropertyModifications(profile);
        }

        /// <summary>
        ///     Whether <paramref name="profile" />'s current values are <paramref name="type" />'s.
        /// </summary>
        internal static bool Matches(ConvaiEmotionProfile profile, CharacterDemeanor type) =>
            profile != null && profile.MatchesPersonality(EmotionPersonalityTable.For(type));

        /// <summary>
        ///     The character type <paramref name="profile" /> currently is, or <c>null</c> when an
        ///     author has tuned it away from all four.
        /// </summary>
        internal static CharacterDemeanor? Identify(ConvaiEmotionProfile profile)
        {
            if (profile == null) return null;

            IReadOnlyList<CharacterDemeanor> order = EmotionPersonalityTable.Order;
            for (int i = 0; i < order.Count; i++)
                if (Matches(profile, order[i]))
                    return order[i];

            return null;
        }
    }
}
