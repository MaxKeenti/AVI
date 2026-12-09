using System;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#elif UNITY_IOS && !UNITY_EDITOR
using UnityEngine;
#endif

namespace Convai.Runtime.Vision.Sources.Internal
{
    /// <summary>How the user answered a camera permission request.</summary>
    internal enum CameraPermissionAnswer
    {
        Granted,
        Denied,

        // Android: denied for good (or twice on newer versions); only the system settings can grant it now.
        DeniedAndDontAskAgain,

        // Android: the dialog was put away without a choice.
        Dismissed
    }

    /// <summary>Asks the platform for camera access. Tests replace it to answer on cue.</summary>
    internal interface ICameraPermissionRequester
    {
        public bool IsGranted { get; }

        /// <summary>Shows the platform request. <paramref name="answer" /> is called once, whenever the user answers.</summary>
        public void Request(Action<CameraPermissionAnswer> answer);
    }

    internal sealed class PlatformCameraPermissionRequester : ICameraPermissionRequester
    {
        public static readonly PlatformCameraPermissionRequester Instance = new();

#if UNITY_ANDROID && !UNITY_EDITOR
        public bool IsGranted => Permission.HasUserAuthorizedPermission(Permission.Camera);

        public void Request(Action<CameraPermissionAnswer> answer)
        {
            var callbacks = new PermissionCallbacks();
            callbacks.PermissionGranted += _ => answer(CameraPermissionAnswer.Granted);
            callbacks.PermissionDenied += _ => answer(CameraPermissionAnswer.Denied);
            callbacks.PermissionDeniedAndDontAskAgain += _ => answer(CameraPermissionAnswer.DeniedAndDontAskAgain);
            callbacks.PermissionRequestDismissed += _ => answer(CameraPermissionAnswer.Dismissed);
            Permission.RequestUserPermission(Permission.Camera, callbacks);
        }
#elif UNITY_IOS && !UNITY_EDITOR
        public bool IsGranted => UnityEngine.Application.HasUserAuthorization(UserAuthorization.WebCam);

        // iOS reports only granted or not: a dismissed prompt reads as denied.
        public void Request(Action<CameraPermissionAnswer> answer) =>
            UnityEngine.Application.RequestUserAuthorization(UserAuthorization.WebCam).completed += _ =>
                answer(IsGranted ? CameraPermissionAnswer.Granted : CameraPermissionAnswer.Denied);
#else
        // Desktop players and the Editor: the operating system asks, if at all, when the device opens.
        public bool IsGranted => true;

        public void Request(Action<CameraPermissionAnswer> answer) => answer(CameraPermissionAnswer.Granted);
#endif
    }
}
