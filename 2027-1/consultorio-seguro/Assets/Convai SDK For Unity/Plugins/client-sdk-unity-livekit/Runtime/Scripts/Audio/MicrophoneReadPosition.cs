using System;

namespace LiveKit
{
    /// <summary>Why the last <see cref="MicrophoneReadPosition.Observe"/> asked for a correction.</summary>
    internal enum MicrophoneReadFault
    {
        None,
        InvalidPosition,
        ObservationGap,
        CrossedWriter,
        ImplausibleProgress,
        TooCloseToWriter,
        TooFarBehind,
    }

    /// <summary>Tracks a looping device writer and Unity reader with an unscaled monotonic clock.</summary>
    internal sealed class MicrophoneReadPosition
    {
        private readonly int _length;
        private readonly int _rate;
        private readonly int _tolerance;
        private int _writer;
        private int _reader;
        private double _time;
        private bool _initialized;
        internal int Target { get; }
        internal MicrophoneReadFault LastFault { get; private set; }
        internal static int TargetSamples(int sampleRate, int dspBlock) => Math.Max(sampleRate / 20, dspBlock * 3);

        internal MicrophoneReadPosition(int clipSamples, int sampleRate, int dspBlock)
        {
            if (clipSamples <= 0 || sampleRate <= 0 || dspBlock <= 0) throw new ArgumentOutOfRangeException();
            _length = clipSamples;
            _rate = sampleRate;
            _tolerance = dspBlock;
            Target = Math.Min(clipSamples - 1, TargetSamples(sampleRate, dspBlock));
        }

        internal int CorrectedReadPosition(int writer) => (writer - Target + _length) % _length;
        internal void Reset(int writer, int reader, double time)
        {
            _writer = writer;
            _reader = reader;
            _time = time;
            _initialized = true;
        }

        internal bool Observe(int writer, int reader, double time)
        {
            LastFault = MicrophoneReadFault.None;
            if (writer < 0 || writer >= _length || reader < 0 || reader >= _length)
            {
                LastFault = MicrophoneReadFault.InvalidPosition;
                return true;
            }
            if (!_initialized) { Reset(writer, reader, time); return false; }
            double elapsed = time - _time;
            int written = (writer - _writer + _length) % _length;
            int read = (reader - _reader + _length) % _length;
            int previousLag = (_writer - _reader + _length) % _length;
            int lag = (writer - reader + _length) % _length;
            // Once either head could have made a complete lap, modulo positions are ambiguous.
            bool ambiguous = elapsed <= 0 || elapsed * _rate >= _length / 2.0;
            bool crossedWriter = read > previousLag + written;
            // The reader moves in whole DSP blocks and the writer in device-callback steps, so a healthy
            // lag swings by about a block either side of Target. A band of one block around Target made
            // healthy capture seek every few seconds (logged at exactly 46.4 and 92.9 ms at 44.1 kHz with
            // 1024-sample blocks). Seek only when less than one block is left before the reader reaches
            // the writer, or when the read-behind has grown well past Target.
            bool tooClose = lag < _tolerance;
            bool tooFar = lag > Target + Math.Max(2 * _tolerance, _rate / 20);
            bool implausibleProgress = Math.Abs(written - elapsed * _rate) > _tolerance * 3 ||
                Math.Abs(read - elapsed * _rate) > _tolerance * 3;
            Reset(writer, reader, time);
            if (ambiguous) LastFault = MicrophoneReadFault.ObservationGap;
            else if (crossedWriter) LastFault = MicrophoneReadFault.CrossedWriter;
            else if (implausibleProgress) LastFault = MicrophoneReadFault.ImplausibleProgress;
            else if (tooClose) LastFault = MicrophoneReadFault.TooCloseToWriter;
            else if (tooFar) LastFault = MicrophoneReadFault.TooFarBehind;
            return LastFault != MicrophoneReadFault.None;
        }

        internal static string Describe(MicrophoneReadFault fault) => fault switch
        {
            MicrophoneReadFault.InvalidPosition => "head position outside the clip",
            MicrophoneReadFault.ObservationGap => "observation gap",
            MicrophoneReadFault.CrossedWriter => "reader crossed the writer",
            MicrophoneReadFault.ImplausibleProgress => "implausible progress",
            MicrophoneReadFault.TooCloseToWriter => "reader too close to the writer",
            MicrophoneReadFault.TooFarBehind => "reader too far behind",
            _ => "none",
        };
    }
}
