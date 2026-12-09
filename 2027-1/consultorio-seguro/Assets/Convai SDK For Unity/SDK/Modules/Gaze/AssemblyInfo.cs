using System.Runtime.CompilerServices;
using UnityEngine.Scripting;

[assembly: InternalsVisibleTo("Convai.Editor.Embodiment")]

// The module's own editor assembly reads the bound gaze chain and trace for the Gaze editor
// window's Live tab and the inspector's head gizmo, which are diagnostic surface rather than public API.
[assembly: InternalsVisibleTo("Convai.Modules.Gaze.Editor")]
[assembly: InternalsVisibleTo("Convai.Tests.EditMode")]
[assembly: InternalsVisibleTo("Convai.Tests.PlayMode")]

// This assembly has RuntimeInitializeOnLoadMethod start-up code and Convai.Runtime does not reference it.
// AlwaysLinkAssembly makes IL2CPP code stripping process it anyway, so the start-up code runs in players.
[assembly: AlwaysLinkAssembly]
