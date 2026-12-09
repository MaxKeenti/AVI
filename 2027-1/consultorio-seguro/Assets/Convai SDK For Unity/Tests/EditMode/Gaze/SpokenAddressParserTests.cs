using Convai.Modules.Gaze.Components;
using NUnit.Framework;

namespace Convai.Tests.EditMode.Gaze
{
    /// <summary>
    ///     Who a line calls by name: a name set off by punctuation is an address, a name merely mentioned is not, and
    ///     shared names, the speaker's own name, the "You" placeholder and unfinished sentences address nobody.
    /// </summary>
    public sealed class SpokenAddressParserTests
    {
        private const string Speaker = "m-elena";

        [TestCase("Ryan, what do you think?", "m-ryan")]
        [TestCase("Hey Ryan, can you explain?", "m-ryan")]
        [TestCase("Well, Ryan, that is the question.", "m-ryan")]
        [TestCase("Ryan! Over here.", "m-ryan")]
        [TestCase("Ryan? Are you listening?", "m-ryan")]
        [TestCase("Ryan — tell them what you saw.", "m-ryan")]
        [TestCase("What do you think, Ryan?", "m-ryan")]
        [TestCase("Thank you, Ryan.", "m-ryan")]
        [TestCase("The numbers are in. Adrian, can you check them?", "m-adrian")]
        [TestCase("Ryan Cole, you were there.", "m-ryan")]
        public void NameSetOffByPunctuation_IsTheAddressee(string text, string expected)
        {
            SpokenAddress address = NewParser().Find(text, Speaker, true);
            Assert.That(address.Kind, Is.EqualTo(SpokenAddressKind.Member));
            Assert.That(address.MembershipId, Is.EqualTo(expected));
        }

        [TestCase("Ryan told me about the report.")]
        [TestCase("What does Ryan think?")]
        [TestCase("Ryan's report is ready.")]
        [TestCase("Thanks, Ryan's idea was the right one.")]
        [TestCase("I saw Bryan yesterday.")]
        [TestCase("ryan, what do you think?")]
        [TestCase("Ryan, Adrian and I worked on it.")]
        [TestCase("Ryan, and then the lights went out.")]
        [TestCase("I worked on it with Adrian, Ryan.")]
        [TestCase("Elena, what do you think?")]
        [TestCase("What do you think?")]
        // Lines from a live factory group conversation (2 November 2026) that the service named no addressee for.
        [TestCase("I think we should prioritize checking the sensor alignments on the main line.")]
        [TestCase("We should ensure everyone knows exactly how to signal a halt if something looks off during the shift.")]
        [TestCase("Who should take the lead on following up on these specific checks?")]
        [TestCase("It's a quick check that ensures we're all protected from the jump.")]
        public void NameMentionedOrNoName_AddressesNobody(string text)
        {
            Assert.That(NewParser().Find(text, Speaker, true).Kind, Is.EqualTo(SpokenAddressKind.None), text);
        }

        [TestCase("Will you help me?")]
        [TestCase("May I say something?")]
        [TestCase("Grace is all we need.")]
        public void NameThatIsAlsoAWord_AtTheStartOfASentence_IsNotAnAddress(string text)
        {
            var parser = new SpokenAddressParser();
            parser.AddMember("m-will", "Will", null);
            parser.AddMember("m-may", "May", null);
            parser.AddMember("m-grace", "Grace", null);
            Assert.That(parser.Find(text, Speaker, true).Kind, Is.EqualTo(SpokenAddressKind.None), text);
        }

        [Test]
        public void UnfinishedSentence_IsNotReadUntilItEnds()
        {
            SpokenAddressParser parser = NewParser();
            Assert.That(parser.Find("Thanks, Ryan", Speaker, false).Kind, Is.EqualTo(SpokenAddressKind.None),
                "\"Thanks, Ryan\" can still become \"Thanks, Ryan's idea\"");
            Assert.That(parser.Find("Thanks, Ryan.", Speaker, false).Kind, Is.EqualTo(SpokenAddressKind.None),
                "a period at the end of streaming text may not end the sentence yet");
            Assert.That(parser.Find("Thanks, Ryan. And", Speaker, false).MembershipId, Is.EqualTo("m-ryan"),
                "whitespace after it does");
            Assert.That(parser.Find("What do you think, Ryan?", Speaker, false).MembershipId, Is.EqualTo("m-ryan"),
                "a question mark ends a sentence even at the end of streaming text");
            Assert.That(parser.Find("Thanks, Ryan", Speaker, true).MembershipId, Is.EqualTo("m-ryan"),
                "and so does the end of the final text");
        }

        [Test]
        public void SentenceStillArriving_IsReadForTheNameThatOpensIt()
        {
            SpokenAddressParser parser = NewParser();
            // A live line (2 November 2026): its text stayed open until the line ended, 11 s after the voice began.
            Assert.That(parser.Find("We need to triage them immediately. Ryan, let's ensure the alert protocols are clear.",
                Speaker, false).MembershipId, Is.EqualTo("m-ryan"), "an opening name decides before the reply completes");
            Assert.That(parser.Find("Ryan,", Speaker, false).Kind, Is.EqualTo(SpokenAddressKind.None),
                "nothing after the comma yet");
            Assert.That(parser.Find("Ryan, Ad", Speaker, false).Kind, Is.EqualTo(SpokenAddressKind.None),
                "\"Ad\" may yet be \"Adrian and I\"");
            Assert.That(parser.Find("Ryan, Adrian and I", Speaker, false).Kind, Is.EqualTo(SpokenAddressKind.None),
                "and here it was a list");
            Assert.That(parser.Find("I talked it over with Ryan", Speaker, false).Kind, Is.EqualTo(SpokenAddressKind.None),
                "a closing name waits for the sentence to end");
        }

        [Test]
        public void FirstSentenceThatCallsSomebody_DecidesTheLine()
        {
            SpokenAddress address = NewParser().Find("Adrian, look at this. Ryan, you too.", Speaker, true);
            Assert.That(address.MembershipId, Is.EqualTo("m-adrian"));
        }

        [Test]
        public void SharedFirstName_AddressesNobody_ButTheFullNameDoes()
        {
            var parser = new SpokenAddressParser();
            parser.AddMember("m-alex-chen", "Alex Chen", null);
            parser.AddMember("m-alex-smith", "Alex Smith", null);
            Assert.That(parser.Find("Alex, can you help?", Speaker, true).Kind, Is.EqualTo(SpokenAddressKind.None));
            Assert.That(parser.Find("Alex Smith, can you help?", Speaker, true).MembershipId, Is.EqualTo("m-alex-smith"));
        }

        [Test]
        public void GroupAlias_IsAName_UnlessAnotherMemberHasIt()
        {
            var parser = new SpokenAddressParser();
            parser.AddMember("m-ryan", "Ryan Cole", new[] { "Doc", "Chief" });
            parser.AddMember("m-adrian", "Adrian", new[] { "Chief" });
            Assert.That(parser.Find("Doc, what happened?", Speaker, true).MembershipId, Is.EqualTo("m-ryan"));
            Assert.That(parser.Find("Chief, what happened?", Speaker, true).Kind, Is.EqualTo(SpokenAddressKind.None));
        }

        [Test]
        public void PlayersDisplayName_IsThePlayer_ButThePlaceholderIsNobody()
        {
            SpokenAddressParser parser = NewParser();
            parser.SetPlayer("Kaan Akay");
            Assert.That(parser.Find("Kaan, what do you think?", Speaker, true).Kind, Is.EqualTo(SpokenAddressKind.Player));
            Assert.That(parser.Find("What do you say, Kaan Akay?", Speaker, true).Kind, Is.EqualTo(SpokenAddressKind.Player));

            SpokenAddressParser unnamed = NewParser();
            unnamed.SetPlayer("You");
            Assert.That(unnamed.Find("You, what do you think?", Speaker, true).Kind, Is.EqualTo(SpokenAddressKind.None));
        }

        [TestCase("Okay everyone, listen to this.")]
        [TestCase("Everyone, gather round.")]
        [TestCase("What do you think, everybody?")]
        [TestCase("Ryan, Adrian, what do you two think?")]
        [TestCase("Thank you all for coming.")]
        [TestCase("I need both of you on this.")]
        // Lines from a live factory group conversation (2 November 2026) that the service named "everyone" for,
        // once each line had ended.
        [TestCase("We should probably review our production priorities for the next shift. What do you all think we should check first to avoid any bottlenecks?")]
        [TestCase("I'd love to hear how you all coordinate between production and maintenance without compromising safety.")]
        public void Everyone_AddressesTheWholeGroup(string text)
        {
            Assert.That(NewParser().Find(text, Speaker, true).Kind, Is.EqualTo(SpokenAddressKind.Everyone));
        }

        [Test]
        public void NameCalled_OutranksAPluralYou_InTheSameSentence()
        {
            SpokenAddress address = NewParser().Find("Ryan, what do you all make of it?", Speaker, true);
            Assert.That(address.MembershipId, Is.EqualTo("m-ryan"));
        }

        [TestCase("You allow it?")]
        [TestCase("Did you allocate the parts?")]
        public void PluralYou_IsAWholePhrase(string text)
        {
            Assert.That(NewParser().Find(text, Speaker, true).Kind, Is.EqualTo(SpokenAddressKind.None), text);
        }

        [Test]
        public void ClearedNames_AreForgotten_ButEveryoneStays()
        {
            SpokenAddressParser parser = NewParser();
            parser.Clear();
            Assert.That(parser.Find("Ryan, what do you think?", Speaker, true).Kind, Is.EqualTo(SpokenAddressKind.None));
            Assert.That(parser.Find("Everyone, listen.", Speaker, true).Kind, Is.EqualTo(SpokenAddressKind.Everyone));
        }

        private static SpokenAddressParser NewParser()
        {
            var parser = new SpokenAddressParser();
            parser.AddMember("m-elena", "Elena", null);
            parser.AddMember("m-ryan", "Ryan Cole", null);
            parser.AddMember("m-adrian", "Adrian", null);
            return parser;
        }
    }
}
