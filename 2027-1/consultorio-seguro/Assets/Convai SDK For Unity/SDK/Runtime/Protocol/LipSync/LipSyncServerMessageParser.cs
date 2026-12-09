using System;
using System.Buffers.Text;
using System.Text;
using Convai.Domain.Models.LipSync;
using Convai.Domain.Types;

namespace Convai.Runtime.Protocol.LipSync
{
    internal static class LipSyncServerMessageParser
    {
        internal const string ChunkedPayloadType = "chunked-neurosync-blendshapes";

        /// <summary>
        ///     A numeric row's width differs from the profile's channel count. core-service decodes
        ///     each NeuroSync tick as one rows x cols matrix and sends no format on chunks, so a
        ///     wrong width means the whole stream uses another channel layout; mapping it by
        ///     position would drive the wrong blendshapes.
        /// </summary>
        internal const string RowWidthMismatchReason = "lipsync.parse.row_width_mismatch";

        /// <summary>
        ///     Some rows of an accepted chunk were invalid. Each keeps its index and repeats the
        ///     nearest valid row, so later frames stay at their start_frame_index position.
        /// </summary>
        internal const string InvalidRowsHeldReason = "lipsync.parse.invalid_rows_held";

        private const string ServerMessageType = "server-message";

        /// <summary>Matches core-service's default chunk_size, so a normal chunk needs no resize.</summary>
        private const int InitialChunkCapacity = 10;

        [ThreadStatic] private static LipSyncParseContext s_parseContext;

        private static LipSyncParseContext GetParseContext() => s_parseContext ??= new LipSyncParseContext();

        private static bool TryParse(
            ReadOnlyMemory<byte> payloadBytes,
            float frameRate,
            in LipSyncTransportOptions options,
            out bool handled,
            out string payloadType,
            out LipSyncPackedChunk chunk,
            out string dropReasonCode)
        {
            handled = false;
            payloadType = string.Empty;
            chunk = null;
            dropReasonCode = string.Empty;

            if (payloadBytes.IsEmpty)
            {
                dropReasonCode = "lipsync.parse.payload_null";
                return false;
            }

            LipSyncParseContext parseContext = GetParseContext();

            if (!TryParseEnvelope(
                    payloadBytes.Span,
                    options.SourceBlendshapeNames?.Count ?? 0,
                    parseContext,
                    out bool isServerMessage,
                    out bool hasPayloadObject,
                    out ParsedPayload payload))
            {
                handled = true;
                dropReasonCode = "lipsync.parse.payload_invalid_json";
                return false;
            }

            if (!isServerMessage) return false;

            if (!hasPayloadObject)
            {
                handled = true;
                dropReasonCode = "lipsync.parse.payload_invalid_json";
                return false;
            }

            if (!payload.IsChunked) return false;

            payloadType = ChunkedPayloadType;
            handled = true;

            if (!options.IsValid)
            {
                dropReasonCode = "lipsync.parse.transport_options_invalid";
                return false;
            }

            if (!payload.HasBlendshapes)
            {
                dropReasonCode = "lipsync.parse.missing_blendshapes";
                return false;
            }

            int channelCount = options.SourceBlendshapeNames?.Count ?? 0;
            if (channelCount <= 0)
            {
                dropReasonCode = "lipsync.parse.transport_options_invalid";
                return false;
            }

            if (!payload.ChunkValid)
            {
                dropReasonCode = payload.RowWidthMismatch
                    ? RowWidthMismatchReason
                    : "lipsync.parse.invalid_chunk_payload";
                return false;
            }

            float[][] frames = payload.ChunkFrames;
            if (payload.InvalidRowCount > 0) dropReasonCode = InvalidRowsHeldReason;

            chunk = new LipSyncPackedChunk(
                options.ProfileId,
                payload.Fps > 0f ? payload.Fps : frameRate,
                options.SourceBlendshapeNames,
                frames,
                new LipSyncResponseOwner(payload.ResponseId, payload.NeuroSyncTurnId, payload.Epoch, payload.Sequence),
                payload.StartFrameIndex);

            if (!chunk.IsValid) dropReasonCode = "lipsync.parse.invalid_chunk_payload";

            return chunk.IsValid;
        }

        public static LipSyncParseResult Parse(
            ReadOnlyMemory<byte> payloadBytes,
            float frameRate,
            in LipSyncTransportOptions options)
        {
            bool parsed = TryParse(
                payloadBytes,
                frameRate,
                in options,
                out bool handled,
                out string payloadType,
                out LipSyncPackedChunk chunk,
                out string dropReasonCode);

            return new LipSyncParseResult(
                handled,
                parsed,
                payloadType,
                chunk,
                dropReasonCode);
        }

        private static bool TryParseEnvelope(
            ReadOnlySpan<byte> json,
            int channelCount,
            LipSyncParseContext parseContext,
            out bool isServerMessage,
            out bool hasPayloadObject,
            out ParsedPayload payload)
        {
            isServerMessage = false;
            hasPayloadObject = false;
            payload = default;

            JsonByteReader reader = new(json);
            if (!reader.TryConsume((byte)'{')) return false;

            while (true)
            {
                if (reader.TryConsume((byte)'}')) return true;

                if (!reader.TryReadStringToken(out ReadOnlySpan<byte> propertyName)) return false;

                if (!reader.TryConsume((byte)':')) return false;

                if (Utf8EqualsAscii(propertyName, "type"))
                {
                    if (!TryConsumeStringValue(ref reader, out bool isString, out ReadOnlySpan<byte> value))
                        return false;

                    isServerMessage = isString && Utf8EqualsAscii(value, ServerMessageType);
                }
                else if (Utf8EqualsAscii(propertyName, "data"))
                {
                    if (!reader.TryConsume((byte)'{'))
                    {
                        hasPayloadObject = false;
                        if (!reader.TrySkipValue()) return false;
                    }
                    else
                    {
                        if (!TryParsePayloadObject(
                                ref reader,
                                channelCount,
                                parseContext,
                                out ParsedPayload parsedPayload))
                            return false;

                        payload = parsedPayload;
                        hasPayloadObject = true;
                    }
                }
                else
                {
                    if (!reader.TrySkipValue()) return false;
                }

                if (reader.TryConsume((byte)',')) continue;

                if (reader.TryConsume((byte)'}')) return true;

                return false;
            }
        }

        /// <summary>
        ///     Reads the core-service payload object. Unknown keys are skipped, including the nested
        ///     'data' object that roster rooms add for speaker attribution.
        /// </summary>
        private static bool TryParsePayloadObject(
            ref JsonByteReader reader,
            int channelCount,
            LipSyncParseContext parseContext,
            out ParsedPayload payload)
        {
            payload = default;

            while (true)
            {
                if (reader.TryConsume((byte)'}')) return true;

                if (!reader.TryReadStringToken(out ReadOnlySpan<byte> propertyName)) return false;

                if (!reader.TryConsume((byte)':')) return false;

                if (Utf8EqualsAscii(propertyName, "type"))
                {
                    if (!TryConsumeStringValue(ref reader, out bool isString, out ReadOnlySpan<byte> value))
                        return false;

                    payload.IsChunked = isString && Utf8EqualsAscii(value, ChunkedPayloadType);
                }
                else if (Utf8EqualsAscii(propertyName, "blendshapes"))
                {
                    payload.HasBlendshapes = true;
                    if (reader.TryConsume((byte)'['))
                    {
                        if (!TryParseBlendshapesArray(
                                ref reader,
                                channelCount,
                                parseContext,
                                out payload.ChunkValid,
                                out payload.ChunkFrames,
                                out payload.InvalidRowCount,
                                out payload.RowWidthMismatch))
                            return false;
                    }
                    else if (!reader.TrySkipValue()) return false;
                }
                else if (Utf8EqualsAscii(propertyName, "response_id"))
                {
                    if (!TryConsumeStringValue(ref reader, out bool isString, out ReadOnlySpan<byte> value))
                        return false;

                    payload.ResponseId = isString ? Encoding.UTF8.GetString(value) : string.Empty;
                }
                else if (Utf8EqualsAscii(propertyName, "neurosync_turn_id"))
                {
                    if (!TryConsumeValueAsInt(ref reader, out bool parsedInt, out int value)) return false;
                    if (parsedInt) payload.NeuroSyncTurnId = value;
                }
                else if (Utf8EqualsAscii(propertyName, "epoch"))
                {
                    if (!TryConsumeValueAsInt(ref reader, out bool parsedInt, out int value)) return false;
                    if (parsedInt) payload.Epoch = value;
                }
                else if (Utf8EqualsAscii(propertyName, "sequence"))
                {
                    if (!TryConsumeValueAsInt(ref reader, out bool parsedInt, out int value)) return false;
                    if (parsedInt) payload.Sequence = value;
                }
                else if (Utf8EqualsAscii(propertyName, "start_frame_index"))
                {
                    if (!TryConsumeValueAsInt(ref reader, out bool parsedInt, out int value)) return false;
                    if (parsedInt && value >= 0) payload.StartFrameIndex = value;
                }
                else if (Utf8EqualsAscii(propertyName, "fps"))
                {
                    if (!TryConsumeValueAsFloat(ref reader, out bool parsedFloat, out float value)) return false;
                    if (parsedFloat && value > 0f) payload.Fps = value;
                }
                else
                {
                    if (!reader.TrySkipValue()) return false;
                }

                if (reader.TryConsume((byte)',')) continue;

                if (reader.TryConsume((byte)'}')) return true;

                return false;
            }
        }

        /// <summary>
        ///     Parses the blendshapes array; every element is one row position. Invalid rows (wrong
        ///     width, non-numeric or non-finite values, nested values, objects, scalars) keep their
        ///     position and repeat the nearest valid row, so later rows keep their start_frame_index
        ///     offset.
        /// </summary>
        private static bool TryParseBlendshapesArray(
            ref JsonByteReader reader,
            int channelCount,
            LipSyncParseContext parseContext,
            out bool chunkValid,
            out float[][] chunkFrames,
            out int invalidRowCount,
            out bool rowWidthMismatch)
        {
            chunkValid = false;
            chunkFrames = null;
            invalidRowCount = 0;
            rowWidthMismatch = false;

            float[][] parsedChunkFrames = null;
            int parsedChunkFrameCount = 0;

            while (true)
            {
                if (reader.TryConsume((byte)']')) break;

                float[] row = null;
                if (reader.TryConsume((byte)'['))
                {
                    if (!TryParseNumericFrameArray(
                            ref reader,
                            channelCount,
                            parseContext,
                            out row,
                            out bool widthMismatch))
                        return false;

                    rowWidthMismatch |= widthMismatch;
                }
                else if (!reader.TrySkipValue()) return false;

                AppendChunkFrame(ref parsedChunkFrames, ref parsedChunkFrameCount, row, parseContext);

                if (reader.TryConsume((byte)',')) continue;

                if (reader.TryConsume((byte)']')) break;

                return false;
            }

            invalidRowCount = HoldNearestValidRow(parsedChunkFrames, parsedChunkFrameCount);
            chunkValid = parsedChunkFrameCount > invalidRowCount;
            if (chunkValid)
            {
                chunkFrames = new float[parsedChunkFrameCount][];
                Array.Copy(parsedChunkFrames, 0, chunkFrames, 0, parsedChunkFrameCount);
            }

            if (parsedChunkFrames != null && parsedChunkFrameCount > 0)
                Array.Clear(parsedChunkFrames, 0, parsedChunkFrameCount);

            return true;
        }

        /// <summary>
        ///     Fills each null row with the previous valid row, or the next one for leading rows.
        ///     Returns how many rows were filled; all of them when no row is valid.
        /// </summary>
        private static int HoldNearestValidRow(float[][] rows, int count)
        {
            int invalid = 0;
            float[] previous = null;
            int firstValid = -1;
            for (int i = 0; i < count; i++)
            {
                if (rows[i] == null)
                {
                    invalid++;
                    rows[i] = previous;
                }
                else if (previous == null)
                {
                    firstValid = i;
                    previous = rows[i];
                }
                else
                {
                    previous = rows[i];
                }
            }

            for (int i = 0; i < firstValid; i++) rows[i] = rows[firstValid];
            return invalid;
        }

        /// <summary>
        ///     Parses one numeric row. The row is valid only with exactly one finite number per
        ///     channel; <paramref name="widthMismatch" /> reports a flat row of another width.
        /// </summary>
        private static bool TryParseNumericFrameArray(
            ref JsonByteReader reader,
            int channelCount,
            LipSyncParseContext parseContext,
            out float[] values,
            out bool widthMismatch)
        {
            values = null;
            widthMismatch = false;
            float[] frameBuffer = parseContext.RentFrameBuffer(Math.Max(channelCount, 0));
            int valueCount = 0;
            bool hasComplexChildren = false;
            bool allValuesValid = true;

            while (true)
            {
                if (reader.TryConsume((byte)']')) break;

                if (reader.TryConsume((byte)'['))
                {
                    hasComplexChildren = true;
                    if (!reader.TrySkipStartedArray()) return false;
                }
                else if (reader.TryConsume((byte)'{'))
                {
                    hasComplexChildren = true;
                    if (!reader.TrySkipStartedObject()) return false;
                }
                else
                {
                    if (!TryConsumeBlendshapeValue(ref reader, out bool parsedFloat, out float value)) return false;

                    if (valueCount < channelCount) frameBuffer[valueCount] = value;
                    allValuesValid &= parsedFloat && IsFinite(value);
                    valueCount++;
                }

                if (reader.TryConsume((byte)',')) continue;

                if (reader.TryConsume((byte)']')) break;

                return false;
            }

            if (hasComplexChildren || valueCount == 0) return true;

            widthMismatch = valueCount != channelCount;
            if (!widthMismatch && allValuesValid) values = parseContext.CopyOwnedFrame(frameBuffer, channelCount);

            return true;
        }

        private static void AppendChunkFrame(
            ref float[][] frames,
            ref int count,
            float[] frame,
            LipSyncParseContext parseContext)
        {
            if (frames == null)
                frames = parseContext.RentChunkFrameBuffer(InitialChunkCapacity);
            else if (count >= frames.Length)
            {
                int newCapacity = Math.Max(frames.Length * 2, count + 1);
                Array.Resize(ref frames, newCapacity);
            }

            frames[count++] = frame;
        }

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static bool TryConsumeStringValue(ref JsonByteReader reader, out bool isString,
            out ReadOnlySpan<byte> value)
        {
            isString = false;
            value = default;

            if (!reader.TryReadStringToken(out ReadOnlySpan<byte> token)) return reader.TrySkipValue();

            value = token;
            isString = true;
            return true;
        }

        private static bool TryConsumeValueAsFloat(ref JsonByteReader reader, out bool parsedFloat, out float value)
        {
            parsedFloat = false;
            value = 0f;

            if (reader.TryReadStringToken(out ReadOnlySpan<byte> stringToken))
            {
                ReadOnlySpan<byte> trimmed = TrimAsciiWhitespace(stringToken);
                parsedFloat = TryParseFloatUtf8(trimmed, out value);
                return true;
            }

            if (reader.TryReadNumberToken(out ReadOnlySpan<byte> numberToken))
            {
                parsedFloat = TryParseFloatUtf8(numberToken, out value);
                return true;
            }

            if (reader.TryReadLiteral(out _)) return true;

            if (reader.TryConsume((byte)'{')) return reader.TrySkipStartedObject();

            if (reader.TryConsume((byte)'[')) return reader.TrySkipStartedArray();

            return false;
        }

        /// <summary>
        ///     Reads one blendshape value. core-service serializes frames with Python's json.dumps,
        ///     which writes non-finite floats as bare NaN/Infinity; reading them as numbers lets the
        ///     row be held as invalid instead of failing the whole message as bad JSON.
        /// </summary>
        private static bool TryConsumeBlendshapeValue(ref JsonByteReader reader, out bool parsedFloat,
            out float value)
        {
            if (reader.TryReadNonFiniteNumber(out value))
            {
                parsedFloat = true;
                return true;
            }

            return TryConsumeValueAsFloat(ref reader, out parsedFloat, out value);
        }

        private static bool TryConsumeValueAsInt(ref JsonByteReader reader, out bool parsedInt, out int value)
        {
            parsedInt = false;
            value = 0;

            if (!TryConsumeValueAsFloat(ref reader, out bool parsedFloat, out float floatValue)) return false;
            if (!parsedFloat) return true;

            int intValue = (int)floatValue;
            if (Math.Abs(floatValue - intValue) > 0.0001f) return true;

            parsedInt = true;
            value = intValue;
            return true;
        }

        private static bool TryParseFloatUtf8(ReadOnlySpan<byte> token, out float value)
        {
            value = 0f;
            if (token.IsEmpty) return false;

            if (Utf8Parser.TryParse(token, out float parsedFloat, out int consumedFloat) &&
                consumedFloat == token.Length)
            {
                value = parsedFloat;
                return true;
            }

            if (Utf8Parser.TryParse(token, out double parsedDouble, out int consumedDouble) &&
                consumedDouble == token.Length)
            {
                value = (float)parsedDouble;
                return true;
            }

            return false;
        }

        private static bool Utf8EqualsAscii(ReadOnlySpan<byte> utf8, string value)
        {
            if (string.IsNullOrEmpty(value) || utf8.Length != value.Length) return false;

            for (int i = 0; i < utf8.Length; i++)
            {
                if (utf8[i] != (byte)value[i])
                    return false;
            }

            return true;
        }

        private static ReadOnlySpan<byte> TrimAsciiWhitespace(ReadOnlySpan<byte> value)
        {
            int start = 0;
            int end = value.Length - 1;

            while (start <= end && IsAsciiWhitespace(value[start])) start++;

            while (end >= start && IsAsciiWhitespace(value[end])) end--;

            return start > end ? ReadOnlySpan<byte>.Empty : value.Slice(start, end - start + 1);
        }

        private static bool IsAsciiWhitespace(byte value) =>
            value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

        private sealed class LipSyncParseContext
        {
            private float[][] _chunkFrameBuffer = Array.Empty<float[]>();
            private float[] _frameBuffer = Array.Empty<float>();

            public float[] RentFrameBuffer(int channelCount)
            {
                EnsureBufferSize(ref _frameBuffer, channelCount);
                if (channelCount > 0) Array.Clear(_frameBuffer, 0, channelCount);

                return _frameBuffer;
            }

            public float[][] RentChunkFrameBuffer(int minimumCapacity)
            {
                int capacity = Math.Max(minimumCapacity, 1);
                if (_chunkFrameBuffer.Length < capacity) _chunkFrameBuffer = new float[capacity][];

                return _chunkFrameBuffer;
            }

            public float[] CopyOwnedFrame(float[] source, int channelCount)
            {
                if (channelCount <= 0) return Array.Empty<float>();

                float[] owned = new float[channelCount];
                Array.Copy(source, 0, owned, 0, channelCount);
                return owned;
            }

            private static void EnsureBufferSize(ref float[] buffer, int required)
            {
                if (buffer.Length < required) buffer = new float[required];
            }
        }

        private struct ParsedPayload
        {
            public bool IsChunked;
            public bool HasBlendshapes;
            public bool ChunkValid;
            public float[][] ChunkFrames;
            public int InvalidRowCount;
            public bool RowWidthMismatch;
            public string ResponseId;
            public int? NeuroSyncTurnId;
            public int? Epoch;
            public int? Sequence;
            public int? StartFrameIndex;
            public float Fps;
        }

        private ref struct JsonByteReader
        {
            private readonly ReadOnlySpan<byte> _source;
            private int _index;

            public JsonByteReader(ReadOnlySpan<byte> source)
            {
                _source = source;
                _index = 0;
            }

            public bool TryConsume(byte value)
            {
                SkipWhitespace();
                if (_index >= _source.Length || _source[_index] != value) return false;

                _index++;
                return true;
            }

            public bool TryReadStringToken(out ReadOnlySpan<byte> token)
            {
                token = default;
                SkipWhitespace();
                if (_index >= _source.Length || _source[_index] != (byte)'"') return false;

                _index++;
                int start = _index;
                while (_index < _source.Length)
                {
                    byte current = _source[_index++];
                    if (current == (byte)'\\')
                    {
                        if (_index >= _source.Length) return false;

                        byte escaped = _source[_index++];
                        if (escaped == (byte)'u')
                        {
                            if (_index + 4 > _source.Length) return false;

                            _index += 4;
                        }

                        continue;
                    }

                    if (current == (byte)'"')
                    {
                        int end = _index - 1;
                        token = _source.Slice(start, end - start);
                        return true;
                    }
                }

                return false;
            }

            public bool TryReadNumberToken(out ReadOnlySpan<byte> token)
            {
                token = default;
                SkipWhitespace();
                if (_index >= _source.Length) return false;

                int start = _index;

                if (_source[_index] == (byte)'-')
                {
                    _index++;
                    if (_index >= _source.Length) return false;
                }

                if (_source[_index] == (byte)'0')
                    _index++;
                else
                {
                    if (!IsDigit(_source[_index])) return false;

                    while (_index < _source.Length && IsDigit(_source[_index])) _index++;
                }

                if (_index < _source.Length && _source[_index] == (byte)'.')
                {
                    _index++;
                    if (_index >= _source.Length || !IsDigit(_source[_index])) return false;

                    while (_index < _source.Length && IsDigit(_source[_index])) _index++;
                }

                if (_index < _source.Length && (_source[_index] == (byte)'e' || _source[_index] == (byte)'E'))
                {
                    _index++;
                    if (_index < _source.Length &&
                        (_source[_index] == (byte)'+' || _source[_index] == (byte)'-')) _index++;

                    if (_index >= _source.Length || !IsDigit(_source[_index])) return false;

                    while (_index < _source.Length && IsDigit(_source[_index])) _index++;
                }

                token = _source.Slice(start, _index - start);
                return token.Length > 0;
            }

            public bool TryReadLiteral(out ReadOnlySpan<byte> literal)
            {
                literal = default;
                SkipWhitespace();
                if (_index >= _source.Length) return false;

                if (TryConsumeLiteral("true", out literal) ||
                    TryConsumeLiteral("false", out literal) ||
                    TryConsumeLiteral("null", out literal))
                    return true;

                return false;
            }

            /// <summary>
            ///     Reads the bare NaN, Infinity or -Infinity that Python's json.dumps writes for a
            ///     non-finite float. Not valid JSON, so only blendshape values accept it.
            /// </summary>
            public bool TryReadNonFiniteNumber(out float value)
            {
                value = 0f;
                SkipWhitespace();
                if (_index >= _source.Length) return false;

                byte current = _source[_index];
                if (current == (byte)'N')
                {
                    value = float.NaN;
                    return TryConsumeLiteral("NaN", out _);
                }

                if (current == (byte)'I')
                {
                    value = float.PositiveInfinity;
                    return TryConsumeLiteral("Infinity", out _);
                }

                if (current == (byte)'-' && _index + 1 < _source.Length && _source[_index + 1] == (byte)'I')
                {
                    value = float.NegativeInfinity;
                    return TryConsumeLiteral("-Infinity", out _);
                }

                return false;
            }

            public bool TrySkipValue()
            {
                SkipWhitespace();
                if (_index >= _source.Length) return false;

                byte current = _source[_index];
                if (current == (byte)'{')
                {
                    _index++;
                    return TrySkipStartedObject();
                }

                if (current == (byte)'[')
                {
                    _index++;
                    return TrySkipStartedArray();
                }

                if (current == (byte)'"') return TryReadStringToken(out _);

                if (current == (byte)'-' || IsDigit(current)) return TryReadNumberToken(out _);

                return TryReadLiteral(out _);
            }

            public bool TrySkipStartedObject()
            {
                while (true)
                {
                    SkipWhitespace();
                    if (_index >= _source.Length) return false;

                    if (_source[_index] == (byte)'}')
                    {
                        _index++;
                        return true;
                    }

                    if (!TryReadStringToken(out _)) return false;

                    if (!TryConsume((byte)':')) return false;

                    if (!TrySkipValue()) return false;

                    if (TryConsume((byte)',')) continue;

                    SkipWhitespace();
                    if (_index < _source.Length && _source[_index] == (byte)'}')
                    {
                        _index++;
                        return true;
                    }

                    return false;
                }
            }

            public bool TrySkipStartedArray()
            {
                while (true)
                {
                    SkipWhitespace();
                    if (_index >= _source.Length) return false;

                    if (_source[_index] == (byte)']')
                    {
                        _index++;
                        return true;
                    }

                    if (!TrySkipValue()) return false;

                    if (TryConsume((byte)',')) continue;

                    SkipWhitespace();
                    if (_index < _source.Length && _source[_index] == (byte)']')
                    {
                        _index++;
                        return true;
                    }

                    return false;
                }
            }

            private bool TryConsumeLiteral(string literal, out ReadOnlySpan<byte> consumed)
            {
                consumed = default;
                int length = literal.Length;
                if (_index + length > _source.Length) return false;

                for (int i = 0; i < length; i++)
                {
                    if (_source[_index + i] != (byte)literal[i])
                        return false;
                }

                consumed = _source.Slice(_index, length);
                _index += length;
                return true;
            }

            private void SkipWhitespace()
            {
                while (_index < _source.Length && IsAsciiWhitespace(_source[_index])) _index++;
            }

            private static bool IsDigit(byte value) => value is >= (byte)'0' and <= (byte)'9';
        }
    }
}
