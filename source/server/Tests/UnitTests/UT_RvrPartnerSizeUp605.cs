using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using DOL.GS;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// #605 Q1 (owner, 2026-12-04, A): the living members of a group's battlegroup or zerg roster (RealmWarbandSupport) in
    /// its region and within the board's scan radius count in its friendly strength when it sizes up a fight. Pure tests on
    /// board snapshots plus the wiring pin; the harness case is UT_RvrFightRehearsal scenario 7 on the shipped settings.
    /// Tests only: nothing here is seen in game.
    /// </summary>
    [TestFixture]
    public class UT_RvrPartnerSizeUp605
    {
        private const long T0 = 1_000_000;

        private static RvrCombatant Head(eRealm realm, eCharacterClass characterClass, int x = 0, int y = 0) => new()
        {
            Realm = realm, Class = characterClass, Role = RvrRoles.For(characterClass), Level = 35, HealthPercent = 100,
            UsesPower = false, X = x, Y = y,
        };

        private static readonly eCharacterClass[] Party =
        [
            eCharacterClass.Cleric, eCharacterClass.Armsman, eCharacterClass.Mercenary, eCharacterClass.Paladin,
            eCharacterClass.Sorcerer, eCharacterClass.Minstrel, eCharacterClass.Wizard,
        ];

        private static List<RvrCombatant> Seven(int x) => Party.Select((c, i) => Head(eRealm.Albion, c, x + i * 60, 0)).ToList();

        private static List<RvrCombatant> Eight() => Enumerable.Range(0, 8)
            .Select(i => Head(eRealm.Midgard, i < 2 ? eCharacterClass.Healer : eCharacterClass.Warrior, 1_500 + i * 50, 0)).ToList();

        private static RvrFightBoard Board(IEnumerable<RvrCombatant> partners) =>
            RvrFightBoard.Build(T0, 250, eRealm.Albion, Seven(0), Eight()) with
            {
                Partners = partners == null ? ImmutableArray<RvrCombatant>.Empty : partners.ToImmutableArray(),
            };

        private static readonly RvrEngagementFacts Facts = new() { GroupKey = 605, GroupSize = 7, EncounterSince = T0 };

        [Test]
        public void A_party_counts_its_battlegroup_partners_on_the_board_when_it_sizes_up()
        {
            RvrSizeUp alone = RvrEngagement.SizeUp(Board(null), Facts, RvrSkillTier.Average);
            RvrSizeUp together = RvrEngagement.SizeUp(Board(Seven(400)), Facts, RvrSkillTier.Average);
            Assert.Multiple(() =>
            {
                Assert.That(alone.Side.Count, Is.EqualTo(7), "no partners: the party's own seven");
                Assert.That(alone.Partners, Is.Zero);
                Assert.That(alone.EnemyBigger, Is.True, "seven against eight");
                Assert.That(together.Side.Count, Is.EqualTo(14), "fourteen standing together read as fourteen");
                Assert.That(together.Partners, Is.EqualTo(7));
                Assert.That(together.EnemyBigger, Is.False, "fourteen against eight");
                Assert.That(together.FriendlyPower, Is.GreaterThan(alone.FriendlyPower * 1.9));
                Assert.That(together.Odds, Is.GreaterThan(alone.Odds + 0.15), $"odds {alone.Odds:0.00} -> {together.Odds:0.00}");
                Assert.That(together.Odds, Is.GreaterThan(0.5), "the battlegroup outnumbers the eight");
                Assert.That(together.PerceivedOdds, Is.GreaterThan(alone.PerceivedOdds),
                    "the read odds (what the retreat and the lost fight's odds test use) count the partners");
                Assert.That(together.Friendly.Count, Is.EqualTo(7), "rest and the lost fight's healer test read the party's own members");
            });
        }

        [Test]
        public void The_side_is_the_party_alone_without_partners()
        {
            RvrFightBoard board = Board(null);
            Assert.Multiple(() =>
            {
                Assert.That(RvrEngagement.SideStrength(board), Is.SameAs(board.Friendly));
                Assert.That(RvrEngagement.SideStrength(null), Is.SameAs(RvrStrength.None));
                Assert.That(RvrEngagement.SideStrength(Board(Seven(400))).Count, Is.EqualTo(14));
            });
        }

        [TestCase(true, true, false, true, ExpectedResult = true, TestName = "Partner_alive_here_outside_the_group_in_range")]
        [TestCase(false, true, false, true, ExpectedResult = false, TestName = "Partner_dead_is_not_counted")]
        [TestCase(true, false, false, false, ExpectedResult = false, TestName = "Partner_in_another_region_is_not_counted")]
        [TestCase(true, true, true, true, ExpectedResult = false, TestName = "Partner_in_the_own_group_is_counted_once_as_a_member")]
        [TestCase(true, true, false, false, ExpectedResult = false, TestName = "Partner_beyond_the_scan_radius_is_not_counted")]
        public bool Only_living_roster_members_in_range_outside_the_group_are_partners(bool alive, bool sameRegion,
            bool inOwnGroup, bool withinScanRadius) =>
            RvrFightBoard.CountsAsPartner(alive, sameRegion, inOwnGroup, withinScanRadius);

        [Test]
        public void The_board_fills_its_partners_from_the_roster_within_the_scan_radius()
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "source", "server", "GameServer", "bots", "BotBrain.cs")))
                dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, "repository root");
            string boards = File.ReadAllText(Path.Combine(dir, "source", "server", "GameServer", "bots", "autonomous",
                "RvrFightBoards.cs")).Replace("\r\n", "\n");
            Assert.Multiple(() =>
            {
                Assert.That(boards, Does.Contain("Partners = PartnersOf(asker, side),"), "every board built gets its partners");
                Assert.That(boards, Does.Contain("RealmWarbandSupport.Get(bot)?.Members"), "from the battlegroup or zerg roster");
                Assert.That(boards, Does.Contain("asker.IsWithinRadius(member, RvrFightBoard.ScanRadius)"), "within 3,500");
                Assert.That(RvrFightBoard.ScanRadius, Is.EqualTo(3_500), "the owner's 3,500");
            });
        }
    }
}
