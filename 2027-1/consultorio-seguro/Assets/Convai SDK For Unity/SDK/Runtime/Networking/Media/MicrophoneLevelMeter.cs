using System;
using System.Diagnostics;
using System.Threading;

namespace Convai.Runtime.Networking.Media
{
    /// <summary>
    ///     How loud the microphone is, for a level meter.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Not the level gate.</b> <see cref="MicrophoneLevelGate" /> decides whether a sound is
    ///         somebody starting to talk: it learns the noise floor, adds hysteresis and goes deaf while
    ///         a character is audible. A meter must do none of that. It reports what the microphone
    ///         hears, and a meter that went flat whenever the character spoke would look broken.
    ///     </para>
    ///     <para>
    ///         <b>Why a stale reading is silence.</b> A muted or closed microphone stops delivering
    ///         frames rather than delivering zeroes, so the last window would otherwise stand until the
    ///         next frame, and a meter muted mid-syllable would freeze lit. A reading older than
    ///         <see cref="StaleAfterSeconds" /> therefore reads as zero, whatever stopped the frames.
    ///     </para>
    ///     <para>
    ///         <see cref="Observe" /> runs on the audio thread and allocates nothing; <see cref="Level" />
    ///         is read from any thread. The audio thread is the only writer of every field except the
    ///         timestamp, which <see cref="Reset" /> also clears.
    ///     </para>
    /// </remarks>
    internal sealed class MicrophoneLevelMeter
    {
        /// <summary>Length of one measured window. The same span the level gate listens in.</summary>
        internal const float WindowSeconds = MicrophoneLevelGate.WindowSeconds;

        /// <summary>
        ///     How long a reading stays current without a new window: five windows, so a frame that
        ///     is merely late does not blink the meter, but a stopped microphone reads silent at once.
        /// </summary>
        internal const double StaleAfterSeconds = 0.1;

        private readonly Func<long> _clock;
        private readonly long _staleAfterTicks;

        // Audio thread only.
        private double _sumOfSquares;
        private int _framesInWindow;
        private int _windowFrames = MicrophoneLevelGate.WindowSamples;

        // Written by the audio thread, read by any thread. Zero means nothing has been measured.
        private volatile float _level;
        private long _measuredAt;

        // Set by Reset on the main thread; the audio thread drops its part window when it sees it, so
        // the two threads never write the running sums.
        private volatile bool _discardPartWindow;

        internal MicrophoneLevelMeter()
            : this(Stopwatch.GetTimestamp, Stopwatch.Frequency)
        {
        }

        /// <param name="clock">Monotonic timestamp source; tests drive it by hand.</param>
        /// <param name="ticksPerSecond">Resolution of <paramref name="clock" />.</param>
        internal MicrophoneLevelMeter(Func<long> clock, long ticksPerSecond)
        {
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            if (ticksPerSecond <= 0) throw new ArgumentOutOfRangeException(nameof(ticksPerSecond));
            _staleAfterTicks = (long)(ticksPerSecond * StaleAfterSeconds);
        }

        /// <summary>
        ///     Root-mean-square amplitude of the last complete window, 0 to 1, or 0 when nothing has
        ///     been measured within <see cref="StaleAfterSeconds" />.
        /// </summary>
        internal float Level
        {
            get
            {
                long measuredAt = Interlocked.Read(ref _measuredAt);
                if (measuredAt == 0 || _clock() - measuredAt > _staleAfterTicks) return 0f;
                return _level;
            }
        }

        /// <summary>
        ///     Feeds one buffer of interleaved samples. Any buffer size; windows carry across calls.
        ///     Every channel counts, so a stereo device is not measured on its left side alone.
        /// </summary>
        internal void Observe(float[] samples, int channels, int sampleRate)
        {
            if (samples == null || samples.Length == 0) return;
            if (channels < 1) channels = 1;

            if (_discardPartWindow)
            {
                _discardPartWindow = false;
                _sumOfSquares = 0d;
                _framesInWindow = 0;
            }

            int window = sampleRate > 0
                ? Math.Max(1, (int)Math.Round(sampleRate * WindowSeconds))
                : MicrophoneLevelGate.WindowSamples;
            if (window != _windowFrames)
            {
                // A part-filled window measured at another rate would be averaged over the wrong span.
                _windowFrames = window;
                _sumOfSquares = 0d;
                _framesInWindow = 0;
            }

            int frames = samples.Length / channels;
            for (int frame = 0, index = 0; frame < frames; frame++)
            {
                for (int channel = 0; channel < channels; channel++, index++)
                {
                    float sample = samples[index];
                    _sumOfSquares += sample * sample;
                }

                if (++_framesInWindow < _windowFrames) continue;

                Publish(Math.Sqrt(_sumOfSquares / ((double)_framesInWindow * channels)));
                _sumOfSquares = 0d;
                _framesInWindow = 0;
            }
        }

        /// <summary>
        ///     Forgets the reading and the part window, so a microphone that closed reads silent now
        ///     rather than after the stale interval, and the next one's first window holds none of its
        ///     samples. A frame already in flight may still land; it goes stale like any other.
        /// </summary>
        internal void Reset()
        {
            _discardPartWindow = true;
            Interlocked.Exchange(ref _measuredAt, 0);
        }

        private void Publish(double rms)
        {
            // NaN from a corrupt buffer reads as silence; over-range from an unclamped device, as full scale.
            _level = double.IsNaN(rms) ? 0f : (float)Math.Min(rms, 1d);
            long now = _clock();
            Interlocked.Exchange(ref _measuredAt, now == 0 ? 1 : now);
        }
    }
}
