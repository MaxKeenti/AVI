using System.Runtime.CompilerServices;

// Allow Runtime (which now includes Application layer) to access internal members
[assembly: InternalsVisibleTo("Convai.Runtime")]
[assembly: InternalsVisibleTo("Convai.Modules.Emotion")]
[assembly: InternalsVisibleTo("Convai.Transport.Native")]
[assembly: InternalsVisibleTo("Convai.Transport.WebGL")]

// Group conversation gaze reads a line's addressee from its words with the SDK's own sentence ends and player
// display name rules.
[assembly: InternalsVisibleTo("Convai.Modules.Gaze")]

// Lip sync matches chunks, resets and turn stats to a reply through the internal LipSyncResponseOwner.
[assembly: InternalsVisibleTo("Convai.Modules.LipSync")]

// Editor tooling seam the Actions Editor's Test Run sets the internal
// ConvaiActionCommand.BypassSpeechGate/BypassAvailability flags on locally injected commands.
[assembly: InternalsVisibleTo("Convai.Editor")]

// Allow test assemblies to access internal members for unit testing
[assembly: InternalsVisibleTo("Convai.Tests.EditMode")]
[assembly: InternalsVisibleTo("Convai.Tests.PlayMode")]
[assembly: InternalsVisibleTo("Convai.Tests.PlayMode.Local")]
[assembly: InternalsVisibleTo("Convai.Tests.PlayMode.ModelRotation")]
[assembly: InternalsVisibleTo("Convai.Tutorials.CustomTranscriptUI.Tests.EditMode")]
