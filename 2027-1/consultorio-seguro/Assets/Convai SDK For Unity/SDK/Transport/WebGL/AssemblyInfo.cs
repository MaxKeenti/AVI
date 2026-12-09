using System.Runtime.CompilerServices;
using UnityEngine.Scripting;

[assembly: InternalsVisibleTo("Convai.Tests.EditMode")]

// Keep this assembly linked in WebGL player builds. It only compiles for the Editor and WebGL, so no
// platform condition is needed, and the Edit Mode link-preservation guard can see the attribute.
[assembly: AlwaysLinkAssembly]
[assembly: Preserve]
