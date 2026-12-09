using System.Reflection;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.UI.Settings;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;
using Convai.Domain.Abstractions;
using System;
using System.Collections.Generic;
using Convai.Domain.Types;

namespace Convai.Tests.EditMode.Presentation
{
    public class MicrophoneTestControllerTests
    {
        private GameObject _host;
        private MicrophoneTestController _controller;
        private AudioSource _source;

        [SetUp]
        public void SetUp()
        {
            _host = new GameObject("Microphone ownership fixture");
            _host.SetActive(false);
            _source = _host.AddComponent<AudioSource>();
            _controller = _host.AddComponent<MicrophoneTestController>();
            Set("_audioSource", _source);
        }

        [TearDown]
        public void TearDown() => UnityEngine.Object.DestroyImmediate(_host);

        [Test]
        public void TeardownReleasesBothOwnedClipsAndPreservesAnExternalClip()
        {
            AudioClip recording = AudioClip.Create("owned recording", 44100, 1, 44100, false);
            AudioClip playback = AudioClip.Create("owned playback", 22050, 1, 44100, false);
            AudioClip external = AudioClip.Create("external", 22050, 1, 44100, false);
            Set("_recording", recording);
            Set("_playbackClip", playback);
            _source.clip = external;
            Invoke("OnDisable");
            Invoke("OnDisable");
            Assert.That(recording == null, Is.True);
            Assert.That(playback == null, Is.True);
            Assert.That(_source.clip, Is.SameAs(external));
            UnityEngine.Object.DestroyImmediate(external);
        }

        [Test]
        public void TrimReplacesRecordingAndTeardownReleasesPlayback()
        {
            AudioClip recording = AudioClip.Create("owned recording", 48000, 2, 48000, false);
            Set("_recording", recording);
            _source.clip = recording;
            Invoke("TrimAudio", 48000);
            AudioClip playback = _source.clip;
            Assert.That(recording == null, Is.True);
            Assert.That(playback.samples, Is.EqualTo(24000));
            Assert.That(playback.frequency, Is.EqualTo(48000));
            Assert.That(playback.channels, Is.EqualTo(2));
            Invoke("OnDisable");
            Assert.That(playback == null, Is.True);
            Assert.That(_source.clip, Is.Null);
        }

        [Test]
        public void DisableRemovesOnlyTheOwnedButtonListener()
        {
            Button button = new GameObject("button", typeof(RectTransform)).AddComponent<Button>();
            button.transform.SetParent(_host.transform);
            var permission = new DeniedPermission();
            InjectPermission(permission);
            var method = typeof(MicrophoneTestController).GetMethod("OnRecordButtonClicked", BindingFlags.Instance | BindingFlags.NonPublic);
            button.onClick.AddListener((UnityAction)method.CreateDelegate(typeof(UnityAction), _controller));
            Set("_listeningButton", button);
            int externalCalls = 0;
            button.onClick.AddListener(() => externalCalls++);
            Invoke("OnDisable");
            button.onClick.Invoke();
            Assert.That(permission.Checks, Is.Zero);
            Assert.That(externalCalls, Is.EqualTo(1));
        }

        /// <summary>
        ///     A text-only session must not make the platform ask for the microphone. The test in the settings
        ///     panel would: it requests the permission when it is shown and records when its button is pressed.
        /// </summary>
        [Test]
        public void InATextOnlySession_TheTestAsksForNoPermissionAndCannotRecord()
        {
            var permission = new DeniedPermission();
            InjectPermission(permission);
            TMPro.TextMeshProUGUI status = AddChild<TMPro.TextMeshProUGUI>("status");
            Button button = AddChild<Button>("record");
            Set("recordStatusText", status);
            Set("recordButton", button);
            var room = AddChild<Convai.Runtime.Room.ConvaiRoomManager>("room");
            room.SetMicrophoneAllowed(false);
            Invoke("ObserveRoom", room);

            Invoke("InitializeRecordStatusText");
            Invoke("OnRecordButtonClicked");

            Assert.That(permission.Requests, Is.Zero, "No permission is requested for a session that may not listen.");
            Assert.That(permission.Checks, Is.Zero, "The press is refused before the permission is even read.");
            Assert.That(button.interactable, Is.False);
            Assert.That(status.text, Does.Contain("Off In This Session"));

            // Control: once the microphone is allowed, the same panel asks as it always has.
            room.SetMicrophoneAllowed(true);
            Invoke("InitializeRecordStatusText");
            Assert.That(button.interactable, Is.True);
            Assert.That(permission.Requests, Is.EqualTo(1));
        }

        /// <summary>
        ///     The status can be initialized before the panel observes its injected room. The room's answer has
        ///     to hold then too, or a text-only session gets one permission request.
        /// </summary>
        [Test]
        public void BeforeTheRoomIsObserved_ATextOnlySessionStillAsksForNoPermission()
        {
            var permission = new DeniedPermission();
            InjectPermission(permission);
            TMPro.TextMeshProUGUI status = AddChild<TMPro.TextMeshProUGUI>("status");
            Button button = AddChild<Button>("record");
            Set("recordStatusText", status);
            Set("recordButton", button);
            var room = AddChild<Convai.Runtime.Room.ConvaiRoomManager>("room");
            room.SetMicrophoneAllowed(false);
            Set("_sessionRoom", room);

            // What injection does on a shown panel, here before anything observed the room.
            Invoke("InitializeRecordStatusText");

            Assert.That(permission.Requests, Is.Zero);
            Assert.That(status.text, Does.Contain("Off In This Session"));
            Assert.That(button.interactable, Is.False);
        }

        [Test]
        public void OnEnable_InATextOnlySession_AsksForNoPermissionAndFollowsTheRoom()
        {
            var permission = new DeniedPermission();
            InjectPermission(permission);
            TMPro.TextMeshProUGUI status = AddChild<TMPro.TextMeshProUGUI>("status");
            Button button = AddChild<Button>("record");
            Set("recordStatusText", status);
            Set("recordButton", button);
            var room = AddChild<Convai.Runtime.Room.ConvaiRoomManager>("room");
            room.SetMicrophoneAllowed(false);
            Set("_sessionRoom", room);

            Invoke("OnEnable");

            Assert.That(permission.Requests, Is.Zero, "Showing the panel asks for nothing in a text-only session.");
            Assert.That(status.text, Does.Contain("Off In This Session"));
            Assert.That(button.interactable, Is.False);

            Set("_isRecording", true);
            room.SetMicrophoneAllowed(true);
            room.SetMicrophoneAllowed(false);
            Assert.That(Get<bool>("_isRecording"), Is.False, "The shown panel follows the room it resolved.");
            Invoke("OnDisable");
        }

        [Test]
        public void TheTestFollowsTheRoom_OnlyWhileItIsShown()
        {
            var room = AddChild<Convai.Runtime.Room.ConvaiRoomManager>("room");
            Invoke("ObserveRoom", room);
            Set("_isRecording", true);

            room.SetMicrophoneAllowed(false);
            Assert.That(Get<bool>("_isRecording"), Is.False,
                "A recording under way is dropped when the session becomes text-only.");

            Invoke("OnDisable");
            Set("_isRecording", true);
            room.SetMicrophoneAllowed(true);
            room.SetMicrophoneAllowed(false);
            Assert.That(Get<bool>("_isRecording"), Is.True, "A hidden panel no longer listens to the room.");
            Set("_isRecording", false);
        }

        private T AddChild<T>(string name) where T : Component
        {
            var child = new GameObject(name, typeof(RectTransform));
            child.transform.SetParent(_host.transform);
            return child.AddComponent<T>();
        }

        private T Get<T>(string field) => (T)typeof(MicrophoneTestController)
            .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_controller);

        private sealed class DeniedPermission : IConvaiPermissionService
        {
            public int Checks;
            public int Requests;
            public MicrophoneAccess GetMicrophoneAccess() { Checks++; return MicrophoneAccess.Denied; }
            public void RequestMicrophoneAccess(Action<MicrophoneAccess> callback) { Requests++; callback(MicrophoneAccess.Denied); }
        }

        private sealed class OneMicrophone : IMicrophoneDeviceService
        {
            private static readonly ConvaiMicrophoneDevice Device = new("Mic", "Mic", 0);
            public IReadOnlyList<ConvaiMicrophoneDevice> GetAvailableDevices() => new[] { Device };
            public ConvaiMicrophoneDevice ResolvePreferredDevice(string preferredDeviceId) => Device;
            public string ResolvePreferredDeviceId(string preferredDeviceId) => Device.Id;
            public int ResolvePreferredDeviceIndex(string preferredDeviceId) => Device.Index;
            public bool TryResolveDeviceId(string deviceId, out ConvaiMicrophoneDevice device)
            {
                device = Device;
                return deviceId == Device.Id;
            }
        }

        private void InjectPermission(IConvaiPermissionService permission) =>
            ((IInjectable<IConvaiSceneServices>)_controller).InjectDependencies(
                new ConvaiSceneServices(microphoneDevices: new OneMicrophone(), permissions: permission));

        private void Set(string field, object value) => typeof(MicrophoneTestController)
            .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(_controller, value);
        private void Invoke(string method, params object[] args) => typeof(MicrophoneTestController)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(_controller, args);
    }
}
