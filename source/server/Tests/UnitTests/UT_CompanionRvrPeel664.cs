using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using P = DOL.GS.CompanionRvrPeel;
using C = DOL.GS.CompanionPeelCandidate;
using G = DOL.GS.CompanionGuardCandidate;

namespace DOL.GS.Tests
{
    /// <summary>
    /// #664 step 3a, the pure rules of the tank peel in the player's group (owner decision 125A, 2026-12-01: "the tank peels
    /// the healer first, then a caster, then the player"). Tests only.
    /// </summary>
    [TestFixture]
    public sealed class UT_CompanionRvrPeel664
    {
        private const int Leash = 2_250;

        [Test]
        public void VictimRanksAreHealerCasterPlayerThenEveryoneElse() => Assert.Multiple(() =>
        {
            Assert.That(P.VictimRank(healer: true, caster: false, isPlayer: false), Is.EqualTo(P.HealerRank));
            Assert.That(P.VictimRank(false, true, false), Is.EqualTo(P.CasterRank));
            Assert.That(P.VictimRank(false, false, true), Is.EqualTo(P.PlayerRank));
            Assert.That(P.VictimRank(false, false, false), Is.EqualTo(P.OtherRank));
            Assert.That(P.VictimRank(true, false, true), Is.EqualTo(P.HealerRank), "a healer player is the group's healer");
            Assert.That(P.HealerRank < P.CasterRank && P.CasterRank < P.PlayerRank && P.PlayerRank < P.OtherRank, Is.True);
        });

        [Test]
        public void TheEnemyOnTheHealerIsPeeledBeforeTheOnesOnACasterAndOnThePlayer()
        {
            var candidates = new List<C>
            {
                new(P.PlayerRank, true, false, 100, 100),
                new(P.CasterRank, true, false, 300, 400),
                new(P.HealerRank, true, false, 600, 700),
                new(P.OtherRank, true, false, 50, 50),
            };
            Assert.That(P.Pick(candidates, Leash), Is.EqualTo(2), "125A: the healer's attacker, though farthest");
            candidates.RemoveAt(2);
            Assert.That(P.Pick(candidates, Leash), Is.EqualTo(1), "then the caster's");
            candidates.RemoveAt(1);
            Assert.That(P.Pick(candidates, Leash), Is.EqualTo(0), "then the player's (before 125A he came first everywhere)");
            candidates.RemoveAt(0);
            Assert.That(P.Pick(candidates, Leash), Is.EqualTo(0), "then the nearest");
        }

        [Test]
        public void OnOneMemberTheOneSwingingInMeleeThenTheNearest() => Assert.Multiple(() =>
        {
            Assert.That(P.Pick([new C(P.CasterRank, false, false, 100, 500), new C(P.CasterRank, true, false, 400, 500)], Leash),
                Is.EqualTo(1), "the one in melee, though farther");
            Assert.That(P.Pick([new C(P.OtherRank, true, false, 400, 500), new C(P.OtherRank, true, false, 100, 500)], Leash),
                Is.EqualTo(1), "the nearest the tank");
        });

        [Test]
        public void TheLeashStillBindsAndAMezzedEnemyIsNeverPeeled() => Assert.Multiple(() =>
        {
            Assert.That(P.Pick([new C(P.HealerRank, true, false, 100, Leash + 1), new C(P.OtherRank, true, false, 100, 300)], Leash),
                Is.EqualTo(1), "an enemy past bound + 250 from the player is not chased, even on the healer");
            Assert.That(P.Pick([new C(P.HealerRank, true, false, 100, Leash)], Leash), Is.EqualTo(0), "at the leash: still peeled");
            Assert.That(P.Pick([new C(P.HealerRank, true, true, 100, 300)], Leash), Is.EqualTo(-1), "a mezzed one breaks our mez");
            Assert.That(P.Pick([], Leash), Is.EqualTo(-1));
            Assert.That(P.Pick(null, Leash), Is.EqualTo(-1));
            Assert.That(CompanionRvrEngage.Leash(false), Is.EqualTo(CompanionRvrEngage.AggressiveBound + 250));
            Assert.That(CompanionRvrEngage.Leash(true), Is.EqualTo(CompanionRvrEngage.DefensiveBound + 250));
        });

        [Test]
        public void GuardGoesOnTheMemberActuallyBeingHitHealerBeforeCaster() => Assert.Multiple(() =>
        {
            // healer idle, caster hit: the caster (before 3a, enemy bots never counted as hitting, so the healer always got it)
            Assert.That(P.GuardPick([new G(P.HealerRank, false, true, 100), new G(P.CasterRank, true, true, 90)]), Is.EqualTo(1));
            // both hit: the healer
            Assert.That(P.GuardPick([new G(P.CasterRank, true, true, 20), new G(P.HealerRank, true, true, 90)]), Is.EqualTo(1));
            // caster and player hit: the caster
            Assert.That(P.GuardPick([new G(P.PlayerRank, true, true, 20), new G(P.CasterRank, true, true, 90)]), Is.EqualTo(1));
            // nobody hit: the healer, as today
            Assert.That(P.GuardPick([new G(P.CasterRank, false, true, 20), new G(P.HealerRank, false, true, 90)]), Is.EqualTo(1));
            // nobody hit, no healer: the most hurt
            Assert.That(P.GuardPick([new G(P.CasterRank, false, true, 80), new G(P.OtherRank, false, true, 30)]), Is.EqualTo(1));
        });

        [Test]
        public void GuardPrefersAMemberInReachAndFallsBackWhenNobodyIs() => Assert.Multiple(() =>
        {
            Assert.That(P.GuardPick([new G(P.HealerRank, true, false, 50), new G(P.CasterRank, true, true, 50)]), Is.EqualTo(1),
                "Guard blocks only within 256: the member in reach");
            Assert.That(P.GuardPick([new G(P.OtherRank, false, false, 50), new G(P.CasterRank, true, false, 50)]), Is.EqualTo(1),
                "nobody in reach: the one being hit");
            Assert.That(P.GuardPick([new G(P.OtherRank, false, false, 50), new G(P.HealerRank, false, false, 50)]), Is.EqualTo(1),
                "nobody in reach or hit: the healer");
            Assert.That(P.GuardPick([new G(P.OtherRank, false, false, 50)]), Is.EqualTo(-1));
            Assert.That(P.GuardPick([]), Is.EqualTo(-1));
        });

        [Test]
        public void InterceptIsTriedOnTheHitMembersHealerFirst() =>
            Assert.That(P.InterceptOrder([
                new G(P.PlayerRank, true, true, 10), new G(P.OtherRank, false, true, 5),
                new G(P.CasterRank, true, true, 40), new G(P.HealerRank, true, true, 45),
            ]), Is.EqualTo(new[] { 3, 2, 0 }));

        [Test]
        public void ItRunsOnlyWithTheSwitchInAWarZoneForABotThatJoinsThePick() => Assert.Multiple(() =>
        {
            Assert.That(P.Applies(on: true, warZone: true, joins: true), Is.True);
            Assert.That(P.Applies(false, true, true), Is.False, "switch off: today's peel");
            Assert.That(P.Applies(true, false, true), Is.False, "PvE: today's peel");
            Assert.That(P.Applies(true, true, false), Is.False, "/bot hold, /bot stay, passive, or not the player's group");
        });

        [Test]
        public void TheOpenFieldTacticsGateIsNotWidened()
        {
            // Risk on #664 (planning, step 3): the player's group gets the pure peel rules, not the whole field-tactics set.
            string tactics = System.IO.File.ReadAllText(Source("bots", "BotBrain.RvrTactics.cs"));
            // #600 step 2: the gate is RvrTacticsProfileOf now (it serves the battleground profile too); it still turns away
            // helpers and hired companions before any profile is read. #600 step 5 (107A): a gamebot in the player's group
            // gets the PlayerGroup profile (the player's call, crowd control, interrupts), but the plan's peel, protection and
            // places stay off for it, so this group keeps the pure peel rules (RvrPlayerGroupProfile.PlanMoves).
            Assert.That(tactics, Does.Contain("if (!Properties.RVR_BOT_FIELD_TACTICS || bot?.IsAutonomousWorldBot != true ||"));
            Assert.That(tactics, Does.Contain("bot.IsTemporaryGroupHelper || bot.IsHiredCompanion || !AutonomousWorldBotController.IsBattleground(bot))"));
            Assert.That(System.Text.RegularExpressions.Regex.Matches(tactics,
                @"!RvrPlayerGroupProfile\.PlanMoves\(RvrTacticsProfileNow\(\)\)").Count, Is.EqualTo(4),
                "peel, protection target, place moves and the healer's kite are off in the player's group");
            Assert.That(DOL.GS.RvrPlayerGroupProfile.PlanMoves(DOL.GS.RvrTacticsProfile.PlayerGroup), Is.False);
        }

        private static string Source(params string[] parts)
        {
            string dir = TestContext.CurrentContext.TestDirectory;
            string Full(string root) => System.IO.Path.Combine(new[] { root, "GameServer" }.Concat(parts).ToArray());
            while (dir != null && !System.IO.File.Exists(Full(dir)))
                dir = System.IO.Path.GetDirectoryName(dir);
            Assume.That(dir, Is.Not.Null, "the sources are next to the tests");
            return Full(dir);
        }
    }
}
