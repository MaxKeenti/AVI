using System;
using System.Linq;
using Convai.Domain.Models;
using Convai.Runtime.Transcripts;
using NUnit.Framework;

namespace Convai.Tests.EditMode
{
    public class TranscriptSourceKindMappingTests
    {
        private static readonly TestCaseData[] SegmentSourceCases =
        {
            new(TranscriptSegmentSourceKind.Unknown, true, TranscriptEntrySource.Asr),
            new(TranscriptSegmentSourceKind.Unknown, false, TranscriptEntrySource.CharacterText),
            new(TranscriptSegmentSourceKind.PlayerAsr, true, TranscriptEntrySource.Asr),
            new(TranscriptSegmentSourceKind.PlayerProcessedFinal, true, TranscriptEntrySource.ProcessedVoice),
            new(TranscriptSegmentSourceKind.PlayerTypedText, true, TranscriptEntrySource.TypedInput),
            new(TranscriptSegmentSourceKind.BotOutput, false, TranscriptEntrySource.CharacterText),
            new(TranscriptSegmentSourceKind.BotLlmPreview, false, TranscriptEntrySource.CharacterText)
        };

        [TestCaseSource(nameof(SegmentSourceCases))]
        public void SegmentSource_MapsToTheEntrySource(
            TranscriptSegmentSourceKind sourceKind,
            bool isPlayer,
            TranscriptEntrySource expected)
        {
            Assert.AreEqual(expected, TranscriptModelMapper.MapEntrySource(sourceKind, isPlayer));
        }

        [Test]
        public void SegmentSourceCases_CoverEveryTranscriptSegmentSourceKind()
        {
            TranscriptSegmentSourceKind[] expected =
                (TranscriptSegmentSourceKind[])Enum.GetValues(typeof(TranscriptSegmentSourceKind));
            TranscriptSegmentSourceKind[] covered = SegmentSourceCases
                .Select(testCase => (TranscriptSegmentSourceKind)testCase.Arguments[0])
                .Distinct()
                .ToArray();

            CollectionAssert.AreEquivalent(expected, covered);
        }
    }
}
