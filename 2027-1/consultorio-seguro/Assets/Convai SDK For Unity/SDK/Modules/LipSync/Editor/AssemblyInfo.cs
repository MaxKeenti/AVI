using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Convai.Tests.EditMode")]

// The MCP tool finds lip-sync meshes with the same helper as the inspector, so both pick the same
// meshes for a character.
[assembly: InternalsVisibleTo("Convai.Modules.LipSync.Editor.AI")]
