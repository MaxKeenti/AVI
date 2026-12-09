using System;
using System.Collections.Generic;
using Convai.Editor.ConfigurationWindow.Components.Sections;
using Convai.Editor.ConfigurationWindow.Components.Sections.LongTermMemory;

namespace Convai.Editor.ConfigurationWindow.Components
{
    /// <summary>
    ///     The Convai Home window's pages, in navigation order.
    /// </summary>
    internal static class ConfigurationSectionRegistry
    {
        internal static readonly IReadOnlyList<Entry> Sections = new[]
        {
            new Entry(ConvaiWelcomeSection.SECTION_NAME, "Welcome", "Setup health and quick start",
                context => new ConvaiWelcomeSection(context)),
            new Entry(ConvaiAccountSection.SECTION_NAME, "Account", "Plan and usage",
                context => new ConvaiAccountSection(context)),
            new Entry(ConvaiAICodingSection.SECTION_NAME, "AI Coding", "Coding agent setup",
                _ => new ConvaiAICodingSection()),
            new Entry(ConvaiLongTermMemorySection.SECTION_NAME, "Long-Term Memory", "Memories per end user",
                context => new ConvaiLongTermMemorySection(context), true),
            new Entry(ConvaiContactSection.SECTION_NAME, "Help", "Docs, support and version",
                _ => new ConvaiContactSection())
        };

        /// <summary>One page: its id, navigation label and summary, and how to build it.</summary>
        internal sealed class Entry
        {
            internal Entry(
                string sectionId,
                string displayName,
                string summary,
                Func<ConfigurationWindowContext, ConvaiWindowSection> factory,
                bool requiresApiKey = false)
            {
                SectionId = sectionId;
                DisplayName = displayName;
                Summary = summary;
                Factory = factory;
                RequiresApiKey = requiresApiKey;
            }

            internal string SectionId { get; }
            internal string DisplayName { get; }
            internal string Summary { get; }
            internal Func<ConfigurationWindowContext, ConvaiWindowSection> Factory { get; }

            /// <summary>Whether opening the page from code needs an API key; without one the window opens on Welcome.</summary>
            internal bool RequiresApiKey { get; }
        }
    }
}
