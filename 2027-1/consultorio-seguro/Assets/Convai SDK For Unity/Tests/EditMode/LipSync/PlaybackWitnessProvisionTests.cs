using System;
using Convai.Modules.LipSync;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment.Speech;
using Convai.Runtime.Embodiment;
using Convai.Tests.EditMode.Fixtures;
using Convai.Tests.Fixtures;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.LipSync
{
    /// <summary>
    ///     The parts of speech-energy and playback-witness provisioning that hold in Edit Mode: the
    ///     LipSync factory refuses to add a witness to a character with no
    ///     <see cref="ConvaiLipSyncComponent" />, the context's ensure methods add nothing while the
    ///     editor is merely rendering an inspector, and the steady-state ensure path allocates nothing.
    /// </summary>
    /// <remarks>
    ///     Registering, withdrawing and adding the witness are claims about
    ///     <c>OnEnable</c>/<c>OnDisable</c>, which Unity does not run in Edit Mode for this component.
    ///     They live in the Play Mode fixture <c>PlaybackWitnessLifecycleTests</c>.
    /// </remarks>
    public sealed class PlaybackWitnessProvisionTests
    {
        [Test]
        public void Factory_NoLipSyncComponentPresent_ReturnsFalseAndRegistersNothing()
        {
            GameObject root = new("PlaybackWitness_NoLipSync");
            root.AddComponent<ConvaiCharacter>();
            try
            {
                EmbodimentContext ctx = root.AddComponent<EmbodimentContext>();

                bool created = ConvaiLipSyncPlaybackWitnessInstaller.EnsureWitness(ctx);

                Assert.IsFalse(created, "No ConvaiLipSyncComponent in the hierarchy — nothing should be created.");
                Assert.IsNull(ctx.SpeechPlaybackWitness, "Absent LipSync must degrade to no witness, not throw.");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void EnsureMethods_NothingRegisteredAndNotPlaying_ProvideNothing()
        {
            GameObject root = new("SpeechEnergy_EnsureNoPlaying");
            root.AddComponent<ConvaiCharacter>();
            try
            {
                EmbodimentContext ctx = root.AddComponent<EmbodimentContext>();
                root.AddComponent<ConvaiLipSyncComponent>();

                // Application.isPlaying is false in Edit Mode, so neither ensure may provision: the
                // production guard against growing components while an inspector renders.
                ISpeechEnergyProvider provider = ctx.EnsureSpeechEnergyProvider();
                ctx.EnsureSpeechPlaybackWitness();

                Assert.IsNull(provider);
                Assert.IsNull(ctx.SpeechEnergyProvider);
                Assert.AreEqual(0, root.GetComponents<ConvaiLipSyncPlaybackWitness>().Length,
                    "The gated path must not have added a witness while not playing.");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void EnsureSpeechEnergyProvider_AlreadyRegistered_ReturnsSameInstance()
        {
            GameObject root = new("SpeechEnergy_EnsureAlreadyRegistered");
            root.AddComponent<ConvaiCharacter>();
            try
            {
                EmbodimentContext ctx = root.AddComponent<EmbodimentContext>();
                var fake = new FakeSpeechEnergyProvider();
                ctx.Provide<ISpeechEnergyProvider>(fake);

                ISpeechEnergyProvider first = ctx.EnsureSpeechEnergyProvider();
                ISpeechEnergyProvider second = ctx.EnsureSpeechEnergyProvider();

                Assert.AreSame(fake, first);
                Assert.AreSame(first, second);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void EnsureSpeechEnergyProvider_SteadyState_AllocatesNoGarbage()
        {
            const int warmupIterations = 500;
            const int measuredIterations = 1000;

            GameObject root = new("SpeechEnergy_EnsureZeroAlloc");
            root.AddComponent<ConvaiCharacter>();
            try
            {
                EmbodimentContext ctx = root.AddComponent<EmbodimentContext>();
                ctx.Provide<ISpeechEnergyProvider>(new FakeSpeechEnergyProvider());

                // Warm up so any cold-path first-touch cost (JIT, delegate/log setup) settles
                // before the measured window, matching this codebase's zero-alloc gate
                // convention (see GesticulationDirectorZeroAllocTests).
                for (int i = 0; i < warmupIterations; i++)
                    ctx.EnsureSpeechEnergyProvider();

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                long allocationCount = AllocationCounter.Measure(() =>
                {
                    for (int i = 0; i < measuredIterations; i++)
                        ctx.EnsureSpeechEnergyProvider();
                });

                Assert.That(allocationCount, Is.EqualTo(0L),
                    $"EnsureSpeechEnergyProvider's fast (already-registered) path must not allocate; " +
                    $"measured {allocationCount} allocation events over {measuredIterations} calls.");
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
