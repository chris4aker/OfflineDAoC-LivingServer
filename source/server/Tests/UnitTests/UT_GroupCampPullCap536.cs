using System.Linq;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #536 reopened (rc.3: 808 of 1,527 grouped deaths below 50, 53%, were to purple monsters). The con band of #552 was
    /// applied only when the camp was planned: a camp qualified on one in-band level, and at the camp the party pulled any
    /// monster of the camp's name, highest level first. The band's con cap against the lowest member now also holds at the
    /// pull, and planning prefers camps with no spawn above it. Tests only: not seen on the owner's PC yet.
    /// </summary>
    [TestFixture]
    public class UT_GroupCampPullCap536
    {
        [TestCase(12, 5, 0, ExpectedResult = 14, TestName = "536 level 12 five-man: orange 14")]
        [TestCase(9, 5, 0, ExpectedResult = 10, TestName = "536 level 9 (Grimsoul) five-man: orange 10")]
        [TestCase(30, 6, 0, ExpectedResult = 33, TestName = "536 level 30 six-man: orange 33")]
        public int TheCeilingIsTheBandsConCapAgainstTheLowestMember(int lowest, int size, int wipes) =>
            AutonomousGroupCampBand.PullCeiling(lowest, size, wipes);

        [TestCase(5)]
        [TestCase(9)]
        [TestCase(12)]
        [TestCase(20)]
        [TestCase(35)]
        [TestCase(49)]
        public void TheCeilingIsOrangeForAPartyRedForEightAndOneStepLessAfterAWipe(int lowest) => Assert.Multiple(() =>
        {
            int party = AutonomousGroupCampBand.PullCeiling(lowest, 5, 0);
            Assert.That(AutonomousPveBossDanger.ConTo(lowest, party), Is.EqualTo(ConColor.ORANGE));
            Assert.That(AutonomousPveBossDanger.ConTo(lowest, party + 1), Is.GreaterThan(ConColor.ORANGE));
            int eight = AutonomousGroupCampBand.PullCeiling(lowest, 8, 0);
            Assert.That(AutonomousPveBossDanger.ConTo(lowest, eight), Is.EqualTo(ConColor.RED));
            Assert.That(AutonomousPveBossDanger.ConTo(lowest, eight + 1), Is.EqualTo(ConColor.PURPLE));
            Assert.That(AutonomousPveBossDanger.ConTo(lowest, AutonomousGroupCampBand.PullCeiling(lowest, 5, 1)), Is.EqualTo(ConColor.YELLOW));
            Assert.That(AutonomousGroupCampBand.PullCeiling(lowest, 5, 0),
                Is.EqualTo(AutonomousGroupCampBand.For(lowest, lowest, lowest, 10, 5, 0).Maximum), "the planning band's top for an even party");
        });

        [Test]
        public void APartyAtACampOfMixedLevelsNoLongerPullsThePurpleOneFirst()
        {
            // A level 12-15 party sent to a camp for its level-14 spawns; the same name stands at 16 and 19 beside them.
            int[] camp = { 13, 14, 16, 19 };
            int ceiling = AutonomousGroupCampBand.PullCeiling(12, 5, 0);
            int before = camp.OrderByDescending(level => level).First();
            int after = camp.Where(level => AutonomousGroupCampBand.MayPull(ceiling, level)).OrderByDescending(level => level).First();
            Assert.Multiple(() =>
            {
                Assert.That(AutonomousGroupCampBand.For(12, 15, 13, 6, 5, 0).Allows(14), Is.True, "the camp was planned for 14");
                Assert.That(AutonomousPveBossDanger.ConTo(12, before), Is.EqualTo(ConColor.PURPLE), "the old first pull");
                Assert.That(after, Is.EqualTo(14));
                Assert.That(AutonomousPveBossDanger.ConTo(12, after), Is.EqualTo(ConColor.ORANGE), "the new first pull");
            });
        }

        [Test]
        public void TheCeilingAppliesToPvePartiesBelowFiftyOnly() => Assert.Multiple(() =>
        {
            Assert.That(AutonomousGroupCampBand.PullCeilingApplies(true, 12), Is.True);
            Assert.That(AutonomousGroupCampBand.PullCeilingApplies(true, 49), Is.True);
            Assert.That(AutonomousGroupCampBand.PullCeilingApplies(true, 50), Is.False, "level-50 parties and realm raids keep today's pull");
            Assert.That(AutonomousGroupCampBand.PullCeilingApplies(false, 12), Is.False, "not an RvR or battleground party");
            Assert.That(AutonomousGroupCampBand.MayPull(-1, 80), Is.True, "no ceiling: no cap (solo bots)");
            Assert.That(AutonomousGroupCampBand.MayPull(14, 14), Is.True);
            Assert.That(AutonomousGroupCampBand.MayPull(14, 15), Is.False);
        });

        [Test]
        public void PlanningPrefersCampsWithNoSpawnAboveTheCeilingButNeverLosesTheLast() => Assert.Multiple(() =>
        {
            var camps = new[] { ("mixed", 19), ("clean", 14), ("clean2", 13) };
            Assert.That(AutonomousGroupCampBand.PreferWithinCeiling(camps, camp => camp.Item2, 14).Select(camp => camp.Item1),
                Is.EqualTo(new[] { "clean", "clean2" }));
            Assert.That(AutonomousGroupCampBand.PreferWithinCeiling(new[] { ("mixed", 19) }, camp => camp.Item2, 14).Length,
                Is.EqualTo(1), "only harder camps left: kept");
            Assert.That(AutonomousGroupCampBand.PreferWithinCeiling(camps, camp => camp.Item2, -1).Length, Is.EqualTo(3), "no ceiling");
        });
    }
}
