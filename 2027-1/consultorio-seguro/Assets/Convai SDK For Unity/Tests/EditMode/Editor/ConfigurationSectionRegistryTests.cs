using System.Collections.Generic;
using System.Linq;
using Convai.Editor.ConfigurationWindow.Components;
using Convai.Editor.ConfigurationWindow.Components.Sections;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Editor
{
    public class ConfigurationSectionRegistryTests
    {
        [Test]
        public void Sections_HaveUniqueIds()
        {
            IReadOnlyList<ConfigurationSectionRegistry.Entry> sections = ConfigurationSectionRegistry.Sections;

            int distinctCount = sections.Select(section => section.SectionId).Distinct().Count();
            Assert.AreEqual(sections.Count, distinctCount, "Section IDs must be unique.");
        }

        [Test]
        public void Sections_ContainCoreDashboardSections()
        {
            HashSet<string> sectionIds = ConfigurationSectionRegistry.Sections
                .Select(section => section.SectionId)
                .ToHashSet();

            Assert.That(sectionIds.Contains("welcome"));
            Assert.That(sectionIds.Contains("account"));
            Assert.That(sectionIds.Contains("ai-coding"));
            Assert.That(sectionIds.Contains("ltm"));
            Assert.That(sectionIds.Contains("contact-us"));
        }

        [Test]
        public void CoreDashboardSections_FollowConvaiMenuOrder()
        {
            string[] expectedOrder =
            {
                "welcome",
                "account",
                "ai-coding",
                "ltm",
                "contact-us"
            };

            HashSet<string> coreSectionIds = expectedOrder.ToHashSet();
            string[] actualOrder = ConfigurationSectionRegistry.Sections
                .Where(section => coreSectionIds.Contains(section.SectionId))
                .Select(section => section.SectionId)
                .ToArray();

            CollectionAssert.AreEqual(expectedOrder, actualOrder);
        }

        [Test]
        public void Sections_BuildTheirPage_AndOnlyLongTermMemoryNeedsAnApiKey()
        {
            var context = new ConfigurationWindowContext();
            foreach (ConfigurationSectionRegistry.Entry section in ConfigurationSectionRegistry.Sections)
            {
                ConvaiWindowSection page = section.Factory(context);
                Assert.IsNotNull(page, section.SectionId);
                page.OnClosed();
                Assert.AreEqual(section.SectionId == "ltm", section.RequiresApiKey, section.SectionId);
            }

            context.ClearSubscribers();
        }
    }
}
