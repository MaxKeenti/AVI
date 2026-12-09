using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LiveKit.Editor
{
    /// <summary>The exact Java 17 dependency shipped with Unity v2.1.0 for FFI 0.12.80.</summary>
    public static class AndroidJarCompatibility
    {
        public const string FfiTag = "livekit-ffi/v0.12.80";
        public const string UpstreamCommit = "356bf5dfe079fd981cd514271b32d6cfe5d5516f";
        public const string Sha256 = "03ad4bb4c95034263d1c727a1d41e0293f5c4bf4a9445eef7e64ebeef99fa51f";
        public const string DownloadUrl = "https://media.githubusercontent.com/media/livekit/client-sdk-unity/" +
            UpstreamCommit + "/Runtime/Plugins/ffi-android-arm64/libwebrtc.jar";

        public static bool RequiredFor(string ffiTag) => string.Equals(ffiTag, FfiTag, StringComparison.Ordinal);

        public static bool IsVerified(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                using FileStream stream = File.OpenRead(path);
                using SHA256 sha = SHA256.Create();
                var hash = new StringBuilder(64);
                foreach (byte value in sha.ComputeHash(stream)) hash.Append(value.ToString("x2"));
                return string.Equals(hash.ToString(), Sha256, StringComparison.Ordinal);
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        public static void Verify(string path)
        {
            if (!IsVerified(path))
                throw new InvalidDataException("The Android Java dependency does not match the pinned Unity v2.1.0 SHA-256. Refusing to install.");
        }

        /// <summary>Verify before touching the destination. Unverified downloads can never be imported.</summary>
        public static string InstallVerified(string downloadedPath, string destinationFolder,
            IEnumerable<string> otherAndroidFolders = null)
        {
            Verify(downloadedPath);
            foreach (string folder in otherAndroidFolders ?? Array.Empty<string>())
            {
                if (string.Equals(Path.GetFullPath(folder), Path.GetFullPath(destinationFolder), StringComparison.OrdinalIgnoreCase))
                    continue;
                string previousJar = Path.Combine(folder, "libwebrtc.jar");
                if (File.Exists(previousJar))
                {
                    File.SetAttributes(previousJar, FileAttributes.Normal);
                    File.Delete(previousJar);
                }
                File.Delete(previousJar + ".meta");
            }
            Directory.CreateDirectory(destinationFolder);
            string destination = Path.Combine(destinationFolder, "libwebrtc.jar");
            if (!FfiArchiveInstaller.TryMoveIntoPlace(downloadedPath, destination))
                throw new IOException("The shared Android Java dependency is locked or could not be replaced.");
            Verify(destination);
            return destination;
        }
    }
}
