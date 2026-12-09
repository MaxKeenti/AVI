using System;
using Convai.Domain.Abstractions;
using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AOT;
using Convai.Domain.Logging;
using Convai.Runtime.Logging;
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

#if UNITY_IOS || UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
using System.Collections;
#endif

namespace Convai.Runtime.Permissions
{
    /// <summary>
    ///     Platform-agnostic permission service for audio and related capabilities.
    ///     Implements the shared IConvaiPermissionService interface for cross-assembly compatibility.
    /// </summary>
    internal class ConvaiPermissionService : IConvaiPermissionService
    {
        /// <summary>
        ///     Where the service notes that it asked for the microphone. Android, iOS and macOS only say whether the
        ///     permission is granted, so this is what tells "not asked yet" from "refused".
        /// </summary>
        internal const string RequestedBeforeKey = "convai.microphone_permission_requested";

        /// <summary>Whether the service has asked for the microphone before, in this or an earlier run.</summary>
        internal static bool RequestedBefore => PlayerPrefs.GetInt(RequestedBeforeKey, 0) != 0;

        /// <summary>Notes, for later runs too, that the service asked for the microphone.</summary>
        internal static void RememberRequest()
        {
            if (RequestedBefore) return;

            PlayerPrefs.SetInt(RequestedBeforeKey, 1);
            PlayerPrefs.Save();
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        // One callback per request in flight; the bridge answers requests in the order they were made.
        private static readonly Queue<Action<MicrophoneAccess>> PendingBrowserRequests = new();

        public ConvaiPermissionService()
        {
            // The browser answers a permission query later, so ask now: by the time anything reads the
            // permission, the answer is usually in.
            ConvaiWebGLMicrophonePermission_State();
        }
#endif

        /// <inheritdoc />
        public MicrophoneAccess GetMicrophoneAccess()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return MicrophoneAccessRules.FromBrowser(ConvaiWebGLMicrophonePermission_Access());
#else
            return MicrophoneAccessRules.Resolve(
                IsPlatformPermissionGranted(),
                RequestedBefore,
                () => Microphone.devices.Length > 0);
#endif
        }

        /// <inheritdoc />
        public void RequestMicrophoneAccess(Action<MicrophoneAccess> callback)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            // The bridge answers every request it accepts exactly once, in order, and never throws into the
            // player, so the queue and the answers stay paired.
            PendingBrowserRequests.Enqueue(callback);
            ConvaiWebGLMicrophonePermission_Request(OnBrowserAnswered);
#else
            RequestFromPlatform(_ => callback?.Invoke(GetMicrophoneAccess()));
#endif
        }

#if !UNITY_WEBGL || UNITY_EDITOR
        private static bool IsPlatformPermissionGranted()
        {
            // The Editor has no Android permission to read: there its request would never call back.
#if UNITY_ANDROID && !UNITY_EDITOR
            return Permission.HasUserAuthorizedPermission(Permission.Microphone);
#elif UNITY_IOS || UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
            return UnityEngine.Application.HasUserAuthorization(UserAuthorization.Microphone);
#else
            return true;
#endif
        }

        private static void RequestFromPlatform(Action<bool> callback)
        {
#if ((UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR) || UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
            // From here on a permission that is not granted was refused, not merely never asked for.
            RememberRequest();
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
            PermissionCallbacks permissionCallbacks = new();
            permissionCallbacks.PermissionGranted += str => callback?.Invoke(true);
            permissionCallbacks.PermissionDenied += str => callback?.Invoke(false);
            // A dialog put away without a choice is no grant, and the caller is still owed its answer.
            permissionCallbacks.PermissionRequestDismissed += str => callback?.Invoke(false);
            Permission.RequestUserPermission(Permission.Microphone, permissionCallbacks);
#elif UNITY_IOS || UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
            PermissionRequester.RequestMicrophone(callback);
#else
            callback?.Invoke(true);
#endif
        }
#endif

#if UNITY_WEBGL && !UNITY_EDITOR
        private delegate void BrowserAnswerCallback(int state);

        [MonoPInvokeCallback(typeof(BrowserAnswerCallback))]
        private static void OnBrowserAnswered(int state)
        {
            if (PendingBrowserRequests.Count == 0) return;

            Action<MicrophoneAccess> callback = PendingBrowserRequests.Dequeue();
            try
            {
                callback?.Invoke(MicrophoneAccessRules.FromBrowser(state));
            }
            catch (Exception exception)
            {
                // The caller's own code threw. Left alone it would surface in the page as an unhandled
                // promise rejection, and say nothing of where it came from.
                ConvaiLogger.Error(
                    $"[ConvaiPermissionService] A microphone access callback threw {exception.GetType().Name}: " +
                    $"{exception.Message}\n{exception.StackTrace}",
                    LogCategory.SDK);
            }
        }

        // The page's permission alone: what the last request found wrong with the microphone is not part of it.
        [DllImport("__Internal")]
        private static extern int ConvaiWebGLMicrophonePermission_State();

        // The permission and what the last request found, as one MicrophoneAccess value.
        [DllImport("__Internal")]
        private static extern int ConvaiWebGLMicrophonePermission_Access();

        [DllImport("__Internal")]
        private static extern void ConvaiWebGLMicrophonePermission_Request(BrowserAnswerCallback callback);
#endif

#if UNITY_IOS || UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
        private sealed class PermissionRequester : MonoBehaviour
        {
            public static void RequestMicrophone(Action<bool> callback)
            {
                if (UnityEngine.Application.HasUserAuthorization(UserAuthorization.Microphone))
                {
                    callback?.Invoke(true);
                    return;
                }

                GameObject go = new("ConvaiPermissionService");
                DontDestroyOnLoad(go);
                PermissionRequester requester = go.AddComponent<PermissionRequester>();
                requester.StartCoroutine(requester.RequestCoroutine(callback));
            }

            private IEnumerator RequestCoroutine(Action<bool> callback)
            {
                yield return UnityEngine.Application.RequestUserAuthorization(UserAuthorization.Microphone);
                bool granted = UnityEngine.Application.HasUserAuthorization(UserAuthorization.Microphone);
                try
                {
                    callback?.Invoke(granted);
                }
                finally
                {
                    Destroy(gameObject);
                }
            }
        }
#endif
    }
}
