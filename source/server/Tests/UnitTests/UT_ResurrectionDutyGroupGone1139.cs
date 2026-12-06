using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>#1139: a bot's resurrection-duty scan must survive its group being disbanded mid-check.</summary>
    [TestFixture]
    public class UT_ResurrectionDutyGroupGone1139
    {
        // rc.6 error.log: NullReferenceException at BotBrain.HasResurrectionDuty. The method checked bot.Group for
        // null, then read bot.Group again for the member scan; a disband on another service in between nulled it.
        [Test]
        public void GroupDisbandedBetweenTheCheckAndTheScanMeansNobodyWaits()
        {
            int reads = 0;
            bool waiting = true;
            Assert.DoesNotThrow(() => waiting = BotGroupSupport.CorpseWaitingInGroup(null, () => { reads++; return null; }, 2000));
            Assert.Multiple(() =>
            {
                Assert.That(waiting, Is.False);
                Assert.That(reads, Is.EqualTo(1), "the group is read once, not once for a check and again for the scan");
            });
        }

        // GroupmateHasStrongerSpeed (Warden chant upkeep) had the same check-then-read shape.
        [Test]
        public void MembersOfAVanishedGroupAreNoneAndTheGroupIsReadOnce()
        {
            int reads = 0;
            System.Collections.Generic.List<GameLiving> members = null;
            Assert.DoesNotThrow(() => members = BotGroupSupport.MembersOfGroup(() => { reads++; return null; }));
            Assert.Multiple(() =>
            {
                Assert.That(members, Is.Empty);
                Assert.That(reads, Is.EqualTo(1));
            });
        }
    }
}
