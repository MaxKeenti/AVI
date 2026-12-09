using Convai.Domain.Embodiment.Readings;
using Convai.Domain.Embodiment.Semantics;

namespace Convai.Tests.EditMode.Fixtures
{
    /// <summary>Builds <see cref="EmotionStateFrame" /> inputs for unit tests.</summary>
    internal static class EmotionFrames
    {
        // Each built frame gets a fresh version, the way a live source republishes, so
        // consumers that cache by version see every built frame as new content.
        private static int _version;

        /// <summary>A frame with a dominant emotion and no score table.</summary>
        internal static EmotionStateFrame Dominant(string label, float score, float holdSeconds = 0f) =>
            new(++_version, label, score, null, null, null, EmotionReading.NeutralLabel, 0f,
                EmotionDimensions.Neutral, holdSeconds);

        /// <summary>
        /// A frame whose dominant emotion is the highest of <paramref name="scores" />. Each label
        /// carries its built-in taxonomy dimensions, as the emotion controller publishes them.
        /// </summary>
        internal static EmotionStateFrame Scored(params (string label, float score)[] scores)
        {
            var dimensions = new EmotionDimensions[scores.Length];
            for (int i = 0; i < scores.Length; i++)
                dimensions[i] = EmotionDimensionDefaults.Resolve(scores[i].label);
            return Scored(dimensions, scores);
        }

        /// <summary>A scored frame with explicit per-label dimensions, index-for-index with <paramref name="scores" />.</summary>
        internal static EmotionStateFrame Scored(EmotionDimensions[] dimensions, params (string label, float score)[] scores)
        {
            var labels = new string[scores.Length];
            var values = new float[scores.Length];
            string dominant = EmotionReading.NeutralLabel;
            float best = 0f;
            for (int i = 0; i < scores.Length; i++)
            {
                labels[i] = scores[i].label;
                values[i] = scores[i].score;
                if (scores[i].score > best)
                {
                    best = scores[i].score;
                    dominant = scores[i].label;
                }
            }

            return new EmotionStateFrame(++_version, dominant, best, labels, values, dimensions,
                EmotionReading.NeutralLabel, 0f, EmotionDimensions.Neutral, 0f);
        }
    }
}
