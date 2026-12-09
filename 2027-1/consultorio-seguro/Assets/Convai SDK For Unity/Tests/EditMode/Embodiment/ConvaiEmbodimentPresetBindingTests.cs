using System.Collections.Generic;
using Convai.Modules.Embodiment.Components;
using Convai.Modules.Embodiment.Presets;
using Convai.Runtime.Embodiment;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Convai.Tests.EditMode.Embodiment
{
    public sealed class ConvaiEmbodimentPresetBindingTests
    {
        [Test]
        public void Apply_UsesProfileReceiverModuleIds()
        {
            GameObject root = new("EmbodimentBindingTest");
            StubProfile profile = ScriptableObject.CreateInstance<StubProfile>();
            ConvaiEmbodimentPreset preset = ScriptableObject.CreateInstance<ConvaiEmbodimentPreset>();

            try
            {
                EmbodimentContext context = root.AddComponent<EmbodimentContext>();
                ConvaiEmbodimentPresetBinding binding = root.AddComponent<ConvaiEmbodimentPresetBinding>();
                StubReceiver receiver = root.AddComponent<StubReceiver>();
                context.RegisterProfileReceiver(receiver, receiver);
                preset.SetProfileSlots(new List<EmbodimentProfileSlot>
                {
                    new(StubReceiver.Id, profile)
                });

                binding.Apply(preset);

                Assert.AreSame(profile, receiver.Applied);
            }
            finally
            {
                Object.DestroyImmediate(preset);
                Object.DestroyImmediate(profile);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void Apply_UsesFirstSlotWhenModuleIdRepeats()
        {
            GameObject root = new("EmbodimentBindingDuplicateTest");
            StubProfile first = ScriptableObject.CreateInstance<StubProfile>();
            StubProfile second = ScriptableObject.CreateInstance<StubProfile>();
            ConvaiEmbodimentPreset preset = ScriptableObject.CreateInstance<ConvaiEmbodimentPreset>();

            try
            {
                EmbodimentContext context = root.AddComponent<EmbodimentContext>();
                ConvaiEmbodimentPresetBinding binding = root.AddComponent<ConvaiEmbodimentPresetBinding>();
                StubReceiver receiver = root.AddComponent<StubReceiver>();
                context.RegisterProfileReceiver(receiver, receiver);
                preset.SetProfileSlots(new List<EmbodimentProfileSlot>
                {
                    new(StubReceiver.Id, first),
                    new(StubReceiver.Id.ToUpperInvariant(), second)
                });

                binding.Apply(preset);

                Assert.AreSame(first, receiver.Applied);
            }
            finally
            {
                Object.DestroyImmediate(preset);
                Object.DestroyImmediate(second);
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void TryGetProfile_ModuleIdLookup_IsCaseInsensitive()
        {
            StubProfile profile = ScriptableObject.CreateInstance<StubProfile>();
            ConvaiEmbodimentPreset preset = ScriptableObject.CreateInstance<ConvaiEmbodimentPreset>();

            try
            {
                preset.SetProfileSlots(new List<EmbodimentProfileSlot>
                {
                    new(StubReceiver.Id, profile)
                });

                Assert.IsTrue(preset.TryGetProfile(StubReceiver.Id.ToUpperInvariant(), out ScriptableObject resolved));
                Assert.AreSame(profile, resolved);
            }
            finally
            {
                Object.DestroyImmediate(preset);
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void RegisteredReceiverAfterApply_GetsPresetProfile()
        {
            GameObject root = new("EmbodimentBindingLiveReceiverTest");
            StubProfile profile = ScriptableObject.CreateInstance<StubProfile>();
            ConvaiEmbodimentPreset preset = ScriptableObject.CreateInstance<ConvaiEmbodimentPreset>();

            try
            {
                EmbodimentContext context = root.AddComponent<EmbodimentContext>();
                ConvaiEmbodimentPresetBinding binding = root.AddComponent<ConvaiEmbodimentPresetBinding>();
                preset.SetProfileSlots(new List<EmbodimentProfileSlot>
                {
                    new(StubReceiver.Id, profile)
                });

                binding.Apply(preset);

                StubReceiver receiver = root.AddComponent<StubReceiver>();
                context.RegisterProfileReceiver(receiver, receiver);

                Assert.AreSame(profile, receiver.Applied);
            }
            finally
            {
                Object.DestroyImmediate(preset);
                Object.DestroyImmediate(profile);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void Apply_SkipsReceiversThatAreNotRegistered()
        {
            GameObject root = new("EmbodimentBindingUnregisteredTest");
            GameObject child = new("InactiveChild");
            StubProfile profile = ScriptableObject.CreateInstance<StubProfile>();
            ConvaiEmbodimentPreset preset = ScriptableObject.CreateInstance<ConvaiEmbodimentPreset>();

            try
            {
                child.transform.SetParent(root.transform);
                child.SetActive(false);
                root.AddComponent<EmbodimentContext>();
                ConvaiEmbodimentPresetBinding binding = root.AddComponent<ConvaiEmbodimentPresetBinding>();
                StubReceiver receiver = child.AddComponent<StubReceiver>();
                preset.SetProfileSlots(new List<EmbodimentProfileSlot>
                {
                    new(StubReceiver.Id, profile)
                });

                binding.Apply(preset);

                Assert.IsNull(receiver.Applied);
            }
            finally
            {
                Object.DestroyImmediate(preset);
                Object.DestroyImmediate(profile);
                Object.DestroyImmediate(root);
            }
        }

        private sealed class StubProfile : ScriptableObject
        {
        }

        private sealed class StubReceiver : MonoBehaviour, IEmbodimentProfileReceiver
        {
            public const string Id = "test.stub";

            public StubProfile Applied { get; private set; }

            public string ModuleId => Id;
            public ScriptableObject Profile => Applied;
            public bool CanApplyProfile(ScriptableObject candidate) => candidate == null || candidate is StubProfile;

            public bool ApplyProfile(ScriptableObject candidate)
            {
                Applied = candidate as StubProfile;
                return candidate == null || Applied != null;
            }
        }
    }
}
