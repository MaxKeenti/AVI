#if UNITY_EDITOR
using System.IO;
using UnityEditor.Compilation;

namespace Convai.Tests.PlayMode
{
    /// <summary>
    ///     Finds the Convai SDK folder in the UPM layout (<c>Packages/com.convai.convai-sdk-for-unity/</c>) or the
    ///     Asset Store layout (<c>Assets/Convai SDK For Unity/</c>). This assembly cannot see Convai.Editor, so it
    ///     reads the location of the Convai.Runtime asmdef, which sits at <c>&lt;root&gt;/SDK/Runtime/</c>.
    /// </summary>
    internal static class SdkTestPaths
    {
        /// <summary>The project-relative SDK root with forward slashes and a trailing "/", for AssetDatabase calls.</summary>
        internal static string AssetRoot
        {
            get
            {
                string asmdef = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName("Convai.Runtime");
                string root = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(asmdef)));
                return root.Replace('\\', '/') + "/";
            }
        }
    }
}
#endif
