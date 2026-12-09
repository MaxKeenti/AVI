using Convai.Runtime.GroupConversation;
using NUnit.Framework;

namespace Convai.Tests.EditMode.GroupConversation
{
    /// <summary>Rule U-1 (contract §4): who stays muted after a press, and what unmutes them.</summary>
    public class GroupConversationMuteGateTests
    {
        private static readonly string[] Members = { "m-elena", "m-adrian", "m-ryan" };

        [Test]
        public void BeforeAnyPress_NobodyIsMuted()
        {
            var gate = new GroupConversationMuteGate();
            gate.ObserveGeneration(4);

            Assert.That(gate.MutedMembers, Is.Empty);
            Assert.IsFalse(gate.IsMuted("m-adrian"));
            Assert.IsFalse(gate.OnLineStarted("m-adrian", 4), "an unmuted speaker needs no unmute");
        }

        [Test]
        public void Press_MutesEveryone_UntilEachIsGivenALineOfTheNextGeneration()
        {
            var gate = new GroupConversationMuteGate();
            gate.ObserveGeneration(4);

            gate.OnPress(Members);
            Assert.That(gate.MutedMembers, Is.EquivalentTo(Members));

            Assert.IsFalse(gate.OnLineStarted("m-adrian", 4), "a line of the pressed generation was already on its way");
            Assert.IsTrue(gate.IsMuted("m-adrian"));

            Assert.IsTrue(gate.OnLineStarted("m-adrian", 5));
            Assert.IsFalse(gate.IsMuted("m-adrian"));
            Assert.That(gate.MutedMembers, Is.EquivalentTo(new[] { "m-elena", "m-ryan" }));
        }

        [Test]
        public void SecondPress_BeforeAnyLine_MutesUntilTheGenerationAfterTheNewestSeen()
        {
            var gate = new GroupConversationMuteGate();
            gate.ObserveGeneration(4);
            gate.OnPress(Members);
            // The server opened generation 5 for the first press, then the player pressed again.
            gate.ObserveGeneration(5);
            gate.OnPress(Members);

            Assert.IsFalse(gate.OnLineStarted("m-adrian", 5), "an answer to the first press must stay muted");
            Assert.IsTrue(gate.IsMuted("m-adrian"));
            Assert.IsTrue(gate.OnLineStarted("m-adrian", 6));
        }

        [Test]
        public void GenerationSeenInPlayerUtterance_AdvancesLastSeen()
        {
            var gate = new GroupConversationMuteGate();
            gate.ObserveGeneration(4);
            gate.ObserveGeneration(7);
            gate.ObserveGeneration(6);

            Assert.AreEqual(7, gate.LastSeenGeneration, "the newest generation wins over a late older one");

            gate.OnPress(Members);
            Assert.IsFalse(gate.OnLineStarted("m-elena", 7));
            Assert.IsTrue(gate.OnLineStarted("m-elena", 8));
        }

        [Test]
        public void UndoPress_RestoresTheEarlierBar_AndLetsGoOnlyTheMembersThatPressMuted()
        {
            var gate = new GroupConversationMuteGate();
            gate.ObserveGeneration(4);
            gate.OnPress(Members);
            Assert.IsTrue(gate.OnLineStarted("m-adrian", 5));
            gate.OnPress(Members);

            Assert.That(gate.UndoPress(), Is.EqualTo(new[] { "m-adrian" }));
            Assert.That(gate.MutedMembers, Is.EquivalentTo(new[] { "m-elena", "m-ryan" }));
            Assert.IsTrue(gate.OnLineStarted("m-elena", 5), "the first press's bar is back");
            Assert.That(gate.UndoPress(), Is.Empty, "a press is undone once");
        }

        [Test]
        public void UndoPress_AfterTwoUnansweredPresses_UndoesBoth()
        {
            var gate = new GroupConversationMuteGate();
            gate.ObserveGeneration(4);
            gate.OnPress(Members);
            gate.OnPress(Members);

            Assert.That(gate.UndoPress(), Is.EquivalentTo(Members));
            Assert.That(gate.MutedMembers, Is.Empty);
        }

        [Test]
        public void AcceptEarlierPress_MutesPastItsGeneration_AndAnUndoReturnsToIt()
        {
            var gate = new GroupConversationMuteGate();
            gate.ObserveGeneration(4);
            gate.OnPress(new[] { "m-elena" });
            gate.ConfirmPress(5);
            gate.OnPress(new[] { "m-adrian" });
            gate.OnPress(Members);

            gate.AcceptEarlierPress(6);
            Assert.IsFalse(gate.OnLineStarted("m-elena", 6), "the newest press can only open generation 7 or later");

            Assert.That(gate.UndoPress(), Is.EquivalentTo(new[] { "m-adrian", "m-ryan" }));
            Assert.IsFalse(gate.OnLineStarted("m-elena", 5), "generation 6 cut off the lines of 5");
            Assert.IsTrue(gate.OnLineStarted("m-elena", 6));
        }

        [Test]
        public void UndoPress_AfterALineOfThePressGeneration_ChangesNothing()
        {
            var gate = new GroupConversationMuteGate();
            gate.ObserveGeneration(4);
            gate.OnPress(Members);
            Assert.IsTrue(gate.OnLineStarted("m-adrian", 5));

            Assert.That(gate.UndoPress(), Is.Empty);
            Assert.That(gate.MutedMembers, Is.EquivalentTo(new[] { "m-elena", "m-ryan" }));
            Assert.IsFalse(gate.OnLineStarted("m-elena", 4));
        }

        [Test]
        public void ConfirmPress_RaisesTheBarToTheServersGeneration_AndEndsTheUndo()
        {
            var gate = new GroupConversationMuteGate();
            gate.ObserveGeneration(4);
            gate.OnPress(Members);

            gate.ConfirmPress(7);

            Assert.AreEqual(7, gate.LastSeenGeneration);
            Assert.That(gate.UndoPress(), Is.Empty);
            Assert.IsFalse(gate.OnLineStarted("m-adrian", 6));
            Assert.IsTrue(gate.OnLineStarted("m-adrian", 7));
        }

        [Test]
        public void RePress_BeforeTheEarlierPressSettles_UnmutesNobodyUntilAPressSettles()
        {
            var gate = new GroupConversationMuteGate();
            gate.ObserveGeneration(4);
            gate.OnPress(Members);
            // Pressed again before anything of the first press's generation arrived.
            gate.OnPress(Members);

            Assert.IsFalse(gate.OnLineStarted("m-adrian", 5), "the first press's answer, invited before the second");
            Assert.IsFalse(gate.OnLineStarted("m-adrian", 6), "which generation the second press opened is not known");

            gate.ConfirmPress(6);
            Assert.IsFalse(gate.OnLineStarted("m-elena", 5));
            Assert.IsTrue(gate.OnLineStarted("m-elena", 6));
        }

        [Test]
        public void ReleaseAll_LetsEveryMutedMemberGo_AndLeavesNothingToUndo()
        {
            var gate = new GroupConversationMuteGate();
            gate.ObserveGeneration(4);
            gate.OnPress(Members);
            Assert.IsTrue(gate.OnLineStarted("m-adrian", 5));

            Assert.That(gate.ReleaseAll(), Is.EquivalentTo(new[] { "m-elena", "m-ryan" }));
            Assert.That(gate.MutedMembers, Is.Empty);
            Assert.That(gate.UndoPress(), Is.Empty);
            Assert.That(gate.ReleaseAll(), Is.Empty);

            gate.OnPress(Members);
            Assert.IsFalse(gate.OnLineStarted("m-elena", 5), "the next press mutes until its own generation");
            Assert.IsTrue(gate.OnLineStarted("m-elena", 6));
        }

        [Test]
        public void ReleaseAll_OfARePressBeforeTheEarlierSettled_LetsTheNextPressUnmuteAgain()
        {
            var gate = new GroupConversationMuteGate();
            gate.ObserveGeneration(4);
            gate.OnPress(Members);
            gate.OnPress(Members);

            Assert.That(gate.ReleaseAll(), Is.EquivalentTo(Members));

            gate.ObserveGeneration(6);
            gate.OnPress(Members);
            Assert.IsTrue(gate.OnLineStarted("m-adrian", 7), "the lower-bound bar ended with the release");
        }
    }
}
