using System.Runtime.CompilerServices;
using UnityEngine.Scripting;

[assembly: InternalsVisibleTo("Convai.Tests.EditMode")]
[assembly: InternalsVisibleTo("Convai.Modules.LipSync.Editor")]
[assembly: InternalsVisibleTo("Convai.Modules.LipSync.Editor.AI")]

// Convai.Runtime does not reference this assembly; ConvaiLipSyncPlaybackWitnessInstaller registers the
// playback-witness factory from a RuntimeInitializeOnLoadMethod. Without AlwaysLinkAssembly, IL2CPP code
// stripping can leave the assembly out of a player that references it only from scenes.
[assembly: AlwaysLinkAssembly]
