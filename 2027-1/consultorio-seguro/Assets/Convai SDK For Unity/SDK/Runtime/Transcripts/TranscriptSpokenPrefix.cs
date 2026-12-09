namespace Convai.Runtime.Transcripts
{
    /// <summary>
    ///     Finds how much of a character reply's generated text its voice spoke.
    /// </summary>
    internal static class TranscriptSpokenPrefix
    {
        /// <summary>
        ///     Returns the start of <paramref name="generated" /> up to the last character of
        ///     <paramref name="spoken" />, matching the two with whitespace ignored on both sides. When they
        ///     differ, for example because the voice was given reworded text, returns <paramref name="spoken" />.
        /// </summary>
        internal static string Resolve(string generated, string spoken)
        {
            generated ??= string.Empty;
            spoken ??= string.Empty;

            int next = 0;
            int end = 0;
            foreach (char c in spoken)
            {
                if (char.IsWhiteSpace(c)) continue;
                while (next < generated.Length && char.IsWhiteSpace(generated[next])) next++;
                if (next == generated.Length || generated[next] != c) return spoken.Trim();
                end = ++next;
            }

            return generated.Substring(0, end);
        }
    }
}
