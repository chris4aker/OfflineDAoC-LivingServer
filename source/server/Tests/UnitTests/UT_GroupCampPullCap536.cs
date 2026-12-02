using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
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

        // ---- Review of #987: the wiring, and a camp of only harder monsters -------------------------------------------

        [Test]
        public void ThePartysCeilingIsReadFromItsLowestMemberAndItsSize() => Assert.Multiple(() =>
        {
            Assert.That(AutonomousGroupCampBand.PartyCeiling(new[] { 14, 9, 12, 13, 12 }, true, 0), Is.EqualTo(10),
                "orange to the level 9, not to the level 14 (16)");
            Assert.That(AutonomousGroupCampBand.PartyCeiling(Enumerable.Repeat(12, 8).ToArray(), true, 0), Is.EqualTo(16),
                "a full eight: red to 12");
            Assert.That(AutonomousGroupCampBand.PartyCeiling(Enumerable.Repeat(12, 7).ToArray(), true, 0), Is.EqualTo(14),
                "seven: orange");
            Assert.That(AutonomousGroupCampBand.PartyCeiling(new[] { 12, 12, 12 }, true, 1), Is.EqualTo(12), "after a wipe: yellow");
            Assert.That(AutonomousGroupCampBand.PartyCeiling(new[] { 50, 50, 50, 50, 50 }, true, 0), Is.EqualTo(-1), "level 50: no cap");
            Assert.That(AutonomousGroupCampBand.PartyCeiling(new[] { 49, 50, 50 }, true, 0), Is.Not.EqualTo(-1), "one member below 50");
            Assert.That(AutonomousGroupCampBand.PartyCeiling(new[] { 12, 12 }, false, 0), Is.EqualTo(-1), "not a PvE party");
            Assert.That(AutonomousGroupCampBand.PartyCeiling(Array.Empty<int>(), true, 0), Is.EqualTo(-1));
        });

        [Test]
        public void APartyAmongOnlyHarderMonstersLeavesTheCampAfterThreeMinutes()
        {
            long t = 100_000;
            long since = AutonomousGroupCampBand.NoteAboveCeiling(0, true, false, 3, t);
            Assert.Multiple(() =>
            {
                Assert.That(since, Is.EqualTo(t), "harder monsters and nothing to pull: the clock starts");
                Assert.That(AutonomousGroupCampBand.NoteAboveCeiling(since, true, false, 2, t + 60_000), Is.EqualTo(t), "and keeps running");
                Assert.That(AutonomousGroupCampBand.NoteAboveCeiling(since, false, false, 2, t + 60_000), Is.EqualTo(t + 60_000),
                    "another camp: its own clock starts now, not the old camp's");
                Assert.That(AutonomousGroupCampBand.NoteAboveCeiling(since, true, true, 0, t + 60_000), Is.Zero, "a pullable one: cleared");
                Assert.That(AutonomousGroupCampBand.NoteAboveCeiling(since, true, false, 0, t + 60_000), Is.Zero,
                    "nothing alive at all: an ordinary respawn wait, held as before");
                Assert.That(AutonomousGroupCampBand.LeavesCampAboveCeiling(since, t + AutonomousGroupCampBand.AboveCeilingLeaveMilliseconds - 1), Is.False);
                Assert.That(AutonomousGroupCampBand.LeavesCampAboveCeiling(since, t + AutonomousGroupCampBand.AboveCeilingLeaveMilliseconds), Is.True);
                Assert.That(AutonomousGroupCampBand.LeavesCampAboveCeiling(0, t + 900_000), Is.False);
            });
        }

        [Test]
        public void ARepositionGoesOnlyToSpawnCellsThePartyMayPull() => Assert.Multiple(() =>
        {
            Assert.That(AutonomousGroupCampBand.CellHasPullableLevel(new[] { 16, 19 }, 14), Is.False);
            Assert.That(AutonomousGroupCampBand.CellHasPullableLevel(new[] { 13, 19 }, 14), Is.True);
            Assert.That(AutonomousGroupCampBand.CellHasPullableLevel(new[] { 80 }, -1), Is.True, "no ceiling");
        });

        private const string Controller = "source/server/GameServer/bots/autonomous/AutonomousWorldBotController.cs";

        private static string Source(string relative)
        {
            string root = TestContext.CurrentContext.TestDirectory;
            for (int i = 0; i < 10 && root != null && !File.Exists(Path.Combine(root, relative)); i++)
                root = Path.GetDirectoryName(root);
            if (root == null || !File.Exists(Path.Combine(root, relative)))
                Assert.Fail($"{relative} not found above the test folder.");
            return Regex.Replace(File.ReadAllText(Path.Combine(root, relative)), @"\s+", " ");
        }

        private static string Method(string text, string signature)
        {
            int from = text.IndexOf(signature, StringComparison.Ordinal);
            Assert.That(from, Is.GreaterThanOrEqualTo(0), signature);
            int to = text.IndexOf(" private ", from + signature.Length, StringComparison.Ordinal);
            return text.Substring(from, (to > from ? to : text.Length) - from);
        }

        [Test]
        public void TheControllerPullsUnderTheCeilingAndReadsItFromAllMembers()
        {
            string controller = Source(Controller);
            string find = Method(controller, "private GameNPC FindCampTarget(GameBot bot)");
            string ceiling = Method(controller, "private int PartyPullCeiling(GameBot bot)");
            int filter = find.IndexOf(".Where(npc => AutonomousGroupCampBand.MayPull(partyPullCeiling, npc.EffectiveLevel))", StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(find, Does.Contain("int partyPullCeiling = PartyPullCeiling(bot);"));
                Assert.That(filter, Is.GreaterThan(0), "the pull filter in FindAmong");
                Assert.That(find.IndexOf(".OrderForPull(", StringComparison.Ordinal), Is.GreaterThan(filter), "before the pull order");
                Assert.That(find, Does.Contain("_campAboveCeilingSince = AutonomousGroupCampBand.NoteAboveCeiling(_campAboveCeilingSince, string.Equals(_campAboveCeilingCampId, _camp.Id, StringComparison.Ordinal), found != null, _campAboveCeilingCount, nowTick); _campAboveCeilingCampId = _camp.Id;"),
                    "the clock belongs to one camp");
                Assert.That(find, Does.Contain("_campAboveCeilingCount = AutonomousGroupCampBand.CountAboveCeiling(wide ?? immediate, npc => npc.IsAlive && npc.CurrentRegionID == _camp.RegionId && AutonomousPveTargetPolicy.IsAssignedTarget(_camp.MonsterName, npc.Name, npc.EffectiveLevel), npc => npc.EffectiveLevel, partyPullCeiling);"),
                    "the harder monsters of the camp's name, alive, counted against the ceiling");
                Assert.That(ceiling, Does.Contain("AutonomousGroupCampBand.PartyCeiling(bot.Group.GetMembersInTheGroup().Select(member => member.EffectiveLevel).ToArray(), directive.ObjectiveKind == eAutonomousObjectiveKind.GroupPve, directive.WipePenalty)"),
                    "every member's level, the lowest taken inside PartyCeiling");
                Assert.That(controller, Does.Contain("legal = AutonomousGroupCampBand.PreferWithinCeiling(legal,"), "the planning preference");
            });
        }

        [Test]
        public void TheEmptyCampHoldLeavesAHarderCampAndRepositionsOnlyToPullableOnes()
        {
            string controller = Source(Controller);
            string anchor = Method(controller, "private bool TryFindSameGoalSearchAnchor(GameBot bot, out Vector3 anchor)");
            int leave = controller.IndexOf("if (AutonomousGroupCampBand.LeavesCampAboveCeiling(_campAboveCeilingSince, GameLoop.GameLoopTime))", StringComparison.Ordinal);
            int reposition = controller.IndexOf("TryFindSameGoalSearchAnchor(bot, out Vector3 nextAnchor)", StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(anchor, Does.Contain(".Where(npc => AutonomousGroupCampBand.MayPull(partyPullCeiling, npc.EffectiveLevel))"), "live monsters");
                Assert.That(anchor, Does.Contain(".Where(cell => AutonomousGroupCampBand.CellHasPullableLevel(cell.Levels, partyPullCeiling))"), "catalog cells");
                Assert.That(leave, Is.GreaterThan(0));
                Assert.That(reposition, Is.GreaterThan(leave), "the leave is checked before the reposition");
                Assert.That(controller, Does.Contain("campStillHunted: true);"));
                Assert.That(controller, Does.Contain("AutonomousBotGroupCoordinator.RejectUnreachableCamp(bot, _camp.Id, reason, quarantineRoute: !campStillHunted);"),
                    "no shared route quarantine for a camp left for its level");
                Assert.That(controller, Does.Contain("ReportCampTemporarilyEmpty( bot, GameLoop.GameLoopTime - _emptyCampSinceTick, _campAboveCeilingCount);"),
                    "aboveCeiling= on AUTONOMOUS_GROUP_CAMP_WAIT");
            });
        }

        [Test]
        public void TheCountIsTheCampsLiveMonstersAboveTheCeiling()
        {
            var nearby = new[]
            {
                (Name: "krigsman", Level: 13, Alive: true),
                (Name: "krigsman", Level: 16, Alive: true),
                (Name: "krigsman", Level: 19, Alive: true),
                (Name: "krigsman", Level: 19, Alive: false),
                (Name: "wolf", Level: 30, Alive: true),
            };
            Assert.Multiple(() =>
            {
                Assert.That(AutonomousGroupCampBand.CountAboveCeiling(nearby, npc => npc.Alive && npc.Name == "krigsman", npc => npc.Level, 14),
                    Is.EqualTo(2), "16 and the live 19; not the pullable 13, the dead one or another name");
                Assert.That(AutonomousGroupCampBand.CountAboveCeiling(nearby, npc => npc.Alive && npc.Name == "krigsman", npc => npc.Level, -1),
                    Is.Zero, "no ceiling: nothing is above it");
                Assert.That(AutonomousGroupCampBand.CountAboveCeiling<(string, int, bool)>(null, _ => true, _ => 0, 14), Is.Zero);
            });
        }

        [Test]
        public void TheCoordinatorQuarantinesARouteOnlyWhenAskedTo()
        {
            string coordinator = Source("source/server/GameServer/bots/autonomous/AutonomousBotGroupCoordinator.cs");
            Assert.Multiple(() =>
            {
                Assert.That(coordinator, Does.Contain("public static void RejectUnreachableCamp(GameBot bot, string campId, string reason = \"\", bool quarantineRoute = true)"));
                Assert.That(coordinator, Does.Contain("if (quarantineRoute && AutonomousCampRouteQuarantine.ReportFailure(campId, bot.DatabaseID))"),
                    "a camp left for its level is not benched for every group as unroutable");
                Assert.That(Regex.Matches(coordinator, @"AutonomousCampRouteQuarantine\.ReportFailure\(").Count, Is.EqualTo(1),
                    "no second, unguarded report");
            });
        }
    }
}
