using System.Runtime.CompilerServices;
using UnityEngine.Scripting;

[assembly: InternalsVisibleTo("Convai.Editor.Embodiment")]
[assembly: InternalsVisibleTo("Convai.Tests.EditMode")]
[assembly: InternalsVisibleTo("Convai.Tests.PlayMode")]

// No player assembly references this module; it registers the default dialogue-state driver from a
// RuntimeInitializeOnLoadMethod. Without these, IL2CPP code stripping removes the registration and a
// character whose gaze or body modules need the driver never gets one in player builds.
[assembly: AlwaysLinkAssembly]
[assembly: Preserve]
