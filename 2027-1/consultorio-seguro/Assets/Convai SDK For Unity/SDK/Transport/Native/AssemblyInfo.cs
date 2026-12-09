using System.Runtime.CompilerServices;
using UnityEngine.Scripting;

[assembly: InternalsVisibleTo("Convai.Tests.EditMode")]
[assembly: InternalsVisibleTo("Convai.Tests.PlayMode.Local")]
[assembly: InternalsVisibleTo("Convai.Tests.PlayMode.ModelRotation")]

// Keep this assembly linked in native player builds.
[assembly: AlwaysLinkAssembly]
[assembly: Preserve]
