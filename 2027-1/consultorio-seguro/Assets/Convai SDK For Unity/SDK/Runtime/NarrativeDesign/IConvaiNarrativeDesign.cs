using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Convai.Domain.Abstractions;

namespace Convai.Runtime.NarrativeDesign
{
    /// <summary>
    ///     Character-scoped runtime surface for Convai Narrative Design.
    /// </summary>
    public interface IConvaiNarrativeDesign
    {
        /// <summary>Template keys currently tracked for placeholder replacement.</summary>
        public IReadOnlyDictionary<string, string> TemplateKeys { get; }

        /// <summary>Current narrative section ID received from the server.</summary>
        public string CurrentSectionId { get; }

        /// <summary>Current narrative section data received from the server.</summary>
        public NarrativeSectionData CurrentSectionData { get; }

        /// <summary>Raised when the current section ID changes. Parameters: previous section ID, new section ID.</summary>
        public event Action<string, string> OnSectionChanged;

        /// <summary>Raised whenever section data is received for this character.</summary>
        public event Action<NarrativeSectionData> OnSectionDataReceived;

        /// <summary>Raised after a trigger/speech request is accepted locally.</summary>
        public event Action<ConvaiNarrativeTriggerInvocation> OnTriggerInvoked;

        /// <summary>
        ///     Updates or adds one template key. Sends the keys at once when it can; otherwise holds them until the
        ///     character is ready and, in a multi-character room, the conversation target.
        /// </summary>
        /// <returns>True when sent or held; false for an empty key, or when the connected room refused the keys.</returns>
        public bool SetTemplateKey(string key, string value);

        /// <summary>Updates or adds multiple template keys; sent or held as <see cref="SetTemplateKey" />.</summary>
        /// <returns>True when sent or held; false when no key was valid, or the connected room refused the keys.</returns>
        public bool SetTemplateKeys(IReadOnlyDictionary<string, string> keys);

        /// <summary>
        ///     Invokes a saved Narrative Design trigger by name. Sends it at once when it can; otherwise holds it until
        ///     the character is ready and, in a multi-character room, the conversation target. Held triggers go out
        ///     in order, before anything invoked after them. At most 16 are held: beyond that the oldest is dropped,
        ///     with one Warning.
        /// </summary>
        /// <returns>True when sent or held; false for an empty name, or when the connected room refused it.</returns>
        public bool InvokeTrigger(string triggerName);

        /// <summary>
        ///     Tells the character that something happened in the story. The text reaches the character as an
        ///     <c>[An Event has occurred]</c> turn, under the <see cref="ConvaiRespondModeLane.Trigger" /> respond mode.
        ///     When the character has Narrative Design, its graph sees the event and objectives can read the text as
        ///     <c>{trigger_message}</c>. Refused in a group conversation. Sent or held as <see cref="InvokeTrigger" />.
        ///     For world or game state the character should know about, use
        ///     <see cref="Convai.Runtime.DynamicContext.IConvaiDynamicContext.AddEvent" /> instead.
        /// </summary>
        /// <returns>True when sent or held; false for an empty message, or when the connected room refused it.</returns>
        public bool InvokeEvent(string eventMessage);

        /// <summary>
        ///     Sends exact scripted speech. The SDK wraps the text for direct speech internally; sent or held as
        ///     <see cref="InvokeTrigger" />.
        /// </summary>
        public bool InvokeSpeech(string speechText);

        /// <summary>Fetches available narrative sections for the character from REST.</summary>
        public Task<NarrativeFetchResult<List<NarrativeSectionInfo>>> FetchSectionsAsync(string apiKey = null);

        /// <summary>Fetches available narrative triggers for the character from REST.</summary>
        public Task<NarrativeFetchResult<List<NarrativeTriggerInfo>>> FetchTriggersAsync(string apiKey = null);
    }
}
