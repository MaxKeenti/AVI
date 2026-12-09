using System;
using System.Collections;
using Convai.Domain.Abstractions;
using Convai.Domain.Logging;
using Convai.Domain.Types;
using Convai.Runtime.Core.DependencyInjection;
using Convai.Runtime.Logging;
using Convai.Runtime.Permissions;
using Convai.Runtime.Room;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Convai.Runtime.UI.Settings
{
    public class MicrophoneTestController : MonoBehaviour, IInjectable<IConvaiSceneServices>
    {
        private const string WAITING_FOR_RECORDING = "Waiting for recording...";
        private const string RECORDING = "Recording...";
        private const string PLAYING = "Playing...";
        private const string NO_MICROPHONE_DETECTED = "No Microphone Detected";
        private const string MICROPHONE_PERMISSION_DENIED = "Microphone Permission Denied";
        private const string MICROPHONE_TEST_NOT_SUPPORTED = "Microphone test not supported on WebGL";
        private const string MICROPHONE_OFF_FOR_SESSION = "Microphone Is Off In This Session";
        private const string BUTTON_TEXT_RECORD = "Record";
        private const string BUTTON_TEXT_STOP = "Stop";
        private const int RECORDING_LENGTH = 10;
        private const int FREQUENCY = 44100;

        private static readonly Color COLOR_BUTTON_RECORDING = Color.red;
        private static readonly Color COLOR_BUTTON_IDLE = Color.green;
        private static readonly Color COLOR_TEXT_RECORDING = Color.white;
        private static readonly Color COLOR_TEXT_IDLE = new(0.14f, 0.14f, 0.14f);

        [SerializeField] private TextMeshProUGUI recordStatusText;
        [SerializeField] private Button recordButton;
        [SerializeField] private RectTransform waveVisualizerUI;
        [SerializeField] private RectTransform waveVisualizerBackground;

        private readonly float[] _clipSampleData = new float[1024];
        private readonly float _waveMultiplier = 500;
        private AudioSource _audioSource;
        private Image _buttonImage;
        private TextMeshProUGUI _buttonText;
        private bool _isRecording;
        private IMicrophoneDeviceService _microphoneDevices;
        private IConvaiPermissionService _permissionService;
        private Coroutine _playAudioCoroutine;

        private AudioClip _recording;
        private AudioClip _playbackClip;
        private string _recordingDevice;
        private Button _listeningButton;
        private int _enableGeneration;
        private ConvaiRoomManager _room;
        private ConvaiRoomManager _sessionRoom;

        // A text-only session must not make the platform ask for the microphone, and this test would:
        // it requests the permission when shown and records when pressed.
        // The injected room counts when it is not observed yet, so the answer does not depend on what
        // ran first: the status can be initialized before the room is observed.
        private bool IsMicrophoneAllowedInSession
        {
            get
            {
                ConvaiRoomManager room = _room != null ? _room : _sessionRoom;
                return room == null || room.IsMicrophoneAllowed;
            }
        }

        private void OnDisable() => Cleanup();
        private void OnDestroy() => Cleanup();

        private void Cleanup()
        {
            ConvaiSceneComponents.Unregister(this);
            _enableGeneration++;
            ObserveRoom(null);
#if !UNITY_WEBGL || UNITY_EDITOR
            if (_listeningButton != null) _listeningButton.onClick.RemoveListener(OnRecordButtonClicked);
#endif
            _listeningButton = null;
            StopPlayback();
#if !UNITY_WEBGL || UNITY_EDITOR
            if (_isRecording && _recordingDevice != null) Microphone.End(_recordingDevice);
#endif
            _isRecording = false;
            _recordingDevice = null;
            ReleaseOwnedClips();
        }

        private void StopPlayback()
        {
            if (_playAudioCoroutine != null) StopCoroutine(_playAudioCoroutine);
            _playAudioCoroutine = null;
            if (_audioSource != null && (_audioSource.clip == _recording || _audioSource.clip == _playbackClip))
            {
                _audioSource.Stop();
                _audioSource.clip = null;
            }
        }

        private void ReleaseOwnedClips()
        {
            AudioClip recording = _recording;
            AudioClip playback = _playbackClip;
            _recording = null;
            _playbackClip = null;
            DestroyOwnedClip(recording);
            if (playback != recording) DestroyOwnedClip(playback);
        }

        private static void DestroyOwnedClip(AudioClip clip)
        {
            if (clip == null) return;
            if (UnityEngine.Application.isPlaying) Destroy(clip);
            else DestroyImmediate(clip);
        }

        private void OnEnable()
        {
            _enableGeneration++;
#if UNITY_WEBGL && !UNITY_EDITOR
            // Microphone recording/playback is not supported on WebGL.
            recordStatusText.text = MICROPHONE_TEST_NOT_SUPPORTED;
            recordButton.interactable = false;
            return;
#else
            // Injection sets the room before it initializes the status, which asks the platform for
            // permission unless the room says the session is text-only.
            ConvaiSceneComponents.Register(this);
            ObserveRoom(_sessionRoom);
            CacheButtonComponents();
            recordButton.onClick.AddListener(OnRecordButtonClicked);
            _listeningButton = recordButton;
            InitializeRecordStatusText();
            InitializeAudioSource();
            UpdateButtonAppearance(false);
#endif
        }

        void IInjectable<IConvaiSceneServices>.InjectDependencies(IConvaiSceneServices services)
        {
            ConvaiRoomManager room = services.Manager != null ? services.Manager.RoomManager : null;
            if (ReferenceEquals(_permissionService, services.Permissions) && ReferenceEquals(_sessionRoom, room) &&
                ReferenceEquals(_microphoneDevices, services.MicrophoneDevices))
                return;

            _permissionService = services.Permissions;
            _microphoneDevices = services.MicrophoneDevices;
            _sessionRoom = room;
            if (!isActiveAndEnabled) return;

            ObserveRoom(room);
#if !UNITY_WEBGL || UNITY_EDITOR
            if (recordStatusText != null)
                InitializeRecordStatusText();
#endif
        }

        /// <summary>Follows <paramref name="room" />'s microphone setting while this panel is shown; null stops.</summary>
        private void ObserveRoom(ConvaiRoomManager room)
        {
            if (ReferenceEquals(_room, room)) return;

            if (_room != null) _room.MicrophoneAllowedChanged -= OnSessionMicrophoneAllowedChanged;
            _room = room;
            if (_room != null) _room.MicrophoneAllowedChanged += OnSessionMicrophoneAllowedChanged;
        }

        private void OnSessionMicrophoneAllowedChanged(bool allowed)
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            // A recording under way when the session became text-only is dropped, not played back.
            if (!allowed && _isRecording)
            {
                if (_recordingDevice != null) Microphone.End(_recordingDevice);
                _isRecording = false;
                _recordingDevice = null;
                ReleaseOwnedClips();
                UpdateButtonAppearance(false);
            }

            if (isActiveAndEnabled && recordStatusText != null)
                InitializeRecordStatusText();
#endif
        }

        private void CacheButtonComponents()
        {
            _buttonImage = recordButton.GetComponent<Image>();
            _buttonText = recordButton.GetComponentInChildren<TextMeshProUGUI>();
        }

        private void UpdateButtonAppearance(bool isRecording)
        {
            if (_buttonImage != null) _buttonImage.color = isRecording ? COLOR_BUTTON_RECORDING : COLOR_BUTTON_IDLE;

            if (_buttonText != null)
            {
                _buttonText.text = isRecording ? BUTTON_TEXT_STOP : BUTTON_TEXT_RECORD;
                _buttonText.color = isRecording ? COLOR_TEXT_RECORDING : COLOR_TEXT_IDLE;
            }
        }

        private void InitializeAudioSource()
        {
            if (!TryGetComponent(out _audioSource)) _audioSource = gameObject.AddComponent<AudioSource>();
        }

#if !UNITY_WEBGL || UNITY_EDITOR

        private void InitializeRecordStatusText()
        {
            bool allowedInSession = IsMicrophoneAllowedInSession;
            if (recordButton != null) recordButton.interactable = allowedInSession;
            if (!allowedInSession)
            {
                recordStatusText.text = MICROPHONE_OFF_FOR_SESSION;
                return;
            }

            if (_microphoneDevices == null || _microphoneDevices.GetAvailableDevices().Count == 0)
            {
                recordStatusText.text = NO_MICROPHONE_DETECTED;
                return;
            }

            if (_permissionService == null)
                recordStatusText.text = MICROPHONE_PERMISSION_DENIED;
            else if (MicrophoneAccessRules.AllowsCapture(_permissionService.GetMicrophoneAccess()))
                recordStatusText.text = WAITING_FOR_RECORDING;
            else
            {
                int generation = _enableGeneration;
                _permissionService.RequestMicrophoneAccess(access =>
                {
                    if (this != null && isActiveAndEnabled && generation == _enableGeneration && recordStatusText != null)
                        recordStatusText.text = MicrophoneAccessRules.AllowsCapture(access)
                            ? WAITING_FOR_RECORDING
                            : MICROPHONE_PERMISSION_DENIED;
                });
            }
        }

        private void OnRecordButtonClicked()
        {
            if (_isRecording)
                StopRecording();
            else
                StartRecording();
        }

        private void StartRecording()
        {
            if (!IsMicrophoneAllowedInSession) return;
            if (_permissionService == null ||
                !MicrophoneAccessRules.AllowsCapture(_permissionService.GetMicrophoneAccess())) return;

            SettingsPanel panel = GetComponentInParent<SettingsPanel>(true);
            if (panel == null || _microphoneDevices == null ||
                !_microphoneDevices.TryResolveDeviceId(panel.SelectedMicrophoneDeviceId, out ConvaiMicrophoneDevice device))
                return;
            StopPlayback();
            ReleaseOwnedClips();

            waveVisualizerUI.sizeDelta = new Vector2(2, waveVisualizerUI.sizeDelta.y);
            _audioSource.Stop();
            _audioSource.clip = null;
            _recordingDevice = device.Name;
            _recording = Microphone.Start(_recordingDevice, false, RECORDING_LENGTH, FREQUENCY);
            _isRecording = _recording != null;
            recordStatusText.text = _isRecording ? RECORDING : WAITING_FOR_RECORDING;
            UpdateButtonAppearance(_isRecording);
        }

        private void StopRecording()
        {
            if (!_isRecording || _recordingDevice == null) return;
            int position = Microphone.GetPosition(_recordingDevice);
            Microphone.End(_recordingDevice);
            _isRecording = false;
            _recordingDevice = null;
            _audioSource.clip = _recording;
            TrimAudio(position);
            recordStatusText.text = PLAYING;
            UpdateButtonAppearance(false);
            _playAudioCoroutine = StartCoroutine(PlayAudio());
        }

        private IEnumerator PlayAudio()
        {
            _audioSource.Play();
            while (_audioSource.isPlaying)
            {
                ShowAudioSourceAudioWaves();
                yield return null;
            }

            _playAudioCoroutine = null;
            recordStatusText.text = WAITING_FOR_RECORDING;
            waveVisualizerUI.sizeDelta = new Vector2(2, waveVisualizerUI.sizeDelta.y);
        }

        private void TrimAudio(int micRecordLastPosition)
        {
            if (_audioSource.clip == null || micRecordLastPosition <= 0) return;

            AudioClip tempAudioClip = _audioSource.clip;
            int channels = tempAudioClip.channels;
            int position = Mathf.Min(micRecordLastPosition, tempAudioClip.samples);
            float[] samplesArray = new float[position * channels];
            tempAudioClip.GetData(samplesArray, 0);

            int samplesToRemove = Mathf.RoundToInt(0.5f * tempAudioClip.frequency) * channels;

            if (samplesToRemove >= samplesArray.Length)
            {
                ConvaiLogger.Warning(
                    "Recording is too short to remove 0.5 seconds. Keeping original clip.",
                    LogCategory.Audio);
                return;
            }

            float[] trimmedSamplesArray = new float[samplesArray.Length - samplesToRemove];
            Array.Copy(samplesArray, samplesToRemove, trimmedSamplesArray, 0, trimmedSamplesArray.Length);

            var newClip = AudioClip.Create("RecordedSound", trimmedSamplesArray.Length / channels, channels, tempAudioClip.frequency,
                false);
            newClip.SetData(trimmedSamplesArray, 0);
            _audioSource.clip = newClip;
            ReleaseOwnedClips();
            _playbackClip = newClip;
        }

        private void ShowAudioSourceAudioWaves()
        {
            _audioSource.GetSpectrumData(_clipSampleData, 0, FFTWindow.Rectangular);
            float sum = 0;
            for (int i = 0; i < _clipSampleData.Length; i++) sum += _clipSampleData[i];
            float currentAverageVolume = sum * _waveMultiplier;
            Vector2 size = waveVisualizerUI.sizeDelta;
            size.x = currentAverageVolume;
            size.x = Mathf.Clamp(size.x, 2, waveVisualizerBackground.sizeDelta.x);
            waveVisualizerUI.sizeDelta = size;
        }

#endif
    }
}
