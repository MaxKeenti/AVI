using Convai.Domain.Embodiment.Interfaces;
using Convai.Domain.Embodiment.Semantics;
using Convai.Runtime.Behaviors;
using Convai.Runtime.Components;
using Convai.Runtime.Embodiment;
using Convai.Runtime.Room;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Emotion
{
    /// <summary>
    ///     Covers the client-authoritative emotion connect path: the shared
    ///     <see cref="RoomConnectionRuntimeAdapter.MapEmotionConfig" /> mapping and the character's
    ///     effective mode from the <see cref="IEmotionDetectionModeSource" /> registered on its
    ///     <see cref="EmbodimentContext" />.
    /// </summary>
    [TestFixture]
    public sealed class EmotionConnectConfigTests
    {
        // The request payload built for both transports

        [Test]
        public void Map_Off_ProducesNoEmotionConfig()
        {
            Assert.That(RoomConnectionRuntimeAdapter.MapEmotionConfig(EmotionDetectionMode.Off), Is.Null);
        }

        // Character provider discovery (drives the room-connect resolver)

        [Test]
        public void CharacterProvider_NoSource_ResolvesOff()
        {
            var go = new GameObject(nameof(CharacterProvider_NoSource_ResolvesOff));
            go.SetActive(false);
            try
            {
                var character = go.AddComponent<ConvaiCharacter>();
                character.Configure("char-1", "Char 1");

                Assert.That(((IConvaiCharacterAgent)character).EmotionDetectionMode,
                    Is.EqualTo(EmotionDetectionMode.Off));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void CharacterProvider_WithRegisteredSource_ResolvesSourceMode()
        {
            var go = new GameObject(nameof(CharacterProvider_WithRegisteredSource_ResolvesSourceMode));
            go.SetActive(false);
            try
            {
                var character = go.AddComponent<ConvaiCharacter>();
                character.Configure("char-1", "Char 1");

                go.AddComponent<EmbodimentContext>()
                    .Provide<IEmotionDetectionModeSource>(new StubModeSource(EmotionDetectionMode.Accurate));

                Assert.That(((IConvaiCharacterAgent)character).EmotionDetectionMode,
                    Is.EqualTo(EmotionDetectionMode.Accurate));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void CharacterProvider_IgnoresNestedCharacterSource()
        {
            var parentGo = new GameObject(nameof(CharacterProvider_IgnoresNestedCharacterSource));
            parentGo.SetActive(false);
            try
            {
                var parentCharacter = parentGo.AddComponent<ConvaiCharacter>();
                parentCharacter.Configure("parent-char", "Parent");

                var childGo = new GameObject("nested-character");
                childGo.transform.SetParent(parentGo.transform);

                var childCharacter = childGo.AddComponent<ConvaiCharacter>();
                childCharacter.Configure("child-char", "Child");
                childGo.AddComponent<EmbodimentContext>()
                    .Provide<IEmotionDetectionModeSource>(new StubModeSource(EmotionDetectionMode.Accurate));

                Assert.That(((IConvaiCharacterAgent)parentCharacter).EmotionDetectionMode,
                    Is.EqualTo(EmotionDetectionMode.Off));
                Assert.That(((IConvaiCharacterAgent)childCharacter).EmotionDetectionMode,
                    Is.EqualTo(EmotionDetectionMode.Accurate));
            }
            finally
            {
                Object.DestroyImmediate(parentGo);
            }
        }

        private sealed class StubModeSource : IEmotionDetectionModeSource
        {
            public StubModeSource(EmotionDetectionMode mode) => EmotionDetectionMode = mode;
            public EmotionDetectionMode EmotionDetectionMode { get; }
        }
    }
}
