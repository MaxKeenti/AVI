using Convai.Editor.Inspectors;
using Convai.Runtime.Room;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Convai.Tests.EditMode.Editor
{
    /// <summary>
    ///     The Listening card is collapsed by default, so its one-line summary is the only place a room that
    ///     never opens the microphone can say so.
    /// </summary>
    internal sealed class ListeningSummaryMicrophoneTests
    {
        private GameObject _host;

        [SetUp]
        public void SetUp() => _host = new GameObject("Listening Summary Room");

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_host);

        [Test]
        public void ATextOnlyRoom_SaysTheMicrophoneIsOff()
        {
            var serialized = new SerializedObject(_host.AddComponent<ConvaiRoomManager>());
            var properties = new ConvaiRoomControlProperties
            {
                TurnTakingOptions = serialized.FindProperty("_turnTakingOptions")
            };
            Assert.That(ConvaiRoomControlInspectorView.ListeningSummary(properties), Is.EqualTo("Defaults"));

            SerializedProperty allowMicrophone = properties.TurnTakingOptions
                .FindPropertyRelative("<LocalAudioPolicy>k__BackingField")
                .FindPropertyRelative("<AllowMicrophone>k__BackingField");
            Assert.That(allowMicrophone, Is.Not.Null, "The policy serializes its AllowMicrophone field.");
            Assert.That(allowMicrophone.boolValue, Is.True, "A new room allows the microphone.");
            allowMicrophone.boolValue = false;

            Assert.That(ConvaiRoomControlInspectorView.ListeningSummary(properties), Is.EqualTo("Microphone Off"));
        }
    }
}
