using System;
using System.Collections.Generic;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace Convai.Transport.WebGL
{
    /// <summary>Calls back once per rendered frame, before the frame's scripts and rendering.</summary>
    internal interface IWebGLFrameTicker
    {
        /// <summary>Starts calling <paramref name="onFrame" /> every frame, until the result is disposed.</summary>
        public IDisposable Start(Action onFrame);
    }

    /// <summary>
    ///     A step at the head of the player loop's <see cref="EarlyUpdate" />: a WebGL player has no timer or thread
    ///     to tick from, and a script's <c>Update</c> runs wherever its execution order puts it.
    /// </summary>
    /// <remarks>
    ///     First in the frame is what a texture that the page reads at once needs: the read then waits for the
    ///     GPU to finish the last frame only, not this one's drawing. The step is in the loop only while
    ///     something ticks. This is the EarlyUpdate readback pump, not a timer pump: <c>ConvaiTimers</c> waits are
    ///     ticked from <c>UnityScheduler.LateUpdate</c>.
    /// </remarks>
    internal sealed class WebGLFrameTicker : IWebGLFrameTicker
    {
        private static readonly List<Ticking> s_ticking = new();

        // Callbacks may start or stop ticking while they are called.
        private static readonly List<Ticking> s_calling = new();

        public IDisposable Start(Action onFrame)
        {
            if (onFrame == null) throw new ArgumentNullException(nameof(onFrame));

            var ticking = new Ticking(onFrame);
            s_ticking.Add(ticking);
            if (s_ticking.Count == 1) SetInLoop(true);
            return ticking;
        }

        private static void Tick()
        {
            s_calling.Clear();
            s_calling.AddRange(s_ticking);
            foreach (Ticking ticking in s_calling)
                ticking.OnFrame?.Invoke();
            s_calling.Clear();
        }

        // Adds the step as the first of EarlyUpdate, or takes it out again; every other step stays as it is.
        private static void SetInLoop(bool inLoop)
        {
            PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
            PlayerLoopSystem[] phases = loop.subSystemList;
            if (phases == null) return;

            for (int i = 0; i < phases.Length; i++)
            {
                if (phases[i].type != typeof(EarlyUpdate)) continue;

                var steps = new List<PlayerLoopSystem>(phases[i].subSystemList ?? Array.Empty<PlayerLoopSystem>());
                steps.RemoveAll(step => step.type == typeof(WebGLFrameTicker));
                if (inLoop)
                    steps.Insert(0, new PlayerLoopSystem { type = typeof(WebGLFrameTicker), updateDelegate = Tick });
                phases[i].subSystemList = steps.ToArray();
                PlayerLoop.SetPlayerLoop(loop);
                return;
            }
        }

        private sealed class Ticking : IDisposable
        {
            public Ticking(Action onFrame) => OnFrame = onFrame;

            public Action OnFrame { get; private set; }

            public void Dispose()
            {
                if (OnFrame == null) return;

                OnFrame = null;
                s_ticking.Remove(this);
                if (s_ticking.Count == 0) SetInLoop(false);
            }
        }
    }
}
