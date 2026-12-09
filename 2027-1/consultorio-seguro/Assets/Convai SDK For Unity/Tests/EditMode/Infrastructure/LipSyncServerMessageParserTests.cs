using System;
using System.Text;
using Convai.Domain.Models.LipSync;
using Convai.Domain.Types;
using Convai.Runtime.Protocol.LipSync;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Infrastructure
{
    [TestFixture]
    public class LipSyncServerMessageParserTests
    {
        [Test]
        public void Parse_ChunkedNumericPayload_ParsesFrames()
        {
            ReadOnlyMemory<byte> packet = WrapServerMessage(@"
            {
                ""type"": ""chunked-neurosync-blendshapes"",
                ""blendshapes"": [
                    [0.1, 0.2],
                    [0.3, 0.4]
                ]
            }");
            LipSyncTransportOptions options = CreateOptions(LipSyncProfileId.ARKit, "arkit", "A", "B");

            LipSyncParseResult result = LipSyncServerMessageParser.Parse(packet, 60f, options);

            Assert.IsTrue(result.Parsed);
            Assert.IsTrue(result.Handled);
            Assert.AreEqual(LipSyncServerMessageParser.ChunkedPayloadType, result.PayloadType);
            Assert.AreEqual(string.Empty, result.DropReasonCode);
            Assert.IsNotNull(result.Chunk);
            Assert.AreEqual(2, result.Chunk.FrameCount);
            Assert.AreEqual(0.1f, result.Chunk.Frames[0][0], 0.0001f);
            Assert.AreEqual(0.4f, result.Chunk.Frames[1][1], 0.0001f);
        }

        [Test]
        public void Parse_InvalidJsonLipSyncCandidate_IsHandledAndDropped()
        {
            string malformed =
                "{\"type\":\"server-message\",\"data\":{\"type\":\"chunked-neurosync-blendshapes\",\"blendshapes\":[[0.1]}";
            ReadOnlyMemory<byte> payload = Encoding.UTF8.GetBytes(malformed);

            Assert.IsTrue(LipSyncMessageDetector.MayContainLipSyncServerMessage(payload.Span));

            LipSyncParseResult result = LipSyncServerMessageParser.Parse(
                payload, 60f, CreateOptions(LipSyncProfileId.ARKit, "arkit", "A"));

            Assert.IsFalse(result.Parsed);
            Assert.IsTrue(result.Handled);
            Assert.AreEqual("lipsync.parse.payload_invalid_json", result.DropReasonCode);
        }

        [Test]
        public void Parse_EmptyBlendshapeArray_ReturnsInvalidChunkDropReason()
        {
            ReadOnlyMemory<byte> packet = WrapServerMessage(@"
            {
                ""type"": ""chunked-neurosync-blendshapes"",
                ""blendshapes"": []
            }");

            LipSyncParseResult result = LipSyncServerMessageParser.Parse(
                packet, 60f, CreateOptions(LipSyncProfileId.ARKit, "arkit", "A"));

            Assert.IsFalse(result.Parsed);
            Assert.IsTrue(result.Handled);
            Assert.AreEqual("lipsync.parse.invalid_chunk_payload", result.DropReasonCode);
        }

        [Test]
        public void Parse_MixedChunkFrames_HoldsInvalidRowPositions()
        {
            ReadOnlyMemory<byte> packet = WrapServerMessage(@"
            {
                ""type"": ""chunked-neurosync-blendshapes"",
                ""blendshapes"": [
                    [0.1, 0.2],
                    [],
                    { ""A"": 0.5 },
                    [{ ""complex"": 1 }],
                    4,
                    [0.3, 0.4]
                ]
            }");
            LipSyncTransportOptions options = CreateOptions(LipSyncProfileId.ARKit, "arkit", "A", "B");

            LipSyncParseResult result = LipSyncServerMessageParser.Parse(packet, 60f, options);

            // Every element is one row position; an invalid row repeats the row before it.
            Assert.IsTrue(result.Parsed);
            Assert.IsTrue(result.Handled);
            Assert.AreEqual(LipSyncServerMessageParser.InvalidRowsHeldReason, result.DropReasonCode);
            Assert.AreEqual(6, result.Chunk.FrameCount);
            for (int i = 0; i < 5; i++)
                Assert.That(result.Chunk.Frames[i], Is.EqualTo(new[] { 0.1f, 0.2f }).Within(0.0001f));
            Assert.That(result.Chunk.Frames[5], Is.EqualTo(new[] { 0.3f, 0.4f }).Within(0.0001f));
        }

        [Test]
        public void Parse_InvalidRows_KeepLaterRowsAtTheirIndex()
        {
            ReadOnlyMemory<byte> packet = WrapServerMessage(@"
            {
                ""type"": ""chunked-neurosync-blendshapes"",
                ""response_id"": ""session:r1"",
                ""start_frame_index"": 120,
                ""blendshapes"": [
                    [0.1, 0.2],
                    [0.9, 1e39],
                    [0.5],
                    [0.3, 0.4],
                    [0.7, null],
                    [0.6, 0.8, 0.9],
                    [0.6, 0.8]
                ]
            }");

            LipSyncParseResult result = LipSyncServerMessageParser.Parse(
                packet, 60f, CreateOptions(LipSyncProfileId.ARKit, "arkit", "A", "B"));

            // Non-finite, short, null-valued and long rows were compacted away before, which moved
            // [0.6, 0.8] from index 126 to 122.
            Assert.IsTrue(result.Parsed);
            Assert.AreEqual(LipSyncServerMessageParser.InvalidRowsHeldReason, result.DropReasonCode);
            Assert.AreEqual(120, result.Chunk.StartFrameIndex);
            Assert.AreEqual(7, result.Chunk.FrameCount);
            Assert.That(result.Chunk.Frames[1], Is.EqualTo(new[] { 0.1f, 0.2f }).Within(0.0001f));
            Assert.That(result.Chunk.Frames[2], Is.EqualTo(new[] { 0.1f, 0.2f }).Within(0.0001f));
            Assert.That(result.Chunk.Frames[3], Is.EqualTo(new[] { 0.3f, 0.4f }).Within(0.0001f));
            Assert.That(result.Chunk.Frames[4], Is.EqualTo(new[] { 0.3f, 0.4f }).Within(0.0001f));
            Assert.That(result.Chunk.Frames[5], Is.EqualTo(new[] { 0.3f, 0.4f }).Within(0.0001f));
            Assert.That(result.Chunk.Frames[6], Is.EqualTo(new[] { 0.6f, 0.8f }).Within(0.0001f));
        }

        [Test]
        public void Parse_LeadingInvalidRow_HoldsTheFirstValidRow()
        {
            ReadOnlyMemory<byte> packet = WrapServerMessage(@"
            {
                ""type"": ""chunked-neurosync-blendshapes"",
                ""blendshapes"": [ [], [0.3, 0.4] ]
            }");

            LipSyncParseResult result = LipSyncServerMessageParser.Parse(
                packet, 60f, CreateOptions(LipSyncProfileId.ARKit, "arkit", "A", "B"));

            Assert.IsTrue(result.Parsed);
            Assert.AreEqual(LipSyncServerMessageParser.InvalidRowsHeldReason, result.DropReasonCode);
            Assert.AreEqual(2, result.Chunk.FrameCount);
            Assert.That(result.Chunk.Frames[0], Is.EqualTo(new[] { 0.3f, 0.4f }).Within(0.0001f));
        }

        // core-service serializes frames with Python's json.dumps, which writes non-finite floats
        // as these bare literals.
        [TestCase("NaN")]
        [TestCase("Infinity")]
        [TestCase("-Infinity")]
        public void Parse_NonFiniteLiteralInRow_HoldsTheRowAndKeepsTheOthers(string literal)
        {
            ReadOnlyMemory<byte> packet = WrapServerMessage(
                "{\"type\":\"chunked-neurosync-blendshapes\",\"start_frame_index\":40,\"blendshapes\":" +
                "[[0.1, 0.2], [0.9, " + literal + "], [0.3, 0.4]]}");

            LipSyncParseResult result = LipSyncServerMessageParser.Parse(
                packet, 60f, CreateOptions(LipSyncProfileId.ARKit, "arkit", "A", "B"));

            Assert.IsTrue(result.Parsed);
            Assert.IsTrue(result.Handled);
            Assert.AreEqual(LipSyncServerMessageParser.InvalidRowsHeldReason, result.DropReasonCode);
            Assert.AreEqual(40, result.Chunk.StartFrameIndex);
            Assert.AreEqual(3, result.Chunk.FrameCount);
            Assert.That(result.Chunk.Frames[0], Is.EqualTo(new[] { 0.1f, 0.2f }).Within(0.0001f));
            Assert.That(result.Chunk.Frames[1], Is.EqualTo(new[] { 0.1f, 0.2f }).Within(0.0001f));
            Assert.That(result.Chunk.Frames[2], Is.EqualTo(new[] { 0.3f, 0.4f }).Within(0.0001f));
        }

        [Test]
        public void Parse_NaNInFirstRow_HoldsTheFirstValidRow()
        {
            ReadOnlyMemory<byte> packet = WrapServerMessage(@"
            {
                ""type"": ""chunked-neurosync-blendshapes"",
                ""blendshapes"": [ [NaN, 0.2], [0.3, 0.4] ]
            }");

            LipSyncParseResult result = LipSyncServerMessageParser.Parse(
                packet, 60f, CreateOptions(LipSyncProfileId.ARKit, "arkit", "A", "B"));

            Assert.IsTrue(result.Parsed);
            Assert.AreEqual(LipSyncServerMessageParser.InvalidRowsHeldReason, result.DropReasonCode);
            Assert.AreEqual(2, result.Chunk.FrameCount);
            Assert.That(result.Chunk.Frames[0], Is.EqualTo(new[] { 0.3f, 0.4f }).Within(0.0001f));
            Assert.That(result.Chunk.Frames[1], Is.EqualTo(new[] { 0.3f, 0.4f }).Within(0.0001f));
        }

        [TestCase("start_frame_index")]
        [TestCase("sequence")]
        [TestCase("fps")]
        public void Parse_NaNInMetadataField_FailsTheMessage(string field)
        {
            ReadOnlyMemory<byte> packet = WrapServerMessage(
                "{\"type\":\"chunked-neurosync-blendshapes\",\"" + field + "\":NaN," +
                "\"blendshapes\":[[0.1, 0.2]]}");

            LipSyncParseResult result = LipSyncServerMessageParser.Parse(
                packet, 60f, CreateOptions(LipSyncProfileId.ARKit, "arkit", "A", "B"));

            Assert.IsFalse(result.Parsed);
            Assert.IsTrue(result.Handled);
            Assert.IsNull(result.Chunk);
            Assert.AreEqual("lipsync.parse.payload_invalid_json", result.DropReasonCode);
        }

        [Test]
        public void Parse_ChunkOfAnotherLayout_DropsWithWidthMismatch()
        {
            // core-service sends every row of a tick at one width, so a mismatch is the whole
            // stream in another layout: drop it rather than map 3 values onto 2 channels.
            ReadOnlyMemory<byte> packet = WrapServerMessage(@"
            {
                ""type"": ""chunked-neurosync-blendshapes"",
                ""start_frame_index"": 0,
                ""blendshapes"": [ [0.1, 0.2, 0.3], [0.4, 0.5, 0.6] ]
            }");

            LipSyncParseResult result = LipSyncServerMessageParser.Parse(
                packet, 60f, CreateOptions(LipSyncProfileId.ARKit, "arkit", "A", "B"));

            Assert.IsFalse(result.Parsed);
            Assert.IsTrue(result.Handled);
            Assert.IsNull(result.Chunk);
            Assert.AreEqual(LipSyncServerMessageParser.RowWidthMismatchReason, result.DropReasonCode);
        }

        [Test]
        public void Parse_NonLipSyncServerMessage_ReturnsUnhandled()
        {
            ReadOnlyMemory<byte> packet = WrapServerMessage(@"
            {
                ""type"": ""bot-emotion"",
                ""emotion"": ""happy"",
                ""scale"": 50
            }");

            LipSyncParseResult result = LipSyncServerMessageParser.Parse(
                packet, 60f, CreateOptions(LipSyncProfileId.ARKit, "arkit", "A"));

            Assert.IsFalse(result.Parsed);
            Assert.IsFalse(result.Handled);
            Assert.AreEqual(string.Empty, result.PayloadType);
            Assert.IsNull(result.Chunk);
            Assert.AreEqual(string.Empty, result.DropReasonCode);
        }

        [Test]
        public void Parse_RosterAttributionDataInsidePayload_IsSkipped()
        {
            // Roster rooms add a nested data object with speaker attribution to every payload.
            ReadOnlyMemory<byte> packet = WrapServerMessage(@"
            {
                ""type"": ""chunked-neurosync-blendshapes"",
                ""blendshapes"": [
                    [0.1, 0.2],
                    [0.3, 0.4]
                ],
                ""data"": {
                    ""membership_id"": ""m1"",
                    ""character_id"": ""c1"",
                    ""is_initial"": true
                }
            }");

            LipSyncParseResult result = LipSyncServerMessageParser.Parse(
                packet, 60f, CreateOptions(LipSyncProfileId.ARKit, "arkit", "A", "B"));

            Assert.IsTrue(result.Parsed);
            Assert.AreEqual(string.Empty, result.DropReasonCode);
            Assert.AreEqual(2, result.Chunk.FrameCount);
            Assert.AreEqual(0.4f, result.Chunk.Frames[1][1], 0.0001f);
        }

        [Test]
        public void Parse_SingleFramePayloadType_IsNotHandled()
        {
            // core-service sends single frames only when chunking is off, which the SDK never asks for.
            ReadOnlyMemory<byte> packet = WrapServerMessage(
                "{\"type\":\"neurosync-blendshapes\",\"blendshapes\":[0.7, 0.2]}");

            Assert.IsFalse(LipSyncMessageDetector.MayContainLipSyncServerMessage(packet.Span));

            LipSyncParseResult result = LipSyncServerMessageParser.Parse(
                packet, 60f, CreateOptions(LipSyncProfileId.ARKit, "arkit", "A", "B"));

            Assert.IsFalse(result.Parsed);
            Assert.IsFalse(result.Handled);
            Assert.IsNull(result.Chunk);
        }

        [Test]
        public void Parse_IncludesSequenceAndSourceTimestampMetadata_WhenProvided()
        {
            ReadOnlyMemory<byte> packet = WrapServerMessage(@"
            {
                ""type"": ""chunked-neurosync-blendshapes"",
                ""sequence"": 17,
                ""timestamp"": 123.456,
                ""blendshapes"": [
                    [0.1, 0.2]
                ]
            }");

            LipSyncParseResult result = LipSyncServerMessageParser.Parse(
                packet, 60f, CreateOptions(LipSyncProfileId.ARKit, "arkit", "A", "B"));

            Assert.IsTrue(result.Parsed);
            Assert.IsTrue(result.Handled);
            Assert.AreEqual(string.Empty, result.DropReasonCode);
            Assert.IsNotNull(result.Chunk);
            Assert.AreEqual(17, result.Chunk.Owner.Sequence);
        }

        [Test]
        public void Parse_AheadChunkMetadata_PopulatesTimelineFieldsAndFrameRate()
        {
            ReadOnlyMemory<byte> packet = WrapServerMessage(@"
            {
                ""type"": ""chunked-neurosync-blendshapes"",
                ""response_id"": ""session:r4"",
                ""neurosync_turn_id"": 4,
                ""epoch"": 2,
                ""sequence"": 17,
                ""fps"": 72,
                ""start_frame_index"": 120,
                ""blendshapes"": [
                    [0.1, 0.2],
                    [0.3, 0.4]
                ]
            }");

            LipSyncParseResult result = LipSyncServerMessageParser.Parse(
                packet, 60f, CreateOptions(LipSyncProfileId.ARKit, "arkit", "A", "B"));

            Assert.IsTrue(result.Parsed);
            Assert.IsTrue(result.Handled);
            Assert.AreEqual(string.Empty, result.DropReasonCode);
            Assert.AreEqual("session:r4", result.Chunk.Owner.ResponseId);
            Assert.AreEqual(4, result.Chunk.Owner.TurnId);
            Assert.AreEqual(2, result.Chunk.Owner.Epoch);
            Assert.AreEqual(17, result.Chunk.Owner.Sequence);
            Assert.AreEqual(72f, result.Chunk.FrameRate);
            Assert.AreEqual(120, result.Chunk.StartFrameIndex);
            Assert.IsTrue(result.Chunk.Owner.HasIdentity);
            Assert.IsTrue(result.Chunk.HasTimelineMetadata);
        }

        [Test]
        public void Parse_NegativeStartFrameIndex_DoesNotMarkTimelineMetadata()
        {
            ReadOnlyMemory<byte> packet = WrapServerMessage(@"
            {
                ""type"": ""chunked-neurosync-blendshapes"",
                ""response_id"": ""session:r4"",
                ""start_frame_index"": -1,
                ""blendshapes"": [
                    [0.1, 0.2]
                ]
            }");

            LipSyncParseResult result = LipSyncServerMessageParser.Parse(
                packet, 60f, CreateOptions(LipSyncProfileId.ARKit, "arkit", "A", "B"));

            Assert.IsTrue(result.Parsed);
            Assert.IsTrue(result.Chunk.Owner.HasIdentity);
            Assert.IsFalse(result.Chunk.HasTimelineMetadata);
        }

        private static ReadOnlyMemory<byte> WrapServerMessage(string payloadObjectJson)
        {
            string envelope = "{\"type\":\"server-message\",\"data\":" + payloadObjectJson + "}";
            return Encoding.UTF8.GetBytes(envelope);
        }

        private static LipSyncTransportOptions CreateOptions(
            LipSyncProfileId profileId,
            string format,
            params string[] sourceNames)
        {
            return new LipSyncTransportOptions(
                true,
                "neurosync",
                profileId,
                format,
                sourceNames,
                60,
                LipSyncTransportOptions.DefaultFramesBufferDuration);
        }
    }
}
