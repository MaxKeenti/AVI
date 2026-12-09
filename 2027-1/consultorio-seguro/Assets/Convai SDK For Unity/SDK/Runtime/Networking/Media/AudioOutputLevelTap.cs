using System;
using System.Diagnostics;
using System.Threading;
using UnityEngine;

namespace Convai.Runtime.Networking.Media
{
    /// <summary>
    ///     Measures what an <see cref="AudioSource" /> plays, from a filter placed behind the filters already
    ///     on its GameObject, for a level meter.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Where it measures.</b> Unity applies the source's volume and mute, the distance rolloff, the
    ///         pan and <see cref="AudioListener.volume" /> to the source's clip before its filter chain, and
    ///         nothing after it: a filter at the end of the chain read what <see cref="AudioListener.GetOutputData" />
    ///         heard within 1 % at volume 0.5, at a listener volume of 0.25, at 40 m with a 5 m minimum distance,
    ///         panned, muted and in 2D (6000.0.80f1; on 6000.6.3f1 the stream's tests agree within 10 %). A
    ///         spatializer plugin runs after the filters (the stream turns on
    ///         <see cref="AudioSource.spatializePostEffects" />), so what it changes is not in the reading; that
    ///         case is not measured. The native voice stream plays a constant carrier clip, in 2D and 3D alike, and writes the
    ///         voice from its own filter at the gain it reads from the carrier, so
    ///         <see cref="AudioSource.GetOutputData(float[], int)" />, which reads the source ahead of its
    ///         filters, hands back the carrier: the same level in speech and in silence.
    ///     </para>
    ///     <para>
    ///         <b>Why it is added last.</b> Unity runs a GameObject's filters in the order of its components,
    ///         so this one must be added after the filter that writes the voice. A playback registration adds
    ///         it after its stream has been created, and again whenever the stream replaces its filter with
    ///         one added last: after a new audio configuration, and after the stream rebuilds itself because
    ///         its queued audio stopped rendering.
    ///     </para>
    ///     <para>
    ///         <b>Why the loudest channel.</b> A source Unity pans has its signal split between the channels,
    ///         all of it on one side when panned hard, and in a surround output a voice behind the listener is
    ///         in the rear channels (the stream writes it at the carrier's gain on each). The loudest of every
    ///         channel follows the voice wherever it sits; one fixed channel, or the front pair, reads silence
    ///         for a voice elsewhere. Up to <see cref="MeasuredChannels" /> channels are measured, all Unity
    ///         outputs (7.1).
    ///     </para>
    ///     <para>
    ///         <b>Threads.</b> The audio thread keeps the squares of the newest frames and publishes the level
    ///         of the newest <see cref="WindowSeconds" /> after each block, with the time it did; the main
    ///         thread reads that number, and 0 once blocks have stopped arriving. Nothing is allocated after
    ///         the component is added.
    ///     </para>
    /// </remarks>
    internal sealed class AudioOutputLevelTap : MonoBehaviour
    {
        /// <summary>Length of the measured window. The same span the microphone level is measured over.</summary>
        internal const float WindowSeconds = MicrophoneLevelMeter.WindowSeconds;

        /// <summary>Frames kept per channel: holds the window at every output rate up to 96 kHz.</summary>
        internal const int KeptFrames = 2048;

        /// <summary>
        ///     A level whose last block is older than this reads 0: several times the longest output block.
        /// </summary>
        internal const float StaleSeconds = 0.25f;

        /// <summary>Channels measured: the most Unity outputs (7.1). A block with more has its first ones measured.</summary>
        internal const int MeasuredChannels = 8;

        // Squares of the newest frames, every measured channel interleaved (0 for one the block lacks), the
        // oldest overwritten.
        private readonly float[] _squares = new float[MeasuredChannels * KeptFrames];
        private readonly double[] _sums = new double[MeasuredChannels]; // Audio thread only.
        private int _nextFrame;
        private volatile int _windowFrames = WindowFrames(0);
        private volatile float _level;
        private long _lastBlockTicks = long.MinValue;
        private AudioSource _source;

        /// <summary>
        ///     Adds a tap behind every filter <paramref name="source" />'s GameObject has now. Main thread only.
        /// </summary>
        internal static AudioOutputLevelTap Attach(AudioSource source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));

            var tap = source.gameObject.AddComponent<AudioOutputLevelTap>();
            tap._source = source;
            // Edit Mode delivers filter callbacks without running OnEnable.
            tap.OnAudioConfigurationChanged(false);
            return tap;
        }

        /// <summary>Removes the tap. Main thread only.</summary>
        internal void Detach()
        {
            if (UnityEngine.Application.isPlaying) Destroy(this);
            else DestroyImmediate(this);
        }

        /// <summary>
        ///     Root-mean-square amplitude of the last 20 ms the source played, at the gain it was heard, 0 to 1;
        ///     0 when the audio thread has not played a block through it for <see cref="StaleSeconds" />
        ///     (stopped, paused or disabled). Main thread only.
        /// </summary>
        /// <remarks>
        ///     Whether blocks still arrive is the test, not <see cref="AudioSource.isPlaying" />: after
        ///     <see cref="AudioSettings.Reset" /> a source the stream plays again reads <c>isPlaying</c> false
        ///     while it plays (measured on 6000.0.80f1).
        /// </remarks>
        internal float Read() => Read(Stopwatch.GetTimestamp());

        /// <summary><see cref="Read()" /> at <paramref name="nowTicks" /> on the <see cref="Stopwatch" /> clock.</summary>
        internal float Read(long nowTicks)
        {
            if (_source == null || !isActiveAndEnabled) return 0f;

            long lastBlock = Interlocked.Read(ref _lastBlockTicks);
            if (lastBlock == long.MinValue || nowTicks - lastBlock > (long)(StaleSeconds * Stopwatch.Frequency))
                return 0f;
            return _level;
        }

        /// <summary>The level as of the last block taken in, whether or not the source still plays.</summary>
        internal float LastLevel => _level;

        /// <summary>Frames in one window at <paramref name="sampleRate" />; 48 kHz when the rate is unknown.</summary>
        internal static int WindowFrames(int sampleRate) =>
            Math.Max(1, (int)Math.Round((sampleRate > 0 ? sampleRate : 48000) * WindowSeconds));

        /// <summary>
        ///     Takes in one output block and renews the level. Audio thread, or a test standing in for it.
        /// </summary>
        internal void Measure(float[] data, int channels)
        {
            if (data == null || channels <= 0) return;

            int capacity = KeptFrames;
            int measured = Math.Min(channels, MeasuredChannels);
            int frames = data.Length / channels;
            for (int frame = 0; frame < frames; frame++)
            {
                int sample = frame * channels;
                int slot = _nextFrame * MeasuredChannels;
                for (int channel = 0; channel < MeasuredChannels; channel++)
                {
                    float value = channel < measured ? data[sample + channel] : 0f;
                    _squares[slot + channel] = value * value;
                }
                if (++_nextFrame == capacity) _nextFrame = 0;
            }

            int window = Math.Min(_windowFrames, capacity);
            Array.Clear(_sums, 0, MeasuredChannels);
            for (int i = 0, at = _nextFrame; i < window; i++)
            {
                at = at == 0 ? capacity - 1 : at - 1;
                int slot = at * MeasuredChannels;
                for (int channel = 0; channel < measured; channel++) _sums[channel] += _squares[slot + channel];
            }

            double loudest = 0d;
            for (int channel = 0; channel < measured; channel++) loudest = Math.Max(loudest, _sums[channel]);
            double rms = Math.Sqrt(loudest / window);
            _level = double.IsNaN(rms) ? 0f : (float)Math.Min(rms, 1d);
            Interlocked.Exchange(ref _lastBlockTicks, Stopwatch.GetTimestamp());
        }

        private void OnEnable()
        {
            OnAudioConfigurationChanged(false);
            AudioSettings.OnAudioConfigurationChanged += OnAudioConfigurationChanged;
        }

        private void OnDisable()
        {
            AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
        }

        private void OnAudioConfigurationChanged(bool deviceWasChanged)
        {
            _windowFrames = WindowFrames(AudioSettings.outputSampleRate);
        }

        private void OnAudioFilterRead(float[] data, int channels) => Measure(data, channels);
    }
}
