using System;
using Convai.Domain.Abstractions;
using Convai.Runtime.Permissions;
using NUnit.Framework;
using UnityEngine;

namespace Convai.Tests.EditMode.Runtime
{
    /// <summary>
    ///     What the permission service answers for the microphone's access: the decision behind
    ///     <see cref="IConvaiPermissionService.GetMicrophoneAccess" />, which answers let capture go ahead, and how
    ///     the service notes that it asked.
    /// </summary>
    public class MicrophoneAccessRulesTests
    {
        private bool _hadNote;

        [SetUp]
        public void SetUp()
        {
            _hadNote = PlayerPrefs.HasKey(ConvaiPermissionService.RequestedBeforeKey);
            PlayerPrefs.DeleteKey(ConvaiPermissionService.RequestedBeforeKey);
        }

        [TearDown]
        public void TearDown()
        {
            if (_hadNote) PlayerPrefs.SetInt(ConvaiPermissionService.RequestedBeforeKey, 1);
            else PlayerPrefs.DeleteKey(ConvaiPermissionService.RequestedBeforeKey);
            PlayerPrefs.Save();
        }

        // granted, requestedBefore, hasMicrophone
        [TestCase(true, false, true, MicrophoneAccess.Granted)]
        [TestCase(true, true, true, MicrophoneAccess.Granted)]
        [TestCase(true, false, false, MicrophoneAccess.NoMicrophone,
            Description = "A desktop with nothing plugged in: no permission is read there and nothing was asked.")]
        [TestCase(true, true, false, MicrophoneAccess.NoMicrophone,
            Description = "A permitted app with nothing plugged in.")]
        [TestCase(false, false, true, MicrophoneAccess.NotRequested)]
        [TestCase(false, true, true, MicrophoneAccess.Denied,
            Description = "Asked before and still not granted: refused.")]
        [TestCase(false, false, false, MicrophoneAccess.NotRequested,
            Description = "The permission comes first: a phone lists no microphone until it is granted.")]
        [TestCase(false, true, false, MicrophoneAccess.Denied)]
        public void ThePlatformsFacts_BecomeOneAnswer(
            bool granted, bool requestedBefore, bool hasMicrophone, MicrophoneAccess expected) =>
            Assert.That(MicrophoneAccessRules.Resolve(granted, requestedBefore, () => hasMicrophone),
                Is.EqualTo(expected));

        [TestCase(false)]
        [TestCase(true)]
        public void TheMicrophonesAreListed_OnlyOnceThePermissionIsGranted(bool requestedBefore)
        {
            int listed = 0;
            Func<bool> hasMicrophone = () =>
            {
                listed++;
                return true;
            };

            MicrophoneAccessRules.Resolve(false, requestedBefore, hasMicrophone);
            Assert.That(listed, Is.Zero, "Listing costs an allocation, and a phone lists none before the grant.");

            MicrophoneAccessRules.Resolve(true, requestedBefore, hasMicrophone);
            Assert.That(listed, Is.EqualTo(1));
        }

        [TestCase(MicrophoneAccessRules.BrowserUnknown, MicrophoneAccess.Unknown)]
        [TestCase(MicrophoneAccessRules.BrowserNotRequested, MicrophoneAccess.NotRequested)]
        [TestCase(MicrophoneAccessRules.BrowserGranted, MicrophoneAccess.Granted)]
        [TestCase(MicrophoneAccessRules.BrowserDenied, MicrophoneAccess.Denied)]
        [TestCase(MicrophoneAccessRules.BrowserNoMicrophone, MicrophoneAccess.NoMicrophone)]
        [TestCase(MicrophoneAccessRules.BrowserUnavailable, MicrophoneAccess.Unavailable)]
        [TestCase(99, MicrophoneAccess.Unknown, Description = "A code from a newer bridge reads as not known.")]
        [TestCase(-1, MicrophoneAccess.Unknown)]
        public void TheBrowsersCode_BecomesTheSameAnswer(int state, MicrophoneAccess expected) =>
            Assert.That(MicrophoneAccessRules.FromBrowser(state), Is.EqualTo(expected));

        [Test]
        public void TheBridgesCodes_AreTheEnumsValues()
        {
            // The JavaScript test of the bridge is handed the enum's names and values by
            // WebGLMicrophonePermissionBridgeTests; this ties the constants the service reads to the same enum.
            foreach (MicrophoneAccess access in Enum.GetValues(typeof(MicrophoneAccess)))
                Assert.That(MicrophoneAccessRules.FromBrowser((int)access), Is.EqualTo(access));
        }

        [TestCase(MicrophoneAccess.Granted, true)]
        [TestCase(MicrophoneAccess.NoMicrophone, true,
            Description = "Permission is not the obstacle: opening the microphone reports what is missing.")]
        [TestCase(MicrophoneAccess.Unavailable, true)]
        [TestCase(MicrophoneAccess.Unknown, false,
            Description = "A browser settles an unknown permission only when asked, so it is requested.")]
        [TestCase(MicrophoneAccess.NotRequested, false)]
        [TestCase(MicrophoneAccess.Denied, false,
            Description = "Android asks a second time, so a refusal is requested once more.")]
        public void OnlyAnAnswerThePermissionNoLongerBlocks_AllowsCapture(MicrophoneAccess access, bool allowed) =>
            Assert.That(MicrophoneAccessRules.AllowsCapture(access), Is.EqualTo(allowed));

        [Test]
        public void TheServiceNotesThatItAsked_UnderItsDocumentedKey()
        {
            Assert.That(ConvaiPermissionService.RequestedBefore, Is.False);

            ConvaiPermissionService.RememberRequest();

            Assert.That(ConvaiPermissionService.RequestedBefore, Is.True);
            Assert.That(PlayerPrefs.GetInt("convai.microphone_permission_requested", 0), Is.EqualTo(1),
                "The key is named in the interface's documentation and in the CHANGELOG.");

            ConvaiPermissionService.RememberRequest();
            Assert.That(ConvaiPermissionService.RequestedBefore, Is.True, "Asking again keeps the note.");
        }
    }
}
