using System;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using LiveKit;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Convai.Tests.EditMode.Runtime
{
    public class LiveKitVideoSourceTests
    {
        private sealed class CountingTextureSource : TextureVideoSource
        {
            private CountingTextureSource() : base(null) { }
            public int Reads { get; private set; }
            public int Sends { get; private set; }
            protected override bool ReadBuffer() { Reads++; return false; }
            protected override bool SendFrame() { Sends++; return false; }
        }

        // Fakes only the GPU readback request and the FFI send; the gates around them are the fork's own code.
        private sealed class ReadbackTimingTextureSource : TextureVideoSource
        {
            private ReadbackTimingTextureSource() : base(null) { }
            public int ReadsStarted { get; private set; }
            public int FramesSent { get; private set; }

            // What OnReadback does when the GPU has copied the frame.
            public void CompleteReadback() => _requestPending = true;

            protected override bool ReadBuffer()
            {
                // A read in flight takes TextureVideoSource's own early return.
                if (_reading) return base.ReadBuffer();
                _reading = true;
                ReadsStarted++;
                return false;
            }

            protected override bool SendFrame()
            {
                // With no finished readback, RtcVideoSource.SendFrame returns before any FFI call.
                if (!_requestPending) return base.SendFrame();
                FramesSent++;
                _reading = false;
                _requestPending = false;
                return true;
            }
        }

        private static T CreateWithoutFfi<T>(Texture texture) where T : TextureVideoSource
        {
            var source = (T)FormatterServices.GetUninitializedObject(typeof(T));
            GC.SuppressFinalize(source);
            typeof(TextureVideoSource).GetField("<Texture>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(source, texture);
            return source;
        }

        /// <summary>
        ///     Pins the capture-to-send ordering of the native texture source (UNITY-2492 6a). A readback finished
        ///     between capture ticks waits for the next tick to be sent, and no read starts while one is in flight,
        ///     so a source sends at most one frame every two capture ticks: half its TargetFrameRate. Changing either
        ///     (6b, in the LiveKit fork) must update this test.
        /// </summary>
        [Test]
        public void CaptureLoop_SendsAFinishedReadbackOnTheNextCaptureTick_SoEveryOtherTickSends()
        {
            var texture = new Texture2D(2, 2);
            var source = CreateWithoutFfi<ReadbackTimingTextureSource>(texture);
            source.TargetFrameRate = 10;
            source.Start();
            var capture = source.Update();
            try
            {
                Assert.That(capture.MoveNext(), Is.True); // enters the loop

                capture.MoveNext(); // capture tick 1: a readback starts, nothing is finished yet
                Assert.That((source.ReadsStarted, source.FramesSent), Is.EqualTo((1, 0)));

                // Finished before the next rendered frame, but Time.unscaledTime has not reached the next capture tick.
                source.CompleteReadback();
                capture.MoveNext();
                capture.MoveNext();
                Assert.That((source.ReadsStarted, source.FramesSent), Is.EqualTo((1, 0)),
                    "a finished readback is sent only on a capture tick");

                // Every rendered frame is a capture tick from here.
                source.TargetFrameRate = 0;
                capture.MoveNext(); // tick 2: no new read while one is in flight; the finished frame is sent
                Assert.That((source.ReadsStarted, source.FramesSent), Is.EqualTo((1, 1)));
                capture.MoveNext(); // tick 3: the next read starts
                Assert.That((source.ReadsStarted, source.FramesSent), Is.EqualTo((2, 1)));
                source.CompleteReadback();
                capture.MoveNext(); // tick 4: sent
                Assert.That((source.ReadsStarted, source.FramesSent), Is.EqualTo((2, 2)));
            }
            finally
            {
                source.Stop();
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void Update_DestroyedTexture_StopsReadingAndSending_ReportsOnce()
        {
            // Exercise the real capture loop without creating an FFI source.
            var source = (CountingTextureSource)FormatterServices.GetUninitializedObject(typeof(CountingTextureSource));
            GC.SuppressFinalize(source);
            var texture = new Texture2D(2, 2);
            typeof(TextureVideoSource).GetField("<Texture>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(source, texture);
            source.TargetFrameRate = 0;
            source.Start();
            var capture = source.Update();
            try
            {
                Assert.That(capture.MoveNext(), Is.True);
                Assert.That(capture.MoveNext(), Is.True);
                Assert.That(source.Reads, Is.EqualTo(1));
                Assert.That(source.Sends, Is.EqualTo(1));

                UnityEngine.Object.DestroyImmediate(texture);
                LogAssert.Expect(LogType.Error, new Regex("CountingTextureSource: the source it captures from is no longer readable"));
                Assert.That(capture.MoveNext(), Is.True);
                Assert.That(capture.MoveNext(), Is.True);
                Assert.That(source.Reads, Is.EqualTo(1));
                Assert.That(source.Sends, Is.EqualTo(1));
                source.Stop();
                Assert.That(capture.MoveNext(), Is.False);
            }
            finally
            {
                source.Stop();
                if (texture != null) UnityEngine.Object.DestroyImmediate(texture);
            }
        }
    }
}
