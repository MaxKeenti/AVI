// This file lives in the core editor assembly, not in Convai.Editor.AI where it was written. The
// vocabulary below is what the Convai Troubleshooter, every status chip and the Convai tools all
// speak, so it belongs with the editor code they all reference. The namespace is deliberately
// unchanged: these types are public API and every module registers through them, so renaming it
// would be a breaking change bought for nothing.
namespace Convai.Editor.AI
{
    /// <summary>How serious a module setup finding is.</summary>
    /// <remarks>
    ///     Deliberately the same four levels every module setup service already uses, so a module
    ///     reporting into the setup health registry never has to translate its own severities into a
    ///     different ladder — translation is where two surfaces start disagreeing about the same character.
    /// </remarks>
    public enum ConvaiModuleFindingSeverity
    {
        /// <summary>Already correct; reported so a report can show what is working.</summary>
        Ok,

        /// <summary>Worth knowing, but nothing is wrong.</summary>
        Info,

        /// <summary>The module runs, but not as well as it could on this character.</summary>
        Warning,

        /// <summary>The module cannot do its job until someone acts.</summary>
        Error
    }

    /// <summary>How far a character is from actually getting a capability's behaviour.</summary>
    /// <remarks>
    ///     <para>
    ///         Four states rather than a present/working pair, because "it does nothing" has three
    ///         causes with three different next steps, and telling them apart is the difference
    ///         between a report an assistant can act on and one it can only repeat.
    ///     </para>
    ///     <para>
    ///         Each capability already knows which of these it is in — Body Animation, Body Language
    ///         and Emotions each grew a private four-state enum of their own shape, and Gaze carries
    ///         the same distinction as a preflight verdict plus a blocker. This is the word they map
    ///         onto so the layer-wide report does not have to guess, and guessing is where two
    ///         surfaces start disagreeing about the same character.
    ///     </para>
    /// </remarks>
    public enum ConvaiCapabilityReadiness
    {
        /// <summary>The capability's component is not on this character.</summary>
        NotInstalled,

        /// <summary>Installed, but something stops it working at all — usually the rig.</summary>
        Blocked,

        /// <summary>
        ///     Installed and unblocked, and still nothing will visibly happen: no content assigned,
        ///     or a setting that switches the whole capability off. <see cref="Convai.Editor.Diagnostics.ConvaiSetupHealthResult.Blocker" />
        ///     carries which.
        /// </summary>
        Inert,

        /// <summary>Set up. The character will actually do this.</summary>
        Working
    }
}
