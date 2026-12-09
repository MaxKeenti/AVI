using Convai.Domain.Embodiment.Interfaces;

namespace Convai.Modules.BodyAnimation.Data
{
    /// <summary>The body animation feature that plays actions tagged with a <see cref="GestureCueKind" />.</summary>
    internal enum GestureCueCategory
    {
        None = 0,

        /// <summary><see cref="GestureCueKind.Beat" /> and <see cref="GestureCueKind.Emphatic" />: speech-rhythm beat gestures.</summary>
        Beat = 1,

        /// <summary>
        ///     <see cref="GestureCueKind.PalmToPlayer" />, <see cref="GestureCueKind.HandToChest" />,
        ///     <see cref="GestureCueKind.IndicateObject" /> and <see cref="GestureCueKind.Enumerate" />:
        ///     referential gestures.
        /// </summary>
        Referential = 2,

        /// <summary>
        ///     <see cref="GestureCueKind.Affirmative" />, <see cref="GestureCueKind.Negative" />,
        ///     <see cref="GestureCueKind.Greeting" /> and <see cref="GestureCueKind.Uncertain" />:
        ///     semantic cues played through <see cref="IConversationalGesturePerformer" />.
        /// </summary>
        Semantic = 3
    }

    internal static class GestureCueCategories
    {
        internal static GestureCueCategory Of(GestureCueKind cue) => cue switch
        {
            GestureCueKind.Beat or GestureCueKind.Emphatic => GestureCueCategory.Beat,
            GestureCueKind.PalmToPlayer or GestureCueKind.HandToChest or
                GestureCueKind.IndicateObject or GestureCueKind.Enumerate => GestureCueCategory.Referential,
            GestureCueKind.Affirmative or GestureCueKind.Negative or
                GestureCueKind.Greeting or GestureCueKind.Uncertain => GestureCueCategory.Semantic,
            _ => GestureCueCategory.None
        };
    }
}
