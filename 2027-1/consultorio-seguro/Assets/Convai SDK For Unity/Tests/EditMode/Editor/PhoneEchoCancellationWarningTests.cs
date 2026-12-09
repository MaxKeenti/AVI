using Convai.Editor.Inspectors;
using NUnit.Framework;
using UnityEditor;

namespace Convai.Tests.EditMode.Editor
{
    /// <summary>
    ///     The Listening card warns about Hands Free without echo cancellation only where it bites: a
    ///     phone build, where the character's voice comes out of the loudspeaker next to the microphone.
    /// </summary>
    internal sealed class PhoneEchoCancellationWarningTests
    {
        [TestCase(BuildTarget.Android)]
        [TestCase(BuildTarget.iOS)]
        public void APhoneListeningHandsFreeWithoutEchoCancellation_IsWarned(BuildTarget target)
        {
            Assert.IsTrue(ConvaiRoomControlInspectorView.NeedsPhoneEchoCancellationWarning(
                target, pushToTalk: false, echoCancellation: false));
        }

        [TestCase(BuildTarget.Android)]
        [TestCase(BuildTarget.iOS)]
        public void APhoneWithEchoCancellation_IsNotWarned(BuildTarget target)
        {
            Assert.IsFalse(ConvaiRoomControlInspectorView.NeedsPhoneEchoCancellationWarning(
                target, pushToTalk: false, echoCancellation: true));
        }

        [TestCase(BuildTarget.Android)]
        [TestCase(BuildTarget.iOS)]
        public void APhoneInPushToTalk_IsNotWarned(BuildTarget target)
        {
            Assert.IsFalse(ConvaiRoomControlInspectorView.NeedsPhoneEchoCancellationWarning(
                target, pushToTalk: true, echoCancellation: false),
                "The player holds the button while the character is quiet; the speaker is not in the way.");
        }

        [TestCase(BuildTarget.StandaloneWindows64)]
        [TestCase(BuildTarget.StandaloneOSX)]
        [TestCase(BuildTarget.WebGL)]
        public void OtherTargets_AreNotWarned(BuildTarget target)
        {
            Assert.IsFalse(ConvaiRoomControlInspectorView.NeedsPhoneEchoCancellationWarning(
                target, pushToTalk: false, echoCancellation: false),
                "Desktop and browser players usually wear headphones, and off stays the default there.");
        }
    }
}
