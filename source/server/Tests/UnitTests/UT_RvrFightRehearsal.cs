using System.Diagnostics;
using System.Linq;
using DOL.GS;
using DOL.GS.Tests.Rehearsal;
using NUnit.Framework;

namespace DOL.UnitTests
{
    /// <summary>
    /// The RvR fight rehearsal (#520; docs/rvr-audit-1.2.3/evidence.md F2, F6, 5.2-5.3): three scenarios on a real Region
    /// with real gamebots, their own brains and the server's own handlers, for 120 simulated seconds each. The rows are a
    /// report, printed to the CI log; none is a gate until an owner's PC log agrees with it. What these tests assert is the
    /// harness itself: the fight boards were built from live GameLivings, the services threw nothing, and the fights repeat
    /// by seed. Scenarios 1 and 2 run twice on one seed with the shipped settings (perception and movement habits on; the
    /// fight path draws from BotRandom, seeded by the world, since #605 step 1) and assert the same row; where the two runs
    /// part, the message names the first line of the fight's trace that differs. Each world starts without what earlier worlds'
    /// bots learned (#973), so a seed repeats however many fights ran before it in the process. Scenario 3 (its rolls all the
    /// rehearsal's) repeats by seed too. Tests only.
    /// </summary>
    [TestFixture, NonParallelizable, Category("Rehearsal")]
    public sealed class UT_RvrFightRehearsal
    {
        private const int Seed = 520;

        private static void Print(string row, System.Collections.Generic.IEnumerable<string> detail, Stopwatch clock)
        {
            foreach (string line in detail)
                TestContext.Out.WriteLine("  " + line);
            TestContext.Out.WriteLine(row);
            TestContext.Out.WriteLine($"  (wall time {clock.Elapsed.TotalSeconds:0.0}s)");
            TestContext.Progress.WriteLine(row);
        }

        private static void Repeat(string first, string again)
        {
            TestContext.Out.WriteLine(again == first ? "  repeat (same seed): same row" : "  repeat (same seed): differs:");
            if (again != first)
                TestContext.Out.WriteLine(again);
            TestContext.Progress.WriteLine(again == first ? "  repeat: same row" : "  repeat: " + again);
        }

        /// <summary>
        /// #605: prints whether the second run of the seed gave the same row (and where its trace parted from the first's),
        /// and returns the message an assert on the two rows gives when they differ.
        /// </summary>
        private static string RepeatWithTrace(string first, string again, System.Collections.Generic.IReadOnlyList<string> firstTrace,
            System.Collections.Generic.IReadOnlyList<string> againTrace)
        {
            Repeat(first, again);
            string parted = RvrFightRecorder.FirstDifference(firstTrace, againTrace);
            TestContext.Out.WriteLine("  repeat (same seed): " + (parted == null ? $"same trace ({firstTrace.Count} lines)" : parted));
            return $"the same seed gives the same row; {parted ?? "the traces are the same"}\nfirst: {first}\nagain: {again}";
        }

        [Test]
        public void Scenario1_TwoEightsMeetInTheOpen()
        {
            var clock = Stopwatch.StartNew();
            long boards = RvrFightBoards.Builds;
            RvrFightRehearsal.OpenFieldResult first = RvrFightRehearsal.OpenField(Seed);
            Print(first.Row, first.Detail, clock);
            Assert.That(RvrFightBoards.Builds, Is.GreaterThan(boards), "BuildBoard ran on live GameLivings");
            // #531 step 2c-1: the realm-ability row (Speed of Sound, MoC, Bunker of Faith per side) is printed
            string actives = first.Detail.FirstOrDefault(l => l.StartsWith("RVR_REHEARSAL open_field_realm_abilities", System.StringComparison.Ordinal));
            Assert.That(actives, Is.Not.Null, "the realm-ability row");
            // #531 step 2f: the row says what each side's bombers did with a mezzed pile
            Assert.That(first.Row, Does.Contain(" bomb=Alb:["), "the row has the bombers");
            // (seed 520's eights hold no Wizard, Runemaster or Spiritmaster: the bomb cases below give Albion its bombers)
            Assert.That(BombOf(first.Row, "Alb").Bombers, Is.Zero, "no period bomber in Albion's eight: " + first.Row);
            // #531 step 2e: the row says how deep each side's casters and healers stood behind their tanks
            Assert.That(first.Row, Does.Contain(" depth=Alb:casters="), "the row has the back line's depth");
            // ... and the layout placed Albion's casters (the Sorcerer and the Theurgist) by their spell reach, deeper than the old
            // flat back-line depth (the reach fill is wired). Their sampled depth is not asserted: a caster walks in to cast
            // (seed 520: mean 151, deepest 1311), kites and peels.
            System.Collections.Generic.IReadOnlyList<float> casterReach = first.Depth.Reaches(eRealm.Albion, false);
            Assert.That(casterReach, Is.Not.Empty, "Albion's casters were sampled: " + first.Row);
            Assert.That(casterReach.Min(), Is.GreaterThan(0), "every sample had a reach: " + first.Row);
            Assert.That(RvrPositioning.DepthFor(false, casterReach.Average(), 0, RvrPositioning.MezSpread),
                Is.GreaterThan(RvrPositioning.MaxBackDepth), "at that reach a caster stands deeper than the old 700: " + first.Row);
            // #531 step 2d: the row also says when each side's casters first quickcast a key cast, and how often
            Assert.That(actives, Does.Contain(" qc="), "the row has Quickcast");
            // #531 step 2c-2: and Perfect Recovery and Vanish
            Assert.That(actives, Does.Contain(" pr=").And.Contain(" vanish=").And.Contain(" ts="), "the row has Perfect Recovery, Vanish and True Sight");
            TestContext.Progress.WriteLine(actives);
            RvrFightRehearsal.OpenFieldResult again = RvrFightRehearsal.OpenField(Seed);
            string repeat = RepeatWithTrace(first.Row, again.Row, first.Trace, again.Trace);
            Assert.That(first.Errors + again.Errors, Is.Zero, "no service threw");
            // #531 step 1: each eight's opening came from the plan's first pick (not the spread), and the plan opened on no more
            // enemies than the spread pick would have from the same scans.
            Assert.Multiple(() =>
            {
                foreach ((string side, RvrFightRehearsal.RvrOpening opening) in new[] { ("Albion", first.Albion), ("Midgard", first.Midgard) })
                {
                    Assert.That(opening, Is.Not.Null, $"{side} engaged by scan: {first.Row}");
                    if (opening == null)
                        continue;
                    Assert.That(opening.FirstRule, Is.AnyOf("order", "mates", "called"), $"{side}'s first pick is the plan's: {first.Row}");
                    Assert.That(opening.OpenedOn, Is.LessThanOrEqualTo(opening.SpreadOpenedOn), $"{side} opened on fewer: {first.Row}");
                    // Only the kill order rules a tank out: a called pick can be a tank by design (WrongCallShare), and so can
                    // a pick where only a tank was seen.
                    if (opening.FirstRule == "order")
                        Assert.That(RvrRoles.For(RvrFightRehearsal.ClassOf(opening.FirstTarget)), Is.Not.EqualTo(RvrRole.Tank),
                            $"{side} opened on the kill order, not a tank: {first.Row}");
                }
            });
            TestContext.Progress.WriteLine($"  #531 opening: Albion {first.Albion} / Midgard {first.Midgard}");
            // #605 step 1: the same seed, the same fight
            Assert.That(again.Row, Is.EqualTo(first.Row), repeat);
        }

        /// <summary>One side's bomb= part of the open_field row.</summary>
        private sealed record BombText(int Bombers, string Waited, int Bombs, int OnMezzed);

        private static BombText BombOf(string row, string side)
        {
            var m = System.Text.RegularExpressions.Regex.Match(row,
                $@"\b{side}:\[bombers=(\d+)(?: first=\S+ waited=(\S+) bombs=(\d+) on_mezzed=(\d+))?\]");
            Assert.That(m.Success, Is.True, $"{side}'s bomb= part: {row}");
            return new BombText(int.Parse(m.Groups[1].Value), m.Groups[2].Success ? m.Groups[2].Value : "no",
                m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0, m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 0);
        }

        /// <summary>The seeds the bomb cases run (a fight takes well under a second; whether an area mez lands on two or more
        /// enemies together differs by seed, so each case asserts over the set).</summary>
        private static readonly int[] BombSeeds = [520, 521, 522, 523, 524, 525, 526, 527, 528, 529];

        private static string BombRows(System.Collections.Generic.IEnumerable<RvrFightRehearsal.OpenFieldResult> results) =>
            string.Join(" | ", results.Select(r => System.Text.RegularExpressions.Regex.Match(r.Row, @"seed=\d+").Value + " " +
                System.Text.RegularExpressions.Regex.Match(r.Row, @"bomb=Alb:\[[^\]]*\]").Value));

        [Test]
        public void Scenario1_ALoneBomberWaitsOutTheMezThenBombsThePile()
        {
            // #531 step 2f, owner answer 53A: a group with one bomber walks in and waits beside the mezzed pile, and bombs as
            // the first mez there is about to wear off. Albion fights with one bomber beside its Sorcerer's area mez. This pins
            // the plan's walk-in (BotBrain.TryRvrBomb) and its lift of the mez veto.
            var clock = Stopwatch.StartNew();
            // #605: the bomb cases stay on the settings of before (perception and habits off) until #950 lands. With the shipped
            // settings the bombers walk in and hold, then give up the bomb: a mezzed enemy is spared by the server rules while
            // another enemy within 1,500 is free (BotPvpCrowdControl.Protected, OtherEnemyFree), so EvaluateBlast counts no
            // hits at the pile. With perception and habits on, a free enemy is near more often. #950 (owner answer 2A on
            // #667) lifts that protection for the plan's bomb; on its head both cases pass with the shipped settings (two
            // bombers: 7 piles, 7 together). Not a threshold to loosen.
            var results = BombSeeds.Select(seed => RvrFightRehearsal.OpenField(seed, albionBombers: 1, settings: RvrFightRehearsal.Repeatable)).ToList();
            string rows = BombRows(results);
            TestContext.Out.WriteLine(rows);
            TestContext.Out.WriteLine($"  (wall time {clock.Elapsed.TotalSeconds:0.0}s)");
            TestContext.Progress.WriteLine(rows);
            var albs = results.Select(r => BombOf(r.Row, "Alb")).ToList();
            Assert.Multiple(() =>
            {
                Assert.That(results.Sum(r => r.Errors), Is.Zero, "no service threw");
                Assert.That(albs.Select(a => a.Bombers), Is.All.EqualTo(1), "Albion has one bomber: " + rows);
                Assert.That(albs.Any(a => a.Waited != "no" && a.OnMezzed >= 1), Is.True,
                    "in some fight the lone bomber waited beside a mezzed pile and bombed it: " + rows);
            });
        }

        [Test]
        public void Scenario1_TwoBombersBombAMezzedPileTogether()
        {
            // #531 step 2f, owner answer 53A: a group with two or more bombers bombs the mezzed pile at once: the first to
            // arrive holds a moment for the other. Albion fights with two bombers beside its Sorcerer's area mez.
            var clock = Stopwatch.StartNew();
            // #605: on the settings of before until #950 lands, as the lone bomber case above
            var results = BombSeeds.Select(seed => RvrFightRehearsal.OpenField(seed, albionBombers: 2, settings: RvrFightRehearsal.Repeatable)).ToList();
            string rows = BombRows(results);
            TestContext.Out.WriteLine(rows);
            TestContext.Out.WriteLine($"  (wall time {clock.Elapsed.TotalSeconds:0.0}s)");
            TestContext.Progress.WriteLine(rows);
            long window = RvrBombPlan.SyncHoldMilliseconds + 1_000;
            int piles = 0, together = 0;
            var lines = new System.Collections.Generic.List<string>();
            foreach (RvrFightRehearsal.OpenFieldResult r in results)
            {
                var albion = r.Bombs.Where(b => b.Caster.Realm == eRealm.Albion).ToList();
                RvrBombCast pile = albion.FirstOrDefault(b => b.Mezzed >= RvrBombPlan.MinimumMezzed);
                if (pile == null)
                    continue;
                piles++;
                bool partner = albion.Any(b => b.Caster != pile.Caster && System.Math.Abs(b.At - pile.At) <= window);
                bool held = r.BombHolds.Any(h => h.Bomber.Realm == eRealm.Albion && h.At <= pile.At && pile.At - h.At <= window);
                if (partner || held)
                    together++;
                string seedText = System.Text.RegularExpressions.Regex.Match(r.Row, @"seed=\d+").Value;
                string casts = string.Join(",", albion.Select(b => (b.At - pile.At) + ":" + b.Caster.Name + "x" + b.Mezzed + "m" + b.Free + "f"));
                lines.Add(seedText + ": partner=" + partner + " held=" + held + " " + casts);
            }
            TestContext.Out.WriteLine(string.Join("\n", lines));
            string why = string.Join("; ", lines) + " " + rows;
            Assert.Multiple(() =>
            {
                Assert.That(results.Sum(r => r.Errors), Is.Zero, "no service threw");
                Assert.That(results.Select(r => BombOf(r.Row, "Alb").Bombers), Is.All.EqualTo(2), "Albion has two bombers: " + rows);
                // (no "never waits" assert: once one of the two has died the other is a lone bomber and waits, as seed 525 did)
                Assert.That(piles, Is.GreaterThan(0), "Albion bombed a mezzed pile: " + why);
                // Not every pile: the other bomber may have died or stand beyond the walk limit (seeds 521 and 522 once),
                // and the server's own rolls make the fights differ run to run. Most piles, and at least one.
                Assert.That(together, Is.GreaterThan(0).And.GreaterThanOrEqualTo((piles + 1) / 2),
                    "the first bomb on a mezzed pile came with the other bomber's, or after a hold for it, on most piles: " + why);
            });
        }

        [Test]
        public void Scenario7_PerfectRecoveryAndVanishWorkOnLiveGamebots()
        {
            // #531 step 2c-2: the bot-side executors on live GameBots, through the server's own spell, effect and stealth code
            var clock = Stopwatch.StartNew();
            RvrFightRehearsal.EscapeAndRezResult result = RvrFightRehearsal.EscapeAndRez(Seed);
            Print(result.Row, result.Detail, clock);
            Assert.Multiple(() =>
            {
                Assert.That(result.Raised, Is.True, $"Perfect Recovery raised the fallen Warrior: {result.Row}");
                Assert.That(result.RaisedHealthPercent, Is.GreaterThanOrEqualTo(99), "at full health");
                Assert.That(result.PrTimerMs, Is.GreaterThan(29 * 60_000L), "and went on its 30-minute timer");
                Assert.That(result.SecondRaisedByPr, Is.False, "once a fight: the second death waits for an ordinary rez");
                Assert.That(result.Vanished, Is.True, $"the Infiltrator vanished beside two enemies: {result.Row}");
                // #840 (owner answer 74A): after the instant hide the ordinary rules apply, True Sight included
                Assert.That(result.EnemySeeRange, Is.GreaterThan(0).And.EqualTo(result.OrdinarySeeRange),
                    "an enemy's see range is the ordinary one: Vanish no longer zeroes it");
                Assert.That(result.BotTrueSightChanceOnVanished, Is.EqualTo(1), "a gamebot on True Sight sees the vanished Infiltrator");
                Assert.That(result.PlayerTrueSightReachOnVanished, Is.EqualTo(DOL.GS.ServerRules.StealthRules.TrueSightReach),
                    "a player on True Sight sees it too");
                Assert.That(result.PlayerReachOnVanished, Is.EqualTo(result.OrdinarySeeRange), "without True Sight, the ordinary range");
                Assert.That(result.HiddenAfterHit, Is.True, "a hit leaves it hidden");
                Assert.That(result.VanishEndedOnUnhide, Is.True, "its own unhide ends Vanish");
                // the brain's wiring (fails if BeginRetreat stops calling TryVanishOnRetreat, or the idle unhide forgets Vanish)
                Assert.That(result.RetreatVanished, Is.True, "a retreat's start fires Vanish (BotBrain.BeginRetreat)");
                Assert.That(result.IdleUnhidesWithoutVanish, Is.True, "control: the idle unhide unhides a bot without Vanish");
                Assert.That(result.IdleKeptVanishHidden, Is.True, "the idle unhide leaves a vanished bot hidden");
                // the uncover rule: autonomous gamebots by the player's rule (GameLiving.OnAttackedByEnemy), companions as before (#521)
                Assert.That(result.GamebotHiddenAfterZeroDamageSpell, Is.True, "a zero-damage spell leaves a stealthed autonomous gamebot hidden");
                Assert.That(result.GamebotUncoveredByMiss, Is.True, "a melee swing uncovers it, a miss included, as it does the player");
                Assert.That(result.GamebotUncoveredByHit, Is.True, "a hit uncovers it");
                Assert.That(result.CompanionIsCompanion, Is.True, "the companion case is a companion");
                Assert.That(result.CompanionUncoveredByZeroDamageSpell, Is.True, "any attack still uncovers a stealthed companion");
                // True Sight (owner answer 71A)
                Assert.That(result.TrueSightOn, Is.True, $"the Hunter put True Sight on once an assassin struck its mate: {result.Row}");
                Assert.That(result.TrueSightTimerMs, Is.GreaterThan(29 * 60_000L), "and went on its 30-minute timer");
                Assert.That(result.TrueSightChanceAt1200, Is.EqualTo(1), "on True Sight it sees the hidden Infiltrator at 1,200 at once");
                Assert.That(result.NoTrueSightChanceAt1200, Is.Zero, "its mate without True Sight doesn't (the 350 cap)");
                Assert.That(result.TrueSightCandidateRange, Is.EqualTo(RvrStealthNotice.TrueSightReach), "the scan looks past 350 on True Sight");
                Assert.That(result.Errors, Is.Zero, "no service threw");
            });
        }

        [Test]
        public void Scenario2_TwentyFourBotStormOnABattlegroundLord()
        {
            var clock = Stopwatch.StartNew();
            RvrFightRehearsal.StormResult first = RvrFightRehearsal.Storm(Seed);
            Print(first.Row, first.Detail, clock);
            RvrFightRehearsal.StormResult again = RvrFightRehearsal.Storm(Seed);
            string repeat = RepeatWithTrace(first.Row, again.Row, first.Trace, again.Trace);
            Assert.That(first.Errors + again.Errors, Is.Zero, "no service threw");
            // #605 step 1: the same seed, the same storm
            Assert.That(again.Row, Is.EqualTo(first.Row), repeat);
        }

        [Test]
        public void Scenario4_SoloBotsAtABattlegroundMusterFormGroups()
        {
            // #530 step 5b: the muster's solo gamebots are put into parties, and each party's fight board lists the party.
            var clock = Stopwatch.StartNew();
            RvrFightRehearsal.MusterResult result = RvrFightRehearsal.MusterGroups(Seed);
            Print(result.Row, result.Detail, clock);
            Assert.Multiple(() =>
            {
                Assert.That(result.Placed, Is.EqualTo(14), "every free solo at the muster placed");
                Assert.That(result.PartySizes, Is.EqualTo(new[] { 7, 7 }), "fourteen: two parties of seven, never over eight");
                Assert.That(result.OutsidersTaken, Is.Zero, "no other realm, no grouped bot, no other bracket, no tour about to end");
                Assert.That(result.Solos, Is.Zero);
                Assert.That(result.BoardMembersBefore, Is.LessThanOrEqualTo(1), "before: a solo bot's board");
                Assert.That(result.BoardMembersAfter, Is.EqualTo(new[] { 7, 7 }), "after: the party's board");
                Assert.That(result.Errors, Is.Zero, "no service threw");
            });
        }

        [Test]
        public void Scenario7_MusterPartiesAtABattlegroundKeepActAsOneBattlegroup()
        {
            // #599 step 4: the realm's two muster parties at one keep share one roster (14) and one lead's call; the other
            // realm's lone party is not linked. The fight's outcome is printed, not asserted.
            var clock = Stopwatch.StartNew();
            // #605: still on the settings of before (perception and habits off). With the shipped settings the lead party sizes
            // up its own seven against the eight (RvrEngagement.SizeUp reads only its board's members, not the battlegroup's
            // other party beside it) and, on the misread roll the encounter's timing gives it, retreats at contact, so it
            // calls nothing for the follower to take (battlegroup_call 0s). Whether a battlegroup's party counts its partner
            // parties is an owner question on #605, not a threshold to loosen.
            RvrFightRehearsal.BattlegroundBattlegroupResult result = RvrFightRehearsal.BattlegroundBattlegroup(Seed,
                settings: RvrFightRehearsal.Repeatable);
            Print(result.Row, result.Detail, clock);
            Assert.Multiple(() =>
            {
                Assert.That(result.PartySizes, Is.EqualTo(new[] { 7, 7 }), "scenario 4's parties");
                Assert.That(result.BattlegroupId, Is.EqualTo("bgbg-albion-250001"), "one battlegroup for the realm at the keep");
                Assert.That(result.Parties, Is.EqualTo(2));
                Assert.That(result.RosterSizes, Is.EqualTo(new[] { 14 }), "every Albion party bot shares one roster of 14");
                Assert.That(result.MidgardInRosters, Is.Zero);
                Assert.That(result.MidgardPartyLinked, Is.False, "a realm's lone party has no battlegroup");
                Assert.That(result.ChangesWhenTheWaveWent, Is.Zero, "muster to attack: the same battlegroup");
                Assert.That(result.BattlegroupCallSeconds, Is.GreaterThan(0), $"the follower party took the lead party's call: {result.Row}");
                Assert.That(result.Errors, Is.Zero, "no service threw");
            });
        }

        [Test]
        public void Scenario8_ABattlegroundWavesEightFightsByItsPlanWithTheProfileOn()
        {
            // #600 step 2 (105A): the same seed with the battleground profile off (today's rules before step 2) and on (the
            // shipped default). Off, the wave's eight has no plan, as before; on, it has one with a call. The fight's outcome
            // is printed, not asserted.
            var clock = Stopwatch.StartNew();
            RvrFightRehearsal.BattlegroundProfileResult off = RvrFightRehearsal.BattlegroundWaveFight(Seed, profileOn: false);
            Print(off.Row, off.Detail, clock);
            clock.Restart();
            RvrFightRehearsal.BattlegroundProfileResult on = RvrFightRehearsal.BattlegroundWaveFight(Seed, profileOn: true);
            Print(on.Row, on.Detail, clock);
            Assert.Multiple(() =>
            {
                Assert.That(on.AlbionProfile, Is.EqualTo(nameof(RvrTacticsProfile.Battleground)), "the wave's lease gives the profile");
                Assert.That(off.AlbionPlanSeconds, Is.Zero, $"off: no plan for a wave's group, as before #600 step 2: {off.Row}");
                Assert.That(off.AlbionCallSeconds, Is.Zero);
                Assert.That(on.AlbionPlanSeconds, Is.GreaterThan(0), $"on: the wave's group has a plan: {on.Row}");
                Assert.That(on.AlbionCallSeconds, Is.GreaterThan(0), $"on: the plan calls a target: {on.Row}");
                Assert.That(on.AlbionCrowdControlSeconds, Is.GreaterThan(0), $"on: the plan gives crowd-control jobs: {on.Row}");
                Assert.That(off.Errors + on.Errors, Is.Zero, "no service threw");
            });
        }

        [Test]
        public void Scenario5_TwoEightsLinkIntoABattlegroupAndMeetAnEight()
        {
            // #599 step 1: two nearby Albion eights link (16 heads, one support roster); a pair, a far eight and the other
            // realm do not. The fight's outcome is printed, not asserted.
            var clock = Stopwatch.StartNew();
            RvrFightRehearsal.BattlegroupResult result = RvrFightRehearsal.Battlegroup(Seed);
            Print(result.Row, result.Detail, clock);
            Assert.Multiple(() =>
            {
                Assert.That(result.BattlegroupId, Does.StartWith("bgrp-albion-"), "the two eights linked");
                Assert.That(result.Linked, Has.Count.EqualTo(2), "two groups");
                Assert.That(result.LeadForce, Is.EqualTo(result.Linked[0]));
                Assert.That(result.PairLinked, Is.False, "a duo stays a duo");
                Assert.That(result.FarLinked, Is.False, "an eight 9,000 away is not linked");
                Assert.That(result.MidgardLinked, Is.False, "the lone Midgard eight has no battlegroup");
                Assert.That(result.RosterSizes, Is.EqualTo(new[] { 16 }), "every Albion bot of the two eights shares one roster of 16");
                Assert.That(result.MidgardInRosters, Is.Zero);
                // #599 step 2: the follower group's main assist took the lead group's call (one shared target). The same target alone
                // could match by kill order; CallFromBattlegroup says the follower held it because the lead called it.
                Assert.That(result.SharedCallSeconds, Is.GreaterThan(0), $"the two groups held one shared call: {result.Row}");
                Assert.That(result.BattlegroupCallSeconds, Is.GreaterThan(0), $"the follower took the lead's call: {result.Row}");
                Assert.That(result.Errors, Is.Zero, "no service threw");
            });
        }

        [Test]
        public void Scenario6_ThreeEightsFormTheRealmsZergAndMeetAnEight()
        {
            // #599 step 3: with 72 free Albion gamebots (a third is 24), three eights form one zerg, the far one (12,000 off,
            // beyond the battlegroup's link) included, with one support roster of 24; the Midgard eight does not join. With 26
            // free (a third is 8, under the floor) a battlegroup forms instead. The fight's outcome is printed, not asserted.
            var clock = Stopwatch.StartNew();
            RvrFightRehearsal.ZergResult result = RvrFightRehearsal.Zerg(Seed);
            Print(result.Row, result.Detail, clock);
            Assert.Multiple(() =>
            {
                Assert.That(result.ZergId, Does.StartWith("zerg-albion-"), result.Row);
                Assert.That(result.Members, Has.Count.EqualTo(3), "three groups");
                Assert.That(result.LeadForce, Is.EqualTo(result.Members[0]));
                Assert.That(result.FarJoined, Is.True, "recruited beyond the battlegroup's 3,000 link");
                Assert.That(result.MidgardJoined, Is.False, "the lone Midgard eight (8 free) has no zerg and no battlegroup");
                Assert.That(result.RosterSizes, Is.EqualTo(new[] { 24 }), "every Albion bot of the three eights shares one roster of 24");
                Assert.That(result.MidgardInRosters, Is.Zero);
                Assert.That(result.FewerId, Does.StartWith("bgrp-albion-"), "26 free: no zerg, the two near eights make a battlegroup");
                Assert.That(result.Errors, Is.Zero, "no service threw");
            });
        }

        /// <summary>#973: the per-bot tables a world sets aside, written out, so taking one off the list fails here.</summary>
        private static readonly string[] SetAsideTables =
        [
            "DOL.GS.BotSkill.Bots",
            "DOL.GS.BotSkillHands.Bots",
            "DOL.GS.AutonomousObjectiveAssignments.GroupWaits",
            "DOL.GS.AutonomousBotEconomy.ServiceDecisions",
            "DOL.GS.AutonomousBotVoices.DiedAt",
            "DOL.GS.AutonomousBotVoices.Deaths",
            "DOL.GS.AutonomousLivingServer.AskedAtDeath",
        ];

        /// <summary>A value of <paramref name="type"/> that nothing else holds: a boxed default, or an object made without
        /// running its constructor.</summary>
        private static object Sentinel(System.Type type, long number) =>
            type == typeof(long) ? number
            : type.IsValueType ? System.Activator.CreateInstance(type)
            : System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);

        [Test]
        public void EachWorldStartsWithoutWhatEarlierBotsLearned()
        {
            // #973: a world's bots get the same ids on every run of a seed, so what earlier worlds' bots learned (the people
            // store's skill rows, the skill caches, the waits keyed by bot id) must not reach the next world's bots
            Assert.That(RvrFightWorld.FreshBotMemory.SetAside, Is.EqualTo(SetAsideTables), "the tables a world sets aside");
            var tables = RvrFightWorld.FreshBotMemory.Tables();
            // one entry in each table, as an earlier world's bots would have left: gone inside the world, back after it
            var sentinels = new System.Collections.Generic.List<(System.Collections.IDictionary Table, object Key, object Value)>();
            for (int i = 0; i < tables.Count; i++)
            {
                System.Type[] types = tables[i].GetType().GetGenericArguments();
                object key = Sentinel(types[0], -973_000L - i), value = Sentinel(types[1], 973L + i);
                tables[i][key] = value;
                sentinels.Add((tables[i], key, value));
            }
            BotPeopleStore outside = BotPeopleStore.Current;
            try
            {
                using (new RvrFightWorld(Seed))
                {
                    Assert.That(BotPeopleStore.Current, Is.Not.SameAs(outside), "the world has its own people store");
                    Assert.That(BotPeopleStore.Current.Counts(), Is.All.Zero, "with no rows");
                    for (int i = 0; i < sentinels.Count; i++)
                        Assert.That(sentinels[i].Table.Count, Is.Zero, $"{SetAsideTables[i]} is empty in the world");
                }
                Assert.That(BotPeopleStore.Current, Is.SameAs(outside), "the server's store comes back when the world ends");
                for (int i = 0; i < sentinels.Count; i++)
                {
                    var (table, key, value) = sentinels[i];
                    Assert.That(table.Contains(key), Is.True, $"{SetAsideTables[i]}: what was there comes back");
                    Assert.That(table[key], Is.EqualTo(value), $"{SetAsideTables[i]}: unchanged");
                }
            }
            finally
            {
                foreach (var (table, key, _) in sentinels)
                    table.Remove(key);
            }
        }

        [Test]
        public void Scenario3_APlayerInRangeOfABotGroup()
        {
            var clock = Stopwatch.StartNew();
            RvrFightRehearsal.NoticeResult first = RvrFightRehearsal.PlayerNotice(Seed);
            Print(first.Row, first.Detail, clock);
            RvrFightRehearsal.NoticeResult again = RvrFightRehearsal.PlayerNotice(Seed);
            Assert.Multiple(() =>
            {
                Assert.That(again.Row, Is.EqualTo(first.Row), "same seed, same row");
                Assert.That(first.Errors, Is.Zero, "no service threw");
            });
        }

        [Test]
        public void TheFirstWorldInAProcessDrawsAsTheNextOne()
        {
            // #605 (PR #982, seen on PR #990's scenario 8 run alone): the goal allocator's one-minute clock is process-wide. A
            // fresh process holds it at 0, so the first world ran the allocator's pass on its first tick (a shuffle drawn from
            // BotRandom) and every later world, its clock restarted, found the pass not due: the first world's bot stream parted
            // from the next one's at tick one. Here the clock is put back as a fresh process has it before the first world;
            // the second world finds it as a world that ran the pass leaves it. Each world now starts the clock itself
            // (RvrFightWorld.StartGoalAllocatorClock), so the same seed must give the same trace.
            const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            System.Reflection.FieldInfo clockField = typeof(AutonomousObjectiveAssignments).GetField("_nextRebalanceTick", hidden);
            System.Reflection.FieldInfo epochField = typeof(AutonomousObjectiveAssignments).GetField("_epoch", hidden);
            Assert.That(clockField, Is.Not.Null, "the allocator's clock (renamed? update the rehearsal's pinned statics too)");
            Assert.That(epochField, Is.Not.Null, "the allocator's epoch");
            object clockBefore = clockField!.GetValue(null), epochBefore = epochField!.GetValue(null);
            try
            {
                clockField.SetValue(null, 0L);
                epochField.SetValue(null, 0L);
                RvrFightRehearsal.OpenFieldResult first = RvrFightRehearsal.OpenField(Seed, seconds: 3);
                clockField.SetValue(null, RvrFightWorld.Start + 60_033L); // as a world that ran its pass on its first tick leaves it
                epochField.SetValue(null, 1L);
                RvrFightRehearsal.OpenFieldResult again = RvrFightRehearsal.OpenField(Seed, seconds: 3);
                string parted = RvrFightRecorder.FirstDifference(first.Trace, again.Trace);
                TestContext.Out.WriteLine("  first world vs next: " + (parted ?? $"same trace ({first.Trace.Count} lines)"));
                Assert.That(first.Trace, Is.Not.Empty, "the fight was traced");
                Assert.That(parted, Is.Null, "the first world in a process draws as the next one");
            }
            finally
            {
                clockField.SetValue(null, clockBefore);
                epochField.SetValue(null, epochBefore);
            }
        }

        [Test]
        public void NoServiceThrewCountsAGoalThatThrew()
        {
            // #605 (review of #967): the storm's StartKeepManager NullReferenceException (#966) was caught and logged by the
            // gamebot goal runner, not by a service, so every "no service threw" check above passed with it. ServiceErrors
            // now counts the goal runner's line too. The line is logged through the controller's own logger, as its catch
            // logs it; the source pin keeps the catch's wording and the harness's prefix the same.
            using var world = new RvrFightWorld(Seed);
            var log = (DOL.Logging.Logger)typeof(AutonomousWorldBotController)
                .GetField("Log", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null);
            Assert.That(world.ServiceErrors, Is.Zero, "a fresh world");
            log!.Error("a line that says nothing threw");
            Assert.That(world.ServiceErrors, Is.Zero, "an ordinary error line is not a throw");
            log.Error($"{RvrFightWorld.GoalFailedPrefix} for S108Minstrel", new System.NullReferenceException("rehearsal"));
            Assert.That(world.ServiceErrors, Is.EqualTo(1), "the goal runner's line counts as a throw");

            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir, "docs", "encounters", "epic-encounters.json")))
                dir = System.IO.Path.GetDirectoryName(dir);
            if (dir == null)
                Assert.Ignore("Repository not found beside the tests.");
            string controller = System.IO.File.ReadAllText(System.IO.Path.Combine(dir, "source", "server", "GameServer", "bots",
                "autonomous", "AutonomousWorldBotController.cs"));
            Assert.That(controller, Does.Contain($"Log.Error($\"{RvrFightWorld.GoalFailedPrefix} for {{bot?.Name}}\", exception);"),
                "the goal runner's catch logs the line the harness counts");
        }
    }
}
