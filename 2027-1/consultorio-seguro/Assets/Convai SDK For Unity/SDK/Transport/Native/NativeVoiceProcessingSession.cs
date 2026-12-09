using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;
using UnityEngine;

namespace Convai.Transport.Native
{
    internal sealed class NativeVoiceProcessingSession : IDisposable
    {
        private bool _isActive;

        public bool SupportsRouteMonitoring
        {
            get
            {
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>
        ///     Completes once the session entered by <see cref="Start" /> has finished switching, or the wait timed
        ///     out, failed, or the session was stopped. Already complete where <see cref="Start" /> applies
        ///     synchronously (iOS, Editor, desktop). Continuations run asynchronously.
        /// </summary>
        public Task WhenSettled
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return _androidHold?.Settled ?? Task.CompletedTask;
#else
                return Task.CompletedTask;
#endif
            }
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        // One worker for the process: the communication mode is device-wide state shared by every session, and the
        // jobs of consecutive sessions must run in order. Created on the main thread on first use.
        private static AndroidCommunicationModeWorker _androidWorker;
        private AndroidCommunicationModeWorker.Hold _androidHold;
#endif

        public void Start()
        {
            if (_isActive)
                return;

            bool started = true;
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                started = StartAndroid();
#elif UNITY_IOS && !UNITY_EDITOR
                started = StartIos();
#endif
            }
            catch (Exception ex)
            {
                started = false;
                ConvaiLogger.Warning($"Failed to enable mobile voice processing for AEC: {ex.Message}", LogCategory.Audio);
            }

            _isActive = started;
        }

        public void Stop()
        {
            if (!_isActive)
                return;

            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                StopAndroid();
#elif UNITY_IOS && !UNITY_EDITOR
                StopIos();
#endif
            }
            catch (Exception ex)
            {
                ConvaiLogger.Warning($"Failed to restore mobile audio session after AEC: {ex.Message}", LogCategory.Audio);
            }
            finally
            {
                _isActive = false;
            }
        }

        public void Dispose()
        {
            Stop();
        }

        /// <summary>
        ///     Starts entering the voice-processing session ahead of any capture and holds it until the returned lease
        ///     is disposed. A capture started meanwhile shares the session, so it settles without switching again.
        ///     Only Android needs this (its switch is asynchronous); returns null elsewhere. Main thread only.
        /// </summary>
        public static IDisposable BeginPreparation()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            AndroidCommunicationModeWorker worker = GetAndroidWorker();
            return worker == null ? null : new AndroidPreparation(worker.Acquire());
#else
            return null;
#endif
        }

        /// <summary>
        ///     Returns the current audio route signature without blocking. On Android the route is read on the audio
        ///     worker, so this returns the latest value read since <see cref="Start" /> settled (false until then) and
        ///     requests a fresh one for a later call.
        /// </summary>
        public bool TryGetRouteSignature(out int signature)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (_androidHold == null)
            {
                signature = 0;
                return false;
            }

            return _androidHold.TryGetRouteSignature(out signature);
#elif UNITY_IOS && !UNITY_EDITOR
            signature = GetIosRouteSignature();
            return true;
#else
            signature = 0;
            return true;
#endif
        }

        /// <summary>Describes a signature returned by <see cref="TryGetRouteSignature" /> for diagnostics.</summary>
        public static string DescribeRouteSignature(int signature)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return AndroidCommunicationModeWorker.DescribeRoute(signature);
#else
            return $"0x{signature:X}";
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private bool StartAndroid()
        {
            AndroidCommunicationModeWorker worker = GetAndroidWorker();
            if (worker == null)
                return false;

            _androidHold = worker.Acquire();
            return true;
        }

        private static AndroidCommunicationModeWorker GetAndroidWorker() =>
            _androidWorker ??= CreateAndroidWorker();

        private sealed class AndroidPreparation : IDisposable
        {
            private readonly AndroidCommunicationModeWorker.Hold _hold;

            public AndroidPreparation(AndroidCommunicationModeWorker.Hold hold) => _hold = hold;

            // Hold.Release is idempotent.
            public void Dispose() => _hold.Release();
        }

        private void StopAndroid()
        {
            AndroidCommunicationModeWorker.Hold hold = _androidHold;
            _androidHold = null;
            hold?.Release();
        }

        // getSystemService does not wait on the audio service, so the lookup can stay on the main thread.
        // AndroidJavaObject holds a JNI global reference, so the worker can call it after attaching.
        private static AndroidCommunicationModeWorker CreateAndroidWorker()
        {
            using var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using AndroidJavaObject activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
            if (activity == null)
                return null;

            AndroidJavaObject audioManager = activity.Call<AndroidJavaObject>("getSystemService", "audio");
            if (audioManager == null)
                return null;

            return new AndroidCommunicationModeWorker(
                new JniAudioManager(audioManager),
                static () => AndroidJNI.AttachCurrentThread() == 0,
                static () => AndroidJNI.DetachCurrentThread());
        }

        private sealed class JniAudioManager : IAndroidAudioManager
        {
            private readonly AndroidJavaObject _audioManager;

            public JniAudioManager(AndroidJavaObject audioManager) => _audioManager = audioManager;

            public int GetMode() => _audioManager.Call<int>("getMode");
            public void SetMode(int mode) => _audioManager.Call("setMode", mode);
            public bool IsSpeakerphoneOn() => _audioManager.Call<bool>("isSpeakerphoneOn");
            public void SetSpeakerphoneOn(bool on) => _audioManager.Call("setSpeakerphoneOn", on);
            public bool IsBluetoothScoOn() => _audioManager.Call<bool>("isBluetoothScoOn");
            public bool IsBluetoothA2dpOn() => _audioManager.Call<bool>("isBluetoothA2dpOn");
            public bool IsWiredHeadsetOn() => _audioManager.Call<bool>("isWiredHeadsetOn");
        }
#endif

#if UNITY_IOS && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern bool Convai_AecVoiceProcessingSession_Begin();

        [DllImport("__Internal")]
        private static extern void Convai_AecVoiceProcessingSession_End();

        [DllImport("__Internal")]
        private static extern int Convai_AecVoiceProcessingSession_GetRouteSignature();

        private static bool StartIos()
        {
            if (!Convai_AecVoiceProcessingSession_Begin())
            {
                ConvaiLogger.Warning("iOS voice-processing session could not be enabled for AEC.", LogCategory.Audio);
                return false;
            }

            return true;
        }

        private static void StopIos()
        {
            Convai_AecVoiceProcessingSession_End();
        }

        private static int GetIosRouteSignature() => Convai_AecVoiceProcessingSession_GetRouteSignature();
#endif
    }
}
